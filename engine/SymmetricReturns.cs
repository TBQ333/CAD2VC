namespace Cad2Vc;

internal sealed partial class Spatial
{
    // A shared centre stroke between two competing strips is not a
    // measured wall on its own. Require matching skins at perpendicular
    // returns. Only offer the actual full section for explicit preview.
    void SymmetricReturns(List<Strip> pairs,HashSet<Strip> veto,Func<Seg,bool> blocked)
    {
        if(r.Walls.Count!=0||plan.HasFatalLoss||pairs.Count is <6 or >4096||
            islands.Count!=0||plan.Devices.Count!=0||plan.Edges.Count>12000)return;
        var byCentre=pairs.Where(p=>!veto.Contains(p)).SelectMany(p=>
            new[]{(axis:p.A,side:p.B),(axis:p.B,side:p.A)}).ToLookup(x=>x.axis,x=>x.side);
        var candidates=new List<(Seg axis,string[] ids)>();
        int visits=0;
        foreach(var row in byCentre)
        {
            var m=row.Key;
            if(row.Count()>24||m.Length<1200||!plan.Dashed.Contains(m.Id))continue;
            var u=m.U;
            double X(V p)=>(p-m.A).Dot(u);
            double Y(Seg s)=>(s.Mid-m.A).Dot(u.Left);
            double Lo(Seg s)=>Math.Min(X(s.A),X(s.B));
            double Hi(Seg s)=>Math.Max(X(s.A),X(s.B));
            var skins=row.Where(s=>Parallel(s,u)&&!plan.Dashed.Contains(s.Id)&&Surface(s.Id)==Surface(m.Id)).ToArray();
            foreach(var a in skins.Where(s=>Y(s)>275))
            foreach(var b in skins.Where(s=>Math.Abs(Y(a)+Y(s))<1))
            {
                double h=Y(a),lo=Math.Max(0,Math.Max(Lo(a),Lo(b))),hi=Math.Min(m.Length,Math.Min(Hi(a),Hi(b)));
                if(hi-lo<3*h)continue;
                var band=new Seg(m.A+u*lo,m.A+u*hi,m.Id,h*2);
                bool extra=false;
                foreach(int i in rawRailSite!.Query(band.Box.Grow(2*h+1)))
                {
                    if(++visits>250000)return;
                    var s=rawRailStrokes[i];
                    if(s!=m&&s!=a&&s!=b&&Parallel(s,u)&&Math.Abs(Y(s))<=2*h+1&&
                       Math.Min(hi,Hi(s))-Math.Max(lo,Lo(s))>h){extra=true;break;}
                }
                if(!extra&&!blocked(band))candidates.Add((band,[a.Id,m.Id,b.Id]));
                if(candidates.Count>512)return;
            }
        }
        var chosen=new List<(Seg axis,string[] ids)>();
        foreach(var (s,ids) in candidates)
        {
            double l=0,rgt=s.Length;
            int joins=0;
            foreach(var (t,_) in candidates)
            {
                if(Math.Abs(s.Width-t.Width)>2||Math.Abs(s.U.Dot(t.U))>.0001)continue;
                double x=(t.A-s.A).Dot(s.U);
                var point=s.A+s.U*x;
                double h=s.Width*.5+1;
                if(t.Dist(point)>h||s.Dist(point)>h)continue;
                if(Math.Min(point.Distance(s.A),point.Distance(s.B))>h&&t.Dist(point)<1)continue;
                joins++;
                l=Math.Min(l,x);rgt=Math.Max(rgt,x);
            }
            var edge=s with {A=s.A+s.U*l,B=s.A+s.U*rgt};
            if(joins>0&&!blocked(edge))chosen.Add((edge,ids));
        }
        if(chosen.Count<4||chosen.Count(c=>Parallel(c.axis,chosen[0].axis.U))<2||
            chosen.Count(c=>Math.Abs(c.axis.U.Dot(chosen[0].axis.U))<.0001)<2)return;
        // Join contiguous measured centres before trimming T intersections.
        // Never fill a gap merely because the thickness is repeated.
        for(int i=0;i<chosen.Count;i++)
        {
            var (axis,ids)=chosen[i];
            for(int j=i+1;j<chosen.Count;j++)
            {
                var (other,src)=chosen[j];
                if(!Parallel(other,axis.U)||Math.Abs(axis.Width-other.Width)>.01||
                    Math.Abs((other.A-axis.A).Cross(axis.U))>.01||Math.Abs((other.B-axis.A).Cross(axis.U))>.01)continue;
                double x=(other.A-axis.A).Dot(axis.U),y=(other.B-axis.A).Dot(axis.U);
                if(Math.Min(x,y)>axis.Length+.01||Math.Max(x,y)<-.01||ids.Length+src.Length>192)continue;
                axis=axis with {A=axis.A+axis.U*Math.Min(0,Math.Min(x,y)),B=axis.A+axis.U*Math.Max(axis.Length,Math.Max(x,y))};
                ids=ids.Concat(src).Distinct().ToArray();
                chosen.RemoveAt(j);
                j=i;
            }
            if(blocked(axis))continue;
            string id=r.GroupId;
            r.Walls.Add(new($"W{r.Walls.Count+1}",id,axis,"symmetric_section",ids));
            r.Groups.Add(new(id,"wall_partition","三线墙，核对总厚及转角",1,
                ["symmetric_section","perpendicular_return","height_unconfirmed"],axis.Mid));
            plan.Info("SYMMETRIC_WALL_REVIEW");
        }
    }
}
