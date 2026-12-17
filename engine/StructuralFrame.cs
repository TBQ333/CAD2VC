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
            w.Sources.Any(SupportedStyle)),w=>w.Edge.Box.Grow(w.Edge.Width*.5));
        var families=confirmedStations.SelectMany(s=>s.Id.Split('+')).Select(id=>plan.ProfileSymbols.GetValueOrDefault(id))
            .Where(id=>id!=0).GroupBy(id=>id).Where(g=>g.Count()>=4).Select(g=>g.Key).ToHashSet();
        var sections=plan.Sections.Where(s=>s.Shape=="rect"&&s.Width>=300&&s.Depth>=300&&
            proven.Contains(plan.ProfileSymbols.GetValueOrDefault(s.Id))).ToArray();
        var neighbors=new Index<Section>(sections,s=>Box.Of(s.Center,s.Center));
        foreach(var s in sections)
        {
            if(used.Contains(s.Id))continue;
            if(neighbors.Query(Box.Of(s.Center,s.Center).Grow(3000)).Any(q=>q.Id!=s.Id&&
                s.Center.Distance(q.Center)<3000&&ScaledFamily(q,s)))continue;
            var p=Assembly3dGeometry.BoxPoly(s.Center,V.Polar(s.Yaw*Math.PI/180),s.Width,s.Depth);
            var nearby=walls.Query(Box.Around(p).Grow(Assembly3dGeometry.Tol)).Take(257).ToArray();
            if(nearby.Length>256)continue;
            var wall=nearby.FirstOrDefault(w=>w.Edge.Length>=1000&&
                w.Edge.Dist(s.Center)<=Math.Max(s.Width,s.Depth)*.5+w.Edge.Width*.5&&
                Assembly3dGeometry.Intersects(p,Assembly3dGeometry.Rect(w.Edge.A,w.Edge.B,w.Edge.Width)));
            if(wall==null&&families.Contains(plan.ProfileSymbols.GetValueOrDefault(s.Id)))
            {
                wall=nearby.FirstOrDefault(w=>w.Edge.Length>=1000&&FlushBearing(s,w.Edge,nearby));
                if(wall!=null)plan.Info("FLUSH_FACE_BEARING");
            }
            if(wall==null)continue;
            string group=r.GroupId;
            r.Columns.Add(new($"C{r.Columns.Count+1}",group,s,Embedded:true));
            r.Groups.Add(new(group,"column_grid","墙端同族实测柱",1,["frame_symbol","measured_abutment",wall.Id],s.Center));
            used.Add(s.Id);
            plan.Info("PERIMETER_COLUMN_SUPPORT");
        }
    }

    // A recurring filled frame profile may stop exactly on a long skin.
    // Accept a flush bearing only when the whole side is supported and
    // a second, perpendicular pair continues inside this measured section.
    static bool FlushBearing(Section s,Seg host,IReadOnlyList<Result.Wall> ends)
    {
        const double tol=Assembly3dGeometry.Tol;
        var u=host.U;
        var axis=V.Polar(s.Yaw*Math.PI/180);
        if(Math.Min(Math.Abs(axis.Dot(u)),Math.Abs(axis.Cross(u)))>1e-6)return false;
        double along=Math.Abs(axis.Dot(u))>.99?s.Width:s.Depth;
        double depth=Math.Abs(axis.Dot(u))>.99?s.Depth:s.Width;
        double d=(s.Center-host.A).Dot(u.Left),x=(s.Center-host.A).Dot(u);
        if(x<along*.5-tol||x>host.Length-along*.5+tol||
            Math.Abs(Math.Abs(d)-(depth+host.Width)*.5)>tol)return false;
        var normal=u.Left*Math.Sign(d);
        var support=s.Center-normal*(depth*.5);
        foreach(var w in ends)
        {
            var e=w.Edge;
            if(Math.Abs(e.U.Dot(u))>1e-6||e.Length<depth*.25||e.Length>depth+tol)continue;
            var tip=e.U.Dot(normal)>0?e.A:e.B;
            if(Math.Abs((tip-support).Dot(normal))<=tol&&
                Math.Abs((tip-support).Dot(u))+e.Width*.5<=along*.5+tol)return true;
        }
        return false;
    }

    // A freestanding return can interrupt an otherwise continuous pair
    // of measured faces. Require an independent outline and an exact
    // rectangular insert at the same place, plus both full-width ends.
    void OpposedReturns()
    {
        if(r.Walls.Count<2||architecturalScopes.Count==0)return;
        const double tol=Assembly3dGeometry.Tol;
        var outlines=plan.Sections.Where(s=>s.Shape=="rect"&&s.Width is >=250 and <=1200&&
            s.Depth is >=250 and <=1200&&Math.Max(s.Width,s.Depth)<1.5*Math.Min(s.Width,s.Depth)).ToArray();
        var locations=new Index<Section>(outlines,s=>new(s.Center,s.Center));
        var occupied=new Index<Result.Column>(r.Columns,c=>ColumnMaterialBounds(c.Shape));
        var walls=new Index<Result.Wall>(r.Walls.Where(w=>w.SourceKind=="medial_axis_double"&&
            w.Edge.Length>=1000&&w.Sources.Length>=2&&w.Sources.All(SupportedStyle)),w=>w.Edge.Box.Grow(w.Edge.Width*.5));
        var devices=new Index<Box>(plan.Devices,b=>b);
        var witnessed=new List<(Section Shape,V Exit,double Length,string A,string B)>();
        var single=new List<(Section Shape,V Exit,double Length,string A)>();
        int visits=0;
        foreach(var traced in outlines)
        {
            var ids=traced.Id.Split('+');
            if(ids.Length!=4||ids.Any(id=>competingSymbols.Contains(id)||ambiguousIds.Contains(id)||
                !SameDiscipline(ids[0],id))||!architecturalScopes.Contains(Scope(ids[0])))continue;
            var near=locations.Query(Box.Of(traced.Center,traced.Center).Grow(tol)).Take(3).ToArray();
            if(near.Length!=2)continue;
            var symbol=near.FirstOrDefault(p=>p!=traced);
            if(symbol==null||symbol.Id.Contains('+')||Scope(Scope(symbol.Id))!=Scope(ids[0])||
                symbol.Center.Distance(traced.Center)>tol)continue;
            V[] Corners(Section s)=>Assembly3dGeometry.BoxPoly(s.Center,V.Polar(s.Yaw*Math.PI/180),s.Width,s.Depth);
            var poly=Corners(traced);
            if(!Corners(symbol).All(p=>poly.Any(q=>p.Distance(q)<=tol)))continue;
            var box=Box.Around(poly);
            if(occupied.Query(box).Any()||devices.Query(box).Any()||
                words.Query(box.Grow(300)).Any(l=>l.Mark||l.Transport||l.Safety||l.Opening!=null))continue;
            var contacts=new List<(Result.Wall Wall,V Point,V Exit)>();
            foreach(var w in walls.Query(box.Grow(tol)))
            {
                if(++visits>100000){plan.Info("OPPOSED_RETURN_LIMIT");return;}
                var e=w.Edge;
                if(!w.Sources.All(id=>SameDiscipline(ids[0],id)))continue;
                var axis=V.Polar(traced.Yaw*Math.PI/180);
                if(Math.Min(Math.Abs(axis.Dot(e.U)),Math.Abs(axis.Cross(e.U)))>1e-6)continue;
                double depth=Math.Abs(axis.Dot(e.U))>.99?traced.Width:traced.Depth;
                double face=Math.Abs(axis.Dot(e.U))>.99?traced.Depth:traced.Width;
                foreach(var (at,exit) in new[]{(e.A,e.U),(e.B,e.U*(-1))})
                {
                    var delta=at-traced.Center;
                    if(Math.Abs(delta.Dot(exit)-depth/2)<=tol&&Math.Abs(delta.Cross(exit))+e.Width/2<=face/2+tol)
                        contacts.Add((w,at,exit));
                }
            }
            var shape=traced with {Id=traced.Id+"+"+symbol.Id};
            if(contacts.Count==1)
            {
                var endpoint=contacts[0];
                single.Add((shape,endpoint.Exit,endpoint.Wall.Edge.Length,endpoint.Wall.Id));
                continue;
            }
            if(contacts.Count!=2)continue;
            var a=contacts[0];var b=contacts[1];
            if(a.Exit.Dot(b.Exit)>-.999999||Math.Abs((a.Point-b.Point).Cross(a.Exit))>tol||
                Math.Abs(a.Wall.Edge.Width-b.Wall.Edge.Width)>tol)continue;
            witnessed.Add((shape,a.Exit,a.Wall.Edge.Length,a.Wall.Id,b.Wall.Id));
            witnessed.Add((shape,b.Exit,b.Wall.Edge.Length,b.Wall.Id,a.Wall.Id));
        }
        if(witnessed.Count==0)return;
        void Record(Section shape,string kind,string a,string b)
        {
            if(r.Groups.Count>=8192||r.Columns.Count>=50000)return;
            var gid=r.GroupId;
            r.Columns.Add(new($"C{r.Columns.Count+1}",gid,shape,Embedded:true));
            r.Groups.Add(new(gid,"column_grid","墙端实测方柱",1,
                [kind,"coincident_sections",a,b],shape.Center));
            plan.Info(kind=="opposed_wall_ends"?"OPPOSED_WALL_SUPPORT":"ALIGNED_TERMINAL_SUPPORT");
        }
        foreach(var g in witnessed.DistinctBy(t=>t.Shape))
            Record(g.Shape,"opposed_wall_ends",g.A,g.B);
        // A terminal support needs both direct outlines too. Alignment
        // alone never populates the unused positions of a row.
        foreach(var s in single)
        foreach(var t in witnessed)
        {
            if(++visits>100000){plan.Info("OPPOSED_RETURN_LIMIT");return;}
            var offset=s.Shape.Center-t.Shape.Center;
            if(s.Exit.Dot(t.Exit)<.99999999||Math.Abs(offset.Dot(s.Exit))>tol||
                Math.Abs(t.Length-s.Length)>tol||offset.Length<s.Shape.Width*2||
                !SameFamily(s.Shape,t.Shape)||!SameDiscipline(s.Shape.Id.Split('+')[0],t.Shape.Id.Split('+')[0]))continue;
            Record(s.Shape,"aligned_wall_terminal",s.A,t.A);
            break;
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