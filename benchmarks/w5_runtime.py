"""Launched with -I from copied QA files, never from the source checkout."""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import runpy
import sqlite3
import subprocess
import sys
import time
from types import ModuleType, SimpleNamespace
from unittest.mock import patch
from xml.etree import ElementTree


CASES=(
    ("wall-and-door","default",8),
    ("w2-opening-gallery","default",58),
    ("w3-junctions-column","default",12),
    ("w3-fence-3370","default",33),
    ("ambiguous-anonymous","default",0),
    ("w3-source-no-units","default",0),
    ("w3-source-xref-loss","default",0),
    ("w3-equipment-pose-gates","default",None),
    ("w3-equipment-pose-gates","fixture",6),
    ("w3-deliberately-interfering-solids","fixture",0),
)


def digest(p):
    with p.open("rb") as f:
        return hashlib.file_digest(f,"sha256").hexdigest()


def same_coordinates(blueprint,golden):
    for key in ("walls","columns","fences","openings","equipment","assembly3d"):
        assert blueprint[key]==golden[key],key


def place_and_clear(audit,path,raw):
    registered=[]
    b,ce,p,pe,hu,s,mesh=audit._production_modules()
    def retain(placement,*args,**kwargs):
        session=s(placement,*args,**kwargs)
        host=placement.host
        registered.append((session,host,host.snapshot_originals()))
        return session
    # Reuse the independent placement/mesh oracle, then act on that same
    # actual installed Session, not a new mock with a trivially empty scene.
    with patch.object(audit,"_production_modules",return_value=(b,ce,p,pe,hu,retain,mesh)):
        observed=audit.one_session(path,raw)
    assert len(registered)==1
    session,host,before=registered[0]
    preclear=len(host.generated)
    assert preclear==observed["created"]
    assert session.clear()==preclear and not host.generated and session.clear()==0
    host.assert_originals(before)
    assert not any(e[0]=="delete" and e[1] in {host.user.handle,host.foreign_marked.handle}
                   for e in host.events)
    observed.update(clearedManaged=preclear,originalsPreserved=2,clearIdempotent=True)
    return observed


def no_catalog_journals(path):
    assert not any(path.with_name(path.name+suffix).exists() for suffix in ("-wal","-shm","-journal"))


def catalog_proof(path,edition,expected_sha):
    if edition=="Lite":
        assert path is None
        return {"count":0,"mode":"NO_CATALOG","sha256":None}
    assert path.is_file() and digest(path)==expected_sha
    no_catalog_journals(path)
    with sqlite3.connect(path.as_uri()+"?mode=ro&immutable=1",uri=True) as db:
        assert db.execute("PRAGMA quick_check").fetchall()==[("ok",)]
        assert db.execute("SELECT count(*) FROM l1_index").fetchone()==(4311,)
        assert db.execute("SELECT count(*) FROM l2_vectors").fetchone()==(4311,)
        assert db.execute("SELECT COUNT(DISTINCT vcid) FROM l1_index").fetchone()==(4311,)
        assert db.execute("SELECT count(*) FROM l1_index JOIN l2_vectors USING(vcid,revision,detailed_revision)").fetchone()==(4311,)
    no_catalog_journals(path)
    assert digest(path)==expected_sha
    return {"count":4311,"mode":"SQLITE_IMMUTABLE_READ_ONLY","sha256":expected_sha}


def installed_launcher(launcher,installed_pkg,version):
    """The actual installed bootstrap registers the product using a fake VC command API."""
    native=ModuleType("vcCore")
    events=[]
    cmd=SimpleNamespace(FolderPath=str(launcher.parent),Name=None,
                        addMenuItem=lambda *a,**kw:events.append(("menu",a,kw)))
    native.getCommand=lambda:cmd
    native.getApplication=lambda:None
    with patch.dict(sys.modules,{"vcCore":native}):
        module=runpy.run_path(str(launcher))
        g=module["OnInit"].__globals__
        assert Path(g["CAD2VC_PLUGIN_ROOT"]).resolve()==installed_pkg

        class PanelStub:
            def __init__(self,root,app):
                assert root==installed_pkg and app is None
            def show(self):
                events.append(("show",))
        g["Panel"]=PanelStub
        module["OnInit"]()
        module["OnExecute"]()
    assert cmd.Name=="cmd_CAD2VC" and events[0][0]=="menu" and events[1]==("show",)
    assert events[0][1][0]=="VcTabHome/Python3" and events[0][2]["iconPath"]==str(installed_pkg/"icon_cad2vc.svg")
    source=launcher.read_text(encoding="utf-8")
    assert f"managed launcher for VC {version}," in source
    return "MOCK_NATIVE_COMMAND_REGISTRATION_PASS"


def identify_slices(bp,home):
    found=[]
    for issue,row in bp.issues.items():
        if row.get("svgSliceRelPath") is None:
            continue
        path=bp.slice(issue)
        assert path.resolve().is_relative_to(home)
        root=ElementTree.fromstring(path.read_bytes())
        assert root.tag=="{http://www.w3.org/2000/svg}svg"
        assert tuple(map(float,root.attrib.get("viewBox","").split()))==(-7500.0,-7500.0,15000.0,15000.0)
        found.append(issue)
    return len(found)


def main(argv=None):
    parser=argparse.ArgumentParser(description=__doc__)
    for x in ("installed","fixtures","output","launcher"):
        parser.add_argument("--"+x,required=True,type=Path)
    parser.add_argument("--version",choices=("5.1","5.2"),required=True)
    parser.add_argument("--edition",choices=("Full","Lite"),required=True)
    parser.add_argument("--catalog-sha",required=True)
    parser.add_argument("--engine-sha",required=True)
    parser.add_argument("--python-version",required=True)
    args=parser.parse_args(argv)
    assert sys.flags.isolated==1 and sys.flags.dont_write_bytecode==1
    assert ".".join(map(str,sys.version_info[:3]))==args.python_version

    installed=args.installed.resolve(strict=True)
    pkg=installed/"vc_plugin"
    support=Path(__file__).resolve().parent
    # The only additional directories are this fresh test copy and install root.
    assert installed.parent==support.parent and Path.cwd().resolve()==args.output.resolve().parent
    sys.path[0:0]=[str(installed),str(support)]
    import vc_plugin
    from vc_plugin import engine_runner
    import w4_eval as placement_audit
    assert Path(vc_plugin.__file__).resolve().parent==pkg
    assert Path(engine_runner.__file__).resolve().parent==pkg
    assert installed_launcher(args.launcher,pkg,args.version)=="MOCK_NATIVE_COMMAND_REGISTRATION_PASS"

    apphost=pkg/"bin"/"CAD2VC.exe"
    assert engine_runner.discover_engine(pkg)==(str(apphost),) and digest(apphost)==args.engine_sha
    catalog=engine_runner.discover_topview(pkg)
    proof=catalog_proof(catalog,args.edition,args.catalog_sha)
    fixture_db=args.fixtures/"synthetic-topview.sqlite"
    cases=[]
    svg_count=0
    args.output.mkdir()
    for alias,mode,expected in CASES:
        home=args.output/(alias+" "+mode)
        home.mkdir()
        raw_file=args.fixtures/(alias+".dxf")
        drawing=home/"图纸 样本.dxf"
        drawing.write_bytes(raw_file.read_bytes())
        expected_sha=digest(raw_file)
        assert digest(drawing)==expected_sha
        job=engine_runner.EngineJob(drawing,home,pkg,topview_db=fixture_db if mode=="fixture" else None,timeout=60)
        calls=[]
        start=subprocess.Popen

        def launch(cli,*a,**k):
            assert not a and cli[0]==str(apphost) and cli[1]=="recognize" and k["shell"] is False
            assert Path(k["cwd"]).resolve().is_relative_to(home)
            allowed_catalog=fixture_db if mode=="fixture" else catalog
            chosen=Path(cli[cli.index("--topview-db")+1]) if "--topview-db" in cli else None
            assert chosen==allowed_catalog
            for label in ("--input","--output","--svg-dir"):
                assert Path(cli[cli.index(label)+1]).resolve().is_relative_to(home)
            env=k["env"]
            assert not any(name.upper() in {"PATH","PYTHONPATH","PYTHONHOME"} for name in env)
            assert Path(env["TEMP"]).resolve()==Path(k["cwd"]).resolve()
            assert Path(env["TMP"]).resolve()==Path(k["cwd"]).resolve()
            assert env["DOTNET_CLI_TELEMETRY_OPTOUT"]=="1"
            calls.append({"selfContainedApphost":True,"explicitCatalog":mode=="fixture",
                          "argContainsCatalog":chosen is not None,"isolatedProcessEnv":True})
            return start(cli,**k)

        with patch.object(engine_runner.subprocess,"Popen",side_effect=launch):
            job.start()
            deadline=time.monotonic()+68
            try:
                bp=job.poll()
                while bp is None and time.monotonic()<deadline:
                    time.sleep(.025)
                    bp=job.poll()
                assert bp is not None
            finally:
                if job.running:
                    job.cancel()
                    finish=time.monotonic()+12
                    while job.running and time.monotonic()<finish:
                        time.sleep(.025)
                assert not job.running
        assert len(calls)==1 and digest(drawing)==expected_sha
        rpath=Path(bp.path)
        assert rpath.resolve().is_relative_to(home) and not (rpath.parent/"source.dxf").exists()
        raw=json.loads(rpath.read_bytes())
        assert raw["source"]["sha256"]==expected_sha
        if expected is not None:
            golden=json.loads((args.fixtures/(alias+".golden.json")).read_bytes())
            assert golden["source"]["sha256"]==expected_sha
            same_coordinates(raw,golden)
        m=place_and_clear(placement_audit,rpath,raw)
        if expected is not None:
            assert m["created"]==expected,(alias,mode,m["created"],expected)
        if alias=="w3-equipment-pose-gates" and mode=="fixture":
            assert m["assetInstances"]==6 and m["catalogLoads"]==1 and m["catalogClones"]==5
        if alias=="w3-equipment-pose-gates" and mode=="default":
            assert not raw["equipment"] and m.get("assetInstances",0)==0,(
                "a deliberately synthetic, unlabeled catalog identity must not be cast as a real official asset",
                args.edition)
        if alias=="w3-deliberately-interfering-solids":
            assert not m["autoAllowed"]
            assert raw["assembly3d"]["threeDimensionalClashes"]>=1
        n=identify_slices(bp,home)
        svg_count+=n
        cases.append({"case":alias,"catalogMode":mode,"sourceSha256":expected_sha,"matchedFrozenTruth":expected is not None,
                      "mockPlacement":m,"svg15m":n,"spawnProof":calls[0]})
    if catalog is not None:
        assert catalog_proof(catalog,args.edition,args.catalog_sha)==proof
    assert svg_count>0
    summary={"scope":"ISOLATED_INSTALLED_PACKAGE_HEADLESS","vcVersion":args.version,"edition":args.edition,
             "pythonRuntime":args.python_version,"catalog":proof,"engineSha256":digest(apphost),
             "caseCount":len(cases),"cases":cases,"svg15mCount":svg_count,
             "clearedManagedCount":sum(r["mockPlacement"]["clearedManaged"] for r in cases),"status":"PASS",
             "nativeVcGui":"NOT_RUN","nativeVcmxMeshes":"NOT_RUN","networkBlocking":"NOT_ENFORCED"}
    print(json.dumps(summary,ensure_ascii=True,sort_keys=True))
    return 0


if __name__=="__main__":
    raise SystemExit(main())
