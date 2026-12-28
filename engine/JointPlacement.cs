namespace Cad2Vc;

internal sealed partial class Plan
{
    internal bool InferStrokes;
    internal SemanticNet.Survey? Survey;
}

internal sealed partial class Spatial
{
    readonly List<Face> jointCells=[];

    // A vote identifies a measured interval, not just a nearby centre.
    static bool SameBand(Seg a,Seg b)=>Math.Abs(a.Width-b.Width)<.1&&
        Math.Abs(a.U.Cross(b.U))<.00001&&a.Mid.Distance(b.Mid)<.1&&Math.Abs(a.Length-b.Length)<.1;

    HashSet<Strip> ResolveBands(List<Strip> pairs,HashSet<Strip> blocked,Func<Strip,bool> conflicts,
        HashSet<Strip> network,Seg[] strokes,Index<int> site)
    {
        HashSet<Strip> result=[];
        if(plan.Survey is not {} survey)return result;
        var votes=new Index<SemanticNet.Vote>(survey.Votes.Where(v=>v.Label==0&&v.Score>=.96&&v.Supports>=2&&v.Bars<=2),
            v=>Box.Of(v.Axis.Mid,v.Axis.Mid));
        var all=new Index<Strip>(pairs,p=>p.Axis.Box.Grow(p.Axis.Width/2));
        int work=0;
        foreach(var p in pairs)
        {
            var a=p.Axis;
            if(blocked.Contains(p)&&!independentlyCheckable.ContainsKey(p)||network.Contains(p)||a.Length<5*a.Width||!SameDiscipline(p.A.Id,p.B.Id)||
               plan.Dashed.Contains(p.A.Id)||plan.Dashed.Contains(p.B.Id)||
               !partitionWidths.TryGetValue(Surface(p.A.Id),out var sizes)||!sizes.Contains((int)Math.Round(a.Width))||
               !votes.Query(Box.Of(a.Mid,a.Mid).Grow(.1)).Take(32).Any(v=>SameBand(a,v.Axis))||
               !blocked.Contains(p)&&!conflicts(p))continue;
            var box=a.Box.Grow(a.Width*.5+1);
            if(words.Query(box).Any(l=>l.Safety||l.Transport||l.Opening!=null||l.Mark))continue;
            // Only disambiguate solid skins from a third dashed guide.
            // Competing solid pairs, including those across insert boundaries, veto.
            var rivals=all.Query(box).Take(257).ToArray();
            if(rivals.Length>256)continue;
            bool guide=false,unsafeBand=false;
            foreach(var q in rivals)
            {
                if(++work>500000)return result;
                if(p==q||Math.Abs(a.U.Cross(q.Axis.U))>.001||
                   !Assembly3dGeometry.Intersects(Assembly3dGeometry.Rect(a.A,a.B,a.Width),
                       Assembly3dGeometry.Rect(q.Axis.A,q.Axis.B,q.Axis.Width)))continue;
                if(network.Contains(q)||!plan.Dashed.Contains(q.A.Id)&&!plan.Dashed.Contains(q.B.Id))
                    {unsafeBand=true;break;}
                guide=true;
            }
            if(!guide||unsafeBand)continue;
            bool Bearing(V point)
            {
                // Union transverse intervals in the local medial frame. CAD
                // nodes often split a single bearing at the centre guide.
                var spans=new List<(double lo,double hi)>();
                foreach(int i in site.Query(Box.Of(point,point).Grow(a.Width*.51)))
                {
                    if(++work>500000)return false;
                    var e=strokes[i];
                    if(!SameDiscipline(p.A.Id,e.Id)||plan.Dashed.Contains(e.Id)||
                       Math.Abs(e.U.Dot(a.U))>.0001||Math.Abs((e.A-point).Dot(a.U))>=.1||
                       Math.Abs((e.B-point).Dot(a.U))>=.1)continue;
                    double x=(e.A-point).Dot(a.U.Left),y=(e.B-point).Dot(a.U.Left);
                    spans.Add((Math.Min(x,y),Math.Max(x,y)));
                    if(spans.Count>128)return false;
                }
                return ContinuousBearing(spans,a.Width);
            }
            if(Bearing(a.A)&&Bearing(a.B))result.Add(p);
        }
        if(result.Count>0)plan.Info("JOINT_WALL_BAND",result.Count);
        return result;
    }

    // Recover only authored sides of repeated equipment cells. A surveyed
    // loop may include a passage edge or a door leaf. Never close it.
    internal static Seg? CommonSkin(Seg side,Seg raw,Seg mate,V delta,double width)
    {
        if(side.Length<2000||raw.Length<=0||mate.Length<=0)return null;
        var u=side.U;
        double lo=0,hi=side.Length;
        foreach(var e in new[]{raw,mate})
        {
            if(Math.Abs(e.U.Cross(u))>.00001)return null;
            double a=(e.A-side.A).Dot(u),b=(e.B-side.A).Dot(u);
            lo=Math.Max(lo,Math.Min(a,b));hi=Math.Min(hi,Math.Max(a,b));
        }
        if(hi-lo<2000)return null;
        // Keep the original stable ordering of equal-length spans under
        // sub-micron floating point noise in rotated drawings.
        if(lo<1e-6&&side.Length-hi<1e-6)return new(side.A+delta,side.B+delta,side.Id,width);
        var start=side.A+delta;
        return new(start+u*lo,start+u*hi,side.Id,width);
    }

    sealed record JointPanel(Seg Edge,string[] Sources,int Cell);
    void ResolvePanels()
    {
        // Commit the exact support pass first. A shorter mitre proposal
        // cannot displace or shrink a previously measured panel.
        RecoverPanels(false);
        RecoverPanels(true);
    }
    void RecoverPanels(bool mitres)
    {
        if(jointCells.Count<2||plan.Survey is not {} survey||plan.HasFatalLoss)return;
        var byId=plan.Edges.ToLookup(e=>e.Id);
        var votes=new Index<SemanticNet.Vote>(survey.Votes.Where(v=>v.Label==1&&v.Score>=.90&&
            v.Axis.Width is >=25 and <120),v=>v.Axis.Box.Grow(v.Axis.Width));
        var ink=new Index<Seg>(plan.Edges,e=>e.Box.Grow(e.Width*.5));
        var islandIx=new Index<int>(Enumerable.Range(0,islands.Count),i=>islands[i]);
        var existing=r.Groups.Where(g=>g.Evidence.Contains("joint_measured_panel")).Select(g=>g.Id).ToHashSet();
        var used=r.Walls.Where(w=>!existing.Contains(w.GroupId)).SelectMany(w=>w.Sources).Concat(r.Fences.Select(f=>f.Edge.Id)).ToHashSet();
        var pool=new List<JointPanel>();
        int work=0;
        for(int n=0;n<jointCells.Count;n++)
        {
            var cell=jointCells[n];
            if(cell.Area<6e6||cell.Area*2/cell.Ring.Sum(s=>s.Length)<1100)continue;
            List<JointPanel> local=[];
            foreach(var side in cell.Ring)
            {
                // Short returns include access doors. Keep the measured
                // long panels only and trim each to the actual face walk.
                if(side.Length<2000||excludedBorders.Contains(side.Id)||side.Width!=0||ambiguousIds.Contains(side.Id)||used.Contains(side.Id)||
                   plan.Dashed.Contains(side.Id)||plan.SymbolStrokes.Contains(side.Id)||
                   byId[side.Id].Take(2).Count()!=1)continue;
                var raw=byId[side.Id].First();
                JointPanel? choice=null;
                foreach(var v in votes.Query(Box.Of(side.Mid,side.Mid)))
                {
                    if(++work>400000)return;
                    var a=v.Axis;
                    var h=a.Width*.5;
                    if(Math.Abs(side.U.Cross(a.U))>.00001||Math.Abs(a.Dist(side.Mid)-h)>.05||
                       a.Dist(side.A)>h+.05||a.Dist(side.B)>h+.05)continue;
                    var delta=a.U.Left*(a.U.Cross(a.A-side.Mid));
                    if(cell.Inside(side.Mid+delta)||Math.Abs(delta.Length-h)>.05)continue;
                    var target=(mitres?side.Mid:raw.Mid)+delta*2;
                    var skins=ink.Query(Box.Of(target,target).Grow(.05)).Take(257).ToArray();
                    if((work+=skins.Length)>400000)return;
                    if(skins.Length>256)continue;
                    var other=skins.Where(e=>e.Width==0&&e.Id!=side.Id&&!ambiguousIds.Contains(e.Id)&&!used.Contains(e.Id)&&
                        !plan.Dashed.Contains(e.Id)&&!plan.SymbolStrokes.Contains(e.Id)&&SameDiscipline(e.Id,side.Id)&&
                        Math.Abs(e.U.Cross(side.U))<.00001&&e.Dist(target)<.05&&
                        (mitres?e.Dist(side.A+delta*2)<.05&&e.Dist(side.B+delta*2)<.05:
                            e.Mid.Distance(target)<.1&&Math.Abs(e.Length-raw.Length)<.1)).ToArray();
                    if(other.Length!=1||excludedBorders.Contains(other[0].Id))continue;
                    // Unequal ends at a mitre can project by one panel width.
                    // The learned vote must describe the common span exactly.
                    var mate=other[0];
                    double t0=(mate.A-raw.A).Dot(raw.U),t1=(mate.B-raw.A).Dot(raw.U);
                    double first=Math.Min(t0,t1),last=Math.Max(t0,t1);
                    if(Math.Abs(first)>a.Width+.05||Math.Abs(last-raw.Length)>a.Width+.05||
                        !SameBand(a,new(raw.A+delta+raw.U*Math.Max(0,first),
                            raw.A+delta+raw.U*Math.Min(raw.Length,last),raw.Id,a.Width)))continue;
                    // Neither skin may lend material past the shorter surveyed end.
                    // A later corner extension is bounded by both original skins.
                    if(CommonSkin(side,raw,mate,delta,a.Width) is not {} panel)continue;
                    if(choice!=null){choice=null;break;}
                    choice=new(panel,[side.Id,other[0].Id],n);
                }
                if(choice!=null)local.Add(choice);
            }
            if(local.Count==cell.Ring.Length||local.Count>32)continue; // a closed frame requires separate gate evidence
            if((work+=local.Count*local.Count*local.Count)>400000)return;
            foreach(var q in local)
            {
                var family=local.Where(t=>Math.Abs(t.Edge.Width-q.Edge.Width)<.1&&SameDiscipline(t.Edge.Id,q.Edge.Id)).ToArray();
                if(family.Length>=3&&family.Any(t=>Math.Abs(t.Edge.U.Dot(q.Edge.U))<.01)&&
                   family.Any(t=>family.Any(b=>t!=b&&Math.Abs(t.Edge.U.Cross(b.Edge.U))<.01)))pool.Add(q);
            }
        }
        if(pool.Count>2048)return;
        plan.Info(mitres?"MITRE_PANEL_TRACK":"JOINT_PANEL_TRACK",pool.Count);
        var walls=new Index<Seg>(r.Walls.Select(w=>w.Edge),s=>s.Box.Grow(s.Width*.5+.1));
        var hard=new Index<Seg>(r.Fences.Select(f=>f.Edge),e=>e.Box.Grow(100));
        var pending=new List<Result.Wall>();
        foreach(var q in pool.OrderByDescending(t=>t.Edge.Length))
        {
            var a=q.Edge;
            // The face walker stops at the inside of each corner. Extend
            // to the far face only within the two original surveyed strokes.
            // The first retained web owns the corner; BayParts clips the next.
            double Support(V end,V outward)
            {
                double limit=q.Sources.Select(id=>byId[id].Single())
                    .Min(e=>Math.Max((e.A-end).Dot(outward),(e.B-end).Dot(outward)));
                if(limit<.01)return 0;
                double reach=0;
                foreach(var other in pool)
                {
                    var b=other.Edge;
                    if(other==q||!SameDiscipline(b.Id,a.Id)||Math.Abs(b.Width-a.Width)>.1)continue;
                    var tip=b.A.Distance(end)<b.B.Distance(end)?b.A:b.B;
                    double gap=(tip-end).Dot(outward);
                    if(gap<.01||gap>3*a.Width||Math.Abs((tip-end).Cross(outward))>a.Width*.5+.05)continue;
                    if(Math.Abs(outward.Dot(b.U))<.00001&&Math.Abs(gap-a.Width*.5)<.05&&
                       Math.Abs(Math.Abs((tip-end).Cross(outward))-a.Width*.5)<.05&&limit>=a.Width-.01)
                        reach=Math.Max(reach,Math.Min(a.Width,limit));
                    else if(Math.Abs(outward.Cross(b.U))<.00001&&Math.Abs((tip-end).Cross(outward))<.05&&
                            (b.Mid-tip).Dot(outward)>0&&limit>=gap-.01)
                        reach=Math.Max(reach,Math.Min(gap,limit));
                }
                return reach;
            }
            if(!pool.Any(t=>t.Cell!=q.Cell&&SameDiscipline(t.Edge.Id,a.Id)&&
                Math.Abs(a.Width-t.Edge.Width)<.1&&Math.Abs(a.U.Cross(t.Edge.U))<.00001&&
                Math.Abs(a.Length-t.Edge.Length)<Math.Max(a.Width,a.Length*.05)&&
                a.Mid.Distance(t.Edge.Mid)<3*Math.Max(a.Length,t.Edge.Length)))continue;
            a=a with {A=a.A-a.U*Support(a.A,a.U*(-1)),B=a.B+a.U*Support(a.B,a.U)};
            if(CoversSwing(a)||BlocksPassage(a)||words.Query(a.Box.Grow(150)).Any(l=>l.Mark||l.Transport||l.Opening!=null)||
                hard.Query(a.Box.Grow(a.Width/2)).Any())continue;
            var near=walls.Query(a.Box.Grow(a.Width)).Take(257).ToArray();
            if(near.Length>256)continue;
            var prior=new Index<Seg>(near.Concat(pending.Select(w=>w.Edge)),s=>s.Box.Grow(s.Width*.5+.1));
            if(mitres&&near.Any(s=>Math.Abs(s.U.Cross(a.U))<.00001&&
                Math.Abs((s.A-a.A).Cross(a.U))<.05&&Along(a,s,out _,out _)>.05))continue;
            // Two walks may share only part of a skin. Deduplicate the
            // covered interval, not a whole source ID or its adjoining bay.
            if(pending.Any(w=>Math.Abs(w.Edge.U.Cross(a.U))<.00001&&
                Math.Abs(w.Edge.Width-a.Width)<.05&&w.Edge.Dist(a.A)<.01&&w.Edge.Dist(a.B)<.01))continue;
            var parts=BayParts([new(a,q.Sources,false)],q.Sources.ToHashSet(),ink,islandIx,prior,true);
            if(parts.Length==0)plan.Info("JOINT_PANEL_EXCLUDED");
            foreach(var part in parts.Where(p=>p.Edge.Length>=1000))
            {
                if(pending.Count>=512)return;
                pending.Add(part);
            }
        }
        foreach(var part in pending)
        {
            if(r.Groups.Count>=8192||r.Walls.Count>=50000)return;
            var id=r.GroupId;
            r.Walls.Add(part with {Id=$"W{r.Walls.Count+1}",GroupId=id});
            r.Groups.Add(new(id,"wall_partition","双引擎工位隔板（保留通道，须确认）",1,
                ["open_station_divider","joint_measured_panel","measured_process_exclusions","height_unconfirmed"],part.Edge.Mid));
            plan.Info("JOINT_PANEL");
            if(mitres)plan.Info("MITRE_PANEL");
        }
    }
}
