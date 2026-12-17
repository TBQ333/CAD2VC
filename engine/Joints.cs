namespace Cad2Vc;

internal sealed partial class Spatial
{
    void EmbeddedColumns()
    {
        var walls=new Index<Result.Wall>(r.Walls.Where(w=>w.SourceKind=="medial_axis_double"),w=>w.Edge.Box);
        // The grid path must not bypass embedding. Mark true oriented material
        // intersections only. Assembly3d still refuses uncertain cutters.
        var solids=new Index<Seg>(r.Walls.Select(w=>w.Edge),e=>e.Box.Grow(e.Width*.5));
        for(int i=0;i<r.Columns.Count;i++)
        {
            var c=r.Columns[i];
            var s=c.Shape;
            var axis=V.Polar(s.Yaw*Math.PI/180);
            var box=Assembly3dGeometry.BoxPoly(s.Center,axis,s.Width,s.Depth);
            foreach(var edge in solids.Query(Box.Around(box)))
            {
                var polygon=Assembly3dGeometry.Rect(edge.A,edge.B,edge.Width);
                bool hit=s.Shape=="circle"?Assembly3dGeometry.CircleIntersects(s.Center,s.Width*.5,polygon):
                    Assembly3dGeometry.Intersects(box,polygon);
                if(hit) {r.Columns[i]=c with {Embedded=true};break;}
            }
        }
        var occupied=r.Columns.Select(c=>c.Shape.Center).ToHashSet();
        var owned=r.Columns.SelectMany(c=>c.Shape.Id.Split('+')).ToHashSet(StringComparer.Ordinal);
        foreach(var section in plan.Sections)
        {
            if(section.Width is <200 or >1500 || section.Depth is <200 or >1500 || occupied.Contains(section.Center)) continue;
            if(section.Id.Split('+').Any(id=>owned.Contains(id)||competingSymbols.Contains(id)))continue;
            var v=V.Polar(section.Yaw*Math.PI/180);
            foreach(var w in walls.Query(Box.Of(section.Center,section.Center).Grow(30)))
            {
                var edge=w.Edge;
                if(edge.Dist(section.Center)>Math.Min(30,edge.Width*.1)) continue;
                double normal=section.Shape=="circle"?section.Width:
                    Math.Abs(v.Dot(edge.U))*section.Depth+Math.Abs(v.Cross(edge.U))*section.Width;
                if(normal<edge.Width+40 || normal>edge.Width+750) continue;
                double along=(section.Center-edge.A).Dot(edge.U);
                if(Math.Min(along,edge.Length-along)<Math.Max(section.Width,section.Depth)/2) continue;
                if(section.Shape=="rect"&&Math.Min(Math.Abs(v.Cross(edge.U)),Math.Abs(v.Dot(edge.U)))>.03) continue;
                string id=r.GroupId;
                r.Columns.Add(new($"C{r.Columns.Count+1}",id,section,Embedded:true));
                r.Groups.Add(new(id,"column_grid","墙内闭合柱截面",1,["section_crosses_both_faces",w.Id],section.Center));
                occupied.Add(section.Center);
                break;
            }
        }
    }

    // A perpendicular L corner has one continuous cap and one stopped wall.
    // Extend the host by the other wall's half-width, trim the guest flush.
    // Reject rather than shrink short pieces through their opposite end.
    void ResolveRightAngles()
    {
        var ends=new Dictionary<V,List<int>>();
        for(int i=0;i<r.Walls.Count;i++)
        {
            var w=r.Walls[i];
            if(!w.SourceKind.StartsWith("single")) continue;
            foreach(var p in new[]{w.Edge.A,w.Edge.B})
            {
                if(!ends.TryGetValue(p,out var list)) ends[p]=list=[];
                list.Add(i);
            }
        }
        foreach(var (p,list) in ends)
        {
            if(list.Count!=2) continue;
            int a=list[0], b=list[1];
            var t=r.Walls[a].Edge; var s=r.Walls[b].Edge;
            if(Math.Abs(t.U.Dot(s.U))>1e-7) continue;
            if(Math.Abs(t.U.X)<Math.Abs(s.U.X)) { (a,b)=(b,a); (t,s)=(s,t); }
            if(s.Length<=t.Width)
            {
                foreach(var group in list.Select(i=>r.Walls[i].GroupId).Distinct())
                    r.Warn("AMBIGUOUS_GEOMETRY",p,group,detail:"SHORT_JOINT");
                continue;
            }
            Seg Cap(Seg e,double delta)=>e.A==p? e with {A=e.A-e.U*delta}:e with {B=e.B+e.U*delta};
            r.Walls[a]=r.Walls[a] with { Edge=Cap(t,s.Width/2) };
            r.Walls[b]=r.Walls[b] with { Edge=Cap(s,-t.Width/2) };
        }
    }
}
