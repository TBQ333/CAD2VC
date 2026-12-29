"""Build all four signed-layout CAD2VC portable variants without network."""
import argparse
from fnmatch import fnmatchcase
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import sqlite3
import stat
import struct
import subprocess
import sys
import tempfile
import zipfile

if __package__:
    from .audit_packages import audit_dist,checked_local,file_sha,read_json,sha_value
else:
    sys.path.insert(0,str(Path(__file__).resolve().parent))  # documented python -I entry point
    from audit_packages import audit_dist,checked_local,file_sha,read_json,sha_value

ROOT=Path(__file__).resolve().parent.parent
VERSION_EDITION=tuple((v,e) for v in ("5.1","5.2") for e in ("Full","Lite"))
DB_SHA="15a6fed457f04ae3a86405dc5a20217c06d924da0fada98c2a5d0f479f9eb494"
DB_ROWS=4311
BUNDLE_SIG=bytes.fromhex("8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae")
PLUGIN_NAMES=("__init__.py","blueprint.py","cmd_CAD2VC.py","engine_runner.py","geometry_host.py",
              "icon_cad2vc.svg","parametric.py","placement.py","scheduler.py","session.py","vc_host.py","winui.py")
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


def out_dir(label,kind,profile="006"):
    must(bool(re.fullmatch(r"[A-Za-z0-9_-]{1,32}",label)),"invalid release label")
    must(profile in ("006","007","008","009","010","011","012","013","014","015","016","017","018","019","020","021","022") and kind in ("stage","qa","backup"),"invalid release lane")
    output=checked_local(ROOT/"benchmarks"/"out",True)
    if profile in ("007","008","009","010","011","012","013","014","015","016","017","018","019","020","021","022") and kind=="backup":
        return output/f"cad2vc-{profile}-backup"
    return output/(f"cad2vc-{profile}-{kind}-{label}")


def verified_set(folder,manifest_sha):
    # Never move a directory containing arbitrary user files or reparse points.
    p=checked_local(folder,True)
    names={f"CAD2VC-VC{v}-{e}-Portable.zip" for v,e in VERSION_EDITION}
    must({x.name for x in p.iterdir()}==names|{"PACKAGES_MANIFEST.json"},"unexpected release file set")
    m=checked_local(p/"PACKAGES_MANIFEST.json")
    must(m.stat().st_size<=65536 and file_sha(m)==sha_value(manifest_sha),"unexpected aggregate digest")
    top=read_json(m.read_bytes(),"AGGREGATE")
    must(top["schema"]=="cad2vc-packages.v1","unexpected release schema")
    rows=top["packages"]
    must(len(rows)==4 and {r["name"] for r in rows}==names,"unexpected release rows")
    for row in rows:
        z=checked_local(p/row["name"])
        must(z.stat().st_size==row["bytes"] and file_sha(z)==row["sha256"],"release archive changed")
    return rows


def verify_sources(candidate):
    # A valid engine and catalog alone do not establish the plugin cohort.
    assets=ROOT/"tools"/"portable"
    sources={"vc_plugin/"+n:checked_local(ROOT/"vc_plugin"/n).read_bytes() for n in PLUGIN_NAMES}
    sources["notices/ACadSharp-LICENSE.txt"]=checked_local(assets/"ACadSharp-LICENSE.txt").read_bytes()
    for v,e in VERSION_EDITION:
        with zipfile.ZipFile(candidate/f"CAD2VC-VC{v}-{e}-Portable.zip") as z:
            for n,encoding in (("README_INSTALL.md","utf-8"),("Install-CAD2VC.ps1","utf-8-sig")):
                template=checked_local(assets/n).read_text(encoding="utf-8")
                sources[n]=template.replace("@VC_VERSION@",v).replace("@EDITION@",e).encode(encoding)
            must(all(z.read(n)==b for n,b in sources.items()),"packaged sources differ from checkout")


# Frozen, public synthetic Wave 5 installation oracle used by w5_runtime.py.
# New diagnostic/pressure coverage lives in its own 006 lanes; this matrix
# remains the inherited end-to-end non-regression gate.
W5_TRUTH={
    ("wall-and-door","default"): (8,True,"209dad37cc9e5eb80187d5f31146c4e9b4a8a9a4396766b322cbe58d82809131"),
    ("w2-opening-gallery","default"): (58,True,"eea4efb0cdd0ef245d26e40cfaed403ff57cc5ef25e4bcae960757431e7cc5eb"),
    ("w3-junctions-column","default"): (12,True,"0e9063799d7e534f7b4b0d32c1150be54c29e1a9f6c7c1b3a8978d5975c756cc"),
    ("w3-fence-3370","default"): (33,True,"fc13ab1f464ab41a5f840fe1a5100e9aac45eafca6f0ab49e27e26774c7820e0"),
    ("ambiguous-anonymous","default"): (0,True,"2d417a6f9f512f473757e8578504eba1e371d21af02df7e6dc53039288cb4b29"),
    ("w3-source-no-units","default"): (0,True,"771c3946408fbd3deb08352560eab238564763b452c2967f7ac6dc0b3ddc7118"),
    ("w3-source-xref-loss","default"): (0,True,"16f063edf35d0694d7557ff97a19953eec7297594029b00491fc0e027c2f35f8"),
    ("w3-equipment-pose-gates","default"): (0,False,"1b8d623484d38e53447533db4a1824c668f916bcdaf68e4ed69af4e22ec63de6"),
    ("w3-equipment-pose-gates","fixture"): (6,True,"1b8d623484d38e53447533db4a1824c668f916bcdaf68e4ed69af4e22ec63de6"),
    ("w3-deliberately-interfering-solids","fixture"): (0,True,"632a0022e05466b1d03a3226909fe138872a4d8a3ad0f43b44ee40ce9271d134"),
}
W5_REFERENCE=dict(namedFixtures=9,
                  pinnedTruthReportSha256="00b4d1a98e39f33c00817d9f9fb9783e4c103489a3b97847bd80645a93031ae7",
                  syntheticCatalogSha256="8a93c0ce620bd699b8a864f7008ead4380b1daf1708578cf627b9bdba90579f8")
W5_INSTALLER=["TAMPER_REJECTED","PLAN_NO_SIDE_EFFECT","FOREIGN_COMMAND_PRESERVED",
              "BIT_EXACT_LOCAL_INSTALL","IDEMPOTENT"]


W5_ENGINE="01ccf386620ede4d66dbb507a644abd3a081988b4dec0c3abd74c7a811e7086e"


def expected_counts(engine_sha,profile="006"):
    if profile in ("007","008","009","010","011","012","013","014","015","016","017","018","019","020","021","022"):
        must(engine_sha!=W5_ENGINE,"Wave 5 engine cannot validate CAD2VC-"+profile)
        gate={"engineSelftestCount":68,"topologySelftestCount":21,"cad007SelftestCount":20}
        if profile in ("008","009","010","011","012","013","014","015","016","017","018","019","020","021","022"):
            gate["cad008SelftestCount"]=52
        if profile in ("009","010","011","012","013","014","015","016","017","018","019","020","021","022"):
            gate["cad009SelftestCount"]=679
        if profile in ("010","011","012","013","014","015","016","017","018","019","020","021","022"):
            gate["cad010SelftestCount"]=360
        if profile in ("011","012","013","014","015","016","017","018","019","020","021","022"):
            gate["cad011SelftestCount"]=16
        if profile in ("012","013","014","015","016","017","018","019","020","021","022"):
            gate["cad012SelftestCount"]=86
        if profile in ("015","016","017","018","019","020","021","022"):
            gate["cad015SelftestCount"]=69
        if profile in ("014","015","016","017","018","019","020","021","022"):
            gate["cad014SelftestCount"]=56
        if profile in ("013","014","015","016","017","018","019","020","021","022"):
            gate["cad013SelftestCount"]=136
        return gate
    must(profile=="006","invalid release profile")
    return {"engineSelftestCount":63,"topologySelftestCount":0} if engine_sha==W5_ENGINE else {
        "engineSelftestCount":68,"topologySelftestCount":21}


COHORT_GLOBS={"engine":("*.cs","*.csproj"),"vc_plugin":("*.py","*.svg"),"tools":("*.py",),
              "tools/portable":("*.ps1","*.txt","*.md"),"schemas":("blueprint.v1.schema.json",),
              "benchmarks":("*.py",)}


def _source_files():
    return {p.relative_to(ROOT).as_posix():checked_local(p)
            for folder,patterns in COHORT_GLOBS.items()
            for pattern in patterns for p in checked_local(ROOT/folder,True).glob(pattern)}


def source_cohort():
    return sha(jbytes({name:file_sha(path) for name,path in _source_files().items()}))


def stage_cohort(stage,engine_sha,profile="006"):
    manifest=read_json(checked_local(stage/"PACKAGES_MANIFEST.json").read_bytes(),"COHORT")
    expected=source_cohort()
    must(manifest.get("releaseProfile","006")==profile and manifest.get("engineSha256")==engine_sha and
         manifest.get("sourceCohortSha256")==expected,
         "candidate differs from current frozen source cohort")
    return expected


def verify_case(payload,key,engine_sha):
    version,edition,runtime=key
    full=edition=="Full"
    cases=payload.get("cases")
    must(payload.get("scope")=="ISOLATED_INSTALLED_PACKAGE_HEADLESS" and
         (payload.get("vcVersion"),payload.get("edition"),payload.get("pythonRuntime"))==key and
         payload.get("status")=="PASS" and payload.get("engineSha256")==engine_sha and
         payload.get("nativeVcGui")==payload.get("nativeVcmxMeshes")=="NOT_RUN" and
         payload.get("networkBlocking")=="NOT_ENFORCED" and
         type(cases) is list and type(payload.get("caseCount")) is int and
         payload["caseCount"]==len(cases)==len(W5_TRUTH),"runtime evidence mismatch")
    catalog=payload.get("catalog")
    must(type(catalog) is dict and type(catalog.get("count")) is int and
         catalog==({"count":DB_ROWS,"mode":"SQLITE_IMMUTABLE_READ_ONLY","sha256":DB_SHA} if full else
                   {"count":0,"mode":"NO_CATALOG","sha256":None}),"runtime catalog mismatch")
    cases_seen=set()
    cleared=previews=0
    for item in cases:
        must(type(item) is dict,"runtime case row")
        label=(item.get("case"),item.get("catalogMode"))
        must(all(type(x) is str for x in label) and label in W5_TRUTH and label not in cases_seen,
             "unexpected or duplicate signed case")
        cases_seen.add(label)
        count,matched,digest=W5_TRUTH[label]
        placement=item.get("mockPlacement")
        spawn=item.get("spawnProof")
        fixture=label[1]=="fixture"
        must(item.get("sourceSha256")==digest and item.get("matchedFrozenTruth") is matched and
             type(placement) is dict and type(spawn) is dict and
             spawn.get("selfContainedApphost") is True and spawn.get("isolatedProcessEnv") is True and
             spawn.get("explicitCatalog") is fixture and spawn.get("argContainsCatalog") is (full or fixture),
             "signed fixture or isolated launch mismatch")
        must(all(type(placement.get(field)) is int for field in ("created","clearedManaged","originalsPreserved")) and
             placement["created"]==placement["clearedManaged"]==count and placement["originalsPreserved"]==2 and
             placement.get("autoAllowed") is bool(count) and placement.get("clearIdempotent") is True,
             "placement, cleanup or ownership mismatch")
        if count==0:
            must(placement.get("blockedOrNoOp") is True,"expected explicit safe no-op")
        if label==("w3-equipment-pose-gates","fixture"):
            must((placement.get("assetInstances"),placement.get("catalogLoads"),placement.get("catalogClones"))==
                 (6,1,5) and placement.get("roles")=={"equipment":6},"equipment placement proof mismatch")
        n=item.get("svg15m")
        must(type(n) is int and n>=0,"invalid preview count")
        previews+=n
        cleared+=count
    must(cases_seen==W5_TRUTH.keys() and type(payload.get("clearedManagedCount")) is int and
         payload["clearedManagedCount"]==cleared and type(payload.get("svg15mCount")) is int and
         payload["svg15mCount"]==previews>0,"incomplete per-runtime results")
    return cleared,catalog["count"]


def verify_exercise(qa,report_sha,static,engine_sha,cohort,profile="006"):
    def proof(name,expected):
        f=checked_local(qa/name)
        must(f.stat().st_size<=2_000_000 and file_sha(f)==sha_value(expected),"evidence hash mismatch")
        return read_json(f.read_bytes(),"EVIDENCE")

    report=proof("report.json",report_sha)
    must(report["schema"]=="cad2vc-release-runtime-audit.v1" and report["audit"]=="PASS" and
         report["manifestSha256"]==static["manifestSha256"] and proof("static.json",report["staticSha256"])==static
         and report.get("releaseProfile","006")==profile and
         report["sourceCohortSha256"]==cohort and report["engineSha256"]==engine_sha and
         type(report["actualFourInstalls"]) is int and report["actualFourInstalls"]==4 and
         type(report["testedTargetRuntimes"]) is int and report["testedTargetRuntimes"]==8 and
         report.get("outOfCheckout") is True and report.get("charsetAndSpaces") is True and
         report.get("installedCatalogModified") is False and report.get("externalCatalogSourceReadInThisHarness") is False
         and report.get("networkDenyEnforced") is False and type(report.get("networkDownloadsRequested")) is int and
         report["networkDownloadsRequested"]==0 and report.get("installerSafety")==W5_INSTALLER and
         report.get("fixtureAuthority")==W5_REFERENCE and
         all(report.get(k)=="NOT_RUN" for k in ("nativeVcGui","nativeVcmxMesh","privateDwg","ai")),
         "unproven release cohort")
    pending={(v,e,r) for v,e in VERSION_EDITION for r in ("3.11.6","3.14.7")}
    standalone={**expected_counts(engine_sha,profile),"hostTraceChecked":True,"internalEmbeddedHostPolicy":True,
                "internalFxr":True,"remoteDotnetRootOrSharedFrameworkUsed":False}
    must(type(report["results"]) is list,"invalid runtime matrix")
    for row in report["results"]:
        key=(row["target"],row["edition"],row["python"])
        observed=row.get("standaloneExe")
        must(all(type(k) is str for k in key) and key in pending and row["cases"]==10 and
             type(observed) is dict and observed.keys()==standalone.keys() and
             all(type(observed[k]) is type(v) and observed[k]==v for k,v in standalone.items()) and
             row.get("eachAssetModelMockOnly") is True,"runtime matrix mismatch")
        pending.remove(key)
        count,catalog_rows=verify_case(proof("-".join(key)+".json",row["evidenceSha256"]),key,engine_sha)
        must(type(row.get("clearedManaged")) is int and row["clearedManaged"]==count and
             type(row.get("catalogRows")) is int and row["catalogRows"]==catalog_rows,"runtime aggregate mismatch")
    must(not pending,"missing runtime results")


def _verify_git_cohort(commit,tree):
    must(re.fullmatch(r"[a-f0-9]{40}",commit) is not None and
         re.fullmatch(r"[a-f0-9]{40}",tree) is not None,"invalid tested Git object identity")
    git=["git","-c",f"safe.directory={ROOT.as_posix()}","-C",str(ROOT),"--no-optional-locks"]
    def run(*args):
        process=subprocess.run(git+list(args),capture_output=True,timeout=20,check=False)
        must(process.returncode==0,"tested Git cohort could not be proven")
        return process.stdout
    must(run("cat-file","-t",commit).strip()==b"commit","tested Git identity is not a commit")
    must(run("rev-parse","--verify",commit+"^{tree}").strip()==tree.encode(),"tested tree mismatch")
    source=set(_source_files())
    tracked=set()
    for item in run("ls-tree","-r","-z",commit,"--",*COHORT_GLOBS).decode("utf-8").split("\0"):
        if not item:
            continue
        description,relative=item.split("\t",1)
        path=PurePosixPath(relative)
        if any(fnmatchcase(path.name,pattern) for pattern in COHORT_GLOBS.get(path.parent.as_posix(),())):
            must(description.startswith(("100644 blob ","100755 blob ")),"nonregular tested source")
            tracked.add(relative)
    must(tracked==source,"tested Git files differ from packaged cohort")
    run("diff","--quiet","--no-ext-diff","--no-textconv",commit,"--",*sorted(source))


def verify_native(qa,args,static,engine_sha,cohort):
    # The independent reviewer supplies these pins. Neither a file adjacent
    # to the candidate nor a successful headless report is native evidence.
    profile=getattr(args,"release_profile","008")
    must(profile in ("008","009","010","011","012","013","014","015","016","017","018","019","020","021","022"),"wrong native profile")
    tested_commit=args.tested_commit.lower()
    tested_tree=args.tested_tree.lower()
    must(all(re.fullmatch(r"[a-f0-9]{40}",item) for item in (tested_commit,tested_tree)),
         "invalid tested Git object identity")
    expected_real=sha_value(args.real_input_sha)
    expected_synthetic=sha_value(args.synthetic_input_sha)
    must(expected_real!=expected_synthetic,"native input pins must be distinct")
    receipt=checked_local(qa/"native-receipt.json")
    must(0<receipt.stat().st_size<=32768,"native receipt size")
    raw=receipt.read_bytes()
    must(0<len(raw)<=32768 and sha(raw)==sha_value(args.native_report_sha),"native receipt digest")
    result=read_json(raw,"NATIVE_"+profile)
    full=next(row for row in static["packages"] if (row["vcVersion"],row["edition"])==("5.2","Full"))
    expected={"schema":"cad2vc-native-receipt.v1","releaseProfile":profile,"result":"PASS",
              "engineSha256":engine_sha,"sourceCohortSha256":cohort,"manifestSha256":static["manifestSha256"],
              "vc52FullSha256":full["sha256"],"testedCommit":tested_commit,"testedTree":tested_tree,
              "nativeInstalled":True,"independentReview":True}
    for key,value in expected.items():
        must(type(result.get(key)) is type(value) and result[key]==value,"native receipt candidate or review mismatch")
    must(set(result)==set(expected)|{"nativeVersion","cases"} and isinstance(result["nativeVersion"],str) and
         re.fullmatch(r"5\.2(?:\.[0-9]+){0,4}",result["nativeVersion"]) is not None,"not a VC 5.2 native receipt")
    cases=result["cases"]
    must(type(cases) is dict and set(cases)=={"synthetic","authorizedReal"},"incomplete native case set")
    def whole(n):
        return type(n) is int and 0<=n<2**63
    summary_paths={"synthetic":"native-synthetic-summary.json","authorizedReal":"native-authorized-real-summary.json"}
    must(all(type(case) is dict and "localEvidenceSha256" in case for case in cases.values()),"missing native case evidence")
    must(len({sha_value(case["localEvidenceSha256"]) for case in cases.values()})==2,
         "native cases reused the same summary")
    for name,case in cases.items():
        must(type(case) is dict and set(case)=={"inputSha256","outcome","geometryVerified",
             "placed","timingsMs","assetIndex","clear","physical","equipmentOutcome","localEvidenceSha256"} | \
             ({"representations"} if profile in ("009","010","011","012","013","014","015","016","017","018","019","020","021","022") else set()) and
             case["outcome"]=="PASS" and case["geometryVerified"] is True,"native case did not pass geometry")
        source=sha_value(case["inputSha256"])
        must(source==(expected_real if name=="authorizedReal" else expected_synthetic),"wrong native input")
        summary_hash=sha_value(case["localEvidenceSha256"])
        summary_path=checked_local(qa/summary_paths[name])
        must(0<summary_path.stat().st_size<=32768,"native summary size")
        summary_raw=summary_path.read_bytes()
        must(0<len(summary_raw)<=32768 and sha(summary_raw)==summary_hash,"native summary digest")
        actual=read_json(summary_raw,"NATIVE_"+profile+"_CASE")
        bound={**expected,"schema":"cad2vc-native-case-summary.v1","caseId":name,
               "nativeVersion":result["nativeVersion"],
               "case":{k:v for k,v in case.items() if k!="localEvidenceSha256"}}
        # Canonical bytes distinguish booleans from integers and condition
        # both the stage identity and the exact embedded native outcomes.
        must(jbytes(actual)==jbytes(bound),"native summary candidate or case mismatch")
        placed=case["placed"]
        must(type(placed) is dict and set(placed)=={"walls","columns","fences","openings","equipment"} and
             all(whole(v) for v in placed.values()) and all(placed[k]>0 for k in ("walls","columns","fences")),
             "native placement did not prove walls, columns and fences")
        needs_model=bool(placed["equipment"])
        expected_outcome="VERIFIED" if needs_model else "ABSTAINED_NO_CERTIFIED_ASSET"
        if profile in ("009","010","011","012","013","014","015","016","017","018","019","020","021","022"):
            reps=case["representations"]
            must(type(reps) is dict and set(reps)=={"exact","similar","placeholder","openDividers"} and
                 all(whole(v) for v in reps.values()) and
                 reps["exact"]+reps["similar"]+reps["placeholder"]==placed["equipment"] and
                 reps["openDividers"]<=placed["fences"],"inconsistent reviewed objects")
            if name=="authorizedReal":
                if profile in ("010","011","012","013","014","015","016","017","018","019","020","021","022"):
                    must(reps["openDividers"]>0,"real test did not exercise open barriers")
                must(min(reps["similar"],reps["placeholder"],placed["openings"])>0,
                     "real test did not exercise similar models, proxies and openings")
            else:
                must(placed["fences"]>reps["openDividers"] and placed["openings"]>0,
                     "synthetic test did not exercise closed fencing and openings")
            needs_model=bool(reps["exact"]+reps["similar"])
            if reps["similar"] or reps["placeholder"]:
                expected_outcome="REVIEWED_B_C" if min(reps["similar"],reps["placeholder"]) else (
                    "REVIEWED_B" if reps["similar"] else "REVIEWED_C")
        must(case["equipmentOutcome"]==expected_outcome,"native equipment result was not explicit")
        timings=case["timingsMs"]
        must(type(timings) is dict and set(timings)=={"analysis","index","placement","total"} and
             all(whole(n) for n in timings.values()) and 0<timings["analysis"]<=timings["total"] and
             0<timings["placement"]<=timings["total"] and
             timings["analysis"]+timings["index"]+timings["placement"]<=timings["total"],
             "missing or inconsistent native runtime timing")
        index=case["assetIndex"]
        must(type(index) is dict and set(index)=={"requested","opened"} and all(whole(v) for v in index.values()) and
             index["opened"]<=index["requested"] and (index["requested"]>0 or timings["index"]==0) and
             (not needs_model or index["opened"]>0),"unproven native asset index evidence")
        physical=case["physical"]
        must(type(physical) is dict and set(physical)=={"rightHanded","checkedInNativeWorld","collisionPairs",
             "openingIntrusions","unverifiedPlacements","unexpectedPlacements"} and
             physical["rightHanded"] is True and physical["checkedInNativeWorld"] is True and
             all(whole(physical[k]) and physical[k]==0 for k in
                 ("collisionPairs","openingIntrusions","unverifiedPlacements","unexpectedPlacements")),
             "native geometry, clearance or placement safety not proven")
        clear=case["clear"]
        must(type(clear) is dict and set(clear)=={"managedBefore","managedAfter","managedRemoved",
             "originalsBeforeSha256","originalsAfterSha256","originalMarkerUnchanged","originalMarkerIndependent",
             "originalMarkerBeforeSha256","originalMarkerAfterSha256","rollbackRequired"} and
             all(whole(clear[k]) for k in ("managedBefore","managedAfter","managedRemoved")) and
             clear["managedBefore"]>=sum(placed[k] for k in ("walls","columns","fences","equipment")) and
             clear["managedRemoved"]==clear["managedBefore"] and clear["managedAfter"]==0 and
             clear["originalMarkerUnchanged"] is True and clear["originalMarkerIndependent"] is True and
             clear["rollbackRequired"] is False and
             sha_value(clear["originalMarkerBeforeSha256"])==sha_value(clear["originalMarkerAfterSha256"]) and
             sha_value(clear["originalsBeforeSha256"])==sha_value(clear["originalsAfterSha256"]),
             "native clear did not prove managed removal and original preservation")
    _verify_git_cohort(tested_commit,tested_tree)


def promote(args):
    # Windows rename never overwrites an existing destination. Each directory
    # rename is atomic; dist may be briefly absent, but never a mixed release.
    must(os.name=="nt","Windows promotion only")
    profile=getattr(args,"release_profile","006")
    stage=out_dir(args.promote,"stage",profile)
    backup=out_dir(args.promote,"backup",profile)
    qa=out_dir(args.promote,"qa",profile)
    dist=ROOT/"dist"
    must(not os.path.lexists(backup),"backup already exists")
    engine_sha=sha_value(args.engine_sha)
    must(engine_sha!=W5_ENGINE,"old Wave 5 engine is not a new CAD2VC release")
    cohort=stage_cohort(stage,engine_sha,profile)
    static=audit_dist(stage,engine_sha,DB_SHA)
    verify_exercise(qa,args.report_sha,static,engine_sha,cohort,profile)
    if profile in ("008","009","010","011","012","013","014","015","016","017","018","019","020","021","022"):
        must(all(getattr(args,k,None) for k in ("native_report_sha","tested_commit","tested_tree","real_input_sha","synthetic_input_sha")),
             "missing native promotion pins")
        verify_native(qa,args,static,engine_sha,cohort)
    verify_sources(stage)
    verified_set(dist,args.previous_sha)
    rows=verified_set(stage,args.manifest_sha)
    must(static["manifestSha256"]==sha_value(args.manifest_sha) and source_cohort()==cohort,"stale candidate")
    os.rename(dist,backup)
    try:
        verified_set(backup,args.previous_sha)
        os.rename(stage,dist)
        try:
            verified_set(dist,args.manifest_sha)
        except BaseException:
            os.rename(dist,stage)
            raise
    except BaseException:
        os.rename(backup,dist)
        raise
    return rows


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
    profile=getattr(args,"release_profile","006")
    cohort=None
    if getattr(args,"stage",None) is not None:
        digest=sha_value(args.engine_sha)
        must(digest!=W5_ENGINE and sha(engine)==digest,"unexpected published engine")
        cohort=source_cohort()
        dst=out_dir(args.stage,"stage",profile)
        dst.mkdir()  # never reuse stale or partial output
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
        top=dict(schema="cad2vc-packages.v1",packages=package_rows)
        if cohort is not None:
            must(source_cohort()==cohort,"source cohort changed during staging")
            top.update(engineSha256=digest,sourceCohortSha256=cohort)
            if profile!="006":
                top["releaseProfile"]=profile
        (work/aggregate).write_bytes(jbytes(top))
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
    mode=p.add_mutually_exclusive_group()
    mode.add_argument("--stage",metavar="LABEL",help="fresh benchmarks/out/cad2vc-PROFILE-stage-LABEL")
    mode.add_argument("--promote",metavar="LABEL",help="require w5_eval --run cad2vc-PROFILE-qa-LABEL; retain previous set")
    p.add_argument("--release-profile",choices=("006","007","008","009","010","011","012","013","014","015","016","017","018","019","020","021","022"),default="006")
    p.add_argument("--engine-exe",type=Path)
    p.add_argument("--topview-db",type=Path)
    p.add_argument("--runtime-notice-dir",type=Path)
    p.add_argument("--engine-sha")
    p.add_argument("--previous-sha",help="current dist aggregate SHA256")
    p.add_argument("--manifest-sha",help="staged aggregate SHA256")
    p.add_argument("--report-sha",help="w5_eval report SHA256")
    p.add_argument("--native-report-sha",help="reviewed native receipt SHA256")
    p.add_argument("--tested-commit",help="reviewed candidate Git commit")
    p.add_argument("--tested-tree",help="reviewed candidate Git tree")
    p.add_argument("--real-input-sha",help="independently verified authorized input SHA256")
    p.add_argument("--synthetic-input-sha",help="independently verified synthetic input SHA256")
    args=p.parse_args()
    native_pins=(args.native_report_sha,args.tested_commit,args.tested_tree,args.real_input_sha,args.synthetic_input_sha)
    if args.release_profile in ("008","009","010","011","012","013","014","015","016","017","018","019","020","021","022") and args.promote is not None:
        if not all(native_pins):
            p.error("native promotion requires exact native receipt, Git commit/tree and both input pins")
    elif any(pin is not None for pin in native_pins):
        p.error("native pins are reserved for CAD2VC-008/009/010/011/012/013/014/015/016/017/018 promotion")
    if args.release_profile!="006" and args.stage is None and args.promote is None:
        p.error("this release profile requires staged build and verified promotion")
    inputs=(args.engine_exe,args.topview_db,args.runtime_notice_dir)
    proofs=(args.previous_sha,args.manifest_sha,args.report_sha)
    if args.promote is not None:
        if any(inputs) or not all(proofs) or not args.engine_sha:
            p.error("promotion requires only engine, previous, manifest and report SHA256 arguments")
    elif not all(inputs) or any(proofs) or (args.stage is not None)!=(args.engine_sha is not None):
        p.error("require engine-exe, topview-db, runtime-notice-dir; specify --stage and --engine-sha together")
    try:
        rows=promote(args) if args.promote is not None else build(args)
        for row in rows:
            print(row["name"],row["bytes"],row["sha256"])
    except (ValueError,TypeError,KeyError,struct.error,OSError,sqlite3.Error,zipfile.BadZipFile,
            subprocess.SubprocessError,StopIteration) as err:
        # Only our static validation errors may be shown; external failures
        # can embed the user's path in exception formatting.
        print(type(err).__name__+(": "+str(err) if type(err) is ValueError else ""),file=sys.stderr)
        return 1
    return 0


if __name__=="__main__":
    raise SystemExit(main())
