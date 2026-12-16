namespace Cad2Vc;

internal sealed partial class Spatial
{
    // A common centre alone does not prove containment. Preserve the
    // conservative external solid and the complete supporting source chain.
    Section[] ColumnEnvelopes(Section[] source)
    {
        static bool Contains(Section outer,Section inner)
        {
            if(outer.Shape is not ("rect" or "circle")||inner.Shape is not ("circle" or "rect")) return false;
            V d=inner.Center-outer.Center;
            double distance=d.Length;
            if(distance>Math.Min(50,Math.Min(inner.Width,inner.Depth)*.08)+.0001) return false;
            if(distance>.01&&outer.Shape=="rect"&&inner.Shape=="rect")
            {
                var outerAxis=V.Polar(outer.Yaw*Math.PI/180);
                var innerAxis=V.Polar(inner.Yaw*Math.PI/180);
                if(Math.Min(Math.Abs(outerAxis.Cross(innerAxis)),Math.Abs(outerAxis.Dot(innerAxis)))>Math.Sin(Math.PI/180))return false;
            }
            if(outer.Shape=="circle")
            {
                double radius=outer.Width*.5+.0001;
                if(inner.Shape=="circle")return distance+inner.Width*.5<=radius;
                // An actual circumscribed box is not a circle. Check all
                // four measured corners; a protruding one is a real conflict.
                if(distance<=.01)
                    return distance+.5*Math.Sqrt(inner.Width*inner.Width+inner.Depth*inner.Depth)<=radius;
                return Assembly3dGeometry.BoxPoly(inner.Center,V.Polar(inner.Yaw*Math.PI/180),inner.Width,inner.Depth)
                    .All(p=>p.Distance(outer.Center)<=radius);
            }
            V u=V.Polar(outer.Yaw*Math.PI/180);
            return Math.Abs(d.Dot(u))+Projection(inner,u)<=outer.Width*.5+.0001 &&
                   Math.Abs(d.Dot(u.Left))+Projection(inner,u.Left)<=outer.Depth*.5+.0001;
        }
        var index=new Index<int>(Enumerable.Range(0,source.Length),i=>Box.Of(source[i].Center,source[i].Center));
        var taken=new bool[source.Length];
        foreach(int i in Enumerable.Range(0,source.Length).OrderByDescending(i=>
            source[i].Width*source[i].Depth*(source[i].Shape=="circle"?Math.PI/4:1)))
        {
            if(taken[i])continue;
            var s=source[i]; HashSet<string>? provenance=null;
            foreach(int j in index.Query(Box.Of(s.Center,s.Center).Grow(50.0001)))
            {
                if(i==j||taken[j]||!Contains(s,source[j])) continue;
                provenance??=s.Id.Split('+').ToHashSet();
                var refs=source[j].Id.Split('+');
                if(provenance.Count+refs.Length>256) {Hold(s.Center,"COLUMN_PROVENANCE_LIMIT");break;}
                provenance.UnionWith(refs);
                taken[j]=true;
                plan.Info(s.Center.Distance(source[j].Center)<=.01?"COAXIAL_COLUMN_MERGED":"CONTAINED_OFFSET_COLUMN_MERGED");
            }
            if(provenance!=null)source[i]=s with {Id=string.Join("+",provenance.Order())};
        }
        return source.Where((_,i)=>!taken[i]).ToArray();
    }

    static bool SameSupport(Seg host,Seg candidate,bool boundary=false)
    {
        if(Math.Abs(host.U.Cross(candidate.U))>1e-6 ||
           (!boundary&&Math.Abs(host.Width-candidate.Width)>.05)) return false;
        foreach(var p in new[]{candidate.A,candidate.B})
        {
            var d=p-host.A;
            double lateral=Math.Abs(d.Cross(host.U));
            if(lateral>.05&&(!boundary||Math.Abs(lateral-host.Width*.5)>.05))return false;
            if(d.Dot(host.U)<-.05||d.Dot(host.U)>host.Length+.05)return false;
        }
        return true;
    }

    // Require at least three physically separate modules on each of two
    // independent axes. Split fragments of the same long line never vote.
    static bool ModularBoundary(Seg[] edges,Face face)
    {
        if(edges.Length is <10 or >128 || face.Ring.Length!=edges.Length ||
            edges.Select(s=>s.Id).Distinct().Count()!=edges.Length ||
            edges.Any(s=>s.Width>35||s.Length is <500 or >3000))return false;
        double min=Math.Min(face.Bounds.Size.X,face.Bounds.Size.Y);
        if(min<2500 || face.Area*2/edges.Sum(e=>e.Length)<1300)return false;
        List<V> runs=[];
        for(int i=0;i<edges.Length;i++)
        {
            var a=edges[i];var b=edges[(i+1)%edges.Length];var c=edges[(i+2)%edges.Length];
            if(a.B!=b.A||b.B!=c.A||a.U.Dot(b.U)<.99999||a.U.Dot(c.U)<.99999||
                Math.Abs(a.Length-b.Length)>1||Math.Abs(a.Length-c.Length)>1) continue;
            if(runs.Any(u=>Math.Abs(u.Cross(a.U))>.7))return true;
            runs.Add(a.U);
        }
        return false;
    }

    void ConsolidateWallSupports(Dictionary<string,List<Result.Wall>> groups)
    {
        var all=groups.Values.SelectMany(v=>v.Select((w,i)=>(members:v,i,edge:w.Edge)))
            .OrderByDescending(v=>v.edge.Length).ThenBy(v=>v.members[v.i].SourceKind=="hatch_solid"?0:1).ToArray();
        var index=new Index<int>(Enumerable.Range(0,all.Length),i=>all[i].edge.Box);
        var drop=new HashSet<(List<Result.Wall>,int)>();
        int work=0;
        for(int i=0;i<all.Length;i++)
        {
            var a=all[i];
            if(drop.Contains((a.members,a.i))) continue;
            foreach(int j in index.Query(a.edge.Box.Grow(.05)))
            {
                if(++work>1_000_000) {Hold(a.edge.Mid,"WALL_SUPPORT_BUDGET");break;}
                if(j<=i) continue;
                var b=all[j];
                if(drop.Contains((b.members,b.i))||!SameSupport(a.edge,b.edge)) continue;
                var host=a.members[a.i];
                var ids=host.Sources.Concat(b.members[b.i].Sources).Distinct().Take(257).ToArray();
                if(ids.Length>256)continue;
                a.members[a.i]=host with {Sources=ids};
                drop.Add((b.members,b.i));plan.Info("DUPLICATE_WALL_SUPPORT");
            }
            if(work>1_000_000)break;
        }
        foreach(var (list,i) in drop.OrderByDescending(t=>t.Item2))list.RemoveAt(i);
    }
}
