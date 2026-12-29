"""Bounded local blueprint validation. No CAD or geometry reconstruction in Python."""
import hashlib
import json
import math
import ntpath
import os
from pathlib import Path, PureWindowsPath
import re
import stat
from xml.etree import ElementTree

OBJECT_ROLES = {"symbol":"非设备图符","component":"附属件","carrier":"承载物","cabinet":"控制柜","pivot":"回转支架","inspection":"称重检测","scanner":"扫码器","agv":"移动机器人或AGV料车","track":"导轨或地轨","turntable":"转盘","accessory":"配套设备","cart":"物料车","conveyor":"输送机","rack":"料架","workstation":"工作台","positioner":"变位机","robot":"机器人","machine":"机床","non_target":"非独立边界","hold":"待核","fence":"围栏"}
EVIDENCE_REASONS = {"caption":"重复轮廓内标注一致","object":"图块用途","passage":"通道或运输标记","through_lines":"贯穿线拼接","supports":"围护支承","crossing":"穿越或净距待核","no_mount":"缺围护构造证据","conflict":"构造与类别不一致","shared":"共用构件边，保留原件"}


def review_advice(h):
    role = h.get("role")
    if role:
        return EVIDENCE_REASONS[h["why"]]+" · "+OBJECT_ROLES[role]
    kind = ("墙","围栏","干扰","输送机","料架","工作台","机器人","机床")[h["label"]]
    basis = {"nearby":"邻域","source":"源线","profile":"设备轮廓","empty":"无有效窗口"}[h["basis"]]
    return "{} {} {:.0%}".format(basis,kind,h["score"]) if h["score"]>=.75 else basis+" 证据不足"


_LIMIT = 128 * 1024 * 1024
_IDS = re.compile(r"[A-Za-z0-9_.:-]{1,96}\Z")
_SHA = re.compile(r"[0-9a-f]{64}\Z")
_STATES = {"VERIFIED", "ASSUMED_PREVIEW", "USER_CONFIRMED", "RED_UNRESOLVED"}
_KINDS = {"wall_loop", "wall_partition", "column_grid", "fence_ring", "equipment_family"}
_OWNER_KINDS = ("walls", "columns", "fences", "openings", "equipment")
_ROLES = {"wall_body":"walls", "column":"columns", "fence_panel":"fences", "fence_post":"fences",
          "lintel":"openings", "sill":"openings", "equipment":"equipment"}
_LOCAL_RED = {"AMBIGUOUS_GEOMETRY", "UNLABELED_CLOSED_FACE", "UNCERTAIN_FENCE_HOST",
              "UNRESOLVED_LOCAL_OPENING", "LOCAL_DENSITY_CAP", "LOCAL_EXPANSION_LIMIT",
              "LOCAL_MEDIAL_BUDGET", "WALL_COMPLETELY_OCCLUDED"}
_UNITS = (1, 2, 4, 5, 6, 7, 10, 13, 14)
_WIN_RESERVED = getattr(ntpath, "isreserved", None)


def _reserved(part):
    return _WIN_RESERVED(part) if _WIN_RESERVED is not None else PureWindowsPath(part).is_reserved()


class ContractError(ValueError):
    """The blueprint is not safe to consume."""


def require(condition, code):
    if not condition:
        raise ContractError(code)


_PROFILE_BOUNDS = {"wall": (1000, 60000), "column": (300, 60000), "fence": (400, 12000),
                   "door": (500, 60000), "proxy": (50, 30000), "singleWidth": (50, 1200)}
DEFAULT_MM = dict(zip(_PROFILE_BOUNDS, (3000, 3000, 2000, 2100, 1600, 200)))


def profile_mm(values):
    if isinstance(values, str):
        parts = [s.strip() for s in values.replace("，", ",").split(",")]
        require(len(parts) == len(_PROFILE_BOUNDS) and all(re.fullmatch("[0-9]{1,5}", s) for s in parts),
                "DIMENSION_FORMAT")
        values = dict(zip(_PROFILE_BOUNDS, map(int, parts)))
    require(isinstance(values, dict) and values.keys() == _PROFILE_BOUNDS.keys(), "DIMENSION_FORMAT")
    for key, (low, high) in _PROFILE_BOUNDS.items():
        require(type(values[key]) is int and low <= values[key] <= high, "DIMENSION_RANGE")
    require(values["door"] <= values["wall"], "DOOR_ABOVE_WALL")
    return {key: values[key] for key in _PROFILE_BOUNDS}


def safe_path(path, *, directory=False):
    """Require an existing local path, not a link/junction/reparse point."""
    raw = os.fspath(path)
    require(isinstance(raw, str) and raw and not any(ord(c) < 32 for c in raw), "PATH_FORMAT")
    if os.name == "nt":
        w = PureWindowsPath(raw)
        require(not raw.startswith(("\\\\", "//")) and not (w.anchor and not w.is_absolute())
                and not any(":" in part or part.endswith((" ", ".")) or _reserved(part)
                            for part in w.parts if part not in (w.anchor, "..", ".")), "PATH_FORMAT")
    p = Path(os.path.abspath(raw))
    try:
        for entity in (*reversed(p.parents), p):
            st = entity.lstat()
            require(not stat.S_ISLNK(st.st_mode) and not (getattr(st, "st_file_attributes", 0) & 0x400),
                    "PATH_REPARSE")
            require((stat.S_ISDIR(st.st_mode) if directory or entity != p else stat.S_ISREG(st.st_mode)),
                    "PATH_TYPE")
    except OSError:
        raise ContractError("PATH_UNAVAILABLE") from None
    return p


def _bounded_read(path, limit):
    with path.open("rb") as f:
        data = f.read(limit + 1)
    require(0 < len(data) <= limit, "FILE_SIZE")
    return data


def _pairs(items):
    obj = {}
    for k, v in items:
        require(k not in obj, "DUPLICATE_JSON_KEY")
        obj[k] = v
    return obj


def _nonfinite(_):
    raise ContractError("NONFINITE_JSON")


def _id(value):
    require(isinstance(value, str) and _IDS.fullmatch(value), "INVALID_ID")
    return value


def _sha(value):
    return isinstance(value, str) and _SHA.fullmatch(value)


def _number(value, *, lower=-1e12, upper=1e12):
    require(type(value) in (int, float) and lower <= value <= upper and math.isfinite(value), "INVALID_NUMBER")
    return value


def _xy(value):
    require(isinstance(value, list) and len(value) == 2, "INVALID_POINT")
    return tuple(_number(v) for v in value)


def _rows(obj, key, limit=100000):
    seq = obj.get(key)
    require(isinstance(seq, list) and len(seq) <= limit and all(isinstance(r, dict) for r in seq), "INVALID_" + key.upper())
    return seq


def _index(rows):
    result = {}
    for row in rows:
        key = _id(row.get("id"))
        require(key not in result, "DUPLICATE_ID")
        result[key] = row
    return result


def _status(r):
    state = r.get("status")
    require(isinstance(state, str) and state in _STATES, "INVALID_STATUS")
    return state


def _svg_relative(raw):
    require(isinstance(raw, str) and raw and len(raw) <= 240 and "\\" not in raw,
            "SVG_PATH")
    parts = raw.split("/")
    require(all(re.fullmatch(r"[A-Za-z0-9_.-]{1,96}", part) and part not in (".", "..") and
                not part.endswith((" ", ".")) and not _reserved(part)
                for part in parts) and parts[-1].lower().endswith(".svg"), "SVG_PATH")
    return parts


def _validate_svg(path):
    data = _bounded_read(path, 5 * 1024 * 1024)
    # C# emits UTF-8 without declarations. Reject processing instructions
    # (including xml-stylesheet), entity declarations and alternate encodings
    # before parsing, because the desktop viewer opens the approved file.
    require(b"<!" not in data and b"<?" not in data and b"\x00" not in data, "SVG_ACTIVE_CONTENT")
    try:
        tree = ElementTree.fromstring(data.decode("utf-8", "strict"))
    except (ElementTree.ParseError, UnicodeError):
        raise ContractError("SVG_FORMAT") from None
    namespace = "{http://www.w3.org/2000/svg}"
    permitted = {"svg", "rect", "g", "path", "circle", "text"}
    attrs = {"viewBox", "width", "height", "x", "y", "cx", "cy", "r", "transform", "fill",
             "stroke", "d", "stroke-width", "font-size"}
    require(tree.tag == namespace + "svg", "SVG_FORMAT")
    try:
        box = [float(v) for v in tree.attrib.get("viewBox", "").split()]
    except ValueError:
        raise ContractError("SVG_BOUNDS") from None
    require(len(box) == 4 and box == [-7500.0, -7500.0, 15000.0, 15000.0], "SVG_BOUNDS")
    for i, element in enumerate(tree.iter()):
        require(i <= 40000 and element.tag.startswith(namespace) and
                element.tag[len(namespace):] in permitted and not (set(element.attrib) - attrs)
                and all(re.fullmatch(r"[-+A-Za-z0-9#., ()]+", value)
                        for value in element.attrib.values())
                and all("url" not in value.lower() and "javascript" not in value.lower()
                        for value in element.attrib.values()), "SVG_ACTIVE_CONTENT")
def local_review_hints(home, safe, token, rows, decisions):
    """Local categorical frequency learner. No authority over geometry."""
    import tempfile
    from collections import Counter, defaultdict
    labels = ("干扰", "遗漏", "已核实")
    cache = home/"context-review.v1.local"
    memory = {}
    if cache.exists():
        with safe(cache).open("rb") as f:
            data = json.loads(f.read(2_000_001))
        if not isinstance(data, dict) or len(data)>8192:
            raise ValueError("invalid feedback")
        for k, v in data.items():
            if (isinstance(k,str) and _SHA.fullmatch(k) and isinstance(v,list) and len(v)==2
                    and isinstance(v[0],str) and _SHA.fullmatch(v[0]) and v[1] in labels):
                memory[k] = v

    keys = {}
    before = memory.copy()
    for row in rows:
        _, gid, kind, cause, state, matched, count, owners = row[:8]
        # Only the group type, evidence and coverage bins transfer across files.
        signature = (kind,cause,state,min(count,8),min(matched,8),min(len(owners.split()),4))
        bucket = hashlib.sha256(repr(signature).encode()).hexdigest()
        keys[gid] = bucket
        identity = hashlib.sha256((token+"/"+gid).encode()).hexdigest()
        if decisions.get(gid) in labels:
            memory[identity] = [bucket,decisions[gid]]
        else:
            memory.pop(identity,None)
    if before != memory:
        memory = dict(list(memory.items())[-8192:])
        with tempfile.NamedTemporaryFile("w",dir=home,encoding="ascii",delete=False) as f:
            json.dump(memory,f)
        os.replace(f.name,cache)
    counts = defaultdict(Counter)
    for bucket, choice in memory.values():
        counts[bucket][choice] += 1
    hints = {}
    for gid,bucket in keys.items():
        votes = counts.get(bucket)
        if not votes or gid in decisions:
            continue
        choice,n = votes.most_common(1)[0]
        total = sum(votes.values())
        if n>=3 and n>=.8*total:
            hints[gid] = "同类历史 {} ({}/{})".format(choice,n,total)
    return hints


class Blueprint:
    @classmethod
    def load(cls, path, expected_sha=None):
        p = safe_path(path)
        require(p.suffix.lower() == ".json", "BLUEPRINT_FORMAT")
        try:
            raw = _bounded_read(p, _LIMIT)
            data = json.loads(raw, object_pairs_hook=_pairs, parse_constant=_nonfinite)
        except (OSError, ValueError, RecursionError, OverflowError) as exc:
            if isinstance(exc, ContractError):
                raise
            raise ContractError("BLUEPRINT_READ") from None
        try:
            return cls(p, data, hashlib.sha256(raw).hexdigest(), expected_sha)
        except (TypeError, KeyError, IndexError, OverflowError):
            raise ContractError("INVALID_CONTRACT") from None

    def __init__(self, path, data, digest, expected_sha):
        require(isinstance(data, dict) and data.get("schemaVersion") == "blueprint.v1" and
                data.get("units") == "mm", "SCHEMA_VERSION")
        self.path = path
        self.digest = digest
        self.dimensions = profile_mm(data.get("dimensionsMm", DEFAULT_MM))
        self._has_profile = "dimensionsMm" in data
        self._source = src = data.get("source")
        require(isinstance(src, dict) and _sha(src.get("sha256")) and
                src.get("coverage") in ("COMPLETE", "PARTIAL") and
                isinstance(src.get("lossCounts"), dict), "SOURCE_CONTRACT")
        require(expected_sha is None or (_sha(expected_sha) and src["sha256"] == expected_sha), "SOURCE_DIGEST")
        # Old receipts only carried lossCounts. The new alias must never
        # contradict it or let an INFO entry reclassify a fatal condition.
        for field in ("lossCounts", "infoCounts", "fatalLossCounts"):
            ledger = src.get(field, {})
            require(isinstance(ledger, dict) and len(ledger) <= 512 and all(
                isinstance(k, str) and re.fullmatch("[A-Z][A-Z0-9_]{0,95}", k)
                and type(n) is int and 0 <= n <= 2147483647 for k,n in ledger.items()), "SOURCE_LOSS_LEDGER")
        self._fatal = src.get("fatalLossCounts",src["lossCounts"])
        info = src.get("infoCounts",{})
        require(self._fatal == src["lossCounts"] and not set(info).intersection(self._fatal) and
                not set(info).intersection({"UNKNOWN_UNITS","UNIT_CONFLICT","NONPLANAR_INSERTS_ONLY","UNRESOLVED_XREF","BLOCK_CYCLE","DEPTH_LIMIT",
                                            "READER_ERROR","GLOBAL_EXPANSION_LIMIT","GLOBAL_TRUNCATION"}),
                "SOURCE_LEDGER_CONTRADICTION")
        require(src.get("modelSpaceOnly") is True, "SOURCE_SCOPE")
        self._groups = _index(_rows(data, "groups", 30000))
        for group in self._groups.values():
            require(group.get("kind") in _KINDS and isinstance(group.get("label"), str)
                    and len(group["label"]) <= 240 and type(group.get("memberCount")) is int
                    and group["memberCount"] >= 0, "GROUP_CONTRACT")
            _status(group)
            if group.get("svgSliceRelPath") is not None:
                _svg_relative(group["svgSliceRelPath"])
        self._issues = _index(_rows(data, "issues", 12000))
        for issue in self._issues.values():
            _xy(issue.get("positionMm"))
            require(issue.get("severity") in ("RED", "YELLOW", "INFO") and
                    _id(issue.get("code")) and isinstance(issue.get("summary"), str)
                    and len(issue["summary"]) <= 240, "ISSUE_CONTRACT")
            require(issue.get("groupId") is None or issue["groupId"] in self._groups, "ISSUE_GROUP")
            if issue.get("svgSliceRelPath") is not None:
                _svg_relative(issue["svgSliceRelPath"])
        self._owners, self._kinds = {}, {}
        actual_counts = {key:0 for key in self._groups}
        for kind in _OWNER_KINDS:
            for row in _rows(data, kind):
                ident = _id(row.get("id"))
                require(ident not in self._owners, "DUPLICATE_OWNER")
                self._owners[ident], self._kinds[ident] = row, kind
                _status(row)
                if kind != "openings":
                    group_id = _id(row.get("groupId"))
                    require(group_id in self._groups and
                            row["status"] == self._groups[group_id]["status"], "OWNER_GROUP")
                    actual_counts[group_id] += 1
                if row["status"] == "VERIFIED":
                    refs = row.get("sourceIds")
                    require(isinstance(refs, list) and 0 < len(refs) <= 256 and
                            all(isinstance(s, str) and 0 < len(s) <= 2048 for s in refs)
                            and len(set(refs)) == len(refs), "OWNER_PROVENANCE")
        require(all(n == self._groups[k]["memberCount"] for k, n in actual_counts.items()), "GROUP_SIZE")
        for ident, row in self._owners.items():
            kind = self._kinds[ident]
            if kind == "openings":
                self._opening(row)
            if kind == "equipment":
                self._equipment(row)
            if self._has_profile and kind in ("walls", "columns", "fences"):
                require(row.get("heightMm") == self.dimensions[kind[:-1]], "OWNER_HEIGHT")
                if kind == "walls" and row.get("sourceKind", "").startswith("single"):
                    require(row.get("thicknessMm") == self.dimensions["singleWidth"], "OWNER_THICKNESS")
        self._assembly = asm = data.get("assembly3d")
        require(isinstance(asm, dict) and asm.get("version") == "assembly3d.v1" and
                asm.get("scope") == "BLUEPRINT_PARAMETER_ENVELOPES" and
                asm.get("status") in ("ASSESSED", "PARTIAL") and
                asm.get("inputCoverage") in ("COMPLETE", "PARTIAL") and
                type(asm.get("automatic3dPlacementAllowed")) is bool and
                asm.get("nativeVcMesh") == "NOT_RUN", "ASSEMBLY_CONTRACT")
        require(asm["inputCoverage"] == src["coverage"], "SOURCE_ASSEMBLY_CONTRADICTION")
        source_clean = (src["coverage"] == "COMPLETE" and type(src.get("insUnits")) is int and
                        src["insUnits"] in _UNITS and not any(self._fatal.values()))
        if not source_clean:
            require(src["coverage"] == "PARTIAL" and asm["status"] == "PARTIAL" and
                    asm["automatic3dPlacementAllowed"] is False and
                    not any(row["status"] == "VERIFIED" for row in self._owners.values()) and
                    not any(row["status"] == "VERIFIED" for row in self._groups.values()),
                    "SOURCE_ASSEMBLY_CONTRADICTION")
        if asm["status"] == "PARTIAL":
            require(asm["automatic3dPlacementAllowed"] is False, "PARTIAL_AUTOMATIC_CONTRADICTION")
        self._volumes = _index(_rows(asm, "volumes", 200000))
        self._segments = _index(_rows(asm, "fenceSegments", 200000))
        self._candidates=_rows(data,"candidateReview",8192) if "candidateReview" in data else []
        seen=set()
        for a in self._candidates:
            key=_id(a["groupId"])
            _xy(a["positionMm"])
            require(key not in seen and re.fullmatch("G[0-9]+",key) and
                    isinstance(a["cause"],str) and re.fullmatch("[A-Za-z0-9_]{1,96}",a["cause"]) and
                    type(a["sources"]) is int and type(a["matched"]) is int and
                    0<=a["matched"]<=a["sources"] and isinstance(a["owners"],list) and
                    len(a["owners"])<=1024 and all(isinstance(k,str) and re.fullmatch("[A-Za-z][0-9]+",k)
                    and k in self._owners for k in a["owners"]), "REVIEW_LINK")
            seen.add(key)
        if "candidateReview" in data:
            require(seen=={g for g,r in self._groups.items() if r["status"]=="RED_UNRESOLVED"},"REVIEW_LINK")
        self._validate_assembly()
        self._column_jambs()
        self._validate_structural_clearances(data)
        self._check_review(data)
        if asm["automatic3dPlacementAllowed"]:
            self._prerequisites()
            require(any(r["status"] == "VERIFIED" for r in self._volumes.values()),
                    "AUTOMATIC_EMPTY_CONTRADICTION")

    def _column_jambs(self):
        """Check only the linked opening, its prism and its two finished bearing faces."""
        from collections import defaultdict
        doors = {i: r for i, r in self._owners.items() if self._kinds[i] == "openings" and "columnJambDepthMm" in r}
        if not doors:
            return
        parts, holes = defaultdict(list), defaultdict(list)
        for v in self._volumes.values():
            parts[v["ownerId"]].append(v)
        for v in _rows(self._assembly, "apertures"):
            holes[_id(v.get("ownerId"))].append(v)
        top = self.dimensions["wall"]
        tol = .020001
        for key, door in doors.items():
            x, y = door["centerMm"]
            u, v = door["axisMm"]
            a, b = door["clearWidthMm"] / 2, door["columnJambDepthMm"] / 2
            height = door["clearHeightMm"]
            require(a >= 400-.000001 and abs(math.hypot(u, v)-1) < .000001 and
                    height == self.dimensions["door"] and abs(door["grossWidthMm"]-a*2) <= tol,
                    "COLUMN_JAMB_DIMENSIONS")

            def local(point):
                i, j = _xy(point)
                return (i-x)*u+(j-y)*v, (j-y)*u-(i-x)*v

            def supported(item, sign):
                if item["zMinMm"] > tol or item["zMaxMm"] < top-tol:
                    return False
                points = [local(p) for p in item.get("polygonMm", ())]
                if not points or any(t*sign < a-tol for t, _ in points):
                    return False
                for k, (s, z) in enumerate(points):
                    t, w = points[k-1]
                    if (max(abs(s*sign-a), abs(t*sign-a)) <= tol and
                            min(z, w) <= -b+tol and max(z, w) >= b-tol):
                        return True
                return False

            def prism(item, low, high):
                polygon = item.get("polygonMm")
                if (not isinstance(polygon, list) or len(polygon) != 4 or
                        item.get("zMinMm") != low or item.get("zMaxMm") != high):
                    return False
                corners = [local(p) for p in polygon]
                return (all(any(abs(t-i) <= tol and abs(w-j) <= tol for t, w in corners)
                            for i in (-a, a) for j in (-b, b)) and
                        all(abs(t-corners[k-1][0]) <= tol or abs(w-corners[k-1][1]) <= tol
                            for k, (t, w) in enumerate(corners)))

            first, second = door["hostId"], door["peerHostId"]
            require(any(supported(s, -1) for s in parts[first]) and
                    len(parts[second]) == 1 and supported(parts[second][0], 1), "COLUMN_JAMB_CONTACT")
            require(len(holes[key]) == 1 and holes[key][0].get("hostId") == first and
                    holes[key][0].get("peerHostId") == second and holes[key][0].get("kind") == "swing_door" and
                    prism(holes[key][0], 0, height), "COLUMN_JAMB_APERTURE")
            require((height == top and not parts[key]) or
                    (height < top and len(parts[key]) == 1 and parts[key][0]["role"] == "lintel" and
                     prism(parts[key][0], height, top)), "COLUMN_JAMB_LINTEL")

    def _opening(self, row):
        kind = row.get("kind")
        require(kind in ("swing_door", "rolling_door", "sliding_door", "open_passage", "window",
                         "safety_gate", "light_curtain", "conveyor_pass_through"), "OPENING_KIND")
        role = "fences" if kind == "safety_gate" else "walls"
        first, second = _id(row.get("hostId")), _id(row.get("peerHostId"))
        if "columnJambDepthMm" in row:
            require(kind == "swing_door" and row["status"] == "VERIFIED" and self._has_profile and
                    self._kinds.get(first) == "walls" and self._kinds.get(second) == "columns" and
                    self._owners[second].get("shape") == "rect" and row.get("postAnchorsMm") is None,
                    "COLUMN_JAMB_HOST")
            _number(row["columnJambDepthMm"], lower=79.98, upper=550.02)
        else:
            require(first != second and self._kinds.get(first) == self._kinds.get(second) == role, "OPENING_HOST")
        if row["status"] == "VERIFIED":
            require(self._owners[first]["status"] == self._owners[second]["status"] == "VERIFIED", "OPENING_HOST_STATUS")
        _xy(row.get("centerMm"))
        _xy(row.get("axisMm"))
        _number(row.get("clearHeightMm"), lower=100, upper=100000)
        w = _number(row.get("clearWidthMm"), lower=100, upper=100000)
        _number(row.get("grossWidthMm"), lower=w-.01, upper=100000)
        sill = _number(row.get("sillHeightMm"), lower=0, upper=100000)
        require(kind == "window" or sill == 0, "NONWINDOW_SILL")
        require(row.get("functionalSafety") == "NOT_ASSESSED", "SAFETY_CLAIM")
        if kind == "safety_gate":
            points = row.get("postAnchorsMm")
            require(isinstance(points, list) and len(points) == 2 and _xy(points[0]) != _xy(points[1]), "GATE_ANCHORS")

    @staticmethod
    def _equipment(row):
        _xy(row.get("centerMm"))
        _number(row.get("yawDeg"), lower=-360, upper=360)
        _number(row.get("elevationMm", 0))
        size = row.get("sizeMm")
        require(isinstance(size, list) and len(size) == 3, "EQUIPMENT_SIZE")
        for v in size:
            _number(v, lower=.01, upper=100000)
        if row["status"] == "VERIFIED":
            hint = row.get("vcCatalogHint")
            require(isinstance(hint, str) and re.fullmatch(r"[A-Za-z0-9_.:{}-]{1,150}", hint)
                    and row.get("mirrored") is False, "EQUIPMENT_CATALOG")
            require(_number(row.get("matchScore"), lower=.95, upper=1.001) >= .95
                    and _number(row.get("matchMargin"), lower=.10, upper=1.001) >= .10, "EQUIPMENT_CONFIDENCE")
            off = row.get("catalogOriginToCenterMm")
            require(isinstance(off, list) and len(off) == 3, "EQUIPMENT_ORIGIN")
            for v in off:
                _number(v)

    def _check_review(self, data):
        self._process={}
        for hint in _rows(data,"processHints",8000) if "processHints" in data else ():
            owner=_id(hint.get("ownerId"))
            require(owner in self._owners and self._kinds[owner]=="equipment" and owner not in self._process
                    and hint.get("evidence") in ("axis_only","ports","conflicting_ports","operator","interface")
                    and type(hint.get("segments")) is int and 0<=hint["segments"]<=8000
                    and isinstance(hint.get("run"),str) and re.fullmatch(r"(?:T[0-9]{1,6})?",hint["run"]),
                    "PROCESS_HINT")
            if hint.get("yawDeg") is not None:_number(hint["yawDeg"],lower=-720,upper=720)
            self._process[owner]=hint
        self._review = {}
        signatures = set()
        for family in _rows(data, "equipmentReview", 64) if "equipmentReview" in data else ():
            group = _id(family.get("groupId"))
            g, sig = self._groups.get(group), family.get("signature")
            require(self._has_profile and group not in self._review and _sha(sig) and sig not in signatures
                    and g and g["kind"] == "equipment_family" and g["status"] == "ASSUMED_PREVIEW"
                    and "manual_model_choice" in g.get("evidence", ()), "REVIEW_GROUP")
            signatures.add(sig)
            observed, count = family.get("observed"), family.get("eligible")
            require(type(observed) is int and type(count) is int and 0 < count <= observed <= 1000000
                    and count == g["memberCount"] and type(family.get("reflected")) is bool, "REVIEW_COUNT")
            w, d = (_number(family.get(k), lower=300, upper=30000) for k in ("widthMm", "depthMm"))
            choices = _rows(family, "options", 3)
            keys = set()
            for choice in choices:
                key, angle = choice.get("catalogId"), choice.get("quarterTurn")
                require(isinstance(key, str) and re.fullmatch(r"[A-Za-z0-9_.:{}-]{1,128}", key)
                        and key.lower() not in keys and type(angle) is int and angle in range(4)
                        and choice.get("category") in ("robot", "conveyor", "container", "machine", "accessory",
                                                        "positioner", "packaging", "workstation", "agv")
                        and isinstance(choice.get("name"), str) and 0 < len(choice["name"]) <= 100
                        and all(c.isprintable() for c in choice["name"]), "REVIEW_MODEL")
                keys.add(key.lower())
                _number(choice.get("outlineScore"), lower=.5, upper=1)
                for field in ("sizeMm", "originToCenterMm"):
                    arr = choice.get(field)
                    require(isinstance(arr, list) and len(arr) == 3, "REVIEW_DIMENSIONS")
                    for value in arr:
                        _number(value, lower=1 if field=="sizeMm" else -1e6, upper=1e6)
                x, y, z = choice["sizeMm"]
                if angle % 2:
                    x, y = y, x
                require(.7699 <= x/w <= 1 and .7699 <= y/d <= 1 and 50 <= z <= 30000,
                        "MODEL_EXCEEDS_FOOTPRINT")
            orders = self._ordered.get(group, ())
            require(len(orders) == count and len({v["ownerId"] for v in orders}) == count,
                    "REVIEW_ASSEMBLY")
            for order in orders:
                row = order.get("equipment")
                require(row and row.get("status") == "ASSUMED_PREVIEW" and row.get("matchReason") == "DIMENSIONAL_PROXY"
                        and row.get("category") == "placeholder" and row.get("mirrored") is family["reflected"]
                        and row.get("vcCatalogHint") is None and row.get("elevationMm") == order["zMinMm"] == 0
                        and row["sizeMm"][2] == order["zMaxMm"] == self.dimensions["proxy"]
                        and abs(w-row["sizeMm"][0]) <= .01 and abs(d-row["sizeMm"][1]) <= .01
                        and len(order.get("polygonMm", ())) == 4, "REVIEW_FOOTPRINT")
                # Check that the authored rigid pose describes the signed volume.
                a = math.radians(row["yawDeg"])
                c, s = math.cos(a), math.sin(a)
                cx, cy = row["centerMm"]
                for (x, y), (i, j) in zip(order["polygonMm"], ((-1,-1),(1,-1),(1,1),(-1,1))):
                    u, v = row["sizeMm"][0]*i/2, row["sizeMm"][1]*j/2
                    require(abs(x-cx-u*c+v*s) < .002 and abs(y-cy-u*s-v*c) < .002, "REVIEW_POSE")
            specs=[v["equipment"].get("parametricSpec") for v in orders]
            if any(s is not None for s in specs):
                from .parametric import valid_spec
                require(valid_spec(specs[0]) and all(s==specs[0] for s in specs),"REVIEW_DIMENSIONS")
                family=dict(family,parametricSpec=specs[0])
            related=family.get("similarSignatures",[])
            require(isinstance(related,list) and len(related)<=64 and all(_sha(a) for a in related),"REVIEW_GROUP")
            cues=[self._process[v["ownerId"]] for v in orders if v["ownerId"] in self._process]
            if cues:
                family=dict(family,process=cues)
            self._review[group] = family
        for group, rows in self._ordered.items():
            if any(v.get("equipment", {}).get("matchReason") == "DIMENSIONAL_PROXY" for v in rows):
                require(group in self._review, "MISSING_FAMILY_RECEIPT")

    @property
    def review_families(self):
        import copy
        return copy.deepcopy(self._review)

    def prepare_native(self, database):
        from .parametric import catalog, candidates
        records=catalog(database)
        for f in self._review.values():
            f["nativeChoices"]=candidates(f,records,f.get("parametricSpec"))
        return len(records)

    def _optional_structures(self, family):
        """Limit multi-group confirmation to a documented, complete cohort.

        No other kind, partial member list or conflicting group can be pulled
        in by a label. Per-group authorization still runs at placement.
        """
        if not self._has_profile or self.engine_version != "0.3.1":
            return
        panel = {"open_station_divider", "paired_bay_enclosure",
                 "measured_process_exclusions", "height_unconfirmed"}
        inferred = {"open_station_divider", "joint_measured_panel",
                    "measured_process_exclusions", "height_unconfirmed"}
        bays = {"open_station_divider", "repeated_machine_bay", "measured_process_exclusions"}
        rails = {"open_station_divider", "measured_post_chain", "paired_rail_faces", "bolted_returns"}
        measured = {"medial_axis_double", "measured_common_support", "height_unconfirmed"}
        offset = measured | {"offset_outline", "projected_portal_clear"}
        red = {i.get("groupId") for i in self._issues.values() if i["severity"] == "RED"}
        for gid, g in self._groups.items():
            if (g["status"] != "ASSUMED_PREVIEW" or not g["memberCount"] or gid in red
                    or gid in self._hard_groups or gid in self._conflicted_groups):
                continue
            evidence = g.get("evidence")
            if not isinstance(evidence, list) or not all(isinstance(e, str) for e in evidence):
                continue
            tags = set(evidence)
            if len(tags) != len(evidence):
                continue
            wall = g["kind"] == "wall_partition"
            if family == "dividers":
                if not (wall and tags in (panel, inferred) or g["kind"] == "fence_ring" and tags in (bays, rails)):
                    continue
            elif family == "outlines":
                if not wall or tags not in (offset, offset | {"concentric_bend"}, measured | {"isolated_return"}):
                    continue
            else:
                continue
            rows = self._ordered.get(gid, ())
            role = "wall_body" if wall else "fence_panel"
            owners = {r["ownerId"] for r in rows if r["role"] == role}
            if len(owners) != g["memberCount"] or any(
                    r["role"] not in ((role,) if wall else (role, "fence_post"))
                    or r["status"] != "ASSUMED_PREVIEW" or r["ownerId"] not in owners for r in rows):
                continue
            if wall and any(self._owners[o].get("sourceKind") != "medial_axis_double" for o in owners):
                continue
            yield gid

    def divider_groups(self):
        return tuple(self._optional_structures("dividers"))

    def outline_groups(self):
        return tuple(self._optional_structures("outlines"))

    def equipment_batch(self, selections, manual=None):
        """Issue only explicitly selected groups. B retains a proper catalog
        rotation and origin. C keeps the signed CAD footprint and no asset ID."""
        import copy
        require(isinstance(selections, dict) and selections and len(selections) <= 64, "SELECT_FAMILIES")
        rows = []
        for group, code in selections.items():
            family = self._review.get(group)
            require(family and isinstance(code, str) and (re.fullmatch(r"C|T|[BP][1-3]R?", code) if manual is None else
                    len(selections)==1 and re.fullmatch(r"U[0-3A]",code) and manual["signature"]==family["signature"]),
                    "SELECT_FAMILIES")
            self.authorize_group(group)
            model = None
            if code=="T":
                require(family.get("semanticClass") in ("rail_frame","conveyor") and
                        any(h["run"] for h in family.get("process",[])),"NO_TRANSPORT")
            if code.startswith("B"):
                index = int(code[1])-1
                require(index < len(family["options"]), "MODEL_UNAVAILABLE")
                model = family["options"][index]
            for source in self._ordered[group]:
                row = copy.deepcopy(source)
                equipment = row.pop("equipment")
                row.update(status="USER_CONFIRMED", representation=code)
                if manual is not None:
                    if code=="UA":
                        cue=self._process.get(row["ownerId"])
                        require(cue and cue.get("yawDeg") is not None and cue["evidence"] in
                                ("ports","operator","interface"),"MISSING_DIRECTION")
                        delta=(cue["yawDeg"]-equipment["yawDeg"])%360
                        turn=round(delta/90)
                        require(abs(delta-90*turn)<.01,"MISSING_DIRECTION")
                        turn%=4
                    else:
                        turn=int(code[1])
                    w,d=equipment["sizeMm"][:2]
                    equipment.update(status="USER_CONFIRMED",category="machine",mirrored=False,
                                     sourceReflected=family["reflected"],matchReason="USER_LOCAL",
                                     reservationMm=[d,w] if turn%2 else [w,d],vcCatalogHint=manual["key"],
                                     yawDeg=(equipment["yawDeg"]+90*turn)%360,catalogOriginToCenterMm=[0,0,0])
                    row.update(equipment=equipment)
                elif code.startswith("P"):
                    index=int(code[1])-1
                    choices=family.get("nativeChoices",[])
                    require(index<len(choices),"MODEL_UNAVAILABLE")
                    choice=choices[index]
                    turn=(choice["quarterTurn"]+2*int(code.endswith("R")))%4
                    x,y,z=equipment["sizeMm"]
                    reservation=[y,x,z] if turn%2 else [x,y,z]
                    equipment.update(status="USER_CONFIRMED",category="machine",mirrored=False,
                        matchReason="USER_NATIVE",nativeSpec=choice["spec"],reservationMm=reservation,
                        vcCatalogHint=choice["catalogId"],sourceReflected=family["reflected"],
                        yawDeg=(equipment["yawDeg"]+90*turn)%360,catalogOriginToCenterMm=[0,0,0])
                    row.update(equipment=equipment)
                elif model is None:
                    if code=="T":
                        hint=self._process.get(row["ownerId"])
                        if hint and hint["run"]:
                            row["transportRun"]=hint["run"]
                        else:
                            row["representation"]="C"
                    row.update(role="equipment_proxy", proxyPose=[*equipment["centerMm"], equipment["yawDeg"]],
                               sourceReflected=equipment["mirrored"])
                else:
                    # The second allowed heading is the reverse of the drawn
                    # model arrow. Neither pose uses negative 3D scale.
                    turn = (model["quarterTurn"] + 2*int(code.endswith("R"))) % 4
                    x, y, z = model["sizeMm"]
                    width, depth = equipment["sizeMm"][:2]
                    require((x <= width and y <= depth) if turn%2 == 0 else (y <= width and x <= depth),
                            "MODEL_EXCEEDS_FOOTPRINT")
                    equipment.update(status="USER_CONFIRMED", category=model["category"], mirrored=False,
                                     sourceReflected=family["reflected"], matchReason="USER_SELECTED_SIMILAR",
                                     reservationMm=[depth,width] if turn%2 else [width,depth],
                                     vcCatalogHint=model["catalogId"], sizeMm=model["sizeMm"].copy(),
                                     yawDeg=(equipment["yawDeg"]+90*turn)%360,
                                     catalogOriginToCenterMm=model["originToCenterMm"].copy())
                    row.update(equipment=equipment, zMaxMm=z)
                rows.append(row)
        return tuple(rows)

    def _group_for(self, ident):
        row = self._owners[ident]
        return self._owners[row["hostId"]]["groupId"] if self._kinds[ident] == "openings" else row["groupId"]

    def _validate_assembly(self):
        asm = self._assembly
        self._ordered = {}
        owned = {}
        post_anchors = set()
        post_bins = {}
        def cell(p):
            return tuple(math.floor(x/.04) for x in p)
        def has_anchor(p):
            x,y = cell(p)
            return any(math.dist(p,q) <= .031 for i in range(x-1,x+2) for j in range(y-1,y+2)
                       for q in post_bins.get((i,j),()))
        for ident, part in self._volumes.items():
            owner = _id(part.get("ownerId"))
            role = part.get("role")
            require(isinstance(role, str) and role in _ROLES and self._kinds.get(owner) == _ROLES[role], "VOLUME_OWNER")
            row = self._owners[owner]
            require(_status(part) == row["status"], "VOLUME_STATUS")
            lo = _number(part.get("zMinMm"))
            hi = _number(part.get("zMaxMm"))
            require(hi-lo > .001 and hi-lo < 1e6, "VOLUME_HEIGHT")
            if self._has_profile and role != "equipment":
                wall, column, fence = (self.dimensions[k] for k in ("wall", "column", "fence"))
                if role == "wall_body":
                    require(0 <= lo < hi <= wall and lo in (0, column) and hi in (column, wall), "WALL_HEIGHT")
                elif role == "lintel":
                    require(hi == wall, "LINTEL_HEIGHT")
                elif role in ("column", "fence_post", "fence_panel"):
                    expected = {"column": (0, column), "fence_post": (0, fence), "fence_panel": (100, fence-100)}
                    require((lo, hi) == expected[role], "STRUCTURE_HEIGHT")
            poly, circle = part.get("polygonMm"), part.get("circleMm")
            require(("polygonMm" in part) != ("circleMm" in part), "VOLUME_KIND")
            if poly is not None:
                require(isinstance(poly, list) and 3 <= len(poly) <= 256, "VOLUME_POLYGON")
                for point in poly:
                    _xy(point)
                require(len({tuple(point) for point in poly}) >= 3, "VOLUME_POLYGON")
            else:
                require(isinstance(circle, dict), "VOLUME_CIRCLE")
                _xy(circle.get("centerMm"))
                _number(circle.get("radiusMm"), lower=.001, upper=1e5)
            group_id = self._group_for(owner)
            order = {**part, "groupId":group_id}
            if role == "fence_post":
                anchor = _xy(part.get("anchorMm"))
                key = tuple(round(n, 3) for n in anchor)
                require(key not in post_anchors, "DUPLICATE_FENCE_POST")
                post_anchors.add(key)
                post_bins.setdefault(cell(anchor),[]).append(anchor)
            if role == "sill":
                require(row["kind"] == "window" and row["sillHeightMm"] > 0 and
                        abs(lo) <= .02 and abs(hi-row["sillHeightMm"]) <= .02, "WINDOW_SILL_GEOMETRY")
            if role == "lintel":
                require(abs(lo-row["sillHeightMm"]-row["clearHeightMm"]) <= .02, "LINTEL_GEOMETRY")
            if role == "equipment":
                order["equipment"] = row
            if role in ("lintel","sill"):
                order["peerGroupId"] = self._owners[row["peerHostId"]]["groupId"]
            self._ordered.setdefault(group_id, []).append(order)
            owned.setdefault(owner, []).append(role)
        for row in self._segments.values():
            owner = _id(row.get("ownerId"))
            require(self._kinds.get(owner) == "fences", "FENCE_SEGMENT_OWNER")
            a, b = _xy(row.get("startMm")), _xy(row.get("endMm"))
            require(.001 < math.dist(a,b) <= 2000.03 and
                    type(row.get("keepStartPost")) is bool and
                    type(row.get("keepEndPost")) is bool, "FENCE_SEGMENT")
            for p, keep in ((a,row["keepStartPost"]),(b,row["keepEndPost"])):
                if keep:
                    key = tuple(round(n, 3) for n in p)
                    # Measured post center can differ up to 0.03mm from the logical anchor.
                    require(key in post_anchors or has_anchor(p), "FENCE_POST_MISSING")
        if asm["status"] == "ASSESSED":
            for ident, row in self._owners.items():
                if row["status"] not in ("VERIFIED", "ASSUMED_PREVIEW"):
                    continue
                kind = self._kinds[ident]
                if kind != "openings":
                    require(bool(owned.get(ident)), "MISSING_ASSEMBLY_MEMBER")
                elif row["kind"] == "safety_gate":
                    require(all(has_anchor(p) for p in row["postAnchorsMm"]), "GATE_POST_MISSING")
                elif row["kind"] == "window" and row["sillHeightMm"] > 0:
                    require("sill" in owned.get(ident, ()), "MISSING_WINDOW_SILL")
        material = _rows(asm, "clashes", 10000)
        clearance = _rows(asm, "apertureIntrusions", 10000)
        committed = 0
        seen = set()
        for item in material:
            a,b = _id(item.get("a")), _id(item.get("b"))
            key = tuple(sorted((a,b)))
            require(a != b and a in self._volumes and b in self._volumes and key not in seen, "CLASH_LINK")
            seen.add(key)
            committed += int(self._volumes[a]["status"] == self._volumes[b]["status"] == "VERIFIED")
        for item in clearance:
            a,b = _id(item.get("openingId")), _id(item.get("bodyId"))
            require(self._kinds.get(a) == "openings" and b in self._volumes and (a,b) not in seen, "CLEARANCE_LINK")
            seen.add((a,b))
            committed += int(self._owners[a]["status"] == self._volumes[b]["status"] == "VERIFIED")
        self._conflicted_groups = set()
        def hold(ident):
            self._conflicted_groups.add(self._group_for(ident))
            if self._kinds[ident] == "openings":
                self._conflicted_groups.add(self._group_for(self._owners[ident]["peerHostId"]))
        for item in material:
            hold(self._volumes[item["a"]]["ownerId"])
            hold(self._volumes[item["b"]]["ownerId"])
        for item in clearance:
            hold(item["openingId"])
            hold(self._volumes[item["bodyId"]]["ownerId"])
        total = len(material)+len(clearance)
        if asm["status"] == "ASSESSED":
            require(type(asm.get("threeDimensionalClashes")) is int and asm["threeDimensionalClashes"] == total and
                    type(asm.get("committedClashes")) is int and asm["committedClashes"] == committed, "CLASH_COUNT")
        else:
            require(asm.get("threeDimensionalClashes") is None and asm.get("committedClashes") is None, "PARTIAL_COUNT")

    @property
    def groups(self):
        import copy
        return copy.deepcopy(self._groups)

    @property
    def issues(self):
        import copy
        return copy.deepcopy(self._issues)

    @property
    def fence_segments(self):
        import copy
        return tuple(copy.deepcopy(list(self._segments.values())))

    def _prerequisites(self):
        a, s = self._assembly, self._source
        require(a["status"] == "ASSESSED" and a["inputCoverage"] == s["coverage"] == "COMPLETE"
                and s.get("insUnits") in _UNITS and not any(self._fatal.values()), "INCOMPLETE_SOURCE")
        for row in self._issues.values():
            if row["severity"] != "RED":
                continue
            owner = row.get("groupId")
            require(owner is not None and row["code"] in _LOCAL_RED and
                    self._groups[owner]["status"] != "VERIFIED", "BLOCKING_RED_ISSUE")
        require(a["committedClashes"] == 0, "COMMITTED_CLASH")

    def _structural_dependencies(self):
        """Read existing topology links, not another pass at CAD geometry."""
        from collections import defaultdict

        links = defaultdict(set)
        held = set()
        rings = {}
        def link(a, b):
            if a != b:
                links[a].add(b)
                links[b].add(a)

        for owner, kind in self._kinds.items():
            row = self._owners[owner]
            if kind == "openings":
                link(owner, row["hostId"])
                link(owner, row["peerHostId"])
                refs = row.get("sourceIds")
                minimum = 800 if row["kind"] in ("swing_door", "safety_gate") else 900
                if (row["status"] not in ("ASSUMED_PREVIEW", "VERIFIED")
                        or not isinstance(refs, list) or not 2 <= len(refs) <= 256
                        or any(not isinstance(s, str) or not s.strip() or len(s) > 2048 for s in refs)
                        or len(set(refs)) != len(refs) or row["clearWidthMm"] < minimum-.000001
                        or abs(math.hypot(*row["axisMm"])-1) > .001):
                    held.add(owner)
            elif kind == "fences":
                link(owner, rings.setdefault(row["groupId"], owner))

        if rings:
            posts = defaultdict(list)
            def cell(p):
                return tuple(math.floor(x/.04) for x in p)
            for v in self._volumes.values():
                if v["role"] == "fence_post":
                    posts[cell(v["anchorMm"])].append((v["anchorMm"], v["ownerId"]))
            def link_anchor(owner, point):
                x, y = cell(point)
                anchors = {key for i in range(x-1, x+2) for j in range(y-1, y+2)
                           for p, key in posts.get((i,j), ()) if math.dist(point,p) <= .031}
                if len(anchors) != 1:
                    held.add(owner)
                else:
                    link(owner, anchors.pop())
            spans = set()
            for span in self._segments.values():
                owner = span["ownerId"]
                spans.add(owner)
                for point in (span["startMm"], span["endMm"]):
                    link_anchor(owner, point)
            held.update(k for k, kind in self._kinds.items() if kind == "fences" and k not in spans)
            for owner, row in self._owners.items():
                if self._kinds[owner] == "openings" and row["kind"] == "safety_gate":
                    for point in row["postAnchorsMm"]:
                        link_anchor(owner, point)
        return dict(links), held

    def _propagate_structure_holds(self, held):
        held = set(held)
        pending = list(held)
        while pending:
            for other in self._structural_links.get(pending.pop(), ()):
                if other not in held:
                    held.add(other)
                    pending.append(other)
        return held

    def _validate_structural_clearances(self, data):
        self.engine_version = data.get("engineVersion")
        self._preview_clear = {}
        self._hard_held = set()
        self._hard_groups = set()
        legacy = self.engine_version in (None, "0.3.0") and not (
            "previewPlanClear" in data or "structuralPlanClear" in data)
        self._structural_links, invalid = self._structural_dependencies()
        if legacy:
            return
        require(self.engine_version == "0.3.1", "PREVIEW_CLEARANCE_VERSION")
        owners = {owner for owner, kind in self._kinds.items() if kind in ("walls", "columns", "fences")}
        hard, preview = data.get("structuralPlanClear"), data.get("previewPlanClear")
        for table in (hard, preview):
            require(isinstance(table, dict) and table.keys() == owners and
                    all(type(v) is bool for v in table.values()), "PREVIEW_CLEARANCE_CONTRACT")
        require(all(not proved or hard[owner] for owner, proved in preview.items()),
                "PREVIEW_CLEARANCE_CONTRADICTION")
        self._preview_clear = preview.copy()
        red = {issue.get("groupId") for issue in self._issues.values() if issue["severity"] == "RED"}
        blocked = invalid | {owner for owner, proved in hard.items() if not proved or self._group_for(owner) in red}
        for clash in self._assembly["clashes"]:
            blocked.update(self._volumes[clash[key]]["ownerId"] for key in ("a","b")
                           if self._kinds[self._volumes[clash[key]]["ownerId"]] != "equipment")
        for hit in self._assembly["apertureIntrusions"]:
            blocked.add(hit["openingId"])
            body = self._volumes[hit["bodyId"]]["ownerId"]
            if self._kinds[body] != "equipment":
                blocked.add(body)
        self._hard_held = self._propagate_structure_holds(blocked)
        self._hard_groups = {self._group_for(owner) for owner in self._hard_held}

    def authorize_undo_group(self, group, managed_owners):
        """Do not leave a managed opening or shared-post assembly half supported."""
        present = set(managed_owners)
        # A gate may have no separate placed root. Its active two jambs
        # still form a single dependency; expand via logical aperture IDs.
        for owner, kind in self._kinds.items():
            if kind == "openings":
                row = self._owners[owner]
                if row["hostId"] in present and row["peerHostId"] in present:
                    present.add(owner)
        for owner in present:
            if self._group_for(owner) != group:
                continue
            require(not any(peer in present and self._group_for(peer) != group
                            for peer in self._structural_links.get(owner, ())), "UNDO_DEPENDENCY_CLEAR_ALL")

    def authorize_auto(self):
        self._prerequisites()
        require(self._assembly["automatic3dPlacementAllowed"] is True, "AUTOMATIC_NOT_ALLOWED")
        return True

    def authorize_group(self, group_id):
        self._prerequisites()
        group = self._groups.get(group_id)
        require(group is not None and group["status"] == "ASSUMED_PREVIEW", "GROUP_NOT_CONFIRMABLE")
        # Every edge incident on the requested group is held, including those
        # with already placed bodies. A disconnected conflict is not its veto.
        require(group_id not in self._conflicted_groups and
                not any(r["severity"] == "RED" and r.get("groupId") == group_id for r in self._issues.values()),
                "GROUP_CONFLICT")
        require(group_id not in self._hard_groups, "STRUCTURE_HARD_BLOCK")
        return True

    def batch(self, group_ids=None, confirm=False):
        import copy
        if isinstance(group_ids, str):
            group_ids = (group_ids,)
        source = self._groups if group_ids is None else group_ids
        active = tuple(dict.fromkeys(source))
        if confirm:
            require(bool(active) and group_ids is not None, "CONFIRMATION_REQUIRED")
            for group in active:
                require(group not in self._review, "EXPLICIT_MODEL_CHOICE_REQUIRED")
                self.authorize_group(group)
        else:
            self.authorize_auto()
            require(all(key in self._groups for key in active), "UNKNOWN_GROUP")
        result = []
        for group in active:
            for row in self._ordered.get(group, ()):
                if row["ownerId"] in self._hard_held:
                    continue
                if (confirm and row["status"] == "ASSUMED_PREVIEW") or (not confirm and row["status"] == "VERIFIED"):
                    if row["role"] in ("lintel","sill"):
                        opening = self._owners[row["ownerId"]]
                        peer = self._owners[opening["peerHostId"]]
                        # No unplaced second side in a single-group confirmation.
                        if confirm and peer["status"] != "VERIFIED":
                            require(peer["groupId"] in active, "OPENING_PEER_UNCONFIRMED")
                    out = copy.deepcopy(row)
                    if confirm:
                        out["status"] = "USER_CONFIRMED"
                    result.append(out)
        require(bool(result), "NO_PLACEABLE_MEMBERS")
        return tuple(result)

    def _preview_owners(self):
        """Consume the engine's owner-level clearance, never infer it from the label.
        The engine may withhold an entire grid because one post hit an obstacle.
        Keep all pieces of one owner, both jambs, and complete fence rings together.
        """
        self._prerequisites()
        from collections import defaultdict

        excluded = {i["groupId"] for i in self._issues.values() if i["severity"] == "RED"}
        candidates = set()
        blocked = set()
        blocked.update(self._hard_held)
        by_owner = defaultdict(list)
        bodies = self._volumes
        for v in bodies.values():
            by_owner[v["ownerId"]].append(v)
        for clash in self._assembly["clashes"]:
            blocked.update(bodies[clash[k]]["ownerId"] for k in ("a", "b"))
        for hit in self._assembly["apertureIntrusions"]:
            blocked.update((hit["openingId"], bodies[hit["bodyId"]]["ownerId"]))

        def sourced(row, count=1):
            ids = row.get("sourceIds")
            return (isinstance(ids, list) and count <= len(ids) <= 256 and
                    all(isinstance(s, str) and 0 < len(s.strip()) <= 2048 for s in ids) and
                    len(set(ids)) == len(ids))

        def in_range(x, a, b):
            return type(x) in (float, int) and a <= x <= b

        def supported(owner, row, kind):
            g = self._groups[row["groupId"]]
            if (row["groupId"] in excluded or self._preview_clear.get(owner) is not True
                    or row["status"] not in ("VERIFIED", "ASSUMED_PREVIEW")
                    or (row["status"] == "VERIFIED" and not self._assembly["automatic3dPlacementAllowed"])
                    or not sourced(row)):
                return False
            evidence = g.get("evidence")
            if not isinstance(evidence, list) or not all(isinstance(e, str) for e in evidence):
                return False
            tags = set(evidence)
            target = self.dimensions[kind[:-1]]
            parts = by_owner[owner]
            if row.get("heightMm") != target or not parts:
                return False
            for part in parts:
                lo, hi = (100, target-100) if part["role"] == "fence_panel" else (0, target)
                if kind == "walls" and self._has_profile:
                    # A short embedded column can split a wall vertically.
                    # All slices have already passed the profile checks.
                    continue
                if part["zMinMm"] != lo or part["zMaxMm"] != hi:
                    return False
            if kind == "columns":
                grid = {"non_collinear_lattice", "occupied_corners", "rack_spacing_veto"}
                # Only the engine's independently certified VERIFIED subset
                # may have shrunk below four members after splitting a lattice.
                split = (self.engine_version == "0.3.1" and row["status"] == "VERIFIED" and
                         tags == grid | {"per_owner_physical_clearance"} and owner not in self._hard_held
                         and g["memberCount"] >= 1)
                abutment = (self._has_profile and row["status"] == "VERIFIED" and row.get("embeddedInWall") is True
                            and g["memberCount"] == 1 and {"frame_symbol", "measured_abutment"} < tags
                            and len(tags) == 3 and any(self._kinds.get(t) == "walls" for t in tags))
                embedded = (self._has_profile and self.engine_version == "0.3.1"
                            and row["status"] == "VERIFIED" and row.get("embeddedInWall") is True
                            and row.get("shape") == "rect" and len(tags) == len(evidence))
                terminal = (embedded and g["memberCount"] == 1 and len(tags) == 4
                            and "coincident_sections" in tags and sourced(row, 5)
                            and len(tags & {"opposed_wall_ends", "aligned_wall_terminal"}) == 1
                            and sum(self._kinds.get(t) == "walls" and self._owners[t]["status"] == "VERIFIED"
                                    for t in tags) == 2)
                reveal = (embedded and g["memberCount"] == 2 and sourced(row, 4)
                          and tags == {"paired_reveal_posts", "repeated_enclosure"})
                return (g["kind"] == "column_grid" and
                        (split or abutment or terminal or reveal or (tags == grid and g["memberCount"] >= 4)) and
                        row.get("shape") in ("rect", "circle", "h_steel") and
                        all(in_range(row.get(k), 200, 1500) for k in ("widthMm", "depthMm")) and
                        row.get("assumptionNote") == "height assumed")
            length = math.dist(_xy(row.get("startMm")), _xy(row.get("endMm")))
            if kind == "walls":
                source = row.get("sourceKind")
                if source == "single_supported":
                    return (self._has_profile and g["kind"] == "wall_partition" and g["memberCount"] == 1
                            and row["status"] == "ASSUMED_PREVIEW" and sourced(row) and len(row["sourceIds"]) == 1
                            and tags == {source, "assumed_width_and_height"}
                            and in_range(row.get("thicknessMm"), 80, 550) and length >= 4*row["thicknessMm"]
                            and row.get("elevationMm") == 0)
                if source == "backed_section":
                    return (self._has_profile and g["kind"] == "wall_partition" and g["memberCount"] == 1
                            and row["status"] == "ASSUMED_PREVIEW" and sourced(row, 3) and len(row["sourceIds"]) == 3
                            and tags == {source, "internal_guide", "height_unconfirmed"}
                            and in_range(row.get("thicknessMm"), 79.99, 550.01) and length >= 5*row["thicknessMm"]
                            and row.get("elevationMm") == 0)
                if source == "symmetric_section":
                    return (self._has_profile and g["kind"] == "wall_partition" and g["memberCount"] == 1
                            and row["status"] == "ASSUMED_PREVIEW" and sourced(row, 3) and len(row["sourceIds"]) <= 192
                            and tags == {source, "perpendicular_return", "height_unconfirmed"}
                            and in_range(row.get("thicknessMm"), 550, 1100.01) and length >= 1.5*row["thicknessMm"]
                            and row.get("elevationMm") == 0)
                if source == "single_line_room":
                    return (self._has_profile and g["kind"] == "wall_loop" and g["memberCount"] >= 3
                            and tags == {"bounded_face", source, "assumed_width_and_height", "explicit_room_label"}
                            and 0 < length <= 4000000 and row.get("elevationMm") == 0
                            and row.get("thicknessMm") == self.dimensions["singleWidth"])
                if source not in ("medial_axis_double", "wide_polyline", "hatch_solid"):
                    return False
                measured = {source, "measured_common_support", "height_unconfirmed"}
                exterior = (self.engine_version == "0.3.1" and source == "medial_axis_double" and
                            tags == measured | {"exterior_rail_continuity"} and owner not in self._hard_held and
                            sourced(row, 2) and len(row["sourceIds"]) == 2 and
                            in_range(row.get("thicknessMm"), 100, 500))
                verified = (self._has_profile and self.engine_version == "0.3.1" and source == "medial_axis_double"
                            and row["status"] == "VERIFIED" and measured <= tags and len(evidence) == len(tags)
                            and sourced(row, 2))
                extra = tags - measured
                minimum = 79.99 if verified else 299.999
                certified = False
                if verified:
                    thickness = row.get("thicknessMm")
                    if extra == {"concentric_bend"}:
                        certified = (len(row["sourceIds"]) == 2 and 2 <= g["memberCount"] <= 384
                                     and len(parts) == 1 and len(parts[0].get("polygonMm", ())) == 4
                                     and in_range(thickness, 59.99, 550.01))
                        minimum = 1
                    elif extra == {"opposed_sliding_portals"}:
                        certified = sourced(row, 6) and in_range(thickness, 59.99, 550.01)
                        minimum = 49.99
                    elif extra in ({"anchored_partition_run"}, {"anchored_partition_run", "measured_junction_cap"}):
                        certified = in_range(thickness, 59.99, 550.01)
                        minimum = max(40, thickness*.2)-.05 if certified else minimum
                    elif extra in ({"measured_junction_cap"}, {"exterior_rail_continuity", "measured_junction_cap"}):
                        certified = ("exterior_rail_continuity" not in extra or
                                     (len(row["sourceIds"]) == 2 and in_range(thickness, 100, 500)))
                return (g["kind"] == "wall_partition" and (tags == measured or exterior or certified) and
                        sourced(row, 2 if source == "medial_axis_double" else 1) and
                        in_range(row.get("thicknessMm"), 50, 1200) and minimum <= length <= 4000000 and
                        in_range(row.get("elevationMm"), 0, 0) and
                        row.get("assumptionNote") == "height and elevation assumed")
            base = {"outside_dense_leaf_or_cluster", "supported_boundary"}
            proof = {"safety_anchor", "swing_gap", "post_support", "modular_perimeter", "safety_perimeter"}
            detail = {"dashed_perimeter", "perimeter_cadence", "corridor_perimeter"}
            return (g["kind"] == "fence_ring" and base <= tags <= base | proof | detail and
                    bool(tags & proof) and
                    0 < length <= 4000000 and row.get("assumptionNote") == "height assumed" and
                    any(p["role"] == "fence_panel" for p in parts))

        for owner, row in self._owners.items():
            kind = self._kinds[owner]
            if kind == "equipment":
                continue
            if kind == "openings":
                minimum = 800 if row["kind"] in ("swing_door", "safety_gate") else 900
                if (row["status"] in ("ASSUMED_PREVIEW", "VERIFIED") and sourced(row, 2)
                        and abs(math.hypot(*row["axisMm"])-1) <= .001
                        and row["clearWidthMm"] >= minimum-.000001
                        and all(p["zMaxMm"] <= self.dimensions["wall"] for p in by_owner[owner])):
                    candidates.add(owner)
                else:
                    blocked.add(owner)
                continue
            if supported(owner, row, kind):
                candidates.add(owner)
            else:
                blocked.add(owner)

        return candidates - self._propagate_structure_holds(blocked)

    def preview_counts(self):
        kinds = ("walls", "columns", "fences")
        safe = self._preview_owners()
        counts = {kind:0 for kind in kinds}
        held = 0
        for owner, kind in self._kinds.items():
            if kind not in kinds:
                continue
            if owner not in safe:
                held += 1
            else:
                counts[kind] += 1
        return counts, held

    def preview_batch(self):
        """Explicit bulk opt-in. No authority upgrade to the blueprint itself."""
        import copy
        safe = self._preview_owners()
        result = []
        for rows in self._ordered.values():
            for row in rows:
                if row["ownerId"] not in safe:
                    continue
                out = copy.deepcopy(row)
                if out["status"] == "ASSUMED_PREVIEW":
                    out["status"] = "USER_CONFIRMED"
                result.append(out)
        require(bool(result), "NO_SAFE_PREVIEW_STRUCTURES")
        return tuple(result)

    def catalog_demand(self):
        """Only auto-authorized bodies have a right to request an asset lookup."""
        ids = tuple(dict.fromkeys(self._owners[v["ownerId"]]["vcCatalogHint"]
                                  for v in self._volumes.values()
                                  if v["role"] == "equipment" and v["status"] == "VERIFIED"))
        if ids:
            self.authorize_auto()
        return ids

    def load_semantic(self, enabled):
        # Advisory data never enters the placement or eligibility maps.
        self.semantic = None
        self.ai_disabled = not enabled
        if not enabled:
            return
        try:
            path = safe_path(self.path.with_suffix(".semantic.json"))
            data = json.loads(_bounded_read(path, 1048576), object_pairs_hook=_pairs, parse_constant=_nonfinite)
            require(data["model"] in ("StrokeNet-1","ContextNet-1","ContextNet-2") and data["sha"] == self._source["sha256"]
                    and type(data["limited"]) is bool and type(data["scanned"]) is int
                    and 0 <= data["scanned"] <= 30000 and type(data["items"]) is list
                    and len(data["items"]) <= min(48, data["scanned"] + (data["probes"] if data["model"]=="ContextNet-2" else 0)), "INVALID_AI")
            for row in data["items"]:
                require(row["reason"] in ("outline", "conflict", "candidate")
                        and (row["group"] is None or row["group"] in self._groups)
                        and type(row["label"]) is int and 0 <= row["label"] <= 2
                        and type(row["score"]) in (int, float) and .9 <= row["score"] <= 1, "INVALID_AI")
            if data["model"] == "ContextNet-2":
                require(type(data["probes"]) is int and 0<=data["probes"]<=4096 and
                        type(data["reviews"]) is list and len(data["reviews"])<=8192,"INVALID_AI")
                for h in data["reviews"]:
                    require(type(h) is dict and h["group"] in self._groups and
                            ((h.get("role","")=="" and h.get("why","")=="") or
                             (h.get("role") in OBJECT_ROLES and h.get("why") in EVIDENCE_REASONS)) and
                            type(h["score"]) in (int,float) and 0<=h["score"]<=1 and
                            type(h["label"]) is int and 0<=h["label"]<8 and
                            h["basis"] in ("nearby","empty","profile","source"),"INVALID_AI")
            if data["model"] in ("ContextNet-1","ContextNet-2"):
                devices = data.get("devices")
                require(type(devices) is list and len(devices)<=128 and
                        type(data.get("evaluated")) is int and 0<=data["evaluated"]<=data["scanned"], "INVALID_AI")
                for item in data["items"]:
                    require(type(item["context"]) is int and 0<=item["context"]<8 and
                            type(item["confidence"]) in (int,float) and 0<=item["confidence"]<=1,"INVALID_AI")
                for item in devices:
                    require(type(item) is dict and item["group"] in self._groups and
                            self._groups[item["group"]]["kind"]=="equipment_family" and
                            item["role"] in ("robot","machine","rack","workstation","conveyor") and
                            type(item["score"]) in (int,float) and .92<=item["score"]<=1, "INVALID_AI")
            self.semantic = data
        except (OSError, KeyError, ValueError, TypeError, RecursionError, OverflowError):
            return

    def semantic_slice(self, index):
        require(self.semantic and 0 <= index < len(self.semantic["items"]), "NO_SLICE")
        target = safe_path(self.path.parent / "slices" / ("{}-AI{}.svg".format(self._source["sha256"][:12], index+1)))
        _validate_svg(target)
        return target

    def review_key(self):
        # Different inputs or candidate order/geometry cannot inherit a verdict.
        text=json.dumps([self._source["sha256"],self._candidates],sort_keys=True,separators=(",",":"))
        return hashlib.sha256(text.encode()).hexdigest()

    def candidate_report(self, live):
        result=[]
        for a in self._candidates:
            key=a["groupId"]
            x,y=a["positionMm"]
            ids=set(a["owners"])
            placed=ids.intersection(live)
            kind=self._groups[key]["kind"]
            cause=a["cause"]
            state="待核"
            if cause in ("transport_or_mark","clearance_conflict","APERTURE_OBSTRUCTION"):
                state="安全拦截"
            elif cause=="column_occupies" and placed:
                state="实测柱已覆盖"
            elif ids and not placed:
                state="关联方案未摆"
            elif placed and kind=="equipment_family":
                state=("全组位置已摆，型号待核" if placed==ids and len(ids)==a["matched"]==a["sources"]
                       else "部分位置已摆")
            elif placed:
                state="共用图元，边界待核"
            region="X{} Y{}".format(math.floor(x/50000),math.floor(y/50000))
            result.append((region,key,kind,cause,state,a["matched"],a["sources"],
                           " ".join(sorted(ids))," ".join(sorted(placed)),x,y))
        return sorted(result)

    def slice(self, issue_id):
        issue = self._issues.get(issue_id) or self._groups.get(issue_id)
        require(issue is not None and issue.get("svgSliceRelPath") is not None, "NO_SLICE")
        target = safe_path(self.path.parent.joinpath(*_svg_relative(issue["svgSliceRelPath"])))
        _validate_svg(target)
        return target
