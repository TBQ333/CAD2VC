namespace Cad2Vc;

internal sealed partial class Plan
{
    // Only an isolated, solid-backed outline carries this definition identity.
    // It is retained even when equipment capture is disabled (Lite).
    internal readonly Dictionary<string,ulong> ProfileSymbols=new(StringComparer.Ordinal);
}

internal sealed partial class Spatial
{

    // A measured instance of a proven frame symbol may be in a small
    // extension outside the main lattice. Require a real wall abutment;
    // never synthesize a column at an empty line intersection.
    void AttachPerimeterSymbols()
    {
        if(confirmedStations.Count==0||r.Walls.Count==0)return;
        var proven=confirmedStations.SelectMany(s=>s.Id.Split('+')).Select(id=>plan.ProfileSymbols.GetValueOrDefault(id))
            .Where(k=>k!=0).ToHashSet();
        var used=r.Columns.SelectMany(c=>c.Shape.Id.Split('+')).ToHashSet();
        var walls=new Index<Result.Wall>(r.Walls.Where(w=>w.SourceKind=="medial_axis_double"&&
            w.Edge.Length>=1000&&w.Sources.Any(SupportedStyle)),w=>w.Edge.Box.Grow(w.Edge.Width*.5));
        var sections=plan.Sections.Where(s=>s.Shape=="rect"&&s.Width>=300&&s.Depth>=300&&
            proven.Contains(plan.ProfileSymbols.GetValueOrDefault(s.Id))).ToArray();
        var neighbors=new Index<Section>(sections,s=>Box.Of(s.Center,s.Center));
        foreach(var s in sections)
        {
            if(used.Contains(s.Id))continue;
            if(neighbors.Query(Box.Of(s.Center,s.Center).Grow(3000)).Any(q=>q.Id!=s.Id&&
                s.Center.Distance(q.Center)<3000&&ScaledFamily(q,s)))continue;
            var p=Assembly3dGeometry.BoxPoly(s.Center,V.Polar(s.Yaw*Math.PI/180),s.Width,s.Depth);
            var wall=walls.Query(Box.Around(p)).FirstOrDefault(w=>
                w.Edge.Dist(s.Center)<=Math.Max(s.Width,s.Depth)*.5+w.Edge.Width*.5&&
                Assembly3dGeometry.Intersects(p,Assembly3dGeometry.Rect(w.Edge.A,w.Edge.B,w.Edge.Width)));
            if(wall==null)continue;
            string group=r.GroupId;
            r.Columns.Add(new($"C{r.Columns.Count+1}",group,s,Embedded:true));
            r.Groups.Add(new(group,"column_grid","墙端同族实测柱",1,["frame_symbol","measured_abutment",wall.Id],s.Center));
            used.Add(s.Id);
            plan.Info("PERIMETER_COLUMN_SUPPORT");
        }
    }

    readonly HashSet<Section> confirmedStations=[];
    readonly HashSet<string> competingSymbols=new(StringComparer.Ordinal);
    readonly record struct Station(Section Shape,int X,int Y);

    // Measured frame in the symbol's local axes. A close pair at an
    // expansion joint may share a long-span lattice. A rack or bank of
    // machine feet cannot prove that merely by skipping nearer neighbours.
    void DetectStructuralFrames(Section[] candidates)
    {
        if(plan.ProfileSymbols.Count<12)return;
        var byDefinition=new Dictionary<ulong,List<Section>>();
        foreach(var s in candidates)
        {
            if(s.Shape!="rect")continue;
            foreach(string id in s.Id.Split('+'))
                if(plan.ProfileSymbols.TryGetValue(id,out var key))
                {
                    if(!byDefinition.TryGetValue(key,out var list))byDefinition.Add(key,list=[]);
                    list.Add(s);
                    break;
                }
        }
        var frames=new List<(V axis,Box area,double[] x,double[] y)>();
        // Copies of one symbol can use different scales (e.g. an annex).
        // A denser transverse row in the annex is not a rack on the main grid.
        static IEnumerable<List<Section>> ByScale(List<Section> symbols)
        {
            while(symbols.Count>0)
            {
                var anchor=symbols.MaxBy(s=>s.Width*s.Depth)!;
                var same=symbols.Where(s=>ScaledFamily(anchor,s)).ToList();
                symbols.RemoveAll(s=>ScaledFamily(anchor,s));
                yield return same;
            }
        }
        foreach(var family in byDefinition.Values.SelectMany(ByScale))
        {
            if(family.Count<12||family.Count>50000)continue;
            var axis=V.Polar(family[0].Yaw*Math.PI/180);
            V Local(V p)=>new(p.Dot(axis),p.Dot(axis.Left));
            var aligned=family.Where(s=>
            {
                V u=V.Polar(s.Yaw*Math.PI/180);
                return Math.Min(Math.Abs(u.Cross(axis)),Math.Abs(u.Dot(axis)))<.005;
            }).ToArray();
            var x=Stations(aligned,s=>Local(s.Center).X);
            var y=Stations(aligned,s=>Local(s.Center).Y);
            var points=aligned.Select(s=>new Station(s,x.bin[s],y.bin[s])).ToArray();
            var rows=points.ToLookup(s=>s.Y);
            var columns=points.ToLookup(s=>s.X);
            var grid=points.Select(s=>(s.X,s.Y)).ToHashSet();
            var supported=new List<Section>();
            int work=0;
            bool Span(double d)=>Math.Abs(d) is >=3000 and <=35000;
            foreach(var p in points)
            {
                if(!x.usable[p.X]||!y.usable[p.Y])continue;
                bool fit=false;
                foreach(var a in rows[p.Y])
                {
                    if(++work>2_000_000)break;
                    if(!x.usable[a.X]||!Span(x.at[a.X]-x.at[p.X])||!ScaledFamily(p.Shape,a.Shape))continue;
                    foreach(var b in columns[p.X])
                    {
                        if(++work>2_000_000)break;
                        if(!y.usable[b.Y]||!Span(y.at[b.Y]-y.at[p.Y])||!ScaledFamily(p.Shape,b.Shape))continue;
                        if(grid.Contains((a.X,b.Y))) {fit=true;break;}
                    }
                    if(fit||work>2_000_000)break;
                }
                if(work>2_000_000)break;
                if(fit)supported.Add(p.Shape);
            }
            if(work>2_000_000){plan.Info("STRUCTURAL_FRAME_BUDGET");continue;}
            if(supported.Count<12)continue;
            var xx=supported.Select(s=>x.at[x.bin[s]]).Distinct().Order().ToArray();
            var yy=supported.Select(s=>y.at[y.bin[s]]).Distinct().Order().ToArray();
            if(xx.Length<3||yy.Length<3||xx[^1]-xx[0]<9000||yy[^1]-yy[0]<9000)continue;
            confirmedStations.UnionWith(supported);
            frames.Add((axis,Box.Around(supported.Select(s=>Local(s.Center))),xx,yy));
        }
        if(frames.Count==0)return;
        plan.Info("OCCUPIED_FRAME_STATIONS",confirmedStations.Count);
        var areas=new Index<int>(Enumerable.Range(0,frames.Count),i=>
        {
            var (axis,box,_,_)=frames[i];
            return Box.Around(Hull.Corners(box).Select(p=>axis*p.X+axis.Left*p.Y)).Grow(.1);
        });
        foreach(var s in candidates)
        {
            if(confirmedStations.Contains(s))continue;
            if(s.Id.Split('+').Any(plan.ProfileSymbols.ContainsKey))continue;
            foreach(var i in areas.Query(Box.Of(s.Center,s.Center)))
            {
                var (axis,area,x,y)=frames[i];
                var p=new V(s.Center.Dot(axis),s.Center.Dot(axis.Left));
                if(!area.Contains(p))continue;
                // A separate internal grid can be a service or process
                // installation. Require an independent tie to the building
                // frame before auto-placing it as structural columns.
                if(!OnAxis(x,p.X)&&!OnAxis(y,p.Y))
                {
                    foreach(var id in s.Id.Split('+'))competingSymbols.Add(id);
                    break;
                }
            }
        }
        static bool OnAxis(double[] levels,double value)
        {
            int i=Array.BinarySearch(levels,value);
            if(i>=0)return true;
            i=~i;
            return i>0&&value-levels[i-1]<=45||i<levels.Length&&levels[i]-value<=45;
        }
        static (Dictionary<Section,int> bin,List<double> at,bool[] usable) Stations(Section[] source,Func<Section,double> offset)
        {
            Dictionary<Section,int> bin=[];
            List<double> at=[];
            foreach(var s in source.OrderBy(offset))
            {
                double d=offset(s);
                if(at.Count==0||d-at[^1]>45)at.Add(d);
                bin[s]=at.Count-1;
            }
            var usable=new bool[at.Count];
            for(int i=0;i<at.Count;)
            {
                int k=i++;
                while(i<at.Count&&at[i]-at[i-1]<3000)i++;
                if(i-k<=2)Array.Fill(usable,true,k,i-k);
            }
            return (bin,at,usable);
        }
    }
}