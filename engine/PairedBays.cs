namespace Cad2Vc;

internal sealed partial class Spatial
{
    // Complete nested skins have a different interpretation from single
    // work-cell outlines. A row of n cells has n+1 webs, not 2n barriers.
    sealed record BaySkin(Seg Axis,string[] Sources,bool Interior);
    readonly List<(V Focus,Result.Wall[] Parts)> baySkins=[];

    HashSet<string> PairedBays(Cell[] cells,Index<Seg> ink,Index<int> islandIx)
    {
        var taken=new HashSet<string>(StringComparer.Ordinal);
        if(cells.Length<3)return taken;
        const double tol=.05;
        var sides=new Index<(Seg s,Cell c)>(cells.SelectMany(c=>c.Sides.Select(s=>(s,c))),p=>p.s.Box);
        var endIx=new Index<Seg>(plan.Edges.Where(e=>e.Width==0&&e.Length>=2400-tol&&
            !plan.Dashed.Contains(e.Id)&&!ambiguousIds.Contains(e.Id)&&!fenceSource.Contains(e.Id)),s=>s.Box);
        var anchors=new List<(int,Seg,V,ulong)>();
        int work=0;
        bool Aligned(Seg a,Seg b)=>Math.Abs(a.U.Cross(b.U))<1e-6;
        bool Endpoint(Seg s,V at)=>s.A.Distance(at)<tol||s.B.Distance(at)<tol;
        foreach(var cell in cells)
        foreach(var start in cell.Sides)
        {
            if(work>200000){plan.Info("PAIRED_BAY_SEARCH_LIMIT");return taken;}
            if(taken.Contains(start.Id))continue;
            var v=start.U;
            var u=v.Left*((cell.Face.Bounds.Mid-start.Mid).Dot(v.Left)>0?1:-1);
            double h=start.Length;
            V P(double x,double y)=>start.A+u*x+v*y;
            bool Family(Seg s)=>SameDiscipline(s.Id,start.Id)&&!taken.Contains(s.Id);
            foreach(var left in endIx.Query(Box.Of(P(-440,h/2),P(-65,h/2)).Grow(tol)))
            {
                if(++work>200000)break;
                if(!Aligned(start,left)||!Family(left))continue;
                double t=(start.Mid-left.Mid).Dot(u);
                if(t<70-tol||t>430+tol||!Endpoint(left,P(-t,-t))||!Endpoint(left,P(-t,h+t)))continue;

                // Walk across exactly coincident aligned web ends, including
                // the last end return. Never infer a missing outer side.
                List<(double X,Seg Near,Seg Far,Seg Lower,Seg Upper)> row=[];
                double x=0;
                while(row.Count<64)
                {
                    var tip=P(x,h/2);
                    var matches=new List<(Seg s,Cell c)>();
                    foreach(var item in sides.Query(Box.Of(tip,tip).Grow(tol)))
                    {
                        if(++work>200000)break;
                        if(item.c.Machine.Definition==cell.Machine.Definition&&Family(item.s)&&
                            Endpoint(item.s,P(x,0))&&Endpoint(item.s,P(x,h))&&
                            (item.c.Face.Bounds.Mid-item.s.Mid).Dot(u)>0)matches.Add(item);
                    }
                    if(matches.Count!=1)break;
                    var (side,c)=matches[0];
                    if(c.Sides.Any(s=>!Family(s)||plan.Dashed.Contains(s.Id)||ambiguousIds.Contains(s.Id)))break;
                    var far=c.Sides.FirstOrDefault(s=>s.Id!=side.Id&&Aligned(s,side));
                    var lower=c.Sides.FirstOrDefault(s=>!Aligned(s,side)&&Endpoint(s,P(x,0)));
                    var upper=c.Sides.FirstOrDefault(s=>!Aligned(s,side)&&Endpoint(s,P(x,h)));
                    if(far.Length<1||lower.Length<1||upper.Length<1)break;
                    double end=(far.Mid-start.A).Dot(u);
                    if(!Endpoint(far,P(end,0))||!Endpoint(far,P(end,h))||
                        !Endpoint(lower,P(end,0))||!Endpoint(upper,P(end,h)))break;
                    row.Add((x,side,far,lower,upper));
                    x=end+t;
                }
                if(row.Count<3||work>200000)continue;
                Seg? Outer(V a,V b)
                {
                    Seg? result=null;
                    foreach(var s in endIx.Query(Box.Of(a,a).Grow(tol)))
                    {
                        if(++work>200000)return null;
                        if(!Family(s)||!Endpoint(s,a)||!Endpoint(s,b))continue;
                        if(result!=null)return null;
                        result=s;
                    }
                    return result;
                }
                if(Outer(P(-t,-t),P(x,-t)) is not {} bottom||
                    Outer(P(-t,h+t),P(x,h+t)) is not {} top||
                    Outer(P(x,-t),P(x,h+t)) is not {} right)continue;
                var skins=new List<BaySkin>{
                    new(new(P(-t,-t/2),P(x,-t/2),bottom.Id,t),[bottom.Id,..row.Select(e=>e.Lower.Id)],false),
                    new(new(P(-t,h+t/2),P(x,h+t/2),top.Id,t),[top.Id,..row.Select(e=>e.Upper.Id)],false)
                };
                for(int i=0;i<=row.Count;i++)
                {
                    double d=(i<row.Count?row[i].X:x)-t/2;
                    var a=i==0?left:row[i-1].Far;
                    var b=i==row.Count?right:row[i].Near;
                    skins.Add(new(new(P(d,0),P(d,h),a.Id,t),[a.Id,b.Id],i>0&&i<row.Count));
                }
                // A proved double skin must never fall back to two lines of
                // default posts, even when the process opening is ambiguous.
                var own=skins.SelectMany(s=>s.Sources).ToHashSet();
                taken.UnionWith(own);
                fenceSource.UnionWith(own);
                var parts=BayParts(skins,own,ink,islandIx);
                if(parts.Length>0)
                {
                    anchors.Add((baySkins.Count,left,u,cell.Machine.Definition));
                    anchors.Add((baySkins.Count,right,u*(-1),cell.Machine.Definition));
                    baySkins.Add((P((x-t)/2,h/2),parts));
                }
                else plan.Info("PAIRED_BAY_HELD");
                break;
            }
        }
        AdjoiningBays(anchors,ink,islandIx);
        return taken;
    }

    readonly List<Result.ReservedSwing> bayMotion=[];
    sealed record BayLeaf(Seg Gap,LeafSector Sector,string[] Lines);

    // A closed-position stroke can be superimposed on a continuous
    // enclosure skin. Require both sides of the drawn open leaf and its
    // measured sweep, plus the segment ending at the closed tip.
    List<BayLeaf>? BayLeaves(Seg axis)
    {
        const double tol=.05;
        var gates=new List<BayLeaf>();
        if(leafSymbols==null)return gates;
        int probes=0;
        var u=axis.U;
        foreach(var leaf in leafSymbols.Query(axis.Box.Grow(axis.Width/2+tol)))
        {
            if(++probes>512)return null;
            if(Math.Abs(leaf.Across.Cross(u))>1e-5||leaf.Lines.Length<4||
                Math.Abs(Math.Abs((leaf.Arc.Center-axis.A).Cross(u))-axis.Width/2)>tol||
                Math.Abs((leaf.Closed-leaf.Jamb).Cross(u))>tol)continue;
            var foot=axis.A+u*((leaf.Jamb-axis.A).Dot(u));
            var tip=axis.A+u*((leaf.Closed-axis.A).Dot(u));
            if(axis.Dist(foot)>tol||axis.Dist(tip)>tol)continue;
            gates.Add(new(new(foot,tip,leaf.Arc.Id,axis.Width),
                new(leaf.Arc.Center,leaf.Across,leaf.Open,leaf.Arc.Radius),leaf.Lines));
        }
        return gates;
    }

    Result.Wall[] BayParts(List<BaySkin> skins,HashSet<string> own,Index<Seg> ink,Index<int> islandIx,
        Index<Seg>? occupied=null,bool openPanel=false)
    {
        var parts=new List<Result.Wall>();
        var motions=new List<Result.ReservedSwing>();
        int work=0,observed=0;
        foreach(var skin in skins)
        {
            var axis=skin.Axis;
            var u=axis.U;
            double half=axis.Width*.5,length=axis.Length;
            var exclude=new HashSet<string>(own);
            var hits=new List<(double At,int Side)>();
            var cuts=new List<(double Lo,double Hi)>();
            var traces=new List<(double Low,double High)>();
            void Cut(double lo,double hi,double pad)
            {
                if(hi+pad<=0||lo-pad>=length)return;
                cuts.Add((Math.Max(0,lo-pad),Math.Min(length,hi+pad)));
            }
            // A thin co-linear extension of a web skin can pass the
            // outside corner. It is still the same surface at the joint.
            bool WebExtension(Seg s)
            {
                foreach(var other in skins)
                {
                    var w=other.Axis;
                    if(other==skin||!Parallel(s,w.U)||Math.Abs(w.U.Dot(u))>.0001||
                        Math.Abs(Math.Abs((s.Mid-w.A).Cross(w.U))-w.Width/2)>.05)continue;
                    double middle=(s.Mid-w.A).Dot(w.U);
                    if(Math.Min(w.Length,middle+s.Length*.5)-Math.Max(0,middle-s.Length*.5)>w.Width)return true;
                }
                return false;
            }
            var gates=BayLeaves(axis);
            if(gates==null)return [];
            var leaves=gates.SelectMany(g=>g.Lines).ToHashSet();
            exclude.UnionWith(leaves);
            foreach(var gate in gates)
            {
                var p=gate.Gap;
                double l=(p.A-axis.A).Dot(u),r=(p.B-axis.A).Dot(u);
                Cut(Math.Min(l,r),Math.Max(l,r),0);
                motions.Add(new(Assembly3dGeometry.Rect(p.A,p.B,p.Width),[gate.Sector]));
            }
            var box=axis.Box.Grow(half+1);
            var bearing=new List<(double Lo,double Hi)>();
            if(occupied!=null)foreach(var other in occupied.Query(box))
            {
                if(++work>120000)return [];
                var outline=Assembly3dGeometry.Rect(other.A,other.B,other.Width);
                if(!Assembly3dGeometry.Intersects(outline,Assembly3dGeometry.Rect(axis.A,axis.B,axis.Width)))continue;
                // Do not put a second independent wall inside an existing
                // thicker skin. Keep the free length up to the actual face.
                double lo=outline.Min(p=>(p-axis.A).Dot(u)),hi=outline.Max(p=>(p-axis.A).Dot(u));
                // A straight and a perpendicular cap can together cover
                // the end skin. Each must cover its entire transverse slice.
                if((Math.Abs(other.U.Dot(u))<1e-7||Math.Abs(other.U.Cross(u))<1e-7)&&
                    outline.Min(p=>(p-axis.A).Dot(u.Left))<=-half+.02&&
                    outline.Max(p=>(p-axis.A).Dot(u.Left))>=half-.02)bearing.Add((lo,hi));
                Cut(lo,hi,0);
            }
            double covered=0;
            foreach(var q in bearing.OrderBy(x=>x.Lo))
                if(q.Lo<=covered+.02)covered=Math.Max(covered,q.Hi);
            if(covered>=length-.02)continue;
            foreach(int i in islandIx.Query(box))
            {
                if(++work>120000)return [];
                // The convex hull of a texture may span many metres of
                // empty space. Keep exact inserted devices, and interrogate
                // the actual strokes of the texture below.
                if(i>=plan.Devices.Count)continue;
                var b=islands[i];
                var p=islandHull.GetValueOrDefault(b)??Hull.Corners(b);
                if((work+=p.Length)>120000||p.Length<3)return [];
                if(!Assembly3dGeometry.Intersects(p,Assembly3dGeometry.Rect(axis.A,axis.B,axis.Width)))continue;
                Cut(p.Min(q=>(q-axis.A).Dot(u)),p.Max(q=>(q-axis.A).Dot(u)),50);
            }
            foreach(var s in ink.Query(box))
            {
                if(++work>120000||hits.Count>=4096)return [];
                if(own.Contains(s.Id)||leaves.Contains(s.Id)||s.Width!=0)continue;
                var a=s.A-axis.A;var b=s.B-axis.A;
                double x=a.Dot(u),y=a.Dot(u.Left),z=b.Dot(u.Left),end=b.Dot(u);
                // Only zero-width ink is classified here. Filled strokes,
                // sections and all peeled device geometry remain physical.
                exclude.Add(s.Id);
                if(Math.Abs(s.U.Dot(u))<1e-5)
                {
                    if(x<.05||x>length-.05)continue;
                    if(Math.Abs(Math.Min(y,z)-half)<.05)hits.Add((x,1));
                    if(Math.Abs(Math.Max(y,z)+half)<.05)hits.Add((x,2));
                }
                if(Math.Min(y,z)<-half-.05&&Math.Max(y,z)>half+.05&&!WebExtension(s))
                {
                    var c=x-y*(end-x)/(z-y);
                    var r=Math.Abs(half*(end-x)/(z-y));
                    if(c+r>.05&&c-r<length-.05)traces.Add((c-r,c+r));
                }
            }
            // On a shared end room an isolated hairline can be the skin
            // of the neighbouring enclosure or a floor outline, not a port.
            // A cluster of through rails keeps its whole operating width.
            // Actual devices, filled strokes and leaf sweeps are independent.
            var ordered=traces.OrderBy(q=>q.Low).ToArray();
            for(int n=0;n<ordered.Length;)
            {
                double lo=ordered[n].Low,hi=ordered[n].High;
                int j=n+1;
                while(j<ordered.Length&&ordered[j].Low-hi<375)
                {
                    hi=Math.Max(ordered[j].High,hi);
                    j++;
                }
                if(openPanel||occupied==null||j>n+1||hi-lo>axis.Width)Cut(lo,hi,50);
                n=j;
            }
            // Split a dense feed on each side independently. A few
            // unrelated ticks on the other face cannot widen the passage.
            int before=observed;
            var ranked=hits.OrderBy(s=>s.At).ToArray();
            var left=new List<double>();
            var right=new List<double>();
            var match=new List<double>();
            for(int k=0;k<ranked.Length;)
            {
                int mask=0;
                var origin=ranked[k].At;
                while(k<ranked.Length&&ranked[k].At-origin<.05)mask|=ranked[k++].Side;
                if(mask==3)match.Add(origin);
                if((mask&1)!=0)left.Add(origin);
                if((mask&2)!=0)right.Add(origin);
            }
            void Feeds(List<double> tips,bool paired)
            {
                for(int count=0;count<tips.Count;)
                {
                    int j=count+1;
                    while(j<tips.Count&&tips[j]-tips[j-1]<375)j++;
                    double low=tips[count],high=tips[j-1];
                    if(high-low>=125&&j-count>=(paired?2:6))
                    {
                        Cut(low,high,Math.Clamp(half,50,100));
                        if(skin.Interior&&paired||occupied!=null)observed++;
                    }
                    count=j;
                }
            }
            Feeds(match,true);
            Feeds(left,false);
            Feeds(right,false);
            if(skin.Interior&&observed==before&&cuts.Count==0)return [];
            double start=0,kept=0;
            void Keep(double a,double b)
            {
                if(b-a<Math.Max(50,half))return;
                if(Physical.Blocked(axis.A,u,a,b,half,exclude))
                {
                    if(openPanel)plan.Info("JOINT_PANEL_PHYSICAL_OBSTRUCTION");
                    return;
                }
                var edge=axis with { A=axis.A+u*a,B=axis.A+u*b };
                parts.Add(new("","",edge,"medial_axis_double",skin.Sources));
                kept+=edge.Length;
            }
            foreach(var (lo,hi) in cuts.OrderBy(c=>c.Lo))
            {
                Keep(start,lo);
                start=Math.Max(start,hi);
            }
            Keep(start,length);
            if(kept<length*.45||parts.Count>1024)return [];
        }
        if(!openPanel&&observed<(occupied==null?2:1))return [];
        bayMotion.AddRange(motions);
        return parts.ToArray();
    }

    void OfferPairedBays()
    {
        if(bayMotion.Count!=0)
        {
            r.DoorMotion=new(measuredSwings.Select(s=>s.Motion).Concat(bayMotion),s=>s.Bounds);
            plan.Info("BAY_SWING_RESERVATION",bayMotion.Count);
        }
        foreach(var (center,parts) in baySkins)
        {
            if(r.Groups.Count>=8192||r.Walls.Count+parts.Length>50000){plan.Info("BAY_GROUP_LIMIT");return;}
            var id=r.GroupId;
            foreach(var part in parts)r.Walls.Add(part with {Id=$"W{r.Walls.Count+1}",GroupId=id});
            r.Groups.Add(new(id,"wall_partition","双线工位隔板（已留过料口，须确认）",parts.Length,
                ["open_station_divider","paired_bay_enclosure","measured_process_exclusions","height_unconfirmed"],center));
            plan.Info("PAIRED_BAY_REVIEW");
        }
    }
}
