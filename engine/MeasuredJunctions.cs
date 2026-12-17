namespace Cad2Vc;

internal sealed partial class Spatial
{
    // A ridge only exists over the common interval of its two source faces.
    // At an inside corner this leaves a rectangular cell outside BOTH ridges.
    // Account for all four sides before giving that cell to one incident wall.
    readonly record struct WallTip(int Index,bool First,V Point,V Out,double Width);

    // Merge collinear source intervals, including two faces that stop
    // at the centre of a tee. A real closing line between a wall end
    // and the proposed cell is a reason to leave that wall untouched.
    static bool Covered(IEnumerable<Seg> strokes,V mid,V axis,double length)
    {
        const double tol=Assembly3dGeometry.Tol;
        double start=-length*.5,end=length*.5;
        List<(double low,double high)> spans=[];
        foreach(var e in strokes)
        {
            if(Math.Abs((e.A-mid).Cross(axis))>tol||Math.Abs((e.B-mid).Cross(axis))>tol)continue;
            double a=(e.A-mid).Dot(axis),b=(e.B-mid).Dot(axis);
            spans.Add((Math.Min(a,b),Math.Max(a,b)));
        }
        spans.Sort();
        foreach(var (low,high) in spans)
        {
            if(low>start+tol)break;
            start=Math.Max(start,high);
            if(start>=end-tol)return true;
        }
        return false;
    }

    void CloseMeasuredJunctions()
    {
        const double tol=Assembly3dGeometry.Tol;
        var input=r.Walls.ToArray();
        string Style(Result.Wall w)=>shortJambStyle.GetValueOrDefault(w.Edge.Id,w.Sources[0]);
        List<WallTip> tips=[];
        for(int i=0;i<input.Length;i++)
        {
            var w=input[i]; var e=w.Edge;
            // The first two sources are the fitted pair. Consolidation
            // appends aliases from duplicated or shorter supports.
            if(w.Status!="VERIFIED"||w.SourceKind!="medial_axis_double"||w.Sources.Length<2||
               e.Width>550.0001||!shortJambStyle.ContainsKey(e.Id)&&!SameDiscipline(w.Sources[0],w.Sources[1]))continue;
            tips.Add(new(i,true,e.A,e.U*(-1),e.Width));
            tips.Add(new(i,false,e.B,e.U,e.Width));
        }
        if(tips.Count<2)return;
        var ends=new Index<WallTip>(tips,t=>Box.Of(t.Point,t.Point));
        // Bounds include the largest possible new cap at either end. The
        // exact check below reads the wall as extended by earlier cells.
        var walls=new Index<int>(Enumerable.Range(0,input.Length),i=>input[i].Edge.Box.Grow(551+input[i].Edge.Width*.5));
        var forbidden=new Index<Face>(rooms.Where(x=>x.kind=="forbidden").Select(x=>x.face),f=>f.Bounds);
        var obstacles=new Index<SolidRegion>(plan.Obstructions,b=>b.Bounds);
        var columns=new Index<Section>(r.Columns.Select(c=>c.Shape),ColumnMaterialBounds);
        var devices=new Index<Box>(islands,b=>b);
        var actual=plan.Devices.ToHashSet();
        // Reuse the immutable raw support tree from Walls. An isolated
        // junction test can also be run before the full topology pass.
        var raw=rawRailSite==null?plan.Edges.ToArray():rawRailStrokes;
        var lines=rawRailSite??new Index<int>(Enumerable.Range(0,raw.Length),i=>raw[i].Box);
        var hostWidths=input.ToDictionary(w=>w.Id,w=>w.Edge.Width);
        var openings=new Index<Result.Opening>(r.Openings,o=>Box.Of(o.Center,o.Center).Grow(Math.Max(o.Gross,o.Width)*.5+551));
        var fences=new Index<Seg>(r.Fences.Select(f=>f.Edge),s=>s.Box.Grow(150));
        var done=new HashSet<WallTip>();
        var capped=new HashSet<string>(StringComparer.Ordinal);
        int visits=0;
        bool Obstructed(V[] poly,Box box,bool supported)
        {
            bool Hit(V[] other)=>Assembly3dGeometry.Intersects(poly,other);
            foreach(var i in walls.Query(box))
            {
                var s=r.Walls[i].Edge;
                if(Hit(Assembly3dGeometry.Rect(s.A,s.B,s.Width)))return true;
            }
            if(forbidden.Query(box).Any(f=>f.Inside(box.Mid)))return true;
            if(columns.Query(box).Any(c=>c.Shape=="circle"?Assembly3dGeometry.CircleIntersects(c.Center,c.Width*.5,poly):
                Hit(Assembly3dGeometry.BoxPoly(c.Center,V.Polar(c.Yaw*Math.PI/180),c.Width,c.Depth)))||obstacles.Query(box).Any(b=>Hit(b.Polygon))||
               words.Query(box).Any(t=>t.Transport||t.Mark||t.Opening!=null)||
               fences.Query(box).Any(s=>Hit(Assembly3dGeometry.Rect(s.A-s.U*100,s.B+s.U*100,200))))return true;
            if(r.DoorMotion!=null&&r.DoorMotion.Query(box).Any(m=>
                Hit(m.Threshold)||m.Sectors.Any(leaf=>leaf.Penetrates(poly))))return true;
            foreach(var o in openings.Query(box))
                if(o.Axis.Length<.99||Hit(Assembly3dGeometry.BoxPoly(o.Center,o.Axis,Math.Max(o.Width,o.Gross),hostWidths.GetValueOrDefault(o.HostId,550))))return true;
            if(passageSite!=null&&passageSite.Query(box).Any(g=>Hit(Outline(g.Span))))return true;
            foreach(var b in devices.Query(box))
                if((!supported||actual.Contains(b))&&(!islandHull.TryGetValue(b,out var h)||h.Length<3||Hit(h)))return true;
            return false;
        }

        // A third branch can have two measured faces but no releasable
        // wall body (e.g. an ambiguous room edge). Only use a through pair
        // as boundary evidence. Never release or lengthen that branch.
        static bool Continues(Seg[] lines,V mid,V inward,double w)
        {
            bool Rail(int sign)
            {
                V start=mid+inward.Left*(w*.5*sign);
                return lines.Any(s=>Math.Abs(s.U.Cross(inward))<1e-7&&s.Dist(start)<=tol&&
                    Math.Min((s.A-start).Dot(inward),(s.B-start).Dot(inward))<=-Math.Max(300,w*1.5));
            }
            return Rail(-1)&&Rail(1);
        }

        void TryClose(WallTip a,WallTip b,V center)
        {
            string discipline=Style(input[a.Index]);
            if(!SameDiscipline(discipline,Style(input[b.Index])))return;
            var poly=Assembly3dGeometry.BoxPoly(center,a.Out,b.Width,a.Width);
            var box=Box.Around(poly).Grow(tol);
            bool learned=facadeModes.ContainsKey(new(Scope(discipline),(int)Math.Round(a.Width)))&&
                facadeModes.ContainsKey(new(Scope(discipline),(int)Math.Round(b.Width)));
            if(Obstructed(poly,box,learned))return;
            var local=lines.Query(box).Take(257).ToArray();
            if(local.Length>256)return;
            var strokes=local.Select(i=>raw[i]).Where(s=>s.Width==0&&(!muted.Contains(s.Id)||learned&&textureStrokes.Contains(s.Id))&&
                !leafStrokes.Contains(s.Id)&&!fenceSource.Contains(s.Id)&&!plan.SymbolStrokes.Contains(s.Id)).ToArray();
            var same=strokes.Where(s=>SameDiscipline(discipline,s.Id)).ToArray();
            var nearby=ends.Query(box).Take(33).ToArray();
            if(nearby.Length>32)return;
            List<WallTip> attached=[],full=[];
            V? continuation=null;
            foreach(var (u,w,d) in new[]{(a.Out,a.Width,b.Width),(a.Out*(-1),a.Width,b.Width),
                                         (b.Out,b.Width,a.Width),(b.Out*(-1),b.Width,a.Width)})
            {
                V mid=center-u*(d*.5);
                var hits=nearby.Where(t=>Math.Abs((t.Point-mid).Dot(u))<=tol&&
                    Math.Abs((t.Point-mid).Dot(u.Left))+t.Width*.5<=w*.5+tol&&
                    t.Out.Dot(u)>0&&Math.Abs(t.Out.Cross(u))<1e-7).ToArray();
                if(hits.Length>1)return;
                if(hits.Length==0)
                {
                    if(Covered(same,mid,u.Left,w))continue;
                    if(continuation!=null||!Continues(same,mid,u,w))return;
                    continuation=u;
                    continue;
                }
                var hit=hits[0];
                if(done.Contains(hit)||!SameDiscipline(discipline,Style(input[hit.Index]))||
                   Covered(strokes,hit.Point,u.Left,hit.Width))return;
                if(Math.Abs(hit.Width-w)<=tol)full.Add(hit);
                else
                {
                    // A narrower return can cover part of one side only
                    // when measured shoulders account for the entire rest.
                    V off=u.Left*(hit.Width*.5);
                    var returnSide=new Seg(hit.Point-off,hit.Point+off,"");
                    if(!Covered(same.Append(returnSide),mid,u.Left,w))return;
                }
                attached.Add(hit);
            }
            if(!full.Contains(a)||!full.Contains(b))return;
            if(continuation is {} through&&(attached.Count!=2||!full.Any(t=>t.Out.Dot(through)<-.9999999)))return;
            // A through wall has priority at a tee. Directional tie-break
            // uses a signed angle in the local frame, never world X/Y.
            var host=full.OrderByDescending(t=>attached.Any(s=>s.Out.Dot(t.Out)<-.9999999)||
                    continuation is {} c&&t.Out.Dot(c)<-.9999999)
                .ThenByDescending(t=>Math.Round(input[t.Index].Edge.Length,4))
                .ThenByDescending(t=>attached.Sum(s=>Math.Round(t.Out.Cross(s.Out)))).First();
            double extend=Math.Abs(host.Out.Dot(a.Out))>.5?b.Width:a.Width;
            var w0=r.Walls[host.Index]; var e=w0.Edge;
            V end=host.Point+host.Out*extend;
            r.Walls[host.Index]=w0 with {Edge=host.First?e with {A=end}:e with {B=end}};
            done.UnionWith(attached);
            capped.Add(w0.GroupId);
            plan.Info((attached.Count+(continuation==null?0:1)) switch{2=>"MEASURED_L_CAP",3=>"MEASURED_T_CAP",_=>"MEASURED_CROSS_CAP"});
        }
        foreach(var a in tips)
        {
            if(done.Contains(a))continue;
            foreach(var b in ends.Query(Box.Of(a.Point,a.Point).Grow(551)))
            {
                if(++visits>1_000_000)break;
                if(b.Index<=a.Index||done.Contains(b)||Math.Abs(a.Out.Dot(b.Out))>1e-7)continue;
                V center=a.Point+a.Out*(b.Width*.5);
                if(center.Distance(b.Point+b.Out*(a.Width*.5))>tol)continue;
                TryClose(a,b,center);
                if(done.Contains(a))break;
            }
            if(visits>1_000_000){plan.Info("MEASURED_JUNCTION_BUDGET");break;}
        }
        // Two tees separated by a very short web may have no independent
        // ridge between them. Test the entire junction rectangle instead
        // of inventing a segment from an unpaired half of the drawing.
        void Cluster(WallTip tip)
        {
            const double reach=550;
            var w=input[tip.Index];
            string style=Style(w);
            if(!facadeModes.ContainsKey(new(Scope(style),(int)Math.Round(tip.Width))))return;
            var p=tip.Point;var u=tip.Out;var n=u.Left;double half=tip.Width*.5;
            var nearby=ends.Query(Box.Of(p,p+u*reach).Grow(half+tol)).Take(65).ToArray();
            if(nearby.Length is <3 or >64)return;
            bool Branch(WallTip t)
            {
                if(done.Contains(t)||t.Index==tip.Index||Math.Abs(t.Out.Dot(u))>.000001||
                    !SameDiscipline(style,Style(input[t.Index])))return false;
                double x=(t.Point-p).Dot(u);
                return x>=t.Width*.5-tol&&x+t.Width*.5<=reach+tol&&
                    Math.Abs((t.Point-p).Dot(t.Out)+half)<tol;
            }
            var arms=nearby.Where(Branch).ToArray();
            if(arms.Length<2)return;
            double length=arms.Max(t=>(t.Point-p).Dot(u)+t.Width*.5);
            if(length>3.5*tip.Width||length<=arms.Max(t=>t.Width)+tol)return;
            V end=p+u*length,mid=(p+end)*.5;
            var poly=Assembly3dGeometry.Rect(p,end,tip.Width);
            var box=Box.Around(poly).Grow(tol);
            if(Obstructed(poly,box,true))return;
            var local=lines.Query(box).Take(257).ToArray();
            if(local.Length>256||(visits+=local.Length)>1_000_000)return;
            var boundary=arms.Select(t=>new Seg(t.Point-u*(t.Width*.5),t.Point+u*(t.Width*.5),"")).ToArray();
            var ink=new List<Seg>();
            foreach(int i in local)
            {
                var s=raw[i];
                if(s.Width!=0||muted.Contains(s.Id)&&!textureStrokes.Contains(s.Id)||
                    leafStrokes.Contains(s.Id)||fenceSource.Contains(s.Id)||plan.SymbolStrokes.Contains(s.Id))continue;
                if(SameDiscipline(style,s.Id)){ink.Add(s);continue;}
                // A layer-neutral web has to tie the adjacent measured
                // ends exactly. Mere proximity to the junction is insufficient.
                bool Tip(V v)=>boundary.Any(e=>Math.Min(e.A.Distance(v),e.B.Distance(v))<tol);
                if(Scope(style)==Scope(s.Id)&&s.Length<=half+tol&&Tip(s.A)&&Tip(s.B))ink.Add(s);
            }
            if(Covered(ink,p,n,tip.Width)||!Covered(ink,end,n,tip.Width))return;
            if(ink.Any(s=>Math.Abs(s.U.Dot(u))<.000001&&(s.Mid-p).Dot(u)>tol&&
                (s.Mid-p).Dot(u)<length-tol&&s.Dist(mid+u*((s.Mid-mid).Dot(u)))<half-tol))return;
            foreach(var sign in new[]{1,-1})
                if(!Covered(ink.Concat(boundary),mid+n*(half*sign),u,length))return;
            var now=r.Walls[tip.Index];var seg=now.Edge;
            r.Walls[tip.Index]=now with {Edge=tip.First?seg with {A=end}:seg with {B=end}};
            done.Add(tip);done.UnionWith(arms);capped.Add(now.GroupId);
            plan.Info("COUPLED_JUNCTION_CAP");
        }
        foreach(var t in tips)
        {
            if(visits>1_000_000)break;
            if(!done.Contains(t))Cluster(t);
        }
        for(int i=0;i<r.Groups.Count;i++)
        {
            var g=r.Groups[i];
            if(capped.Contains(g.Id))r.Groups[i]=g with {Evidence=[..g.Evidence,"measured_junction_cap"]};
        }
    }
}
