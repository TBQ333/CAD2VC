"""CAD2VC-002 independently authored drawings. No dependency on recognizer output."""
from __future__ import annotations

import math
from pathlib import Path

from fixtures import Case, _p, _s, rect


def wall_materials_and_rails():
    c = Case("w2-wall-materials", (5300, 12300))
    d = c.dxf
    d.wide_poly([(0, 0), (4500, 0), (9500, 0)], [(120, 120), (240, 240)])
    for i, (x, end, w) in enumerate([(0, 4500, 120), (4500, 9500, 240)]):
        c.truth["walls"].append(_s(f"vary-width-{i}", (x, 0), (end, 0), thicknessMm=w,
                                    sourceKind="wide_polyline", verification="VERIFIED"))
    d.wide_poly2d([(0, 5200), (5200, 5200)], 200)
    c.truth["walls"].append(_s("polyline2d", (0, 5200), (5200, 5200), thicknessMm=200,
                               sourceKind="wide_polyline", verification="VERIFIED"))
    d.solid(rect(0, 10400, 5800, 250))
    c.truth["walls"].append(_s("solid", (0, 10525), (5800, 10525), thicknessMm=250,
                               sourceKind="hatch_solid", verification="VERIFIED"))
    d.hatch([rect(0, 15800, 6500, 300)])
    c.truth["walls"].append(_s("filled-hatch", (0, 15950), (6500, 15950), thicknessMm=300,
                               sourceKind="hatch_solid", verification="VERIFIED"))
    for y in (21000, 21160, 21320):
        d.line((0, y), (5200, y))
    # Equidistant tracks admit at least two incompatible assignments. No true wall width
    # is asserted here, and a reviewer may see diagnostics but not automatic placement.
    for j, y in enumerate((21080, 21160, 21240)):
        c.truth["negative"].append(_s(f"unproved-alternative-{j}", (0, y), (5200, y),
            predictedClass="walls", tag="UNSUPPORTED_AMBIGUITY"))
    return c


def rotated_section_grid():
    c = Case("w2-grid-shapes", (10000, 12000))
    d = c.dxf
    yaw = 26
    a = math.radians(yaw)
    b = math.radians(109)
    u, v = (math.cos(a), math.sin(a)), (math.cos(b), math.sin(b))
    side = (-u[1], u[0])
    def local(pt, pose):
        return (pose[0]+pt[0]*u[0]+pt[1]*side[0], pose[1]+pt[0]*u[1]+pt[1]*side[1])

    def h_section(width, depth, flange, web):
        x, y = width/2, depth/2
        m = flange
        return [(-x,-y), (-x+m,-y), (-x+m,-web/2), (x-m,-web/2),
                (x-m,-y),(x,-y),(x,y),(x-m,y),(x-m,web/2),(-x+m,web/2),(-x+m,y),(-x,y)]

    for j in range(3):
        for i in range(4):
            p = (4200 + 4700*i*u[0] + 5250*j*v[0], 3100 + 4700*i*u[1] + 5250*j*v[1])
            if (i+j)%3 == 0:
                shape, width, depth = "circle", 420, 420
                d.circle(p, 210)
            elif (i+j)%3 == 1:
                shape, width, depth = "rect", 490, 310
                d.poly([local(t,p) for t in rect(-width/2, -depth/2, width, depth)])
            else:
                shape, width, depth = "h_steel", 520, 320
                d.poly([local(t,p) for t in h_section(width, depth, 55, 64)])
            c.truth["columns"].append(_p(f"grid-{i}-{j}", p, verification="VERIFIED",
                shape=shape, widthMm=width, depthMm=depth, yawDeg=yaw))

    def rack():
        d.poly(rect(0, 0, 6400, 2150))
        for i in range(7):
            for j in range(2):
                d.poly(rect(i*920, j*1760, 240, 240))

    d.add_block("ARRAY_RACK", rack)
    d.insert("ARRAY_RACK", (25500, 25900), yaw)
    d.insert("ARRAY_RACK", (25500, 28700), yaw)
    for k, y in enumerate((25900, 28700)):
        for i in range(7):
            for j in range(2):
                c.truth["negative"].append(_p(f"small-rack-foot-{k}-{i}-{j}",
                    local((i*920+120, j*1760+120), (25500,y)), predictedClass="columns", tag="RACK_FOOT"))
    return c


def opening_policy_gallery():
    c = Case("w2-opening-gallery", (3900, 14900))
    d = c.dxf
    choices = [
        ("swing_door", 1080, None, None), ("rolling_door", 1800, "卷帘门", None),
        ("sliding_door", 1300, "推拉门", None), ("open_passage", 1260, "常开口", None),
        ("window", 1460, "窗", 920), ("light_curtain", 1180, "光幕", None),
        ("conveyor_pass_through", 1480, "输送穿墙口", None),
        ("narrow-invalid", 620, "常开口", None), ("blocked-invalid", 1250, "推拉门", None)]
    for i, (kind, g, mark, sill) in enumerate(choices):
        center, y = (4200, 4200*i)
        left, right = center-g/2, center+g/2
        thick = 210 if i%2 == 0 else 300
        d.line((0,y), (left,y))
        d.line((280,y+thick), (left,y+thick))
        d.line((right,y), (8800,y))
        d.line((right,y+thick), (8460,y+thick))
        for x in (left,right):
            d.line((x,y),(x,y+thick))
        if mark:
            # Inside the gap, tied to both independent physical jambs.
            d.text((center, y+thick/2), mark + (f" SILL={sill}" if sill else ""))
        else:
            d.arc((left,y+thick), g, 0,90)
            d.line((left,y+thick),(left,y+thick+g))
        if sill:
            for frac in (.29, .71):
                d.line((left,y+thick*frac), (right,y+thick*frac))
        if kind == "blocked-invalid":
            d.solid(rect(left+190,y+20,360,thick-40))
        for suffix,x1,x2 in (("left",280,left),("right",right,8460)):
            c.truth["walls"].append(_s(f"bay-{i}-{suffix}", (x1,y+thick/2), (x2,y+thick/2),
                thicknessMm=thick, sourceKind="medial_axis_double", verification="VERIFIED"))
        if kind.endswith("invalid"):
            c.truth["negative"].append(_p(f"bay-{i}-invalid", (center,y+thick/2),
                predictedClass="openings", tag="NARROW_FALSE_GAP" if g < 800 else "OCCUPIED_OPENING"))
        else:
            c.truth["openings"].append(_p(f"bay-{i}-open", (center,y+thick/2), kind=kind,
                clearWidthMm=g, grossWidthMm=g, widthCeilingMm=g, sillHeightMm=sill or 0,
                verification="VERIFIED", axisMm=[1,0], physicalHostIds=[f"bay-{i}-left",f"bay-{i}-right"]))
    _append_oblique_cell(c, "gallery-safety", (13200, 7000), 0)
    return c


def _append_oblique_cell(c, prefix, origin, yaw, *, tag_text=True, through_parent=False):
    d = c.dxf
    phi = math.radians(yaw)
    cs, sn = math.cos(phi), math.sin(phi)
    def move(p):
        return (origin[0] + p[0]*cs - p[1]*sn, origin[1] + p[0]*sn + p[1]*cs)

    belt = rect(1310, 3290, 8100, 940)
    # Gate on y=4750, endpoints 4110 and 5410. Same-size independent posts sit at both
    # endpoints and encroach 65mm from both sides: clear 1170 / centroid span 1300.
    a,b = (4110,4750),(5410,4750)
    edges = [((740,510),(9980,510)), ((9980,510),(9980,4750)),
             ((9980,4750),b), (a,(740,4750)), ((740,4750),(740,510))]
    names = {x:prefix.replace("-","_")+"_"+x for x in ("BELT","DEVICE","POD","CONTAINER","OUTER")}

    def conveyor_leaf():
        d.poly(belt)
        for x in range(1540, 9330, 230):
            d.line((x,3290),(x,4230))
        if tag_text:
            d.text((2210,3790),"输送线")

    def device_leaf():
        d.poly(rect(-640,-510,1280,1020))
        d.circle((0,0),250)
        for y in range(-420,421,140):
            d.line((-480,y),(480,y))

    def pod():
        d.insert(names["BELT"],(0,0))
        for p in ((2500,1440),(5300,1550),(8080,1410)):
            d.insert(names["DEVICE"],p)

    def container():
        d.insert(names["POD"],(0,0))
        posts = set()
        for s,t in edges:
            d.line(s,t)
            posts.update((s,t))
            n = int(math.dist(s,t)//1450)+1
            for k in range(1,n):
                f = k/n
                posts.add((s[0]+f*(t[0]-s[0]), s[1]+f*(t[1]-s[1])))
        for x,y in sorted(posts):
            d.poly(rect(x-65,y-65,130,130))
        width = b[0]-a[0]
        d.arc(a,width,0,90)
        d.line(a,(a[0],a[1]+width))
        d.text(((a[0]+b[0])/2,a[1]+550),"安全门")

    d.add_block(names["BELT"],conveyor_leaf)
    d.add_block(names["DEVICE"],device_leaf)
    d.add_block(names["POD"],pod)
    d.add_block(names["CONTAINER"],container)
    if through_parent:
        d.add_block(names["OUTER"],lambda: d.insert(names["CONTAINER"],(0,0)))
        d.insert(names["OUTER"],origin,yaw)
    else:
        d.insert(names["CONTAINER"],origin,yaw)

    for i,(s,t) in enumerate(edges):
        c.truth["fences"].append(_s(f"{prefix}-rail-{i}", move(s),move(t),
            verification="VERIFIED",tag="TIGHT_REAL_FENCE"))
    projected = [move(p) for p in belt]
    c.neg_ring(projected,"fences",f"CONVEYOR_FRAME_{prefix}")
    for n in c.truth["negative"]:
        if n["tag"].startswith("CONVEYOR_FRAME_"):
            n["tag"] = "CONVEYOR_FRAME"
    ga,gb = move(a),move(b)
    c.truth["openings"].append(_p(prefix+"-gate",((ga[0]+gb[0])/2,(ga[1]+gb[1])/2),
        clearWidthMm=1170,grossWidthMm=1300,widthCeilingMm=1170,sillHeightMm=0,kind="safety_gate",
        axisMm=[cs,sn],verification="VERIFIED",
        physicalHostIds=[prefix+"-rail-2",prefix+"-rail-3"],postAnchorsMm=[ga,gb]))


def nested_oblique_islands():
    c = Case("w2-nested-oblique-islands",(8900,7600))
    _append_oblique_cell(c,"angled-one",(3500,4600),24,through_parent=True)
    _append_oblique_cell(c,"angled-two",(22300,17300),-31,through_parent=True)
    c.truth["uniqueFenceCornerPosts"] = True
    return c


def anon_layer_zero_stress():
    c = Case("w2-zero-layer-boundaries",(5100,5500))
    d = c.dxf
    # A verified distant wall must not authorize a lookalike anonymous ring or 5S aisle.
    d.line((0,0),(9700,0))
    d.line((340,240),(9250,240))
    c.truth["walls"].append(_s("paired-distant-wall",(340,120),(9250,120),thicknessMm=240,
                               sourceKind="medial_axis_double",verification="VERIFIED"))
    office = rect(800,4200,4600,3550)
    aisle = rect(7200,4200,4400,3450)
    anonymous = rect(12500,4200,4500,3450)
    for p in (office,aisle,anonymous):
        for a,b in zip(p,p[1:]+p[:1],strict=True):
            d.line(a,b)
    d.text((1950,5700),"配电间",multiline=True)
    d.text((8400,6100),"叉车通道",multiline=True)
    c.truth_ring(office,"walls","labelled-room",verification="ASSUMED_PREVIEW")
    c.neg_ring(aisle,"walls","5S_EDGE")
    c.neg_ring(anonymous,"walls","UNSUPPORTED_AMBIGUITY")
    return c


WAVE2_FACTORIES = (wall_materials_and_rails, rotated_section_grid, opening_policy_gallery,
                   nested_oblique_islands, anon_layer_zero_stress)


def synthesize_wave2(directory: Path):
    directory.mkdir(parents=True, exist_ok=True)
    return [func().save(directory) for func in WAVE2_FACTORIES]
