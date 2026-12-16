"""Independent CAD2VC 3D envelope oracle. No engine packages, geometry, or fixtures imported."""
from __future__ import annotations

from dataclasses import dataclass
import math

from score_blueprint import ValidationError


# Small absolute tolerance in millimetres. It is intentionally fixed in the scorer
# rather than chosen by an evaluated candidate that might hide a real intrusion.
CLEARANCE_TOL_MM = 0.02
WORK_CAP = 2_000_000
NUMERIC_EPS = 1e-8
ROLES = {"wall_body", "lintel", "sill", "column", "fence_panel", "fence_post", "equipment"}


def xy(xy_value):
    if (not isinstance(xy_value, (list, tuple)) or len(xy_value) != 2
            or any(type(x) not in (int,float) or not -10**10 <= x <= 10**10 for x in xy_value)):
        raise ValidationError("3D envelope uses a nonfinite or malformed XY coordinate")
    return tuple(map(float,xy_value))


def number(v):
    if type(v) not in (int,float) or not -10**10 <= v <= 10**10:
        raise ValidationError("3D envelope uses a nonfinite or malformed scalar")
    return float(v)


def cross(a,b,p):
    return (b[0]-a[0])*(p[1]-a[1])-(b[1]-a[1])*(p[0]-a[0])


def area(poly):
    if len(poly)<3:
        return 0
    # Relative triangles avoid catastrophic offset cancellation on georeferenced CAD.
    return sum(cross(poly[0],poly[i],poly[i+1]) for i in range(1,len(poly)-1))/2


def length(a,b):
    return math.hypot(b[0]-a[0],b[1]-a[1])


def contains_convex(poly,p):
    return all(cross(a,b,p) >= -NUMERIC_EPS for a,b in zip(poly,poly[1:]+poly[:1],strict=True))


def triangles(points):
    poly = list(points)
    if abs(area(poly)) <= NUMERIC_EPS or len(set(poly)) != len(poly):
        raise ValidationError("degenerate or repeated polygon vertices in 3D envelope")
    if area(poly) < 0:
        poly.reverse()
    # Use ear clipping, not the recognizer's SAT/projection routines. A concave H
    # profile stays concave; its open web bays must not become solid bounding boxes.
    for i, (a,b) in enumerate(zip(poly,poly[1:]+poly[:1],strict=True)):
        for j in range(i+2,len(poly)):
            if i==0 and j==len(poly)-1:
                continue
            c,d = poly[j],poly[(j+1)%len(poly)]
            p,q,r,s = cross(a,b,c),cross(a,b,d),cross(c,d,a),cross(c,d,b)
            if p*q < -NUMERIC_EPS and r*s < -NUMERIC_EPS:
                raise ValidationError("self-intersecting 3D polygon")
    while len(poly)>3:
        for i,b in enumerate(poly):
            a,c=poly[i-1],poly[(i+1)%len(poly)]
            z=cross(a,b,c)
            if abs(z) <= NUMERIC_EPS and abs(length(a,b)+length(b,c)-length(a,c)) <= NUMERIC_EPS:
                del poly[i]
                break
            if z<=NUMERIC_EPS or any(contains_convex((a,b,c),p)
                    for j,p in enumerate(poly) if j not in (i,(i-1)%len(poly),(i+1)%len(poly))):
                continue
            yield (a,b,c)
            del poly[i]
            break
        else:
            raise ValidationError("3D polygon could not be independently triangulated")
    if len(poly)==3 and area(poly)>NUMERIC_EPS:
        yield tuple(poly)


def clip(subject, aperture):
    """Sutherland–Hodgman oriented half-plane intersection of convex polygons."""
    result=list(subject)
    for a,b in zip(aperture,aperture[1:]+aperture[:1],strict=True):
        earlier=result
        result=[]
        if not earlier:
            break
        prev=earlier[-1]
        prev_side=cross(a,b,prev)
        for here in earlier:
            here_side=cross(a,b,here)
            if (prev_side>=0) != (here_side>=0):
                fraction=prev_side/(prev_side-here_side)
                result.append(tuple(x+fraction*(y-x) for x,y in zip(prev,here,strict=True)))
            if here_side>=0:
                result.append(here)
            prev,prev_side=here,here_side
    return result


def polygon_intrusion(a,b):
    intersection=clip(a,b)
    if len(intersection)<3 or area(intersection)<=NUMERIC_EPS:
        return False
    # Sub-tolerance strips are not declared physical collisions. This is measured
    # from the independently reconstructed intersection, not raw candidate AABB.
    width=math.inf
    for p,q in zip(intersection,intersection[1:]+intersection[:1],strict=True):
        d=length(p,q)
        if not d>NUMERIC_EPS:
            continue
        width=min(width,max(abs(cross(p,q,r))/d for r in intersection))
    return width>CLEARANCE_TOL_MM


def point_distance_to_segment(p,a,b):
    ab=(b[0]-a[0],b[1]-a[1])
    norm=ab[0]**2+ab[1]**2
    if norm<=NUMERIC_EPS:
        return length(p,a)
    t=max(0,min(1,((p[0]-a[0])*ab[0]+(p[1]-a[1])*ab[1])/norm))
    return length(p,(a[0]+t*ab[0],a[1]+t*ab[1]))


def circle_polygon(circle,triangles_):
    center,radius=circle
    for t in triangles_:
        if contains_convex(t,center):
            return radius>CLEARANCE_TOL_MM
        if min(point_distance_to_segment(center,a,b)
               for a,b in zip(t,t[1:]+t[:1],strict=True)) < radius-CLEARANCE_TOL_MM:
            return True
    return False


@dataclass(frozen=True)
class Solid:
    id: str
    owner: str
    role: str
    status: str
    z0: float
    z1: float
    bounds: tuple
    polygon: tuple | None
    triangles: tuple
    circle: tuple | None


def solid(row):
    if not isinstance(row,dict) or not isinstance(row.get("id"),str) or not row["id"]:
        raise ValidationError("3D solid has no independent identity")
    owner=row.get("ownerId")
    if not isinstance(owner,str) or not owner or row.get("role") not in ROLES:
        raise ValidationError("unknown volume owner or material role")
    status=row.get("status")
    if status not in ("VERIFIED","ASSUMED_PREVIEW","USER_CONFIRMED","RED_UNRESOLVED"):
        raise ValidationError("invalid status on parameter solid")
    z0,z1=number(row.get("zMinMm")),number(row.get("zMaxMm"))
    if z1-z0<=CLEARANCE_TOL_MM:
        raise ValidationError("non-positive or sub-tolerance Z depth in volume")
    if ("polygonMm" in row)==("circleMm" in row):
        raise ValidationError("volume must supply exactly a planar polygon or round section")
    pts,tr,round_=None,(),None
    if "polygonMm" in row:
        p=row["polygonMm"]
        if not isinstance(p,list) or not 3<=len(p)<=64:
            raise ValidationError("3D footprint vertex budget exceeded")
        pts=tuple(xy(point) for point in p)
        tr=tuple(triangles(pts))
        xs,ys=zip(*pts)
        bounds=(min(xs),min(ys),max(xs),max(ys))
        if not tr:
            raise ValidationError("non-positive material footprint")
    else:
        c=row["circleMm"]
        if not isinstance(c,dict):
            raise ValidationError("malformed round cylinder footprint")
        p,r=xy(c.get("centerMm")),number(c.get("radiusMm"))
        if r<=CLEARANCE_TOL_MM:
            raise ValidationError("cylinder radius insufficient")
        round_=p,r
        bounds=(p[0]-r,p[1]-r,p[0]+r,p[1]+r)
    return Solid(row["id"],owner,row["role"],status,z0,z1,bounds,pts,tr,round_)


def clash(a,b):
    if min(a.z1,b.z1)-max(a.z0,b.z0)<=CLEARANCE_TOL_MM:
        return False
    if (min(a.bounds[2],b.bounds[2])-max(a.bounds[0],b.bounds[0])<=CLEARANCE_TOL_MM or
            min(a.bounds[3],b.bounds[3])-max(a.bounds[1],b.bounds[1])<=CLEARANCE_TOL_MM):
        return False
    if a.circle and b.circle:
        return length(a.circle[0],b.circle[0]) < a.circle[1]+b.circle[1]-CLEARANCE_TOL_MM
    if a.circle:
        return circle_polygon(a.circle,b.triangles)
    if b.circle:
        return circle_polygon(b.circle,a.triangles)
    return any(polygon_intrusion(t1,t2) for t1 in a.triangles for t2 in b.triangles)


def own_intersections(solids):
    ordered=sorted(solids,key=lambda a:(a.bounds[0],a.id))
    pair_count=0
    contacts=set()
    for i,a in enumerate(ordered):
        for j in range(i+1,len(ordered)):
            b=ordered[j]
            if b.bounds[0]>=a.bounds[2]-CLEARANCE_TOL_MM:
                break
            pair_count+=1
            if pair_count>WORK_CAP:
                raise ValidationError("independent 3D contact scan work cap exceeded")
            if clash(a,b):
                contacts.add(tuple(sorted((a.id,b.id))))
    return contacts


def box_polygon(center, width, depth, yaw=0):
    x,y=xy(center)
    angle=math.radians(yaw)
    u,v=math.cos(angle),math.sin(angle)
    return [[x+a*u-b*v,y+a*v+b*u] for a,b in [(-width/2,-depth/2),(width/2,-depth/2),
                                             (width/2,depth/2),(-width/2,depth/2)]]


def witness_solid(ref):
    return solid({"id":ref["id"],"ownerId":ref["id"],"role":ref.get("role","wall_body"),
                  "status":"VERIFIED","zMinMm":ref["zMinMm"],"zMaxMm":ref["zMaxMm"],
                  "polygonMm":box_polygon(ref["centerMm"],ref["widthMm"],ref["depthMm"],
                                          ref.get("yawDeg",0))})


def inspect_witnesses(primitives, truth):
    """Independent signed material and void samples; never generated from prediction."""
    defects=[]
    for ref in truth.get("volumeProbes3D",()):
        probe=witness_solid(ref)
        touching=[v for v in primitives if clash(v,probe)]
        if ref.get("mustBeVoid"):
            if touching:
                defects.append({"truth":ref["id"],"unexpectedVolumeIds":[v.id for v in touching]})
        else:
            candidates=[v for v in touching if v.role==ref["role"]]
            if not candidates:
                defects.append({"truth":ref["id"],"missingMaterialRole":ref["role"]})
    return defects
