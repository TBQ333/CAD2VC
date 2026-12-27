namespace Cad2Vc;

internal sealed partial class Spatial
{
    // A short centre stroke inside two longer skins can create two
    // competing half-width pairs. Accept the outer spans only for review,
    // terminating exactly at the inner faces of two transverse hosts.
    void OfferBackedSections(List<Strip> pairs,Func<Seg,bool> veto)
    {
        if(plan.Survey is not {} survey||plan.HasFatalLoss||plan.PlotReviewOnly||
            pairs.Count>100000||r.Walls.Count<2||rawRailSite==null)return;
        var votes=new Index<SemanticNet.Vote>(survey.Votes.Where(q=>q.Context.Label==0&&q.Context.Score>=.97),
            q=>Box.Of(q.Axis.Mid,q.Axis.Mid));
        var walls=new Index<Result.Wall>(r.Walls,w=>w.Edge.Box.Grow(w.Edge.Width*.5));
        int work=0,added=0;
        var reserved=new HashSet<string>();
        foreach(var pair in pairs)
        {
            if(work>250000||added>=128||r.Groups.Count>=8192)break;
            var s=pair.Axis;
            if(s.Length<6*s.Width||!SameDiscipline(pair.A.Id,pair.B.Id)||
                structural.Contains(pair.A.Id)||structural.Contains(pair.B.Id)||
                reserved.Contains(pair.A.Id)||reserved.Contains(pair.B.Id)||
                plan.Dashed.Contains(pair.A.Id)||plan.Dashed.Contains(pair.B.Id)||
                !votes.Query(Box.Of(s.Mid,s.Mid).Grow(.1)).Take(32).Any(v=>SameBand(v.Axis,s)))continue;
            double? Seat(V point,V dir)
            {
                double? seat=null;
                foreach(var w in walls.Query(Box.Of(point,point).Grow(s.Width*1.5)))
                {
                    if(++work>250000)return null;
                    var e=w.Edge;
                    if(w.SourceKind!="medial_axis_double"||w.Sources.Length!=2||
                        !SameDiscipline(pair.A.Id,w.Sources[0])||Math.Abs(e.U.Dot(dir))>1e-7||
                        e.Width<s.Width*.5||e.Width>s.Width*2)continue;
                    double at=(point-e.A).Dot(e.U);
                    double depth=(e.A-point).Dot(dir)+e.Width*.5;
                    if(depth<-.01||depth>e.Width+s.Width||at<s.Width||at>e.Length-s.Width)continue;
                    if(seat!=null)return null;
                    seat=Math.Max(0,depth);
                }
                return seat;
            }
            if(Seat(s.A,s.U) is not {} left||Seat(s.B,s.U*(-1)) is not {} right)continue;
            var run=s with {A=s.A+s.U*left,B=s.B-s.U*right};
            if(run.Length<5*s.Width||veto(run))continue;
            // Require a single centred, strictly internal guide. All other
            // geometry (including short, peeled and filled obstacles) stays.
            string? guide=null;
            foreach(int i in rawRailSite.Query(run.Box.Grow(run.Width*.51)))
            {
                if(++work>250000)return;
                var t=rawRailStrokes[i];
                if(!Parallel(t,s.U)||!SameDiscipline(t.Id,pair.A.Id)||plan.NonWallIds.Contains(t.Id)||
                    Math.Abs((t.Mid-run.Mid).Cross(s.U))>.1||t.Length<run.Length*.4||
                    (t.Mid-run.A).Dot(s.U)-t.Length*.5<run.Width*.25||
                    (run.B-t.Mid).Dot(s.U)-t.Length*.5<run.Width*.25)continue;
                if(guide!=null){guide=null;break;}
                guide=t.Id;
            }
            if(guide==null||Physical.Blocked(run.A,run.U,0,run.Length,run.Width*.5,
                new HashSet<string>{pair.A.Id,pair.B.Id,guide}))continue;
            var rect=Assembly3dGeometry.Rect(run.A,run.B,run.Width);
            bool overlap=false;
            foreach(var w in walls.Query(Box.Around(rect)))
            {
                if(++work>250000)return;
                if(Assembly3dGeometry.Intersects(rect,Assembly3dGeometry.Rect(w.Edge.A,w.Edge.B,w.Edge.Width)))
                {overlap=true;break;}
            }
            if(overlap)continue;
            string group=r.GroupId;
            r.Walls.Add(new($"W{r.Walls.Count+1}",group,run,"backed_section",[pair.A.Id,pair.B.Id,guide]));
            r.Groups.Add(new(group,"wall_partition","双侧支承的多线墙，需核对",1,
                ["backed_section","internal_guide","height_unconfirmed"],run.Mid));
            reserved.Add(pair.A.Id);reserved.Add(pair.B.Id);
            added++;
        }
        plan.Info("CONTEXT_BACKED_PREVIEW",added);
    }

    // A candidate may terminate inside a perpendicular host instead of
    // reaching its centre. Extend only inside measured existing material.
    // A centre gap outside the skin, even a small one, remains untouched.
    void ContextJunctions()
    {
        if(plan.Survey is not {} survey||plan.HasFatalLoss||plan.PlotReviewOnly)return;
        var lookup=new Index<SemanticNet.Vote>(survey.Votes.Where(t=>t.Context.Score>=.92||
            t.Context.Score>=.5&&t.Label==1&&t.Context.Label==1),
            t=>Box.Of(t.Axis.Mid,t.Axis.Mid));
        var original=r.Walls.ToArray();
        var index=new Index<Result.Wall>(original,w=>w.Edge.Box.Grow(w.Edge.Width/2));
        var strokes=new Index<Seg>(plan.Edges,e=>e.Box);
        int budget=300000;
        for(int i=0;i<original.Length;i++)
        {
            if(budget<0)break;
            var wall=original[i];
            var s=wall.Edge;
            if(measuredRuns.Contains(s.Id)||wall.SourceKind!="medial_axis_double"||s.Length<5*s.Width||wall.Sources.Length!=2)continue;
            var vote=lookup.Query(Box.Of(s.Mid,s.Mid).Grow(.1)).Take(32).FirstOrDefault(t=>SameBand(t.Axis,s));
            if(vote==null)continue;
            bool Ambiguous(V p,V dir)
            {
                int continued=0;
                bool through=false;
                foreach(var e in strokes.Query(Box.Of(p,p).Grow(s.Width)))
                {
                    if(--budget<0)return false;
                    if(wall.Sources.Contains(e.Id))continue;
                    if(Parallel(e,dir)&&e.Length>s.Width&&e.Dist(p)<=s.Width&&
                        Math.Abs((e.Mid-p).Cross(dir))<=s.Width*.55&&(e.Mid-p).Dot(dir)>s.Width)
                        continued++;
                    if(Math.Abs(e.U.Dot(dir))<.01&&e.Dist(p)<s.Width&&
                        Math.Min((e.A-p).Dot(dir.Left),(e.B-p).Dot(dir.Left))< -s.Width&&
                        Math.Max((e.A-p).Dot(dir.Left),(e.B-p).Dot(dir.Left))>s.Width)through=true;
                }
                // Two rails continuing together describe a seam. A lone
                // extension at an unsupported end may be a barrier or paint.
                return continued==1&&!through;
            }
            bool HasReturn()
            {
                foreach(var p in new[]{s.A,s.B})
                foreach(var e in strokes.Query(Box.Of(p,p).Grow(s.Width*1.5)))
                {
                    if(--budget<0)return false;
                    if(e.Length>1.5*s.Width&&Math.Abs(e.U.Dot(s.U))<.01&&
                       Math.Min(e.A.Distance(p),e.B.Distance(p))<s.Width*1.5)return true;
                }
                return false;
            }
            if(!SupportedStyle(wall.Sources[0])&&
                (vote.Context.Label==2&&vote.Supports<2&&HasReturn()||
                 vote.Label==1&&vote.Context.Label==1&&vote.Supports<2&&vote.Bars<=2&&HasReturn()||
                 vote.Context.Label is 0 or 1&&vote.Bars<=2&&
                 (Ambiguous(s.A,s.U*(-1))||Ambiguous(s.B,s.U))))
            {
                // Keep the source and the review group. Neither a fence nor
                // an equipment symbol grants permission to build a solid.
                if(contextReview.Add(wall.GroupId))
                    r.Warn("AMBIGUOUS_GEOMETRY",s.Mid,wall.GroupId,detail:"CONTEXT_CLASS_CONFLICT");
                continue;
            }
            if(budget<0)break;
            if(vote.Context.Label!=0||vote.Context.Score<.98||vote.Supports<2||vote.Bars>2)continue;
            V? Anchor(V p,V dir)
            {
                V? found=null;
                foreach(var t in index.Query(Box.Of(p,p).Grow(.01)))
                {
                    if(--budget<0)return null;
                    if(t.Id==wall.Id)continue;
                    var e=t.Edge;
                    if(t.SourceKind!="medial_axis_double"||t.Sources.Length!=2||
                        !SameDiscipline(t.Sources[0],wall.Sources[0])||Math.Abs(dir.Dot(e.U))>1e-6)continue;
                    double distance=(e.A-p).Dot(dir);
                    if(Math.Abs(distance)>e.Width*.5-.01)continue;
                    V at=p+dir*distance;
                    double along=(at-e.A).Dot(e.U);
                    if(along<s.Width||along>e.Length-s.Width)continue;
                    if(found!=null)return null;
                    found=distance>0?at:p;
                }
                return found;
            }
            if(Anchor(s.A,s.U*(-1)) is not {} a||Anchor(s.B,s.U) is not {} b)continue;
            if(a.Distance(s.A)+b.Distance(s.B)<.01)continue;
            var joined=s with {A=a,B=b};
            if(CoversSwing(joined)||BlocksPassage(joined))continue;
            r.Walls[i]=wall with {Edge=joined};
            plan.Info("CONTEXT_EMBEDDED_TEE");
        }
        if(budget<0)plan.Info("CONTEXT_JUNCTION_LIMIT");
        plan.Info("CONTEXT_REVIEW",contextReview.Count);
    }

    readonly HashSet<string> contextReview=[];
}
