namespace Cad2Vc;

internal sealed record Face(Seg[] Ring,double Area,Box Bounds)
{
    public bool Inside(V p)
    {
        if(!Bounds.Contains(p)) return false;
        bool inside=false;
        foreach(var s in Ring)
        {
            if((s.A.Y>p.Y)==(s.B.Y>p.Y)) continue;
            if((p.Y-s.A.Y)*s.D.X/s.D.Y>p.X-s.A.X) inside=!inside;
        }
        return inside;
    }
}

internal static class Arrangement
{
    // Split at true crossings, T endpoints and collinear overlaps. Edge pairing
    // still uses original source endpoints so near misses can't extend a wall.
    public static List<Face> Build(Seg[] edges,Action<Spatial.Zone> hold)
    {
        var tree=new Index<int>(Enumerable.Range(0,edges.Length),i=>edges[i].Box);
        var cuts=new Dictionary<int,List<double>>();
        void Cut(int i,double t)
        {
            var e=edges[i];
            if(t<.01 || t>e.Length-.01) return;
            if(!cuts.TryGetValue(i,out var list)) cuts[i]=list=[];
            list.Add(t);
        }
        // Each source belongs to exactly one 4 m work tile. The AABB tree
        // supplies its full halo, including lines whose midpoint is remote.
        // Never clip to tile edges: cuts and welded endpoints are global.
        // A hot tile may lose its own graph, not earlier/later plant zones.
        var failed=new HashSet<Spatial.Zone>();
        foreach(var tile in Enumerable.Range(0,edges.Length).GroupBy(i=>Spatial.Zone.At(edges[i].Mid)))
        {
            int visits=0;
            if(tile.Count()>2048) {failed.Add(tile.Key);continue;}
            foreach(int i in tile)
            {
                var a=edges[i]; var u=a.U;
                foreach(int j in tree.Query(a.Box.Grow(.01)))
                {
                    if(j<=i) continue;
                    if(++visits>32768) {failed.Add(tile.Key);break;}
                    var b=edges[j]; var v=b.U; var p=b.A-a.A;
                    double det=u.Cross(v);
                    if(Math.Abs(det)<1e-9)
                    {
                        if(Math.Abs(p.Cross(u))>.01) continue;
                        Cut(i,p.Dot(u)); Cut(i,(b.B-a.A).Dot(u));
                        Cut(j,-p.Dot(v)); Cut(j,(a.B-b.A).Dot(v));
                    }
                    else
                    {
                        double t=p.Cross(v)/det, s=p.Cross(u)/det;
                        if(t<-.01||s<-.01||t>a.Length+.01||s>b.Length+.01) continue;
                        Cut(i,t); Cut(j,s);
                    }
                }
                if(failed.Contains(tile.Key)) break;
            }
        }
        foreach(var tile in failed) hold(tile);
        var unsafeAreas=new Index<Box>(failed.Select(t=>t.Area.Grow(.05)),b=>b);

        var nodes=new Dictionary<(long,long),List<V>>();
        var coords=new Dictionary<V,List<Seg>>();
        V Weld(V p)
        {
            long x=(long)Math.Floor(p.X*10), y=(long)Math.Floor(p.Y*10);
            for(long i=x-1;i<=x+1;i++)
            for(long j=y-1;j<=y+1;j++)
                if(nodes.TryGetValue((i,j),out var local))
                    foreach(var q in local) if(q.Distance(p)<=.05) return q;
            if(!nodes.TryGetValue((x,y),out var bin)) nodes[(x,y)]=bin=[];
            bin.Add(p); coords[p]=[];
            return p;
        }
        void Link(V p,V q,Seg source)
        {
            var a=Weld(p); var b=Weld(q);
            if(a==b || coords[a].Any(e=>e.B==b)) return;
            coords[a].Add(new(a,b,source.Id,source.Width));
            coords[b].Add(new(b,a,source.Id,source.Width));
        }
        for(int i=0;i<edges.Length;i++)
        {
            var edge=edges[i]; var a=edge.A;
            if(failed.Count!=0 && unsafeAreas.Query(edge.Box).Any()) continue;
            if(cuts.TryGetValue(i,out var list))
            {
                list.Sort();
                foreach(double t in list)
                {
                    var p=edge.A+edge.U*t;
                    if(p.Distance(a)>.01) { Link(a,p,edge); a=p; }
                }
            }
            Link(a,edge.B,edge);
        }
        foreach(var fan in coords.Values) fan.Sort((a,b)=>a.D.Angle.CompareTo(b.D.Angle));
        List<Face> faces=[];
        HashSet<(V,V)> visited=[];
        foreach(var start in coords.Values.SelectMany(f=>f))
        {
            if(visited.Contains((start.A,start.B))) continue;
            List<Seg> ring=[];
            var edge=start;
            double area=0;
            while(visited.Add((edge.A,edge.B)))
            {
                ring.Add(edge);
                area+=(edge.A-start.A).Cross(edge.B-start.A)*.5;
                var fan=coords[edge.B];
                int at=fan.FindIndex(e=>e.B==edge.A);
                edge=fan[(at+fan.Count-1)%fan.Count];
            }
            if(area<=1 || edge!=start) continue;
            // Dangling wall stubs traverse a bridge twice, not part of a room.
            var both=ring.ToHashSet();
            var boundary=ring.Where(e=>!both.Contains(e with { A=e.B,B=e.A })).ToArray();
            if(boundary.Length>=3)
                faces.Add(new(boundary,area,Box.Around(boundary.Select(e=>e.A))));
        }
        return faces;
    }
}
