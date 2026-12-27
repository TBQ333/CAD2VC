namespace Cad2Vc;

internal sealed partial class Spatial
{
    // One index per endpoint, two incident slots. A third incident makes
    // this a junction: never steal a wall at a tee as a column side.
    void IndependentSections()
    {
        var fan=new Dictionary<V,(int a,int b)>();
        void Add(V p,int i)
        {
            if(!fan.TryGetValue(p,out var f)) fan[p]=(i,-1);
            else fan[p]=f.b==-1?(f.a,i):(-2,-2);
        }
        int Next(V p,int i)
        {
            if(!fan.TryGetValue(p,out var f)||f.a<0||f.b<0) return -1;
            return f.a==i?f.b:f.b==i?f.a:-1;
        }
        var edges=plan.Edges;
        for(int i=0;i<edges.Count;i++)
        {
            var e=edges[i];
            if(e.Length<30||muted.Contains(e.Id)) continue;
            Add(e.A,i); Add(e.B,i);
        }
        Span<int> chain=stackalloc int[4];
        for(int i=0;i<edges.Count;i++)
        {
            var first=edges[i];
            if(first.Width!=0||first.Length is <30 or >1500||muted.Contains(first.Id)) continue;
            chain[0]=i;
            V p=first.B; int k=1;
            for(;k<4;k++)
            {
                int j=Next(p,chain[k-1]);
                if(j<=i) break;
                var e=edges[j];
                if(e.Width!=0||e.Length is <30 or >1500) break;
                chain[k]=j;
                p=e.A==p?e.B:e.A;
            }
            if(k!=4 || p!=first.A || Next(p,chain[3])!=i) continue;
            var second=edges[chain[1]];
            V u=first.D, v=second.A==first.B?second.D:second.D*(-1);
            var opposite=edges[chain[2]];
            if(Math.Abs(u.Unit.Dot(v.Unit))>.001||
                Math.Min((opposite.D-u).Length,(opposite.D+u).Length)>.05) continue;
            double a=u.Length,b=v.Length;
            if(Math.Max(a,b)>2.5*Math.Min(a,b)) continue;
            var ids=new string[4];
            for(int j=0;j<4;j++) { ids[j]=edges[chain[j]].Id; muted.Add(ids[j]); }
            plan.Sections.Add(new(first.A+(u+v)*.5,Math.Max(a,b),Math.Min(a,b),
                (a>=b?u:v).Angle*180/Math.PI,"rect",string.Join("+",ids)));
        }
    }

    // Exact WCS equality only, including line width. Kept coordinates and
    // occurrence IDs are never grid-rounded. Short material can obstruct an
    // aperture even when too small to form an architectural side.
    void Skeleton()
    {
        var edges=plan.Edges;
        var seen=new Dictionary<(V,V,double),string>();
        var ids=new HashSet<string>();
        int write=0,duplicate=0,micro=0;
        for(int i=0;i<edges.Count;i++)
        {
            var e=edges[i];
            if(e.Length<20) {plan.PeeledStrokes.Add(e); micro++; continue;}
            bool reverse=e.A.X>e.B.X || e.A.X==e.B.X&&e.A.Y>e.B.Y;
            var key=reverse?(e.B,e.A,e.Width):(e.A,e.B,e.Width);
            if(!ids.Add(e.Id)) ambiguousIds.Add(e.Id);
            if(!seen.TryAdd(key,e.Id)) {duplicate++;continue;}
            edges[write++]=e;
        }
        edges.RemoveRange(write,edges.Count-write);
        foreach(var e in edges)
            if(ambiguousIds.Contains(e.Id)) {muted.Add(e.Id);Hold(e.Mid,"DUPLICATE_SOURCE");}
        if(duplicate>0) plan.Info("EXACT_EDGE_DUPLICATE",duplicate);
        if(micro>0) plan.Info("SUBSCALE_STROKE",micro);
    }

    internal readonly record struct Zone(long X,long Y)
    {
        public static Zone At(V p)=>new((long)Math.Floor(p.X/4000),(long)Math.Floor(p.Y/4000));
        public Box Area=>new(new V(X*4000,Y*4000),new V((X+1)*4000,(Y+1)*4000));
    }
    readonly HashSet<(Zone,string)> localized=[];
    readonly HashSet<Zone> quarantined=[];
    readonly HashSet<string> ambiguousIds=[];
    void Quarantine(Zone tile)
    {
        quarantined.Add(tile);
        Hold(tile.Area.Mid,"LOCAL_DENSITY_CAP");
    }
    readonly Dictionary<Zone,string> bandHolds=[];
    void Hold(V p,string reason,params string[] sources)
    {
        var tile=Zone.At(p);
        if(!localized.Add((tile,reason)))
        {
            if(reason=="AMBIGUOUS_MULTI_RAIL"&&bandHolds.TryGetValue(tile,out var g))r.Track(g,sources,reason);
            return;
        }
        if(reason=="AMBIGUOUS_MULTI_RAIL")bandHolds[tile]=r.GroupId;
        plan.Info(reason);
        r.Local(reason,p,sources:sources);
    }
}
