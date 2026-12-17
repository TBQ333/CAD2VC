namespace Cad2Vc;

internal sealed partial class Spatial
{
    sealed record EndRoom(int Row,V Center,V Size,double Gauge,ulong Definition,BaySkin[] Skins);

    // Look for the smaller return of the same enclosure. Its closing face
    // may be part of the already measured end wall. Require a *complete*
    // inner rectangle, three full outer sides and real coverage at the
    // shared side. Neither offset line can be extrapolated into a gap.
    void AdjoiningBays(List<(int Row,Seg Outer,V Inside,ulong Definition)> anchors,
        Index<Seg> ink,Index<int> islandIx)
    {
        if(anchors.Count<4)return;
        const double tol=.05;
        int work=0;
        var candidates=new List<EndRoom>();
        foreach(var (row,outer,inside,definition) in anchors)
        {
            var u=inside*(-1);
            bool Same(Seg s)=>s.Width==0&&!plan.Dashed.Contains(s.Id)&&!ambiguousIds.Contains(s.Id)&&
                !fenceSource.Contains(s.Id)&&Scope(s.Id)==Scope(outer.Id)&&
                (s.Length<60||Surface(s.Id)==Surface(outer.Id));
            Seg? Side(V a,V along,V? end=null)
            {
                Seg? only=null;
                foreach(var s in ink.Query(Box.Of(a,a).Grow(tol)))
                {
                    if(++work>150000)return null;
                    if(!Same(s)||!Parallel(s,along))continue;
                    var edge=s.A.Distance(a)<tol?s:s with {A=s.B,B=s.A};
                    if(edge.A.Distance(a)>tol||edge.U.Dot(along)<.999999||
                        (end is {} b?edge.B.Distance(b)>tol:edge.Length is <1800 or >16000))continue;
                    if(only!=null)return null;
                    only=edge;
                }
                return only;
            }
            foreach(var s in ink.Query(outer.Box.Grow(360)))
            {
                if(++work>150000){plan.Info("END_BAY_SEARCH_LIMIT");return;}
                if(s.Length is <1800 or >16000||!Same(s)||!Parallel(s,outer.U))continue;
                double t=(s.Mid-outer.A).Dot(u);
                if(t<35-tol||t>350+tol)continue;
                var v=s.U;
                var a=s.A-u*t-v*t;
                var b=s.B-u*t+v*t;
                bool Joined(V point)
                {
                    if(outer.Dist(point)<tol)return true;
                    var corner=outer.A.Distance(point)<outer.B.Distance(point)?outer.A:outer.B;
                    return point.Distance(corner)<=t&&Side(corner,(point-corner).Unit,point)!=null;
                }
                if(!Joined(a)||!Joined(b)||Side(a,u) is not {} first||
                    Side(b,u) is not {} last||Math.Abs(first.Length-last.Length)>tol||
                    Side(first.B,v,last.B) is not {} back)continue;
                double width=first.Length;
                var offset=u*(width-2*t);
                if(width<6*t||s.Length<6*t||Side(s.A,u,s.A+offset) is not {} lower||
                    Side(s.B,u,s.B+offset) is not {} upper||
                    Side(lower.B,v,upper.B) is not {} far)continue;
                var bounds=Box.Around(new[]{a,b,first.B,last.B});
                if(words.Query(bounds).Any(w=>w.Mark||w.Transport||w.Safety||w.Room))continue;
                var skins=new BaySkin[]{
                    new(new(a+v*(t/2),first.B+v*(t/2),first.Id,t),[first.Id,lower.Id],false),
                    new(new(b-v*(t/2),last.B-v*(t/2),last.Id,t),[last.Id,upper.Id],false),
                    new(new(s.A-u*(t/2),s.B-u*(t/2),s.Id,t),[s.Id,outer.Id],false),
                    new(new(lower.B+u*(t/2),upper.B+u*(t/2),back.Id,t),[far.Id,back.Id],false)
                };
                candidates.Add(new(row,bounds.Mid,new(width,s.Length+2*t),t,definition,skins));
                break;
            }
        }
        var occupied=baySkins.SelectMany(x=>x.Parts).Select(p=>p.Edge).ToArray();
        var site=new Index<Seg>(occupied,w=>w.Box.Grow(w.Width));
        var accepted=new List<(EndRoom room,Result.Wall[] walls)>();
        foreach(var room in candidates)
        {
            var own=room.Skins.SelectMany(s=>s.Sources).ToHashSet();
            var parts=BayParts(room.Skins.ToList(),own,ink,islandIx,site);
            if(parts.Length>=3)accepted.Add((room,parts));
        }
        foreach(var (room,walls) in accepted)
        {
            // Demand a second, independent occurrence with the same gauge,
            // same measured return size and the same machine family.
            if(!accepted.Any(x=>x.room.Row!=room.Row&&x.room.Definition==room.Definition&&
                x.room.Size.Distance(room.Size)<tol&&Math.Abs(x.room.Gauge-room.Gauge)<tol&&
                x.room.Center.Distance(room.Center)>Math.Max(room.Size.X,room.Size.Y)))continue;
            baySkins.Add((room.Center,walls));
            foreach(var w in walls)fenceSource.UnionWith(w.Sources);
            plan.Info("MEASURED_END_BAY");
        }
    }
}
