"""Audit, install and exercise the four actual ZIPs only in a disposable Windows sandbox."""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess
import sys
import tempfile
import zipfile

sys.path.insert(0,str(Path(__file__).resolve().parent))
from w5_runtime import CASES


REPO=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(REPO/"tools"))
from audit_packages import (AuditError,audit_dist,checked_local,file_sha,read_json,require,validated_entries)
from build_portable_packages import expected_counts,out_dir,stage_cohort,verify_case

OLD="dot-wave3-source-final"
OLD_SHA="00b4d1a98e39f33c00817d9f9fb9783e4c103489a3b97847bd80645a93031ae7"
QA_SUPPORT=("w5_runtime.py","w4_audit.py","w4_eval.py","w4_mock.py","fixtures.py","score_blueprint.py")
WIN_PS=Path(os.environ.get("SystemRoot",""))/"System32"/"WindowsPowerShell"/"v1.0"/"powershell.exe"


def no_reparse_tree(root):
    for d,subdirs,files in os.walk(root,followlinks=False):
        for item in [*subdirs,*files]:
            p=Path(d)/item
            s=p.lstat()
            require(not stat.S_ISLNK(s.st_mode) and not getattr(s,"st_file_attributes",0)&0x400,
                    "ISOLATED_TREE_LINK")


def extract(archive,edition,wanted_sha,into):
    require(file_sha(archive)==wanted_sha,"ARCHIVE_CHANGED_BEFORE_EXTRACT")
    require(not into.exists() and not into.is_symlink(),"EXTRACT_NOT_FRESH")
    into.mkdir()
    with zipfile.ZipFile(archive) as z:
        infos=validated_entries(z,edition)
        for name in sorted(infos):
            out=into.joinpath(*name.split("/"))
            out.parent.mkdir(parents=True,exist_ok=True)
            checked_local(out.parent,True)
            require(out.resolve().is_relative_to(into) and not out.exists(),"EXTRACT_OUTSIDE_SANDBOX")
            with out.open("xb") as file, z.open(name) as source:
                shutil.copyfileobj(source,file,length=1024*1024)
            require(out.stat().st_size==infos[name].file_size,"EXTRACT_MEMBER_SIZE")
    require(file_sha(archive)==wanted_sha,"ARCHIVE_CHANGED_DURING_EXTRACT")
    no_reparse_tree(into)


def fingerprint_tree(root):
    if not root.exists():
        return None
    no_reparse_tree(root)
    return {p.relative_to(root).as_posix():file_sha(p) for p in sorted(root.rglob("*")) if p.is_file()}


def isolated_env(home):
    here=checked_local(home,True)
    env={k:v for k,v in os.environ.items() if k.upper() in {"SYSTEMROOT","WINDIR","PROGRAMFILES",
                       "PROGRAMW6432","PROGRAMDATA"}}
    user=here/"qa home"
    app_data=user/"AppData"
    app_data.mkdir(parents=True,exist_ok=True)
    env.update(TEMP=str(here),TMP=str(here),USERPROFILE=str(user),HOME=str(user),
               APPDATA=str(app_data),LOCALAPPDATA=str(app_data),
               PYTHONUTF8="1",DOTNET_RUNNING_IN_CONTAINER="1",DOTNET_CLI_TELEMETRY_OPTOUT="1",
               DOTNET_MULTILEVEL_LOOKUP="0",DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(here/"dotnet extract"))
    return env


def local_process(argv,here,env,timeout):
    return subprocess.run([str(x) for x in argv],cwd=here,env=env,shell=False,
                          stdout=subprocess.PIPE,stderr=subprocess.PIPE,stdin=subprocess.DEVNULL,
                          timeout=timeout,creationflags=getattr(subprocess,"CREATE_NO_WINDOW",0))


def checked_counts(engine_sha,stdout,profile="006"):
    # Only the byte-identical Wave 5 binary may use the old denominator.
    counts=expected_counts(engine_sha,profile)
    total,topology=counts["engineSelftestCount"],counts["topologySelftestCount"]
    summaries=[x for x in stdout.splitlines() if x.startswith(b"PASS total=")]
    tiles=[x.split(maxsplit=2)[1] for x in stdout.splitlines() if x.startswith(b"PASS topology=")]
    require(summaries==[f"PASS total={total}".encode()] and
            tiles==([f"topology={topology}".encode()] if topology else []),"INSTALLED_EXE_SELFTEST_COUNTS")
    for lane in ("cad007","cad008","cad009","cad010","cad011","cad012","cad013","cad014","cad015","cad016","cad017","cad018"):
        prefix=f"PASS {lane}=".encode()
        observed=[x for x in stdout.splitlines() if x.startswith(prefix)]
        wanted=counts.get(lane+"SelftestCount")
        require(observed==([prefix+str(wanted).encode()] if wanted is not None else []),
                "INSTALLED_EXE_SELFTEST_COUNTS")
    return counts


def actual_standalone(installed,slot,env,profile="006"):
    """Use only installed EXE; trace no fallback to shared .NET deployment."""
    bin_=installed/"vc_plugin"/"bin"
    require(sorted(x.name for x in bin_.iterdir())==["CAD2VC.exe"],"ENGINE_BIN_NOT_SINGLE_FILE")
    trace=slot/"host-trace.log"
    invalid=slot/"SENTINEL_NO_DOTNET"
    require(not invalid.exists() and not trace.exists(),"RUNTIME_PROBE_CANARY_EXISTS")
    proc=local_process([bin_/"CAD2VC.exe","selftest"],bin_,
                       {**env,"DOTNET_ROOT":str(invalid),"DOTNET_ROOT_X64":str(invalid),
                        "COREHOST_TRACE":"1","COREHOST_TRACEFILE":str(trace)},60)
    require(proc.returncode==0,"INSTALLED_EXE_STANDALONE_SELFTEST")
    counts=checked_counts(file_sha(bin_/"CAD2VC.exe"),proc.stdout,profile)
    require(trace.is_file() and trace.stat().st_size<=8*1024*1024,"HOST_TRACE_MISSING")
    recorded=trace.read_text(encoding="utf-8",errors="replace").lower()
    require("using internal fxr" in recorded and "using internal hostpolicy" in recorded and
            "executing as a self-contained app as per config file" in recorded and
            "hostpolicy_embedded = true" in recorded and
            "shared/microsoft.netcore.app" not in recorded.replace(chr(92),"/"),
            "UNPROVEN_INTERNAL_RUNTIME_STARTUP")
    return {**counts,"remoteDotnetRootOrSharedFrameworkUsed":False,
            "internalFxr":True,"internalEmbeddedHostPolicy":True,"hostTraceChecked":True}


def verify_installed(extracted,installed,launcher):
    packed=extracted/"manifest.json"
    metadata=json.loads(packed.read_bytes())
    files=fingerprint_tree(installed)
    expected={r["path"]:r["sha256"] for r in metadata["files"] if r["path"].startswith("vc_plugin/")}
    expected["package-manifest.json"]=file_sha(packed)
    require(files==expected,"INSTALLED_BYTES_DO_NOT_MATCH_RELEASE")
    require(fingerprint_tree(launcher.parent)=={"cmd_CAD2VC.py":file_sha(launcher)},"EXTRA_COMMAND_INSTALLED")
    return files


def install(extracted,slot,version,edition,env):
    path=extracted/"Install-CAD2VC.ps1"
    installed=slot/"已 安装"
    command_dir=slot/"隔离命令"/"My Commands"/"Python 3"
    launcher=command_dir/"cmd_CAD2VC.py"
    argv=[checked_local(WIN_PS),"-NoProfile","-NonInteractive","-File",path,
          "-InstallRoot",installed,"-CommandDirectory",command_dir]
    bad_readme=extracted/"README_INSTALL.md"
    readme_before=bad_readme.read_bytes()
    bad_readme.write_bytes(readme_before+b"TEST_TAMPERING_NEVER_INSTALLED\n")
    try:
        invalid=local_process(argv+["-PlanOnly"],slot,env,75)
        require(invalid.returncode!=0 and not installed.exists() and not command_dir.exists(),
                "INSTALLER_ACCEPTED_TAMPERED_MEMBER")
    finally:
        bad_readme.write_bytes(readme_before)
    plan=local_process(argv+["-PlanOnly"],slot,env,75)
    require(plan.returncode==0 and f"PLAN_OK VC={version} edition={edition}".encode() in plan.stdout
            and not installed.exists() and not command_dir.exists(),"INSTALL_PLAN_GATE")

    command_dir.mkdir(parents=True)
    needle=b"# User-owned command sentinel; do not overwrite.\r\n"
    launcher.write_bytes(needle)
    refused=local_process(argv,slot,env,75)
    require(refused.returncode!=0 and launcher.read_bytes()==needle and not installed.exists(),
            "INSTALLER_REPLACED_FOREIGN_COMMAND")
    launcher.unlink()
    ran=local_process(argv,slot,env,75)
    require(ran.returncode==0 and f"INSTALL_OK VC={version} edition={edition}".encode() in ran.stdout,
            "INSTALLER_EXIT")
    verified=verify_installed(extracted,installed,launcher)
    old_launcher=file_sha(launcher)
    idempotent=local_process(argv,slot,env,75)
    require(idempotent.returncode==0 and verified==verify_installed(extracted,installed,launcher)
            and file_sha(launcher)==old_launcher,"INSTALL_IDEMPOTENCY")
    return installed,launcher,verified


def verified_fixtures(folder):
    archive=checked_local(REPO/"benchmarks"/"out"/OLD,True)
    report=archive/"report.json"
    require(file_sha(report)==OLD_SHA,"WAVE3_ORACLE_HASH")
    original=json.loads(report.read_bytes())
    folder.mkdir()
    for alias in sorted({r[0] for r in CASES}):
        base=archive/"fixtures"
        dxf=base/(alias+".dxf")
        labels=json.loads((base/(alias+".labels.json")).read_bytes())
        golden=archive/alias/"blueprint.v1.json"
        current=json.loads(golden.read_bytes())
        require(labels["inputSha256"]==file_sha(dxf)==current["source"]["sha256"],"FIXTURE_LABEL_BINDING")
        (folder/(alias+".dxf")).write_bytes(dxf.read_bytes())
        (folder/(alias+".golden.json")).write_bytes(golden.read_bytes())
    db=archive/"synthetic-topview.sqlite"
    require(file_sha(db)==original["syntheticTopviewDbSha256"],"SYNTHETIC_CATALOG_HASH")
    (folder/db.name).write_bytes(db.read_bytes())
    return {"pinnedTruthReportSha256":OLD_SHA,"namedFixtures":len({r[0] for r in CASES}),
            "syntheticCatalogSha256":file_sha(db)}


def exercise(args,report_home):
    static=audit_dist(args.dist,args.engine_sha,args.catalog_sha)
    aggregate=checked_local(args.dist/"PACKAGES_MANIFEST.json")
    meta=read_json(aggregate.read_bytes(),"QA_COHORT")
    engine_sha=args.engine_sha.lower()
    profile=args.release_profile
    require(meta.get("releaseProfile","006")==profile and (profile=="006" or "sourceCohortSha256" in meta),
            "WRONG_RELEASE_PROFILE")
    cohort=stage_cohort(args.dist,engine_sha,profile) if "sourceCohortSha256" in meta else None
    (report_home/"static.json").write_text(json.dumps(static,sort_keys=True,indent=2)+"\n",encoding="utf-8")
    python=[(checked_local(args.python311),"3.11.6"),(checked_local(args.python314),"3.14.7")]
    local_temp=checked_local(tempfile.gettempdir(),True)
    require(local_temp.drive and not str(local_temp).startswith(chr(92)*2),"TEMP_NOT_LOCAL")
    scope=Path(tempfile.mkdtemp(dir=local_temp,prefix="CAD2VC-W5-"))
    require(checked_local(scope,True).parent==local_temp and scope.name.startswith("CAD2VC-W5-")
            and not scope.is_relative_to(REPO),"TEMP_OUTSIDE_CHECKOUT")
    results=[]
    try:
        fixture_dir=scope/"冻结 合成图"
        truth=verified_fixtures(fixture_dir)
        for package in static["packages"]:
            version,edition=package["vcVersion"],package["edition"]
            slot=scope/f"版本 {version} {edition}"
            slot.mkdir()
            unpacked=slot/"原始 ZIP 解压"
            support=slot/"独立校验"
            support.mkdir()
            for name in QA_SUPPORT:
                (support/name).write_bytes((REPO/"benchmarks"/name).read_bytes())
            archive=checked_local(args.dist/package["name"])
            extract(archive,edition,package["sha256"],unpacked)
            env=isolated_env(slot)
            installed,launcher,verified=install(unpacked,slot,version,edition,env)
            runtime_proof=actual_standalone(installed,slot,env,profile)
            print(f"INSTALL_PASS {version} {edition}",flush=True)
            for executable,exact_version in python:
                what=f"{version}-{edition}-{exact_version}"
                child_output=slot/("独立运行 "+exact_version)
                cmd=[executable,"-B","-I",support/"w5_runtime.py","--installed",installed,
                     "--fixtures",fixture_dir,"--output",child_output,"--launcher",launcher,
                     "--version",version,"--edition",edition,"--engine-sha",args.engine_sha.lower(),
                     "--catalog-sha",args.catalog_sha.lower(),"--python-version",exact_version]
                proc=local_process(cmd,slot,env,360)
                if proc.returncode:
                    fail=proc.stderr.decode("utf-8",errors="replace").replace(str(scope),"[QA-TEMP]")
                    fail=fail.replace(str(REPO),"[CHECKOUT]")
                    (report_home/(what+".failure.log")).write_text(fail,encoding="utf-8")
                    raise AuditError("INSTALLED_RUNTIME_FAILED_"+what)
                payload=json.loads(proc.stdout)
                verify_case(payload,(version,edition,exact_version),engine_sha)
                (report_home/(what+".json")).write_bytes(proc.stdout)
                require(verify_installed(unpacked,installed,launcher)==verified,"RUNTIME_TOUCHED_INSTALL")
                results.append({"target":version,"edition":edition,"python":exact_version,
                                "evidenceSha256":hashlib.sha256(proc.stdout).hexdigest(),
                                "catalogRows":payload["catalog"]["count"],"cases":payload["caseCount"],
                                "clearedManaged":payload["clearedManagedCount"],
                                "standaloneExe":runtime_proof,
                                "eachAssetModelMockOnly":True})
                print(f"INSTALLED_RUNTIME_PASS {what} cases={payload['caseCount']}",flush=True)
        require(len(results)==8,"INCOMPLETE_TARGET_MATRIX")
        require(file_sha(aggregate)==static["manifestSha256"],"QA_SET_CHANGED")
        if cohort is not None:
            require(stage_cohort(args.dist,engine_sha,profile)==cohort,"QA_COHORT_CHANGED")
        return {"schema":"cad2vc-release-runtime-audit.v1","audit":"PASS","outOfCheckout":True,
                "sourceCohortSha256":cohort,"engineSha256":engine_sha,"releaseProfile":profile,
                "manifestSha256":static["manifestSha256"],"staticSha256":file_sha(report_home/"static.json"),
                "actualFourInstalls":4,"testedTargetRuntimes":8,"charsetAndSpaces":True,"results":results,
                "fixtureAuthority":truth,"networkDownloadsRequested":0,"networkDenyEnforced":False,
                "installerSafety":["TAMPER_REJECTED","PLAN_NO_SIDE_EFFECT","FOREIGN_COMMAND_PRESERVED",
                                   "BIT_EXACT_LOCAL_INSTALL","IDEMPOTENT"],
                "installedCatalogModified":False,"externalCatalogSourceReadInThisHarness":False,
                "nativeVcGui":"NOT_RUN","nativeVcmxMesh":"NOT_RUN","privateDwg":"NOT_RUN","ai":"NOT_RUN"}
    finally:
        require(checked_local(scope,True).parent==local_temp and scope.name.startswith("CAD2VC-W5-")
                and not scope.is_relative_to(REPO),"CLEANUP_ROOT_OUTSIDE_TEMP")
        no_reparse_tree(scope)
        shutil.rmtree(scope)


def main(argv=None):
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--python311",type=Path,required=True)
    parser.add_argument("--python314",type=Path,required=True)
    parser.add_argument("--dist",type=Path,required=True)
    parser.add_argument("--engine-sha",required=True)
    parser.add_argument("--catalog-sha",required=True)
    parser.add_argument("--run",required=True)
    parser.add_argument("--release-profile",choices=("006","007","008","009","010","011","012","013","014","015","016","017","018","019","020","021","022"),default="006")
    args=parser.parse_args(argv)
    require(os.name=="nt" and re.fullmatch(r"[A-Za-z0-9_-]{1,80}",args.run) is not None,
            "WRONG_ENVIRONMENT_OR_RUN_ID")
    if args.release_profile in ("008","009","010","011","012","013","014","015","016","017","018","019","020","021","022"):
        profile=args.release_profile
        lane=re.fullmatch(r"cad2vc-"+profile+r"-qa-([A-Za-z0-9_-]{1,32})",args.run)
        require(lane is not None,"WRONG_"+profile+"_RUN_ID")
        require(checked_local(args.dist,True)==out_dir(lane.group(1),"stage",profile),
                "WRONG_"+profile+"_STAGED_SET")
    report_home=checked_local(REPO/"benchmarks"/"out",True)/args.run
    report_home.mkdir()
    try:
        report=exercise(args,report_home)
    except (AuditError,ValueError,OSError,subprocess.SubprocessError,zipfile.BadZipFile) as exc:
        print("WAVE5_AUDIT_FAIL "+(str(exc) if isinstance(exc,AuditError) else type(exc).__name__),file=sys.stderr)
        return 1
    p=report_home/"report.json"
    p.write_text(json.dumps(report,sort_keys=True,indent=2)+"\n",encoding="utf-8")
    print("WAVE5_AUDIT_PASS SHA256="+file_sha(p))
    return 0


if __name__=="__main__":
    raise SystemExit(main())
