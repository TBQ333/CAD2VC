namespace Cad2Vc;

internal sealed partial class Result
{
    internal sealed record JambSpan(Seg Span,ReservedSwing Sweep,string[] Sources);
    internal readonly List<JambSpan> MeasuredJambs=[];
    internal readonly Dictionary<string,double> ColumnJambDepth=[];
}

internal sealed partial class Assembly3d
{
    // A wall-to-column opening needs two complete faces that survived all
    // cuts and local holds. Do not extend an axis to create a bearing.
    static bool SupportsJamb(Body b,V at,V away,double depth,double top)
    {
        const double tol=Assembly3dGeometry.Tol;
        if(b.ZMin>tol||b.ZMax<top-tol||b.Polygon is not {} p||
           p.Any(x=>(x-at).Dot(away)<-tol))return false;
        for(int i=0;i<p.Length;i++)
        {
            V a=p[i]-at,c=p[(i+1)%p.Length]-at;
            if(Math.Max(Math.Abs(a.Dot(away)),Math.Abs(c.Dot(away)))>tol)continue;
            double u=a.Dot(away.Left),v=c.Dot(away.Left);
            if(Math.Min(u,v)<=-depth*.5+tol&&Math.Max(u,v)>=depth*.5-tol)return true;
        }
        return false;
    }

    // Incremental check after the base plan's clearance certificates.
    // A declined lintel can never revoke a safe grid or a remote wall.
    // Every accepted threshold and overhead prism enters the same volume
    // and void lists that reserve space for all subsequent equipment.
    void ColumnSupportedDoors()
    {
        const double tol=Assembly3dGeometry.Tol;
        if(!r.Source.Review||r.MeasuredJambs.Count==0||partial||r.StructuralPlanClear.Count==0)return;
        var columns=r.Columns.Where(c=>c.Status=="VERIFIED"&&c.Shape.Shape=="rect"&&r.StructuralPlanClear.Contains(c.Id))
            .ToDictionary(c=>c.Id);
        if(columns.Count==0)return;
        var walls=r.Walls.Where(w=>w.Status=="VERIFIED"&&r.StructuralPlanClear.Contains(w.Id)).ToDictionary(w=>w.Id);
        var material=new Index<Body>(bodies.Concat(voids.Select(v=>v.Hole)),b=>b.Bounds);
        var obstructions=new Index<SolidRegion>(r.Source.Obstructions,s=>s.Bounds);
        var ids=r.Openings.Select(o=>o.Id).ToHashSet(StringComparer.Ordinal);
        int number=ids.Count,visits=0;
        List<Body> added=[];
        double height=r.Source.Dimensions.Door;
        foreach(var j in r.MeasuredJambs)
        {
            if(added.Count>=2048||bodies.Count>=Cap||voids.Count>=Cap||visits>1_000_000)
            {r.Source.Info("JAMB_CHECK_BUDGET");break;}
            var span=j.Span;
            if(span.Length<800-1e-6||span.Width<80-tol||span.Width>550+tol||
                j.Sources.Distinct().Take(3).Count()!=3||j.Sweep.Sectors.Length==0)continue;
            var items=material.Query(j.Sweep.Bounds.Grow(tol)).Take(1025).ToArray();
            visits+=items.Length+added.Count;
            if(items.Length>1024||visits>1_000_000)continue;
            var footprint=j.Sweep.Threshold;
            var envelope=Shape("","tested", "VERIFIED",0,WallTop,footprint);
            if(items.Any(b=>Hit(b,envelope))||added.Any(b=>Hit(b,envelope)))continue;
            bool Blocks(Body b)
            {
                if(b.ZMin>=height-tol||b.ZMax<=tol||b.Role=="aperture_void")return false;
                return b.Polygon is {} poly?j.Sweep.Sectors.Any(s=>s.Penetrates(poly)):
                    b.Cylinder is {} c&&j.Sweep.Sectors.Any(s=>s.Penetrates(c.Center,c.Radius));
            }
            if(items.Any(Blocks))continue;
            var raw=obstructions.Query(j.Sweep.Bounds.Grow(tol)).Take(513).ToArray();
            if(raw.Length>512||raw.Any(b=>Assembly3dGeometry.Intersects(footprint,b.Polygon)||
                j.Sweep.Sectors.Any(s=>s.Penetrates(b.Polygon))))continue;
            string? Contact(V at,V away)
            {
                var supports=items.Where(b=>b.Status=="VERIFIED"&&
                    (b.Role=="wall_body"&&walls.ContainsKey(b.OwnerId)||b.Role=="column"&&columns.ContainsKey(b.OwnerId))&&
                    SupportsJamb(b,at,away,span.Width,WallTop)).Select(b=>b.OwnerId).Distinct().Take(2).ToArray();
                return supports.Length==1?supports[0]:null;
            }
            if(Contact(span.A,span.U*(-1)) is not {} start||Contact(span.B,span.U) is not {} end)continue;
            bool flip=columns.ContainsKey(start);
            if(!walls.TryGetValue(flip?end:start,out var host)||!columns.TryGetValue(flip?start:end,out var peer))continue;
            string[] sources=host.Sources.Concat(peer.Shape.Id.Split('+')).Concat(j.Sources).Distinct().Take(257).ToArray();
            if(sources.Length>256)continue;
            string id;
            do id=$"O{++number}";while(!ids.Add(id));
            if(height<WallTop&&!TryAdd(Shape(id,"lintel","VERIFIED",height,WallTop,footprint)))return;
            r.Openings.Add(new(id,host.Id,"swing_door",span.Mid,span.Length,sources,"VERIFIED",
                Gross:span.Length,Axis:flip?span.U*(-1):span.U,Peer:peer.Id));
            var hole=Shape(id,"aperture_void","VERIFIED",0,height,footprint) with {Id=$"V{voids.Count+1}"};
            voids.Add((hole,host.Id,peer.Id,"swing_door"));
            r.ColumnJambDepth[id]=span.Width;
            added.Add(envelope);
            r.Source.Info("MEASURED_COLUMN_JAMB");
            for(int i=0;i<r.Issues.Count;i++)
            {
                var issue=r.Issues[i];
                if(issue.Detail=="APERTURE_HOST_SUBSUMED_BY_COLUMN"&&issue.Position.Distance(span.Mid)<=tol)
                    r.Issues[i]=issue with {Severity="INFO",Detail="APERTURE_REBOUND_TO_COLUMN"};
            }
        }
    }
}
