"""Reviewed local catalog options. All dimensions are millimetres."""
import math
import re

FLOOR_TRACK = "2e3ff3d7-55f9-4a29-a419-79bd8dbcb933"
INVERTED_GANTRY = "59871dd7-814a-4292-935d-5b17b3669d72"
SINGLE_AXIS_POSITIONER = "282bc255-5088-422a-8368-1163096483f3"
TWO_AXIS_POSITIONER = "25d1cc20-8a62-44c6-9d01-45d87a77db2e"
TURNTABLE_CONVEYOR = "a96328e1-d388-45b6-bc77-c5b2cce78b5a"
CONVEYOR = "74b51080-4c4e-4063-a6e9-924c4ac05185"
CART = "f58910f4-2d0c-4627-a06f-2ce4d501544a"
FENCE = "bee2ac76-7a1e-4c0d-a226-fb209efc02d8"
GATE = "15fdf9b3-19cd-4e01-a7bf-d2837d99ad49"
# Only these templates have known controls. Other matches stay rigid.
SPECS = {
    "roller": (CONVEYOR, "Conveyor · 辊道", "ConveyorLength", "ConveyorWidth"),
    "belt": (CONVEYOR, "Conveyor · 皮带", "ConveyorLength", "ConveyorWidth"),
    "cart": (CART, "Cart · 牵引料车", "CartLength", "CartWidth"),
    "track": (FLOOR_TRACK, "Robot Floor Track", "StrokeX", None),
    "gantry": (INVERTED_GANTRY, "Gudel TMO 4 C", "TrackLength", None),
    "fence": (FENCE, "Generic Fence", "FenceLength", None),
    "gate": (GATE, "Troax Gate", "FenceLength", None),
}
ROLE_TYPES = {"cart": ("resource tools","facilities factory","warehousing"),
              "rack": ("warehousing","facilities factory"),
              "workstation": ("manual workstations",)}
ROLE_WORDS = {"cart": r"\b(?:trolley|cart)\b", "rack": r"\b(?:rack|shelving)\b",
              "workstation": r"\b(?:workstation|workbench)\b"}
EXTRA = {"roller": {"Advanced::RollerRadius": (6,100)},
         "gantry": {"ColumnHeight": (1200,6000)}, "track": {"BaseHeight": (50,1000)}}


def native_roller_properties(pitch, width):
    heavy = width >= 1400
    spacing = max(24., min(240., pitch or (200. if heavy else 100.)))
    return {"Presets": "Heavy Roll Conveyor" if heavy else "Roll Conveyor",
            "ShowRollers": True, "ShowBelts": False, "Advanced::ProfileConstruction": not heavy,
            "Advanced::StructureWeight": 1. if heavy else .6, "Advanced::BeltRollers": False,
            "Advanced::NumberOfBelts": 1, "Advanced::BeltSpacing": 0.,
            "Advanced::SingleLeg": False, "Advanced::ExtraAxle": True,
            "Advanced::RollerSpacing": spacing, "Advanced::RollerRadius": min(100. if heavy else 50., .42*spacing)}


def gudel_frame(center, yaw, length):
    a = math.radians(yaw-90)
    c, s = math.cos(a), math.sin(a)
    def point(x,y,z):
        u,v = x+27.498779297, y+407.499359131-length/2
        return center[0]+c*u-s*v, center[1]+s*u+c*v, center[2]+z
    return point


def gudel_leg_count(length):
    return max(2, round(length/3000)+1)


def gudel_footings(center, yaw, length):
    point = gudel_frame(center,yaw,length)
    n = gudel_leg_count(length)
    return [point(-802.498779297, -407.499359131+i*length/(n-1), 0) for i in range(n)]


def gudel_mount(center, yaw, length, height, target):
    point = gudel_frame(center,yaw,length)
    base = point(-28.199812,385.476279,0)
    a = math.radians(yaw)
    distance = (target[0]-base[0])*math.cos(a)+(target[1]-base[1])*math.sin(a)
    travel = min(max(0.,length-1604.),max(0.,distance))
    return travel, point(-28.199812,385.476279+travel,1300.+(height-1200.)*1200./1781.929)


def valid_spec(spec):
    def number(x,lo,hi):
        return type(x) in (int,float) and lo <= x <= hi
    if not isinstance(spec,dict) or not isinstance(spec.get("role"),str) or spec["role"] not in SPECS:
        return False
    allowed = EXTRA.get(spec["role"],{})
    props = spec.get("properties",{})
    return (set(spec) <= {"role","length","width","height","pitch","properties"}
            and all(number(spec.get(k),1,30000) for k in ("length","width","height"))
            and ("pitch" not in spec or spec["role"]=="roller" and number(spec["pitch"],24,240))
            and isinstance(props,dict) and all(k in allowed and number(v,*allowed[k]) for k,v in props.items())
            and props.get("Advanced::RollerRadius",0)*2 < spec.get("pitch",100))


def controls(spec):
    if not valid_spec(spec):
        raise ValueError("invalid industrial controls")
    role = spec["role"]
    l,w,h = (spec[k] for k in ("length","width","height"))
    if role in ("roller","belt"):
        data = native_roller_properties(spec.get("pitch"),w) if role=="roller" else {
            "Presets":"Belt Conveyor","ShowRollers":False,"ShowBelts":True}
        data.update(ConveyorLength=l, ConveyorWidth=w, ConveyorHeight=h)
    elif role=="cart":
        data = dict(CartLength=l, CartWidth=w, CartHeight=h)
    elif role=="gantry":
        data = dict(TrackLength=l, NoOfLegs=gudel_leg_count(l), ColumnHeight=h)
    elif role=="track":
        data = dict(StrokeX=l)
    elif role=="gate":
        data = {}
    else:
        data = dict(FenceLength=l,FenceHeight=h)
    data.update(spec.get("properties",{}))
    return data


def catalog(path):
    """Never attach or write the input. Geometry is advisory, never a load path."""
    if not path:
        return ()
    try:
        import sqlite3
        from contextlib import closing
        from .blueprint import safe_path
        db = safe_path(path)
        if db.suffix.lower()!=".sqlite":
            return ()
        with closing(sqlite3.connect(db.as_uri()+"?mode=ro&immutable=1",uri=True)) as cx:
            cx.execute("PRAGMA trusted_schema=OFF")
            cx.execute("PRAGMA query_only=ON")
            return tuple(cx.execute("""SELECT lower(i.vcid),i.name,i.catalog_type,i.size_x,i.size_y,i.z_max-i.z_min
                FROM l1_index i JOIN l2_vectors v USING(vcid,revision,detailed_revision)
                WHERE i.schema_version=4 AND i.is_variant_only=0 AND length(i.name)<=100
                AND i.size_x>0 AND i.size_y>0 AND i.z_max>i.z_min ORDER BY i.vcid LIMIT 20000"""))
    except (ImportError,OSError,ValueError,RuntimeError):
        return ()
    except sqlite3.Error:
        return ()


def shape_fit(role, name, category, x, y, w, d):
    if category.lower().replace(" - "," ") not in ROLE_TYPES.get(role,()):
        return 0
    if not re.search(ROLE_WORDS[role],name.lower()) or x>w or y>d or min(x/w,y/d)<.77:
        return 0
    return x*y/(w*d)


def candidates(family, rows, spec=None):
    w,d = family["widthMm"],family["depthMm"]
    role = family.get("semanticClass")
    if family.get("semanticSource")=="conflict":
        return []
    kinds = {"cart":["cart"],"track":["track"],"rail_frame":["roller","belt"],
             "conveyor":["belt","roller"]}.get(role,[])
    if spec:
        kinds = [spec["role"]]
    ranked = []
    for kind in kinds:
        key,name,_,_ = SPECS[kind]
        l,wide = max(w,d),min(w,d)
        turn = int(w<d)
        if kind=="gantry":
            turn = (turn-1)%4
        if kind=="track" and (l<1500 or wide<1200):
            continue
        if kind=="cart" and l<700:
            continue
        height = {"cart":300,"gantry":3000,"fence":2000,"gate":2000,"track":900}.get(kind,700)
        config = spec or dict(role=kind,length=l,width=wide,height=height)
        ranked.append((2-len(ranked)*.1,dict(catalogId=key,name=name,quarterTurn=turn,spec=config)))
    if not spec and role in ROLE_TYPES:
        for key,name,category,x,y,z in rows:
            if key==CART or not re.fullmatch("[0-9a-f-]{36}",key) or not name.isprintable():
                continue
            for q in (0,1):
                score = shape_fit(role,name,category,x,y,*((d,w) if q else (w,d)))
                if score:
                    ranked.append((score,dict(catalogId=key,name=name,quarterTurn=q,spec=None)))
    top = {}
    for _,item in sorted(ranked,key=lambda t:-t[0]):
        top.setdefault((item["catalogId"],(item["spec"] or {}).get("role")),item)
    return list(top.values())[:3]
