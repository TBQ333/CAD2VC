namespace Cad2Vc;

internal sealed partial class Spatial
{
    static double MinOpening(string kind)=>kind is "swing_door" or "safety_gate"?800:900;
    static V Unoriented(V u)=>u.X<-.000001 || (Math.Abs(u.X)<=.000001&&u.Y<0)?u*(-1):u;
    static double Projection(Section s,V u)
    {
        if(s.Shape=="circle") return s.Width/2;
        V v=V.Polar(s.Yaw*Math.PI/180);
        return .5*(Math.Abs(u.Dot(v))*s.Width+Math.Abs(u.Cross(v))*s.Depth);
    }

    void Gaps()
    {
        // Below, a wall opening requires an independent swing arc or
        // typed label. Unmarked post gates are solved in RoomsAndFences,
        // before Gaps; this fast path must not govern those gates.
        if(plan.Arcs.Count==0&&!plan.Labels.Any(l=>l.Opening!=null)) return;
        var walls=new Index<Result.Wall>(r.Walls,w=>w.Edge.Box);
        var lines=new Index<Seg>(plan.Edges,e=>e.Box);
        HashSet<(string,string)> used=[];
        foreach(var o in r.Openings)if(o.Peer!=null) {used.Add((o.HostId,o.Peer));used.Add((o.Peer,o.HostId));}

        foreach(var w in r.Walls)
        foreach(var (a,u) in new[]{(w.Edge.A,w.Edge.U*(-1)),(w.Edge.B,w.Edge.U)})
        {
            int work=0;
            Result.Wall? next=null;
            double gross=5001;
            V measuredPeer=default;
            foreach(var other in walls.Query(Box.Of(a,a+u*5000).Grow(30)))
            {
                if(++work>65536) {Hold(a,"GAP_BUDGET");break;}
                if(w==other||Math.Abs(u.Cross(other.Edge.U))>.001) continue;
                foreach(var b in new[]{other.Edge.A,other.Edge.B})
                {
                    var d=b-a;
                    double t=d.Dot(u);
                    if(t<100||Math.Abs(d.Cross(u))>2||t>=gross) continue;
                    gross=t; next=other; measuredPeer=b;
                }
            }
            if(work>65536||next==null||gross>5000||used.Contains((next.Id,w.Id))) continue;
            used.Add((w.Id,next.Id));
            var b2=a+u*gross;
            var mid=(a+b2)*.5;
            var normal=u.Left;
            double half=Math.Max(w.Edge.Width,next.Edge.Width)/2;
            var arc=Hinge(a,b2,half+10);
            double left=0,right=gross;
            string[] frameSources=[];
            // A radius shortfall is not a frame. Require two measured transverse
            // returns spanning the paired wall skins, one at each actual jamb.
            if(arc==null&&gross>=840&&plan.Arcs.Count!=0&&(ArcNear(a)||ArcNear(b2)))
            {
                List<(double t,string id)> leftFrames=[],rightFrames=[];
                foreach(var s in lines.Query(Box.Of(a,b2).Grow(half+20)))
                {
                    if(++work>65536){Hold(a,"GAP_BUDGET");break;}
                    if(s.Width!=0 || Math.Abs(s.U.Dot(u))>1e-5)continue;
                    double t=(s.Mid-a).Dot(u);
                    if(t<-.01||t>gross+.01)continue;
                    double y0=(s.A-a).Dot(normal),y1=(s.B-a).Dot(normal);
                    double depth=(t<gross*.5?w:next).Edge.Width*.5;
                    if(Math.Abs(Math.Min(y0,y1)+depth)>2||Math.Abs(Math.Max(y0,y1)-depth)>2)continue;
                    if(t is >=19.99 and <=120.01)leftFrames.Add((t,s.Id));
                    if(gross-t is >=19.99 and <=120.01)rightFrames.Add((t,s.Id));
                }
                if(work>65536)continue;
                if(leftFrames.Count==1&&rightFrames.Count==1&&leftFrames[0].id!=rightFrames[0].id)
                {
                    double lo=leftFrames[0].t,hi=rightFrames[0].t;
                    if(hi-lo>=800&&gross-(hi-lo) is >=39.99 and <=240.01 &&
                        Hinge(a+u*lo,a+u*hi,half+10,true) is { } fitted)
                    {
                        arc=fitted;left=lo;right=hi;mid=a+u*((lo+hi)*.5);
                        frameSources=[leftFrames[0].id,rightFrames[0].id];
                    }
                }
            }
            var labels=words.Query(Box.Of(mid,mid).Grow(120)).Where(t=>t.Opening!=null&&t.At.Distance(mid)<=120).Take(3).ToArray();
            if(arc==null&&labels.Length==0) continue;
            if(labels.Length>1||(arc!=null&&labels.Length>0)) {r.Local("OPENING_MARK_CONFLICT",mid);continue;}
            var mark=labels.Length==1?labels[0]:null;
            string kind=arc!=null?"swing_door":mark!.Opening!;
            if(right-left<MinOpening(kind)-.000001) {r.Local("OPENING_TOO_NARROW",mid);continue;}

            var jambA=new List<Seg>();var jambB=new List<Seg>();var glazing=new List<Seg>();
            foreach(var s in lines.Query(Box.Of(a,b2).Grow(half+20)))
            {
                if(++work>65536) {Hold(a,"GAP_BUDGET");break;}
                if(s.Width!=0) continue; // a profile is physical material, never a symbolic witness
                double t0=(s.A-a).Dot(u), t1=(s.B-a).Dot(u);
                double y0=(s.A-a).Dot(normal), y1=(s.B-a).Dot(normal);
                double lo=Math.Min(t0,t1),hi=Math.Max(t0,t1);
                if(hi-lo<=.01)
                {
                    if(lo>=-.01&&hi<=.01&&Math.Min(y0,y1)<=-w.Edge.Width/2+.01&&Math.Max(y0,y1)>=w.Edge.Width/2-.01)
                        jambA.Add(s);
                    if(lo>=gross-.01&&hi<=gross+.01&&Math.Min(y0,y1)<=-next.Edge.Width/2+.01&&Math.Max(y0,y1)>=next.Edge.Width/2-.01)
                        jambB.Add(s);
                }
                if(kind=="window" && Math.Abs(lo)<=.01 && Math.Abs(hi-gross)<=.01 &&
                    Math.Abs(y0-y1)<=.01 && Math.Abs(y0)<=Math.Min(w.Edge.Width,next.Edge.Width)*.35)
                    glazing.Add(s);
            }

            if(work>65536) continue;
            bool glass=kind=="window"&&mark!.Sill>0&&glazing.Count==2&&
                Math.Abs((glazing[0].Mid-glazing[1].Mid).Dot(normal))>=5&&
                Math.Abs((glazing[0].Mid+glazing[1].Mid-mid*2).Dot(normal))<=.1;
            if(Physical.Blocked(a,u,left,right,half,glass?glazing.Select(x=>x.Id).ToHashSet():null))
            {r.Local("APERTURE_OBSTRUCTION",mid);continue;}
            if(mark!=null&&(jambA.Count==0||jambB.Count==0)) {r.Local("MISSING_JAMBS",mid);continue;}
            if(kind=="window"&&!glass) {r.Local("MISSING_WINDOW_SECTION",mid);continue;}
            // Net lateral geometric gap with no measured incursion. Verify
            // boundaries independently of the guessed 3D height.
            string[] refs=[..w.Sources,..next.Sources,
                ..jambA.Select(x=>x.Id),..jambB.Select(x=>x.Id),..glazing.Select(x=>x.Id),
                ..frameSources,..(arc?.Sources??new[]{mark!.Id})];
            string id=$"O{r.Openings.Count+1}";
            if(frameSources.Length!=0)
            {
                plan.Info("MEASURED_DOOR_FRAME");
                // 3D lintel must span the actual two wall endpoints; width
                // and midpoint below continue to describe only clear space.
                plan.MeasuredFramedOpenings[id]=new(a,measuredPeer,u);
            }
            if(arc?.Sources.Length==2)plan.Info("DOUBLE_SWING_PAIR");
            r.Openings.Add(new(id,w.Id,kind,mid,right-left,refs.Distinct().ToArray(),
                Gross:gross,Sill:mark?.Sill??0,Height:mark?.Height,Axis:Unoriented(u),Peer:next.Id));
        }
    }

}
