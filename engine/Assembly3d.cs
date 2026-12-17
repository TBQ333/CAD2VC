namespace Cad2Vc;

internal sealed partial class Assembly3d(Result r)
{
    internal sealed record Circle(V Center,double Radius);
    internal sealed record Body(string Id,string OwnerId,string Role,string Status,double ZMin,double ZMax,
        V[]? Polygon,Circle? Cylinder,V? Anchor=null)
    {
        public Box Bounds { get; }=Polygon!=null?Box.Around(Polygon):Box.Of(Cylinder!.Center,Cylinder.Center).Grow(Cylinder.Radius);
        public object Json(DrawingAxes axes)
        {
            Dictionary<string,object> row=new()
            {
                ["id"]=Id,["ownerId"]=OwnerId,["role"]=Role,["status"]=Status,["zMinMm"]=ZMin,["zMaxMm"]=ZMax
            };
            if(Polygon!=null) row["polygonMm"]=Polygon.Select(p=>axes.World(p).XY).ToArray();
            else row["circleMm"]=new{centerMm=axes.World(Cylinder!.Center).XY,radiusMm=Cylinder.Radius};
            if(Anchor is { } anchor) row["anchorMm"]=axes.World(anchor).XY;
            return row;
        }
    }
    internal sealed record Span(string Id,string OwnerId,V A,V B,bool First,bool Last)
    {
        public object Json(DrawingAxes axes)=>new{id=Id,ownerId=OwnerId,startMm=axes.World(A).XY,endMm=axes.World(B).XY,keepStartPost=First,keepEndPost=Last};
    }

    readonly List<Body> bodies=[];
    readonly List<Span> spans=[];
    readonly List<(Body Left,Body Right)> clashes=[];
    readonly List<(Body Hole,string? Host,string? Peer,string Kind)> voids=[];
    readonly List<(Body Hole,Body Solid)> intrusions=[];
    readonly List<string> issues=[];
    readonly HashSet<string> heldOwners=[];
    readonly HashSet<(string Support,string Dependent)> structureDependencies=[];
    bool partial;
    long trimWork;
    const int Cap=200000;

    public object Run(TopviewCatalog? catalog=null)
    {
        Columns();
        Walls();
        Heads();
        Fences();
        Equipment();
        Measure();
        ApertureVolumes();
        MeasureVoids();
        foreach(var (a,b) in clashes) HoldMixed(a.OwnerId,a.Status,b.OwnerId,b.Status);
        foreach(var (a,b) in intrusions) HoldMixed(a.OwnerId,a.Status,b.OwnerId,b.Status);
        HoldDoorMotion();
        ApplyConfidenceHolds();
        // Preserve any findings on decoded local geometry, but never
        // promote that limited analysis into a complete-source receipt.
        if(r.Source.HasFatalLoss) Miss("INCOMPLETE_SOURCE");
        CertifyPreviews();
        ReleasePeriodicColumnOwners();
        ColumnSupportedDoors();
        AddBends();
        if(r.Source.Review)ReviewEquipment(catalog??new([],"NO_DATABASE"));
        bool Committed(Body a,Body b)=>a.Status=="VERIFIED"&&b.Status=="VERIFIED";
        int committed=clashes.Count(c=>Committed(c.Left,c.Right))+intrusions.Count(c=>Committed(c.Hole,c.Solid));
        return new {
            version="assembly3d.v1",scope="BLUEPRINT_PARAMETER_ENVELOPES",status=partial?"PARTIAL":"ASSESSED",
            toleranceMm=Assembly3dGeometry.Tol, maxCircularReliefMm=.08, nativeVcMesh="NOT_RUN",
            inputCoverage=!r.Source.HasFatalLoss?"COMPLETE":"PARTIAL",
            volumes=bodies.Select(b=>b.Json(r.Source.Axes)),fenceSegments=spans.Select(s=>s.Json(r.Source.Axes)),
            clashes=clashes.Select(c=>new{a=c.Left.Id,b=c.Right.Id}),
            apertures=voids.Select(v=>new{ownerId=v.Hole.OwnerId,hostId=v.Host,peerHostId=v.Peer,kind=v.Kind,
                polygonMm=v.Hole.Polygon!.Select(p=>r.Source.Axes.World(p).XY),zMinMm=v.Hole.ZMin,zMaxMm=v.Hole.ZMax}),
            apertureIntrusions=intrusions.Select(i=>new{openingId=i.Hole.OwnerId,bodyId=i.Solid.Id}),
            automatic3dPlacementAllowed=!partial&&committed==0&&bodies.Any(b=>b.Status=="VERIFIED")&&
                !r.Issues.Any(i=>i.Severity=="RED"&&i.GroupId==null),
            threeDimensionalClashes=partial?(int?)null:clashes.Count+intrusions.Count,
            committedClashes=partial?(int?)null:committed,
            diagnostics=issues
        };
    }

    void Miss(string why)
    {
        partial=true;
        if(issues.Count<128) issues.Add(why);
    }

    bool TryAdd(Body b)
    {
        if(bodies.Count>=Cap) {Miss("VOLUME_LIMIT");return false;}
        if(!double.IsFinite(b.ZMin)||!double.IsFinite(b.ZMax)||b.ZMax<=b.ZMin||
            (b.Polygon!=null&&Assembly3dGeometry.Area(b.Polygon)<=0))
        {Miss("INVALID_VOLUME");return false;}
        bodies.Add(b);
        return true;
    }

    Body Shape(string owner,string role,string status,double z0,double z1,V[] polygon,V? anchor=null) =>
        new($"B{bodies.Count+1}",owner,role,status,z0,z1,polygon,null,anchor);

    void Columns()
    {
        foreach(var c in r.Columns)
        {
            var s=c.Shape;
            if(s.Shape=="circle")
            {
                if(!TryAdd(new($"B{bodies.Count+1}",c.Id,"column",c.Status,0,r.Source.Dimensions.Column,null,new(s.Center,s.Width/2)))) return;
            }
            else if(s.Shape=="h_steel")
            {
                var parts=HParts(s).ToArray();
                if(parts.Length==0) {Miss("H_PROFILE_UNRESOLVED");continue;}
                foreach(var p in parts) if(!TryAdd(Shape(c.Id,"column",c.Status,0,r.Source.Dimensions.Column,p))) return;
            }
            else if(!TryAdd(Shape(c.Id,"column",c.Status,0,r.Source.Dimensions.Column,
                Assembly3dGeometry.BoxPoly(s.Center,V.Polar(s.Yaw*Math.PI/180),s.Width,s.Depth)))) return;
        }
    }

    static IEnumerable<V[]> HParts(Section s)
    {
        if(s.Outline is not { Length:12 } loop) yield break;
        V u=V.Polar(s.Yaw*Math.PI/180),v=u.Left;
        var p=loop.Select(q=>new V((q-s.Center).Dot(u),(q-s.Center).Dot(v))).ToArray();
        static double[] Grid(IEnumerable<double> a)
        {
            List<double> cells=[];
            foreach(double x in a.OrderBy(x=>x)) if(cells.Count==0||x-cells[^1]>.01) cells.Add(x);
            return cells.ToArray();
        }
        double[] xs=Grid(p.Select(q=>q.X)), ys=Grid(p.Select(q=>q.Y));
        if(xs.Length!=4||ys.Length!=4) yield break;
        bool Inside(V point)
        {
            bool inside=false;
            for(int i=0;i<p.Length;i++)
            {
                V a=p[i],b=p[(i+1)%p.Length];
                if((a.Y>point.Y)!=(b.Y>point.Y)&&
                    a.X+(b.X-a.X)*(point.Y-a.Y)/(b.Y-a.Y)>point.X) inside=!inside;
            }
            return inside;
        }
        for(int x=0;x+1<xs.Length;x++)
        for(int y=0;y+1<ys.Length;y++)
        {
            V mid=new((xs[x]+xs[x+1])/2,(ys[y]+ys[y+1])/2);
            if(Inside(mid)) yield return Assembly3dGeometry.BoxPoly(s.Center+u*mid.X+v*mid.Y,u,xs[x+1]-xs[x],ys[y+1]-ys[y]);
        }
    }

    static bool Hit(Body a,Body b)
    {
        if(Math.Min(a.ZMax,b.ZMax)-Math.Max(a.ZMin,b.ZMin)<=Assembly3dGeometry.Tol) return false;
        if(a.Cylinder is { } x)
            return b.Cylinder is { } y? x.Center.Distance(y.Center)<x.Radius+y.Radius-Assembly3dGeometry.Tol:
                Assembly3dGeometry.CircleIntersects(x.Center,x.Radius,b.Polygon!);
        if(b.Cylinder is { } z) return Assembly3dGeometry.CircleIntersects(z.Center,z.Radius,a.Polygon!);
        return Assembly3dGeometry.Intersects(a.Polygon!,b.Polygon!);
    }

    void Measure()
    {
        var idx=new Index<int>(Enumerable.Range(0,bodies.Count),i=>bodies[i].Bounds);
        long work=0;
        for(int i=0;i<bodies.Count;i++)
        {
            Body a=bodies[i];
            foreach(int j in idx.Query(a.Bounds))
            {
                if(j<=i) continue;
                if(++work>2_000_000||clashes.Count>=10000) {Miss("COLLISION_CHECK_BUDGET");return;}
                if(Hit(a,bodies[j])) clashes.Add((a,bodies[j]));
            }
        }
    }
}
