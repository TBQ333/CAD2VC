namespace Cad2Vc;

internal sealed partial class Spatial
{
    // Analytic two-site signed-distance ridge, clipped to common support.
    // Unlike a raster DT, thickness has no cell-size bias. Width changes are
    // never averaged across disjoint supports on one long datum.
    sealed record Strip(Seg A,Seg B,Seg Axis);

    static Strip? Ridge(Seg a,Seg b)
    {
        var u=a.U;
        if(Math.Abs(u.Cross(b.U))>.002) return null;
        double x=(b.A-a.A).Dot(u), y=(b.B-a.A).Dot(u);
        double lo=Math.Max(0,Math.Min(x,y)), hi=Math.Min(a.Length,Math.Max(x,y));
        if(hi-lo<600) return null;
        V p=a.A+u*lo,q=a.A+u*hi;
        V n=(u+(b.U.Dot(u)<0?b.U*(-1):b.U)).Unit.Left;
        V v=b.U.Left;
        double h(V point)=>v.Dot(b.A-point)/(v.Dot(n)+u.Left.Dot(n)*Math.Sign(b.U.Dot(u)));
        double h0=h(p),h1=h(q);
        double width=Math.Abs(h0+h1);
        if(width is <79.9999 or >550.0001 || Math.Abs(h0-h1)>2.5 || hi-lo<3*width) return null;
        return new(a,b,new(p+n*h0,q+n*h1,a.Id+"+"+b.Id,width));
    }

    void Walls()
    {
        bool Structural(Seg e)=>!muted.Contains(e.Id)&&!fenceSource.Contains(e.Id)
            && (!markings.Contains(e.Id)||roomEdges.Contains(e.Id));
        var strokes=plan.Edges.Where(e=>e.Length>=600&&Structural(e)).ToArray();
        var site=new Index<int>(Enumerable.Range(0,strokes.Length),i=>strokes[i].Box);
        var devices=new Index<Box>(islands,b=>b);
        List<Strip> pairs=[];
        var groups=new Dictionary<string,List<Result.Wall>>();
        long visits=0;
        for(int i=0;i<strokes.Length;i++)
        {
            var s=strokes[i];
            if(s.Width!=0)
            {
                if(s.Width is >=80 and <=550)
                {
                    groups[s.Id]=[new("","",s,"wide_polyline",[s.Id])];
                    structural.Add(s.Id);
                }
                continue;
            }
            foreach(var j in site.Query(s.Box.Grow(551)))
            {
                if(j<=i || strokes[j].Width!=0) continue;
                if(++visits>3_000_000 || pairs.Count>120000) { plan.Miss("MEDIAL_BUDGET");return; }
                var pair=Ridge(s,strokes[j]);
                if(pair==null) continue;
                var axis=pair.Axis;
                if(devices.Query(axis.Box.Grow(100)).Any(d=>d.Grow(50).Contains(axis.Mid))) continue;
                if(words.Query(axis.Box.Grow(axis.Width/2+30)).Any(t=>(t.Transport||t.Mark)&&axis.Dist(t.At)<=axis.Width/2+30)) continue;
                pairs.Add(pair);
            }
        }
        var incident=pairs.SelectMany(p=>new[]{(p.A.Id,p),(p.B.Id,p)}).ToLookup(t=>t.Id,t=>t.p);
        var uncertain=new HashSet<string>();
        bool Conflicts(Strip p)
        {
            foreach(var s in new[]{p.A,p.B})
            foreach(var other in incident[s.Id])
            {
                if(p==other) continue;
                var u=p.Axis.U;
                double x=(other.Axis.A-p.Axis.A).Dot(u), y=(other.Axis.B-p.Axis.A).Dot(u);
                if(Math.Min(p.Axis.Length,Math.Max(x,y))-Math.Max(0,Math.Min(x,y))>5) return true;
            }
            return false;
        }
        foreach(var p in pairs)
        {
            if(Conflicts(p))
            {
                if(uncertain.Add(p.A.Id)) r.Warn("AMBIGUOUS_MULTI_RAIL",p.Axis.Mid);
                uncertain.Add(p.B.Id);
                continue;
            }
            structural.Add(p.A.Id); structural.Add(p.B.Id);
            if(!groups.TryGetValue(p.A.Id,out var members)) groups[p.A.Id]=members=[];
            members.Add(new("","",p.Axis,"medial_axis_double",[p.A.Id,p.B.Id]));
        }
        foreach(var members in groups.Values)
        {
            string id=r.GroupId;
            foreach(var w in members) r.Walls.Add(w with {Id=$"W{r.Walls.Count+1}",GroupId=id});
            r.Groups.Add(new(id,"wall_partition","有宽度的结构候选",members.Count,
                [members[0].SourceKind,"measured_common_support","height_unconfirmed"],members[0].Edge.Mid));
        }
        HashSet<(V,V)> emitted=[];
        foreach(var (face,kind) in rooms)
        {
            string id=r.GroupId;
            int before=r.Walls.Count;
            foreach(var s in face.Ring)
            {
                if(s.Id[0]=='~'||!Structural(s)||structural.Contains(s.Id)||uncertain.Contains(s.Id)||!emitted.Add((s.A,s.B))) continue;
                emitted.Add((s.B,s.A));
                r.Walls.Add(new($"W{r.Walls.Count+1}",id,s with {Width=200},kind,[s.Id]));
            }
            if(r.Walls.Count>before)
                r.Groups.Add(new(id,"wall_loop","闭合房间边界",r.Walls.Count-before,
                    ["bounded_face",kind,"assumed_width_and_height"],face.Ring[0].Mid));
        }
    }

    void Gaps()
    {
        var ix=new Index<Result.Wall>(r.Walls,w=>w.Edge.Box);
        HashSet<(string,string)> used=[];
        long lookups=0;
        foreach(var w in r.Walls)
        foreach(var (a,u) in new[]{(w.Edge.A,w.Edge.U*(-1)),(w.Edge.B,w.Edge.U)})
        {
            Result.Wall? next=null;
            double gap=5001;
            foreach(var other in ix.Query(Box.Of(a,a+u*5000).Grow(30)))
            {
                if(++lookups>1_000_000) { plan.Miss("GAP_BUDGET"); return; }
                if(w==other||Math.Abs(u.Cross(other.Edge.U))>.01) continue;
                foreach(var b in new[]{other.Edge.A,other.Edge.B})
                {
                    var d=b-a;
                    if(d.Dot(u)<=0||Math.Abs(d.Cross(u))>5||d.Length>=gap) continue;
                    gap=d.Length; next=other;
                }
            }
            if(next==null||gap is <500 or >5000||used.Contains((next.Id,w.Id))) continue;
            var b2=a+u*gap;
            var arc=Hinge(a,b2,Math.Max(w.Edge.Width,next.Edge.Width)/2+10);
            if(arc==null) continue;
            used.Add((w.Id,next.Id));
            r.Openings.Add(new($"O{r.Openings.Count+1}",w.Id,"swing_door",(a+b2)*.5,gap,[w.Edge.Id,next.Edge.Id,arc.Id]));
        }
    }
}
