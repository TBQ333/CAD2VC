namespace Cad2Vc;

internal sealed partial class Result(Plan plan)
{
    public readonly Plan Source=plan;
    public readonly List<Group> Groups=[];
    public readonly List<Wall> Walls=[];
    public readonly List<Column> Columns=[];
    public readonly List<Fence> Fences=[];
    public readonly List<Opening> Openings=[];
    public readonly List<EquipmentPlacement> Equipment=[];
    public readonly HashSet<string> PreviewPlanClear=[];
    public readonly HashSet<string> StructuralPlanClear=[];
    public readonly HashSet<string> IncompleteFenceRings=[];
    public readonly List<Issue> Issues=[];
    public const string Preview="ASSUMED_PREVIEW", Red="RED_UNRESOLVED";
    public sealed record Group(string Id,string Kind,string Label,int MemberCount,string[] Evidence,V Focus,
        string Status=Preview);
    public sealed record Wall(string Id,string GroupId,Seg Edge,string SourceKind,string[] Sources,string Status=Preview);
    public sealed record Column(string Id,string GroupId,Section Shape,string Status=Preview,bool Embedded=false);
    public sealed record RailSurvey(V[] Stations,string[] Sources);
    public sealed record Fence(string Id,string GroupId,Seg Edge,bool First,bool Last,string? Island,string Status=Preview,
        RailSurvey? Survey=null);
    public sealed record Opening(string Id,string HostId,string Kind,V Center,double Width,string[] Sources,string Status=Preview,double Gross=0,double Sill=0,double? Height=null,V Axis=default,string? Peer=null,V[]? PostAnchors=null);
    public sealed record Issue(string Id,string Code,V Position,string? GroupId,string Severity,string? Detail);
    public void Warn(string code,V point,string? group=null,string severity="RED",string? detail=null)
    {
        if(Issues.Count<4096) Issues.Add(new($"I{Issues.Count+1}",code,point,group,severity,detail));
        else Source.Miss("ISSUE_LIMIT");
    }
    public void Local(string detail,V point,string kind="wall_partition",IEnumerable<string>? sources=null,string? cause=null)
    {
        string group=GroupId;
        if(Groups.Count>=8192) {Source.Miss("GROUP_LIMIT");return;}
        Track(group,sources??[],cause??detail);
        Groups.Add(new(group,kind,"需复核",0,[detail],point,Red));
        Warn("AMBIGUOUS_GEOMETRY",point,group,detail:detail);
    }
    public string GroupId => $"G{Groups.Count+1}";
}

internal sealed partial class Spatial(Plan plan)
{
    readonly Result r=new(plan);
    readonly HashSet<string> muted=[];
    readonly List<Section> posts=[];
    readonly List<Box> islands=[];
    readonly HashSet<string> textureStrokes=new(StringComparer.Ordinal);
    readonly Dictionary<Box,V[]> islandHull=new(plan.DeviceFootprints);
    readonly List<Seg> bridges=[];
    readonly HashSet<string> structural=[];
    readonly HashSet<string> fenceSource=[];
    Clearance? clearanceIndex;
    Clearance Physical => clearanceIndex??=new(plan);
    readonly Index<Label> words=new(plan.Labels,s=>new(s.At,s.At));
    readonly Index<Sweep>[] arcPoints=[new(plan.Arcs,s=>Box.Of(s.Center,s.Center)),
        new(plan.Arcs,s=>Box.Of(s.End1,s.End1)),new(plan.Arcs,s=>Box.Of(s.End2,s.End2))];

    public Result Run()
    {
        foreach(var point in plan.IncompleteBranches) Hold(point,"LOCAL_EXPANSION_LIMIT");
        foreach(var point in plan.UnresolvedInsertCenters) Hold(point,"LOCAL_UNSUPPORTED_INSERT");
        Skeleton();
        IndependentSections();
        int before=muted.Count;
        posts.AddRange(plan.Sections.Where(s=>s.Width is >=30 and <200 && s.Depth is >=30 and <200));
        Columns();
        Density();
        plan.Info("DENSE_STROKE",muted.Count-before);
        MeasureSwingSymbols();
        LearnPartitions();
        LearnPassages();
        if(plan.InferStrokes)plan.Survey=SemanticNet.SurveyPlan(plan);
        RoomsAndFences();
        Walls();
        AttachPerimeterSymbols();
        OpposedReturns();
        EmbeddedColumns();
        r.BindColumnFills();
        ResolveRightAngles();
        ContextJunctions();
        BindMeasuredSwings();
        Gaps();
        Promote();
        CloseMeasuredJunctions();
        RestoreSlidingReturns();
        OfferSetbacks();
        OfferReturns();
        ReviewBoltedRails();
        OfferPairedBays();
        ProposeBends();
        SurveyRim();
        ResolvePanels();
        return r;
    }

    static bool SameFamily(Section a,Section b) =>
        a.Shape==b.Shape && Math.Abs(a.Width-b.Width)<=5 && Math.Abs(a.Depth-b.Depth)<=5;

    static bool ScaledFamily(Section a,Section b) =>
        Math.Max(a.Width,b.Width)<=1.5*Math.Min(a.Width,b.Width) &&
        Math.Max(a.Depth,b.Depth)<=1.5*Math.Min(a.Depth,b.Depth);

    void Columns()
    {
        var candidates=ColumnEnvelopes(plan.Sections.Where(s=>s.Width is >=200 and <=1500 && s.Depth is >=200 and <=1500)
            .OrderBy(s=>s.Center.X).ThenBy(s=>s.Center.Y).ToArray());
        DetectStructuralFrames(candidates);
        var ix=new Index<Section>(candidates,s=>new(s.Center,s.Center));
        var grid=new List<Section>();
        var rejected=new HashSet<Section>();
        foreach(var s in candidates)
        {
            if(confirmedStations.Contains(s))continue;
            if(s.Id.Split('+').Any(competingSymbols.Contains))
            {
                rejected.Add(s);
                continue;
            }
            // Reject dense rack-foot arrays before taking large strides in their sublattice.
            if(ix.Query(Box.Of(s.Center,s.Center).Grow(3000)).Any(t=>t!=s && SameFamily(t,s) && t.Center.Distance(s.Center)<3000))
                rejected.Add(s);
        }
        foreach(var s in candidates)
        {
            if(rejected.Contains(s)) continue;
            if(confirmedStations.Contains(s)) {grid.Add(s);continue;}
            bool Hit(V p)=>ix.Query(Box.Of(p,p).Grow(45)).Any(t=>!rejected.Contains(t)&&ScaledFamily(t,s)&&t.Center.Distance(p)<=45);
            var nearest=ix.Query(Box.Of(s.Center,s.Center).Grow(35000))
                .Where(t=>t!=s && !rejected.Contains(t)&&ScaledFamily(s,t)).Take(1025).ToArray();
            if(nearest.Length>1024) { Hold(s.Center,"GRID_HOTSPOT"); continue; }
            var axes=nearest.Select(t=>t.Center-s.Center).OrderBy(v=>v.Length).Take(14).ToArray();
            // Deterministic lattice hypotheses: two independent axes, a cell
            // witnessed by its fourth corner. No missing column is synthesized.
            bool fit=false;
            foreach(var a in axes)
            {
                foreach(var b in axes)
                {
                    if(Math.Abs(a.Unit.Cross(b.Unit))<.55) continue;
                    if(Hit(s.Center+a+b)) {fit=true;break;}
                }
                if(fit) break;
            }
            if(fit) grid.Add(s);
        }
        // Occupied four-way continuation can use a different profile from
        // its supporting grid. Never backfill a lattice vacancy with a phantom.
        var trusted=grid.ToHashSet();
        foreach(var s in candidates)
        {
            if(rejected.Contains(s)||trusted.Contains(s)) continue;
            var close=ix.Query(Box.Of(s.Center,s.Center).Grow(35000)).Where(trusted.Contains)
                .OrderBy(t=>t.Center.Distance(s.Center)).Take(16).ToArray();
            var lines=close.Where(t=>close.Any(v=>SameFamily(t,v)&&(t.Center+v.Center-s.Center*2).Length<=45))
                .Select(t=>t.Center-s.Center).Where(d=>d.Length>=3000).ToArray();
            if(!lines.Any(u=>lines.Any(v=>Math.Abs(u.Unit.Cross(v.Unit))>=.55))) continue;
            string id=r.GroupId;
            r.Columns.Add(new($"C{r.Columns.Count+1}",id,s));
            r.Groups.Add(new(id,"column_grid","柱网异形截面",1,["paired_axes","mixed_profile"],s.Center));
        }
        // Keep confirmations local to a connected family; do not merge distant buildings.
        var remaining=grid.ToHashSet();
        foreach(var seed in grid)
        {
            if(!remaining.Remove(seed)) continue;
            List<Section> batch=[seed];
            for(int k=0;k<batch.Count;k++)
            {
                var cur=batch[k];
                foreach(var t in ix.Query(Box.Of(cur.Center,cur.Center).Grow(35000)))
                    if(ScaledFamily(cur,t)&&cur.Center.Distance(t.Center)<=35000&&remaining.Remove(t)) batch.Add(t);
            }
            if(batch.Count<4) continue;
            string id=r.GroupId;
            foreach(var s in batch) r.Columns.Add(new($"C{r.Columns.Count+1}",id,s));
            r.Groups.Add(new(id,"column_grid","周期截面柱网",batch.Count,
                ["non_collinear_lattice","occupied_corners","rack_spacing_veto"],seed.Center));
        }
    }

    void Density()
    {
        islands.AddRange(plan.Devices);
        var cols=new Index<Section>(r.Columns.Select(c=>c.Shape),s=>new(s.Center,s.Center));
        bool Protected(Seg e)=>e.Width!=0||muted.Contains(e.Id)||
            e.Length>=300 && (cols.Query(e.Box.Grow(800)).Any()||
                words.Query(e.Box.Grow(600)).Any(t=>t.Opening!=null||t.Safety||t.Room)||
                ArcNear(e.A)||ArcNear(e.B));
        var strokes=plan.Edges.Where(e=>e.Length is >=20 and <1600 && !Protected(e));
        // Spatial density components on 500 mm cells, not raw layer names or global raster.
        var cells=strokes.GroupBy(e=>((long)Math.Floor(e.Mid.X/500),(long)Math.Floor(e.Mid.Y/500)))
            .ToDictionary(g=>g.Key,g=>g.ToArray());
        foreach(var seed in cells.Keys.OrderBy(k=>k.Item1).ThenBy(k=>k.Item2).ToArray())
        {
            if(!cells.Remove(seed,out var first)) continue;
            List<Seg> component=[..first];
            List<(long,long)> queue=[seed];
            for(int k=0;k<queue.Count;k++)
            {
                var (x,y)=queue[k];
                for(long a=x-1;a<=x+1;a++)
                for(long b=y-1;b<=y+1;b++)
                    if(cells.Remove((a,b),out var next)) { queue.Add((a,b)); component.AddRange(next); }
            }
            if(component.Count<12||component.Count<queue.Count*1.3) continue;
            var box=Box.Around(component.SelectMany(e=>new[]{e.A,e.B}));
            if(component.Count>8192 || Math.Max(box.Size.X,box.Size.Y)>20000)
            {
                // Do not turn a connected patch of exploded hatching into a
                // plant-sized machine. Only dense cells lose recognition.
                foreach(var group in component.GroupBy(e=>Zone.At(e.Mid)))
                {
                    if(group.Count()<=96) continue;
                    Hold(group.First().Mid,"LOCAL_DENSITY_CAP");
                    foreach(var e in group) muted.Add(e.Id);
                }
                continue;
            }
            if(Math.Min(box.Size.X,box.Size.Y)<250)
            {
                if(component.Count>=64)
                    foreach(var e in component.Where(e=>e.Length<300)) muted.Add(e.Id);
                continue;
            }
            islands.Add(box);
            islandHull[box]=Hull.Of(component.SelectMany(e=>new[]{e.A,e.B}));
            foreach(var s in component)if(muted.Add(s.Id)&&s.Length>=39.9999)textureStrokes.Add(s.Id);
        }
    }
}
