namespace Cad2Vc;

internal sealed partial class Assembly3d
{
    const double Floor=0;
    double WallTop=>r.Source.Dimensions.Wall;

    void Walls()
    {
        var embedded=r.Columns.Where(c=>c.Embedded).Select(c=>c.Id).ToHashSet();
        var periodic=r.Groups.Where(Periodic).Select(g=>g.Id).ToHashSet(StringComparer.Ordinal);
        var knownColumns=r.Columns.Where(c=>periodic.Contains(c.GroupId)).Select(c=>c.Id).ToHashSet(StringComparer.Ordinal);
        var abutments=r.Groups.Where(g=>g.Kind=="column_grid"&&
            (g.Evidence.Contains("frame_symbol")&&g.Evidence.Contains("measured_abutment")||
             g.Evidence.Contains("paired_reveal_posts")&&g.Evidence.Contains("repeated_enclosure")))
            .Select(g=>g.Id).ToHashSet(StringComparer.Ordinal);
        var rectangularGrid=r.Columns.Where(c=>c.Embedded&&c.Shape.Shape=="rect"&&
            (knownColumns.Contains(c.Id)||abutments.Contains(c.GroupId)))
            .Select(c=>c.Id).ToHashSet(StringComparer.Ordinal);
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
            string? enclosingColumn=null;
            bool edgeRemnant=false;
            foreach(var c in columns.Query(bounds[i]))
            {
                if(w.Status=="VERIFIED"&&c.Status!="VERIFIED")
                {
                    if(parts.Any(p=>Hit(p,c))) heldOwners.Add(w.Id);
                    continue;
                }
                if(parts.Count==0)break;
                var prior=parts;
                parts=Cut(parts,c);
                if(partial)return;
                bool rectangle=rectangularGrid.Contains(c.OwnerId);
                if(!knownColumns.Contains(c.OwnerId)&&!rectangle)continue;
                if(parts.Count==0&&ContainsWholeColumnMaterial(c,outlines[i]))
                {enclosingColumn=c.OwnerId;break;}
                if(!rectangle||parts.Count==0)continue;
                var unchanged=prior.ToHashSet(ReferenceEqualityComparer.Instance);
                int removed=parts.RemoveAll(p=>!unchanged.Contains(p)&&ColumnSkin(c,p,w.Edge));
                if(removed>0)
                {
                    r.Source.Info("COLUMN_EDGE_SKIN",removed);
                    if(parts.Count==0){edgeRemnant=true;break;}
                }
            }
            foreach(int j in idx.Query(bounds[i]).Where(j=>j<i).OrderBy(j=>j))
            {
                if(w.Status=="VERIFIED"&&wall[j].Status!="VERIFIED"||
                    !Assembly3dGeometry.Junction(w.Edge,wall[j].Edge)&&!SteppedCap(w,wall[j])) continue;
                foreach(var prior in volumes[j]) parts=Cut(parts,prior);
            }
            if(partial) return;
            volumes[i]=parts;
            if(parts.Count==0)
            {
                if((enclosingColumn!=null||edgeRemnant)&&r.Groups.Any(g=>g.Id==w.GroupId)&&r.Groups.Count<8192)
                {
                    // No resolvable independent wall body survives the trim.
                    // Retain its 2D source reference and block its aperture,
                    // but do not reinsert a coincident 3D preview solid.
                    string reason=MarkSubsumedWall(order[i],w,edgeRemnant);
                    if(enclosingColumn!=null&&!edgeRemnant)
                        r.EnclosedWalls[r.Walls[order[i]].GroupId]=enclosingColumn;
                    if(!issues.Contains(reason))issues.Add(reason);
                    continue;
                }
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

    // An L cap on a stepped facade can reach the next parallel return.
    // Trim only cap overlap, never overlapping centre spans or other families.
    static bool SteppedCap(Result.Wall a,Result.Wall b)
    {
        if(a.SourceKind!="symmetric_section"||b.SourceKind!=a.SourceKind)return false;
        var s=a.Edge;var t=b.Edge;
        if(Math.Abs(s.U.Cross(t.U))>.00001||Math.Abs(s.Width-t.Width)>1)return false;
        double x=(t.A-s.A).Dot(s.U),y=(t.B-s.A).Dot(s.U);
        return Math.Max(x,y)<=0||Math.Min(x,y)>=s.Length;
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
            foreach(var shape in Assembly3dGeometry.Except(part.Polygon!,cp))
            {
                if(ResolvedCut(shape))Add(shape,floor,roof);
                else r.Source.Info("SUB_TOLERANCE_CUT");
            }
        }
        return result;
    }

    void Heads()
    {
        var walls=r.Walls.ToDictionary(w=>w.Id);
        ILookup<string,Body>? wallMaterial=null;
        HashSet<string> heldFramed=[];
        foreach(var o in r.Openings)
        {
            if(o.Kind=="safety_gate") continue;
            if(o.Peer==null||!walls.TryGetValue(o.HostId,out var first)||!walls.TryGetValue(o.Peer,out var second)||
                Math.Abs(o.Axis.Length-1)>.001 || o.Sill<0 || (o.Kind!="window"&&o.Sill>0))
            {Miss("INVALID_APERTURE_HOST");continue;}
            var host=first.Edge; var peer=second.Edge;
            double width=Math.Min(host.Width,peer.Width);
            var p=Assembly3dGeometry.BoxPoly(o.Center,o.Axis,o.Width,width);
            double bottom=o.Sill+(o.Height??r.Source.Dimensions.Door);
            if(o.Sill>WallTop) {Miss("SILL_ABOVE_WALL");continue;}
            bool framed=r.Source.MeasuredFramedOpenings.TryGetValue(o.Id,out var span);
            if(framed||o.Gross-o.Width>Assembly3dGeometry.Tol)
            {
                wallMaterial??=bodies.Where(b=>b.Role=="wall_body").ToLookup(b=>b.OwnerId,StringComparer.Ordinal);
                if(!framed||o.Kind!="swing_door"||bottom<WallTop&&
                    !TryFramedLintel(o,span,host,peer,width,bottom,wallMaterial[o.HostId],wallMaterial[o.Peer],out p))
                {
                    // Preserve local review evidence without linking an
                    // absent solid to a net aperture or poisoning remote work.
                    heldFramed.Add(o.Id);
                    heldOwners.Add(o.HostId);
                    heldOwners.Add(o.Peer);
                    r.Local("UNPROVEN_FRAMED_LINTEL_CONTACT",o.Center);
                    continue;
                }
            }
            if(o.Kind=="window"&&o.Sill>Floor&&
               !TryAdd(Shape(o.Id,"sill",o.Status,Floor,o.Sill,p))) return;
            if(bottom<WallTop&&!TryAdd(Shape(o.Id,"lintel",o.Status,bottom,WallTop,p))) return;
        }
        if(heldFramed.Count>0)r.Openings.RemoveAll(o=>heldFramed.Contains(o.Id));
    }

    bool TryFramedLintel(Result.Opening opening,MeasuredFramedSpan span,Seg host,Seg peer,double width,double bottom,
        IEnumerable<Body> hostSolids,IEnumerable<Body> peerSolids,out V[] lintel)
    {
        lintel=[];
        const double tol=Assembly3dGeometry.Tol;
        V start=span.HostEnd,end=span.PeerEnd,axis=span.HostAxis;
        if(!start.Valid||!end.Valid||!axis.Valid||!opening.Center.Valid||
           !double.IsFinite(width)||width<=tol||!(Math.Abs(axis.Length-1)<1e-7)||
           !(Math.Abs(axis.Cross(opening.Axis))<1e-7))return false;
        V d=end-start;
        double distance=d.Dot(axis),t=(opening.Center-start).Dot(axis);
        double left=t-opening.Width*.5,right=distance-t-opening.Width*.5;
        if(!(Math.Abs(d.Cross(axis))<=2+tol&&Math.Abs(distance-opening.Gross)<=tol&&
             Math.Abs((opening.Center-start).Cross(axis))<=tol&&
             left>=20-tol&&left<=120+tol&&right>=20-tol&&right<=120+tol))return false;
        bool EndDirection(Seg wall,V endPoint,out V outward)
        {
            if(endPoint.Distance(wall.A)<=tol&&endPoint.Distance(wall.B)>tol){outward=wall.U*(-1);return true;}
            if(endPoint.Distance(wall.B)<=tol&&endPoint.Distance(wall.A)>tol){outward=wall.U;return true;}
            outward=default;return false;
        }
        if(!EndDirection(host,start,out V entry)||!EndDirection(peer,end,out V exit)||
            entry.Dot(axis)<=0||exit.Dot(axis)>=0||Math.Abs(entry.Cross(axis))>1e-7||
            Math.Abs(exit.Cross(axis))>.001)return false;
        V na=entry.Left*(width*.5),nb=exit.Left*(-width*.5);
        V[] polygon=[start-na,end-nb,end+nb,start+na];
        for(int i=0;i<polygon.Length;i++)
        {
            V edge=polygon[(i+1)%polygon.Length]-polygon[i];
            if(edge.Cross(polygon[(i+2)%polygon.Length]-polygon[(i+1)%polygon.Length])<=tol)return false;
        }
        static bool TouchCovered(V point,V[] wall)
        {
            for(int i=0;i<wall.Length;i++)
            {
                V edge=wall[(i+1)%wall.Length]-wall[i];
                if(edge.Cross(point-wall[i]) < -Assembly3dGeometry.Tol*edge.Length)return false;
            }
            return true;
        }
        bool Supported(IEnumerable<Body> solids,V a,V b)
        {
            bool contacts=false;
            foreach(var solid in solids)
            {
                if(solid.Polygon is not {} wall)continue;
                if(solid.ZMax>bottom+tol&&solid.ZMin<WallTop-tol&&
                   Assembly3dGeometry.Intersects(polygon,wall))return false;
                if(solid.ZMin<=bottom+tol&&solid.ZMax>=WallTop-tol&&
                   TouchCovered(a,wall)&&TouchCovered(b,wall))contacts=true;
            }
            return contacts;
        }
        if(!Supported(hostSolids,start-na,start+na)||!Supported(peerSolids,end-nb,end+nb))return false;
        lintel=polygon;
        return true;
    }
}
