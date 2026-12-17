namespace Cad2Vc;

internal sealed partial class Result
{
    Index<V[]>? shutterAccess;

    // A solid equipment envelope at the lip of a loading opening can
    // seal it even without intersecting the threshold itself. Keep half
    // a measured clear span free at each face. This is a local filter
    // on equipment suggestions, not a new wall, door or safety distance.
    internal void ReserveShutterAccess(IEnumerable<Seg> shutters)
    {
        var zones=shutters.Select(s=>Assembly3dGeometry.Rect(s.A,s.B,s.Width+s.Length)).ToArray();
        shutterAccess=zones.Length==0?null:new(zones,p=>Box.Around(p));
    }

    internal bool BlocksShutterAccess(V[] footprint)
    {
        if(shutterAccess==null)return false;
        int checkedZones=0;
        foreach(var zone in shutterAccess.Query(Box.Around(footprint)))
            if(++checkedZones>512||Assembly3dGeometry.Intersects(footprint,zone))return true;
        return false;
    }
}

internal sealed partial class Spatial
{
    // A withheld opening can still be strong negative evidence against
    // extruding a pair of tracing lines across it. No automatic door or
    // lintel follows from such a reservation.
    readonly List<Swing> obstructedSymbols=[];
    readonly record struct PartitionMode(string Parent,int Width);
    readonly Dictionary<PartitionMode,HashSet<ulong>> facadeModes=[];
    sealed record Portal(Seg Span,PartitionMode Mode,string[] Sources,bool Shutter=false);
    readonly List<Portal> passages=[];
    Index<Portal>? passageSite;

    static PartitionMode ModeOf(Swing s)=>new(Scope(s.StartJamb.Id),(int)Math.Round(s.Span.Width));
    static bool InPlan(string id,string parent)
    {
        string direct=Scope(id);
        return direct==parent||parent.Length>0&&Scope(direct)==parent;
    }
    void LearnPassages()
    {
        if(measuredSwings.Count<2)return;
        foreach(var g in measuredSwings.Where(s=>SameDiscipline(s.StartJamb.Id,s.EndJamb.Id)).GroupBy(ModeOf))
        {
            var first=g.First();
            if(!g.Any(s=>s.Span.Mid.Distance(first.Span.Mid)>1))continue;
            facadeModes[g.Key]=g.Select(s=>Surface(s.StartJamb.Id)).ToHashSet();
        }
        if(facadeModes.Count==0)return;
        var known=new HashSet<(V,V)>();
        foreach(var opening in measuredSwings.Concat(obstructedSymbols))
        {
            var mode=ModeOf(opening);
            var q=opening.Span;
            if(!facadeModes.ContainsKey(mode)||!SameDiscipline(opening.StartJamb.Id,opening.EndJamb.Id)||
                known.Contains((q.B,q.A))||!known.Add((q.A,q.B)))continue;
            passages.Add(new(q,mode,[opening.StartJamb.Id,opening.EndJamb.Id]));
        }
        FindShutterSymbols();
        r.ReserveShutterAccess(passages.Where(p=>p.Shutter).Select(p=>p.Span));
        ReserveRadialPassages();
        ReserveRepeatedGaps();
        passageSite=new(passages,p=>p.Span.Box.Grow(p.Span.Width*.5));
    }

    // Two short, evenly inset jamb returns on a paired dashed symbol.
    // The marker must be a thin, closed, authored rectangle, with a
    // real jamb-to-jamb stroke and learned wall depth on the same face.
    // The leaf's nominal box overhangs each reveal and isn't the gap.
    void FindShutterSymbols()
    {
        if(plan.Dashed.Count<2)return;
        var lines=new Index<Seg>(plan.Edges.Where(e=>e.Width==0&&!ambiguousIds.Contains(e.Id)
            &&!leafStrokes.Contains(e.Id)),e=>e.Box);
        const double tol=.05;
        int work=0;
        // An incomplete symbol can reserve space after another instance
        // has established the exact span, inset and wall depth. It cannot
        // teach a style, support a new wall or produce a lintel.
        List<(Portal door,double inset,double gauge)> complete=[],incomplete=[];
        foreach(var line in plan.Edges)
        {
            if(line.Length is <900 or >10500||line.Width!=0||!plan.Dashed.Contains(line.Id)||
                ambiguousIds.Contains(line.Id))continue;
            var u=line.U;
            var hits=lines.Query(line.Box.Grow(120)).Take(513).ToArray();
            if((work+=hits.Length)>1_000_000){plan.Info("PORTAL_SEARCH_LIMIT");return;}
            if(hits.Length>512)continue;
            var sibling=hits.Where(s=>s.Id!=line.Id&&plan.Dashed.Contains(s.Id)&&
                SameDiscipline(line.Id,s.Id)&&Parallel(s,u)&&Math.Abs(s.Length-line.Length)<tol&&
                Math.Abs((s.Mid-line.Mid).Dot(u))<tol&&s.Mid.Distance(line.Mid) is >=20 and <=100).Take(2).ToArray();
            if(sibling.Length!=1)continue;
            var mate=sibling[0];
            var shift=mate.Mid-line.Mid;
            bool Join(V at)=>hits.Any(s=>Scope(line.Id)==Scope(s.Id)&&(
                s.A.Distance(at)<tol&&s.B.Distance(at+shift)<tol||
                s.B.Distance(at)<tol&&s.A.Distance(at+shift)<tol));
            if(!Join(line.A)||!Join(line.B))continue;
            (Seg s,double margin)? Return(V at,V dir)
            {
                var found=new List<(Seg s,double margin)>();
                foreach(var s in hits)
                {
                    if(Math.Abs(s.U.Dot(u))>.00001||s.Length is <59.9999 or >550.0001||
                        !facadeModes.TryGetValue(new(Scope(s.Id),(int)Math.Round(s.Length)),out var layers)||
                        !layers.Contains(Surface(s.Id))||!InPlan(line.Id,Scope(s.Id)))continue;
                    double margin=(s.Mid-at).Dot(dir);
                    if(margin<25||margin>Math.Min(300,line.Length*.08)||s.Dist(at+dir*margin)>tol||
                       (s.Mid-line.A).Dot(shift)>=0)continue;
                    if(found.Any(r=>r.s.Mid.Distance(s.Mid)<tol))continue;
                    found.Add((s,margin));
                    if(found.Count>4)return null;
                }
                // Nearby personnel doors may have a second return on the
                // other side of a pier. Require the measured inset on both.
                return found.Count==1?found[0]:null;
            }
            var left=Return(line.A,u);var right=Return(line.B,u*(-1));
            if(left==null&&right==null)continue;
            if(left==null||right==null)
            {
                var (jamb,margin)=(left??right)!.Value;
                var travel=u*(left==null?-1:1)*(line.Length-2*margin);
                var first=left==null?line.B-u*margin:line.A+u*margin;
                var far=first+travel;
                var connector=hits.FirstOrDefault(s=>s.Width==0&&SameDiscipline(jamb.Id,s.Id)&&
                    (s.A.Distance(first)<tol&&s.B.Distance(far)<tol||s.B.Distance(first)<tol&&s.A.Distance(far)<tol));
                if(connector.Id==null||hits.Any(s=>Math.Abs(s.U.Dot(u))<.00001&&s.Dist(far)<tol))continue;
                var q=new Seg(jamb.Mid,jamb.Mid+travel,line.Id,jamb.Length);
                var mode=new PartitionMode(Scope(jamb.Id),(int)Math.Round(jamb.Length));
                if(!words.Query(q.Box.Grow(q.Width)).Any(l=>l.Mark||l.Transport||l.Opening!=null))
                    incomplete.Add((new(q,mode,[jamb.Id,connector.Id,line.Id,mate.Id],true),margin,shift.Length));
                continue;
            }
            var a=left.Value;var b=right.Value;
            if(Math.Abs(a.margin-b.margin)>tol||!SameDiscipline(a.s.Id,b.s.Id)||
                Math.Abs(a.s.Length-b.s.Length)>tol||Math.Abs((a.s.Mid-b.s.Mid).Cross(u))>tol)continue;
            var span=new Seg(a.s.Mid,b.s.Mid,line.Id,a.s.Length);
            var edge=hits.Where(s=>s.Id!=line.Id&&s.Id!=mate.Id&&s.Width==0&&SameDiscipline(a.s.Id,s.Id)
                &&Parallel(s,u)&&Math.Abs(s.Length-span.Length)<tol&&
                Math.Abs((s.Mid-span.Mid).Dot(u))<tol&&Math.Abs(s.Mid.Distance(span.Mid)-span.Width*.5)<tol).ToArray();
            if(edge.Length==0||words.Query(span.Box.Grow(span.Width)).Any(l=>l.Mark||l.Transport||l.Opening!=null))continue;
            var portal=new Portal(span,new(Scope(a.s.Id),(int)Math.Round(span.Width)),
                [a.s.Id,b.s.Id,line.Id,mate.Id,..edge.Select(s=>s.Id).Take(8)],true);
            passages.Add(portal);
            complete.Add((portal,a.margin,shift.Length));
            plan.Info("PAIRED_DASHED_PORTAL");
        }
        var patterns=complete.ToLookup(p=>(p.door.Mode,Surface(p.door.Span.Id),Math.Round(p.door.Span.Length)));
        foreach(var (door,inset,gauge) in incomplete)
        {
            var q=door.Span;
            if(!patterns[(door.Mode,Surface(q.Id),Math.Round(q.Length))].Take(128).Any(x=>
                Math.Abs(q.Length-x.door.Span.Length)<tol&&Math.Abs(inset-x.inset)<tol&&
                Math.Abs(gauge-x.gauge)<tol&&q.Mid.Distance(x.door.Span.Mid)>q.Length))continue;
            passages.Add(door);
            plan.Info("REPEATED_SHUTTER_RESERVATION");
        }
    }

    // Some drawings omit a door symbol on one copy of a facade. A
    // solitary full-width connector between two identical jamb returns
    // at a recurring measured door span is not a two-sided panel, even
    // when a different long datum passes the opposite face.
    void ReserveRepeatedGaps()
    {
        var spans=measuredSwings.GroupBy(ModeOf).ToDictionary(g=>g.Key,g=>g
            .GroupBy(q=>(int)Math.Round(q.Span.Length))
            .Where(x=>x.Any(q=>q.Span.Mid.Distance(x.First().Span.Mid)>1))
            .Select(x=>x.Key).ToHashSet());
        if(!spans.Values.Any(x=>x.Count!=0))return;
        var jambs=plan.Edges.Where(x=>x.Width==0&&x.Length is >=59.9999 and <=550.0001&&
            !plan.Dashed.Contains(x.Id)&&!leafStrokes.Contains(x.Id)&&!ambiguousIds.Contains(x.Id)).ToArray();
        var index=new Index<Seg>(jambs,e=>e.Box);
        var seen=new Index<Portal>(passages,p=>p.Span.Box.Grow(p.Span.Width));
        var lines=new Index<Seg>(plan.Edges,e=>e.Box);
        int work=0;
        foreach(var edge in plan.Edges)
        {
            if(edge.Width!=0||edge.Length is <799.9999 or >6500||plan.Dashed.Contains(edge.Id)||
                leafStrokes.Contains(edge.Id)||ambiguousIds.Contains(edge.Id))continue;
            string scope=Scope(edge.Id);
            var atStart=index.Query(Box.Of(edge.A,edge.A).Grow(.05)).Take(65).ToArray();
            if((work+=atStart.Length)>500000){plan.Info("PASSAGE_RETURN_LIMIT");return;}
            if(atStart.Length>64)continue;
            bool At(Seg s,V at)=>SameDiscipline(s.Id,edge.Id)&&Math.Abs(s.U.Dot(edge.U))<.00001&&
                Math.Min(s.A.Distance(at),s.B.Distance(at))<.05;
            foreach(var jamb in atStart.Where(s=>At(s,edge.A)))
            {
                var mode=new PartitionMode(scope,(int)Math.Round(jamb.Length));
                if(!facadeModes.ContainsKey(mode)||!spans[mode].Contains((int)Math.Round(edge.Length)))continue;
                var end=jamb.Mid+edge.D;
                var stops=index.Query(Box.Of(end,end).Grow(.05)).Take(65).ToArray();
                if((work+=stops.Length)>500000){plan.Info("PASSAGE_RETURN_LIMIT");return;}
                if(stops.Length>64)continue;
                var peer=stops.FirstOrDefault(t=>t.Mid.Distance(end)<.05&&At(t,edge.B));
                if(peer.Id==null)continue;
                var axis=new Seg(jamb.Mid,peer.Mid,edge.Id,jamb.Length);
                if(seen.Query(axis.Box).Any(x=>x.Span.Mid.Distance(axis.Mid)<.1))continue;
                var otherA=jamb.Mid*2-edge.A;var otherB=peer.Mid*2-edge.B;
                var opposite=lines.Query(Box.Of(otherA,otherA).Grow(.05)).Take(257).ToArray();
                if((work+=opposite.Length)>500000){plan.Info("PASSAGE_RETURN_LIMIT");return;}
                if(opposite.Length>256||opposite.Any(s=>s.A.Distance(otherA)<.05&&s.B.Distance(otherB)<.05||
                    s.B.Distance(otherA)<.05&&s.A.Distance(otherB)<.05))continue;
                passages.Add(new(axis,mode,[jamb.Id,peer.Id,edge.Id]));
                plan.Info("RECURRING_PORTAL_RESERVATION");
            }
        }
    }

    // A central hub and four equal radial strokes, between measured
    // symmetric returns, can mark a revolving entrance. The door diameter
    // is constrained by the jambs; an X alone never cuts a wall.
    void ReserveRadialPassages()
    {
        var hubs=plan.Sections.Where(s=>s.Shape=="circle"&&s.Width is >=40 and <=400).ToArray();
        if(hubs.Length==0)return;
        var ink=new Index<Seg>(plan.Edges.Where(e=>e.Width==0&&!ambiguousIds.Contains(e.Id)&&
            !leafStrokes.Contains(e.Id)&&!fenceSource.Contains(e.Id)),e=>e.Box);
        int work=0;
        foreach(var h in hubs)
        {
            var c=h.Center;
            var local=ink.Query(Box.Of(c,c).Grow(276)).Take(129).ToArray();
            if((work+=local.Length)>500000){plan.Info("RADIAL_SEARCH_LIMIT");return;}
            if(local.Length>128)continue;
            var spokes=local.Where(l=>l.Length is >=450 and <=2500&&Scope(l.Id)==Scope(h.Id)&&
                Math.Abs((l.Mid-c).Cross(l.U))<1&&Math.Abs(l.Dist(c)-h.Width*.5)<1).ToArray();
            if(spokes.Length!=4||spokes.Max(s=>s.Length)-spokes.Min(s=>s.Length)>1||
                spokes.Any(l=>spokes.Count(k=>(k.Mid-c).Unit.Dot((l.Mid-c).Unit)<-.99999)!=1||
                    spokes.Count(k=>Math.Abs(k.U.Dot(l.U))<.001)!=2))continue;
            double radius=h.Width*.5+spokes[0].Length;
            foreach(var line in local)
            {
                if(line.Length<radius*2||line.Length>radius*2.6||Math.Abs((line.Mid-c).Dot(line.U))>.05||
                    Math.Abs((line.Mid-c).Cross(line.U)) is <30 or >275)continue;
                var mode=new PartitionMode(Scope(line.Id),(int)Math.Round(2*line.Mid.Distance(c)));
                if(!facadeModes.ContainsKey(mode)||!InPlan(h.Id,mode.Parent))continue;
                var offset=c-line.Mid;
                Seg Jamb(V end)=>ink.Query(Box.Of(end,end).Grow(.05)).Take(65).FirstOrDefault(s=>
                    SameDiscipline(s.Id,line.Id)&&s.Mid.Distance(end+offset)<.05&&
                    Math.Abs(s.U.Dot(line.U))<.00001&&Math.Abs(s.Length-2*offset.Length)<.05);
                var a=Jamb(line.A);var b=Jamb(line.B);
                if(a.Id==null||b.Id==null)continue;
                var span=new Seg(a.Mid,b.Mid,line.Id,a.Length);
                passages.Add(new(span,mode,[a.Id,b.Id,h.Id,line.Id,..spokes.Select(s=>s.Id)]));
                plan.Info("RADIAL_PORTAL_RESERVATION");
                break;
            }
        }
    }

    static V[] Outline(Seg s)=>Assembly3dGeometry.Rect(s.A,s.B,s.Width);
    bool BlocksPassage(Seg s)
    {
        if(passageSite==null)return false;
        var p=Outline(s);
        foreach(var door in passageSite.Query(Box.Around(p).Grow(.05)))
        {
            var q=door.Span;
            if(Assembly3dGeometry.Intersects(p,Outline(q)))return true;
            // A retraced jamb may have a second, closed polyline exactly
            // filling the exit at the back face. A corridor partition has
            // positive setback, or extends beyond one of these two returns.
            if(Parallel(s,q.U)&&Math.Abs((s.Mid-q.Mid).Dot(q.U))<.05&&
                Math.Abs(s.Length-q.Length)<.05&&
                Math.Abs(Math.Abs((s.Mid-q.A).Cross(q.U))-(s.Width+q.Width)*.5)<.05)return true;
        }
        return false;
    }
}
