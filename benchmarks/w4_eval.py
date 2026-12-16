"""Offline Wave 4 integration against the immutable Wave 3 CLI receipts."""
from __future__ import annotations

import argparse
from collections import Counter
import hashlib
import math
from pathlib import Path
import re
import shutil
import sys
import time

from fixtures import write_json
from score_blueprint import read_json
from w4_audit import audit_plugin
from w4_mock import MockHost, MockHud, MockTimer


REPO=Path(__file__).resolve().parents[1]
OUT=REPO/"benchmarks"/"out"
EXPECTED_WAVE3_REPORT_SHA="00b4d1a98e39f33c00817d9f9fb9783e4c103489a3b97847bd80645a93031ae7"
MARKERS=("AutoLayout_Managed","AutoLayout_RunId","AutoLayout_GroupId",
         "AutoLayout_EntityId","AutoLayout_OwnerToken")


def sha(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f,"sha256").hexdigest()


def register_paths(source):
    if not re.fullmatch(r"[A-Za-z0-9_-]{1,100}",source):
        raise ValueError("expected a sanitized bench directory name")
    area=(OUT/source).resolve(strict=True)
    if area.parent!=OUT.resolve(strict=True):
        raise ValueError("immutable fixture folder not contained inside benchmark output")
    report=area/"report.json"
    if sha(report)!=EXPECTED_WAVE3_REPORT_SHA:
        raise ValueError("Wave 3 report seal mismatch")
    data=read_json(report)
    names=[x["caseId"] for x in data["cases"]]
    assert len(names)==19 and len(set(names))==19
    old_names=["w3-deliberately-interfering-solids",*[r["caseId"] for r in data["wave3SourceAndConfidenceNegatives"]]]
    assert len(old_names)==7 and len(set(old_names))==7
    return area,names,old_names


def _production_modules():
    if str(REPO) not in sys.path:
        sys.path.insert(0,str(REPO))
    from vc_plugin.blueprint import Blueprint, ContractError
    from vc_plugin.geometry_host import mesh_for
    from vc_plugin.placement import Placement, PlacementError, HostUnsupported
    from vc_plugin.session import Session
    return Blueprint,ContractError,Placement,PlacementError,HostUnsupported,Session,mesh_for


def stage_receipt(area,alias):
    paths=[area/alias/"blueprint.v1.json",area/"fixtures"/f"{alias}.labels.json"]
    for p in paths:
        if not p.resolve(strict=True).is_relative_to(area):
            raise ValueError("immutable fixture unexpectedly redirected")
    source=read_json(paths[0])
    independently_authored=read_json(paths[1])
    assert source["source"]["sha256"]==independently_authored["inputSha256"]
    return paths[0],source


def _exercise(timer,host):
    assert timer.interval_ms==30, f"wrong cycle {timer.interval_ms!r}"
    t=0
    maxima=0
    while timer.callback is not None:
        t+=1
        assert t<=10000,"mock timer never reached terminal status"
        before=len(host.generated)
        timer.pulse()
        maxima=max(maxima,len(host.generated)-before)
    assert maxima<=8,"timer accumulated more than eight new native roots in one callback"
    return t,maxima


def _pose_expected(row,eq):
    if eq is None:
        x,y=(row["polygonMm"][0] if row.get("polygonMm") is not None else row["circleMm"]["centerMm"])
        return (1.,0.,0.,0.,0.,1.,0.,0.,0.,0.,1.,0.,x,y,row["zMinMm"],1.)
    ox,oy,oz=eq.get("catalogOriginToCenterMm",eq.get("localOffsetMm"))
    a=complex(math.cos(math.radians(eq["yawDeg"])),math.sin(math.radians(eq["yawDeg"])))
    center=complex(*eq["centerMm"])-a*complex(ox,oy)
    return (a.real,a.imag,0.,0.,-a.imag,a.real,0.,0.,0.,0.,1.,0.,
            center.real,center.imag,row["zMinMm"]-oz,1.)


def _minmax(assertion):
    return min(assertion),max(assertion)


def _check_mesh(row,ref):
    p,t=ref.mesh
    ox,oy,oz=ref.matrix[12:15]
    world=[(x+ox,y+oy,z+oz) for x,y,z in p]
    lo,hi=_minmax([z for _,_,z in world])
    assert abs(lo-row["zMinMm"])<1.e-6 and abs(hi-row["zMaxMm"])<1.e-6
    exterior=Counter()
    for triangle in t:
        assert all(0<=i<len(world) for i in triangle) and len(set(triangle))==3
        for a,b in zip(triangle,triangle[1:]+triangle[:1],strict=True):
            exterior[tuple(sorted((a,b)))]+=1
    assert exterior and set(exterior.values())=={2}, "tessellated host mock envelope is not closed"
    if "polygonMm" in row:
        expected={tuple(round(q,6) for q in uv) for uv in row["polygonMm"]}
        got={(round(x,6),round(y,6)) for x,y,z in world}
        assert got==expected,"mock host reconstructed different XY points"
        return len(t),None
    circle=row["circleMm"]
    cx,cy=circle["centerMm"]
    radius=circle["radiusMm"]
    points=[(x,y) for x,y,z in world if abs(z-lo)<1.e-8]
    assert 24<=len(points)<=512 and all(abs(math.dist((cx,cy),q)-radius)<1.e-6 for q in points)
    # Use the actual polygon side midpoints rather than the tessellator's angle formula.
    min_distance=min(math.dist((cx,cy),((x+u)/2,(y+v)/2))
        for (x,y),(u,v) in zip(points,points[1:]+points[:1],strict=True))
    delta=radius-min_distance
    assert delta<=.020000001
    return len(t),delta


def _verify_placement(host,raw,expected):
    volumes={v["id"]:v for v in raw["assembly3d"]["volumes"]}
    eqs={r["id"]:r for r in raw["equipment"]}
    actual={}
    roles=Counter()
    families=Counter()
    worst=3e-15
    triangles=0
    round_sagitta=0.
    for ref in host.generated:
        assert ref.visible and set(ref.markers)==set(MARKERS) and ref.markers["AutoLayout_Managed"] is True
        packed=ref.markers["AutoLayout_EntityId"]
        assert packed not in actual and packed in expected
        actual[packed]=ref
        part=volumes[packed]
        eq=eqs.get(part["ownerId"])
        desired=_pose_expected(part,eq)
        worst=max(worst,max(abs(a-b) for a,b in zip(ref.matrix,desired,strict=True)))
        assert worst<.002
        role=part["role"]
        roles[role]+=1
        if eq is not None:
            assert ref.catalog==eq["vcCatalogHint"]
            assert ref.fit_record["id"]==eq["id"] and ref.fit_record["sizeMm"]==eq["sizeMm"]
            families[ref.catalog]+=1
        else:
            count,sag=_check_mesh(part,ref)
            triangles+=count
            round_sagitta=max(round_sagitta,sag or 0.)
    assert set(actual)==set(expected)
    assert len({r.markers["AutoLayout_RunId"] for r in actual.values()})<=1
    assert all(r.markers["AutoLayout_GroupId"]==g for key,g in expected.items() for r in (actual[key],))
    counts=Counter(e[0] for e in host.events)
    assert counts["load"]==len(families) and counts["clone"]==sum(n-1 for n in families.values())
    return {"roles":dict(roles),"assetInstances":sum(families.values()),"catalogLoads":counts["load"],
            "catalogClones":counts["clone"],"maxMatrixErrorMmOrDirection":worst,
            "meshTriangles":triangles,"maxCylinderSagittaMm":round_sagitta}


def one_session(path,raw):
    B,CE,P,PE,HU,S,mesh=_production_modules()
    host=MockHost(mesh=mesh,unsupported=HU)
    timer,hud=MockTimer(),MockHud()
    original=host.snapshot_originals()
    session=S(P(host),timer=timer,hud=hud)
    session.load(path,expected_sha=raw["source"]["sha256"])
    asm=raw["assembly3d"]
    rows={r["id"]:r for cls in ("walls","columns","fences","openings","equipment") for r in raw[cls]}
    verified={}
    for b in asm["volumes"]:
        if b["status"]!="VERIFIED":
            continue
        owner=rows[b["ownerId"]]
        g=owner.get("groupId") or rows[owner["hostId"]]["groupId"]
        verified[b["id"]]=g
    allowed=(asm["automatic3dPlacementAllowed"] is True and asm["inputCoverage"]=="COMPLETE"
             and asm["status"]=="ASSESSED" and asm["committedClashes"]==0 and bool(verified)
             and not any(i["severity"]=="RED" and i.get("groupId") is None for i in raw["issues"]))
    rejected=False
    try:
        token=session.place_verified()
    except (CE,PE,ValueError,RuntimeError):
        rejected=True
    assert host.generated==[] and host.events==[], "host touched before the first timer pulse"
    if not allowed:
        assert (rejected or token is False or not timer.callback) and timer.callback is None
        assert host.generated==[]
        host.assert_originals(original)
        return {"autoAllowed":False,"created":0,"blockedOrNoOp":True}
    assert not rejected and timer.callback is not None
    ticks,max_batch=_exercise(timer,host)
    placements=_verify_placement(host,raw,verified)
    assert hud.updates and hud.closes>=1
    assert all(type(done) is int and type(total) is int and 0<=done<=total for _,done,total in hud.updates)
    assert any(done==total==len(verified) for _,done,total in hud.updates)
    host.assert_originals(original)
    return {"autoAllowed":True,"created":len(verified),"timerPulses":ticks,
            "maxNewComponentsPerTick":max_batch,**placements}


def actual_engine_roundtrip(dest,source,engine_package,*,dll_only):
    if str(REPO) not in sys.path:
        sys.path.insert(0,str(REPO))
    from vc_plugin.engine_runner import EngineJob
    original=source/"fixtures"/"wall-and-door.dxf"
    chinese=dest/("DLL 中文端到端" if dll_only else "EXE 中文端到端")
    chinese.mkdir()
    input=chinese/"国际布局 合成 & 测试.dxf"
    shutil.copyfile(original,input)
    package=Path(engine_package)
    if dll_only:
        isolated=chinese/"仅 DLL 引擎"
        isolated.mkdir()
        for filename in ("CAD2VC.dll","CAD2VC.deps.json","CAD2VC.runtimeconfig.json","ACadSharp.dll"):
            shutil.copyfile(package/filename,isolated/filename)
        package=isolated
    binary=package/("CAD2VC.dll" if dll_only else "CAD2VC.exe")
    job=EngineJob(input,chinese,package,engine=binary,timeout=45)
    job.start()
    deadline=time.monotonic()+50
    loops=0
    result=None
    try:
        while time.monotonic()<deadline:
            loops+=1
            result=job.poll()
            if result is not None:
                break
            time.sleep(.035)
        else:
            raise AssertionError("asynchronous C# recognition did not finish")
        report=Path(result.path)
        assert report.resolve(strict=True).is_relative_to(chinese.resolve(strict=True))
        assert report.parent.name.startswith("cad2vc-") and not (report.parent/"source.dxf").exists()
        digest=sha(input)
        bp=read_json(report)
        assert bp["source"]["sha256"]==digest==sha(original)
        placement=one_session(report,bp)
        return {"discovery":"DLL" if dll_only else "EXE","inputSha256":digest,"blueprintSha256":sha(report),
                "apiPollsUntilCompletion":loops,"recognizedFromChinesePath":True,"verifiedPlacement":placement}
    finally:
        if result is None:
            job.cancel()


def main(argv=None):
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source",default="dot-wave3-source-final")
    parser.add_argument("--run",required=True)
    parser.add_argument("--engine-dir",type=Path,default=REPO/"engine"/"bin"/"Release"/"net8.0")
    parser.add_argument("--skip-engine",action="store_true",help="compatibility-only replays; no new child engine")
    args=parser.parse_args(argv)
    if not re.fullmatch(r"[A-Za-z0-9_-]{1,100}",args.run):
        raise ValueError("unsafe local run id")
    out=OUT/args.run
    out.mkdir(parents=True,exist_ok=False)
    area,positives,negatives=register_paths(args.source)
    static=audit_plugin(REPO/"vc_plugin")
    cases=[]
    failed=[]
    for alias in positives+negatives:
        path,raw=stage_receipt(area,alias)
        try:
            score=one_session(path,raw)
            if alias in negatives and score["autoAllowed"]:
                raise AssertionError("known signed negative authorized placement")
            cases.append({"caseId":alias,"wave3BlueprintSha256":sha(path),**score,"result":"PASS"})
        except Exception as e:
            failed.append(alias)
            cases.append({"caseId":alias,"result":"FAIL","type":type(e).__name__,"reason":str(e)})
    engine=[]
    if not args.skip_engine:
        for dll_only in (False,True):
            try:
                engine.append(actual_engine_roundtrip(out,area,args.engine_dir,dll_only=dll_only))
            except Exception as e:
                failed.append(f"engine-{'dll' if dll_only else 'exe'}")
                engine.append({"result":"FAIL","type":type(e).__name__,"reason":str(e)})
    measured=[c for c in cases if c["result"]=="PASS"]
    summary={"scope":"OFFLINE_MOCK_NOT_NATIVE_VC","pythonRuntime":sys.version.split()[0],"ast":static,
             "verifiedPlacementBodies":sum(c["created"] for c in measured),
             "baseCases":[c for c in cases if c["caseId"] in positives],
             "negativeCases":[c for c in cases if c["caseId"] in negatives],
             "chineseOfflineRoundtrips":engine,"nativeVcMeshAndViewport":"NOT_RUN",
             "strictMockGate":"PASS" if not failed else "BLOCK","failed":failed}
    write_json(out/"report.json",summary)
    print(f"WAVE4_MOCK {'BLOCK' if failed else 'PASS'} cases={len(measured)}/{len(cases)} "
          f"vc_native=NOT_RUN report={out.relative_to(REPO).as_posix()}/report.json")
    return 2 if failed else 0


if __name__=="__main__":
    raise SystemExit(main())
