namespace Cad2Vc;

internal sealed partial class Spatial
{
    // A disputed equipment face is weak negative evidence. The face
    // extractor splits CAD lines at intersections, so a single source ID
    // can also be a support for an unrelated structural span farther along.
    readonly HashSet<string> islandBorders=new(StringComparer.Ordinal);
    readonly HashSet<string> excludedBorders=new(StringComparer.Ordinal);
    readonly HashSet<string> measuredRuns=new(StringComparer.Ordinal);
    sealed record PanelRun(Strip Pair,PartitionMode Mode,bool Nested)
    {
        public Seg Edge=>Pair.Axis;
        public readonly HashSet<int> Neighbors=[];
        public int Contacts;
        public int Stops;
        public int Baselines;
        public int Anchors;
        public bool Tied,Aligned;
        public int Score=>4*Anchors+Contacts+Stops+(Aligned?4:0)+(Baselines>=2?12:0)+(Nested?0:1);
    }

    // Intervals projected on the actual line, without rounded endpoints.
    static double Along(Seg axis,Seg other,out double lo,out double hi)
    {
        var u=axis.U;
        double a=(other.A-axis.A).Dot(u),b=(other.B-axis.A).Dot(u);
        lo=Math.Max(0,Math.Min(a,b));hi=Math.Min(axis.Length,Math.Max(a,b));
        return hi-lo;
    }
    static IEnumerable<Seg> Uncovered(Seg axis,List<(double lo,double hi)> cuts)
    {
        double at=0;
        cuts.Sort();
        foreach(var (lo,hi) in cuts)
        {
            if(lo>at+Assembly3dGeometry.Tol)
                yield return axis with {A=axis.A+axis.U*at,B=axis.A+axis.U*lo};
            at=Math.Max(at,hi);
        }
        if(axis.Length>at+Assembly3dGeometry.Tol)yield return axis with {A=axis.A+axis.U*at};
    }

    // Some designers trace an annex directly in model space and the
    // remainder in an INSERT. Learn a local correspondence only from two
    // nonparallel, coincident measured bands on the same anonymous style.
    Dictionary<(string,ulong),(string Parent,Box Area)> CoDrawnAreas(Result.Wall[] baseWalls)
    {
        Dictionary<(string,ulong),(string,Box)> result=[];
        if(baseWalls.Length>16000)return result;
        var lookup=new Index<Result.Wall>(baseWalls,w=>w.Edge.Box.Grow(.05));
        var evidence=new Dictionary<(string From,string To,ulong Style),List<Seg>>();
        int visits=0;
        foreach(var w in baseWalls)
        {
            if(w.SourceKind!="medial_axis_double"||w.Sources.Length<2||w.Edge.Length<1000||
                !SameDiscipline(w.Sources[0],w.Sources[1]))continue;
            var scope=Scope(w.Sources[0]);var style=Surface(w.Sources[0]);
            if(!architecturalScopes.Contains(scope)||!partitionWidths.ContainsKey(style))continue;
            foreach(var q in lookup.Query(w.Edge.Box))
            {
                if(++visits>500000)return result;
                if(q.Sources.Length<2||q.SourceKind!="medial_axis_double"||
                    !SameDiscipline(q.Sources[0],q.Sources[1])||Surface(q.Sources[0])!=style)continue;
                string direct=Scope(q.Sources[0]);
                if(scope==direct||Scope(scope)!=direct||architecturalScopes.Contains(direct))continue;
                if(!SameSupport(w.Edge,q.Edge)||!SameSupport(q.Edge,w.Edge))continue;
                var key=(direct,scope,style);
                if(!evidence.TryGetValue(key,out var list))evidence[key]=list=[];
                list.Add(w.Edge);
            }
        }
        foreach(var bucket in evidence.GroupBy(p=>(p.Key.From,p.Key.Style)))
        {
            if(bucket.Count()!=1)continue;
            var (key,runs)=bucket.First();
            if(runs.Count<2||!runs.Any(s=>Math.Abs(s.U.Cross(runs[0].U))>.5))continue;
            result.Add(bucket.Key,(key.To,Box.Around(runs.SelectMany(t=>new[]{t.A,t.B})).Grow(20000)));
        }
        if(result.Count>0)plan.Info("COINCIDENT_ANNEX_STYLE",result.Count);
        return result;
    }

    void TraceBuildingRuns(Dictionary<string,List<Result.Wall>> groups,Index<Face> forbidden,Index<Box> unsafeAreas)
    {
        if(facadeModes.Count==0||passageSite==null||rawRailSite==null)return;
        const double tol=.05;
        var existing=groups.Values.SelectMany(g=>g).ToArray();
        var joins=CoDrawnAreas(existing);
        bool Need(Seg s)=>s.Width==0&&s.Length>=40-tol&&(!muted.Contains(s.Id)||textureStrokes.Contains(s.Id))&&
            !leafStrokes.Contains(s.Id)&&
            !fenceSource.Contains(s.Id)&&!plan.SymbolStrokes.Contains(s.Id)&&!ambiguousIds.Contains(s.Id)&&
            (!markings.Contains(s.Id)||islandBorders.Contains(s.Id)&&!excludedBorders.Contains(s.Id)||roomEdges.Contains(s.Id))&&
            (quarantined.Count==0||!unsafeAreas.Query(s.Box).Any());
        var sites=facadeModes.Keys.Select(m=>m.Parent).ToHashSet(StringComparer.Ordinal);
        var frontage=passages.GroupBy(p=>p.Mode).ToDictionary(g=>g.Key,g=>
            new Index<Portal>(g,p=>p.Span.Box.Grow(p.Span.Width)));
        var modeReach=passages.GroupBy(p=>p.Mode).ToDictionary(g=>g.Key,g=>
            Math.Clamp(Box.Around(g.Select(p=>p.Span.Mid)).Size.Length,35000,250000));
        bool Related(Seg s)
        {
            var parent=Scope(s.Id);
            return sites.Contains(parent)||sites.Contains(Scope(parent))||
                joins.TryGetValue((parent,Surface(s.Id)),out var join)&&join.Area.Contains(s.Mid);
        }
        var source=plan.Edges.Where(s=>Need(s)&&Related(s)).ToArray();
        var scan=new Index<int>(Enumerable.Range(0,source.Length),i=>source[i].Box);
        var known=existing.Select(t=>t.Edge).ToArray();
        var established=new Index<Seg>(known,s=>s.Box.Grow(s.Width*.5+tol));
        var machines=new Index<Box>(plan.Devices,b=>b);
        var profiles=confirmedStations.SelectMany(t=>t.Id.Split('+')).Select(id=>plan.ProfileSymbols.GetValueOrDefault(id))
            .Where(h=>h!=0).ToHashSet();
        var columns=new Index<Section>(confirmedStations.Concat(plan.Sections.Where(s=>s.Width>=300&&s.Depth>=300&&
            profiles.Contains(plan.ProfileSymbols.GetValueOrDefault(s.Id)))),ColumnMaterialBounds);
        var bends=new Index<Sweep>(plan.Arcs.Where(a=>a.Radius>=500),a=>Box.Of(a.End1,a.End2));
        int visits=0;
        bool Clear(Seg s)
        {
            if(s.Length<Math.Max(40,s.Width*.2)-tol||BlocksPassage(s)||CoversSwing(s))return false;
            var bounds=s.Box.Grow(s.Width*.5+30);
            if(words.Query(bounds).Any(t=>(t.Opening!=null||t.Mark||t.Safety||t.Transport)&&
                s.Dist(t.At)<=s.Width*.5+30)||forbidden.Query(s.Box).Any(f=>f.Inside(s.Mid)))return false;
            var wall=Outline(s);
            if(r.DoorMotion!=null&&r.DoorMotion.Query(bounds).Any(m=>m.Sectors.Any(l=>l.Penetrates(wall))))return false;
            foreach(var box in machines.Query(bounds))
            {
                if(++visits>2_000_000)return false;
                var poly=islandHull.GetValueOrDefault(box)??Hull.Corners(box);
                if(poly.Length<3||Assembly3dGeometry.Intersects(wall,poly))return false;
            }
            return true;
        }
        // Only consider exact pairs at a recurring measured jamb depth.
        // Thin panels are admitted here, never by lowering the ordinary
        // ridge threshold for all mechanical and drafting strokes.
        var proposals=new List<PanelRun>();
        double maxDepth=facadeModes.Keys.Max(k=>k.Width)+1;
        for(int i=0;i<source.Length;i++)
        {
            var a=source[i];
            foreach(int j in scan.Query(a.Box.Grow(maxDepth)))
            {
                if(++visits>2_000_000||proposals.Count>=16000){plan.Info("FRONTAGE_SEARCH_LIMIT");return;}
                if(j<=i)continue;
                var b=source[j];
                if(!SameDiscipline(a.Id,b.Id)||Math.Abs(a.U.Cross(b.U))>1e-7)continue;
                double width=Math.Abs((b.Mid-a.A).Cross(a.U));
                if(width<59.9999||width>maxDepth||Math.Abs(width-Math.Round(width))>tol)continue;
                string direct=Scope(a.Id);
                if(joins.TryGetValue((direct,Surface(a.Id)),out var joined)&&
                    joined.Area.Contains(a.Mid)&&joined.Area.Contains(b.Mid))direct=joined.Parent;
                PartitionMode mode=new(direct,(int)Math.Round(width));
                bool nested=!facadeModes.ContainsKey(mode);
                if(nested)mode=new(Scope(direct),mode.Width);
                if(!facadeModes.TryGetValue(mode,out var layers)||nested&&!InPlan(a.Id,mode.Parent))continue;
                if(Along(a,b,out double lo,out double hi)<Math.Max(40,width*.2)-tol)continue;
                var n=a.U.Left*((b.A-a.A).Dot(a.U.Left)*.5);
                var axis=new Seg(a.A+a.U*lo+n,a.A+a.U*hi+n,a.Id+"+"+b.Id,width);
                if(Math.Abs(Math.Abs((b.B-a.A).Cross(a.U))-width)>tol)continue;

                // Preserve the measured revealed interval even if a second
                // trace of a wall or a window runs through that opening.
                List<(double,double)> cuts=[];
                foreach(var door in passageSite.Query(axis.Box.Grow(width)))
                {
                    var s=door.Span;
                    if(Parallel(s,axis.U)&&Math.Abs((s.Mid-axis.A).Cross(axis.U))<(width+s.Width)*.5-tol&&
                       Along(axis,s,out double x,out double y)>tol)cuts.Add((x,y));
                }
                foreach(var s in Uncovered(axis,cuts))
                {
                    if(!Clear(s))continue;
                    var area=s.Box.Grow(width*.5+tol);
                    if(established.Query(area).Any(q=>SameSupport(q,s)))continue;
                    // A child INSERT or a different stroke style may be a
                    // modular panel. Its own nested rails must agree with
                    // the measured outer faces. A loose pair is not enough.
                    bool module=nested||!layers.Contains(Surface(a.Id));
                    if(module&&(s.Length<4*width||Math.Abs(a.Length-b.Length)>width+tol))continue;
                    var references=frontage[mode].Query(s.Box.Grow(modeReach[mode])).Take(257).ToArray();
                    if(references.Length>256)continue;
                    var onAxis=references.Where(t=>t.Mode==mode&&Parallel(t.Span,s.U)&&
                        Math.Abs((t.Span.Mid-s.A).Cross(s.U))<tol&&s.Dist(t.Span.Mid)<modeReach[mode]).ToArray();
                    bool aligned=onAxis.Length!=0;
                    int baselines=aligned&&onAxis.Any(t=>t.Span.Mid.Distance(onAxis[0].Span.Mid)>s.Width)?2:aligned?1:0;
                    if(s.Length<s.Width*.5-tol&&!aligned)continue;
                    if(!PlausibleTracks(s,a,b,module,aligned,ref visits))continue;
                    proposals.Add(new(new(a,b,s),mode,module){Aligned=aligned,Baselines=baselines});
                }
            }
        }
        if(proposals.Count==0)return;
        var adjacent=new Index<int>(Enumerable.Range(0,proposals.Count),i=>{
            var q=proposals[i].Edge;
            return q.Box.Grow(q.Width*.5+tol);
        });

        for(int i=0;i<proposals.Count;i++)
        {
            var p=proposals[i];var s=p.Edge;
            // End conditions are measured separately. A long segment
            // touching a single vertex cannot propagate a classification.
            foreach(var (at,u) in new[]{(s.A,s.U*(-1)),(s.B,s.U)})
            {
                bool Connected(Seg other)
                {
                    var dir=other.U;
                    if(Parallel(other,u))
                    {
                        if(Math.Abs(s.Width-other.Width)>=tol||Math.Abs((other.Mid-at).Cross(u))>tol)return false;
                        double low=(other.A-at).Dot(u),high=(other.B-at).Dot(u);
                        return Math.Min(low,high)<=tol&&Math.Max(low,high)>tol;
                    }
                    if(Math.Abs(dir.Dot(u))>.00001)return false;
                    double offset=(other.Mid-at).Dot(u);
                    if(Math.Abs(offset-other.Width*.5)>tol)return false;
                    double a=(other.A-at).Dot(u.Left),b=(other.B-at).Dot(u.Left);
                    return Math.Min(a,b)<=s.Width*.5+tol&&Math.Max(a,b)>=-s.Width*.5-tol;
                }
                var search=Box.Of(at,at).Grow(s.Width*.5+tol);
                bool cap=false,side=false;
                int seams=0;
                foreach(int id in rawRailSite.Query(search))
                {
                    if(++visits>3_000_000){plan.Info("FRONTAGE_LINK_LIMIT");return;}
                    var q=rawRailStrokes[id];
                    if(Parallel(q,u)&&SameDiscipline(p.Pair.A.Id,q.Id)&&
                        Math.Abs((q.Mid-at).Dot(u))>=s.Length*.45)
                    {
                        var tip=(q.A-at).Dot(u)>(q.B-at).Dot(u)?q.A:q.B;
                        if(Math.Abs((tip-at).Dot(u))<tol)
                        {
                            double pos=(tip-at).Cross(u);
                            if(Math.Abs(pos+s.Width/6)<tol)seams|=1;
                            if(Math.Abs(pos-s.Width/6)<tol)seams|=2;
                        }
                    }
                    if(Math.Abs(q.U.Dot(u))>.00001||Math.Abs((q.Mid-at).Dot(u))>tol||
                        !InPlan(q.Id,p.Mode.Parent)&&!SameDiscipline(q.Id,p.Pair.A.Id)||
                        leafStrokes.Contains(q.Id)||plan.SymbolStrokes.Contains(q.Id))continue;
                    double a=(q.A-at).Dot(u.Left),b=(q.B-at).Dot(u.Left);
                    cap|=Math.Min(a,b)<=-s.Width*.5+tol&&Math.Max(a,b)>=s.Width*.5-tol;
                    side|=Math.Min(Math.Abs(Math.Abs(a)-s.Width*.5),Math.Abs(Math.Abs(b)-s.Width*.5))<tol;
                }
                bool door=passageSite.Query(search).Any(t=>t.Mode==p.Mode&&Connected(t.Span));
                bool reveal=p.Baselines>=2&&passageSite.Query(search).Any(t=>t.Mode==p.Mode&&
                    Parallel(t.Span,u)&&t.Span.Dist(at)<s.Width*.5&&(t.Span.Mid-at).Dot(u)>0);
                bool bend=bends.Query(search).Any(a=>Scope(a.Id)==p.Mode.Parent&&
                    Math.Abs((at-a.Center).Dot(u))<tol&&Math.Abs(Math.Min(at.Distance(a.End1),
                        at.Distance(a.End2))-s.Width*.5)<tol);
                bool anchor=door||reveal||bend||established.Query(search).Any(Connected)||
                    columns.Query(search).Any(c=>c.Shape=="rect"&&AtFace(c,at,u,s.Width));
                bool continuation=false;
                foreach(int j in adjacent.Query(search))
                {
                    if(++visits>3_000_000){plan.Info("FRONTAGE_LINK_LIMIT");return;}
                    if(i==j||proposals[j].Mode.Parent!=p.Mode.Parent||!Connected(proposals[j].Edge))continue;
                    p.Neighbors.Add(j);
                    continuation=true;
                }
                if(anchor)p.Anchors++;
                if(door||cap||reveal)p.Stops++;
                bool Terminates(Seg q)=>Math.Min(Math.Abs((q.A-at).Dot(u)),Math.Abs((q.B-at).Dot(u)))<tol;
                bool finish=seams==3&&Terminates(p.Pair.A)&&Terminates(p.Pair.B);
                if(continuation||anchor||cap||side||finish)p.Contacts++;
            }
        }

        // At a tee the branch touches a face, not an endpoint of the
        // host. The host therefore has no outward tip at the connection.
        // Record the reverse relationship without adding a contact.
        var incoming=proposals.SelectMany((p,i)=>p.Neighbors.Select(j=>(j,i))).ToLookup(x=>x.j,x=>x.i);
        // Flood from independently measured jambs, structural stations and
        // known wall ends. Interior links have to be supported at BOTH tips.
        var queue=new Queue<int>();
        for(int i=0;i<proposals.Count;i++)
        {
            var p=proposals[i];
            if(p.Anchors==0&&!(p.Aligned&&p.Contacts==2&&(p.Neighbors.Count!=0||p.Stops==2)))continue;
            p.Tied=true;queue.Enqueue(i);
        }
        while(queue.TryDequeue(out int i))
        {
            var p=proposals[i];
            if(p.Contacts<2)continue;
            foreach(int j in p.Neighbors.Concat(incoming[i]))
            {
                var t=proposals[j];
                if(t.Tied||t.Contacts<2)continue;
                t.Tied=true;queue.Enqueue(j);
            }
        }
        bool Dense(PanelRun t)=>textureStrokes.Contains(t.Pair.A.Id)||textureStrokes.Contains(t.Pair.B.Id);
        var eligibility=new HashSet<PanelRun>();
        foreach(var p in proposals)
        {
            if(!p.Tied||p.Contacts<2)continue;
            // Dense strokes regain a role only within a measured run. A
            // capped return may join a clear, independently supported
            // member, but a cluster of such strokes cannot certify itself.
            if(!Dense(p)||p.Anchors>0&&(p.Stops>0||p.Anchors==2||p.Aligned||p.Neighbors.Count>0)||
               p.Stops>0&&p.Neighbors.Any(j=>proposals[j] is {Tied:true,Contacts:2} t&&
                  (p.Aligned||!Dense(t)&&Math.Abs(t.Edge.U.Dot(p.Edge.U))<.00001)))eligibility.Add(p);
        }
        bool Supported(PanelRun p)=>eligibility.Contains(p);
        var chosen=new HashSet<int>();
        int count=0;
        foreach(int i in Enumerable.Range(0,proposals.Count).Where(i=>Supported(proposals[i]))
            .OrderByDescending(i=>proposals[i].Score).ThenByDescending(i=>Math.Round(proposals[i].Edge.Length,4))
            .ThenBy(i=>proposals[i].Edge.Id,StringComparer.Ordinal))
        {
            var p=proposals[i];var s=p.Edge;
            var bounds=s.Box.Grow(s.Width*.5+tol);
            var cuts=new List<(double,double)>();
            bool decline=false;
            void Occupied(Seg q)
            {
                if(!Assembly3dGeometry.Intersects(Outline(s),Outline(q)))return;
                if(Parallel(q,s.U))
                {
                    if(Along(s,q,out double x,out double y)>tol)cuts.Add((x,y));
                }
                else if(!Assembly3dGeometry.Junction(s,q))decline=true;
            }
            foreach(var q in established.Query(bounds))Occupied(q);
            foreach(int j in adjacent.Query(bounds))
            {
                if(++visits>4_000_000){plan.Info("FRONTAGE_CONFLICT_LIMIT");return;}
                if(i==j)continue;
                var t=proposals[j];var q=t.Edge;
                if(chosen.Contains(j))Occupied(q);
                if(!Supported(t)||t.Score!=p.Score||!Parallel(s,q.U))continue;
                if(Math.Abs((q.Mid-s.Mid).Cross(s.U))<tol&&Math.Abs(s.Width-q.Width)<tol)continue;
                double shared=(s.Width+q.Width)*.5-Math.Abs((q.Mid-s.Mid).Cross(s.U));
                // Flush cladding and its structural backing may have a
                // sub-millimetre drawing discrepancy. Only the deeper,
                // independently measured span survives. No coordinate moves.
                if(shared is >0 and <.5&&s.Width>q.Width+1)continue;
                if(Assembly3dGeometry.Intersects(Outline(s),Outline(q)))decline=true;
            }
            if(decline)continue;
            foreach(var portion in Uncovered(s,cuts))
            {
                if(portion.Length<Math.Max(40,portion.Width*.2)-tol)continue;
                string id="run:"+count++;
                groups[id]=[new("","",portion,"medial_axis_double",[p.Pair.A.Id,p.Pair.B.Id])];
                structural.Add(p.Pair.A.Id);structural.Add(p.Pair.B.Id);
                measuredRuns.Add(portion.Id);
                chosen.Add(i);
            }
        }
        if(count!=0)plan.Info("MEASURED_FACADE_RUN",count);
    }

    static bool AtFace(Section c,V at,V outward,double width)
    {
        var u=V.Polar(c.Yaw*Math.PI/180);
        var d=c.Center-at;
        return Math.Min(Math.Abs(outward.Dot(u)),Math.Abs(outward.Cross(u)))<.00001&&
            Math.Abs(d.Dot(outward))<=Projection(c,outward)+.05&&
            Math.Abs(d.Cross(outward))+width*.5<=Projection(c,outward.Left)+.05;
    }

    bool PlausibleTracks(Seg s,Seg a,Seg b,bool module,bool aligned,ref int visits)
    {
        const double tol=.05;
        if(rawRailSite==null)return false;
        double half=s.Width*.5;
        int count=0;
        var u=s.U;
        var inner=new List<(double offset,Seg line)>();
        var all=new List<Seg>();
        foreach(int i in rawRailSite.Query(s.Box.Grow(half*2+tol)))
        {
            if(++visits>2_000_000||++count>4096)return false;
            var t=rawRailStrokes[i];
            if(plan.SymbolStrokes.Contains(t.Id)||t.Id==a.Id||t.Id==b.Id||!Parallel(t,u)||
               Along(s,t,out _,out _)<Math.Min(300,s.Length*.7))continue;
            double off=(t.Mid-s.A).Dot(u.Left);
            if(Math.Abs(off)>2*half+tol)continue;
            all.Add(t);
            if(Math.Abs(off)>=half-Math.Min(.2,s.Width*.002))continue;
            int j=inner.FindIndex(p=>Math.Abs(p.offset-off)<tol);
            if(j<0)inner.Add((off,t));
            else if(t.Length>inner[j].line.Length)inner[j]=(off,t);
            if(inner.Count>8)return false;
        }
        if(inner.Count==0)return true;
        if(inner.Count==1)return (!module||aligned)&&Math.Abs(inner[0].offset)<=half*.5;
        if(inner.Count==2)return Math.Abs(inner[0].offset+inner[1].offset)<=Math.Max(1,s.Width*.03);
        if(inner.Count>5)return false;
        // A balanced module can be retraced at a small offset. Require a
        // true adjacent outer face at that same translation for every extra
        // modular track. A long crossing datum is admissible only if both
        // measured, symmetric internal seams are still present.
        var extra=inner.Where(x=>Math.Abs(Math.Abs(x.offset)-s.Width/6)>tol).ToArray();
        if(inner.Count-extra.Length!=2||!inner.Any(x=>Math.Abs(x.offset-s.Width/6)<=tol))return false;
        if(extra.Length==1&&extra[0].line.Length>s.Length*1.5&&
            Math.Abs(extra[0].offset)>half*.7)return true;
        if(!aligned||extra.Length!=3)return false;
        foreach(int sign in new[]{-1,1})
        {
            double shift=extra.Average(x=>x.offset)+sign*s.Width/6;
            if(Math.Abs(shift)<tol||Math.Abs(shift)>half||sign*shift<0)continue;
            if(Enumerable.Range(0,4).All(i=>all.Any(t=>Math.Abs((t.Mid-s.A).Dot(u.Left)
                -(shift+sign*(i*s.Width/3-half)))<tol&&Along(s,t,out _,out _)>s.Length*.95)))return true;
        }
        return false;
    }
}
