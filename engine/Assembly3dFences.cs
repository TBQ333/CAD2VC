namespace Cad2Vc;

internal sealed partial class Assembly3d
{
    double FenceHeight=>r.Source.Dimensions.Fence;
    const double Module=2000, PanelThickness=40, DefaultPostWidth=80, AnchorTol=.03;
    sealed record AnchoredPost(V Point,double Width,double Depth,V U,bool Round)
    {
        public double Radial(V direction)=>Round?Width/2:
            .5*(Math.Abs(U.Dot(direction))*Width+Math.Abs(U.Cross(direction))*Depth);
    }

    void Fences()
    {
        var authored=new Index<Section>(r.Source.Sections.Where(s=>s.Width<200&&s.Depth<200),s=>Box.Of(s.Center,s.Center));
        var gates=r.Openings.Where(o=>o.Kind=="safety_gate").ToArray();
        var grid=new Dictionary<(long,long),List<AnchoredPost>>();
        (long,long) Key(V p)=>((long)Math.Floor(p.X/AnchorTol),(long)Math.Floor(p.Y/AnchorTol));
        AnchoredPost? Find(V p)
        {
            var (x,y)=Key(p);
            for(long i=x-1;i<=x+1;i++)
            for(long j=y-1;j<=y+1;j++)
                if(grid.TryGetValue((i,j),out var cell))
                    foreach(var q in cell) if(q.Point.Distance(p)<=AnchorTol) return q;
            return null;
        }
        AnchoredPost Build(V p,V axis,bool useSource)
        {
            var s=useSource?authored.Query(Box.Of(p,p).Grow(AnchorTol)).Where(s=>s.Center.Distance(p)<=AnchorTol)
                .OrderByDescending(s=>s.Width*s.Depth).FirstOrDefault():null;
            return s==null?new(p,DefaultPostWidth,DefaultPostWidth,axis,false):
                new(s.Center,s.Width,s.Depth,V.Polar(s.Yaw*Math.PI/180),s.Shape=="circle");
        }
        bool Install(string owner,string state,AnchoredPost post)
        {
            if(Find(post.Point)!=null) return false;
            var key=Key(post.Point);
            if(!grid.TryGetValue(key,out var cell)) grid[key]=cell=[];
            cell.Add(post);
            return post.Round?
                TryAdd(new($"B{bodies.Count+1}",owner,"fence_post",state,0,FenceHeight,null,
                    new(post.Point,post.Width/2),post.Point)):
                TryAdd(Shape(owner,"fence_post",state,0,FenceHeight,
                    Assembly3dGeometry.BoxPoly(post.Point,post.U,post.Width,post.Depth),post.Point));
        }
        foreach(var f in r.Fences.OrderBy(f=>f.Status=="VERIFIED"?0:1))
        {
            double length=f.Edge.Length;
            if(!double.IsFinite(length)|| length<=0||length>Module*2000)
            {Miss("FENCE_SPAN_LIMIT");return;}
            var axis=f.Edge.U;
            int n=Math.Max(1,(int)Math.Ceiling((length-1e-6)/Module));
            // A last sliver cannot host a real panel; redistribute near-tail
            // only if needed, preserving exact anchored total span length.
            double span=n>1&&length-(n-1)*Module<180?length/n:Module;
            for(int j=0;j<n;j++)
            {
                if(spans.Count>=Cap) {Miss("FENCE_SEGMENT_LIMIT");return;}
                double s=span*j,t=j==n-1?length:span*(j+1);
                var a=f.Edge.A+axis*s; var b=f.Edge.A+axis*t;
                // All unique endpoints are physical anchors; first owner
                // owns shared corners, so two adjacent spans do not
                // clone the same post. Net safety gates retain both anchors.
                var p=Find(a) ?? Build(a,axis,j==0);
                var q=Find(b) ?? Build(b,axis,j==n-1);
                bool first=Install(f.Id,f.Status,p),last=Install(f.Id,f.Status,q);
                spans.Add(new($"S{spans.Count+1}",f.Id,a,b,first,last));
                double lo=Math.Max(0,(p.Point-a).Dot(axis)+p.Radial(axis));
                double hi=Math.Min(t-s,(q.Point-a).Dot(axis)-q.Radial(axis));
                if(hi-lo<=Assembly3dGeometry.Tol)
                { Miss("FENCE_PANEL_HAS_NO_SPAN");continue; }
                if(!TryAdd(Shape(f.Id,"fence_panel",f.Status,100,FenceHeight-100,
                    Assembly3dGeometry.Rect(a+axis*lo,a+axis*hi,PanelThickness)))) return;
            }
        }
        foreach(var gate in gates)
        {
            if(gate.PostAnchors is not { Length:2 } anchors||anchors[0].Distance(anchors[1])<=AnchorTol||
                anchors.Any(p=>Find(p)==null)) Miss("MISSING_SAFETY_GATE_ANCHOR");
        }
    }

    void Equipment()
    {
        foreach(var e in r.Equipment)
        {
            if(e.Status=="RED_UNRESOLVED") continue;
            if(e.Width<=0||e.Depth<=0||e.Height<=0)
            {
                if(e.Status=="VERIFIED") Miss("MISSING_EQUIPMENT_ENVELOPE");
                continue;
            }
            if(!TryAdd(Shape(e.Id,"equipment",e.Status,e.Elevation,e.Elevation+e.Height,
                Assembly3dGeometry.BoxPoly(e.Center,V.Polar(e.Yaw*Math.PI/180),e.Width,e.Depth)))) return;
        }
    }
}
