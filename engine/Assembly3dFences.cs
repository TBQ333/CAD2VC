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
        var authored=new Index<Section>(r.Source.Sections.Where(s=>s.Width is >=30 and <200&&s.Depth is >=30 and <200),
            s=>Box.Of(s.Center,s.Center));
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
        // The face walker always follows the same winding. A reflection
        // reverses its walk relative to the original drafting direction.
        // Keep the module remainder at the authored end of each interval.
        var sourceIds=r.Fences.Select(f=>f.Edge.Id).ToHashSet(StringComparer.Ordinal);
        var sources=new Dictionary<string,V>(StringComparer.Ordinal);
        foreach(var s in r.Source.Edges)
            if(sourceIds.Contains(s.Id)&&s.Length>AnchorTol)sources.TryAdd(s.Id,s.U);
        int probeWork=0;
        List<double> Stations(Result.Fence f)
        {
            var e=f.Edge;
            double length=e.Length;
            bool reverse=sources.TryGetValue(e.Id,out var original)&&original.Dot(e.U)<0;
            List<double> offsets=[];
            // In batch review measured positions take precedence over the
            // legacy fixed-module specification in pre-review blueprints.
            if(r.Source.Review)foreach(var section in authored.Query(e.Box.Grow(AnchorTol)))
            {
                if(++probeWork>1_000_000||offsets.Count>=4096)
                {
                    heldOwners.Add(f.Id);
                    r.IncompleteFenceRings.Add(f.GroupId);
                    r.Source.Info("FENCE_ANCHOR_BUDGET");
                    offsets.Clear();
                    break;
                }
                var delta=section.Center-e.A;
                double t=delta.Dot(e.U);
                if(t<=AnchorTol||t>=length-AnchorTol||Math.Abs(delta.Cross(e.U))>AnchorTol)continue;
                offsets.Add(t);
            }
            offsets.Sort();
            List<double> marks=[0];
            foreach(double t in offsets)
                if(t-marks[^1]>AnchorTol)marks.Add(t);
            marks.Add(length);
            // Reject crowded or competing symbols locally. Treating a row
            // of bolt circles as structural posts can invalidate a plant.
            if(marks.Count>2)
            {
                bool ambiguous=false;
                for(int j=1;j<marks.Count;j++)
                {
                    var left=Build(e.A+e.U*marks[j-1],e.U,true);
                    var right=Build(e.A+e.U*marks[j],e.U,true);
                    if(marks[j]-marks[j-1]<=left.Radial(e.U)+right.Radial(e.U)+2*AnchorTol)
                    {ambiguous=true;break;}
                }
                if(ambiguous)
                {
                    heldOwners.Add(f.Id);
                    r.IncompleteFenceRings.Add(f.GroupId);
                    r.Source.Info("FENCE_ANCHOR_CONFLICT");
                    marks=[0,length];
                }
                else r.Source.Info("MEASURED_INTERIOR_POST",marks.Count-2);
            }
            List<double> stations=[0];
            for(int j=1;j<marks.Count;j++)
            {
                double low=marks[j-1],high=marks[j],d=high-low;
                int n=Math.Max(1,(int)Math.Ceiling((d-1e-6)/Module));
                double span=n>1&&d-(n-1)*Module<180?d/n:Module;
                for(int i=1;i<n;i++)
                    stations.Add(reverse?high-(n-i)*span:low+i*span);
                stations.Add(high);
            }
            return stations;
        }
        foreach(var f in r.Fences.OrderBy(f=>f.Status=="VERIFIED"?0:1))
        {
            double length=f.Edge.Length;
            if(!double.IsFinite(length)|| length<=0||length>Module*2000)
            {Miss("FENCE_SPAN_LIMIT");return;}
            var axis=f.Edge.U;
            // Fully surveyed rails already have a bearing at each joint. Never
            // add default module posts or attach an unrelated symbol to them.
            var stations=f.Survey?.Stations.Select(p=>(p-f.Edge.A).Dot(axis)).ToList()??Stations(f);
            double width=f.Survey!=null?f.Edge.Width:PanelThickness;
            for(int j=1;j<stations.Count;j++)
            {
                if(spans.Count>=Cap) {Miss("FENCE_SEGMENT_LIMIT");return;}
                double s=stations[j-1],t=stations[j];
                var a=f.Edge.A+axis*s; var b=f.Edge.A+axis*t;
                // All unique endpoints are physical anchors; first owner
                // owns shared corners, so two adjacent spans do not
                // clone the same post. Net safety gates retain both anchors.
                AnchoredPost At(V point,bool endpoint)=>Find(point)??(f.Survey!=null?
                    new(point,width,width,axis,false):Build(point,axis,endpoint||r.Source.Review));
                var p=At(a,j==1);
                var q=At(b,j==stations.Count-1);
                bool first=Install(f.Id,f.Status,p),last=Install(f.Id,f.Status,q);
                spans.Add(new($"S{spans.Count+1}",f.Id,a,b,first,last));
                double lo=Math.Max(0,(p.Point-a).Dot(axis)+p.Radial(axis));
                double hi=Math.Min(t-s,(q.Point-a).Dot(axis)-q.Radial(axis));
                if(hi-lo<=Assembly3dGeometry.Tol)
                { Miss("FENCE_PANEL_HAS_NO_SPAN");continue; }
                if(!TryAdd(Shape(f.Id,"fence_panel",f.Status,100,FenceHeight-100,
                    Assembly3dGeometry.Rect(a+axis*lo,a+axis*hi,width)))) return;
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
