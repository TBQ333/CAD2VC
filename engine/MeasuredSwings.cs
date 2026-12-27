namespace Cad2Vc;

internal sealed partial class Spatial
{
    // The rotation centre of an open door is often halfway through the
    // drawn leaf. Measure the entire symbol, not just the quarter arc.
    sealed record Leaf(Sweep Arc,V Jamb,V Closed,V Across,V Open,string[] Lines);
    sealed record Swing(Seg Span,Seg StartJamb,Seg EndJamb,Leaf[] Leaves)
    {
        internal Result.ReservedSwing Motion {get;}=new(
            Assembly3dGeometry.Rect(Span.A,Span.B,Span.Width),
            Leaves.Select(l=>new LeafSector(l.Arc.Center,l.Across,l.Open,l.Arc.Radius)).ToArray());
    }
    readonly List<Swing> measuredSwings=[];
    readonly HashSet<string> leafStrokes=new(StringComparer.Ordinal);
    Index<Swing>? swingIndex;
    Index<Leaf>? leafSymbols;
    static bool Parallel(Seg s,V u)=>Math.Abs(s.U.Cross(u))<.0001;
    // Some symbols pivot on the corner of the leaf rather than its
    // centre. Require two full leaf sides, a heel, and both wall returns.
    void CornerSwings(Index<Seg> lines)
    {
        if(plan.OpeningLines.Count==0)return;
        int work=0;
        foreach(var arc in plan.Arcs)
        {
            if(arc.Radius is <800 or >2000||!plan.OpeningLines.Contains(arc.Id))continue;
            var local=lines.Query(Box.Of(arc.Center,arc.Center).Grow(arc.Radius+550)).Take(1025).ToArray();
            if((work+=local.Length)>500000)return;
            if(local.Length>1024)continue;
            var symbols=local.Where(e=>plan.OpeningLines.Contains(e.Id)&&SameDiscipline(e.Id,arc.Id)).ToArray();
            foreach(var (tip,open) in new[]{(arc.End1,arc.End2),(arc.End2,arc.End1)})
            {
                V c=arc.Center,u=(tip-c).Unit,v=(open-c).Unit;
                if(Math.Abs(u.Dot(v))>.00001)continue;
                Seg? Match(V a,V b)
                {
                    var hit=symbols.Where(e=>e.A.Distance(a)<.05&&e.B.Distance(b)<.05||
                        e.B.Distance(a)<.05&&e.A.Distance(b)<.05).Take(2).ToArray();
                    return hit.Length==1?hit[0]:null;
                }
                var heels=symbols.Where(e=>Parallel(e,u)&&e.Length is >=15 and <=80&&
                    Math.Min(e.A.Distance(c),e.B.Distance(c))<.05&&(e.Mid-c).Dot(u)>0).ToArray();
                if(heels.Length!=1||Match(c,open) is not {} side||
                    Match(c+u*heels[0].Length,open+u*heels[0].Length) is not {} inner)continue;
                var starts=symbols.Where(e=>Parallel(e,v)&&e.Length is >=80 and <=550&&
                    Math.Min(e.A.Distance(c),e.B.Distance(c))<.05&&(e.Mid-c).Dot(v)<0).ToArray();
                if(starts.Length!=1||Match(tip,tip-v*starts[0].Length) is not {} end)continue;
                var start=starts[0];
                bool Backed(Seg jamb,V dir)=>new[]{jamb.A,jamb.B}.All(p=>local.Any(e=>
                    !plan.NonWallIds.Contains(e.Id)&&Parallel(e,dir)&&e.Length>=80&&
                    (e.A.Distance(p)<.05||e.B.Distance(p)<.05)&&(e.Mid-p).Dot(dir)>0));
                if(!Backed(start,u*(-1))||!Backed(end,u))continue;
                Seg span=new(start.Mid,end.Mid,arc.Id,start.Length);
                string[] ids=[side.Id,inner.Id,heels[0].Id];
                if(words.Query(span.Box.Grow(span.Width)).Any(l=>l.Transport||l.Mark||l.Opening!=null)||
                    Physical.Blocked(span.A,u,0,span.Length,span.Width*.5,ids.ToHashSet()))continue;
                measuredSwings.Add(new(span,start,end,[new(arc,c,tip,u,v,ids)]));
                leafStrokes.UnionWith(ids);
                plan.Info("CORNER_SWING");
                break;
            }
        }
    }

    void MeasureSwingSymbols()
    {
        if(plan.Arcs.Count==0)return;
        var lines=new Index<Seg>(plan.Edges.Where(e=>e.Width==0),e=>e.Box);
        List<Leaf> found=[];
        int visits=0;
        foreach(var arc in plan.Arcs)
        {
            if(arc.Radius is <350 or >5000)continue;
            foreach(var (closed,opened) in new[]{(arc.End1,arc.End2),(arc.End2,arc.End1)})
            {
                V u=(closed-arc.Center).Unit,v=u.Left;
                if(v.Dot(opened-arc.Center)<0)v=v*(-1);
                List<(Seg Line,double Side,V Foot,V Tip)> sides=[];
                var search=Box.Of(arc.Center,arc.Center).Grow(90);
                foreach(var line in lines.Query(search))
                {
                    if(++visits>2_000_000){plan.Info("LEAF_PROBE_BUDGET");return;}
                    if(!Parallel(line,v))continue;
                    var (a,b)=line.D.Dot(v)>0?(line.A,line.B):(line.B,line.A);
                    double side=(a-arc.Center).Dot(u);
                    if(Math.Abs(side) is <6 or >80 || Math.Abs((a-arc.Center).Dot(v))>1 ||
                       Math.Abs((b-arc.Center).Dot(v)-arc.Radius)>3)continue;
                    sides.Add((line,side,a,b));
                    if(sides.Count>12)break;
                }
                if(sides.Count is <2 or >12)continue;
                // Two coincident INSERTs may differ by a few floating point
                // units after rotation. Combine only two complete, matching
                // leaf symbols in sibling scopes. A loose extra stroke still
                // vetoes the opening. No material is removed from Clearance.
                string[] retraced=[];
                if(sides.Count==4&&Scope(arc.Id).Length>0)
                {
                    var scope=Scope(arc.Id);
                    var local=sides.Where(x=>Scope(x.Line.Id)==scope).ToArray();
                    var copy=sides.Where(x=>Scope(x.Line.Id)!=scope).ToArray();
                    const double tiny=.00001;
                    if(local.Length==2&&copy.Length==2&&Scope(copy[0].Line.Id)==Scope(copy[1].Line.Id)&&
                        Scope(scope)==Scope(Scope(copy[0].Line.Id))&&local.All(a=>copy.Count(b=>
                            a.Foot.Distance(b.Foot)<tiny&&a.Tip.Distance(b.Tip)<tiny&&
                            Surface(a.Line.Id)==Surface(b.Line.Id))==1))
                    {
                        var other=arcPoints[0].Query(Box.Of(arc.Center,arc.Center).Grow(tiny)).Take(33).ToArray();
                        if(other.Length<=32&&other.Any(e=>Scope(e.Id)==Scope(copy[0].Line.Id)&&
                            e.Center.Distance(arc.Center)<tiny&&Math.Abs(e.Radius-arc.Radius)<tiny&&
                            e.End1.Distance(arc.End1)<tiny&&e.End2.Distance(arc.End2)<tiny))
                        {
                            if(string.CompareOrdinal(scope,Scope(copy[0].Line.Id))>0)continue;
                            sides=local.ToList();
                            retraced=copy.Select(e=>e.Line.Id).ToArray();
                        }
                    }
                }

                var fits=(from a in sides where a.Side<0
                    from b in sides where b.Side>0&&Math.Abs(a.Side+b.Side)<1&&
                        Math.Min(a.Tip.Distance(opened),b.Tip.Distance(opened))<3
                    select (a,b)).Take(2).ToArray();
                if(fits.Length!=1)continue;
                var (outer,inner)=fits[0];
                List<string> ids=[outer.Line.Id,inner.Line.Id,..retraced];
                foreach(var (p,q) in new[]{(outer.Foot,inner.Foot),(outer.Tip,inner.Tip)})
                foreach(var line in lines.Query(Box.Of(p,q).Grow(.05)))
                {
                    if(++visits>2_000_000){plan.Info("LEAF_PROBE_BUDGET");return;}
                    if(line.A.Distance(p)<.05&&line.B.Distance(q)<.05||
                       line.A.Distance(q)<.05&&line.B.Distance(p)<.05)ids.Add(line.Id);
                }
                found.Add(new(arc,outer.Foot,closed,u,v,ids.Distinct().ToArray()));
            }
        }
        plan.Info("MEASURED_SWING_LEAF",found.Count);
        if(plan.Review&&found.Count!=0)
        {
            // A complete open leaf and closed reference line are not room
            // edges. A coincident longer wall remains in the original index.
            var hinged=new List<Leaf>();
            foreach(var group in found.GroupBy(e=>e.Arc.Id))
            {
                var leaf=group.First();
                if(group.Count()!=1||leaf.Lines.Length<4)continue;
                var inner=leaf.Arc.Center*2-leaf.Jamb;
                var near=lines.Query(Box.Of(inner,inner).Grow(.05)).Take(257).ToArray();
                if((visits+=near.Length)>2_000_000){plan.Info("LEAF_PROBE_BUDGET");break;}
                if(near.Length>256)continue;
                var links=near.Where(e=>Scope(e.Id)==Scope(leaf.Arc.Id)&&
                    (e.A.Distance(inner)<.05&&e.B.Distance(leaf.Closed)<.05||
                     e.B.Distance(inner)<.05&&e.A.Distance(leaf.Closed)<.05)).ToArray();
                if(links.Length!=1)continue;
                var complete=leaf with {Lines=[..leaf.Lines,links[0].Id]};
                hinged.Add(complete);
                leafStrokes.UnionWith(complete.Lines);
            }
            if(hinged.Count!=0)leafSymbols=new(hinged,e=>Box.Of(e.Arc.Center,e.Arc.Center));
        }
        var tips=new Index<Leaf>(found,e=>Box.Of(e.Closed,e.Closed));
        Seg? Jamb(V p,V u)
        {
            var matches=lines.Query(Box.Of(p,p).Grow(2)).Take(513).ToArray();
            if(matches.Length>512)return null;
            var hit=matches.Where(e=>e.Length is >=69.9999 and <=550.0001&&e.Mid.Distance(p)<=1&&
                Math.Abs(e.U.Dot(u))<.0001).OrderBy(e=>e.Mid.Distance(p)).ThenBy(e=>e.Id,StringComparer.Ordinal).ToArray();
            return hit.Length==0||hit.Any(e=>Math.Abs(e.Length-hit[0].Length)>1)?null:hit[0];
        }
        var used=new HashSet<string>();
        foreach(var leaf in found)
        {
            if(used.Contains(leaf.Arc.Id))continue;
            var mates=tips.Query(Box.Of(leaf.Closed,leaf.Closed).Grow(2)).Take(65).ToArray();
            if(mates.Length>64)continue;
            var twins=mates.Where(m=>m.Arc.Id!=leaf.Arc.Id&&m.Across.Dot(leaf.Across)<-.99999&&
                m.Open.Dot(leaf.Open)>.99999&&leaf.Closed.Distance(m.Closed)<2)
                .DistinctBy(m=>(m.Arc.Center,m.Arc.Radius,m.Jamb,m.Closed,m.Open)).ToArray();
            if(twins.Length>1||twins.Length==1&&used.Contains(twins[0].Arc.Id))continue;
            var mate=twins.SingleOrDefault();
            V u=leaf.Across;
            if(Jamb(leaf.Jamb,u) is not {} first||Jamb(mate?.Jamb??leaf.Closed,u) is not {} second||
                Math.Abs(first.Length-second.Length)>1||Math.Abs(first.D.Dot(second.U))<first.Length-.01)continue;
            Seg span=new(first.Mid,second.Mid,leaf.Arc.Id,Math.Min(first.Length,second.Length));
            if(span.Length<MinOpening("swing_door")-1e-6||span.Length>6500||
                Math.Abs(span.D.Cross(u))>Assembly3dGeometry.Tol||span.U.Dot(u)<.99999)continue;
            if(words.Query(span.Box.Grow(span.Width)).Any(l=>l.Transport||l.Mark||l.Opening!=null))continue;
            Leaf[] leaves=mate==null?[leaf]:[leaf,mate];
            var owned=leaves.SelectMany(l=>l.Lines).ToHashSet();
            if(owned.Count>16)continue;
            // Keep the original clearance stream intact for every other
            // query, including this door's jambs and adjacent equipment.
            if(Physical.Blocked(span.A,span.U,0,span.Length,span.Width*.5,owned))
            {
                obstructedSymbols.Add(new(span,first,second,leaves));
                plan.Info("MEASURED_SWING_OBSTRUCTED");continue;
            }
            measuredSwings.Add(new(span,first,second,leaves));
            foreach(var l in leaves)used.Add(l.Arc.Id);
            leafStrokes.UnionWith(owned);
        }
        CornerSwings(lines);
        if(measuredSwings.Count==0)return;
        plan.Info("MEASURED_SWING_CLEAR",measuredSwings.Count);
        swingIndex=new(measuredSwings,s=>s.Span.Box.Grow(s.Span.Width*.5));
        r.DoorMotion=new(measuredSwings.Select(s=>s.Motion),s=>s.Bounds);
        if(plan.Review)foreach(var s in measuredSwings)
        {
            var ids=s.Leaves.SelectMany(l=>l.Lines.Append(l.Arc.Id)).Append(s.StartJamb.Id).Append(s.EndJamb.Id);
            r.MeasuredJambs.Add(new(s.Span,s.Motion,ids.Distinct().ToArray()));
        }
    }

    bool CoversSwing(Seg edge)
    {
        if(swingIndex==null)return false;
        var wall=Assembly3dGeometry.Rect(edge.A,edge.B,edge.Width);
        const double tol=Assembly3dGeometry.Tol;
        foreach(var swing in swingIndex.Query(Box.Around(wall).Grow(tol)))
        {
            var s=swing.Span;
            if(Assembly3dGeometry.Intersects(wall,swing.Motion.Threshold))return true;
            // A sill line along the open edge can pair with a short piece
            // of unrelated linework and form a false wall just OUTSIDE the
            // aperture. Do not erase a crossing wall or a longer partition.
            if(!Parallel(edge,s.U))continue;
            double a=(edge.A-s.A).Dot(s.U),b=(edge.B-s.A).Dot(s.U);
            double distance=Math.Abs((edge.Mid-s.A).Dot(s.U.Left));
            if(Math.Min(a,b)<-tol||Math.Max(a,b)>s.Length+tol||
                Math.Abs(distance-(s.Width+edge.Width)*.5)>tol)continue;
            if(swing.Motion.Sectors.Any(q=>q.Penetrates(wall)))return true;
        }
        return false;
    }

    // A short return can terminate at the open side of a tee. Its
    // supporting partition has a continuous back skin and either two
    // matching side rails or a single side plus a complete outer return.
    readonly Dictionary<string,string> shortJambStyle=new(StringComparer.Ordinal);
    bool BacksReveal(Index<Seg> strokes,Seg jamb,V u,Seg a,Seg b,double length)
    {
        double w=jamb.Length;
        V at=jamb.Mid+u*length;
        var close=strokes.Query(Box.Of(at,at).Grow(w*1.6)).Take(257).ToArray();
        if(close.Length>256)return false;
        var sides=close.Where(s=>Math.Abs(s.U.Dot(u))<.00001&&SameDiscipline(jamb.Id,s.Id)).ToArray();
        bool Covers(V p)=>Covered(sides,p,u.Left,w);
        if(Covers(at))return true;
        if(!facadeModes.ContainsKey(new(Scope(jamb.Id),(int)Math.Round(w)))||
           Scope(a.Id)!=Scope(jamb.Id)||Scope(b.Id)!=Scope(jamb.Id))return false;
        bool spine=Covers(at+u*w);
        int rails=0;
        foreach(int sign in new[]{1,-1})
        {
            var n=u.Left*sign;
            var tip=at+n*(w*.5);
            bool Rail(V t)=>sides.Any(e=>e.Dist(t)<.05&&e.Dist(t+n*w)<.05);
            if(Rail(tip)&&(spine||Rail(tip+u*w))){rails++;continue;}
            // The back skin can be split at the centre line of the tee.
            if(!Covered(close.Where(q=>SameDiscipline(jamb.Id,q.Id)),tip+u*(w*.5),u,w))return false;
        }
        return rails>0;
    }

    // Recover both skins heading away from a measured jamb. Stop at their
    // shared support. A short return needs the same evidence as a long wall.
    void RecoverJambWalls(Dictionary<string,List<Result.Wall>> groups,Func<Seg,bool> veto)
    {
        if(swingIndex==null)return;
        var strokes=new Index<Seg>(plan.Edges.Where(e=>e.Width==0&&!leafStrokes.Contains(e.Id)&&
            !fenceSource.Contains(e.Id)&&!ambiguousIds.Contains(e.Id)),s=>s.Box);
        var byJamb=new HashSet<string>();
        foreach(var door in measuredSwings)
        foreach(var (jamb,u) in new[]{(door.StartJamb,door.Span.U*(-1)),(door.EndJamb,door.Span.U)})
        {
            if(!byJamb.Add(jamb.Id))continue;
            Seg? Face(V p)
            {
                var adjacent=strokes.Query(Box.Of(p,p).Grow(.05)).Take(513).ToArray();
                if(adjacent.Length>512)return null;
                return adjacent.Where(e=>!plan.NonWallIds.Contains(e.Id)&&Parallel(e,u)&&
                    (e.A.Distance(p)<.05&&e.D.Dot(u)>0||e.B.Distance(p)<.05&&e.D.Dot(u)<0))
                    .OrderByDescending(e=>e.Length).ThenBy(e=>e.Id,StringComparer.Ordinal).Select(e=>(Seg?)e).FirstOrDefault();
            }
            if(Face(jamb.A) is not {} left||Face(jamb.B) is not {} right||left.Id==right.Id)continue;
            double length=Math.Min(left.Length,right.Length);
            if(length<Math.Max(60,jamb.Length*.35))
            {
                // Keep a measured short reveal only where it backs onto
                // the full face of a perpendicular partition.
                if(length<Math.Max(40,jamb.Length*.2)-.01||
                    !BacksReveal(strokes,jamb,u,left,right,length))continue;
            }
            Seg edge=new(jamb.Mid,jamb.Mid+u*length,left.Id+"+"+right.Id,jamb.Length);
            if(CoversSwing(edge)||BlocksPassage(edge))continue;
            if(veto(edge))
            {
                // In dense drafting the jamb and the returning wall itself
                // can form a density cluster. Override that proxy only, and
                // only for a fully measured, backed short reveal.
                if(length>=Math.Max(60,jamb.Length*.35)||!facadeModes.ContainsKey(ModeOf(door)))continue;
                var box=edge.Box.Grow(edge.Width*.5+30);var skin=Outline(edge);
                if(words.Query(box).Any(t=>t.Mark||t.Safety||t.Transport||t.Opening!=null)||
                   rooms.Any(f=>f.kind=="forbidden"&&f.face.Inside(edge.Mid))||
                   plan.Devices.Any(b=>b.Touch(box)&&Assembly3dGeometry.Intersects(skin,islandHull.GetValueOrDefault(b)??Hull.Corners(b))))continue;
            }
            var interior=strokes.Query(edge.Box.Grow(jamb.Length*.5+.05)).Take(4097).ToArray();
            if(interior.Length>4096)continue;
            // Multiple glazing tracks continuing inside this band do not
            // become solid simply because there is a door next to them.
            var tracks=new HashSet<int>();
            foreach(var e in interior)
            {
                if(!Parallel(e,u))continue;
                double off=(e.Mid-edge.A).Dot(u.Left);
                if(Math.Abs(off)>=edge.Width*.5-1)continue;
                double a=(e.A-edge.A).Dot(u),b=(e.B-edge.A).Dot(u);
                if(Math.Min(length,Math.Max(a,b))-Math.Max(0,Math.Min(a,b))>=Math.Min(300,length*.8))
                    tracks.Add((int)Math.Round(off));
            }
            if(tracks.Count>2)continue;
            if(tracks.Count==2)
            {
                // A continuous partition with two interior rails can end
                // on an actual jamb. Keep the measured outer skins only.
                // A glazing label or competing material still vetoes it.
                if(!partitionWidths.TryGetValue(Surface(jamb.Id),out var widths)||
                   !widths.Contains((int)Math.Round(jamb.Length))||!SameDiscipline(jamb.Id,left.Id)||
                   !SameDiscipline(jamb.Id,right.Id)||words.Query(edge.Box.Grow(edge.Width)).Any(l=>l.Opening!=null))continue;
                plan.Info("JAMB_MULTILAYER_PARTITION");
            }
            if(length<Math.Max(60,jamb.Length*.35))
            {
                shortJambStyle[edge.Id]=jamb.Id;
                measuredRuns.Add(edge.Id);
            }
            string key="jamb:"+jamb.Id;
            groups[key]=[new("","",edge,"medial_axis_double",[left.Id,right.Id])];
            structural.Add(left.Id);
            structural.Add(right.Id);
            plan.Info("MEASURED_JAMB_SUPPORT");
        }
    }

    void BindMeasuredSwings()
    {
        if(swingIndex==null)return;
        var walls=new Index<Result.Wall>(r.Walls,w=>w.Edge.Box);
        Result.Wall? Host(Seg jamb,V u)
        {
            var hits=walls.Query(Box.Of(jamb.Mid,jamb.Mid).Grow(.1)).Where(w=>
                !w.SourceKind.StartsWith("single",StringComparison.Ordinal)&&
                Math.Abs(w.Edge.Width-jamb.Length)<.1&&Parallel(w.Edge,u)&&
                Math.Min(w.Edge.A.Distance(jamb.Mid),w.Edge.B.Distance(jamb.Mid))<=Assembly3dGeometry.Tol&&
                (w.Edge.Mid-jamb.Mid).Dot(u)>0).Take(2).ToArray();
            return hits.Length==1?hits[0]:null;
        }
        foreach(var s in measuredSwings)
        {
            var gap=s.Span;
            if(Host(s.StartJamb,gap.U*(-1)) is not {} a||Host(s.EndJamb,gap.U) is not {} b||a.Id==b.Id)
            {plan.Info("SWING_HOST_INCOMPLETE");continue;}
            if(r.Openings.Any(o=>o.HostId==a.Id&&o.Peer==b.Id||o.HostId==b.Id&&o.Peer==a.Id))continue;
            var ids=a.Sources.Concat(b.Sources).Append(s.StartJamb.Id).Append(s.EndJamb.Id)
                .Concat(s.Leaves.SelectMany(l=>l.Lines.Append(l.Arc.Id))).Distinct().Take(257).ToArray();
            if(ids.Length>256)continue;
            var id=$"O{r.Openings.Count+1}";
            r.Openings.Add(new(id,a.Id,"swing_door",gap.Mid,gap.Length,ids,
                Gross:gap.Length,Axis:Unoriented(gap.U),Peer:b.Id));
            plan.Info(s.Leaves.Length==2?"DOUBLE_SWING_PAIR":"SINGLE_SWING_LEAF");
        }
    }
}