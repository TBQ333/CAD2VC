"""Validate blueprint.v1 and score independently labelled placement; stdlib only."""
from __future__ import annotations

import bisect
from collections import Counter, deque
from dataclasses import dataclass
import json
import math
from pathlib import Path, PurePosixPath, PureWindowsPath
import re
import stat


ROOMS = ("walls", "columns", "fences", "openings", "equipment")
PREVIEW = frozenset(("VERIFIED", "USER_CONFIRMED", "ASSUMED_PREVIEW"))
COMMITTED = frozenset(("VERIFIED", "USER_CONFIRMED"))
WALL_MM, WALL_DEG, WALL_THICKNESS_MAE = 50, 3, 20
FENCE_MM, FENCE_DEG = 75, 3
POINT_MM, OPENING_WIDTH_MM, YAW_DEG = 100, 50, 5
SUPPORTED_INSUNITS = frozenset((1, 2, 4, 5, 6, 7, 10, 13, 14))
LOCAL_RED_CODES = frozenset(("AMBIGUOUS_GEOMETRY", "UNLABELED_CLOSED_FACE",
                             "UNCERTAIN_FENCE_HOST", "UNRESOLVED_LOCAL_OPENING",
                             "AMBIGUOUS_MULTI_RAIL", "OPENING_BELOW_MINIMUM",
                             "NARROW_OPENING", "OPENING_OBSTRUCTED", "OPENING_EVIDENCE_CONFLICT"))
# No sparse performance claims are made when the signed comparison is too dense.
PAIR_LIMIT = 2_000_000


class ValidationError(ValueError):
    pass


def read_json(path: Path):
    def object_pairs(pairs):
        obj = {}
        for key, value in pairs:
            if key in obj:
                raise ValidationError(f"duplicate JSON member: {key}")
            obj[key] = value
        return obj

    def invalid_number(value):
        raise ValidationError(f"nonfinite JSON value: {value}")

    return json.loads(path.read_text(encoding="utf-8-sig"), object_pairs_hook=object_pairs,
                      parse_constant=invalid_number)


def _number(x):
    try:
        return isinstance(x, (int, float)) and not isinstance(x, bool) and math.isfinite(x)
    except OverflowError:
        return False


def _type(value, name):
    return {"object": lambda: isinstance(value, dict), "array": lambda: isinstance(value, list),
            "string": lambda: isinstance(value, str), "null": lambda: value is None,
            "boolean": lambda: isinstance(value, bool), "number": lambda: _number(value),
            "integer": lambda: _number(value) and int(value) == value}[name]()


def _schema(value, rule, path="$"):
    """All declarative keywords present in the version-pinned CAD2VC schema."""
    known = {"$schema", "$id", "title", "description", "type", "required", "properties",
             "items", "minItems", "maxItems", "minimum", "maximum", "enum", "const",
             "additionalProperties", "minLength", "maxLength", "pattern", "exclusiveMinimum"}
    if set(rule) - known:
        raise ValidationError(f"{path}: unsupported schema keyword: {sorted(set(rule) - known)}")
    if "type" in rule:
        forms = rule["type"] if isinstance(rule["type"], list) else [rule["type"]]
        if not any(_type(value, form) for form in forms):
            raise ValidationError(f"{path}: incorrect type (wanted {' or '.join(forms)})")
    if "const" in rule and (value != rule["const"] or type(value) is not type(rule["const"])):
        raise ValidationError(f"{path}: incorrect required value")
    if "enum" in rule and value not in rule["enum"]:
        raise ValidationError(f"{path}: incorrect enumeration value")
    if isinstance(value, dict):
        if missing := set(rule.get("required", ())) - set(value):
            raise ValidationError(f"{path}: missing fields {sorted(missing)}")
        if "additionalProperties" in rule:
            if type(rule["additionalProperties"]) is not bool:
                raise ValidationError(f"{path}: unsupported additional property schema")
            if not rule["additionalProperties"] and set(value) - set(rule.get("properties", {})):
                raise ValidationError(f"{path}: unexpected field")
        for key, sub_rule in rule.get("properties", {}).items():
            if key in value:
                _schema(value[key], sub_rule, f"{path}.{key}")
    if isinstance(value, list):
        if not rule.get("minItems", 0) <= len(value) <= rule.get("maxItems", math.inf):
            raise ValidationError(f"{path}: wrong array length")
        if "items" in rule:
            for index, item in enumerate(value):
                _schema(item, rule["items"], f"{path}[{index}]")
    if isinstance(value, str):
        if not rule.get("minLength", 0) <= len(value) <= rule.get("maxLength", math.inf):
            raise ValidationError(f"{path}: wrong string length")
        if "pattern" in rule and re.search(rule["pattern"], value) is None:
            raise ValidationError(f"{path}: invalid format")
    if _number(value) and value <= rule.get("exclusiveMinimum", -math.inf):
        raise ValidationError(f"{path}: below exclusive bound")
    if _number(value) and not rule.get("minimum", -math.inf) <= value <= rule.get("maximum", math.inf):
        raise ValidationError(f"{path}: number exceeds schema bounds")


def _relative_svg(value):
    # Require canonical ASCII portable components. Before joining, reject spellings
    # that Win32 normalizes to another object and disallow ADS, UNC, and URI syntax.
    parts = value.split("/")
    reserved = {"CON", "PRN", "AUX", "NUL", *(f"COM{i}" for i in range(1, 10)),
                *(f"LPT{i}" for i in range(1, 10))}
    if (len(value) > 240 or len(parts) > 12 or PurePosixPath(value).suffix.lower() != ".svg"
            or any(not re.fullmatch(r"[A-Za-z0-9_-][A-Za-z0-9_.-]{0,79}", p)
                   or p.endswith(".") or p.split(".", 1)[0].upper() in reserved for p in parts)):
        raise ValidationError("nonportable or unsafe svgSliceRelPath")
    return parts


def _unlinked(path, *, directory):
    item = path.lstat()
    if (stat.S_ISLNK(item.st_mode) or
            getattr(item, "st_file_attributes", 0) & getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0x400)):
        raise ValidationError("SVG evidence traverses a symlink or junction/reparse point")
    if not (stat.S_ISDIR(item.st_mode) if directory else stat.S_ISREG(item.st_mode)):
        raise ValidationError("SVG evidence component has unexpected type")
    if not directory and item.st_nlink != 1:
        raise ValidationError("SVG evidence file is multiply linked")


def assert_case_artifact(root, relpath):
    """Never read SVG bytes. Reject redirected ancestors and evidence within a case."""
    parts = _relative_svg(relpath)
    root = root.absolute()
    if ".." in root.parts:
        raise ValidationError("SVG case root must be canonical")
    try:
        for parent in (*reversed(root.parents), root):
            _unlinked(parent, directory=True)
        evidence = root
        for i, component in enumerate(parts):
            evidence = evidence / component
            _unlinked(evidence, directory=i < len(parts)-1)
    except OSError as exc:
        raise ValidationError("SVG evidence is not readable inside its case directory") from exc
    if not evidence.resolve(strict=True).is_relative_to(root.resolve(strict=True)):
        raise ValidationError("SVG evidence resolves outside its case directory")
    return evidence


def _source_label(value):
    if (not value or value in (".", "..") or PureWindowsPath(value).name != value
            or any(ord(c) < 32 or c in '/\\:<>"|?*' for c in value)):
        raise ValidationError("source.fileName is not a portable (sanitized) basename")


def _safe_extras(value):
    # Don't leak absolute local paths through otherwise open evidence/issue strings.
    if isinstance(value, dict):
        for k, x in value.items():
            _safe_extras(k)
            _safe_extras(x)
    elif isinstance(value, list):
        for x in value:
            _safe_extras(x)
    elif isinstance(value, str):
        if re.search(r'(?:\b[A-Za-z]:[/\\]|\\\\[^\\]|(?:\bfile:|(?<!\w)/(?:home|root|mnt|Users)/))',
                     value, re.IGNORECASE):
            raise ValidationError("blueprint contains a private-looking absolute path")
    elif isinstance(value, float) and not math.isfinite(value):
        raise ValidationError("blueprint contains nonfinite geometry or evidence")


def _reviewed_calibration(src, expected):
    # Both an input-pinned artifact and independent ground truth must carry the same
    # authorization tuple. A producer's self-assertion or arbitrary positive scale isn't evidence.
    cal = src.get("unitCalibration")
    if not isinstance(cal, dict) or not isinstance(expected, dict) or cal != expected:
        return False
    if set(cal) != {"contract", "basis", "sourceSha256", "scaleMmPerUnit", "approvalRef"}:
        return False
    return (cal["contract"] == "cad2vc.calibration.v1" and cal["basis"] == "REVIEWED_REFERENCE"
            and isinstance(cal["sourceSha256"], str) and cal["sourceSha256"].lower() == src["sha256"].lower()
            and isinstance(cal["approvalRef"], str) and bool(re.fullmatch(r"[A-Za-z0-9_.-]{1,90}", cal["approvalRef"]))
            and _number(cal["scaleMmPerUnit"]) and 0.000001 <= cal["scaleMmPerUnit"] <= 1_000_000)


def _assert_committed_provenance(blueprint, groups, expected_calibration):
    placements = {row["id"]:row for qual in ROOMS for row in blueprint[qual]}
    committed = [row for row in placements.values() if row["status"] in COMMITTED]
    committed_groups = {key for key, row in groups.items() if row["status"] in COMMITTED}
    if not committed and not committed_groups:
        return
    src = blueprint["source"]
    if src.get("coverage") != "COMPLETE":
        raise ValidationError("missing or partial source coverage must not authorize committed placements")
    if src.get("modelSpaceOnly") is not True or src.get("scope") not in (None, "MODEL_SPACE"):
        raise ValidationError("committed placements require an admissible model-space scope")
    units = src.get("insUnits")
    if (type(units) is not int or units not in SUPPORTED_INSUNITS) and not _reviewed_calibration(src, expected_calibration):
        raise ValidationError("committed placements require supported INSUNITS or bound reviewed calibration")
    losses = src.get("lossCounts")
    if not isinstance(losses, dict) or any(type(x) is not int or x != 0 for x in losses.values()):
        raise ValidationError("committed placements require a clean known lossCounts ledger (including XREF)")
    for row in committed:
        owner = row.get("groupId")
        if "hostId" in row:
            host = placements[row["hostId"]]
            if host["status"] not in COMMITTED:
                raise ValidationError("committed opening refers to a preview or unresolved host")
            owner = host.get("groupId")
            if row.get("peerHostId") is not None:
                peer = placements[row["peerHostId"]]
                if peer["status"] not in COMMITTED or peer.get("groupId") not in committed_groups:
                    raise ValidationError("committed opening refers to a preview or unresolved peer host")
        if owner not in committed_groups:
            raise ValidationError("committed placement refers to a preview or unresolved group")
        refs = row.get("sourceIds")
        if (not isinstance(refs, list) or not refs or
                any(not isinstance(ref, str) or not ref.strip() for ref in refs) or len(set(refs)) != len(refs)):
            raise ValidationError("committed placement has missing or invalid sourceIds provenance")
    for issue in blueprint["issues"]:
        if issue["severity"] != "RED":
            continue
        owner = issue.get("groupId")
        # Reader/coverage/unit losses are never assumed local just because an adapter
        # attached a group identifier. An explicitly different geometric group may be kept.
        if owner is None or owner in committed_groups or issue["code"] not in LOCAL_RED_CODES:
            raise ValidationError("committed placements contradict a global or same-scope RED issue")


def validate(blueprint, schema, *, source_sha=None, source_label=None, artifact_root=None,
             unit_calibration=None):
    _schema(blueprint, schema)
    _safe_extras(blueprint)
    if blueprint.get("recognitionMode") not in ("spatial_offline", "spatial_plus_dpss",
                                                 "spatial_plus_cadspotting"):
        raise ValidationError("missing/unknown recognitionMode")
    src = blueprint["source"]
    _source_label(src["fileName"])
    if not re.fullmatch("[0-9a-fA-F]{64}", src["sha256"]):
        raise ValidationError("invalid SHA-256")
    if source_sha and src["sha256"].lower() != source_sha.lower():
        raise ValidationError("source SHA-256 differs from independent fixture truth")
    if source_label and src["fileName"] != source_label:
        raise ValidationError("engine did not honor the registered sanitized case alias")
    if "boundsMm" in src:
        x1, y1, x2, y2 = src["boundsMm"]
        if x2 < x1 or y2 < y1:
            raise ValidationError("reversed source bounds")
    if src.get("coverage") not in (None, "PARTIAL", "COMPLETE"):
        raise ValidationError("unrecognized source coverage")
    ids = {}
    groups = {g["id"]: g for g in blueprint["groups"]}
    for qual in ("groups", *ROOMS, "issues"):
        for row in blueprint[qual]:
            key = row["id"]
            if not key or key in ids:
                raise ValidationError(f"{qual}: empty or duplicate id")
            ids[key] = qual
            if row.get("svgSliceRelPath") is not None:
                _relative_svg(row["svgSliceRelPath"])
                if artifact_root is not None:
                    assert_case_artifact(artifact_root, row["svgSliceRelPath"])
            if "groupId" in row and row["groupId"] is not None and row["groupId"] not in groups:
                raise ValidationError(f"{qual}: dangling groupId")
            if qual in ("walls", "fences") and math.dist(row["startMm"], row["endMm"]) <= 0.001:
                raise ValidationError(f"{qual}: degenerate placement span")
            if qual == "equipment" and any(x <= 0 for x in row["sizeMm"]):
                raise ValidationError("equipment: nonpositive placement dimensions")
            if qual == "openings":
                if row["kind"] != "window" and row["sillHeightMm"] != 0:
                    raise ValidationError("non-window opening has a sill")
                if row.get("functionalSafety") not in (None, "NOT_ASSESSED"):
                    raise ValidationError("planar geometry does not certify safety")
    members = Counter(row["groupId"] for qual in ROOMS for row in blueprint[qual] if "groupId" in row)
    for g in groups.values():
        if members[g["id"]] != g["memberCount"]:
            raise ValidationError("group.memberCount differs from linked placements")
    for hole in blueprint["openings"]:
        kind = ids.get(hole["hostId"])
        if kind not in ("walls", "fences"):
            raise ValidationError("opening has absent/nonstructural host")
        if hole["kind"] == "safety_gate" and kind != "fences":
            raise ValidationError("safety gate must cite a fence host")
        if hole.get("peerHostId") is not None:
            peer = hole["peerHostId"]
            if not isinstance(peer,str) or peer == hole["hostId"] or ids.get(peer) != kind:
                raise ValidationError("opening has absent, repeated or inconsistent peer host")
    _assert_committed_provenance(blueprint, groups, unit_calibration)


def _sub(a, b):
    return (a[0] - b[0], a[1] - b[1])


def _dot(a, b):
    return a[0] * b[0] + a[1] * b[1]


def _mid(row):
    if "centerMm" in row:
        return row["centerMm"]
    a, b = row["startMm"], row["endMm"]
    return ((a[0] + b[0]) / 2, (a[1] + b[1]) / 2)


def _angle(a, b, period):
    return abs((a - b + period/2) % period - period/2)


def _center_dist(a, b):
    return math.dist(_mid(a), _mid(b))


def _line_fit(pred, truth, offset, max_deg):
    a, b = truth["startMm"], truth["endMm"]
    p, q = pred["startMm"], pred["endMm"]
    dx, dy = _sub(b, a)
    length = math.hypot(dx, dy)
    qdx, qdy = _sub(q, p)
    if length <= 0.001 or math.hypot(qdx, qdy) <= 0.001:
        return None
    axis = (dx / length, dy / length)
    normal = (-axis[1], axis[0])
    theta = _angle(math.degrees(math.atan2(qdy, qdx)), math.degrees(math.atan2(dy, dx)), 180)
    if theta > max_deg:
        return None
    lp, hq = sorted((_dot(_sub(x, a), axis) for x in (p, q)))
    end_error = max(abs(lp), abs(hq - length))
    # Separate engineering gate for correct extent. Overlong/short spans do not get free
    # credit just for finding a collinear centre line; segmentation diagnostics stay visible.
    if end_error > min(200, max(60, length * 0.1)):
        return None
    lateral = max(abs(_dot(_sub(x, a), normal)) for x in (p, q))
    if lateral > offset:
        return None
    return (lateral, theta, end_error)


def _metric(kind, row, target):
    if kind == "walls":
        return _line_fit(row, target, WALL_MM, WALL_DEG)
    if kind == "fences":
        return _line_fit(row, target, FENCE_MM, FENCE_DEG)
    distance = _center_dist(row, target)
    return (distance,) if distance <= POINT_MM else None


def _negative_metric(kind, row, target):
    if kind not in ("walls", "fences"):
        return _metric(kind, row, target)
    a, b = target["startMm"], target["endMm"]
    p, q = row["startMm"], row["endMm"]
    dx, dy = _sub(b, a)
    length, candidate = math.hypot(dx, dy), math.dist(p, q)
    u = (dx/length, dy/length)
    dp, dq = _sub(p, a), _sub(q, a)
    normal = (-u[1], u[0])
    theta = _angle(math.degrees(math.atan2(q[1]-p[1], q[0]-p[0])),
                   math.degrees(math.atan2(dy, dx)), 180)
    if theta > 3 or max(abs(_dot(dp, normal)), abs(_dot(dq, normal))) > (
            WALL_MM if kind == "walls" else FENCE_MM):
        return None
    left, right = sorted((_dot(dp, u), _dot(dq, u)))
    covered = min(right, length) - max(left, 0)
    if covered < min(100, min(length, candidate)*0.6):
        return None
    return (-covered, theta)


def _matching(kind, predicted, truth):
    """Deterministic maximum-cardinality association via sparse augmenting paths.

    A choice ties by geometry cost then authored id; this is not claimed as minimum-cost
    matching. Maximum cardinality prevents greedy allocation double-credit/avoidable misses.
    """
    coords = sorted((_mid(t)[0], t["id"], j) for j, t in enumerate(truth))
    xs = [c[0] for c in coords]
    budget = 0
    neighbors = []
    for p in predicted:
        x = _mid(p)[0]
        d = 275 if kind in ("walls", "fences") else POINT_MM
        lo, hi = bisect.bisect_left(xs, x - d), bisect.bisect_right(xs, x + d)
        budget += hi - lo
        if budget > PAIR_LIMIT:
            raise ValidationError("matching work cap exceeded; subdivide the labelled comparison, no partial score")
        scored = []
        for i in range(lo, hi):
            j = coords[i][2]
            cost = _metric(kind, p, truth[j])
            if cost is not None:
                scored.append((cost, truth[j]["id"], j))
        neighbors.append([a[2] for a in sorted(scored)])
    tied_right, tied_left = {}, {}
    for root in range(len(predicted)):
        fifo, seen_l, seen_r, parent = deque([root]), {root}, set(), {}
        end = None
        while fifo and end is None:
            left = fifo.popleft()
            for right in neighbors[left]:
                if right in seen_r:
                    continue
                seen_r.add(right)
                parent[right] = left
                if right not in tied_right:
                    end = right
                    break
                previous = tied_right[right]
                if previous not in seen_l:
                    fifo.append(previous)
                    seen_l.add(previous)
        while end is not None:
            left = parent[end]
            old = tied_left.get(left)
            tied_left[left], tied_right[end] = end, left
            end = old
    return sorted(tied_left.items())


def _ratio(a, b):
    return None if b == 0 else a/b


def _properties(kind, pred, truth, associated=None):
    errors = []
    angle_bad = False
    if kind == "walls":
        if "thicknessMm" in truth and abs(pred["thicknessMm"] - truth["thicknessMm"]) > WALL_THICKNESS_MAE:
            errors.append("wallThickness")
        if "sourceKind" in truth and truth["sourceKind"] != pred["sourceKind"]:
            errors.append("wallSourceKind")
    elif kind == "columns":
        if pred["shape"] != truth.get("shape", pred["shape"]):
            errors.append("columnShape")
        # A 90° equivalent is allowed only if the same width/depth were actually swapped.
        exp = (truth.get("widthMm", pred["widthMm"]), truth.get("depthMm", pred["depthMm"]))
        got = (pred["widthMm"], pred["depthMm"])
        d0 = max(abs(got[0]-exp[0]), abs(got[1]-exp[1]))
        d1 = max(abs(got[1]-exp[0]), abs(got[0]-exp[1]))
        if min(d0, d1) > 30:
            errors.append("columnDimensions")
        if truth.get("shape") != "circle" and "yawDeg" in truth:
            error = min(_angle(pred["yawDeg"] + shift, truth["yawDeg"], 180)
                        for shift, d in ((0, d0), (90, d1)) if d <= min(d0, d1)+1e-6)
            angle_bad = error > YAW_DEG
        if truth.get("embeddedInWall") and not pred.get("embeddedInWall"):
            errors.append("missingEmbedRelation")
    elif kind == "openings":
        if pred["kind"] != truth.get("kind", pred["kind"]):
            errors.append("openingType")
        if abs(pred["clearWidthMm"] - truth.get("clearWidthMm", pred["clearWidthMm"])) > OPENING_WIDTH_MM:
            errors.append("openingWidth")
        if "widthCeilingMm" in truth and pred["clearWidthMm"] - truth["widthCeilingMm"] > .01:
            errors.append("overclaimedNetOpeningWidth")
        if "grossWidthMm" in truth and (not _number(pred.get("grossWidthMm")) or
                abs(pred["grossWidthMm"] - truth["grossWidthMm"]) > 10):
            errors.append("openingGrossWidthUnproved")
        if "clearWidthLowerBoundMm" in pred and (not _number(pred["clearWidthLowerBoundMm"]) or
                abs(pred["clearWidthMm"] - pred["clearWidthLowerBoundMm"]) > .01):
            errors.append("inconsistentNetOpeningBound")
        if "physicalHostIds" in truth:
            observed = [pred["hostId"]]
            if pred.get("peerHostId") is not None:
                observed.append(pred["peerHostId"])
            if associated is None or {associated.get(h) for h in observed} != set(truth["physicalHostIds"]):
                errors.append("wrongPhysicalOpeningHost")
        if "sillHeightMm" in truth and abs(pred["sillHeightMm"] - truth["sillHeightMm"]) > 5:
            errors.append("openingSill")
        if truth.get("axisRequired"):
            axis = pred.get("axisMm")
            if (not isinstance(axis, (list, tuple)) or len(axis) != 2 or not all(_number(x) for x in axis)
                    or abs(math.hypot(*axis) - 1) > .01):
                errors.append("openingAxisUnproved")
            else:
                target = truth["axisMm"]
                angle_bad = _angle(math.degrees(math.atan2(axis[1],axis[0])),
                    math.degrees(math.atan2(target[1],target[0])), 180) > YAW_DEG
        if "yawDeg" in truth:
            if "yawDeg" not in pred:
                errors.append("orientationNotReported")
            else:
                angle_bad = _angle(pred["yawDeg"], truth["yawDeg"], truth.get("yawPeriod", 360)) > YAW_DEG
    elif kind == "equipment":
        if pred["category"] != truth.get("category", pred["category"]):
            errors.append("wrongEquipment")
        if "sizeMm" in truth and any(abs(x-y) > max(30, .05*y)
                                      for x, y in zip(pred["sizeMm"], truth["sizeMm"], strict=True)):
            errors.append("equipmentDimensions")
        if "yawDeg" in truth:
            angle_bad = _angle(pred["yawDeg"], truth["yawDeg"], truth.get("yawPeriod", 360)) > YAW_DEG
    if angle_bad:
        errors.append("orientation")
    return errors, angle_bad


def _calibrated(blueprint, allowed):
    by_id = {g["id"]: g["status"] for g in blueprint["groups"]}
    hosts = {r["id"]: r for c in ("walls", "fences") for r in blueprint[c]}
    def eligible(row):
        return (row["status"] in allowed and
                ("groupId" not in row or by_id[row["groupId"]] in allowed))
    return {c: [row for row in blueprint[c] if eligible(row)
                and (c != "openings" or eligible(hosts[row["hostId"]]))] for c in ROOMS}


@dataclass(frozen=True)
class Footprint:
    key: str
    category: str
    polygon: tuple
    box: tuple


def _shape(row, category):
    if category == "walls":
        a, b = row["startMm"], row["endMm"]
        dx, dy = _sub(b, a)
        norm = row["thicknessMm"] / (2 * math.hypot(dx, dy))
        normal = (-dy * norm, dx * norm)
        pts = tuple((x + s * normal[0], y + s * normal[1])
                    for (x, y), s in ((a, 1), (b, 1), (b, -1), (a, -1)))
    elif category == "columns":
        # Circular/H profiles are not rectangles and are not credited by this check.
        if row["shape"] != "rect":
            return None
        x, y = row["centerMm"]
        co, si = math.cos(math.radians(row["yawDeg"])), math.sin(math.radians(row["yawDeg"]))
        w, h = row["widthMm"]/2, row["depthMm"]/2
        pts = tuple((x + a*co - b*si, y + a*si + b*co)
                    for a, b in ((-w, -h), (w, -h), (w, h), (-w, h)))
    else:
        return None
    xs, ys = zip(*pts)
    return Footprint(row["id"], category, pts, (min(xs), min(ys), max(xs), max(ys)))


def _convex_overlap(a, b):
    for polygon in (a, b):
        for p, q in zip(polygon, polygon[1:] + polygon[:1], strict=True):
            dx, dy = _sub(q, p)
            norm = math.hypot(dx, dy)
            axis = (dy / norm, -dx / norm)
            va, vb = [_dot(x, axis) for x in a], [_dot(x, axis) for x in b]
            if min(max(va), max(vb)) - max(min(va), min(vb)) <= 2:
                return False
    return True


def _plan_checks(predicted, lookup, truth):
    permitted = {frozenset(ids) for ids in truth.get("permittedContacts", ())}
    footprints = sorted((f for c in ("walls", "columns") for r in predicted[c]
                         if (f := _shape(r, c)) is not None), key=lambda f: (f.box[0], f.key))
    hits, pairs = [], 0
    for i, a in enumerate(footprints):
        for j in range(i+1, len(footprints)):
            b = footprints[j]
            if b.box[0] >= a.box[2]:
                break
            pairs += 1
            if pairs > PAIR_LIMIT:
                raise ValidationError("plan overlap check work cap exceeded")
            match_ids = frozenset((lookup.get(a.key), lookup.get(b.key)))
            if (a.box[3] <= b.box[1] or b.box[3] <= a.box[1] or match_ids in permitted):
                continue
            if _convex_overlap(a.polygon, b.polygon):
                hits.append([a.key, b.key])
    walls = predicted["walls"] + predicted["fences"]
    obstructions = []
    work = 0
    # Use the *authored* clear aperture, not a possibly incorrect candidate width/position.
    for hole in truth["openings"]:
        if "axisMm" not in hole:
            continue
        center, axis = hole["centerMm"], hole["axisMm"]
        normal, half = (-axis[1], axis[0]), hole["clearWidthMm"]/2
        for r in walls:
            work += 1
            if work > PAIR_LIMIT:
                raise ValidationError("opening obstruction check work cap exceeded")
            a, b = r["startMm"], r["endMm"]
            da, db = _sub(a, center), _sub(b, center)
            # Count aligned spans across a labelled opening; oblique/path or height clearance
            # requires an actual VC mesh check and is not covered here.
            if max(abs(_dot(da, normal)), abs(_dot(db, normal))) > 60:
                continue
            left, right = sorted((_dot(da, axis), _dot(db, axis)))
            closed = min(right, half) - max(left, -half)
            if closed > 50:
                obstructions.append({"opening": hole["id"], "predictedSpan": r["id"],
                                     "obstructedMm": round(closed, 3)})
    return {"wallOrRectangularColumnPairs": hits, "inlineOpeningObstructions": obstructions,
            "duplicateFenceSpans": _duplicate_fences(predicted["fences"]),
            "scope": "planar wall/rectangular-column footprint overlaps and inline aperture only",
            "threeDimensionalClashCount": None, "threeDimensionalStatus": "NOT_ASSESSED_3D"}


def _duplicate_fences(rows):
    # Reverse an endpoint order without excusing slight numeric duplicate drift.
    pairs = []
    points = sorted((_mid(r)[0], r["id"], i) for i, r in enumerate(rows))
    xs = [t[0] for t in points]
    k = 0
    for m, (x, _, i) in enumerate(points):
        for n in range(m+1, bisect.bisect_right(xs, x+3)):
            k += 1
            if k > PAIR_LIMIT:
                raise ValidationError("fence duplicate check work cap exceeded")
            other = rows[points[n][2]]
            a, b = rows[i]["startMm"], rows[i]["endMm"]
            p, q = other["startMm"], other["endMm"]
            if min(max(math.dist(a,p), math.dist(b,q)), max(math.dist(a,q), math.dist(b,p))) <= 3:
                pairs.append([rows[i]["id"], other["id"]])
    return pairs


def _check_truth(t):
    if not t.get("caseId") or not t.get("classes") or set(t["classes"]) - set(ROOMS):
        raise ValidationError("independent labels have missing/invalid evaluation classes")
    if not re.fullmatch("[0-9a-fA-F]{64}", t.get("inputSha256", "")):
        raise ValidationError("labels must pin the exact input SHA-256")
    ix = {}
    def pt(row, name):
        p = row.get(name)
        if not isinstance(p, (list, tuple)) or len(p) != 2 or not all(_number(x) for x in p):
            raise ValidationError(f"invalid truth coordinate: {name}")
        return p
    pt(t, "focusMm")
    for kind in (*ROOMS, "negative"):
        if not isinstance(t.get(kind), list):
            raise ValidationError(f"invalid truth {kind} collection")
        for row in t[kind]:
            key = row.get("id")
            if not key or key in ix:
                raise ValidationError("empty/duplicate truth id")
            ix[key] = kind
            label_kind = row.get("predictedClass") if kind == "negative" else kind
            if label_kind not in ROOMS:
                raise ValidationError("invalid hard-negative class")
            if label_kind in ("walls", "fences"):
                if math.dist(pt(row, "startMm"), pt(row, "endMm")) <= .001:
                    raise ValidationError("degenerate true span")
            else:
                pt(row, "centerMm")
            if kind == "negative" and not row.get("tag"):
                raise ValidationError("hard negative missing attack tag")
            if "axisMm" in row and abs(math.hypot(*pt(row, "axisMm")) - 1) > 1e-9:
                raise ValidationError("authored opening axis must be a unit vector")
            for dim in ("sizeMm", "yawDeg", "widthMm", "depthMm", "thicknessMm",
                        "clearWidthMm", "sillHeightMm", "grossWidthMm", "widthCeilingMm"):
                if dim in row:
                    v = row[dim] if dim == "sizeMm" else (row[dim],)
                    if len(v) != (3 if dim == "sizeMm" else 1) or not all(_number(x) for x in v):
                        raise ValidationError(f"invalid truth field: {dim}")
            if row.get("yawPeriod", 360) not in (90, 180, 360):
                raise ValidationError("unsupported authored yaw symmetry")
    if any(len(pair) != 2 or any(x not in ix or ix[x] == "negative" for x in pair)
           for pair in t.get("permittedContacts", ())):
        raise ValidationError("undocumented or dangling permitted contact")
    for row in t["openings"]:
        if "physicalHostIds" in row and (not row["physicalHostIds"] or
                len(set(row["physicalHostIds"])) != len(row["physicalHostIds"]) or
                any(ix.get(host) not in ("walls", "fences") for host in row["physicalHostIds"])):
            raise ValidationError("authored opening contains missing or invalid physical host identifiers")
        if "postAnchorsMm" in row:
            points = row["postAnchorsMm"]
            if not isinstance(points, list) or len(points) != 2:
                raise ValidationError("authored gate requires exactly two distinct physical post anchors")
            if math.dist(*(pt({"pos": p}, "pos") for p in points)) <= 100:
                raise ValidationError("authored gate post anchors are degenerate")


def score(blueprint, truth, schema, *, source_label=None, artifact_root=None):
    _check_truth(truth)
    validate(blueprint, schema, source_sha=truth["inputSha256"], source_label=source_label,
             artifact_root=artifact_root, unit_calibration=truth.get("unitCalibration"))
    return {"caseId": truth["caseId"], "datasetKind": truth["datasetKind"],
            "mode": blueprint["recognitionMode"], "coverage": blueprint["source"].get("coverage"),
            "committed": _score_lane(_calibrated(blueprint, COMMITTED), truth),
            "includingPreview": _score_lane(_calibrated(blueprint, PREVIEW), truth),
            "unresolvedCount": (sum(r["status"] == "RED_UNRESOLVED"
                                    for c in ROOMS for r in blueprint[c])
                                + sum(r["severity"] == "RED" for r in blueprint["issues"])),
            "rejectedSchemaRows": 0}


def _score_lane(by_kind, truth):
    totals, breakdown, reverse, negatives = Counter(), {}, {}, Counter()
    negative_total, negative_pairs = Counter(), []
    missed_tight, total_tight, negative_work = 0, 0, 0
    deferred_unknowns = []
    # A valid opening can cite only a geometrically associated wall or fence in the
    # same drawing. Score its potential hosts first regardless of label file ordering.
    for cls in (c for c in ROOMS if c in truth["classes"]):
        predicted = sorted(by_kind[cls], key=lambda x: x["id"])
        expected = sorted(truth[cls], key=lambda x: x["id"])
        assignments = _matching(cls, predicted, expected)
        good, blocked, facing, thick = [], [], [], []
        got, seen, correct = set(), set(), set()
        for i, j in assignments:
            p, t = predicted[i], expected[j]
            got.add(i)
            seen.add(j)
            reverse[p["id"]] = t["id"]
            if cls == "walls" and "thicknessMm" in t:
                thick.append(abs(p["thicknessMm"] - t["thicknessMm"]))
            errors, bad = _properties(cls, p, t, reverse)
            if bad:
                facing.append(p["id"])
            if errors:
                blocked.append({"prediction": p["id"], "truth": t["id"], "errors": errors})
            else:
                good.append([p["id"], t["id"]])
                correct.add(j)
        missing = [t["id"] for j, t in enumerate(expected) if j not in seen]
        unsatisfied = [t["id"] for j, t in enumerate(expected) if j not in correct]
        critical = [t["id"] for j, t in enumerate(expected) if j not in correct and t.get("critical", True)]
        collisions = [t for t in truth["negative"] if t["predictedClass"] == cls]
        negative_total.update(n["tag"] for n in collisions)
        # Count unique false predictions per cohort and their affected authored negatives,
        # even when duplicate outputs refer to the same forbidden drawing entity.
        deferred = set()
        for i,p in enumerate(predicted):
            if i in got:
                continue
            cohort = {}
            for n in collisions:
                negative_work += 1
                if negative_work > PAIR_LIMIT:
                    raise ValidationError("hard-negative comparison work cap exceeded")
                cost = _negative_metric(cls, p, n)
                if cost is not None:
                    tag = n["tag"]
                    candidate = (cost, n["id"])
                    if tag not in cohort or cohort[tag] > candidate:
                        cohort[tag] = candidate
            for tag, (_, id_) in sorted(cohort.items()):
                if tag == "UNSUPPORTED_AMBIGUITY" and p["status"] == "ASSUMED_PREVIEW" and len(cohort) == 1:
                    deferred_unknowns.append({"prediction": p["id"], "reference": id_})
                    deferred.add(i)
                    continue
                negatives[tag] += 1
                negative_pairs.append({"prediction": p["id"], "negative": id_, "cohort": tag})
        extra = [p["id"] for i, p in enumerate(predicted) if i not in got and i not in deferred]
        comparable = len(predicted) - len(deferred)
        if cls == "fences":
            tight = [j for j, row in enumerate(expected) if row.get("tag") == "TIGHT_REAL_FENCE"]
            total_tight += len(tight)
            missed_tight += sum(j not in correct for j in tight)
        breakdown[cls] = {"truth": len(expected), "predictions": comparable,
            "deferredIndeterminateCount": len(deferred),
            "spatialMatches": len(assignments), "spatialPrecision": _ratio(len(assignments), comparable),
            "spatialRecall": _ratio(len(assignments), len(expected)),
            "precision": _ratio(len(good), comparable), "recall": _ratio(len(good), len(expected)),
            "correct": good, "misplaced": blocked, "wrongOrientation": facing,
            "extra": extra, "missing": missing, "unmetTruth": unsatisfied,
            "wallThicknessMaeMm": _ratio(sum(thick), len(thick)), "thicknessSampleCount": len(thick)}
        totals.update({"correctPlacementCount": len(good), "wrongPlacementCount": len(extra) + len(blocked),
                       "wrongOrientationCount": len(facing), "criticalMissingCount": len(critical)})
    plan = _plan_checks({c: by_kind[c] if c in truth["classes"] else [] for c in ROOMS}, reverse, truth)
    counts = dict(totals)
    counts.update({"planarOverlapCount": len(plan["wallOrRectangularColumnPairs"]),
                   "inlineObstructionCount": len(plan["inlineOpeningObstructions"]),
                   "duplicateFenceSpanCount": len(plan["duplicateFenceSpans"]), "clashCount3D": None})
    return {"totals": counts, "classes": breakdown,
            "hardNegatives": {"truthCounts": dict(negative_total), "falsePredictionCounts": dict(negatives),
                              "pairs": negative_pairs, "tightFenceTruthCount": total_tight,
                              "tightFenceMisses": missed_tight},
            "deferredIndeterminate": deferred_unknowns, "collisionChecks": plan}
