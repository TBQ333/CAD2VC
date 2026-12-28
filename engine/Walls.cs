namespace Cad2Vc;

internal sealed partial class Spatial
{
    // Analytic two-site signed-distance ridge, clipped to common support.
    // Unlike a raster DT, thickness has no cell-size bias. Width changes are
    // never averaged across disjoint supports on one long datum.
    sealed record Strip(Seg A,Seg B,Seg Axis);

    static Strip? Ridge(Seg a,Seg b)
    {
        if(Math.Abs(a.U.Cross(b.U))>Math.Sin(Math.PI/180)) return null;
        // Clip both measured faces to the same bisector coordinate. An
        // angled rail cannot extend the common interval by its overhang.
        V u=(a.U+(a.U.Dot(b.U)<0?b.U*(-1):b.U)).Unit;
        double x=(b.A-a.A).Dot(u),y=(b.B-a.A).Dot(u);
        double lo=Math.Max(0,Math.Min(x,y)),hi=Math.Min(a.D.Dot(u),Math.Max(x,y));
        if(hi-lo<299.9999) return null;
        V Center(double t,out double thickness)
        {
            V p=a.A+a.U*(t/a.U.Dot(u));
            V q=b.A+b.U*((t-x)/b.U.Dot(u));
            thickness=(q-p).Dot(u.Left);
            return (p+q)*.5;
        }
        V begin=Center(lo,out var h0), end=Center(hi,out var h1);
        double width=Math.Abs((h0+h1)*.5);
        if(h0*h1<=0||Math.Min(Math.Abs(h0),Math.Abs(h1))<79.9999||
            Math.Max(Math.Abs(h0),Math.Abs(h1))>550.0001||
            Math.Abs(h0-h1)>Math.Max(12,.08*width)||hi-lo+1e-4<1.2*width) return null;
        // Preserve byte-stable coordinates for previously accepted parallel
        // rails (the portable archive uses frozen exact blueprints). Only
        // this round-off-equivalent case reuses the prior operation order;
        // measured short piers and genuinely tilted rails still use the
        // tightened two-ended bounds above.
        var direction=a.U;
        if(Math.Abs(direction.Cross(b.U))<=1e-12)
        {
            double ax=(b.A-a.A).Dot(direction),ay=(b.B-a.A).Dot(direction);
            double l=Math.Max(0,Math.Min(ax,ay)),h=Math.Min(a.Length,Math.Max(ax,ay));
            V p=a.A+direction*l,q=a.A+direction*h;
            V n=u.Left,v=b.U.Left;
            double Signed(V point)=>v.Dot(b.A-point)/(v.Dot(n)+direction.Left.Dot(n)*Math.Sign(b.U.Dot(direction)));
            double pHalf=Signed(p),qHalf=Signed(q),originalWidth=Math.Abs(pHalf+qHalf);
            if(h-l>=600&&h-l>=3*originalWidth&&originalWidth is >=79.9999 and <=550.0001&&
                Math.Abs(pHalf-qHalf)<=2.5)
                return new(a,b,new(p+n*pHalf,q+n*qHalf,a.Id+"+"+b.Id,originalWidth));
        }
        return new(a,b,new(begin,end,a.Id+"+"+b.Id,width));
    }

    void Walls()
    {
        bool Structural(Seg e)=>!plan.NonWallIds.Contains(e.Id)&&!muted.Contains(e.Id)&&!fenceSource.Contains(e.Id)&&!leafStrokes.Contains(e.Id)
            && (!markings.Contains(e.Id)||roomEdges.Contains(e.Id));
        var unsafeAreas=new Index<Box>(quarantined.Select(z=>z.Area.Grow(551)),b=>b);
        var strokes=plan.Edges.Where(e=>e.Length>=299.9999&&Structural(e)&&
            (quarantined.Count==0||!unsafeAreas.Query(e.Box).Any())).ToArray();
        var site=new Index<int>(Enumerable.Range(0,strokes.Length),i=>strokes[i].Box);
        var devices=new Index<Box>(islands,b=>b);
        var forbidden=new Index<Face>(rooms.Where(x=>x.kind=="forbidden").Select(x=>x.face),f=>f.Bounds);
        List<Strip> pairs=[];
        var groups=new Dictionary<string,List<Result.Wall>>();
        bool Veto(Seg s)
        {
            if(CoversSwing(s)||BlocksPassage(s))return true;
            V center=s.Mid;
            foreach(var d in devices.Query(Box.Of(center,center).Grow(50.001)))
            {
                if(!islandHull.TryGetValue(d,out var footprint)||Hull.Near(footprint,center,50))return true;
            }
            return words.Query(s.Box.Grow(s.Width/2+30)).Any(t=>
                (t.Transport||t.Mark||t.Opening=="window")&&s.Dist(t.At)<=s.Width/2+30)||
                forbidden.Query(s.Box).Any(face=>face.Inside(s.Mid));
        }
        foreach(var s in plan.Filled)
        {
            if(Veto(s)||NearFrame(s)&&!SupportedStyle(s.Id)) continue;
            groups[s.Id]=[new("","",s,"hatch_solid",[s.Id])];
        }
        var work=new Dictionary<Zone,(int visits,int pairs)>();
        var blocked=new HashSet<Zone>();
        for(int i=0;i<strokes.Length;i++)
        {
            var s=strokes[i];
            if(s.Width!=0)
            {
                if(s.Width is >=80 and <=550&&!Veto(s)&&(!NearFrame(s)||SupportedStyle(s.Id)))
                {
                    groups[s.Id]=[new("","",s,"wide_polyline",[s.Id])];
                    structural.Add(s.Id);
                }
                continue;
            }
            var tile=Zone.At(s.Mid);
            if(blocked.Contains(tile)) continue;
            var cost=work.GetValueOrDefault(tile);
            foreach(var j in site.Query(s.Box.Grow(551)))
            {
                if(j<=i || strokes[j].Width!=0) continue;
                if(++cost.visits>65536 || cost.pairs>=4096)
                {
                    blocked.Add(tile);
                    Hold(s.Mid,"MEDIAL_BUDGET");
                    break;
                }
                var pair=Ridge(s,strokes[j]);
                if(pair==null) continue;
                var axis=pair.Axis;
                if(Veto(axis)) continue;
                if(!EligibleStrip(pair,site,strokes)){plan.Info("UNRELATED_STROKE_PAIR");continue;}
                pairs.Add(pair);
                cost.pairs++;
            }
            work[tile]=cost;
        }
        if(blocked.Count!=0)
        {
            var budgetHolds=new Index<Box>(blocked.Select(z=>z.Area.Grow(551)),b=>b);
            pairs.RemoveAll(p=>budgetHolds.Query(p.A.Box).Any()||budgetHolds.Query(p.B.Box).Any());
        }
        var incident=pairs.SelectMany(p=>new[]{(p.A.Id,p),(p.B.Id,p)}).ToLookup(t=>t.Id,t=>t.p);
        var uncertain=new HashSet<string>();
        var rawRails=plan.Edges.Where(e=>e.Width==0&&e.Length>=.05).ToArray();
        var rawRailIndex=new Index<int>(Enumerable.Range(0,rawRails.Length),i=>rawRails[i].Box);
        var rawRailVeto=RawRailVetoes(pairs,rawRails,rawRailIndex,out var denseSources);
        uncertain.UnionWith(denseSources);
        var exterior=ExteriorRails(pairs,rawRailVeto);
        var exteriorEvidence=new HashSet<string>(StringComparer.Ordinal);

        bool Conflicts(Strip p)
        {
            int conflictWork=0;
            foreach(var s in new[]{p.A,p.B})
            foreach(var other in incident[s.Id])
            {
                if(++conflictWork>2048) {Hold(p.Axis.Mid,"MEDIAL_CONFLICT_BUDGET");return true;}
                if(p==other) continue;
                // A repeated tracing of the same two physical faces is
                // not a third rail. Actual extra tracks still veto the band
                // through RawRailVetoes. Consolidation retains all references.
                if(SameSupport(p.Axis,other.Axis)&&SameSupport(other.Axis,p.Axis))continue;
                var u=p.Axis.U;
                double x=(other.Axis.A-p.Axis.A).Dot(u), y=(other.Axis.B-p.Axis.A).Dot(u);
                if(Math.Min(p.Axis.Length,Math.Max(x,y))-Math.Max(0,Math.Min(x,y))>5) return true;
            }
            return false;
        }
        var network=WallNetwork(pairs,rawRailVeto,Conflicts);
        var joint=ResolveBands(pairs,rawRailVeto,Conflicts,network,strokes,site);
        network.UnionWith(joint);
        var decided=joint.Select(p=>p.Axis.Id).ToHashSet();
        // Preserve the established local conflict IDs and review semantics
        // even when the raw-track precheck vetoes the same candidate earlier.
        // The blocked raw-source set also contains helper rails and is not a
        // substitute for the legacy per-pair diagnostic de-duplication.
        var reportedAmbiguity=new HashSet<string>();
        void ReportConflict(Strip p)
        {
            if(reportedAmbiguity.Add(p.A.Id))
            {
                plan.Info("MULTI_RAIL_WITNESS");
                Hold(p.Axis.Mid,"AMBIGUOUS_MULTI_RAIL",p.A.Id,p.B.Id);
            }
            reportedAmbiguity.Add(p.B.Id);
            uncertain.Add(p.A.Id);uncertain.Add(p.B.Id);
        }
        foreach(var p in pairs)
        {
            if(network.Contains(p))
            {
                exteriorEvidence.Add(p.Axis.Id);
            }
            else if(rawRailVeto.Contains(p))
            {
                if(Conflicts(p))ReportConflict(p);
                uncertain.Add(p.A.Id);uncertain.Add(p.B.Id);
                plan.Info("RAW_RAIL_DENSITY_OR_BUDGET");
                continue;
            }
            else if(exterior.TryGetValue(p,out var bundle))
            {
                if(p!=bundle.Outside)continue;
                foreach(string rail in bundle.Rails) structural.Add(rail);
                exteriorEvidence.Add(p.Axis.Id);
                plan.Info("MULTI_RAIL_EXTERIOR_RESOLVED");
            }
            else if(Conflicts(p))
            {
                ReportConflict(p);
                continue;
            }
            structural.Add(p.A.Id); structural.Add(p.B.Id);
            if(!groups.TryGetValue(p.A.Id,out var members)) groups[p.A.Id]=members=[];
            members.Add(new("","",p.Axis,"medial_axis_double",[p.A.Id,p.B.Id]));
        }
        RecoverJambWalls(groups,Veto);
        TraceBuildingRuns(groups,forbidden,unsafeAreas);
        if(plan.NonWallIds.Count!=0)
            foreach(var members in groups.Values)
                members.RemoveAll(w=>w.Sources.Any(plan.NonWallIds.Contains));
        ConsolidateWallSupports(groups);
        SeparateSetbacks(groups,unsafeAreas,forbidden);
        SeparateReturns(groups,unsafeAreas,forbidden);
        foreach(var members in groups.Values.Where(m=>m.Count>0))
        {
            string id=r.GroupId;
            foreach(var w in members) r.Walls.Add(w with {Id=$"W{r.Walls.Count+1}",GroupId=id});
            r.Groups.Add(new(id,"wall_partition","有宽度的结构候选",members.Count,
                [members[0].SourceKind,"measured_common_support","height_unconfirmed",
                    ..(members.Any(w=>measuredRuns.Contains(w.Edge.Id))?new[]{"anchored_partition_run"}:[]),
                    ..(members.Any(w=>decided.Contains(w.Edge.Id))?new[]{"joint_wall_band"}:[]),
                    ..(members.Any(w=>exteriorEvidence.Contains(w.Edge.Id))?new[]{"exterior_rail_continuity"}:[])],members[0].Edge.Mid));
        }
        HashSet<(V,V)> emitted=[];
        var measured=new Index<Result.Wall>(r.Walls,w=>w.Edge.Box.Grow(w.Edge.Width*.5+.1));
        foreach(var (face,kind) in ConnectedRooms())
        {
            if(kind=="forbidden") continue;
            if(kind=="single_line_envelope"&&face.Ring.Length>16&&
                (face.Ring.Any(e=>e.Length<200)||face.Ring.Any(e=>structural.Contains(e.Id)))&&
                face.Ring.Any(e=>NearFrame(e)&&!SupportedStyle(e.Id)))
            {
                // An enclosed face cut through the building and a series
                // of equipment strokes is not an independent room boundary.
                plan.Info("MIXED_DISCIPLINE_FACE");
                continue;
            }
            string id=r.GroupId;
            int before=r.Walls.Count;
            foreach(var s in face.Ring)
            {
                if(s.Id[0]=='~'||!Structural(s)||structural.Contains(s.Id)||uncertain.Contains(s.Id)||!emitted.Add((s.A,s.B))) continue;
                emitted.Add((s.B,s.A));
                if(measured.Query(s.Box.Grow(.1)).Any(w=>SameSupport(w.Edge,s,true)))
                {plan.Info("WALL_BOUNDARY_ALREADY_MEASURED");continue;}
                r.Walls.Add(new($"W{r.Walls.Count+1}",id,s with {Width=plan.Dimensions.SingleWidth},kind,[s.Id]));
            }
            // Do not extrude the serrated remainder of a face made from
            // door graphics, process symbols or fittings inside a room.
            var fragments=r.Walls.Skip(before).ToArray();
            if(fragments.Length>=4&&face.Ring.Any(s=>structural.Contains(s.Id))&&
               fragments.Count(w=>w.Edge.Length<600)*2>=fragments.Length&&
               fragments.Any(w=>measured.Query(w.Edge.Box.Grow(w.Edge.Width)).Any(m=>
                  Assembly3dGeometry.Intersects(Assembly3dGeometry.Rect(m.Edge.A,m.Edge.B,m.Edge.Width),
                      Assembly3dGeometry.Rect(w.Edge.A,w.Edge.B,w.Edge.Width)))))
            {
                plan.Info("UNSUPPORTED_ROOM_RESIDUE",fragments.Length);
                r.Walls.RemoveRange(before,fragments.Length);
                continue;
            }
            if(r.Walls.Count>before)
                r.Groups.Add(new(id,"wall_loop","闭合房间边界",r.Walls.Count-before,
                    ["bounded_face",kind,"assumed_width_and_height",
                     ..(plan.Review&&kind=="single_line_room"&&fragments.Length>=3&&
                         fragments.Length==face.Ring.Count(s=>s.Id[0]!='~')&&
                         fragments.All(w=>w.Edge.Length>=500)?
                         new[]{"explicit_room_label"}:[])],face.Ring[0].Mid));
        }
        if(blocked.Count==0)
        {
            SymmetricReturns(pairs,rawRailVeto,Veto);
            OfferBackedSections(pairs,Veto);
            OfferSingles(s=>Structural(s)&&!uncertain.Contains(s.Id)&&!unsafeAreas.Query(s.Box).Any()&&!NearFrame(s),Veto);
        }
    }

}
