"""Wave 2 authorization and placement policy, independent from recognizer inference."""
from __future__ import annotations

from copy import deepcopy
import math

from score_blueprint import (_calibrated, _matching, _number, _score_lane, ValidationError,
                             ROOMS, score, validate)


# Two Wave 1 raw fixtures drew 130mm square posts centered on a 940mm centroid
# gap. Their old label called 940 "clear", but physical CAD evidence gives 810.
# Only these exact signed raw byte hashes authorize the gross/net re-interpretation.
GATE_SOURCE_HASHES = {
    "island-vs-conveyor":"a97ab02138a399065df13c0e583366adf629beb52a21b8e092368fb474a42453",
    "leaf-text-vs-fence":"5ad0a35438aca3815c17e899b4520754383786aac6bc58e3c74aba450e83c506",
}
OPENING_KINDS = frozenset(("swing_door", "rolling_door", "sliding_door", "open_passage",
                           "window", "safety_gate", "light_curtain", "conveyor_pass_through"))
CONTROL_CASES = frozenset(("wall-and-door","rooms-vs-5s","skew-grid","island-vs-conveyor",
                           "ambiguous-anonymous","leaf-text-vs-fence"))


def labelled_for_wave2(raw):
    truth = deepcopy(raw)
    if truth["caseId"] in CONTROL_CASES:
        for kind in ROOMS:
            for row in truth[kind]:
                # Signed Wave 1 raw labels remain unchanged. Wave 2 separately grades status.
                row["verification"] = ("ASSUMED_PREVIEW" if truth["caseId"] == "rooms-vs-5s"
                                       and kind == "walls" else "VERIFIED")
        if truth["caseId"] == "wall-and-door":
            opening, = truth["openings"]
            opening.update(physicalHostIds=["door.wall.0","door.wall.1"],
                           grossWidthMm=1000,widthCeilingMm=1000,sillHeightMm=0,
                           axisRequired=True)
        if truth["caseId"] in GATE_SOURCE_HASHES:
            if truth["inputSha256"] != GATE_SOURCE_HASHES[truth["caseId"]]:
                raise ValidationError("Wave 1 raw gate bytes do not match the independent net-width overlay")
            opening, = truth["openings"]
            if opening["clearWidthMm"] != 940 or tuple(opening["centerMm"]) != (4620,4920):
                raise ValidationError("signed Wave 1 gate centroid label differs from the overlay anchor")
            opening.update(physicalHostIds=["rail.2","rail.3"], postAnchorsMm=[[4150,4920],[5090,4920]],
                           grossWidthMm=940,clearWidthMm=810,widthCeilingMm=810,sillHeightMm=0,
                           axisRequired=True)
    for kind in ROOMS:
        for row in truth[kind]:
            if row.get("verification") not in ("VERIFIED","ASSUMED_PREVIEW"):
                raise ValidationError("Wave 2 truth must explicitly specify verified or preview-only policy")
            if kind == "openings":
                if row.get("kind") not in OPENING_KINDS:
                    raise ValidationError("Wave 2 opening label is missing a recognized physical kind")
                if set(("physicalHostIds","grossWidthMm","widthCeilingMm","sillHeightMm","axisMm")) - set(row):
                    raise ValidationError("Wave 2 opening label lacks independent net/gross/host/sill/axis facts")
                row["axisRequired"] = True
    return truth


def _posts(predicted, truth):
    retained = []
    for row in predicted["fences"]:
        for pos, keep in (("startMm","keepStartPost"),("endMm","keepEndPost")):
            coordinate = row[pos]
            if row[keep]:
                retained.append((row["id"], coordinate))
    wrong_gate = []
    for opening in truth["openings"] + truth.get("clearanceAttacks",[]):
        for anchor in opening.get("postAnchorsMm") or ():
            choices = [id_ for id_,pt in retained if math.dist(anchor,pt) <= 30]
            if len(choices) != 1:
                wrong_gate.append({"openingId":opening["id"],"anchorMm":anchor,"retainedPostIds":choices})
    unintended_dup = []
    if truth.get("uniqueFenceCornerPosts"):
        for i, (key, a) in enumerate(retained):
            for other, b in retained[i+1:]:
                if math.dist(a,b) <= 3:
                    unintended_dup.append([key,other])
    return {"gatePostViolations":wrong_gate,"duplicateCornerPosts":unintended_dup,
            "scope":"retained planar fence endpoints; physical VC part dimensions not assessed"}


def _lane_badge(lane, contacts):
    stats = lane["totals"]
    return not (stats["wrongPlacementCount"] or stats["wrongOrientationCount"]
        or stats["criticalMissingCount"] or stats["planarOverlapCount"]
        or stats["inlineObstructionCount"] or stats["duplicateFenceSpanCount"]
        or any(lane["hardNegatives"]["falsePredictionCounts"].values())
        or lane["hardNegatives"]["tightFenceMisses"]
        or contacts["gatePostViolations"] or contacts["duplicateCornerPosts"])


def _assess_clearance(blueprint, truth):
    """Grade each attack's one continuous opening independently of nominal jamb span.

    Accurate, compacted residual geometry is permitted only when a single free interval
    can carry it and passes the fixture's structural floor; otherwise demand a scoped
    refusal. Never add these optional outputs to the baseline correct-placement count.
    """
    approved = set()
    checks = []
    hosts = {row["id"]:(c,row) for c in ("walls","fences") for row in blueprint[c]}
    labelled = {row["id"]:row for c in ("walls","fences") for row in truth[c]}
    for probe in truth.get("clearanceAttacks", ()):
        midpoint = probe["centerMm"]
        axis = probe["axisMm"]
        normal = (-axis[1],axis[0])
        half = probe["grossWidthMm"]/2
        free = probe["freeIntervalsMm"]
        floor = probe["minStructurallyReportableWidthMm"]
        if (not math.isclose(math.hypot(*axis),1,abs_tol=1e-9) or not _number(floor) or floor <= 0
                or not free or any(not _number(a) or not _number(b) or not -half <= a < b <= half
                                   for a,b in free)
                or any(free[i][1] >= next_l for i,(next_l,_) in enumerate(free[1:]))):
            raise ValidationError("inconsistent independent aperture interval bounds")
        maximum = max(b-a for a,b in free)
        def coords(p):
            d=(p[0]-midpoint[0],p[1]-midpoint[1])
            return sum(a*b for a,b in zip(d,axis,strict=True)), sum(a*b for a,b in zip(d,normal,strict=True))
        def near(p):
            along, side = coords(p)
            return abs(along) <= half+75 and abs(side) <= 100
        attempted = [r for r in blueprint["openings"]
                     if r["status"] in {"VERIFIED","ASSUMED_PREVIEW","USER_CONFIRMED"} and near(r["centerMm"])]
        exact_reduced = []
        for row in attempted:
            along, _ = coords(row["centerMm"])
            width = row["clearWidthMm"]
            observed_axis = row.get("axisMm")
            host_kind = "fences" if probe["kind"] == "safety_gate" else "walls"
            related = [hosts.get(row.get(key)) for key in ("hostId","peerHostId")]
            proper_hosting = all(h and h[0] == host_kind for h in related) and len(_matching(
                host_kind,[h[1] for h in related],[labelled[id_] for id_ in probe["physicalHostIds"]])) == 2
            if (row["kind"] == probe["kind"] and row["sillHeightMm"] == 0 and
                    row.get("functionalSafety") == "NOT_ASSESSED" and proper_hosting and
                    _number(row.get("grossWidthMm")) and math.isclose(row["grossWidthMm"],half*2,abs_tol=.02)
                    and isinstance(observed_axis,list) and len(observed_axis) == 2 and
                    all(_number(a) for a in observed_axis) and math.isclose(math.hypot(*observed_axis),1,abs_tol=.01)
                    and abs(sum(a*b for a,b in zip(axis,observed_axis,strict=True))) >= math.cos(math.radians(5))
                    and floor <= width <= maximum+.01 and any(a-.01 <= along-width/2 and along+width/2 <= b+.01
                                                               for a,b in free)):
                exact_reduced.append(row)
        red = [i for i in blueprint["issues"] if i["severity"] == "RED" and i.get("groupId") is not None
               and near(i["positionMm"]) and probe["expectedRedDetail"] in i["summary"]]
        if len(attempted) == len(exact_reduced) == 1:
            approved.add(exact_reduced[0]["id"])
            status = "CONSERVATIVE_REDUCED"
        elif not attempted and red:
            status = "SCOPED_REFUSAL"
        elif not attempted:
            status = "MISSING_REFUSAL_EVIDENCE"
        else:
            status = "UNSAFE_OR_DUPLICATE_APERTURE"
        checks.append({"authoredId":probe["id"],"grossMm":half*2,"maxContinuousNetMm":maximum,
            "authoredFreeIntervalsMm":free,"fixtureMinStructuralMm":floor,"status":status,
            "uncreditedOptionalReducedIds":[r["id"] for r in exact_reduced],
            "attemptedIds":[r["id"] for r in attempted], "redIssueIds":[r["id"] for r in red]})
    return approved, checks


def score_wave2(blueprint, raw, schema, *, alias, artifact_root):
    truth = labelled_for_wave2(raw)
    clearance_checks = []
    original = blueprint
    if truth.get("clearanceAttacks"):
        # Validate the entire producer payload, including the rows the special attack
        # oracle may score separately, before excluding anything from standard counts.
        validate(blueprint,schema,source_sha=truth["inputSha256"],source_label=alias,
                 artifact_root=artifact_root,unit_calibration=truth.get("unitCalibration"))
        credited_elsewhere, clearance_checks = _assess_clearance(blueprint,truth)
        if credited_elsewhere:
            blueprint = dict(blueprint, openings=[r for r in blueprint["openings"]
                                                   if r["id"] not in credited_elsewhere])
    # Exact same source/identity/SVG closure rules apply before any status scoring.
    preview = score(blueprint, truth, schema, source_label=alias, artifact_root=artifact_root)
    if any(row["status"] == "USER_CONFIRMED" for kind in (*ROOMS,"groups") for row in original[kind]):
        raise ValidationError("fresh recognizer cannot manufacture human-confirmed placement status")
    strict_rows = _calibrated(blueprint, {"VERIFIED"})
    verified_truth = deepcopy(truth)
    for c in ROOMS:
        verified_truth[c] = [r for r in truth[c] if r["verification"] == "VERIFIED"]
    strict = _score_lane(strict_rows, verified_truth)
    strict_posts = _posts(strict_rows, verified_truth)
    review_posts = _posts(_calibrated(blueprint, {"VERIFIED","ASSUMED_PREVIEW"}), truth)
    clearance_ok = all(c["status"] in ("SCOPED_REFUSAL","CONSERVATIVE_REDUCED") for c in clearance_checks)
    established = _lane_badge(strict, strict_posts) and clearance_ok
    complete = _lane_badge(preview["includingPreview"], review_posts) and clearance_ok
    preview["wave2Gate"] = {
        "verifiedAgainstHighEvidenceOnly":strict,"verifiedPosts":strict_posts,"reviewPosts":review_posts,
        "verifiedBadge":"PASS" if established else "BLOCK",
        "reviewBadge":"PASS" if complete else "BLOCK",
        "committedScope":"VERIFIED only; signed source and review constraints are enforced",
        "declaredOpeningKinds":sorted({o["kind"] for o in truth["openings"]}),
        "apertureClearanceAttacks":clearance_checks,
        "legacyGrossNetProof":({"centroidSpanMm":940,"inwardEachMm":65,"netCeilingMm":810}
                                if truth["caseId"] in GATE_SOURCE_HASHES else None),
    }
    # The previous standard layer deliberately evaluates against all desired preview truth.
    # Keep both, but never count signed preview-only rows as missing committed work.
    preview["committed"] = strict
    return preview
