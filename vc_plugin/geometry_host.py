"""Tessellate the already-solved blueprint envelope for VC's triangle API.

No intersections, trims, contour fitting or fallback boxes. C# supplies
convex pieces for walls/corner cuts and individual flanges/webs for H steel.
"""
import math

MAX_CYLINDER_FACETS=512
CYLINDER_RADIAL_ERROR_MM=.02


def mesh_for(row,origin):
    ox,oy,oz=origin
    low,high=row["zMinMm"]-oz,row["zMaxMm"]-oz
    if not (math.isfinite(low) and math.isfinite(high) and high>low):
        raise ValueError("invalid authored vertical extent")
    circle=row.get("circleMm")
    if circle is None:
        polygon=[(x-ox,y-oy) for x,y in row["polygonMm"]]
        if row.get("role") == "equipment_proxy":
            # Mesh points are in the right-handed INSERT frame. The world
            # pose carries the yaw, just as for an actual catalog component.
            a = math.radians(row["proxyPose"][2])
            c, s = math.cos(a), math.sin(a)
            polygon = [(x*c+y*s, y*c-x*s) for x,y in polygon]
    else:
        x,y=circle["centerMm"]
        radius=circle["radiusMm"]
        if not math.isfinite(radius) or radius<=0:
            raise ValueError("invalid authored cylinder radius")
        arc=math.acos(max(0.0,1-CYLINDER_RADIAL_ERROR_MM/radius))
        if not arc:
            raise ValueError("cylinder cannot meet radial budget")
        count=max(24,math.ceil(math.pi/arc))
        if count>MAX_CYLINDER_FACETS:
            raise ValueError("cylinder cannot meet radial budget")
        polygon=[(x-ox+radius*math.cos(math.tau*i/count),
                  y-oy+radius*math.sin(math.tau*i/count)) for i in range(count)]
    size=len(polygon)
    if not 3<=size<=MAX_CYLINDER_FACETS:
        raise ValueError("unsupported authored polygon length")
    if not all(math.isfinite(v) for pt in polygon for v in pt):
        raise ValueError("nonfinite authored polygon vertex")
    twice=sum(a[0]*b[1]-a[1]*b[0] for a,b in zip(polygon,polygon[1:]+polygon[:1]))
    if abs(twice)<=1e-7:
        raise ValueError("authored polygon has no area")
    if twice<0:
        polygon.reverse()
    if circle is None:
        # Validate the solver's strict convex-pieces contract, not the original
        # CAD. Reject self-crossing and concave input instead of overfilling.
        for i,a in enumerate(polygon):
            b=polygon[(i+1)%size]
            dx,dy=b[0]-a[0],b[1]-a[1]
            if math.hypot(dx,dy)<1e-7 or min(dx*(p[1]-a[1])-dy*(p[0]-a[0]) for p in polygon)<-1e-6:
                raise ValueError("authored polygon is not one convex piece")
    points=[(x,y,z) for z in (low,high) for x,y in polygon]
    triangles=[]
    for i in range(1,size-1):
        a,b,c=polygon[0],polygon[i],polygon[i+1]
        if abs((b[0]-a[0])*(c[1]-a[1])-(b[1]-a[1])*(c[0]-a[0]))>1e-8:
            triangles.extend(((0,i+1,i),(size,size+i,size+i+1)))
    for i in range(size):
        j=(i+1)%size
        triangles.extend(((i,j,j+size),(i,j+size,i+size)))
    return points,triangles
