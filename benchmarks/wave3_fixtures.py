"""Independent Wave 3 synthetic drawings and tiny locally generated catalog."""
from __future__ import annotations

from contextlib import closing
import math
from pathlib import Path
import sqlite3
import struct
import zlib

from fixtures import Case, _p, _s, rect
from volume3 import box_polygon
from wave2_fixtures import _append_oblique_cell


def _probe(c, id_, center, width, depth, z0, z1, *, role=None, yaw=0, void=False):
    row={"id":id_, "centerMm":center, "widthMm":width, "depthMm":depth,
         "zMinMm":z0,"zMaxMm":z1, "yawDeg":yaw}
    if role:
        row["role"]=role
    if void:
        row["mustBeVoid"]=True
    c.truth.setdefault("volumeProbes3D",[]).append(row)


def _filled_wall(c, id_, a, b, width):
    center=((a[0]+b[0])/2,(a[1]+b[1])/2)
    yaw=math.degrees(math.atan2(b[1]-a[1],b[0]-a[0]))
    c.dxf.solid(box_polygon(center,math.dist(a,b),width,yaw))
    c.truth["walls"].append(_s(id_,a,b,thicknessMm=width,sourceKind="hatch_solid",verification="VERIFIED"))
    return yaw


def _line_wall(c,id_,a,b,thick):
    ux,uy=(b[0]-a[0])/math.dist(a,b),(b[1]-a[1])/math.dist(a,b)
    n=(-uy*thick/2,ux*thick/2)
    for sign in (-1,1):
        c.dxf.line((a[0]+sign*n[0],a[1]+sign*n[1]),(b[0]+sign*n[0],b[1]+sign*n[1]))
    c.truth["walls"].append(_s(id_,a,b,thicknessMm=thick,sourceKind="medial_axis_double",
                                verification="VERIFIED"))


def junctions_and_column():
    c=Case("w3-junctions-column",(9400,5300))
    # Authored centerlines with positive XY intersections before any postprocessing.
    # Wall identities/lengths are scored in plan; separate true witnesses require the
    # material across each joint even if a safe solid partition changes its ownership.
    cases=[
        ("L", (1000,1000),(6000,1000),(1000,1000),(1000,5100),200,220),
        ("T", (8500,1000),(15200,1000),(11900,1000),(11900,5300),220,240),
        ("X", (500,7700),(7300,7700),(3400,5250),(3400,10700),200,220),
        ("oblique", (9000,7800),(16100,7800),(12100,7800),(14300,11300),210,220),
    ]
    for name,a,b,p,q,w,d in cases:
        _filled_wall(c,name+"-host",a,b,w)
        yaw=_filled_wall(c,name+"-branch",p,q,d)
        center=(12100,7800) if name=="oblique" else (3400,7700) if name=="X" else p
        # Preserve occupied cross-sections before, near and after the intersection.
        dx=q[0]-center[0]
        dy=q[1]-center[1]
        scale=math.hypot(dx,dy)
        for i,x in enumerate((150,480,1280)):
            loc=(center[0]+dx*x/scale,center[1]+dy*x/scale)
            _probe(c,name+"-guest-"+str(i),loc,14,14,350,2700,role="wall_body",yaw=yaw)
        mid=((a[0]+b[0])/2,(a[1]+b[1])/2)
        _probe(c,name+"-host-section",mid,18,18,350,2600,role="wall_body")
        _probe(c,name+"-above-ceiling",mid,45,45,3030,3210,void=True)
        # The raw author allows nominal planar intersections only for its own joints;
        # Wave 3 separately refuses any overlapping installed parameter volumes.
        c.truth["permittedContacts"].append([name+"-host",name+"-branch"])
    c.dxf.poly(rect(3390,13180,420,440))
    _line_wall(c,"embedded-host",(210,13400),(8950,13400),220)
    c.truth["columns"].append(_p("embedded-real",(3600,13400),verification="VERIFIED",shape="rect",
                                  widthMm=420,depthMm=440,yawDeg=0,embeddedInWall=True))
    c.truth["permittedContacts"].append(["embedded-host","embedded-real"])
    _probe(c,"embedded-column-material",(3600,13400),90,90,100,2800,role="column")
    _probe(c,"left-of-cut-column",(3290,13400),14,14,100,2800,role="wall_body")
    _probe(c,"right-of-cut-column",(3920,13400),14,14,100,2800,role="wall_body")
    return c


def opening_solids():
    c=Case("w3-opening-z",(4400,3200))
    d=c.dxf
    for i,(kind,width,sill) in enumerate((("swing_door",1040,0),("window",1440,490))):
        x,y,wall=4200,6100*i,220
        l,r=x-width/2,x+width/2
        _line_wall(c,kind+"-left",(100,y+wall/2),(l,y+wall/2),wall)
        _line_wall(c,kind+"-right",(r,y+wall/2),(8100,y+wall/2),wall)
        for q in (l,r):
            d.line((q,y),(q,y+wall))
        if kind=="window":
            d.text((x,y+wall/2),"窗 SILL=490")
            for frac in (.3,.7):
                d.line((l,y+wall*frac),(r,y+wall*frac))
        else:
            d.arc((l,y+wall),width,0,90)
            d.line((l,y+wall),(l,y+wall+width))
        c.truth["openings"].append(_p(kind,(x,y+wall/2),kind=kind,verification="VERIFIED",
            clearWidthMm=width,grossWidthMm=width,widthCeilingMm=width,axisMm=[1,0],sillHeightMm=sill,
            physicalHostIds=[kind+"-left",kind+"-right"]))
        _probe(c,kind+"-measured-passage",(x,y+wall/2),width-20,wall-20,
               sill+3,sill+2097,void=True)
        _probe(c,kind+"-overhead-body",(x,y+wall/2),width-40,wall-40,
               sill+2107,2990,role="lintel")
        # A dedicated full-height signed opening would have no lintel; here both have
        # positive remaining height. Only the lower window region requires a sill.
        _probe(c,kind+"-base-evidence",(x,y+wall/2),width-35,wall-35,8,470,
               role="sill" if sill else None,void=not sill)
        c.truth.setdefault("openingEnvelopes3D",[]).append({"id":kind,"lintel":[sill+2100,3000],
             "sill":[0,sill] if sill else None})
    return c


def fraction_fence():
    c=Case("w3-fence-3370",(9000,7510))
    _append_oblique_cell(c,"fractional",(3500,4100),19,through_parent=True)
    c.truth["uniqueFenceCornerPosts"]=True
    c.truth["fencePartition3D"]=[{"id":"fractional-rail-3", "totalMm":3370,"maxPartMm":2000,
                                   "partitionLengthsMm":[1370,2000]}]
    return c


# Relative, asymmetric CAD profiles generated independently of the matching code.
# Every catalog row encodes which measurements we intended, not the candidate's output.
CONVEYOR_BODY = [(0,0),(2840,0),(2840,940),(0,940),(0,0)]
CONVEYOR_DETAIL = [((100,90),(2090,90)),((100,170),(1920,170)),
                   ((250,250),(2220,250)),((100,760),(2080,760)),
                   ((390,680),(1780,680)),((930,580),(2230,580)),
                   ((2190,30),(2800,330)),((2800,330),(2040,410)),
                   ((2800,330),(2450,840)),((1980,470),(2440,850)),
                   ((850,330),(850,570)),((1580,310),(1580,585)),
                   ((1150,400),(1800,400)),((2210,885),(2820,885))]
CONVEYOR=tuple(zip(CONVEYOR_BODY,CONVEYOR_BODY[1:]))+tuple(CONVEYOR_DETAIL)
RECT_TRAP=tuple(zip([(0,0),(1320,0),(1320,830),(0,830)],[(1320,0),(1320,830),(0,830),(0,0)]))
NEAR_TRAP=RECT_TRAP+(((570,400),(752,403)),((569,421),(750,424)))
TWIN_BODY=[(0,0),(1780,0),(1780,1150),(0,1150),(0,0)]
TWIN=tuple(zip(TWIN_BODY,TWIN_BODY[1:]))+(((80,110),(700,110)),((120,200),(870,210)),
      ((100,330),(1280,370)),((330,550),(1730,690)),((450,690),(1150,1080)),
      ((1530,540),(1350,770)),((1330,500),(1560,160)),((640,760),(120,1060)))


def device_transforms_and_grey():
    c=Case("w3-equipment-pose-gates",(11000,7100))
    d=c.dxf
    c.truth["classes"].append("equipment")
    c.truth["equipmentPositiveCatalogFamily"]="TEST-CONVEYOR-GEARBOX"
    c.truth["requiresTopviewCatalog"]=True
    block_base=(321,-143)
    offset=(730,260)
    def pts(pt):
        return (pt[0]+offset[0],pt[1]+offset[1])
    def family(name,profile):
        d.add_block(name,lambda: [d.line(pts(a),pts(b)) for a,b in profile],base=block_base)
    family("CONVEYOR_TEST_FAMILY",CONVEYOR)
    family("PALLET_RECT_TEST",RECT_TRAP)
    family("CRATE_ALMOST_RECT_TEST",NEAR_TRAP)
    family("ROBOT_TIED_NEIGHBORS_TEST",TWIN)
    def center(pos,yaw,scale,profile):
        x=(max(p[0] for line in profile for p in line)+min(p[0] for line in profile for p in line))/2
        y=(max(p[1] for line in profile for p in line)+min(p[1] for line in profile for p in line))/2
        x,y=(x+offset[0]-block_base[0])*scale[0],(y+offset[1]-block_base[1])*scale[1]
        theta=math.radians(yaw)
        return (pos[0]+x*math.cos(theta)-y*math.sin(theta),pos[1]+x*math.sin(theta)+y*math.cos(theta))
    placements=[((1800,1550),0,1),((6800,1950),90,1),((12100,4150),180,1),
                ((15400,4400),270,1),((17700,6900),27,1),((22500,7200),337,1.04)]
    for i,(pos,yaw,scale) in enumerate(placements):
        d.insert("CONVEYOR_TEST_FAMILY",pos,yaw, scale=(scale,scale))
        c.truth["equipment"].append(_p(f"conveyor-{i}",center(pos,yaw,(scale,scale),CONVEYOR),
             verification="VERIFIED",category="conveyor",vcCatalogHint="TEST-CONVEYOR-GEARBOX",
             yawDeg=yaw,yawPeriod=360,sizeMm=[2840*scale,940*scale,720],
             blockFamilyTruth="CONVEYOR_TEST_FAMILY"))
    mirror=(27000,9700)
    d.insert("CONVEYOR_TEST_FAMILY",mirror,19,scale=(-1,1))
    c.truth["negative"].append(_p("nonrigid-mirrored-pose",center(mirror,19,(-1,1),CONVEYOR),
          predictedClass="equipment",tag="MIRRORED_WITHOUT_SAFE_ASSET"))
    traps=[("PALLET_RECT_TEST",RECT_TRAP,"CRATE_VS_AGV"),
           ("CRATE_ALMOST_RECT_TEST",NEAR_TRAP,"NEAR_RECTANGLE_DIRECTION"),
           ("ROBOT_TIED_NEIGHBORS_TEST",TWIN,"TOPVIEW_MARGIN_TIE")]
    for i,(name,profile,tag) in enumerate(traps):
        for j in range(2):
            pos=(4700+5200*i,14100+3500*j)
            yaw=(i*33+j*90)%360
            d.insert(name,pos,yaw)
            c.truth["negative"].append(_p(f"{tag.lower()}-{j}",center(pos,yaw,(1,1),profile),
                 predictedClass="equipment",tag=tag))
    return c


WAVE3_FACTORIES=(junctions_and_column,opening_solids,fraction_fence,device_transforms_and_grey,)


def synthesize_wave3(directory: Path):
    directory.mkdir(parents=True,exist_ok=True)
    return [case().save(directory) for case in WAVE3_FACTORIES]


def synthesize_actual_clash_probe(directory: Path):
    c=device_transforms_and_grey()
    c.key=c.truth["caseId"]="w3-deliberately-interfering-solids"
    # In authentic raw DXF, add one 2,840x940x720 family member translated
    # (-1,000,+300) alongside the first, separated from the next 90-degree
    # instance. Their projected overlap is 1,840x640,
    # with 720 mm shared Z. No predicted data, geometry, or report is modified.
    c.dxf.insert("CONVEYOR_TEST_FAMILY",(800,1850),0)
    first=c.truth["equipment"][0]
    x,y=first["centerMm"]
    c.truth["equipment"].append(dict(first,id="deliberate-interference",centerMm=[x-1000,y+300]))
    c.truth["focusMm"]=(x-500,y+150)
    c.truth["intentionalEnvelopeClash"]={"ownerTruthIds":["conveyor-0","deliberate-interference"],
                                         "expectedPairs":1,"analyticOverlapSizeMm":[1840,640,720]}
    return c.save(directory)


def write_synthetic_catalog(path: Path):
    if path.exists():
        raise FileExistsError("synthetic catalog output already exists")
    with closing(sqlite3.connect(path)) as db, db:
        db.executescript("""
        CREATE TABLE l1_index(vcid TEXT, revision TEXT, detailed_revision TEXT, catalog_type TEXT,
            bbox_x0 REAL, bbox_y0 REAL, bbox_x1 REAL, bbox_y1 REAL,
            size_x REAL, size_y REAL, z_min REAL, z_max REAL, PRIMARY KEY(vcid,revision,detailed_revision));
        CREATE TABLE l2_vectors(vcid TEXT, revision TEXT, detailed_revision TEXT,
            edges_blob BLOB, PRIMARY KEY(vcid,revision,detailed_revision));
        """)
        for name,pattern,w,h,z,kind in [
            ("TEST-CONVEYOR-GEARBOX",CONVEYOR,2840,940,720,"conveyors"),
            ("DONT-CONFUSE-AGV",RECT_TRAP,1320,830,520,"agv"),
            ("TIED-NEAR-CRATE",NEAR_TRAP,1320,830,680,"container"),
            ("TWIN-SHAPE-A",TWIN,1780,1150,1000,"industrial robots"),
            ("TWIN-SHAPE-B",TWIN,1780,1150,1000,"industrial robots"),
        ]:
            blob=bytearray()
            def point(pair):
                return [round((pair[0]-w/2)*60000/max(w,h)),
                        round((pair[1]-h/2)*60000/max(w,h))]
            for a,b in pattern:
                blob+=struct.pack("<4hBB",*point(a),*point(b),0,1)
            db.execute("INSERT INTO l1_index VALUES(?,?,?,?,?,?,?,?,?,?,?,?)",
                       (name,"1","A",kind,0,0,w,h,w,h,0,z))
            db.execute("INSERT INTO l2_vectors VALUES(?,?,?,?)",(name,"1","A",zlib.compress(blob)))
    return path
