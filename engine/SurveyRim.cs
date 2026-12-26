namespace Cad2Vc;

internal sealed partial class Spatial
{
    // A ridge ends at the shorter skin. Two perpendicular ridges can
    // therefore leave the whole corner empty. Require the two outer
    // strokes to actually reach the far vertex, and the two inner ones to
    // meet at the near vertex. Never snap free ends across an opening.
    sealed record RimEnd(int Index,V Point,V Out,Seg Outer,Seg Inner,double Width);
    void SurveyRim()
    {
        if(!plan.Review||plan.HasFatalLoss)return;
        var ids=r.Groups.Where(g=>g.Evidence.Contains("offset_outline")&&!g.Evidence.Contains("concentric_bend"))
            .Select(g=>g.Id).ToHashSet();
        if(ids.Count is <2 or >4096)return;
        const double tol=.05;
        var lookup=plan.Edges.ToLookup(e=>e.Id);
        var tips=new List<RimEnd>();
        for(int i=0;i<r.Walls.Count;i++)
        {
            var w=r.Walls[i];var s=w.Edge;
            if(!ids.Contains(w.GroupId)||w.Sources.Length<2||s.Width is <80 or >550)continue;
            var skins=w.Sources.Take(2).SelectMany(id=>lookup[id].Take(2)).ToArray();
            if(skins.Length!=2||!SameDiscipline(skins[0].Id,skins[1].Id)||
                skins.Any(e=>Math.Abs(e.U.Cross(s.U))>.00001||ambiguousIds.Contains(e.Id)||
                    Math.Abs(s.U.Cross(e.Mid-s.Mid))>s.Width*.5+tol))continue;
            void Tip(V p,V u)
            {
                double Reach(Seg e)=>Math.Max((e.A-p).Dot(u),(e.B-p).Dot(u));
                var a=skins[0];var b=skins[1];
                if(Reach(a)<Reach(b))(a,b)=(b,a);
                if(Math.Abs(Reach(b))>tol||Reach(a)<s.Width-tol||
                   Math.Abs(Math.Abs((a.Mid-b.Mid).Cross(u))-s.Width)>tol)return;
                tips.Add(new(i,p,u,a,b,s.Width));
            }
            Tip(s.A,s.U*(-1));Tip(s.B,s.U);
        }
        var ends=new Index<RimEnd>(tips,t=>Box.Of(t.Point,t.Point));
        var all=new Index<int>(Enumerable.Range(0,r.Walls.Count),i=>r.Walls[i].Edge.Box.Grow(r.Walls[i].Edge.Width*.5+.1));
        var solids=new Index<SolidRegion>(plan.Obstructions,x=>x.Bounds);
        var cols=new Index<Section>(r.Columns.Select(c=>c.Shape),ColumnMaterialBounds);
        var rails=new Index<Seg>(r.Fences.Select(f=>f.Edge),s=>s.Box.Grow(150));
        var equipment=new Index<Box>(plan.Devices,d=>d);
        var areas=new Index<Face>(rooms.Where(q=>q.kind=="forbidden").Select(q=>q.face),f=>f.Bounds);
        var ink=new Index<Seg>(plan.Edges,e=>e.Box);
        var reserved=new List<V[]>();
        int work=0;
        bool Free(Seg s,int i,int j)
        {
            var poly=Outline(s);
            var box=Box.Around(poly).Grow(tol);
            if(BlocksPassage(s)||CoversSwing(s)||solids.Query(box).Any()||cols.Query(box).Any()||
                rails.Query(box).Any()||equipment.Query(box).Any()||areas.Query(box).Any(f=>f.Inside(s.Mid))||
                words.Query(box.Grow(s.Width)).Any(l=>l.Mark||l.Transport||l.Safety||l.Opening!=null)||
                r.DoorMotion!=null&&r.DoorMotion.Query(box).Any(m=>m.Sectors.Any(t=>t.Penetrates(poly))))return false;
            if(passageSite!=null&&passageSite.Query(box.Grow(Approach)).Any(g=>Parallel(g.Span,s.U)&&
                Math.Abs((g.Span.Mid-s.A).Cross(s.U))<=Approach&&Along(s,g.Span,out _,out _)>.02))return false;
            foreach(int k in all.Query(box))
            {
                if(++work>400000)return false;
                if(k!=i&&k!=j&&Assembly3dGeometry.Intersects(poly,Outline(r.Walls[k].Edge)))return false;
            }
            foreach(var q in reserved)
            {
                if(++work>400000||Assembly3dGeometry.Intersects(poly,q))return false;
            }
            reserved.Add(poly);
            return true;
        }
        foreach(var a in tips)
        {
            if(work>400000){plan.Info("RIM_SEARCH_LIMIT");return;}
            double d=a.Width,h=d*.5;
            var matches=ends.Query(Box.Of(a.Point,a.Point).Grow(d)).Take(65).ToArray();
            if(matches.Length>64)continue;
            foreach(var b in matches)
            {
                if(a.Index>=b.Index||Math.Abs(b.Width-d)>tol||Math.Abs(a.Out.Dot(b.Out))>.00001||
                   !SameDiscipline(a.Inner.Id,b.Inner.Id))continue;
                V center=a.Point+a.Out*h;
                if(center.Distance(b.Point+b.Out*h)>tol)continue;
                V near=center-(a.Out+b.Out)*h,far=center+(a.Out+b.Out)*h;
                if(a.Outer.Dist(far)>tol||b.Outer.Dist(far)>tol||a.Inner.Dist(near)>tol||b.Inner.Dist(near)>tol)continue;
                var t=r.Walls[a.Index].Edge.Length>=r.Walls[b.Index].Edge.Length?a:b;
                var w=r.Walls[t.Index];
                var end=t.Point+t.Out*d;
                var patch=new Seg(t.Point,end,w.Edge.Id,d);
                if(!Free(patch,a.Index,b.Index))continue;
                var edge=w.Edge.A.Distance(t.Point)<tol?w.Edge with {A=end}:w.Edge with {B=end};
                r.Walls[t.Index]=w with {Edge=edge,Sources=w.Sources.Concat([a.Outer.Id,b.Outer.Id]).Distinct().ToArray()};
                plan.Info("MEASURED_RIM_CORNER");
            }
        }
        // A recessed perimeter may have two short returns and no accepted
        // transverse wall because the inner face has another parallel line.
        // Both original cross-strokes must terminate at the matching returns.
        var freeEnds=new List<(int i,V p,V u,double d,string id)>();
        foreach(var i in Enumerable.Range(0,r.Walls.Count))
        {
            var w=r.Walls[i];var s=w.Edge;
            if(!ids.Contains(w.GroupId)||w.Sources.Length<2)continue;
            freeEnds.Add((i,s.A,s.U*(-1),s.Width,w.Sources[0]));
            freeEnds.Add((i,s.B,s.U,s.Width,w.Sources[0]));
        }
        foreach(var e in freeEnds)
        {
            if(work>400000||r.Walls.Count>=50000||r.Groups.Count>=8192)return;
            var hits=ink.Query(Box.Of(e.p,e.p).Grow(e.d*1.6)).Take(257).ToArray();
            if(hits.Length>256)continue;
            foreach(var f in freeEnds)
            {
                if(++work>400000)return;
                if(f.i<=e.i||Math.Abs(f.d-e.d)>tol||e.u.Distance(f.u)>.00001||
                    Math.Abs((f.p-e.p).Dot(e.u))>tol||!SameDiscipline(e.id,f.id))continue;
                double h=e.d*.5,length=e.p.Distance(f.p);
                if(length<3*e.d||length>20*e.d)continue;
                V along=(f.p-e.p).Unit;
                Seg? Exact(V x,V y)
                {
                    Seg? match=null;
                    foreach(var q in hits)
                    {
                        if(++work>400000)return null;
                        if(q.Width!=0||ambiguousIds.Contains(q.Id)||fenceSource.Contains(q.Id)||muted.Contains(q.Id)||
                            leafStrokes.Contains(q.Id)||plan.SymbolStrokes.Contains(q.Id)||!SameDiscipline(q.Id,e.id))continue;
                        if(Math.Min(q.A.Distance(x)+q.B.Distance(y),q.B.Distance(x)+q.A.Distance(y))>tol)continue;
                        if(match!=null)return null;
                        match=q;
                    }
                    return match;
                }
                V x=e.p-along*h,y=f.p+along*h;
                if(Exact(x+e.u*e.d,y+e.u*e.d) is not {} outer||Exact(e.p+along*h,f.p-along*h) is not {} inner||
                    !plan.Dashed.Contains(outer.Id)||plan.Dashed.Contains(inner.Id))continue;
                bool Extends(int i,V at)=>r.Walls[i].Sources.Take(2).Any(id=>lookup[id].Any(t=>t.Dist(at)<tol));
                if(!Extends(e.i,x+e.u*e.d)||!Extends(f.i,y+e.u*e.d))continue;
                var s=new Seg(x+e.u*h,y+e.u*h,outer.Id+"+"+inner.Id,e.d);
                if(!Free(s,e.i,f.i))continue;
                string id=r.GroupId;
                r.Walls.Add(new($"W{r.Walls.Count+1}",id,s,"medial_axis_double",[inner.Id,outer.Id]));
                r.Groups.Add(new(id,"wall_partition","实测外侧折返（须确认）",1,
                    ["medial_axis_double","measured_common_support","height_unconfirmed","offset_outline","projected_portal_clear"],s.Mid));
                plan.Info("MEASURED_RIM_RETURN");
            }
        }
    }
}
