namespace Cad2Vc;

internal sealed partial class Spatial
{
    readonly List<(Face face,string kind)> rooms=[];
    readonly HashSet<string> markings=[];
    readonly HashSet<string> roomEdges=[];
    long arcLookups;

    // A virtual chord closes only a topological search. It is never a physical
    // member. Only a matching hinge or two jamb posts can witness an opening.
    void RoomsAndFences(List<Face> faces)
    {
        var strokes=plan.Edges.Where(e=>e.Length>=300&&!muted.Contains(e.Id)).ToArray();
        var nearby=new Index<Seg>(strokes,e=>e.Box);
        var postIx=new Index<Section>(posts,p=>new(p.Center,p.Center));
        bool Post(V p)=>postIx.Query(Box.Of(p,p).Grow(120)).Any(s=>s.Center.Distance(p)<=s.Width*.65+5);
        long bridgeLookups=0;
        HashSet<(V,V)> seen=[];
        bool capped=false;
        foreach(var s in strokes)
        {
            if(capped) break;
            foreach(var (p,u) in new[]{(s.A,s.U*(-1)),(s.B,s.U)})
            {
                if(!Post(p)&&!ArcNear(p)) continue;
                Seg? chord=null;
                foreach(var t in nearby.Query(Box.Of(p,p+u*5000).Grow(5)))
                {
                    if(++bridgeLookups>1_000_000) {capped=true; break;}
                    if(t==s||Math.Abs(t.U.Cross(u))>.01) continue;
                    foreach(var q in new[]{t.A,t.B})
                    {
                        var v=q-p;
                        if(v.Length is <500 or >5000 || v.Dot(u)<0||Math.Abs(v.Cross(u))>5) continue;
                        if(chord is { } best && v.Length>=best.Length) continue;
                        if((Post(p)&&Post(q)) || Hinge(p,q,350)!=null) chord=new(p,q,"~"+s.Id+":"+t.Id);
                    }
                }
                if(capped) break;
                if(chord is { } gap && seen.Add((gap.A,gap.B)))
                {
                    seen.Add((gap.B,gap.A));
                    bridges.Add(gap);
                }
            }
        }
        if(capped) { plan.Miss("BRIDGE_BUDGET"); bridges.Clear(); }
        if(bridges.Count>0 || islands.Count>0 || muted.Count>0)
            faces=Arrangement.Build(plan,[..strokes,..bridges]);
        var islandIx=new Index<int>(Enumerable.Range(0,islands.Count),i=>islands[i]);
        var colIx=new Index<Result.Column>(r.Columns,s=>new(s.Shape.Center,s.Shape.Center));
        var reserved=new HashSet<(V,V)>();
        HashSet<string> assigned=[];
        foreach(var face in faces.OrderBy(f=>f.Area))
        {
            if(face.Area<1e6 || face.Ring.Length>2048) continue;
            var labels=words.Query(face.Bounds).Where(l=>face.Inside(l.At)&&assigned.Add(l.Id)).ToArray();
            bool room=labels.Any(l=>l.Room);
            bool mark=labels.Any(l=>l.Mark), conveyor=labels.Any(l=>l.Transport);
            var actual=face.Ring.Where(e=>e.Id[0]!='~').ToArray();
            if(actual.Length<3) continue;
            if(mark||conveyor)
            {
                foreach(var s in actual) markings.Add(s.Id);
                r.Warn(room?"CONFLICTING_ANCHORS":mark?"FLOOR_MARKING":"TRANSPORT_ENVELOPE",
                    face.Bounds.Mid,null,room?"RED":"INFO");
                continue;
            }
            int device=-1;
            var inside=islandIx.Query(face.Bounds).Where(i=>face.Inside(islands[i].Mid)).ToArray();
            foreach(int i in inside)
            {
                var box=islands[i];
                double clearance=actual.Min(s=>s.Dist(box.Mid)-.5*(Math.Abs(s.U.Y)*box.Size.X+Math.Abs(s.U.X)*box.Size.Y));
                if(clearance is >=399.99 and <=2800.01) { device=i; break; }
            }
            if(inside.Length>0 && !room)
            {
                int postCount=postIx.Query(face.Bounds.Grow(120)).Count(p=>actual.Any(s=>s.Dist(p.Center)<=p.Width*.65+5));
                bool marked=labels.Any(s=>s.Safety);
                bool swinging=face.Ring.Any(e=>e.Id[0]=='~'&&Hinge(e.A,e.B,60)!=null);
                if(device>=0 && (postCount>=3 || marked || swinging))
                {
                    string id=r.GroupId;
                    HashSet<V> occupied=[];
                    int count=0;
                    foreach(var e in actual)
                    {
                        if(!reserved.Add((e.A,e.B))) continue;
                        reserved.Add((e.B,e.A));
                        fenceSource.Add(e.Id);
                        r.Fences.Add(new($"F{r.Fences.Count+1}",id,e,occupied.Add(e.A),occupied.Add(e.B),$"D{device+1}"));
                        count++;
                    }
                    if(count==0) continue;
                    r.Groups.Add(new(id,"fence_ring","设备区外缘屏障",count,
                        ["outside_dense_leaf_or_cluster","supported_boundary",marked?"safety_anchor":swinging?"swing_gap":"post_support"],actual[0].Mid));
                    foreach(var g in face.Ring.Where(e=>e.Id[0]=='~'))
                    {
                        var h=r.Fences.FirstOrDefault(f=>f.GroupId==id && f.Edge.Dist(g.A)<.1);
                        if(h!=null) r.Openings.Add(new($"O{r.Openings.Count+1}",h.Id,"safety_gate",g.Mid,g.Length,[g.Id]));
                    }
                }
                else
                {
                    foreach(var s in actual) markings.Add(s.Id);
                    r.Warn("AMBIGUOUS_ISLAND_EDGE",actual[0].Mid);
                }
                continue;
            }
            var insideColumns=colIx.Query(face.Bounds).Count(c=>face.Inside(c.Shape.Center));
            bool enclosing=insideColumns>=4 || face.Ring.Any(e=>e.Id[0]=='~'&&Hinge(e.A,e.B,60)!=null);
            if(!room&&!enclosing)
            {
                if(face.Area>=4e6 && face.Area*2/face.Ring.Sum(e=>e.Length)>550)
                    r.Warn("UNLABELED_CLOSED_FACE",actual[0].Mid);
                continue;
            }
            if(face.Area*2/face.Ring.Sum(e=>e.Length)<=550) continue;
            foreach(var e in actual) roomEdges.Add(e.Id);
            rooms.Add((face,room?"single_line_room":"single_line_envelope"));
        }
    }

    bool ArcVisit()
    {
        if(++arcLookups<=1_000_000) return true;
        if(arcLookups==1_000_001) plan.Miss("HINGE_BUDGET");
        return false;
    }

    bool ArcNear(V p)
    {
        foreach(var tree in arcPoints)
        foreach(var a in tree.Query(Box.Of(p,p).Grow(350)))
        {
            if(!ArcVisit()) return false;
            if(a.Center.Distance(p)<350||a.End1.Distance(p)<350||a.End2.Distance(p)<350) return true;
        }
        return false;
    }

    Sweep? Hinge(V p,V q,double radius)
    {
        double gap=p.Distance(q);
        foreach(var (a,b) in new[]{(p,q),(q,p)})
        foreach(var sweep in arcPoints[0].Query(Box.Of(a,a).Grow(radius)))
        {
            if(!ArcVisit()) return null;
            if(Math.Abs(gap-sweep.Radius)<=30 && sweep.Center.Distance(a)<=radius &&
                Math.Min(sweep.End1.Distance(b),sweep.End2.Distance(b))<=radius &&
                Math.Abs((b-sweep.Center).Cross(q-p))<=radius*gap) return sweep;
        }
        return null;
    }
}
