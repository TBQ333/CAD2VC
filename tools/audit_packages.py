"""Fail-closed, standard-library audit of the four CAD2VC release archives."""
from __future__ import annotations

import argparse
import ast
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import stat
import struct
import sys
import zipfile


SHA256=re.compile(r"[\da-f]{64}",re.ASCII|re.IGNORECASE)
VERSIONS=("5.1","5.2")
EDITIONS=("Full","Lite")
ENGINE="vc_plugin/bin/CAD2VC.exe"
CATALOG="vc_plugin/cache/prebuilt_topview.sqlite"
ROOT_FILES={"manifest.json","README_INSTALL.md","Install-CAD2VC.ps1"}
RUNTIME_MODULES={"__init__.py","blueprint.py","cmd_CAD2VC.py","engine_runner.py","geometry_host.py",
                 "parametric.py","placement.py","scheduler.py","session.py","vc_host.py","winui.py"}
RUNTIME_FILES={"vc_plugin/"+name for name in RUNTIME_MODULES}
NOTICES={"notices/DotNet-LICENSE.txt","notices/DotNet-THIRD-PARTY-NOTICES.txt",
         "notices/ACadSharp-LICENSE.txt"}
BUNDLE_MARKER=bytes.fromhex("8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae")
NATIVE_MODULES={"vcCore","vcFeatures","vcGeometry"}
MEMBER_ALPHA=re.compile(r"[A-Za-z0-9._/-]+",re.ASCII)
SENSITIVE_TEXT=re.compile(r"""(?:(?<![\w])[A-Za-z]:[\\/]|(?<![:/])(?:\\\\|//)[A-Za-z0-9_.-]+[\\/][\w$.-]+|(?:\bfile://)|(?<![\w/])/(?:home|Users|mnt|media)/[^\s'"]+|\b(?:PrivateReferences|MemoryAlbum)\b)""",re.IGNORECASE)
MAX_TEXT=2*1024*1024
MAX_ENGINE=160*1024*1024
MAX_CATALOG=300*1024*1024
MAX_ARCHIVE=MAX_TEXT+MAX_ENGINE+MAX_CATALOG


class AuditError(ValueError):
    pass


def require(ok,code):
    if not ok:
        raise AuditError(code)


def package_name(version,edition):
    return f"CAD2VC-VC{version}-{edition}-Portable.zip"


def hash_stream(f):
    out=hashlib.sha256()
    while buf:=f.read(1024*1024):
        out.update(buf)
    return out.hexdigest()


def file_sha(path):
    with path.open("rb") as f:
        return hash_stream(f)


def sha_value(v):
    require(isinstance(v,str) and SHA256.fullmatch(v) is not None,"INVALID_SHA256")
    return v.lower()


def read_json(raw,label):
    def unique(pairs):
        fields={}
        for key,value in pairs:
            require(key not in fields,"DUPLICATE_JSON_FIELD")
            fields[key]=value
        return fields
    try:
        obj=json.loads(raw.decode("utf-8-sig"),object_pairs_hook=unique,
                       parse_constant=lambda _:require(False,"NONFINITE_JSON"))
    except (UnicodeError,json.JSONDecodeError) as exc:
        raise AuditError("INVALID_JSON_"+label) from exc
    require(type(obj) is dict,"JSON_OBJECT_REQUIRED_"+label)
    return obj


def allowed_member(name):
    p=PurePosixPath(name)
    return (bool(MEMBER_ALPHA.fullmatch(name)) and p.as_posix()==name and not p.is_absolute()
            and all(x not in (".","..") and not x.endswith(".") for x in p.parts))


def member_limit(name):
    return MAX_ENGINE if name==ENGINE else MAX_CATALOG if name==CATALOG else MAX_TEXT


def validated_entries(z,edition):
    required=ROOT_FILES|RUNTIME_FILES|NOTICES|{ENGINE,"vc_plugin/icon_cad2vc.svg"}
    if edition=="Full":
        required=required|{CATALOG}
    by_name={}
    folded=set()
    total=0
    require(not z.comment,"UNEXPECTED_ARCHIVE_COMMENT")
    for info in z.infolist():
        n=info.filename
        require(n==info.orig_filename and allowed_member(n),"NONCANONICAL_MEMBER")
        require(n.casefold() not in folded,"DUPLICATE_MEMBER")
        require(n in required,"UNAPPROVED_MEMBER")
        kind=stat.S_IFMT(info.external_attr>>16)
        require(not info.is_dir() and kind in (0,stat.S_IFREG) and
                not info.external_attr&0x10 and not info.external_attr&0x400,
                "NONREGULAR_MEMBER")
        require(info.compress_type in (zipfile.ZIP_STORED,zipfile.ZIP_DEFLATED)
                and not info.flag_bits&1,"UNSUPPORTED_ARCHIVE_FEATURE")
        require(0<info.file_size<=member_limit(n) and info.compress_size>0,"MEMBER_SIZE")
        require(not info.comment,"UNEXPECTED_MEMBER_COMMENT")
        folded.add(n.casefold())
        by_name[n]=info
        total+=info.file_size
    require(required<=by_name.keys(),"REQUIRED_MEMBER_MISSING")
    require(total<=MAX_ARCHIVE,"ARCHIVE_EXPANSION_LIMIT")
    return by_name


def checked_local(path,directory=False):
    path=Path(os.path.abspath(path))
    if os.name=="nt":
        require(re.fullmatch(r"[A-Za-z]:",path.drive) is not None
                and all(":" not in part for part in path.parts[1:]),"NONLOCAL_PATH")
    for p in (*reversed(path.parents),path):
        st=p.lstat()
        require(not stat.S_ISLNK(st.st_mode) and not getattr(st,"st_file_attributes",0)&0x400,
                "REPARSE_POINT_IN_PATH")
    require(path.is_dir() if directory else path.is_file(),"LOCAL_PATH_TYPE")
    return path


def _text(raw,name):
    try:
        text=raw.decode("utf-8-sig")
    except UnicodeError as exc:
        raise AuditError("UNDECODABLE_TEXT_MEMBER") from exc
    # The SVG namespace is a URI, not a filesystem locator.
    sanitized=text.replace("http://www.w3.org/2000/svg","SVG_NAMESPACE")
    require("\x00" not in text and SENSITIVE_TEXT.search(sanitized) is None,"PRIVATE_PATH_IN_TEXT")
    return text


def audit_python(text,name):
    try:
        parsed=ast.parse(text,filename=name,feature_version=(3,11))
    except (SyntaxError,ValueError) as exc:
        raise AuditError("PYTHON311_GRAMMAR") from exc
    local={Path(p).stem for p in RUNTIME_FILES}|{"vc_plugin"}
    allowed=set(sys.stdlib_module_names)|local|NATIVE_MODULES
    count=0
    for node in ast.walk(parsed):
        modules=[]
        if isinstance(node,ast.Import):
            modules=[n.name for n in node.names]
        elif isinstance(node,ast.ImportFrom):
            modules=[node.module] if node.module else []
        elif isinstance(node,ast.Attribute):
            require(node.attr.casefold() not in ("onrender","import_module","exec_module","spec_from_file_location"),
                    "FORBIDDEN_RUNTIME_CALL")
        elif isinstance(node,ast.Name):
            require(node.id not in ("__import__","eval","exec","compile","import_module","exec_module",
                                   "spec_from_file_location"),"FORBIDDEN_DYNAMIC_CODE")
        elif isinstance(node,ast.Constant) and isinstance(node.value,str):
            require(node.value.casefold() not in ("tkinter","onrender","__import__"),"FORBIDDEN_RUNTIME_STRING")
        for name_ in modules:
            root=name_.split(".",1)[0]
            require(root in allowed and root not in {"tkinter","_tkinter","importlib","runpy"},
                    "THIRD_PARTY_OR_DYNAMIC_RUNTIME_DEPENDENCY")
            if root in NATIVE_MODULES:
                require(root==name_,"UNKNOWN_NATIVE_IMPORT")
            count+=1
    return count


def _parse_bundle(z):
    data=z.read(ENGINE)
    require(len(data)>=64 and data[:2]==b"MZ","ENGINE_DOS_HEADER")
    at=struct.unpack_from("<I",data,60)[0]
    require(64<=at<=4096-26 and at+26<=len(data) and data[at:at+4]==b"PE\x00\x00","ENGINE_PE_HEADER")
    machine,section_count=struct.unpack_from("<HH",data,at+4)
    magic=struct.unpack_from("<H",data,at+24)[0]
    require(machine==0x8664 and magic==0x20b and section_count>0,"ENGINE_NOT_WINDOWS_AMD64")
    marker=data.find(BUNDLE_MARKER)
    require(marker>=8 and data.find(BUNDLE_MARKER,marker+1)<0,"BUNDLE_MARKER")
    head=struct.unpack_from("<q",data,marker-8)[0]
    require(marker+len(BUNDLE_MARKER)<head<=len(data)-12,"BUNDLE_OFFSET")
    major,minor,files_count=struct.unpack_from("<III",data,head)
    require((major,minor)==(6,0) and 0<files_count<=2048,"BUNDLE_ABI")
    pos=head+12

    def entry_string():
        nonlocal pos
        count=0
        for i in range(5):
            require(pos<len(data),"BUNDLE_TRUNCATED")
            b=data[pos]
            pos+=1
            count|=(b&127) << (i*7)
            if b<128:
                break
        else:
            raise AuditError("BUNDLE_BAD_STRING_SIZE")
        require(0<count<=4096 and pos+count<=len(data),"BUNDLE_BAD_STRING")
        name=data[pos:pos+count].decode("utf-8",errors="strict")
        pos+=count
        return name

    identity=entry_string()
    require(re.fullmatch(r"[A-Za-z0-9._+=-]{1,255}",identity) is not None
            and identity not in (".",".."),"BUNDLE_ID")
    pos+=40
    components={}
    for _ in range(files_count):
        require(pos+25<=len(data),"BUNDLE_TRUNCATED_ENTRY")
        offset,size,compressed=struct.unpack_from("<qqq",data,pos)
        pos+=25
        name=entry_string().casefold()
        require(name not in components and re.fullmatch(r"[A-Za-z0-9._-]+",name)
                and not name.endswith(".pdb"),"BUNDLE_PAYLOAD_NAME")
        require(0<offset<head and 0<size<=MAX_ENGINE and 0<=compressed<=size
                and offset+(compressed or size)<=head,"BUNDLE_PAYLOAD_RANGE")
        components[name]=(offset,size,compressed)
    require(pos==len(data),"BUNDLE_TRAILING_BYTES")
    need={"cad2vc.dll","cad2vc.runtimeconfig.json","cad2vc.deps.json","acadsharp.dll",
          "system.private.corelib.dll","system.runtime.dll"}
    require(need<=components.keys(),"BUNDLE_MISSING_RUNTIME")
    pos,size,compressed=components["cad2vc.runtimeconfig.json"]
    require(not compressed and size<=MAX_TEXT,"BUNDLE_RUNTIME_CONFIG_FORM")
    r=read_json(data[pos:pos+size],"BUNDLE_RUNTIME").get("runtimeOptions")
    require(type(r) is dict and r.get("tfm")=="net8.0" and "framework" not in r and "frameworks" not in r,
            "BUNDLE_REQUIRES_INSTALLED_RUNTIME")
    frameworks=r.get("includedFrameworks")
    require(type(frameworks) is list and any(type(x) is dict and x.get("name")=="Microsoft.NETCore.App"
                and isinstance(x.get("version"),str) and re.fullmatch(r"8\.0\.\d+",x["version"])
                for x in frameworks),"BUNDLE_RUNTIME_MISSING_ATTESTATION")
    return {"pe":"PE32+_AMD64","abi":"6.0","includedFramework":".NET 8",
            "bundleFileCount":len(components),"runtimeSymbols":0,
            "nativeRuntimeFileEntries":sorted({"coreclr.dll","clrjit.dll"}&components.keys()),
            "nativeRuntimeLinkage":"REQUIRES_ISOLATED_STARTUP_PROOF"}


def _manifest_files(manifest,infos):
    rows=manifest.get("files")
    require(type(rows) is list,"MISSING_INNER_HASH_TABLE")
    map_={}
    for row in rows:
        require(type(row) is dict and set(row)=={"path","bytes","sha256"},"INVALID_MEMBER_HASH_ROW")
        name=row["path"]
        require(isinstance(name,str) and name not in map_ and name in infos and name!="manifest.json",
                "UNAPPROVED_MEMBER_HASH_ROW")
        require(type(row["bytes"]) is int and row["bytes"]==infos[name].file_size,"MEMBER_BUDGET_MISMATCH")
        map_[name]=sha_value(row["sha256"])
    require(set(map_)==infos.keys()-{"manifest.json"},"INCOMPLETE_MEMBER_HASH_TABLE")
    return map_


def audit_archive(path,version,edition,expected_engine_sha,expected_catalog_sha):
    require(path.name==package_name(version,edition),"PACKAGE_NAME_MISMATCH")
    require(0<path.stat().st_size<=MAX_ARCHIVE,"ARCHIVE_SIZE")
    with zipfile.ZipFile(path) as z:
        infos=validated_entries(z,edition)
        require(z.testzip() is None,"MEMBER_CRC")
        mtext=_text(z.read("manifest.json"),"manifest.json")
        manifest=read_json(mtext.encode("utf-8"),"MANIFEST")
        require(manifest.get("schema")=="cad2vc-portable.v1" and manifest.get("vcVersion")==version
                and manifest.get("edition")==edition and manifest.get("nativeVcGui")=="NOT_RUN",
                "INNER_RELEASE_IDENTITY")
        e=manifest.get("engine")
        require(type(e) is dict and e.get("targetFramework")=="net8.0" and e.get("runtimeIdentifier")=="win-x64"
                and e.get("selfContained") is True and e.get("singleFile") is True,"ENGINE_ATTESTATION")
        require(sha_value(e.get("sha256"))==expected_engine_sha,"INNER_ENGINE_SHA")
        cache=manifest.get("cache")
        if edition=="Full":
            require(type(cache) is dict and cache.get("rows")==4311 and sha_value(cache.get("sha256"))
                    ==expected_catalog_sha,"INNER_CATALOG_ATTESTATION")
        else:
            require(cache is None,"LITE_CATALOG_ATTESTATION")
        table=_manifest_files(manifest,infos)
        py_count=0
        for name in sorted(table):
            with z.open(name) as f:
                h=hash_stream(f)
            require(h==table[name],"MEMBER_SHA256")
            if name not in (ENGINE,CATALOG):
                text=_text(z.read(name),name)
                if name in RUNTIME_FILES:
                    py_count+=audit_python(text,name)
        require(table.get(ENGINE)==expected_engine_sha,"FROZEN_ENGINE_IDENTITY")
        require(table.get(CATALOG)==(expected_catalog_sha if edition=="Full" else None),"FROZEN_CATALOG_IDENTITY")
        return {"name":path.name,"vcVersion":version,"edition":edition,"bytes":path.stat().st_size,
                "sha256":file_sha(path),"archiveMembers":len(infos),"signedPayloadMembers":len(table),
                "engineSha256":table[ENGINE],"engineBundle":_parse_bundle(z),
                "catalogSha256":table.get(CATALOG),"runtimePythonFiles":len(RUNTIME_FILES),
                "runtimeImportStatements":py_count,"crc":"PASS","privacy":"PASS"}


def audit_dist(path,engine_sha,catalog_sha):
    dist=checked_local(path,True)
    m=checked_local(dist/"PACKAGES_MANIFEST.json")
    require(0<m.stat().st_size<=MAX_TEXT,"PACKAGES_MANIFEST_SIZE")
    top=read_json(_text(m.read_bytes(),m.name).encode("utf-8"),"PACKAGES")
    require(top.get("schema")=="cad2vc-packages.v1","PACKAGES_SCHEMA")
    rows=top.get("packages")
    require(type(rows) is list and len(rows)==4,"DIST_PACKAGE_COUNT")
    known={(v,e) for v in VERSIONS for e in EDITIONS}
    expected_files={package_name(v,e) for v,e in known}
    require({p.name for p in dist.iterdir() if p.name.lower().endswith(".zip")}==expected_files,
            "DIST_UNEXPECTED_ZIP_SET")
    by_kind={}
    for row in rows:
        require(type(row) is dict and set(row)=={"name","vcVersion","edition","bytes","sha256"},
                "PACKAGES_ROW")
        key=(row["vcVersion"],row["edition"])
        require(all(isinstance(k,str) for k in key) and key in known and key not in by_kind,
                "PACKAGE_DUPLICATE_OR_UNKNOWN_TARGET")
        by_kind[key]=row
    results=[]
    frozen_engine,frozen_catalog=sha_value(engine_sha),sha_value(catalog_sha)
    for v in VERSIONS:
        for e in EDITIONS:
            name=package_name(v,e)
            row=by_kind[v,e]
            require(name==row["name"],"DIST_PACKAGE_NAME")
            archive=checked_local(dist/name)
            require(type(row["bytes"]) is int and row["bytes"]==archive.stat().st_size,
                    "DIST_PACKAGE_BYTES")
            require(file_sha(archive)==sha_value(row["sha256"]),"DIST_PACKAGE_SHA")
            report=audit_archive(archive,v,e,frozen_engine,frozen_catalog)
            results.append(report)
    return {"schema":"cad2vc-release-static-audit.v1","result":"PASS","manifestSha256":file_sha(m),
            "packageCount":4,"packages":results,"nativeVcGui":"NOT_RUN"}


def main(argv=None):
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dist",type=Path,required=True)
    parser.add_argument("--engine-sha",required=True,help="independent SHA256 of the frozen publish output")
    parser.add_argument("--catalog-sha",required=True,help="independent SHA256 of the authorized read-only catalog")
    args=parser.parse_args(argv)
    try:
        report=audit_dist(args.dist,args.engine_sha,args.catalog_sha)
    except (AuditError,FileNotFoundError,OSError,RuntimeError,zipfile.BadZipFile) as exc:
        print("PACKAGE_AUDIT_FAIL "+(str(exc) if isinstance(exc,AuditError) else type(exc).__name__),
              file=sys.stderr)
        return 1
    print(json.dumps(report,ensure_ascii=True,sort_keys=True,indent=2))
    return 0


if __name__=="__main__":
    raise SystemExit(main())
