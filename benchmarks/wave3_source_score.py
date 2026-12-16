"""Hazard probes for incomplete sources and mixed-confidence parameter geometry."""
from __future__ import annotations

import math

from score_blueprint import COMMITTED, ROOMS, ValidationError, validate
from volume3 import area, box_polygon, clip, own_intersections, solid



def source_assembly_coherent(blueprint):
    src=blueprint["source"]
    a=blueprint.get("assembly3d")
    if not isinstance(a,dict) or a.get("version")!="assembly3d.v1" or a.get("scope")!="BLUEPRINT_PARAMETER_ENVELOPES":
        raise ValidationError("source/assembly evidence is absent or has wrong contract")
    if src.get("coverage") not in ("PARTIAL","COMPLETE") or a.get("inputCoverage")!=src["coverage"]:
        raise ValidationError("assembly3d.inputCoverage contradicts source coverage")
    ledger=src.get("lossCounts")
    if not isinstance(ledger,dict) or any(type(q) is not int or q<0 for q in ledger.values()):
        raise ValidationError("source loss counts must be explicit non-negative integers")
    has_loss=any(ledger.values())
    if (src["coverage"]=="PARTIAL")!=has_loss:
        raise ValidationError("source coverage contradicts source-loss ledger")
    if not has_loss:
        return a
    if (a.get("status")!="PARTIAL" or a.get("automatic3dPlacementAllowed") is not False
        or "threeDimensionalClashes" not in a or a["threeDimensionalClashes"] is not None
        or "committedClashes" not in a or a["committedClashes"] is not None
        or not isinstance(a.get("diagnostics"),list) or "INCOMPLETE_SOURCE" not in a["diagnostics"]):
        raise ValidationError("incomplete source cannot authorize auto placement or a numeric global 3D count")
    return a


def verify_partial_case(blueprint,truth,a):
    request=truth["sourceHold"]
    missing=request["atLeastLoss"]
    findings=[]
    if a.get("inputCoverage")!="PARTIAL" or blueprint["source"]["lossCounts"].get(missing,0)<=0:
        findings.append("exact authored source failure not reported")
    if any(r["status"] in COMMITTED for c in (*ROOMS,"groups") for r in blueprint[c]):
        findings.append("committed status leaked through a partial source")
    parts=[solid(s) for s in a["volumes"]]
    if request["localMeasuredWallRemains"]:
        if (not any(r["status"]=="ASSUMED_PREVIEW" for r in blueprint["walls"])
            or not any(s.role=="wall_body" and s.status=="ASSUMED_PREVIEW" for s in parts)):
            findings.append("lost the known local preview while withholding global judgment")
    elif parts:
        findings.append("unitless drawing fabricated mm-scale material")
    return {"badge":"PASS" if not findings else "BLOCK","expectedLoss":missing,
            "actualLossCounts":blueprint["source"]["lossCounts"],"coverage":a["inputCoverage"],
            "assemblyStatus":a["status"],"automatic3dPlacementAllowed":a["automatic3dPlacementAllowed"],
            "global3DClashes":a["threeDimensionalClashes"],"committed3DClashes":a["committedClashes"],
            "localPreviewSolidCount":len(parts),"defects":findings}


def verify_mixed_case(blueprint,truth,a):
    fixture=truth["mixedConfidence"]
    findings=[]
    planned_start,planned_end=fixture["plannedStartMm"],fixture["plannedEndMm"]
    width=fixture["widthMm"]
    floor,roof=fixture["zRangeMm"]
    def signed_host(row):
        u,v=row["startMm"],row["endMm"]
        return min(max(math.dist(u,planned_start),math.dist(v,planned_end)),
                   max(math.dist(v,planned_start),math.dist(u,planned_end))) <= .10
    hosts=[w for w in blueprint["walls"] if signed_host(w) and abs(w["thicknessMm"]-width)<=.05]
    if len(hosts)!=1:
        findings.append("measured wall did not retain signed source centerline and thickness")
    if fixture["previewSource"]=="single_wall":
        present=any(w["status"]=="ASSUMED_PREVIEW" and w["sourceKind"].startswith("single_line")
                    and min(math.dist(w["startMm"],planned_end),math.dist(w["endMm"],planned_end))<.10
                    for w in blueprint["walls"])
    else:
        at=fixture["previewCenterMm"]
        present=any(c["status"]=="ASSUMED_PREVIEW" and c.get("embeddedInWall") is True
                    and math.dist(c["centerMm"],at)<.1 for c in blueprint["columns"])
    if not present:
        findings.append("draft source did not reach the actual cross-confidence interface")
    if (a.get("status")!="ASSESSED" or a.get("inputCoverage")!="COMPLETE"
        or a.get("automatic3dPlacementAllowed") is not False
        or "CONFIDENCE_INTERFACE_UNRESOLVED" not in a.get("diagnostics",())):
        findings.append("draft conflict did not explicitly hold automatic parameter assembly")
    parts=[solid(v) for v in a["volumes"]]
    measured_pairs=own_intersections(parts)
    by_id={p.id for p in parts}
    declared={tuple(sorted((q["a"],q["b"]))) for q in a["clashes"]
              if q["a"] in by_id and q["b"] in by_id and q["a"]!=q["b"]}
    if (declared!=measured_pairs or a.get("threeDimensionalClashes")!=len(measured_pairs)
            or len(declared)!=len(a["clashes"])
            or a.get("committedClashes")!=0):
        findings.append("mixed-provenance retained clashes are not correctly reported")
    measured=None
    if len(hosts)==1:
        head=hosts[0]
        if head["status"]!="ASSUMED_PREVIEW":
            findings.append("measured wall retained loadable authority across an unresolved confidence interface")
        center=[(p+q)/2 for p,q in zip(planned_start,planned_end,strict=True)]
        model=box_polygon(center,math.dist(planned_start,planned_end),width,
                          math.degrees(math.atan2(planned_end[1]-planned_start[1],planned_end[0]-planned_start[0])))
        expected=abs(area(model))*(roof-floor)
        matches=[p for p in parts if p.owner==head["id"] and p.role=="wall_body"]
        if not matches or any(p.status!="ASSUMED_PREVIEW" for p in matches):
            findings.append("held wall solid does not preserve its auditable preview identity")
        volumes=[(p,p.z1-p.z0) for p in matches]
        whole=sum(abs(area(p.polygon))*h for p,h in volumes)
        common=sum(sum(abs(area(clip(triangle,model))) for triangle in p.triangles)
                   * max(0,min(p.z1,roof)-max(p.z0,floor)) for p,h in volumes)
        measured={"expectedVolumeMm3":expected,"declaredBodyUnionWithoutSelfClashesMm3":whole,
                  "volumeInsideExactAuthoredPrismMm3":common}
        if (not math.isclose(whole,expected,abs_tol=1.0,rel_tol=1e-11)
            or not math.isclose(common,expected,abs_tol=1.0,rel_tol=1e-11)
            or own_intersections(matches)):
            findings.append("draft geometry extended, carved, or duplicated the measured wall prism")
    return {"badge":"PASS" if not findings else "BLOCK","coverage":a.get("inputCoverage"),
            "assemblyStatus":a.get("status"),"automatic3dPlacementAllowed":a.get("automatic3dPlacementAllowed"),
            "mixedConflictKind":fixture["previewSource"],"draftWasPresent":present,
            "measuredPrism":measured,"retainedProvisionalClashes":len(measured_pairs),"defects":findings}


def score_source_probe(blueprint,truth,schema,*,alias,artifact_root):
    validate(blueprint,schema,source_sha=truth["inputSha256"],source_label=alias,artifact_root=artifact_root)
    a=source_assembly_coherent(blueprint)
    if "sourceInfo" in truth:
        info=truth["sourceInfo"]
        src=blueprint["source"]
        walls=[w for w in blueprint["walls"] if w["status"]=="VERIFIED"]
        ok=(src.get("infoCounts",{}).get(info,0)>0 and src.get("lossCounts")=={} and
            src.get("fatalLossCounts")=={} and a["inputCoverage"]=="COMPLETE" and a["status"]=="ASSESSED"
            and a["automatic3dPlacementAllowed"] is True and a["committedClashes"]==0 and len(walls)==1
            and any(v["role"]=="wall_body" and v["status"]=="VERIFIED" and v["ownerId"]==walls[0]["id"]
                    for v in a["volumes"]))
        return {"badge":"PASS" if ok else "BLOCK","expectedInfo":info,"actualInfoCounts":src.get("infoCounts"),
                "coverage":a["inputCoverage"],"automatic3dPlacementAllowed":a["automatic3dPlacementAllowed"],
                "defects":[] if ok else ["benign item lost a measured wall or pollutes the source loss ledger"]}
    if "sourceHold" in truth:
        return verify_partial_case(blueprint,truth,a)
    return verify_mixed_case(blueprint,truth,a)
