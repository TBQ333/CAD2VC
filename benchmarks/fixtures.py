"""Independent, deterministic CAD2VC Phase 0 fixture geometry and raw labels."""
from __future__ import annotations

import hashlib
import json
import math
from pathlib import Path


def write_json(path: Path, value) -> None:
    path.write_text(json.dumps(value, ensure_ascii=False, indent=2, allow_nan=False) + "\n",
                    encoding="utf-8")


class Dxf:
    """Small CAD fixture emitter, independent of the engine and its DWG dependency."""
    def __init__(self, units: int = 4):
        self.units = units
        self.serial = 0x100
        self.blocks = {"*Model_Space": [], "*Paper_Space": []}
        self.block_bases = {}
        self.block_external_refs = {}
        self.omit_root_dictionary = False
        self.where = "*Model_Space"
        self.model_h = self.handle()
        self.paper_h = self.handle()
        self.record = {"*Model_Space": self.model_h, "*Paper_Space": self.paper_h}

    def handle(self):
        self.serial += 1
        return format(self.serial, "X")

    @staticmethod
    def _pt(code, p):
        return [(code, p[0]), (code + 10, p[1]), (code + 20, 0)]

    def _entity(self, kind, payload):
        self.blocks[self.where].extend([(0, kind), (5, self.handle()),
            (330, self.record[self.where]), (100, "AcDbEntity"), (8, "0")] + payload)

    def add_block(self, name, draw, *, base=(0, 0)):
        prior = self.where
        self.record[name] = self.handle()
        self.blocks[name] = []
        self.block_bases[name] = base
        self.where = name
        draw()
        self.where = prior

    def line(self, a, b):
        self._entity("LINE", [(100, "AcDbLine")] + self._pt(10, a) + self._pt(11, b))

    def line3d(self, a, b):
        point = lambda code,p: [(code,p[0]),(code+10,p[1]),(code+20,p[2])]
        self._entity("LINE", [(100, "AcDbLine")] + point(10,a) + point(11,b))

    def external_block(self, name, missing_relative_file):
        self.add_block(name, lambda: None)
        self.block_external_refs[name] = missing_relative_file

    def circle(self, p, r):
        self._entity("CIRCLE", [(100, "AcDbCircle")] + self._pt(10, p) + [(40, r)])

    def arc(self, p, r, a, b):
        self._entity("ARC", [(100, "AcDbCircle")] + self._pt(10, p)
                     + [(40, r), (100, "AcDbArc"), (50, a), (51, b)])

    def poly(self, points, closed=True):
        coord = [(code, val) for p in points for code, val in [(10, p[0]), (20, p[1])]]
        self._entity("LWPOLYLINE", [(100, "AcDbPolyline"), (90, len(points)),
                                     (70, int(closed))] + coord)

    def wide_poly(self, points, widths):
        if len(points) != len(widths) + 1:
            raise ValueError("one width pair per open centerline segment")
        coord = []
        for i, p in enumerate(points):
            coord.extend([(10, p[0]), (20, p[1])])
            if i < len(widths):
                coord.extend([(40, widths[i][0]), (41, widths[i][1])])
        self._entity("LWPOLYLINE", [(100, "AcDbPolyline"), (90, len(points)), (70, 0)] + coord)

    def wide_poly2d(self, points, width):
        parent = self.handle()
        tag = self.blocks[self.where]
        tag.extend([(0, "POLYLINE"), (5, parent), (330, self.record[self.where]),
                    (100, "AcDbEntity"), (8, "0"), (100, "AcDb2dPolyline"), (66, 1)]
                   + self._pt(10, (0, 0)) + [(70, 0), (40, width), (41, width)])
        for p in points:
            tag.extend([(0, "VERTEX"), (5, self.handle()), (330, parent), (100, "AcDbEntity"),
                        (8, "0"), (100, "AcDbVertex"), (100, "AcDb2dVertex")]
                       + self._pt(10, p) + [(40, width), (41, width), (70, 0)])
        tag.extend([(0, "SEQEND"), (5, self.handle()), (330, parent), (100, "AcDbEntity"), (8, "0")])

    def solid(self, corners):
        a, b, c, d = corners
        quad = [g for i, p in enumerate((a, b, d, c)) for g in self._pt(10+i, p)]
        self._entity("SOLID", [(100, "AcDbTrace")] + quad)

    def hatch(self, loops):
        edges = []
        for i, points in enumerate(loops):
            edges.extend([(92, 3 if i == 0 else 2), (72, 0), (73, 1), (93, len(points))])
            for x, y in points:
                edges.extend([(10, x), (20, y)])
            edges.append((97, 0))
        self._entity("HATCH", [(100, "AcDbHatch")] + self._pt(10, (0, 0)) +
                     [(210, 0), (220, 0), (230, 1), (2, "SOLID"), (70, 1), (71, 0),
                      (91, len(loops))] + edges + [(75, 0), (76, 1), (98, 0)])

    def text(self, p, value, multiline=False):
        # ASCII DXF Unicode escape sequence, as prescribed for AC1015 text.
        encoded = "".join(c if ord(c) < 128 else r"\U+" + f"{ord(c):04X}" for c in value)
        if multiline:
            self._entity("MTEXT", [(100, "AcDbMText")] + self._pt(10, p)
                         + [(40, 220), (41, 2400), (71, 1), (72, 1),
                            (1, encoded), (7, "STANDARD")] + self._pt(11, (1, 0)))
        else:
            self._entity("TEXT", [(100, "AcDbText")] + self._pt(10, p)
                         + [(40, 220), (1, encoded), (7, "STANDARD"), (100, "AcDbText"), (73, 0)])

    def insert(self, name, p, yaw=0, *, scale=(1, 1)):
        self._entity("INSERT", [(100, "AcDbBlockReference"), (2, name)] + self._pt(10, p)
                     + [(41, scale[0]), (42, scale[1]), (43, 1), (50, yaw)])

    def save(self, path: Path):
        def table(name, count):
            return [(0, "TABLE"), (2, name), (5, self.handle()), (330, "0"),
                    (100, "AcDbSymbolTable"), (70, count)]

        def symbol(kind, name, cls, table_h, handle=None):
            return [(0, kind), (5, handle or self.handle()), (330, table_h),
                    (100, "AcDbSymbolTableRecord"), (100, cls), (2, name)]

        def begin_end(name):
            common = [(330, self.record[name]), (100, "AcDbEntity"), (8, "0")]
            xref = self.block_external_refs.get(name, "")
            return ([(0, "BLOCK"), (5, self.handle())] + common
                    + [(100, "AcDbBlockBegin"), (2, name), (70, 4 if xref else 0)] + self._pt(10, self.block_bases.get(name, (0, 0)))
                    + [(3, name), (1, xref)],
                    [(0, "ENDBLK"), (5, self.handle())] + common + [(100, "AcDbBlockEnd")])

        tabs = []
        for kind, names, cls, payload in [
            ("LTYPE", ["ByBlock", "ByLayer", "Continuous"], "AcDbLinetypeTableRecord",
             [(70, 0), (3, ""), (72, 65), (73, 0), (40, 0)]),
            ("LAYER", ["0"], "AcDbLayerTableRecord", [(70, 0), (62, 7), (6, "Continuous")]),
            ("STYLE", ["STANDARD"], "AcDbTextStyleTableRecord",
             [(70, 0), (40, 0), (41, 1), (50, 0), (71, 0), (42, 2.5), (3, "txt"), (4, "")]),
            ("BLOCK_RECORD", list(self.blocks), "AcDbBlockTableRecord",
             [(70, 0), (280, 1), (281, 0)]),
        ]:
            t = table(kind, len(names))
            tabs.extend(t)
            for name in names:
                tabs.extend(symbol(kind, name, cls, t[2][1],
                                   self.record[name] if kind == "BLOCK_RECORD" else None) + payload)
            tabs.append((0, "ENDTAB"))
        blocks = []
        for name, items in self.blocks.items():
            b, e = begin_end(name)
            blocks.extend(b + ([] if name.startswith("*") else items) + e)
        # Required document scaffolding. Allocate these after all geometry handles so
        # adding reader-compatible metadata doesn't alter any authored CAD entity or block.
        for kind in ("APPID", "UCS", "VIEW", "DIMSTYLE", "VPORT"):
            t = table(kind, int(kind == "APPID"))
            tabs.extend(t)
            if kind == "APPID":
                tabs.extend(symbol(kind, "ACAD", "AcDbRegAppTableRecord", t[2][1]) + [(70, 0)])
            if kind == "DIMSTYLE":
                tabs.extend([(100, "AcDbDimStyleTable"), (71, 0)])
            tabs.append((0, "ENDTAB"))
        root_dictionary = [(0, "SECTION"), (2, "OBJECTS"), (0, "DICTIONARY"),
                           (5, self.handle()), (330, "0"), (100, "AcDbDictionary"),
                           (280, 0), (281, 1), (0, "ENDSEC")]
        fields = [(0, "SECTION"), (2, "HEADER"), (9, "$ACADVER"), (1, "AC1015"),
                  (9, "$DWGCODEPAGE"), (3, "ANSI_1252"), (9, "$INSUNITS"), (70, self.units),
                  (9, "$HANDSEED"), (5, "FFFFFF"), (0, "ENDSEC"),
                  (0, "SECTION"), (2, "TABLES")] + tabs + [(0, "ENDSEC"),
                  (0, "SECTION"), (2, "BLOCKS")] + blocks + [(0, "ENDSEC"),
                  (0, "SECTION"), (2, "ENTITIES")] + self.blocks["*Model_Space"] + [
                  (0, "ENDSEC")] + ([] if self.omit_root_dictionary else root_dictionary) + [(0, "EOF")]
        data = "".join(f"{k}\n{float(v):.9f}\n" if isinstance(v, float) else f"{k}\n{v}\n"
                       for k, v in fields)
        path.write_bytes(data.encode("ascii"))


def rect(x, y, w, h):
    return [(x, y), (x + w, y), (x + w, y + h), (x, y + h)]


def _s(key, a, b, **extras):
    return {"id": key, "startMm": a, "endMm": b, **extras}


def _p(key, xy, **extras):
    return {"id": key, "centerMm": xy, **extras}


class Case:
    def __init__(self, key, focus):
        self.key, self.dxf = key, Dxf()
        self.truth = {"caseId": key, "datasetKind": "SYNTHETIC_AUTHORED",
                      "focusMm": focus, "classes": ["walls", "columns", "fences", "openings"],
                      "walls": [], "columns": [], "fences": [],
                      "openings": [], "equipment": [], "negative": [], "permittedContacts": []}

    def truth_ring(self, points, catalogue, kind, **extras):
        for j, (a, b) in enumerate(zip(points, points[1:] + points[:1], strict=True)):
            self.truth[catalogue].append(_s(f"{kind}.{j}", a, b, **extras))

    def neg_ring(self, points, target, key, ordinal=""):
        for j, (a, b) in enumerate(zip(points, points[1:] + points[:1], strict=True)):
            self.truth["negative"].append(_s(f"{key}.{ordinal}{j}", a, b, predictedClass=target, tag=key))

    def save(self, output: Path):
        dxf = output / (self.key + ".dxf")
        truth = output / (self.key + ".labels.json")
        self.dxf.save(dxf)
        self.truth["inputSha256"] = hashlib.sha256(dxf.read_bytes()).hexdigest()
        write_json(truth, self.truth)
        return dxf, truth


def wall_and_door():
    c = Case("wall-and-door", (4650, 0))
    d = c.dxf
    for i, thickness in enumerate((120, 200, 240, 350)):
        y = i * 5500
        # Four authored unequal left/right ends; physical truth is the common region.
        if i != 1:
            d.line((0, y), (6900, y))
            d.line((400, y + thickness), (6700, y + thickness))
            c.truth["walls"].append(_s(f"body.{i}", (400, y + thickness / 2),
                                        (6700, y + thickness / 2), thicknessMm=thickness))
            continue
        for j, (left, right, upper_left, upper_right) in enumerate(((0, 3300, 250, 3300),
                                                                      (4300, 6900, 4300, 6800))):
            d.line((left, y), (right, y))
            d.line((upper_left, y + thickness), (upper_right, y + thickness))
            c.truth["walls"].append(_s(f"door.wall.{j}", (upper_left, y + thickness / 2),
                                        (upper_right, y + thickness / 2), thicknessMm=thickness))
        for jamb in (3300, 4300):
            d.line((jamb, y), (jamb, y + thickness))
        d.line((3300, y + thickness), (3300, y + thickness + 1000))
        d.arc((3300, y + thickness), 1000, 0, 90)
        c.truth["openings"].append(_p("door.swing", (3800, y + thickness / 2),
                                      clearWidthMm=1000, kind="swing_door", axisMm=[1, 0]))
        # A real embedded column and intentional wall/column contact, not overlap errors.
        d.poly(rect(5400, y - 80, 380, 360))
        c.truth["columns"].append(_p("column.embedded", (5590, y + 100),
            shape="rect", widthMm=380, depthMm=360, yawDeg=0, embeddedInWall=True))
        c.truth["permittedContacts"].append(["column.embedded", "door.wall.1"])
    return c


def single_line_rooms():
    c = Case("rooms-vs-5s", (5800, 3400))
    d = c.dxf
    outer = rect(0, 0, 16000, 11500)
    offices = rect(1700, 1800, 4400, 3600)
    paint = rect(8300, 1700, 4300, 3400)
    for polygon in (outer, offices, paint):
        # Anonymous same-layer/same-colour raw lines by design.
        for a, b in zip(polygon, polygon[1:] + polygon[:1], strict=True):
            d.line(a, b)
    d.text((2700, 3500), "办公室")
    d.text((9200, 3300), "叉车通道", multiline=True)
    d.text((9900, 7600), "生产车间")
    c.truth_ring(outer, "walls", "envelope")
    c.truth_ring(offices, "walls", "office")
    c.neg_ring(paint, "walls", "5S_EDGE")
    return c


def skew_column_grid():
    c = Case("skew-grid", (11000, 12000))
    d = c.dxf
    u = (math.cos(math.radians(27)), math.sin(math.radians(27)))
    v = (math.cos(math.radians(108)), math.sin(math.radians(108)))  # 81° axis angle, not orthogonal
    w = (-u[1], u[0])
    start = (6000, 6000)

    def move(a, b):
        return (start[0] + u[0] * a + v[0] * b, start[1] + u[1] * a + v[1] * b)

    def shaped(p, depth, width):
        return [(p[0] + u[0] * x + w[0] * y, p[1] + u[1] * x + w[1] * y)
                for x, y in rect(-width/2, -depth/2, width, depth)]

    for i in range(3):
        for j in range(3):
            p = move(i * 5600, j * 5300)
            if (i, j) == (1, 1):
                d.circle(p, 240)
                shape, width, depth = "circle", 480, 480
            else:
                width, depth, shape = 480, 360, "rect"
                d.poly(shaped(p, depth, width))
            c.truth["columns"].append(_p(f"column.{i}.{j}", p, shape=shape,
                                          widthMm=width, depthMm=depth, yawDeg=27))
    d.add_block("STORAGE_MODULE", lambda: (d.poly(rect(0, 0, 6200, 1700)),
        [d.poly(rect(i * 1050, j * 1100, 220, 220)) for i in range(6) for j in range(2)]))
    for j in range(2):
        origin = (23000, 22500 + j * 1870)
        d.insert("STORAGE_MODULE", origin)
        for a in range(6):
            for b in range(2):
                c.truth["negative"].append(_p(f"rack.{j}.{a}.{b}",
                    (origin[0] + a * 1050 + 110, origin[1] + b * 1100 + 110),
                    predictedClass="columns", tag="RACK_FOOT"))
    return c


def island_and_conveyor(with_leaf_text=False):
    c = Case("leaf-text-vs-fence" if with_leaf_text else "island-vs-conveyor", (5500, 5100))
    d = c.dxf
    conveyor = rect(1400, 3350, 9200, 1050)

    def belt():
        d.poly(conveyor)
        for x in range(1550, 10501, 240):
            d.line((x, 3350), (x, 4400))
        if with_leaf_text:
            # Inside the conveyor leaf, not global floor semantics or barrier evidence.
            d.text((2200, 3800), "输送线")

    def station():
        d.poly(rect(-800, -700, 1600, 1400))
        for dy in range(-600, 601, 150):
            d.line((-730, dy), (730, dy))
        d.circle((0, 0), 280)

    def plan():
        d.insert("PROCESS_TABLE", (2600, 1600))
        d.insert("PROCESS_TABLE", (5300, 1720))
        d.insert("PROCESS_TABLE", (8200, 1530))
        d.insert("ROLLER_FRAME", (0, 0))
        # Explicit unowned barrier rails live inside the parent block, outside its leaves.
        for a, b in edges:
            d.line(a, b)
            for p in (a, b):
                x, y = p
                d.poly(rect(x - 65, y - 65, 130, 130))
            # CAD anti-aliasing clear: small surveyed post rectangles anchor isolated rails.
            length = math.dist(a, b)
            for i in range(1, int(length // 1600) + 1):
                t = i / (int(length // 1600) + 1)
                x, y = (a[0] + t * (b[0] - a[0]), a[1] + t * (b[1] - a[1]))
                d.poly(rect(x - 65, y - 65, 130, 130))
        d.line((4150, 4920), (4150, 5860))
        d.arc((4150, 4920), 940, 0, 90)
        d.text((4320, 6090), "安全门")
        d.text((4850, 2600), "设备工作区")

    edges = [((740, 510), (11120, 510)), ((11120, 510), (11120, 4920)),
             ((11120, 4920), (5090, 4920)), ((4150, 4920), (740, 4920)),
             ((740, 4920), (740, 510))]
    d.add_block("ROLLER_FRAME", belt)
    d.add_block("PROCESS_TABLE", station)
    d.add_block("PLANT_GROUP", plan)
    d.insert("PLANT_GROUP", (0, 0))
    for j, (a, b) in enumerate(edges):
        c.truth["fences"].append(_s(f"rail.{j}", a, b, tag="TIGHT_REAL_FENCE"))
    c.truth["openings"].append(_p("gate.safety", (4620, 4920), clearWidthMm=940,
                                  kind="safety_gate", axisMm=[1, 0]))
    c.neg_ring(conveyor, "fences", "CONVEYOR_FRAME")
    return c


def ambiguous_same_layer():
    c = Case("ambiguous-anonymous", (5000, 2000))
    d = c.dxf
    # Geometric clones without labels: no truth assertion about what physically exists.
    for j, polygon in enumerate((rect(1000, 1500, 2800, 1800), rect(6300, 1500, 2800, 1800))):
        for a, b in zip(polygon, polygon[1:] + polygon[:1], strict=True):
            d.line(a, b)
        c.neg_ring(polygon, "walls", "UNSUPPORTED_AMBIGUITY", f"{j}.")
    return c


def leaf_text_vs_fence():
    return island_and_conveyor(with_leaf_text=True)


CONTROL_FACTORIES = (wall_and_door, single_line_rooms, skew_column_grid,
                     island_and_conveyor, ambiguous_same_layer)
ADVERSARIAL_FACTORIES = (leaf_text_vs_fence,)
FACTORIES = CONTROL_FACTORIES + ADVERSARIAL_FACTORIES


def synthesize(directory: Path):
    directory.mkdir(parents=True, exist_ok=True)
    return [build().save(directory) for build in FACTORIES]
