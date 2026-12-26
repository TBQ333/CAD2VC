namespace Cad2Vc;

internal sealed partial class Spatial
{
    // A second continuous contour can be an apron, roof projection,
    // envelope line or a separate boundary. Its depth is not a wall
    // classification. Look for a setback that repeatedly stacks in front
    // of measured entrances, outside the occupied column frame.
    readonly List<Result.Wall> offsets=[];
    const double Approach=5500;
    sealed record Setback(Result.Wall Wall,bool Dashed,bool OnRim,int Crossings);

    void SeparateSetbacks(Dictionary<string,List<Result.Wall>> groups,Index<Box> unsafeAreas,Index<Face> forbidden)
    {
        if(passageSite==null||facadeModes.Count==0||plan.Dashed.Count<3||confirmedStations.Count<4)return;
        var modes=facadeModes.Keys.Select(m=>m.Parent).ToHashSet(StringComparer.Ordinal);
        var stations=confirmedStations.Select(c=>c.Center).ToArray();
        var frame=new Index<V>(stations,p=>Box.Of(p,p));
        var refused=measuredSwings.Concat(obstructedSymbols).Select(ModeOf).ToHashSet();
        var choices=new Dictionary<PartitionMode,List<Result.Wall>>();
        bool Candidate(Result.Wall w,out PartitionMode key)
        {
            key=default;
            if(w.SourceKind!="medial_axis_double"||w.Sources.Length<2||
               Math.Abs(w.Edge.Width-Math.Round(w.Edge.Width))>.05)return false;
            foreach(string id in w.Sources.Take(2))
            {
                var scope=Scope(id);
                if(!modes.Contains(scope)||w.Sources.Count(s=>Scope(s)==scope)<2)continue;
                key=new(scope,(int)Math.Round(w.Edge.Width));
                return !refused.Contains(key);
            }
            return false;
        }
        foreach(var w in groups.Values.SelectMany(g=>g))
            if(Candidate(w,out var key))
            {
                if(!choices.TryGetValue(key,out var q))choices[key]=q=[];
                q.Add(w);
            }
        int visits=0;
        var defer=new HashSet<Result.Wall>();
        foreach(var (mode,items) in choices)
        {
            bool Broken(Result.Wall w)=>w.Sources.Any(plan.Dashed.Contains);
            if(items.Count<5||items.Count(Broken)<3||items.Count(Broken)*2<items.Count)continue;
            var origins=passages.Where(p=>p.Mode.Parent==mode.Parent).Select(p=>p.Span.Mid).Take(4097).ToArray();
            if(origins.Length is <3 or >4096)continue;
            var region=Box.Around(origins).Grow(Approach*2);
            var sites=frame.Query(region).Take(8193).ToArray();
            if(sites.Length is <4 or >8192)continue;
            var middle=Box.Around(sites).Mid;
            var shell=new List<Setback>();
            var entrances=new List<Seg>();
            foreach(var w in items)
            {
                var s=w.Edge;
                var u=s.U;
                var n=(s.Mid-middle).Dot(u.Left)>0?u.Left:u.Left*(-1);
                // Recesses and annexes make a global convex hull misleading.
                // Only test frame stations over this actual run, in its own
                // basis. An interior bay with columns on both sides is not
                // part of the outer contour.
                if(!region.Touch(s.Box))continue;
                bool near=false,outside=true;
                foreach(var p in frame.Query(s.Box.Grow(Approach*2)))
                {
                    if(++visits>800000){plan.Info("OFFSET_SEARCH_LIMIT");return;}
                    if(s.Dist(p)>Approach*2)continue;
                    near=true;
                    double t=(p-s.A).Dot(u);
                    if(t>=-s.Width&&t<=s.Length+s.Width&&(p-s.A).Dot(n)>=-s.Width*.5)outside=false;
                }
                if(!near)continue;
                int votes=0;
                if(outside)foreach(var gate in passageSite.Query(s.Box.Grow(Approach)))
                {
                    if(++visits>800000){plan.Info("OFFSET_SEARCH_LIMIT");return;}
                    var door=gate.Span;
                    double setback=(s.A-door.Mid).Dot(n);
                    if(gate.Mode.Parent!=mode.Parent||!Parallel(door,u)||setback>Approach||
                       setback<(s.Width+door.Width)*.5+Math.Min(s.Width,door.Width)||
                       Along(s,door,out _,out _)<door.Length*.75)continue;
                    votes++;
                    if(entrances.Count<64&&!entrances.Any(t=>t.Mid.Distance(door.Mid)<Math.Min(t.Length,door.Length)))
                        entrances.Add(door);
                }
                shell.Add(new(w,Broken(w),outside,votes));
            }
            if(entrances.Count<3||shell.Count(x=>x.Crossings>0)<2||
                !shell.Any(x=>x.Dashed&&x.Crossings>0)||
                !entrances.Any(q=>Math.Abs(entrances[0].U.Cross(q.U))>.5||
                    Math.Abs((q.Mid-entrances[0].Mid).Cross(q.U))>Approach*2))continue;

            // Include short perpendicular returns only if connected to an
            // established outer run. Do not let a whole drafting layer vote.
            var rim=new Index<Setback>(shell.Where(t=>t.OnRim),t=>t.Wall.Edge.Box.Grow(mode.Width));
            foreach(var row in shell)
            {
                var s=row.Wall.Edge;
                var local=rim.Query(s.Box.Grow(mode.Width)).Take(129).ToArray();
                if(local.Length>128)continue;
                bool linked=local.Any(t=>t.Wall!=row.Wall&&Hull.Distance(s,t.Wall.Edge)<=mode.Width*1.6);
                if(!row.OnRim&&!linked||!row.Dashed&&!linked&&row.Crossings==0)continue;
                defer.Add(row.Wall);
            }
        }
        if(defer.Count==0)return;
        foreach(var g in groups.Values)g.RemoveAll(defer.Contains);
        plan.Info("OFFSET_BOUNDARY_REVIEW",defer.Count);
        if(!plan.Review)return;
        var family=new HashSet<PartitionMode>();
        foreach(var w in defer)if(Candidate(w,out var k))family.Add(k);
        var runs=defer.ToList();
        // A long run sometimes belongs to a floor face as well. Restore
        // only the measured part connected to the *optional* contour, never
        // a free pair from a different neighbourhood or an automatic wall.
        if(rawRailSite!=null)
        {
            var rim=new Index<Result.Wall>(runs,t=>t.Edge.Box.Grow(t.Edge.Width*1.6));
            bool Forbidden(Seg a)=>a.Length<300||muted.Contains(a.Id)||leafStrokes.Contains(a.Id)||
                fenceSource.Contains(a.Id)||plan.SymbolStrokes.Contains(a.Id)||ambiguousIds.Contains(a.Id)||
                quarantined.Count!=0&&unsafeAreas.Query(a.Box).Any();
            foreach(var a in rawRailStrokes)
            {
                if(!plan.Dashed.Contains(a.Id)||Forbidden(a)||!modes.Contains(Scope(a.Id)))continue;
                foreach(int j in rawRailSite.Query(a.Box.Grow(551)))
                {
                    if(++visits>1200000||runs.Count>=4096){plan.Info("OFFSET_AUXILIARY_LIMIT");return;}
                    var b=rawRailStrokes[j];
                    if(a.Id==b.Id||Scope(a.Id)!=Scope(b.Id)||Forbidden(b)||!Parallel(a,b.U)||
                       !markings.Contains(a.Id)&&!markings.Contains(b.Id)||Ridge(a,b) is not {} pair)continue;
                    var s=pair.Axis;
                    var candidate=new Result.Wall("","",s,"medial_axis_double",[a.Id,b.Id]);
                    if(!Candidate(candidate,out var k)||!family.Contains(k))continue;
                    var prior=rim.Query(s.Box).Take(129).ToArray();
                    if(prior.Length>128||prior.Any(t=>SameSupport(t.Edge,s))||
                        !prior.Any(t=>Hull.Distance(s,t.Edge)<=s.Width*1.6))continue;
                    if(forbidden.Query(s.Box).Any(f=>f.Inside(s.Mid))||
                       words.Query(s.Box.Grow(s.Width)).Any(l=>l.Mark||l.Transport||l.Opening!=null))continue;
                    runs.Add(candidate);
                }
            }
        }
        var extra=new HashSet<string>();
        if(plan.Survey is {} survey&&rawRailSite!=null)
        {
            // Find missed intervals in a learned setback family. Only the original
            // perimeter may act as an anchor, never a previous neural proposal.
            var ix=new Index<Result.Wall>(runs,w=>w.Edge.Box.Grow(w.Edge.Width*2));
            int work=0;
            foreach(var v in survey.Votes.Where(t=>t.Label==0&&t.Score>=.96&&t.Supports>=2&&t.Bars<=2))
            {
                var s=v.Axis;
                if(s.Length<5*s.Width||s.Width<80||s.Width>550||work>300000||extra.Count>=256)continue;
                var around=ix.Query(s.Box).Take(129).ToArray();
                if(around.Length>128||around.Any(w=>SameSupport(w.Edge,s))||
                    !around.Any(w=>Math.Abs(w.Edge.Width-s.Width)<.1&&Hull.Distance(w.Edge,s)<=s.Width*1.6))continue;
                if(forbidden.Query(s.Box).Any(f=>f.Inside(s.Mid))||CoversSwing(s)||
                    words.Query(s.Box.Grow(s.Width)).Any(l=>l.Mark||l.Transport||l.Opening!=null||l.Safety))continue;
                var strokes=rawRailSite.Query(Box.Of(s.Mid,s.Mid).Grow(s.Width*.51)).Take(257).ToArray();
                if((work+=strokes.Length)>300000||strokes.Length>256)continue;
                var skins=strokes.Select(k=>rawRailStrokes[k]).Where(e=>!ambiguousIds.Contains(e.Id)&&
                    !muted.Contains(e.Id)&&!fenceSource.Contains(e.Id)&&!plan.SymbolStrokes.Contains(e.Id)&&
                    !leafStrokes.Contains(e.Id)&&Math.Abs(s.U.Cross(e.U))<.00001&&e.Dist(s.Mid)<s.Width*.5+.05).ToArray();
                if(skins.Length!=2||!SameDiscipline(skins[0].Id,skins[1].Id)||
                    unsafeAreas.Query(s.Box).Any()||Ridge(skins[0],skins[1]) is not {} pair||!SameBand(s,pair.Axis))continue;
                var w=new Result.Wall("","",pair.Axis,"medial_axis_double",[pair.A.Id,pair.B.Id]);
                if(!Candidate(w,out var k)||!family.Contains(k)||!around.Any(t=>Candidate(t,out var other)&&
                    k==other&&Hull.Distance(t.Edge,s)<=s.Width*1.6))continue;
                if(extra.Add(w.Edge.Id))runs.Add(w);
            }
        }
        // Keep approach space in the optional plan too. This clips a
        // projection, not the front or rear wall of a neighbouring room.
        var machines=new Index<Box>(plan.Devices,b=>b);
        var taken=new List<Seg>();
        foreach(var w in runs.OrderBy(w=>extra.Contains(w.Edge.Id)).ThenByDescending(w=>Math.Round(w.Edge.Length,3))
            .ThenBy(w=>w.Edge.Id,StringComparer.Ordinal))
        {
            if(!Candidate(w,out var scope))continue;
            var s=w.Edge;
            List<(double,double)> cuts=[];
            foreach(var g in passageSite.Query(s.Box.Grow(Approach)))
            {
                if(++visits>2000000){plan.Info("OFFSET_CLIP_LIMIT");return;}
                if(g.Mode.Parent!=scope.Parent||!Parallel(g.Span,s.U)||
                    Math.Abs((g.Span.Mid-s.A).Cross(s.U))>Approach||
                    Along(s,g.Span,out double a,out double b)<=.02)continue;
                cuts.Add((a,b));
            }
            foreach(var t in taken)
            {
                if(++visits>2000000){plan.Info("OFFSET_CLIP_LIMIT");return;}
                if(Parallel(t,s.U)&&Math.Abs((s.A-t.A).Cross(s.U))<(s.Width+t.Width)*.5-.02&&
                   Along(s,t,out double a,out double b)>.02)cuts.Add((a,b));
            }
            foreach(var q in Uncovered(s,cuts))
            {
                if(q.Length<Math.Max(q.Width*1.2,300)||BlocksPassage(q))continue;
                var poly=Outline(q);var box=Box.Around(poly);
                if(machines.Query(box).Any(d=>Assembly3dGeometry.Intersects(poly,islandHull.GetValueOrDefault(d)??Hull.Corners(d)))||
                   r.DoorMotion!=null&&r.DoorMotion.Query(box).Any(t=>t.Sectors.Any(l=>l.Penetrates(poly))))continue;
                if(extra.Contains(w.Edge.Id))jointOffsets.Add(q.Id);
                offsets.Add(w with {Edge=q});
                foreach(var id in w.Sources)structural.Add(id);
                taken.Add(q);
            }
        }
    }

    // Add optional contours last so they cannot act as supports for a
    // verified corner, opening, measured grid column or wall.
    readonly HashSet<string> jointOffsets=[];
    void OfferSetbacks()
    {
        if(offsets.Count==0||plan.HasFatalLoss)return;
        var walls=new Index<Seg>(r.Walls.Select(w=>w.Edge),e=>e.Box.Grow(e.Width*.5+.05));
        var solids=new Index<SolidRegion>(plan.Obstructions,o=>o.Bounds);
        var columns=new Index<Section>(r.Columns.Select(c=>c.Shape),ColumnMaterialBounds);
        var rails=new Index<Seg>(r.Fences.Select(f=>f.Edge),e=>e.Box.Grow(150));
        foreach(var w in offsets)
        {
            var s=w.Edge;
            var poly=Outline(s);
            var box=Box.Around(poly).Grow(.05);
            if(r.Groups.Count>=8192||r.Walls.Count>=50000){plan.Info("OFFSET_GROUP_LIMIT");return;}
            if(walls.Query(box).Any(e=>Assembly3dGeometry.Intersects(poly,Outline(e))||
                Assembly3dGeometry.Join(s,e,out _,out _))||solids.Query(box).Any()||columns.Query(box).Any()||
                rails.Query(box).Any())continue;
            bool joint=jointOffsets.Contains(s.Id);
            if(joint)plan.Info("JOINT_OUTLINE");
            string id=r.GroupId;
            r.Walls.Add(w with {Id=$"W{r.Walls.Count+1}",GroupId=id});
            r.Groups.Add(new(id,"wall_partition",joint?"双引擎外侧双线（须确认）":"外侧双线（需确认用途，已留门前）",1,
                ["medial_axis_double","measured_common_support","height_unconfirmed","offset_outline","projected_portal_clear"],s.Mid));
        }
    }
}
