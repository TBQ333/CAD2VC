namespace Cad2Vc;

internal sealed partial class Spatial
{
    sealed record Cell(Face Face,Seg[] Sides,EquipmentOccurrence Machine,int Island);

    // A repeated production bay is not a certified safety enclosure.
    // Where an observed process strip crosses it, keep only the portions
    // of authored lines that remain clear. These go to an explicit,
    // separate user decision, never the automatic or bulk structural path.
    void ReviewDividers(List<Face> uncertain,Index<int> islandIx)
    {
        if(uncertain.Count==0)return;
        var machines=new Index<EquipmentOccurrence>(plan.DeviceOccurrences.Where(o=>o.Exact&&
            o.Definition!=0&&o.Profile.Length>=32&&Math.Min(o.Size.X,o.Size.Y)>=400),
            o=>Box.Of(o.Center,o.Center));
        var lines=plan.Edges.Where(s=>s.Width==0&&s.Length is >=2400 and <=18000).ToLookup(s=>s.Id);
        List<Cell> cells=[];
        int visits=0;
        foreach(var face in uncertain)
        {
            if(face.Ring.Length is <4 or >128||face.Ring.Any(e=>e.Id.StartsWith('~')))continue;
            var ids=face.Ring.GroupBy(s=>s.Id).ToArray();
            if(ids.Length!=4||ids.Any(g=>lines[g.Key].Take(2).Count()!=1||
                Math.Abs(lines[g.Key].First().Length-g.Sum(s=>s.Length))>.05))continue;
            var sides=ids.Select(g=>lines[g.Key].First()).ToArray();
            if(sides.Any(s=>!SameDiscipline(s.Id,sides[0].Id)||fenceSource.Contains(s.Id))||
                sides.Max(s=>s.Length)>sides.Min(s=>s.Length)*2.4)continue;
            bool Joins(V p,Seg a)=>sides.Any(b=>a!=b&&Math.Abs(a.U.Dot(b.U))<.00001&&
                Math.Min(b.A.Distance(p),b.B.Distance(p))<.05);
            if(!sides.All(s=>Joins(s.A,s)&&Joins(s.B,s)))continue;
            foreach(var o in machines.Query(face.Bounds))
            {
                if(++visits>50000){plan.Info("DIVIDER_SEARCH_LIMIT");return;}
                var corners=Assembly3dGeometry.BoxPoly(o.Center,V.Polar(o.Angle*Math.PI/180),o.Size.X,o.Size.Y);
                if(!corners.All(face.Inside)||o.Size.X*o.Size.Y>.4*face.Area)continue;
                var inner=islandIx.Query(Box.Of(o.Center,o.Center)).FirstOrDefault(i=>
                    islands[i].Mid.Distance(o.Center)<Math.Max(o.Size.X,o.Size.Y)*.15&&
                    (islandHull.GetValueOrDefault(islands[i])??Hull.Corners(islands[i])).All(face.Inside),-1);
                if(inner<0)continue;
                cells.Add(new(face,sides,o,inner));
                break;
            }
        }
        if(cells.Count<3)return;
        var adjacent=new Index<Cell>(cells,c=>c.Face.Bounds);
        bool Peer(Cell c,Cell t)
        {
            if(c==t||c.Machine.Definition!=t.Machine.Definition||
                c.Machine.Size.Distance(t.Machine.Size)>10||Surface(c.Sides[0].Id)!=Surface(t.Sides[0].Id))return false;
            var u=c.Sides[0].U;
            if(!t.Sides.Any(e=>Math.Abs(e.U.Cross(u))<.00001))return false;
            foreach(var axis in new[]{u,u.Left})
            {
                double Width(Cell q)=>q.Sides.Max(s=>Math.Abs(s.D.Dot(axis)));
                double size=Width(c);
                if(Math.Abs(Width(t)-size)>size*.02)return false;
            }
            var offset=t.Face.Bounds.Mid-c.Face.Bounds.Mid;
            return c.Sides.Any(s=>Math.Abs(offset.Cross(s.U))<s.Length*.1&&
                Math.Abs(offset.Dot(s.U))-s.Length is >=95 and <=1400);
        }
        var repeated=cells.Where(c=>adjacent.Query(c.Face.Bounds.Grow(2000)).Take(257).Any(t=>Peer(c,t))).ToArray();
        var definitions=repeated.GroupBy(c=>c.Machine.Definition).Where(g=>g.Count()>=3)
            .Select(g=>g.Key).ToHashSet();
        if(definitions.Count==0)return;
        var ink=new Index<Seg>(plan.Edges,e=>e.Box.Grow(e.Width*.5));
        var taken=PairedBays(repeated,ink,islandIx);
        foreach(var c in repeated)
        {
            if(!definitions.Contains(c.Machine.Definition)||c.Sides.Any(e=>taken.Contains(e.Id)))continue;
            var own=c.Sides.Select(s=>s.Id).ToHashSet();
            var retained=new List<Seg>();
            bool crossing=false;
            int work=0;
            foreach(var rail in c.Sides)
            {
                var u=rail.U;
                const double pad=75;
                double length=rail.Length;
                var cuts=new List<(double start,double end)>();
                // Clip each obstacle to a band enclosing posts and panels.
                // Project only the part inside the band onto the true CAD axis.
                void Clip(V[] loop,double radius,bool island)
                {
                    double lo=double.PositiveInfinity,hi=double.NegativeInfinity;
                    double low=double.PositiveInfinity,high=double.NegativeInfinity;
                    double edge=pad+radius;
                    void Add(double x){lo=Math.Min(lo,x);hi=Math.Max(hi,x);}
                    for(int k=0;k<loop.Length;k++)
                    {
                        var p=loop[k]-rail.A;
                        var q=loop[(k+1)%loop.Length]-rail.A;
                        double x=p.Dot(u),y=p.Dot(u.Left),z=q.Dot(u.Left);
                        low=Math.Min(low,y);high=Math.Max(high,y);
                        if(Math.Abs(y)<=edge)Add(x);
                        if(Math.Abs(y-z)<1e-8)continue;
                        foreach(double level in new[]{-edge,edge})
                        {
                            double t=(level-y)/(z-y);
                            if(t is >0 and <1)Add(x+(q.Dot(u)-x)*t);
                        }
                    }
                    if(lo>hi||hi< -edge||lo>length+edge)return;
                    if(island&&low<0&&high>0&&hi>0&&lo<length)crossing=true;
                    cuts.Add((Math.Max(0,lo-edge),Math.Min(length,hi+edge)));
                }
                var area=rail.Box.Grow(pad*2);
                foreach(int i in islandIx.Query(area))
                {
                    var b=islands[i];
                    var poly=islandHull.GetValueOrDefault(b)??Hull.Corners(b);
                    if((work+=poly.Length)>50000)break;
                    Clip(poly,0,true);
                }
                foreach(var e in ink.Query(area))
                {
                    if(++work>50000)break;
                    if(!own.Contains(e.Id))Clip([e.A,e.B],e.Width/2,false);
                }
                if(work>50000)break;
                void Keep(double lo,double hi)
                {
                    // Distinct end posts near a clipped corner must not
                    // overlap. Only exact uncut corners may share a post.
                    if(lo>0)lo=Math.Max(lo,2*pad);
                    if(hi<length)hi=Math.Min(hi,length-2*pad);
                    if(hi-lo<700||Physical.Blocked(rail.A,u,lo-60,hi+60,60,own))return;
                    retained.Add(rail with {A=rail.A+u*lo,B=rail.A+u*hi});
                }
                double start=0;
                foreach(var cut in cuts.OrderBy(q=>q.start))
                {
                    Keep(start,cut.start);
                    start=Math.Max(start,cut.end);
                }
                Keep(start,length);
            }
            if(work>50000){plan.Info("DIVIDER_LOCAL_BUDGET");continue;}
            if(!crossing||retained.Count is <2 or >12||!retained.Any(e=>Math.Abs(e.U.Cross(retained[0].U))>.99)||
                retained.Sum(e=>e.Length)<.30*c.Sides.Sum(e=>e.Length))continue;
            var gid=r.GroupId;
            var corners=new HashSet<V>();
            foreach(var edge in retained)
                r.Fences.Add(new($"F{r.Fences.Count+1}",gid,edge,corners.Add(edge.A),corners.Add(edge.B),$"D{c.Island+1}"));
            taken.UnionWith(own);
            r.Groups.Add(new(gid,"fence_ring","工位隔栏候选（有缺口，须看图确认）",retained.Count,
                ["open_station_divider","repeated_machine_bay","measured_process_exclusions"],c.Face.Bounds.Mid));
            plan.Info("STATION_DIVIDER_REVIEW");
        }
    }
}
