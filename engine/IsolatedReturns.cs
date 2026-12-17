namespace Cad2Vc;

internal sealed partial class Plan
{
    // Preserve authored continuity through later planar splitting. Only
    // open, orthogonal chains can provide this independent evidence.
    public readonly Dictionary<string,Seg[]> ReturnPaths=new(StringComparer.Ordinal);
    public void KeepPath(int start)
    {
        int n=Edges.Count-start;
        if(n is <3 or >32||ReturnPaths.Count+n>65536)return;
        for(int i=start;i<Edges.Count;i++)
        {
            if(Edges[i].Length<500||Edges[i].Width!=0||i>start&&
               (Edges[i].A.Distance(Edges[i-1].B)>.02||Math.Abs(Edges[i].U.Dot(Edges[i-1].U))>1e-7))return;
        }
        if(Edges[start].A.Distance(Edges[^1].B)<.02)return;
        var chain=Edges.GetRange(start,n).ToArray();
        foreach(var e in chain)ReturnPaths.TryAdd(e.Id,chain);
    }
}

internal sealed partial class Spatial
{
    readonly List<Result.Wall[]> standaloneReturns=[];

    // Resolve a partial pair of distinct, explicitly authored paths as a
    // unit. Both ends must be flush and *every* corner must have the same
    // signed offset. A nearby datum cannot change just one side to a new
    // thickness. Because an isolated return may also be a kerb or a pit,
    // send it to confirmation as a unit, never infer an invisible lid.
    void SeparateReturns(Dictionary<string,List<Result.Wall>> groups,Index<Box> unsafeAreas,Index<Face> forbidden)
    {
        if(plan.ReturnPaths.Count==0||rawRailSite==null)return;
        var all=groups.Values.SelectMany(g=>g).ToArray();
        var site=new Index<Result.Wall>(all,w=>w.Edge.Box.Grow(w.Edge.Width*.5+.05));
        var live=rawRailStrokes.Select(e=>e.Id).ToHashSet();
        var ink=new Index<SolidRegion>(plan.Obstructions,s=>s.Bounds);
        var equipment=new Index<Box>(plan.Devices,b=>b);
        var columns=new Index<Section>(r.Columns.Select(c=>c.Shape),ColumnMaterialBounds);
        var retired=new HashSet<Result.Wall>();
        var seen=new HashSet<(string,string)>();
        int visits=0;
        foreach(var candidate in all)
        {
            if(candidate.SourceKind!="medial_axis_double"||retired.Contains(candidate)||candidate.Sources.Length<2||
               !plan.ReturnPaths.TryGetValue(candidate.Sources[0],out var a)||
               !plan.ReturnPaths.TryGetValue(candidate.Sources[1],out var b)||a==b||a.Length!=b.Length||
               !SameDiscipline(a[0].Id,b[0].Id)||!seen.Add((a[0].Id,b[0].Id)))continue;
            if(a.Concat(b).Any(e=>!live.Contains(e.Id)||muted.Contains(e.Id)||fenceSource.Contains(e.Id)||
                leafStrokes.Contains(e.Id)||markings.Contains(e.Id)||plan.SymbolStrokes.Contains(e.Id)||
                plan.Dashed.Contains(e.Id)||ambiguousIds.Contains(e.Id)||
                quarantined.Count>0&&unsafeAreas.Query(e.Box).Any()))continue;
            if(a[0].A.Distance(b[0].A)>a[0].A.Distance(b[^1].B))
                b=b.Reverse().Select(e=>e with {A=e.B,B=e.A}).ToArray();
            double depth=(b[0].A-a[0].A).Dot(a[0].U.Left);
            if(Math.Abs(Math.Abs(depth)-candidate.Edge.Width)>.02||
               Math.Abs((b[0].A-a[0].A).Dot(a[0].U))>.02||
               Math.Abs((b[^1].B-a[^1].B).Dot(a[^1].U))>.02)continue;
            List<Result.Wall> proposed=[];
            var anchors=new HashSet<Result.Wall>();
            var polyline=new List<V[]>();
            for(int i=0;i<a.Length;i++)
            {
                var p=a[i];var q=b[i];
                if(p.U.Dot(q.U)<.9999999||Math.Abs((q.A-p.A).Dot(p.U.Left)-depth)>.02||
                    Math.Abs((q.B-p.B).Dot(p.U.Left)-depth)>.02||Ridge(p,q) is not {} pair)break;
                // Use the actual mitre centre for each bend. The normal
                // join and difference operators assign the corner once.
                var s=pair.Axis with {A=(p.A+q.A)*.5,B=(p.B+q.B)*.5};
                var poly=Assembly3dGeometry.Rect(i==0?s.A:s.A-s.U*(s.Width*.5),
                    i==a.Length-1?s.B:s.B+s.U*(s.Width*.5),s.Width);
                var box=Box.Around(poly).Grow(.02);
                var nearby=site.Query(box).Take(129).ToArray();
                if((visits+=nearby.Length+1)>100000)break;
                if(nearby.Length>128||BlocksPassage(s)||CoversSwing(s)||
                   columns.Query(box).Any()||ink.Query(box).Any()||equipment.Query(box).Any()||
                   forbidden.Query(box).Any(f=>f.Inside(s.Mid))||words.Query(box).Any(l=>l.Transport||l.Mark||l.Opening!=null)||
                   r.DoorMotion!=null&&r.DoorMotion.Query(box).Any(m=>m.Sectors.Any(l=>l.Penetrates(poly)))||
                   polyline.Take(Math.Max(0,i-1)).Any(prior=>Assembly3dGeometry.Intersects(prior,poly)))break;
                var same=nearby.Where(w=>SameSupport(w.Edge,pair.Axis)&&SameSupport(pair.Axis,w.Edge)).ToArray();
                if(same.Length>1)break;
                foreach(var w in same)anchors.Add(w);
                var sources=new[]{p.Id,q.Id}.Concat(same.SelectMany(w=>w.Sources)).Distinct().Take(257).ToArray();
                if(sources.Length>256)break;
                proposed.Add(new("","",s,"medial_axis_double",sources));
                polyline.Add(poly);
            }
            if(visits>100000){plan.Info("RETURN_PATH_LIMIT");break;}
            if(proposed.Count!=a.Length||anchors.Count<2||anchors.Count==a.Length)continue;
            if(polyline.Any(poly=>site.Query(Box.Around(poly).Grow(.05)).Any(w=>!anchors.Contains(w))))continue;
            retired.UnionWith(anchors);
            foreach(var p in proposed)structural.UnionWith(p.Sources);
            if(plan.Review)standaloneReturns.Add(proposed.ToArray());
            plan.Info("ISOLATED_DOUBLE_RETURN");
        }
        if(retired.Count!=0)foreach(var g in groups.Values)g.RemoveAll(retired.Contains);
    }

    void OfferReturns()
    {
        foreach(var chain in standaloneReturns)
        {
            if(r.Groups.Count>=8192||r.Walls.Count+chain.Length>50000)return;
            string id=r.GroupId;
            foreach(var t in chain)r.Walls.Add(t with {Id=$"W{r.Walls.Count+1}",GroupId=id});
            r.Groups.Add(new(id,"wall_partition","独立双线折墙（需确认用途）",chain.Length,
                ["medial_axis_double","measured_common_support","height_unconfirmed","isolated_return"],chain[0].Edge.Mid));
        }
    }
}
