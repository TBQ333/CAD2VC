"""Build all four signed-layout CAD2VC portable variants without network."""
import argparse
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import sqlite3
import stat
import struct
import sys
import tempfile
import zipfile

ROOT=Path(__file__).resolve().parent.parent
VERSION_EDITION=tuple((v,e) for v in ("5.1","5.2") for e in ("Full","Lite"))
DB_SHA="15a6fed457f04ae3a86405dc5a20217c06d924da0fada98c2a5d0f479f9eb494"
DB_ROWS=4311
BUNDLE_SIG=bytes.fromhex("8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae")
PLUGIN_NAMES=("__init__.py","blueprint.py","cmd_CAD2VC.py","engine_runner.py","geometry_host.py",
              "icon_cad2vc.svg","placement.py","scheduler.py","session.py","vc_host.py","winui.py")
DB_NAME="vc_plugin/cache/prebuilt_topview.sqlite"
EXE_NAME="vc_plugin/bin/CAD2VC.exe"
STAMP=(2026,1,1,0,0,0)


def must(ok,message):
    if not ok:
        raise ValueError(message)


def local(raw,kind):
    given=Path(raw)
    must(".." not in given.parts,"parent traversal not allowed")
    p=given.absolute()
    must(not str(p).startswith(("//",chr(92)*2)),"network paths not allowed")
    if os.name=="nt":
        must(p.drive and p.drive[1:]==":" and all(":" not in x for x in p.parts[1:]),
             "only an ordinary local drive path is allowed")
    for node in (*reversed(p.parents),p):
        if not node.exists() and not node.is_symlink():
            continue
        info=node.lstat()
        must(not stat.S_ISLNK(info.st_mode) and not getattr(info,"st_file_attributes",0)&0x400,
             "links or reparse points not allowed")
    return {"file":p.is_file,"directory":p.is_dir}[kind]() and p or None


def sha(data):
    return hashlib.sha256(data).hexdigest()


def jbytes(value):
    return (json.dumps(value,ensure_ascii=False,indent=2,sort_keys=True)+"\n").encode()


def _no_sidecars(path):
    for suffix in ("-wal","-shm","-journal"):
        p=path.with_name(path.name+suffix)
        must(not p.exists() and not p.is_symlink(),"live SQLite sidecar not accepted")


def read_cache(raw):
    p=local(raw,"file")
    must(p is not None and p.suffix.lower()==".sqlite","explicit catalog file required")
    _no_sidecars(p)
    with p.open("rb") as f:
        before=f.read(70_000_001)
        must(len(before)<=70_000_000 and sha(before)==DB_SHA,"unapproved catalog digest")
    # immutable read-only URI: no sidecars, write-back, or recovery.
    with sqlite3.connect(p.as_uri()+"?mode=ro&immutable=1",uri=True) as c:
        must(c.execute("PRAGMA quick_check").fetchall()==[("ok",)],"catalog integrity")
        table_names={x[0] for x in c.execute("SELECT name FROM sqlite_master WHERE type='table'")}
        must({"l1_index","l2_vectors"}<=table_names and "local_files" not in table_names,
             "unexpected catalog tables")
        measurement=c.execute("""SELECT count(*),count(DISTINCT vcid)
                                   FROM l1_index JOIN l2_vectors USING(vcid,revision,detailed_revision)""").fetchone()
        must(measurement==(DB_ROWS,DB_ROWS),"unexpected catalog record identity/count")
    _no_sidecars(p)
    must(sha(p.read_bytes())==DB_SHA,"catalog changed during read")
    return p,before


def _str(raw,i,end):
    n=0
    for shift in range(0,35,7):
        must(i<end,"truncated bundle string")
        b=raw[i]
        i+=1
        n|=(b&127)<<shift
        if b<128:
            break
    else:
        raise ValueError("invalid bundle string length")
    must(0<n<=4096 and i+n<=end,"invalid bundle string")
    return raw[i:i+n].decode("utf-8"),i+n


def _require_embedded_winhost(raw,pe):
    # Exact official .NET 8 corehost/apphost/static/singlefilehost.def.
    # Windows singlefilehost links coreclr_static; managed bundle names
    # distinguish payload, but cannot attest the native host by themselves.
    section_count=struct.unpack_from("<H",raw,pe+6)[0]
    opt_size=struct.unpack_from("<H",raw,pe+20)[0]
    opt=pe+24
    must(1<=section_count<=96 and opt_size>=120 and
         struct.unpack_from("<H",raw,opt)[0]==0x20b,"invalid PE32+ optional header")
    table=opt+opt_size
    must(table+40*section_count<=len(raw),"invalid PE section table")
    sections=[struct.unpack_from("<IIII",raw,table+40*i+8) for i in range(section_count)]
    def file_offset(rva,length):
        for _,virtual,disk_size,disk in sections:
            if virtual<=rva and rva+length<=virtual+disk_size and disk+rva-virtual+length<=len(raw):
                return disk+rva-virtual
        raise ValueError("invalid PE export pointer")
    must(struct.unpack_from("<I",raw,opt+108)[0]>=1,"PE export directory missing")
    export,export_size=struct.unpack_from("<II",raw,opt+112)
    must(export!=0 and export_size>=40,"embedded CoreCLR exports absent")
    e=struct.unpack_from("<IIHHIIIIIII",raw,file_offset(export,40))
    base,nfunc,nname,func,strings,ordinals=e[5:]
    must(4<=nfunc<=128 and 4<=nname<=128,"unexpected native export table")
    f0=file_offset(func,4*nfunc)
    s0=file_offset(strings,4*nname)
    o0=file_offset(ordinals,2*nname)
    expected={"g_CLREngineMetrics":2,"CLRJitAttachState":3,"DotNetRuntimeInfo":4}
    seen=set()
    for i in range(nname):
        addr=struct.unpack_from("<I",raw,s0+4*i)[0]
        name_at=file_offset(addr,1)
        end=raw.find(b"\0",name_at,name_at+128)
        must(end>name_at,"invalid export name")
        name=raw[name_at:end].decode("ascii")
        if name not in expected:
            continue
        slot=struct.unpack_from("<H",raw,o0+2*i)[0]
        must(slot<nfunc and base+slot==expected[name] and name not in seen,"invalid native host export ordinal")
        target=struct.unpack_from("<I",raw,f0+4*slot)[0]
        must(target!=0 and not export<=target<export+export_size,"forwarded native host export")
        # These are data exports; JIT state may occupy virtual-only .bss
        # bytes within .data and therefore need not have raw file backing.
        must(any(virtual<=target<virtual+max(vsize,disk_size)
                 for vsize,virtual,disk_size,_ in sections),"unmapped embedded export")
        seen.add(name)
    must(seen==expected.keys(),"required embedded CoreCLR/JIT runtime exports absent")


def require_standalone(raw):
    # .NET host bundle format v6: parse the app/runtimeconfig manifest; an
    # apphost with adjacent DLLs or framework references is not standalone.
    must(len(raw)<110_000_000 and raw[:2]==b"MZ","not a bounded Windows executable")
    pe=struct.unpack_from("<I",raw,0x3c)[0]
    must(0x40<=pe<=len(raw)-24 and raw[pe:pe+6]==b"PE\0\0\x64\x86","not a win-x64 PE")
    _require_embedded_winhost(raw,pe)
    i=raw.find(BUNDLE_SIG)
    must(i>=8 and raw.find(BUNDLE_SIG,i+1)<0,"single-file bundle header absent or ambiguous")
    hdr=struct.unpack_from("<q",raw,i-8)[0]
    must(i+32<hdr<=len(raw)-12,"bundle header outside valid range")
    major,minor,n=struct.unpack_from("<III",raw,hdr)
    must(major==6 and minor==0 and 1<=n<=2048,"unexpected bundle ABI")
    _,pos=_str(raw,hdr+12,len(raw))
    pos+=40
    entries={}
    names=set()
    for _ in range(n):
        must(pos+25<=len(raw),"truncated bundle manifest")
        offset,size,compressed=struct.unpack_from("<qqq",raw,pos)
        name,pos=_str(raw,pos+25,len(raw))
        must(re.fullmatch(r"[A-Za-z0-9._-]+",name) and name.casefold() not in names and
             0<offset<hdr and 0<size<=110_000_000 and 0<=compressed<=size and
             offset+(compressed or size)<=hdr and not name.lower().endswith(".pdb"),"invalid manifest member")
        names.add(name.casefold())
        entries[name]=(offset,size,compressed)
    must(pos==len(raw),"unexpected trailing bundle data")
    must({"CAD2VC.dll","CAD2VC.runtimeconfig.json","CAD2VC.deps.json","ACadSharp.dll",
          "System.Private.CoreLib.dll","System.Runtime.dll"}<=entries.keys(),
         "self-contained framework entries absent")
    # The win-x64 singlefilehost can contain statically linked CoreCLR
    # and JIT code. Unlike loose apphost builds, those need no DLL entries.
    where,n,packed=entries["CAD2VC.runtimeconfig.json"]
    must(not packed,"unsupported packed runtime configuration")
    conf=json.loads(raw[where:where+n])["runtimeOptions"]
    framework=conf.get("includedFrameworks",[])
    must(conf.get("tfm")=="net8.0" and "framework" not in conf and "frameworks" not in conf and
         isinstance(framework,list) and any(type(el) is dict and el.get("name")=="Microsoft.NETCore.App" and
            re.fullmatch(r"8\.0\.\d+",el.get("version","")) for el in framework),
         "runtime configuration requires an installed framework")


def zip_bytes(path,payload):
    with zipfile.ZipFile(path,"x",compression=zipfile.ZIP_DEFLATED,compresslevel=9) as z:
        for name,data in sorted(payload.items()):
            info=zipfile.ZipInfo(name,STAMP)
            info.create_system=3
            info.external_attr=0o100644<<16
            z.writestr(info,data,compress_type=zipfile.ZIP_DEFLATED,compresslevel=9)
    with zipfile.ZipFile(path) as z:
        must(z.testzip() is None and set(z.namelist())==set(payload),"ZIP CRC or members")


def item_info(name,data):
    return dict(path=name,bytes=len(data),sha256=sha(data))


def package_member_paths(payload):
    names=sorted(payload)
    must(all(n==PurePosixPath(n).as_posix() and ".." not in PurePosixPath(n).parts and
             re.fullmatch(r"[A-Za-z0-9_./-]+",n) for n in names),"unsafe member path")


def build(args):
    cache_path,db=read_cache(args.topview_db)
    exe=local(args.engine_exe,"file")
    must(exe is not None and exe.name=="CAD2VC.exe","publish the exact standalone engine first")
    src=local(args.runtime_notice_dir,"directory")
    must(src is not None,"redistributable runtime notices required")
    engine=exe.read_bytes()
    require_standalone(engine)
    fixed={EXE_NAME:engine}
    for n in PLUGIN_NAMES:
        p=local(ROOT/"vc_plugin"/n,"file")
        must(p is not None,"required runtime source missing")
        fixed["vc_plugin/"+n]=p.read_bytes()
    dirs=[("DotNet-LICENSE.txt","LICENSE.TXT"),("DotNet-THIRD-PARTY-NOTICES.txt","THIRD-PARTY-NOTICES.TXT")]
    for short,built in dirs:
        p=local(src/built,"file")
        must(p is not None and 0<p.stat().st_size<=2_000_000,"runtime license file missing")
        fixed["notices/"+short]=p.read_bytes()
    root=ROOT/"tools"/"portable"
    fixed["notices/ACadSharp-LICENSE.txt"]=(root/"ACadSharp-LICENSE.txt").read_bytes()
    installer=(root/"Install-CAD2VC.ps1").read_text(encoding="utf-8")
    instructions=(root/"README_INSTALL.md").read_text(encoding="utf-8")
    dst=ROOT/"dist"
    if not dst.exists():
        must(not dst.is_symlink(),"dist link forbidden")
        dst.mkdir()
    must(local(dst,"directory")==dst,"dist must be a local directory")
    with tempfile.TemporaryDirectory(prefix=".cad2vc-build-",dir=dst) as scratch:
        work=Path(scratch)
        package_rows=[]
        for version,edition in VERSION_EDITION:
            payload=dict(fixed)
            full=edition=="Full"
            if full:
                payload[DB_NAME]=db
            payload["README_INSTALL.md"]=instructions.replace("@VC_VERSION@",version).replace("@EDITION@",edition).encode()
            # UTF-8 BOM keeps the downloaded script readable in Windows PowerShell 5.1.
            payload["Install-CAD2VC.ps1"]=installer.replace("@VC_VERSION@",version).replace("@EDITION@",edition).encode("utf-8-sig")
            package_member_paths(payload)
            manifest=dict(schema="cad2vc-portable.v1",vcVersion=version,edition=edition,
                          nativeVcGui="NOT_RUN",cache=dict(rows=DB_ROWS,sha256=DB_SHA) if full else None,
                          engine=dict(targetFramework="net8.0",runtimeIdentifier="win-x64",selfContained=True,
                                      singleFile=True,sha256=sha(engine)),
                          files=[item_info(n,data) for n,data in sorted(payload.items())])
            payload["manifest.json"]=jbytes(manifest)
            name=f"CAD2VC-VC{version}-{edition}-Portable.zip"
            zip_bytes(work/name,payload)
            package_rows.append(dict(name=name,vcVersion=version,edition=edition,
                                     bytes=(work/name).stat().st_size,sha256=sha((work/name).read_bytes())))
        aggregate="PACKAGES_MANIFEST.json"
        (work/aggregate).write_bytes(jbytes(dict(schema="cad2vc-packages.v1",packages=package_rows)))
        paths=[row["name"] for row in package_rows]+[aggregate]
        _no_sidecars(cache_path)
        must(sha(cache_path.read_bytes())==DB_SHA,"catalog changed during build")
        tracked=[]
        # Never overwrite an existing deliverable. Identical repeat builds
        # remain idempotent; different pre-existing bytes are a hard stop.
        for n in paths:
            target=dst/n
            if target.exists() or target.is_symlink():
                must(local(target,"file")==target and target.read_bytes()==(work/n).read_bytes(),
                     "existing delivery differs; preserve it and use a fresh approved destination")
        try:
            for n in paths:
                target=dst/n
                if not target.exists():
                    # Windows rename refuses an existing peer destination.
                    os.rename(work/n,target)
                    tracked.append((target,sha(target.read_bytes())))
        except OSError:
            for target,digest in reversed(tracked):
                if local(target,"file")==target and sha(target.read_bytes())==digest:
                    target.unlink()
            raise
        return package_rows


def main():
    p=argparse.ArgumentParser()
    p.add_argument("--engine-exe",required=True,type=Path)
    p.add_argument("--topview-db",required=True,type=Path)
    p.add_argument("--runtime-notice-dir",required=True,type=Path)
    args=p.parse_args()
    try:
        for row in build(args):
            print(row["name"],row["bytes"],row["sha256"])
    except (ValueError,TypeError,KeyError,struct.error,OSError,sqlite3.Error,zipfile.BadZipFile) as err:
        # Only our static validation errors may be shown; external failures
        # can embed the user's path in exception formatting.
        print(type(err).__name__+(": "+str(err) if type(err) is ValueError else ""),file=sys.stderr)
        return 1
    return 0


if __name__=="__main__":
    raise SystemExit(main())
