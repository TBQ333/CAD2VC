"""Wave 3 scoring: independent installed-envelope evidence, no original-source score drift."""
from __future__ import annotations

from collections import defaultdict
from copy import deepcopy
import math

from score_blueprint import _angle, _number, ValidationError, ROOMS
from volume3 import (CLEARANCE_TOL_MM, clash, inspect_witnesses, own_intersections, solid,
                     witness_solid, xy)
from wave3_source_score import source_assembly_coherent
from wave2_score import score_wave2


MATERIAL = {"walls":"wall_body","columns":"column","fences":"fence_panel",
             "equipment":"equipment"}
READABLE = {"VERIFIED","ASSUMED_PREVIEW"}
FENCE_CAP_MM = 2000


def close(a,b,mm=.04):
    return abs(a-b)<=mm


def pair_identity(pairs, solids_by_id):
    found=set()
    if not isinstance(pairs,list):
        raise ValidationError("assembly3d.clashes is not an explicit list")
    for p in pairs:
        if (not isinstance(p,dict) or p.get("a") not in solids_by_id or p.get("b") not in solids_by_id
                or p["a"]==p["b"]):
            raise ValidationError("assembly3d clash has unknown or repeated solid identity")
        key=tuple(sorted((p["a"],p["b"])))
        if key in found:
            raise ValidationError("duplicate assembly3d clash record")
        found.add(key)
    return found


def _fence_parts(parts, fences, volumes, truth, associated):
    if not isinstance(parts,list):
        raise ValidationError("assembly3d fenceSegments must be explicit (can be empty)")
    findings=[]
    per_rail=defaultdict(list)
    seen=set()
    for q in parts:
        if (not isinstance(q,dict) or not isinstance(q.get("id"),str) or not q["id"] or q["id"] in seen
                or q.get("ownerId") not in fences or type(q.get("keepStartPost")) is not bool
                or type(q.get("keepEndPost")) is not bool):
            raise ValidationError("fence segment has malformed owner, flags or identity")
        seen.add(q["id"])
        spots=(xy(q.get("startMm")),xy(q.get("endMm")))
        per_rail[q["ownerId"]].append((q,spots))
    retained=[]
    for key,rail in fences.items():
        if rail["status"] not in READABLE:
            continue
        a,b=xy(rail["startMm"]),xy(rail["endMm"])
        distance=math.dist(a,b)
        u=((b[0]-a[0])/distance,(b[1]-a[1])/distance)
        def parameter(p):
            return (p[0]-a[0])*u[0]+(p[1]-a[1])*u[1]
        pieces=[]
        for q,points in per_rail.get(key, ()):
            x,y=points
            terms=sorted([parameter(x),parameter(y)])
            if (math.dist(x,y)>FENCE_CAP_MM+.04 or min(terms)<-.05 or max(terms)>distance+.05
                or any(abs((p[0]-a[0])*u[1]-(p[1]-a[1])*u[0])>.04 for p in points)):
                findings.append({"rail":key,"problem":"off-host, nonexact or oversize fence subdivision"})
            if math.dist(x,y)<CLEARANCE_TOL_MM:
                findings.append({"rail":key,"problem":"degenerate fence subsection"})
            if q["keepStartPost"]:
                retained.append((key,x))
            if q["keepEndPost"]:
                retained.append((key,y))
            pieces.append(terms)
        prev=0
        for lo,hi in sorted(pieces):
            if not close(lo,prev):
                findings.append({"rail":key,"problem":"gap or overlap between fence subsections"})
            prev=hi
        if not pieces or not close(prev,distance):
            findings.append({"rail":key,"problem":"subsections failed to reproduce the complete rail"})
        panels=[p for p in volumes if p.role=="fence_panel" and p.owner==key]
        memberships=[]
        for panel in panels:
            if not panel.polygon:
                memberships.append(None)
                continue
            uvals=[parameter(p) for p in panel.polygon]
            contains=[i for i,(lo,hi) in enumerate(pieces) if lo-.04 <= min(uvals) and max(uvals)<=hi+.04]
            memberships.append(contains[0] if len(contains)==1 else None)
        if sorted(v for v in memberships if v is not None)!=list(range(len(pieces))) or None in memberships:
            findings.append({"rail":key,"problem":"every subdivision must have exactly one bound panel solid"})
        for constraint in truth.get("fencePartition3D",()):
            if associated.get(key)!=constraint["id"]:
                continue
            expected=constraint["partitionLengthsMm"]
            actual=sorted([hi-lo for lo,hi in pieces])
            if (not close(distance,constraint["totalMm"]) or len(actual)!=len(expected)
                    or any(not close(x,y) for x,y in zip(actual,expected,strict=True))):
                findings.append({"rail":key,"problem":"authored non-integer fence moduli differ",
                                 "observedSegmentLengthsMm":actual,"expectedSegmentLengthsMm":expected})
    if any(math.dist(a,b)<=.04 for i,(k,a) in enumerate(retained) for _,b in retained[i+1:]):
        findings.append({"problem":"same-anchor fence posts would be mounted twice"})
    for op in truth["openings"]+truth.get("clearanceAttacks",[]):
        for anchor in op.get("postAnchorsMm") or ():
            if sum(math.dist(pos,anchor)<=.04 for _,pos in retained)!=1:
                findings.append({"opening":op["id"],"problem":"a physical safety-gate jamb post was lost or duplicated"})
    solid_posts=[p for p in volumes if p.role=="fence_post" and p.status in READABLE]
    centers=[]
    for p in solid_posts:
        b=p.bounds
        at=((b[0]+b[2])/2,(b[1]+b[3])/2)
        centers.append(at)
        if not any(math.dist(at,pos)<=.04 for _,pos in retained):
            findings.append({"volume":p.id,"problem":"fence post solid has no matching retained anchor"})
    for k,pos in retained:
        if sum(math.dist(pos,at)<=.04 for at in centers)!=1:
            findings.append({"rail":k,"problem":"one retained anchor must correspond to exactly one mounted post solid"})
    return findings


def _aperture_proofs(blueprint, by_owner, parts, truth, associated, aperture_rows):
    errors=[]
    reconstructed=set()
    declarations={}
    if not isinstance(aperture_rows,list):
        raise ValidationError("3D aperture witness list absent")
    for record in aperture_rows:
        owner=record.get("ownerId") if isinstance(record,dict) else None
        if not isinstance(owner,str) or owner in declarations:
            raise ValidationError("duplicate or malformed 3D aperture owner identity")
        declarations[owner]=record
    provided=set(declarations)
    hosts={r["id"]:r for c in ("walls","fences") for r in blueprint[c]}
    for o in blueprint["openings"]:
        if o["status"] not in READABLE:
            continue
        host=hosts[o["hostId"]]
        peer=hosts.get(o.get("peerHostId"))
        base=host.get("elevationMm",0)
        high=min(base+host["heightMm"], (peer.get("elevationMm",0)+peer["heightMm"]) if peer else math.inf)
        sill=o["sillHeightMm"]
        z0=base+sill
        z1=z0+o["clearHeightMm"]
        permit=by_owner.get(o["id"],[])
        sl=[s for s in permit if s.role=="sill"]
        beams=[s for s in permit if s.role=="lintel"]
        known=next((t for t in truth.get("openingEnvelopes3D",()) if t["id"]==associated.get(o["id"])),None)
        if o["kind"]=="safety_gate":
            if sl or beams:
                errors.append({"opening":o["id"],"problem":"fence gate was given a wall sill/lintel"})
        else:
            if o["kind"]=="window" and sill>0:
                if len(sl)!=1 or not close(sl[0].z0,base) or not close(sl[0].z1,z0):
                    errors.append({"opening":o["id"],"problem":"missing or wrong-height window sill"})
            elif sl:
                errors.append({"opening":o["id"],"problem":"solid sill in a zero-sill opening"})
            if high>z1+CLEARANCE_TOL_MM:
                if len(beams)!=1 or not close(beams[0].z0,z1) or not close(beams[0].z1,high):
                    errors.append({"opening":o["id"],"problem":"missing or wrong-height lintel"})
            elif beams:
                errors.append({"opening":o["id"],"problem":"lintel fabricated above the host envelope"})
        if known:
            for role,observed in (("lintel",beams),("sill",sl)):
                raw=known[role]
                if raw and (len(observed)!=1 or not close(observed[0].z0,raw[0]) or not close(observed[0].z1,raw[1])):
                    errors.append({"opening":o["id"],"problem":"independently authored Z limits not realized", "role":role})
                elif raw is None and observed:
                    errors.append({"opening":o["id"],"problem":"unexpected role at an authored opening", "role":role})
        yaw=math.degrees(math.atan2(o["axisMm"][1],o["axisMm"][0]))
        # Exclude tolerance-level nominal contact with jamb, sill and lintel. This
        # tests a complete usable box, not a single ray through one lucky gap.
        aperture=witness_solid({"id":"passage-"+o["id"],"centerMm":o["centerMm"],
            "widthMm":o["clearWidthMm"]-.10,
            "depthMm":max(1,host.get("thicknessMm",80)-.10),
            "zMinMm":z0+.05,"zMaxMm":z1-.05,"yawDeg":yaw})
        published=declarations.get(o["id"])
        if published is None:
            errors.append({"opening":o["id"],"problem":"3D aperture envelope missing"})
        else:
            provided.remove(o["id"])
            if (published.get("hostId")!=o["hostId"] or published.get("peerHostId")!=o.get("peerHostId")
                    or published.get("kind")!=o["kind"]):
                errors.append({"opening":o["id"],"problem":"3D aperture misbound to physical hosts"})
            measured=solid({"id":"declared-"+o["id"],"ownerId":o["id"],"role":"wall_body",
                            "status":o["status"],"polygonMm":published.get("polygonMm"),
                            "zMinMm":published.get("zMinMm"),"zMaxMm":published.get("zMaxMm")})
            if not close(measured.z0,z0,.10) or not close(measured.z1,z1,.10):
                errors.append({"opening":o["id"],"problem":"declared aperture does not cover its clear Z interval"})
            c,s=math.cos(math.radians(yaw)),math.sin(math.radians(yaw))
            origin=o["centerMm"]
            span=[(x-origin[0])*c+(y-origin[1])*s for x,y in measured.polygon]
            if not close(min(span),-o["clearWidthMm"]/2,.10) or not close(max(span),o["clearWidthMm"]/2,.10):
                errors.append({"opening":o["id"],"problem":"3D aperture misstates the clear passage span"})
        obstructed=[s.id for s in parts if clash(s,aperture)]
        if obstructed:
            reconstructed.update((o["id"],id_) for id_ in obstructed)
            errors.append({"opening":o["id"],"problem":"material inside the specified 3D passage",
                           "intrudingVolumes":obstructed})
    if provided:
        errors.append({"problem":"3D apertures cite noneligible or missing openings"})
    return errors,reconstructed


def _assembly(blueprint,truth,associated):
    a=source_assembly_coherent(blueprint)
    if a["inputCoverage"]!="COMPLETE":
        raise ValidationError("a partial input is ineligible for a numeric 3D pass")
    if a.get("status")!="ASSESSED" or not _number(a.get("toleranceMm")) or not close(a["toleranceMm"],CLEARANCE_TOL_MM,.001):
        raise ValidationError("3D survey missing completeness or using a producer-controlled tolerance")
    rows=a.get("volumes")
    if not isinstance(rows,list):
        raise ValidationError("3D volume list absent")
    solids=[solid(row) for row in rows]
    by_id={s.id:s for s in solids}
    if len(by_id)!=len(solids):
        raise ValidationError("duplicated volume identity")
    owners={r["id"]:(c,r) for c in ROOMS for r in blueprint[c]}
    by_owner=defaultdict(list)
    findings=[]
    for primitive in solids:
        source=owners.get(primitive.owner)
        if not source:
            raise ValidationError("3D solid cites unknown placement")
        c,row=source
        roles={
            "walls":{"wall_body"}, "columns":{"column"},"fences":{"fence_post","fence_panel"},
            "openings":{"lintel","sill"},"equipment":{"equipment"},
        }
        if primitive.role not in roles[c] or primitive.status!=row["status"] or row["status"] not in READABLE:
            raise ValidationError("3D solid changes its placement role, eligibility, or proof status")
        by_owner[primitive.owner].append(primitive)
    for k,(c,r) in owners.items():
        if c=="openings" or r["status"] not in READABLE:
            continue
        matches=[p for p in by_owner[k] if p.role==MATERIAL[c]]
        if not matches:
            findings.append({"owner":k,"problem":"assembly geometry missing for a buildable placement"})
            continue
        z=r.get("elevationMm",0)
        high=z+(r["sizeMm"][2] if c=="equipment" else r["heightMm"])
        if c=="fences":
            # Independent Phase 3 generic parameter profile: 100 mm visible clearance
            # at panel top/bottom, but the connected posts span the full 2000 mm frame.
            wrong_z=(any(not close(p.z0,z+100) or not close(p.z1,high-100) for p in matches)
                     or any(p.role=="fence_post" and (not close(p.z0,z) or not close(p.z1,high))
                            for p in by_owner[k]))
        else:
            wrong_z=any(not close(p.z0,z) or not close(p.z1,high) for p in matches)
        if wrong_z:
            findings.append({"owner":k,"problem":"geometry has wrong Z depth or elevation"})
        if c=="columns":
            if r["shape"]=="circle":
                if len(matches)!=1 or not matches[0].circle or not close(matches[0].circle[1],r["widthMm"]/2):
                    findings.append({"owner":k,"problem":"round column wasn't an exact round solid"})
            elif r["shape"]=="h_steel":
                # Test a point well inside one of the two open web bays, not merely
                # width/depth. Flange occupies half-ends but not the quarter-depth bay.
                yaw=math.radians(r["yawDeg"])
                # The authoring library's I/H glyph may be rotated, so require whichever
                # pair of equivalent bays is open, never allow a full solid rectangle.
                x,y=r["centerMm"]
                sample_z=(z+high)/2
                candidates=[
                    (x-math.sin(yaw)*r["depthMm"]*.26,y+math.cos(yaw)*r["depthMm"]*.26),
                    (x+math.cos(yaw)*r["widthMm"]*.26,y+math.sin(yaw)*r["widthMm"]*.26),
                ]
                web_open=any(not any(clash(p,witness_solid({"id":"h-web-void","centerMm":q,
                                 "widthMm":3,"depthMm":3,"zMinMm":sample_z-1,"zMaxMm":sample_z+1}))
                                 for p in matches) for q in candidates)
                if not web_open:
                    findings.append({"owner":k,"problem":"H-section void bays filled by an AABB"})
        if c=="equipment":
            heading=r["yawDeg"]
            if len(matches)!=1:
                findings.append({"owner":k,"problem":"equipment needs one supported 3D envelope"})
            else:
                p=matches[0]
                if not p.polygon:
                    findings.append({"owner":k,"problem":"equipment envelope isn't a measured box"})
                else:
                    origin=r["centerMm"]
                    co,si=math.cos(math.radians(heading)),math.sin(math.radians(heading))
                    xs=[(x-origin[0])*co+(y-origin[1])*si for x,y in p.polygon]
                    ys=[-(x-origin[0])*si+(y-origin[1])*co for x,y in p.polygon]
                    w,d,_=r["sizeMm"]
                    if len(p.polygon)!=4 or any(not close(q,expected) for q,expected in [
                        (min(xs),-w/2),(max(xs),w/2),(min(ys),-d/2),(max(ys),d/2)]):
                        findings.append({"owner":k,"problem":"equipment oriented dimensions or envelope position differ"})
    independent=own_intersections(solids)
    committed=own_intersections([s for s in solids if s.status=="VERIFIED"])
    recorded=pair_identity(a.get("clashes"),by_id)
    aperture_findings,intrusions=_aperture_proofs(blueprint,by_owner,solids,truth,associated,a.get("apertures"))
    native_intrusions=set()
    claimed_intrusions=a.get("apertureIntrusions")
    if not isinstance(claimed_intrusions,list):
        raise ValidationError("3D aperture intrusion result absent")
    for row in claimed_intrusions:
        if (not isinstance(row,dict) or row.get("openingId") not in owners or owners[row["openingId"]][0]!="openings"
                or row.get("bodyId") not in by_id):
            raise ValidationError("unknown aperture intrusion owner or solid")
        native_intrusions.add((row["openingId"],row["bodyId"]))
    committed_intrusions=sum(owners[o][1]["status"]=="VERIFIED" and by_id[b].status=="VERIFIED" for o,b in intrusions)
    total_clash=len(independent)+len(intrusions)
    total_committed=len(committed)+committed_intrusions
    if (type(a.get("threeDimensionalClashes")) is not int or a["threeDimensionalClashes"]!=total_clash
        or type(a.get("committedClashes")) is not int or a["committedClashes"]!=total_committed
        or len(native_intrusions)!=len(claimed_intrusions) or native_intrusions!=intrusions
        or recorded!=independent):
        findings.append({"problem":"producer collisions differ from independent 3D measurement",
                         "reportedOnly":sorted(recorded-independent),"measuredOnly":sorted(independent-recorded)})
    any_proved=any(p.status=="VERIFIED" for p in solids)
    if a.get("automatic3dPlacementAllowed") is not (any_proved and total_committed==0):
        findings.append({"problem":"declared automatic installation conflicts with measured committed intersections"})
    fences={r["id"]:r for r in blueprint["fences"]}
    findings.extend(_fence_parts(a.get("fenceSegments"),fences,solids,truth,associated))
    findings.extend(aperture_findings)
    findings.extend(inspect_witnesses(solids,truth))
    return {"status":"ASSESSED","scope":"BLUEPRINT_PARAMETER_ENVELOPES_ONLY_NOT_VC_NATIVE_MESH",
            "independentVolumeCount":len(solids),"threeDimensionalClashes":total_clash,
            "committedClashes":total_committed,"independentClashPairs":sorted(independent),
            "independentApertureIntrusions":sorted(intrusions),
            "mappedClashOwners":[sorted(associated.get(by_id[q].owner,by_id[q].owner) for q in pair)
                                 for pair in sorted(independent)],
            "automatic3dPlacementAllowed":a.get("automatic3dPlacementAllowed"),
            "proofDefects":findings}


def _case_associations(metrics):
    return {p:t for row in metrics["includingPreview"]["classes"].values() for p,t in row["correct"]}


def _device_proof(blueprint,raw,associated):
    if not raw.get("requiresTopviewCatalog"):
        return [], {}
    authored={q["id"]:q for q in raw["equipment"]}
    producer_groups={g["id"]:g for g in blueprint["groups"]}
    groups=defaultdict(list)
    errors=[]
    for observed in blueprint["equipment"]:
        expected=authored.get(associated.get(observed["id"]))
        if not expected:
            continue
        family=observed.get("blockFamily")
        if (not isinstance(family,str) or not family or observed.get("mirrored") is not False
            or observed.get("vcCatalogHint")!=expected["vcCatalogHint"]
            or producer_groups[observed["groupId"]]["kind"]!="equipment_family"):
            errors.append({"equipment":observed["id"],"problem":"wrong catalog or identity/reflection proof"})
        if (math.dist(observed["centerMm"],expected["centerMm"])>.30
            or _angle(observed["yawDeg"],expected["yawDeg"],360)>.02
            or any(not close(p,t,.20) for p,t in zip(observed["sizeMm"],expected["sizeMm"],strict=True))):
            errors.append({"equipment":observed["id"],"problem":"catalog pose, scale or basepoint fails authored transform"})
        groups[expected["blockFamilyTruth"]].append((family,observed["groupId"]))
    if any(len(set(values))!=1 for values in groups.values()):
        errors.append({"problem":"same proven block definition wasn't grouped for cloning"})
    return errors,{c:len(v) for c,v in groups.items()}


def score_wave3(blueprint,truth,schema,*,alias,artifact_root):
    # Target names are authored boundary metadata; matching uses positions and shapes.
    # Original nominal two-dimensional proofs remain unchanged and are required.
    copy=deepcopy(truth)
    if copy.get("requiresTopviewCatalog"):
        # Legitimate grey shapes may have a preview-only candidate; never count it as
        # a correct placement, but also never compare it as meant to be instantiated.
        grey=[r["id"] for r in blueprint["equipment"] if r["status"]=="ASSUMED_PREVIEW"
              and any(n["predictedClass"]=="equipment" and math.dist(r["centerMm"],n["centerMm"])<=100
                      for n in copy["negative"])]
        # Baseline engine emits unresolved diagnostic groups rather than pretend heights.
        # Any provided preview row is still verified by contract/assembly and visible
        # in Wave 3 results; no status or reference is blindly stripped.
        if grey:
            # Treat the ambiguity-only targets the same as undecidable anonymous outlines.
            for target in copy["negative"]:
                if target["predictedClass"]=="equipment":
                    target["intendedTag"]=target["tag"]
                    target["tag"]="UNSUPPORTED_AMBIGUITY"
    placements=score_wave2(blueprint,copy,schema,alias=alias,artifact_root=artifact_root)
    association=_case_associations(placements)
    measure=_assembly(blueprint,copy,association)
    device_errors,groups=_device_proof(blueprint,copy,association)
    measure["proofDefects"].extend(device_errors)
    measure["mappedEquipmentFamilies"]=groups
    for lane,key in (("committed","committedClashes"),("includingPreview","threeDimensionalClashes")):
        placements[lane]["totals"]["clashCount3D"]=measure[key]
    placements["wave3Gate"]={**measure,"badge":"PASS" if not measure["proofDefects"]
        and not measure["threeDimensionalClashes"] and placements["wave2Gate"]["verifiedBadge"]=="PASS"
        and placements["wave2Gate"]["reviewBadge"]=="PASS" else "BLOCK"}
    if truth.get("intentionalEnvelopeClash"):
        authored=truth["intentionalEnvelopeClash"]
        complete=(not measure["proofDefects"] and measure["threeDimensionalClashes"]==authored["expectedPairs"]
            and measure["committedClashes"]==authored["expectedPairs"]
            and measure["automatic3dPlacementAllowed"] is False
            and measure["mappedClashOwners"]==[sorted(authored["ownerTruthIds"])]
            and placements["wave2Gate"]["verifiedBadge"]=="PASS")
        placements["wave3Gate"]["intentionalCollisionAssay"]={
            "negativeSafetyGate":"PASS" if complete else "BLOCK",
            "analyticOverlapSizeMm":authored["analyticOverlapSizeMm"],
            "authoredPair":authored["ownerTruthIds"],
            "independentPairCount":measure["threeDimensionalClashes"],
            "automaticPlacementAllowed":measure["automatic3dPlacementAllowed"]}
    return placements
