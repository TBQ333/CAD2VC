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

        foreach(var w in r.Walls)
        foreach(var (a,u) in new[]{(w.Edge.A,w.Edge.U*(-1)),(w.Edge.B,w.Edge.U)})
        {
            int work=0;
            Result.Wall? next=null;
            double gross=5001;
            foreach(var other in walls.Query(Box.Of(a,a+u*5000).Grow(30)))
            {
                if(++work>65536) {Hold(a,"GAP_BUDGET");break;}
                if(w==other||Math.Abs(u.Cross(other.Edge.U))>.001) continue;
                foreach(var b in new[]{other.Edge.A,other.Edge.B})
                {
                    var d=b-a;
                    double t=d.Dot(u);
                    if(t<100||Math.Abs(d.Cross(u))>2||t>=gross) continue;
                    gross=t; next=other;
                }
            }
            if(work>65536||next==null||gross>5000||used.Contains((next.Id,w.Id))) continue;
            used.Add((w.Id,next.Id));
            var b2=a+u*gross;
            var mid=(a+b2)*.5;
            var normal=u.Left;
            double half=Math.Max(w.Edge.Width,next.Edge.Width)/2;
            var arc=Hinge(a,b2,half+10);
            var labels=words.Query(Box.Of(mid,mid).Grow(120)).Where(t=>t.Opening!=null&&t.At.Distance(mid)<=120).Take(3).ToArray();
            if(arc==null&&labels.Length==0) continue;
            if(labels.Length>1||(arc!=null&&labels.Length>0)) {r.Local("OPENING_MARK_CONFLICT",mid);continue;}
            var mark=labels.Length==1?labels[0]:null;
            string kind=arc!=null?"swing_door":mark!.Opening!;
            if(gross<MinOpening(kind)-.000001) {r.Local("OPENING_TOO_NARROW",mid);continue;}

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
            if(Physical.Blocked(a,u,0,gross,half,glass?glazing.Select(x=>x.Id).ToHashSet():null))
            {r.Local("APERTURE_OBSTRUCTION",mid);continue;}
            if(mark!=null&&(jambA.Count==0||jambB.Count==0)) {r.Local("MISSING_JAMBS",mid);continue;}
            if(kind=="window"&&!glass) {r.Local("MISSING_WINDOW_SECTION",mid);continue;}
            // Net lateral geometric gap with no measured incursion. Verify
            // boundaries independently of the guessed 3D height.
            string[] refs=[..w.Sources,..next.Sources,
                ..jambA.Select(x=>x.Id),..jambB.Select(x=>x.Id),..glazing.Select(x=>x.Id),
                arc?.Id??mark!.Id];
            r.Openings.Add(new($"O{r.Openings.Count+1}",w.Id,kind,mid,gross,refs.Distinct().ToArray(),
                Gross:gross,Sill:mark?.Sill??0,Height:mark?.Height,Axis:Unoriented(u),Peer:next.Id));
        }
    }

}
