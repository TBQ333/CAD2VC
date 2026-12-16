namespace Cad2Vc;

internal sealed partial class Assembly3d
{
    const double Floor=0, WallTop=3000; // shared blueprint.v1 parameter defaults (not measured heights)

    void Walls()
    {
        var embedded=r.Columns.Where(c=>c.Embedded).Select(c=>c.Id).ToHashSet();
        var columns=new Index<Body>(bodies.Where(b=>embedded.Contains(b.OwnerId)),b=>b.Bounds);
        var input=r.Walls.ToArray();
        var originalIndex=new Index<int>(Enumerable.Range(0,input.Length),i=>input[i].Edge.Box);
        int[] hostScore=new int[input.Length];
        for(int i=0;i<input.Length;i++)
        foreach(int j in originalIndex.Query(input[i].Edge.Box))
        {
            if(j<=i) continue;
            if(++trimWork>1_000_000) {Miss("JOIN_GRAPH_BUDGET");return;}
            var a=input[i].Edge;var b=input[j].Edge;
            if(!Assembly3dGeometry.Join(a,b,out double x,out double y)) continue;
            if(input[i].Status!=input[j].Status)
            {
                HoldMixed(input[i].Id,input[i].Status,input[j].Id,input[j].Status);
                continue;
            }
            bool ae=End(a,x),be=End(b,y);
            if(!ae&&be) hostScore[i]++;
            if(!be&&ae) hostScore[j]++;
        }
        var order=Enumerable.Range(0,input.Length).OrderBy(i=>input[i].Status=="VERIFIED"?0:1)
            .ThenByDescending(i=>hostScore[i]).ThenByDescending(i=>input[i].Edge.Length).ToArray();
        var ranks=new int[input.Length];
        for(int i=0;i<order.Length;i++) ranks[order[i]]=i;
        var wall=order.Select(i=>input[i]).ToArray();
        V[] Outline(int k)
        {
            int raw=order[k];var s=wall[k].Edge;
            double left=0,right=0;
            foreach(int j in originalIndex.Query(s.Box))
            {
                if(ranks[j]<=k||input[j].Status!=wall[k].Status) continue;
                var other=input[j].Edge;
                if(!Assembly3dGeometry.Join(s,other,out double a,out double b)||!End(s,a)||!End(other,b)) continue;
                double cap=other.Width/(2*Math.Abs(s.U.Cross(other.U)));
                if(a<=Assembly3dGeometry.Tol) left=Math.Max(left,cap);
                if(a>=s.Length-Assembly3dGeometry.Tol) right=Math.Max(right,cap);
            }
            return Assembly3dGeometry.Rect(s.A-s.U*left,s.B+s.U*right,s.Width);
        }
        var outlines=Enumerable.Range(0,wall.Length).Select(Outline).ToArray();
        var bounds=outlines.Select(Box.Around).ToArray();
        var idx=new Index<int>(Enumerable.Range(0,wall.Length),i=>bounds[i]);
        var volumes=new List<Body>[wall.Length];
        for(int i=0;i<wall.Length;i++)
        {
            var w=wall[i];
            List<Body> parts=[Shape(w.Id,"wall_body",w.Status,Floor,WallTop,outlines[i])];
            foreach(var c in columns.Query(bounds[i]))
            {
                if(w.Status=="VERIFIED"&&c.Status!="VERIFIED")
                {
                    if(parts.Any(p=>Hit(p,c))) heldOwners.Add(w.Id);
                    continue;
                }
                parts=Cut(parts,c);
            }
            foreach(int j in idx.Query(bounds[i]).Where(j=>j<i).OrderBy(j=>j))
            {
                if(w.Status=="VERIFIED"&&wall[j].Status!="VERIFIED"||
                    !Assembly3dGeometry.Junction(w.Edge,wall[j].Edge)) continue;
                foreach(var prior in volumes[j]) parts=Cut(parts,prior);
            }
            if(partial) return;
            volumes[i]=parts;
            if(parts.Count==0)
            {
                // Keep the measured envelope as review evidence, never as an
                // authoritative cutter. Its local peers are held during Measure.
                heldOwners.Add(w.Id);
                if(!issues.Contains("WALL_COMPLETELY_OCCLUDED")) issues.Add("WALL_COMPLETELY_OCCLUDED");
                r.Warn("AMBIGUOUS_GEOMETRY",w.Edge.Mid,w.GroupId,detail:"WALL_COMPLETELY_OCCLUDED");
                if(!TryAdd(Shape(w.Id,"wall_body",Result.Preview,Floor,WallTop,outlines[i]))) return;
                continue;
            }
            foreach(var p in parts)
                if(!TryAdd(Shape(p.OwnerId,p.Role,p.Status,p.ZMin,p.ZMax,p.Polygon!))) return;
        }
    }

    static bool End(Seg e,double t)=>t<=Assembly3dGeometry.Tol||t>=e.Length-Assembly3dGeometry.Tol;

    List<Body> Cut(List<Body> input,Body cutter)
    {
        List<Body> result=[];
        V[]? cp=cutter.Polygon;
        foreach(var part in input)
        {
            if(++trimWork>1_000_000||result.Count>4096) {Miss("WALL_TRIM_BUDGET");return [];}
            if(!part.Bounds.Touch(cutter.Bounds)||!Hit(part,cutter)) {result.Add(part);continue;}
            structureDependencies.Add((cutter.OwnerId,part.OwnerId));
            if(cp==null)
            {
                var circle=cutter.Cylinder!;
                cp=Assembly3dGeometry.CircleCut(circle.Center,circle.Radius);
            }
            double floor=Math.Max(part.ZMin,cutter.ZMin),roof=Math.Min(part.ZMax,cutter.ZMax);
            void Add(V[] p,double z0,double z1) =>
                result.Add(Shape(part.OwnerId,part.Role,part.Status,z0,z1,p));
            if(part.ZMin<floor) Add(part.Polygon!,part.ZMin,floor);
            if(part.ZMax>roof) Add(part.Polygon!,roof,part.ZMax);
            foreach(var shape in Assembly3dGeometry.Except(part.Polygon!,cp)) Add(shape,floor,roof);
        }
        return result;
    }

    void Heads()
    {
        var walls=r.Walls.ToDictionary(w=>w.Id);
        foreach(var o in r.Openings)
        {
            if(o.Kind=="safety_gate") continue;
            if(o.Peer==null||!walls.TryGetValue(o.HostId,out var first)||!walls.TryGetValue(o.Peer,out var second)||
                Math.Abs(o.Axis.Length-1)>.001 || o.Sill<0 || (o.Kind!="window"&&o.Sill>0))
            {Miss("INVALID_APERTURE_HOST");continue;}
            var host=first.Edge; var peer=second.Edge;
            double width=Math.Min(host.Width,peer.Width);
            var p=Assembly3dGeometry.BoxPoly(o.Center,o.Axis,o.Width,width);
            double bottom=o.Sill+(o.Height??2100);
            if(o.Sill>WallTop) {Miss("SILL_ABOVE_WALL");continue;}
            if(o.Kind=="window"&&o.Sill>Floor&&
               !TryAdd(Shape(o.Id,"sill",o.Status,Floor,o.Sill,p))) return;
            if(bottom<WallTop&&!TryAdd(Shape(o.Id,"lintel",o.Status,bottom,WallTop,p))) return;
        }
    }
}
