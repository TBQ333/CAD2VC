namespace Cad2Vc;

internal sealed partial class Spatial
{
    // An independent seed supplies direction only. A single painted stroke
    // has no measured thickness, so this path is always opt-in preview.
    void OfferSingles(Func<Seg,bool> eligible,Func<Seg,bool> veto)
    {
        if(plan.Survey is not {} survey||plan.HasFatalLoss||plan.PlotReviewOnly||r.Walls.Count<2)return;
        var walls=new Index<Result.Wall>(r.Walls,w=>w.Edge.Box.Grow(w.Edge.Width*.5));
        var reserved=new List<Seg>();
        double width=plan.Dimensions.SingleWidth;
        if(width is <80 or >550)return;
        int work=0;
        foreach(var probe in survey.Independent)
        {
            if(work>120000||reserved.Count>=64||r.Groups.Count>=8192)break;
            var s=probe.Axis;
            if(probe.Prediction.Label!=0||probe.Prediction.Score<.70||s.Length<8*width||
                !eligible(s)||structural.Contains(s.Id)||plan.Dashed.Contains(s.Id))continue;
            double? Seat(V point,V direction)
            {
                double? found=null;
                foreach(var wall in walls.Query(Box.Of(point,point).Grow(width)))
                {
                    if(++work>120000)return null;
                    var h=wall.Edge;
                    if(wall.SourceKind!="medial_axis_double"||wall.Sources.Length!=2||
                        !wall.Sources.All(id=>SameDiscipline(s.Id,id))||
                        Math.Abs(h.U.Dot(direction))>1e-6||h.Width<width*.5||h.Width>width*2)continue;
                    double along=(point-h.A).Dot(h.U);
                    double depth=(h.A-point).Dot(direction)+h.Width*.5;
                    if(along<width*2||along>h.Length-width*2||depth<-.01||depth>h.Width+.01)continue;
                    if(found.HasValue)return null;
                    found=Math.Max(0,depth);
                }
                return found;
            }
            if(Seat(s.A,s.U) is not {} l||Seat(s.B,s.U*(-1)) is not {} h)continue;
            var run=s with {A=s.A+s.U*l,B=s.B-s.U*h,Width=width};
            if(veto(run)||Physical.Blocked(run.A,run.U,0,run.Length,width*.5,new HashSet<string>{s.Id}))continue;
            var rect=Assembly3dGeometry.Rect(run.A,run.B,width);
            bool Intersects(Seg t)=>Assembly3dGeometry.Intersects(rect,Assembly3dGeometry.Rect(t.A,t.B,t.Width));
            if(reserved.Any(Intersects)||walls.Query(Box.Around(rect)).Any(w=>Intersects(w.Edge)))continue;
            string id=r.GroupId;
            r.Walls.Add(new($"W{r.Walls.Count+1}",id,run,"single_supported",[s.Id]));
            r.Groups.Add(new(id,"wall_partition","双端支承的单线墙，需核对",1,
                ["single_supported","assumed_width_and_height"],run.Mid));
            reserved.Add(run);
        }
        if(reserved.Count>0)plan.Info("AI_SINGLE_PREVIEW",reserved.Count);
    }
}
