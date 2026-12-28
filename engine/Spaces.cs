namespace Cad2Vc;

internal sealed partial class Spatial
{
    readonly List<(Face face,string kind)> rooms=[];
    readonly HashSet<string> markings=[];
    readonly HashSet<string> roomEdges=[];
    long arcLookups;

    // A virtual chord closes only a topological search. It is never a physical
    // member. Only a matching hinge or two jamb posts can witness an opening.
    void RoomsAndFences()
    {
        // Count before allocating a BVH or probing arcs. An exploded dense
        // zone must not multiply cost for every unrelated door/fence.
        var owners=new Dictionary<Zone,int>();
        bool Candidate(Seg e)=>e.Length>=300&&!muted.Contains(e.Id)&&!leafStrokes.Contains(e.Id);
        foreach(var e in plan.Edges)
        {
            if(!Candidate(e)) continue;
            var tile=Zone.At(e.Mid);
            if((owners[tile]=owners.GetValueOrDefault(tile)+1)==2049) Quarantine(tile);
        }
        var hot=new Index<Box>(quarantined.Select(z=>z.Area.Grow(.05)),b=>b);
        var strokes=plan.Edges.Where(e=>Candidate(e)&&(quarantined.Count==0||!hot.Query(e.Box).Any())).ToArray();
        var nearby=new Index<Seg>(strokes,e=>e.Box);
        // Terminal fragments come only from actual, exterior closed sections;
        // a copy's extents, bolt circles and dense rack feet do not count.
        var postIx=new Index<Section>(posts.Concat(plan.Terminals),p=>new(p.Center,p.Center));
        var ticks=new Index<Seg>(plan.Edges.Where(e=>e.Length is >=30 and <250 &&
            e.Width==0&&!ambiguousIds.Contains(e.Id)),e=>e.Box);
        var releasedTerminals=new HashSet<string>();
        var terminalIds=plan.Terminals.Select(t=>t.Id).ToHashSet();
        Section? Anchor(V p)=>postIx.Query(Box.Of(p,p).Grow(120))
            .Where(s=>s.Center.Distance(p)<=s.Width*.65+5)
            .OrderBy(s=>s.Center.Distance(p)).ThenByDescending(s=>s.Width).FirstOrDefault();
        bool Post(V p)=>Anchor(p)!=null;
        var bridgeVisits=new Dictionary<Zone,int>();
        HashSet<(V,V)> seen=[];

        foreach(var s in strokes)
        {
            var owner=Zone.At(s.Mid);
            if(bridgeVisits.GetValueOrDefault(owner)>32000) continue;
            bool capped=false;
            foreach(var (p,u) in new[]{(s.A,s.U*(-1)),(s.B,s.U)})
            {
                if(!Post(p)&&!ArcNear(p)) continue;
                Seg? chord=null;
                foreach(var t in nearby.Query(Box.Of(p,p+u*5000).Grow(5)))
                {
                    int visits=bridgeVisits[owner]=bridgeVisits.GetValueOrDefault(owner)+1;
                    if(visits>32000) {Hold(s.Mid,"BRIDGE_BUDGET");capped=true; break;}
                    if(t==s||Math.Abs(t.U.Cross(u))>.01) continue;
                    foreach(var q in new[]{t.A,t.B})
                    {
                        var v=q-p;
                        if(v.Length is <500 or >5000 || v.Dot(u)<0||Math.Abs(v.Cross(u))>5) continue;
                        if(chord is { } best && v.Length>=best.Length) continue;
                        if((Post(p)&&Post(q)) || Hinge(p,q,350)!=null) chord=new(p,q,"~"+s.Id+":"+t.Id);
                    }
                }
                if(capped) break;
                if(chord is { } gap && seen.Add((gap.A,gap.B)))
                {
                    seen.Add((gap.B,gap.A));
                    bridges.Add(gap);
                }
            }
        }

        var faces=Arrangement.Build([..strokes,..bridges],Quarantine);
        var islandIx=new Index<int>(Enumerable.Range(0,islands.Count),i=>islands[i]);
        var colIx=new Index<Result.Column>(r.Columns,s=>new(s.Shape.Center,s.Shape.Center));
        var reserved=new HashSet<(V,V)>();
        HashSet<string> assigned=[];
        List<Face> bays=[];
        List<GuardCell> guards=[];

        foreach(var face in faces.OrderBy(f=>f.Area))
        {
            if(face.Area<1e6 || face.Ring.Length>2048) continue;
            var labels=words.Query(face.Bounds).Where(l=>face.Inside(l.At)&&assigned.Add(l.Id)).ToArray();
            bool room=labels.Any(l=>l.Room);
            bool mark=labels.Any(l=>l.Mark), conveyor=labels.Any(l=>l.Transport);
            var actual=face.Ring.Where(e=>e.Id[0]!='~').ToArray();
            if(actual.Length<3) continue;
            if(mark||conveyor)
            {
                foreach(var s in actual) {markings.Add(s.Id);excludedBorders.Add(s.Id);}
                rooms.Add((face,"forbidden"));
                if(room) r.Local("CONFLICTING_ANCHORS",face.Bounds.Mid);
                else r.Warn(mark?"FLOOR_MARKING":"TRANSPORT_ENVELOPE",face.Bounds.Mid,null,"INFO");
                continue;
            }
            int device=-1, deviceWork=0;
            bool crossing=false;
            double nearest=double.PositiveInfinity,occupiedArea=0;
            HashSet<Box> supportedIslands=[];
            var candidates=islandIx.Query(face.Bounds.Grow(150)).Distinct().Take(4097).ToArray();
            if(candidates.Length>4096)
            {
                Hold(face.Bounds.Mid,"ISLAND_BOUNDARY_BUDGET");
                foreach(var s in actual) {markings.Add(s.Id);excludedBorders.Add(s.Id);}
                continue;
            }
            bool inside=false;
            foreach(int i in candidates)
            {
                var box=islands[i];
                deviceWork+=face.Ring.Length;
                if(deviceWork>1_000_000)break;
                bool centerInside=face.Inside(box.Mid);
                inside|=centerInside;
                if(room)continue;
                var hull=islandHull.GetValueOrDefault(box)??Hull.Corners(box);
                if(hull.Length<3)
                {
                    if(centerInside)crossing=true;
                    continue;
                }

                // Inspect every nearby convex hull, not just those whose
                // centres lie inside. A genuine opening contributes no
                // physical rail to this test; its own clearance gate is below.
                double clearance=double.PositiveInfinity;
                foreach(var rail in actual)
                {
                    if(++deviceWork>1_000_000)break;
                    if(!centerInside&&!rail.Box.Grow(150).Touch(box))continue;
                    double minCross=double.PositiveInfinity,maxCross=double.NegativeInfinity;
                    for(int k=0;k<hull.Length;k++)
                    {
                        if(++deviceWork>1_000_000)break;
                        V a=hull[k],b=hull[(k+1)%hull.Length];
                        clearance=Math.Min(clearance,Hull.Distance(rail,new(a,b,"")));
                        double side=(b-a).Cross(rail.Mid-a);
                        minCross=Math.Min(minCross,side);maxCross=Math.Max(maxCross,side);
                    }
                    if(deviceWork>1_000_000)break;
                    // Hull.Contains(rail midpoint) for either winding handles
                    // a huge enclosing hull whose edges never touch this rail.
                    if(minCross>=-1e-6||maxCross<=1e-6)clearance=0;
                    if(clearance<149.999999){crossing=true;break;}
                }
                if(deviceWork>1_000_000)break;
                if(!centerInside)continue;
                if(hull.Length>(1_000_000-deviceWork)/face.Ring.Length)
                {deviceWork=1_000_001;break;}
                deviceWork+=hull.Length*face.Ring.Length;
                if(!hull.All(face.Inside))continue;
                // Disconnected process cells retain separate shapes rather
                // than inventing equipment across the aisles between them.
                if(clearance<nearest) {nearest=clearance;device=i;}
                if(supportedIslands.Add(box))
                {
                    double area=0;
                    for(int j=1;j<hull.Length-1;j++)area+=(hull[j]-hull[0]).Cross(hull[j+1]-hull[0]);
                    occupiedArea+=Math.Abs(area)*.5;
                }
            }
            if(deviceWork>1_000_000)
            {
                Hold(face.Bounds.Mid,"ISLAND_BOUNDARY_BUDGET");
                foreach(var s in actual) {markings.Add(s.Id);excludedBorders.Add(s.Id);}
                continue;
            }
            // Across a broad service aisle require independent equipment,
            // a safety annotation and a measured, two-axis broken perimeter.
            bool remote=nearest>4500.000001;
            if(crossing||remote&&(!plan.Review||nearest>Math.Min(6000,Math.Sqrt(face.Area)*.28)||
                supportedIslands.Count<2||!labels.Any(l=>l.Safety)))device=-1;
            if(inside&&!room)
            {
                bool rhythm=actual.Any(e=>
                {
                    var ts=postIx.Query(e.Box.Grow(120)).Where(p=>e.Dist(p.Center)<=p.Width*.65+5)
                        .Select(p=>Math.Round((p.Center-e.A).Dot(e.U),1)).Distinct().OrderBy(n=>n).Take(2048).ToArray();
                    for(int k=2;k<ts.Length;k++)
                    {
                        double a=ts[k]-ts[k-1], b=ts[k-1]-ts[k-2];
                        if(Math.Min(a,b)>=300&&Math.Abs(a-b)<=.15*Math.Max(a,b)) return true;
                    }
                    return false;
                });
                bool marked=labels.Any(s=>s.Safety);
                // A precision-cut, repeated structural perimeter is usable as
                // a reviewable preview, never as a self-authorizing fence.
                bool modules=ModularBoundary(actual,face);
                var perimeter=device<0?new Perimeter(false,false,false,false):
                    PerimeterEvidence(actual,face,ticks,nearby,supportedIslands.Count,occupiedArea/face.Area);
                if(remote&&(!perimeter.Complete||!perimeter.Pattern))device=-1;
                bool veto=words.Query(face.Bounds.Grow(150)).Where(l=>l.Mark||l.Transport)
                    .Any(l=>face.Inside(l.At)||actual.Any(e=>e.Dist(l.At)<150));
                bool swinging=face.Ring.Any(e=>e.Id[0]=='~'&&Hinge(e.A,e.B,60)!=null);
                bool anchored=postIx.Query(face.Bounds.Grow(120)).Where(p=>actual.Any(s=>s.Dist(p.Center)<=p.Width*.65+5))
                    .Select(p=>p.Center).Distinct().Take(3).Count()==3;
                if(device>=0&&!veto&&(rhythm||marked||swinging||anchored||modules||perimeter.Complete))
                {
                    string id=r.GroupId;
                    // Only materialize terminal anchors used by a real panel.
                    // Clearance already tests the exact original or cached solid.
                    foreach(var v in actual.SelectMany(e=>new[]{e.A,e.B}).Distinct())
                        if(Anchor(v) is { } terminal && terminal.Center.Distance(v)<=.03 &&
                           terminalIds.Contains(terminal.Id) && releasedTerminals.Add(terminal.Id))
                            plan.Sections.Add(terminal);
                    HashSet<V> occupied=[];
                    int count=0;
                    foreach(var e in actual)
                    {
                        if(!reserved.Add((e.A,e.B)))
                        {
                            r.IncompleteFenceRings.Add(id);
                            continue;
                        }
                        reserved.Add((e.B,e.A));
                        fenceSource.Add(e.Id);
                        r.Fences.Add(new($"F{r.Fences.Count+1}",id,e,occupied.Add(e.A),occupied.Add(e.B),$"D{device+1}"));
                        count++;
                    }
                    if(count==0) {r.IncompleteFenceRings.Remove(id);continue;}
                    r.Groups.Add(new(id,"fence_ring","设备区外缘屏障",count,
                        ["outside_dense_leaf_or_cluster","supported_boundary",..(marked?new[]{"safety_anchor"}:[]),
                         ..(swinging?new[]{"swing_gap"}:[]),..(rhythm||anchored?new[]{"post_support"}:[]),
                         ..(modules?new[]{"modular_perimeter"}:[]),
                         ..(perimeter.Complete||marked?new[]{"safety_perimeter"}:[]),
                         ..(perimeter.Complete&&perimeter.Pattern?new[]{"dashed_perimeter"}:[]),
                         ..(perimeter.Complete&&perimeter.Ticks?new[]{"perimeter_cadence"}:[]),
                         ..(perimeter.Complete&&perimeter.Aisle?new[]{"corridor_perimeter"}:[])],actual[0].Mid));
                    void GateHeld(Seg gap,string reason)
                    {
                        // A virtual closure is not a panel. Preserve the legacy
                        // geometry and local issue, but withhold the whole ring.
                        r.IncompleteFenceRings.Add(id);
                        r.Local(reason,gap.Mid,"fence_ring");
                    }
                    foreach(var g in face.Ring.Where(e=>e.Id[0]=='~'))
                    {
                        var h=r.Fences.FirstOrDefault(f=>f.GroupId==id && f.Edge.Dist(g.A)<.1);
                        var h2=r.Fences.FirstOrDefault(f=>f.GroupId==id && f.Edge.Dist(g.B)<.1);
                        var p=Anchor(g.A); var q=Anchor(g.B); var hinge=Hinge(g.A,g.B,60);
                        if(h==null||h2==null||h==h2||p==null||q==null||p.Center==q.Center||
                            (hinge==null&&!marked))
                        {GateHeld(g,"GATE_WITHOUT_INDEPENDENT_JAMBS");continue;}
                        var u=g.U;
                        double lo=(p.Center-g.A).Dot(u)+Projection(p,u);
                        double hi=(q.Center-g.A).Dot(u)-Projection(q,u);
                        lo=Math.Max(0,lo); hi=Math.Min(g.Length,hi);
                        double net=hi-lo;
                        if(net<MinOpening("safety_gate")-.000001)
                        {GateHeld(g,"GATE_TOO_NARROW");continue;}
                        double half=Math.Max(35,Math.Max(Projection(p,u.Left),Projection(q,u.Left)));
                        if(Physical.Blocked(g.A,u,lo,hi,half))
                        {GateHeld(g,"GATE_OBSTRUCTION");continue;}
                        string[] refs=[h.Edge.Id,h2.Edge.Id,..p.Id.Split('+'),..q.Id.Split('+'),..(hinge?.Sources??[])];
                        r.Openings.Add(new($"O{r.Openings.Count+1}",h.Id,"safety_gate",g.A+u*((hi+lo)/2),
                            net,refs.Distinct().ToArray(),Gross:g.Length,Axis:Unoriented(u),Peer:h2.Id,PostAnchors:[p.Center,q.Center]));
                    }
                }
                else
                {
                    foreach(var s in actual)
                    {
                        markings.Add(s.Id);
                        if(veto||marked||anchored||swinging)excludedBorders.Add(s.Id);
                        else islandBorders.Add(s.Id);
                    }
                    plan.Info(veto?"FENCE_TRANSPORT_OR_MARK":device<0?"FENCE_HULL_OR_CLEARANCE":"FENCE_NO_WITNESS");
                    if(plan.Review&&crossing&&!veto&&!marked&&!swinging&&!anchored&&bays.Count<4096)bays.Add(face);
                    if(plan.Review&&plan.Survey!=null&&device>=0&&!veto&&actual.Length==face.Ring.Length&&
                        actual.Length<=128&&jointCells.Count<4096)jointCells.Add(face);
                    if(plan.Review&&device>=0&&!veto&&perimeter.Pattern&&!remote&&supportedIslands.Count==1&&
                        occupiedArea/face.Area is >=.1 and <=.8&&actual.Length==face.Ring.Length&&
                        actual.All(s=>s.Width==0&&plan.Dashed.Contains(s.Id)&&SameDiscipline(s.Id,actual[0].Id))&&
                        actual.Select(s=>s.Id).Distinct().Count()==actual.Length&&
                        GuardOutline(actual) is {Length:>0} outline&&guards.Count<=512)
                        guards.Add(new(face,device,outline));
                    string boundaryId=r.GroupId;
                    r.Local("AMBIGUOUS_ISLAND_EDGE",actual[0].Mid,"fence_ring",actual.Select(e=>e.Id),
                        veto?"transport_or_mark":crossing?"clearance_conflict":remote?"remote_boundary":"weak_boundary");
                    if(plan.Review&&plan.Survey!=null&&boundaryId!=r.GroupId)
                        r.Boundaries.Add(boundaryId,new(actual,marked||rhythm||anchored||swinging,
                            crossing||remote,veto));
                }
                continue;
            }
            var insideColumns=colIx.Query(face.Bounds).Count(c=>face.Inside(c.Shape.Center));
            bool enclosing=insideColumns>=4 || face.Ring.Any(e=>e.Id[0]=='~'&&Hinge(e.A,e.B,60)!=null);
            if(!room&&!enclosing)
            {
                if(face.Area>=4e6 && face.Area*2/face.Ring.Sum(e=>e.Length)>550)
                {
                    // A small unannotated cell in an established column grid
                    // without apertures or physical width is weak linework.
                    // Isolated anonymous buildings and safety conflicts stay red.
                    if(r.Columns.Count>=4&&insideColumns==0&&face.Area<=25e6&&
                        actual.Length==face.Ring.Length&&labels.Length==0&&
                        actual.All(s=>s.Width==0&&s.Length<=8000)&&
                        !postIx.Query(face.Bounds.Grow(120)).Any()&&
                        !arcPoints[0].Query(face.Bounds.Grow(150)).Any())
                        plan.Info("UNLABELED_CLOSED_FACE");
                    else r.Local("UNLABELED_CLOSED_FACE",actual[0].Mid,sources:actual.Select(e=>e.Id));
                }
                continue;
            }
            if(face.Area*2/face.Ring.Sum(e=>e.Length)<=550) continue;
            foreach(var e in actual) roomEdges.Add(e.Id);
            rooms.Add((face,room?"single_line_room":"single_line_envelope"));
        }
        ReviewGuardCells(guards);
        ReviewDividers(bays,islandIx);
    }

    bool ArcVisit()
    {
        if(++arcLookups<=1_000_000) return true;
        if(arcLookups==1_000_001) plan.Info("HINGE_BUDGET");
        return false;
    }

    bool ArcNear(V p)
    {
        arcLookups=0;
        foreach(var tree in arcPoints)
        foreach(var a in tree.Query(Box.Of(p,p).Grow(350)))
        {
            if(!ArcVisit()) return false;
            if(a.Center.Distance(p)<350||a.End1.Distance(p)<350||a.End2.Distance(p)<350) return true;
        }
        return false;
    }

    sealed record HingeProof(string[] Sources);

    HingeProof? Hinge(V p,V q,double radius,bool framed=false)
    {
        arcLookups=0;
        double gap=p.Distance(q);
        if(gap<1)return null;
        V axis=(q-p).Unit,mid=(p+q)*.5;
        double tol=framed?2:30;
        List<(Sweep arc,bool left,V tip,double rise)> leaves=[];
        foreach(var (a,b) in new[]{(p,q),(q,p)})
        foreach(var sweep in arcPoints[0].Query(Box.Of(a,a).Grow(radius)))
        {
            if(!ArcVisit()) return null;
            if(sweep.Center.Distance(a)>radius)continue;
            V Delta(V point)=>point-sweep.Center;
            double Along(V point)=>Math.Abs((point-a).Dot(axis));
            if(Math.Abs(gap-sweep.Radius)<=tol &&
                Math.Min(sweep.End1.Distance(b),sweep.End2.Distance(b))<=radius &&
                (!framed || Along(sweep.Center)<=2 &&
                    Math.Min(Math.Abs((sweep.End1-b).Dot(axis)),Math.Abs((sweep.End2-b).Dot(axis)))<=2))
                return new([sweep.Id]);
            if(gap<800 || Math.Abs(2*sweep.Radius-gap)>12 || Along(sweep.Center)>5 ||
                Math.Abs((sweep.Center-a).Cross(axis))>Math.Min(radius,140))continue;
            foreach(var (tip,free) in new[]{(sweep.End1,sweep.End2),(sweep.End2,sweep.End1)})
            {
                if(Math.Abs((tip-mid).Dot(axis))>5 || Math.Abs(Delta(tip).Cross(axis))>5 ||
                    Math.Abs(Delta(free).Dot(axis))>5)continue;
                double rise=Delta(free).Dot(axis.Left);
                if(Math.Abs(Math.Abs(rise)-sweep.Radius)>5)continue;
                if(leaves.Count>=64){plan.Info("DOUBLE_HINGE_CAP");return null;}
                leaves.Add((sweep,a==p,tip,rise));
            }
        }
        HingeProof? pair=null;
        foreach(var x in leaves.Where(l=>l.left))
        foreach(var y in leaves.Where(l=>!l.left))
        {
            if(x.arc.Id==y.arc.Id||x.rise*y.rise<=0||x.tip.Distance(y.tip)>5||
                Math.Abs(x.arc.Radius-y.arc.Radius)>5)continue;
            if(pair!=null)return null; // two incompatible pairs at one aperture
            pair=new([x.arc.Id,y.arc.Id]);
        }
        return pair;
    }
}
