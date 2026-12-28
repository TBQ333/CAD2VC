namespace Cad2Vc;

internal sealed partial class Spatial
{
    // A four-hole plate alone might be a machine foot. Require the
    // centered square tube as well as two uninterrupted panel faces
    // bearing on two such tubes. Do not close turns or span missing ink.
    sealed record Foot(V At,V U,double Shaft,double Pitch,double Diameter,string Scope,string[] Holes);
    sealed record Guard(Seg Axis,Foot[] Posts,string[] Sources,bool Repeated);

    void ReviewBoltedRails()
    {
        if(!plan.Review)return;
        const double tol=.03;
        var holes=plan.Sections.Where(p=>p.Shape=="circle"&&p.Width is >=5 and <=28).ToArray();
        if(holes.Length<8)return;
        var holeIx=new Index<Section>(holes,p=>new(p.Center,p.Center),anyOrder:true);
        bool Line(Seg s)=>s.Width==0&&!plan.Dashed.Contains(s.Id)&&!ambiguousIds.Contains(s.Id);
        var shortIx=new Index<Seg>(plan.Edges.Where(s=>s.Length is >=20 and <=105&&Line(s)),s=>s.Box,anyOrder:true);
        var feet=new List<Foot>();
        long work=0;
        bool Limited()
        {
            if(work<3_000_000)return false;
            plan.Info("MOUNT_SEARCH_LIMIT");
            return true;
        }

        foreach(var p in holes)
        {
            if(Limited())return;
            var scope=Scope(p.Id);
            bool Matches(Section q)=>Math.Abs(q.Width-p.Width)<tol&&Scope(q.Id)==scope;
            Section? Hole(V at)
            {
                Section? hit=null;
                foreach(var s in holeIx.Query(Box.Of(at,at).Grow(tol)))
                {
                    if(++work>=3_000_000)return null;
                    if(s.Center.Distance(at)>tol||!Matches(s))continue;
                    if(hit!=null)return null;
                    hit=s;
                }
                return hit;
            }
            foreach(var q in holeIx.Query(Box.Of(p.Center,p.Center).Grow(300)))
            {
                if(++work>=3_000_000)break;
                if(string.CompareOrdinal(q.Id,p.Id)<=0||!Matches(q))continue;
                var half=(q.Center-p.Center)*.5;
                double pitch=half.Length*Math.Sqrt(2);
                if(pitch is <50 or >210||pitch<4*p.Width)continue;
                var center=p.Center+half;
                var j=Hole(center+half.Left);
                if(j==null||string.CompareOrdinal(j.Id,p.Id)<=0)continue;
                var k=Hole(center-half.Left);
                if(k==null||string.CompareOrdinal(k.Id,p.Id)<=0)continue;
                // The four bore centres define a basis even after mirroring.
                var u=(half+half.Left).Unit;
                var sides=new List<(double Width,int Mask)>();
                foreach(var s in shortIx.Query(Box.Of(center,center).Grow(Math.Min(82,pitch))))
                {
                    if(++work>=3_000_000)break;
                    if(Scope(s.Id)!=scope)continue;
                    var d=s.Mid-center;
                    double x=d.Dot(u),y=d.Dot(u.Left);
                    bool horizontal=Math.Abs(s.U.Cross(u))<=1e-5;
                    if(!horizontal&&Math.Abs(s.U.Dot(u))>1e-5)continue;
                    double a=horizontal?y:x,w=2*Math.Abs(a);
                    if(w<28-tol||w>100+tol||w>pitch*.78||s.Length<w*.70||s.Length>w+tol||
                        Math.Abs(horizontal?x:y)>(w-s.Length)*.5+tol)continue;
                    sides.Add((w,(horizontal?1:4)*(a>0?1:2)));
                    if(sides.Count>32)break;
                }
                if(sides.Count is <4 or >32)continue;
                var sizes=sides.Where(a=>sides.Where(b=>Math.Abs(a.Width-b.Width)<tol)
                    .Aggregate(0,(mask,b)=>mask|b.Mask)==15).Select(a=>a.Width).ToArray();
                if(sizes.Length==0||sizes.Max()-sizes.Min()>tol)continue;
                feet.Add(new(center,u,sizes.Average(),pitch,p.Width,scope,[p.Id,q.Id,j.Id,k.Id]));
            }
        }
        if(Limited()||feet.Count<4)return;
        var mountIx=new Index<Foot>(feet,p=>new(p.At,p.At),anyOrder:true);
        static bool Compatible(Foot p,Foot q)=>Math.Abs(p.Shaft-q.Shaft)<tol&&
            Math.Abs(p.Pitch-q.Pitch)<tol&&Math.Abs(p.Diameter-q.Diameter)<tol;
        static bool Oriented(Foot p,V axis)=>Math.Min(Math.Abs(axis.Cross(p.U)),Math.Abs(axis.Dot(p.U)))<1e-5;
        // Limit the search to the ends of authored rails. A last, unused
        // plate beyond a cut panel must not extrapolate its span.
        var faces=new Dictionary<(Foot,Foot,ulong),List<(Seg Line,int Side)>>();
        foreach(var s in plan.Edges)
        {
            if(Limited())return;
            if(s.Length is <200 or >120000||!Line(s)||fenceSource.Contains(s.Id))continue;
            var u=s.U;
            var scope=Scope(s.Id);
            Foot? End(V point,V inward)
            {
                Foot? found=null;
                foreach(var p in mountIx.Query(Box.Of(point,point).Grow(75)))
                {
                    if(++work>=3_000_000)return null;
                    if(p.Scope!=scope&&Scope(p.Scope)!=scope||!Oriented(p,u))continue;
                    var delta=point-p.At;
                    double half=p.Shaft*.5;
                    if(Math.Abs(delta.Dot(inward)-half)>half*.3+tol||
                        Math.Abs(Math.Abs(delta.Cross(u))-half)>tol)continue;
                    if(found!=null)return null;
                    found=p;
                }
                return found;
            }
            var a=End(s.A,u);
            if(a==null)continue;
            var b=End(s.B,u*(-1));
            if(b==null||b==a||!Compatible(a,b)||Math.Abs((b.At-a.At).Cross(u))>tol)continue;
            if(string.CompareOrdinal(b.Holes[0],a.Holes[0])<0)(a,b)=(b,a);
            var key=(a,b,Surface(s.Id));
            if(!faces.TryGetValue(key,out var pair))faces[key]=pair=[];
            if(pair.Count<3)pair.Add((s,Math.Sign((s.Mid-a.At).Cross(b.At-a.At))));
        }

        var rails=new List<Guard>();
        foreach(var ((a,b,_),pair) in faces)
        {
            if(Limited())return;
            if(pair.Count!=2||pair[0].Side*pair[1].Side!=-1||!SameDiscipline(pair[0].Line.Id,pair[1].Line.Id))continue;
            var axis=new Seg(a.At,b.At,pair[0].Line.Id,(a.Shaft+b.Shaft)*.5);
            var path=Scope(axis.Id);
            var list=new List<Foot>();
            bool ambiguous=false;
            foreach(var p in mountIx.Query(axis.Box.Grow(tol)))
            {
                if(++work>=3_000_000||list.Count>=60){ambiguous=true;break;}
                if(axis.Dist(p.At)>tol)continue;
                if(!Compatible(a,p)||!Oriented(p,axis.U)||p.Scope!=path&&Scope(p.Scope)!=path)
                {ambiguous=true;break;}
                list.Add(p);
            }
            if(ambiguous||list.Count<2)continue;
            var located=list.OrderBy(t=>(t.At-a.At).Dot(axis.U)).ToArray();
            var steps=located.Zip(located.Skip(1),(p,q)=>p.At.Distance(q.At)).ToArray();
            double module=steps.Max();
            if(steps.Min()<Math.Max(150,a.Pitch*1.5)||module>2700||
                steps.Skip(1).SkipLast(1).Any(d=>Math.Abs(d-module)>tol))continue;
            bool repeated=module>=450&&steps.Count(d=>Math.Abs(d-module)<=tol)>=2;
            var sources=pair.Select(v=>v.Line.Id).Concat(located.SelectMany(m=>m.Holes)).ToArray();
            rails.Add(new(axis,located,sources,repeated));
        }
        if(Limited()||!rails.Any(x=>x.Repeated))return;
        OfferGuardTurns(rails);
    }

    // Reject an entire unsupported run before assembly. Projecting an
    // off-axis or out-of-range post onto the rail can close a real gap.
    internal static bool SupportedRun(Seg axis,V[] posts)
    {
        if(posts.Length<2||!double.IsFinite(axis.Length)||axis.Length<=0||
            posts[0].Distance(axis.A)>.03||posts[^1].Distance(axis.B)>.03)return false;
        double last=double.NegativeInfinity;
        foreach(var p in posts)
        {
            double t=(p-axis.A).Dot(axis.U);
            if(!double.IsFinite(t)||axis.Dist(p)>.03||t-last<=axis.Width)return false;
            last=t;
        }
        return true;
    }

    void OfferGuardTurns(List<Guard> rails)
    {
        // Each arm must independently have end supports. A perpendicular
        // mate with equal bolt pattern and at least two equal modules
        // distinguishes a turn from rack rows or isolated machine feet.
        var ends=rails.SelectMany(g=>new[]{(g,p:g.Posts[0]),(g,p:g.Posts[^1])});
        var near=new Index<(Guard g,Foot p)>(ends,t=>new(t.p.At,t.p.At));
        var neighbors=rails.ToDictionary(g=>g,_=>new HashSet<Guard>());
        int visits=0;
        foreach(var (g,p) in ends)
        foreach(var (h,q) in near.Query(Box.Of(p.At,p.At).Grow(p.Pitch*2)))
        {
            if(++visits>100000){plan.Info("GUARD_TURN_LIMIT");return;}
            if(g==h||Math.Abs(h.Axis.U.Dot(g.Axis.U))>1e-5||
                Math.Abs(p.Pitch-q.Pitch)>.03||Math.Abs(p.Shaft-q.Shaft)>.03||
                Math.Abs(p.Diameter-q.Diameter)>.03||Surface(g.Axis.Id)!=Surface(h.Axis.Id))continue;
            double gap=p.At.Distance(q.At);
            if(gap<p.Shaft*1.5||gap>p.Pitch*2)continue;
            neighbors[g].Add(h);
        }
        var chosen=new HashSet<Guard>();
        var stations=new Index<Box>(islands,b=>b);
        var used=r.Fences.Select(x=>x.Edge.Id).ToHashSet();
        foreach(var first in rails.Where(g=>g.Repeated))
        {
            if(chosen.Contains(first)||neighbors[first].Count==0)continue;
            var group=new List<Guard>{first};
            chosen.Add(first);
            for(int i=0;i<group.Count;i++)
                foreach(var other in neighbors[group[i]])if(chosen.Add(other))group.Add(other);
            if(group.Count>32||group.Any(g=>!SupportedRun(g.Axis,g.Posts.Select(p=>p.At).ToArray()))||
                group.Any(g=>neighbors[g].Count>2||g.Sources.Any(used.Contains)))continue;
            var area=Box.Around(group.SelectMany(g=>new[]{g.Axis.A,g.Axis.B}));
            // A short return can end well before the middle of its
            // device. Test the inward quadrant of the two rails as well
            // as the enclosed area, without extrapolating either arm.
            bool Station(Box s)
            {
                if(s.Size.X<400||s.Size.Y<400)return false;
                if(area.Contains(s.Mid))return true;
                if(group.Count!=2||!area.Touch(s))return false;
                var a=group[0].Axis;var b=group[1].Axis;
                bool Behind(Seg arm,Seg side)
                {
                    var root=side.Dist(arm.A)<side.Dist(arm.B)?arm.A:arm.B;
                    var direction=(arm.Mid-root).Unit;
                    double along=(s.Mid-root).Dot(direction);
                    double reach=Hull.Corners(s).Max(c=>Math.Abs((c-s.Mid).Dot(direction)));
                    return along>=arm.Width&&along<=arm.Length+Math.Min(1500,reach)&&along-reach<arm.Length;
                }
                return Behind(a,b)&&Behind(b,a);
            }
            if(!stations.Query(area).Any(Station))continue;
            if(r.Groups.Count>=8192||r.Fences.Count+group.Count>50000){plan.Info("GUARD_GROUP_LIMIT");return;}
            var id=r.GroupId;
            foreach(var g in group)
            {
                used.UnionWith(g.Sources);
                var survey=new Result.RailSurvey(g.Posts.Select(p=>p.At).ToArray(),g.Sources);
                r.Fences.Add(new($"F{r.Fences.Count+1}",id,g.Axis,true,true,null,Survey:survey));
            }
            r.Groups.Add(new(id,"fence_ring","立柱隔栏（按图保留开口，须核对输送线）",group.Count,
                ["open_station_divider","measured_post_chain","paired_rail_faces","bolted_returns"],area.Mid));
            plan.Info("BOLTED_GUARD_REVIEW");
        }
    }
}
