namespace Cad2Vc;

internal sealed partial class Spatial
{
    void Promote()
    {
        if(plan.HasFatalLoss||plan.PlotReviewOnly||r.Issues.Any(i=>i.Severity=="RED"&&i.GroupId==null)) return;
        var bad=ConflictingPhysicalWalls();
        if(plan.HasFatalLoss) return;
        foreach(var issue in r.Issues.Where(i=>i.Severity=="RED"&&i.GroupId!=null)) bad.Add(issue.GroupId!);
        var obstacles=new Index<SolidRegion>(plan.Obstructions,s=>s.Bounds);
        var embedded=r.Columns.Where(c=>c.Embedded).Select(c=>c.Id).ToHashSet();
        // An embedded column is a real cutter in Assembly3d. Its fill is
        // not a second solid. Clearance must still pass on the cut bodies.
        bool BlockWall(Seg e)
        {
            var polygon=Assembly3dGeometry.Rect(e.A,e.B,e.Width);
            return obstacles.Query(Box.Around(polygon)).Any(s=>r.PaintOwner(s) is {} id ?
                !embedded.Contains(id)&&Assembly3dGeometry.Intersects(polygon,s.Polygon) : !r.FlushProfile(s,polygon));
        }
        HashSet<string> supported=[];
        foreach(var g in r.Groups)
        {
            if(g.Status==Result.Red||g.MemberCount==0) continue;
            if(g.Kind is "column_grid" ||
                g.Kind=="wall_partition" && !g.Evidence.Contains("assumed_width_and_height") ||
                g.Kind=="fence_ring"&&(g.Evidence.Contains("post_support")||g.Evidence.Contains("swing_gap")||
                    g.Evidence.Contains("safety_perimeter")&&(g.Evidence.Contains("dashed_perimeter")||g.Evidence.Contains("safety_anchor"))))
                supported.Add(g.Id);
        }
        foreach(var w in r.Walls)
            if(w.SourceKind is not ("medial_axis_double" or "wide_polyline" or "hatch_solid")||
                BlockWall(w.Edge)) bad.Add(w.GroupId);
        foreach(var c in r.Columns)
            if(obstacles.Query(ColumnMaterialBounds(c.Shape)).Any(s=>!r.OwnedByColumn(s,c.Id))) bad.Add(c.GroupId);
        foreach(var f in r.Fences)
            if(obstacles.Query(f.Edge.Box.Grow(150)).Any(s=>!plan.OwnPost(s,f.Edge))) bad.Add(f.GroupId);
        supported.ExceptWith(bad);
        const string verified="VERIFIED";
        var hosts=new HashSet<string>();
        for(int i=0;i<r.Groups.Count;i++) if(supported.Contains(r.Groups[i].Id))
            r.Groups[i]=r.Groups[i] with {Status=verified};
        for(int i=0;i<r.Walls.Count;i++) if(supported.Contains(r.Walls[i].GroupId))
        { r.Walls[i]=r.Walls[i] with {Status=verified}; hosts.Add(r.Walls[i].Id); }
        for(int i=0;i<r.Columns.Count;i++) if(supported.Contains(r.Columns[i].GroupId))
            r.Columns[i]=r.Columns[i] with {Status=verified};
        for(int i=0;i<r.Fences.Count;i++) if(supported.Contains(r.Fences[i].GroupId))
        { r.Fences[i]=r.Fences[i] with {Status=verified}; hosts.Add(r.Fences[i].Id); }
        for(int i=0;i<r.Openings.Count;i++)
        {
            var o=r.Openings[i];
            if(hosts.Contains(o.HostId)&&o.Peer!=null&&hosts.Contains(o.Peer)&&o.Width+1e-6>=MinOpening(o.Kind)
                &&o.Sources.Distinct().Count()>=2)
                r.Openings[i]=o with {Status=verified};
        }
    }

    static Box ColumnMaterialBounds(Section s)
    {
        // Broad phase must enclose corners of a rotated profile. A largest-
        // half-dimension radius does not enclose a 45-degree box.
        if(s.Shape=="circle") return Box.Of(s.Center,s.Center).Grow(s.Width/2+Assembly3dGeometry.Tol);
        var box=Box.Around(Assembly3dGeometry.BoxPoly(s.Center,V.Polar(s.Yaw*Math.PI/180),s.Width,s.Depth));
        if(s.Outline is {} outline) foreach(var p in outline) box=box.Add(p);
        return box.Grow(Assembly3dGeometry.Tol);
    }

    HashSet<string> ConflictingPhysicalWalls()
    {
        static V[] Rect(Seg e)
        {
            V n=e.U.Left*(e.Width*.5);
            return [e.A+n,e.B+n,e.B-n,e.A-n];
        }
        static bool Intersects(V[] a,V[] b)
        {
            foreach(var q in new[]{a,b})
            foreach(var axis in new[]{(q[1]-q[0]).Unit,(q[2]-q[1]).Unit})
            {
                double Project(V x)=>(x-a[0]).Dot(axis);
                if(Math.Min(a.Max(Project),b.Max(Project))-Math.Max(a.Min(Project),b.Min(Project))<=.05) return false;
            }
            return true;
        }
        HashSet<string> blocked=[];
        var wall=r.Walls.Select((w,i)=>(w,i,p:Rect(w.Edge))).ToArray();
        var ix=new Index<int>(Enumerable.Range(0,wall.Length),i=>Box.Around(wall[i].p));
        long work=0;
        foreach(var (w,i,p) in wall)
        foreach(var j in ix.Query(Box.Around(p)))
        {
            if(j<=i) continue;
            if(++work>1_000_000) {plan.Miss("PLACEMENT_COLLISION_BUDGET");return r.Groups.Select(g=>g.Id).ToHashSet();}
            var other=wall[j];
            if(!Intersects(p,other.p)||Assembly3dGeometry.Junction(w.Edge,other.w.Edge)) continue;
            if(blocked.Add(w.GroupId)) r.Warn("AMBIGUOUS_GEOMETRY",w.Edge.Mid,w.GroupId,detail:"PLANAR_WALL_OVERLAP");
            if(blocked.Add(other.w.GroupId)) r.Warn("AMBIGUOUS_GEOMETRY",other.w.Edge.Mid,other.w.GroupId,detail:"PLANAR_WALL_OVERLAP");
        }
        return blocked;
    }
}
