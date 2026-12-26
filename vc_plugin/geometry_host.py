"""Tessellate the already-solved blueprint envelope for VC's triangle API.

No intersections, trims, contour fitting or fallback boxes. C# supplies
convex pieces for walls/corner cuts and individual flanges/webs for H steel.
"""
import math

MAX_CYLINDER_FACETS=512
CYLINDER_RADIAL_ERROR_MM=.02


def verify_triangles(points, triangles, sets):
    """Check the evaluated node. VC splits vertices along sharp edges and may reindex faces."""
    def key(v):
        return float(v.X), float(v.Y), float(v.Z)

    # A node is local to its base point. Allow a single-precision conversion
    # of long members, never a relative tolerance on plant world coordinates.
    eps = max(.002, min(.02, max(abs(x) for p in points for x in p)*1.2e-7))
    cache = {p:i for i,p in enumerate(points)}
    faces = {tuple(sorted(t)) for t in triangles}
    if len(faces) != len(triangles) or not faces:
        raise ValueError("invalid source mesh")
    for mesh in sets:
        count = getattr(mesh, "TriangleCount", 0)
        if not count:
            continue
        if count > len(faces) or not 3 <= mesh.PointCount <= 3*count:
            raise ValueError("native triangle count mismatch")
        local = []
        for i in range(mesh.PointCount):
            p = key(mesh.getPoint(i))
            if p not in cache:
                if not all(map(math.isfinite, p)):
                    raise ValueError("nonfinite native mesh point")
                j = min(range(len(points)), key=lambda n:math.dist(points[n],p))
                if math.dist(points[j],p) > eps:
                    raise ValueError("native mesh point outside authored envelope")
                cache[p] = j
            local.append(cache[p])
        for i in range(count):
            t = mesh.getTriangle(i)
            if len(t) != 3 or not all(0 <= j < len(local) for j in t):
                raise ValueError("invalid native triangle")
            face = tuple(sorted(local[j] for j in t))
            if face not in faces:
                raise ValueError("duplicate or altered native triangle")
            faces.remove(face)
    if faces:
        raise ValueError("empty or incomplete native mesh")


def _roller_mesh(polygon,low,high):
    """Static, independent roller module. Keep the exact reserved footprint."""
    w=max(x for x,y in polygon)-min(x for x,y in polygon)
    d=max(y for x,y in polygon)-min(y for x,y in polygon)
    length,width=max(w,d),min(w,d)
    if width<299 or high-low<49 or length<1.29*width:
        raise ValueError("invalid transport envelope")
    points,faces=[],[]
    def solid(a,b):
        # Two same-order rings. The first outward cap faces away from b.
        n=len(a)
        k=len(points)
        points.extend(a+b)
        for j in range(1,n-1):
            faces.extend(((k,k+j+1,k+j),(k+n,k+n+j,k+n+j+1)))
        for j in range(n):
            p,q=k+j,k+(j+1)%n
            faces.extend(((p,q,q+n),(p,q+n,p+n)))
    def box(x1,x2,y1,y2,z1,z2):
        def ring(z):return [(x1,y1,z),(x2,y1,z),(x2,y2,z),(x1,y2,z)]
        solid(ring(z1),ring(z2))
    x,y,h=length/2,width/2,high-low
    thickness=min(55.,width*.09)
    pitch=length/max(4,min(60,round(length/min(160,width*.24))))
    radius=min(38.,pitch*.38,h*.09)
    for sign in (-1,1):
        v=sign*(y-thickness/2)
        box(-x,x,v-thickness/2,v+thickness/2,high-3*radius,high-.65*radius)
        for i in (-1,1):
            u=i*(x-min(110.,length*.16))
            box(u-30,u+30,v-.4*thickness,v+.4*thickness,low,high-3*radius)
    for i in range(round(length/pitch)):
        u=-x+(i+.5)*pitch
        def ring(v):
            return [(u+radius*math.cos(j*math.pi/6),v,high-radius-radius*math.sin(j*math.pi/6))
                    for j in range(12)]
        solid(ring(-y+thickness),ring(y-thickness))
    if d>w:points=[(-b,a,z) for a,b,z in points]
    return points,faces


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
            if row.get("transportRun") and row.get("representation")=="T":
                return _roller_mesh(polygon,low,high)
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
