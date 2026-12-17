namespace Cad2Vc;

internal sealed partial class Spatial
{
    // Two thin panels parked on either side of a central seam. Their
    // reference line is the clear opening, never a wall face to extrude.
    sealed record Slide(Seg Line,V Outside,Seg First,Seg Last)
    {
        public double Depth=>First.Length;
        public Seg Jamb(V end)=>Line.A.Distance(end)<.05?First:Last;
    }

    List<Slide> SlidingReveals()
    {
        var found=new List<Slide>();
        const double tol=.05;
        if(r.Walls.Count<3)return found;
        var tips=new Index<Seg>(plan.Edges.Where(s=>s.Width==0&&s.Length is >=60 and <=550&&
            !ambiguousIds.Contains(s.Id)&&!plan.Dashed.Contains(s.Id)),s=>s.Box);
        int visits=0;
        foreach(var pack in plan.Edges.Where(e=>e.Width==0&&!plan.Dashed.Contains(e.Id)&&
            !ambiguousIds.Contains(e.Id)).GroupBy(e=>Scope(e.Id)))
        {
            if(pack.Count() is <9 or >32)continue;
            var lines=pack.ToArray();
            bool Has(V a,V b)=>lines.Any(s=>s.A.Distance(a)<tol&&s.B.Distance(b)<tol||
                s.B.Distance(a)<tol&&s.A.Distance(b)<tol);
            foreach(var line in lines)
            {
                if(line.Length is <750 or >6400)continue;
                var u=line.U;
                var half=lines.Where(l=>Parallel(l,u)&&Math.Abs(2*l.Length-line.Length)<tol).ToArray();
                if(half.Length!=4)continue;
                var first=half.Where(h=>(h.Mid-line.Mid).Dot(u)<0).ToArray();
                var last=half.Except(first).ToArray();
                if(first.Length!=2||last.Length!=2)continue;
                bool Panel(Seg[] pair)
                {
                    var a=pair[0];var b=pair[1];
                    var delta=b.Mid-a.Mid;
                    return delta.Length is >=15 and <=100&&Math.Abs(delta.Dot(u))<tol&&
                        Has(a.A,a.A+delta)&&Has(a.B,a.B+delta);
                }
                if(!Panel(first)||!Panel(last))continue;
                var a=(first[0].Mid+first[1].Mid)*.5;
                var b=(last[0].Mid+last[1].Mid)*.5;
                var offset=(a+b)*.5-line.Mid;
                double seam=(b-a).Dot(u)-line.Length*.5;
                if(Math.Abs(offset.Dot(u))>tol||offset.Length is <10 or >250||
                    Math.Abs((a-b).Cross(u))>tol||seam<-tol||seam>line.Length*.20||
                    Math.Abs(first[0].Mid.Distance(first[1].Mid)-last[0].Mid.Distance(last[1].Mid))>tol)continue;
                var outside=u.Left*(offset.Dot(u.Left)>0?-1:1);
                Seg? Return(V point)
                {
                    Seg? match=null;
                    foreach(var edge in tips.Query(Box.Of(point,point).Grow(tol)))
                    {
                        if(++visits>200000)return null;
                        if(!Parallel(edge,outside)||!InPlan(line.Id,Scope(edge.Id))||
                            Math.Min(edge.A.Distance(point),edge.B.Distance(point))>tol||
                            (edge.Mid-point).Dot(outside)<0)continue;
                        if(match is {} prior)
                        {
                            // Retracing the same jamb is not a second depth.
                            if(!SameDiscipline(prior.Id,edge.Id)||prior.Mid.Distance(edge.Mid)>.01||
                                Math.Abs(prior.Length-edge.Length)>.01)return null;
                            continue;
                        }
                        match=edge;
                    }
                    return match;
                }
                if(visits>200000){plan.Info("PANEL_SEARCH_LIMIT");return found;}
                if(Return(line.A) is not {} p||Return(line.B) is not {} q||
                    !SameDiscipline(p.Id,q.Id)||Math.Abs(p.Length-q.Length)>tol)continue;
                found.Add(new(line,outside,p,q));
            }
        }
        return found;
    }

    // The crossed core, both revealed openings and measured inner returns
    // must all agree in local coordinates. This is not a rule about any
    // particular drawing orientation, named layer or car dimension.
    static bool CrossedCore(Seg[] lines,V u,V v,V center,double depth,double width)
    {
        const double tol=.05;
        var inner=lines.Where(e=>new[]{e.A,e.B}.All(p=>Math.Abs((p-center).Dot(v))<depth/2-tol&&
            Math.Abs((p-center).Dot(u))<width*.96)).ToArray();
        if(inner.Length>600)return false;
        bool Has(V a,V b)=>inner.Any(e=>e.A.Distance(a)<tol&&e.B.Distance(b)<tol||
            e.B.Distance(a)<tol&&e.A.Distance(b)<tol);
        foreach(var d in inner)
        {
            var dx=u*d.D.Dot(u);
            var dy=v*d.D.Dot(v);
            if(dx.Length<width*.65||dy.Length<depth*.50||Math.Abs((d.Mid-center).Dot(u))>.1*width||
                Math.Abs((d.Mid-center).Dot(v))>.12*depth)continue;
            var a=d.A+dx;var b=d.A+dy;
            if(Has(a,b)&&Has(a,d.A)&&Has(a,d.B)&&Has(b,d.A)&&Has(b,d.B))return true;
        }
        return false;
    }

    sealed record CoreSkin(Seg Axis,string[] Sources);
    List<CoreSkin>? CoreOutline(Slide a,Slide b,Seg[] lines,Index<Result.Wall> walls)
    {
        var u=a.Line.U;var v=a.Outside*(-1);
        double h=(b.Line.Mid-a.Line.Mid).Dot(v),t=a.Depth;
        var center=(a.Line.Mid+b.Line.Mid)*.5;
        if(!CrossedCore(lines,u,v,center,h,a.Line.Length))return null;
        var skins=new List<CoreSkin>();
        foreach(int sign in new[]{-1,1})
        {
            var direction=u*sign;
            var p=a.Line.Mid+direction*(a.Line.Length*.5);
            var q=b.Line.Mid+direction*(a.Line.Length*.5);
            Seg? Arm(V at)
            {
                var candidates=lines.Where(s=>Parallel(s,u)&&s.Length>=t&&s.Length<=a.Line.Length*2&&
                    Math.Min(s.A.Distance(at),s.B.Distance(at))<.05&&(s.Mid-at).Dot(direction)>0)
                    .OrderBy(s=>s.Length).ToArray();
                if(candidates.Length==0||candidates[^1].Length-candidates[0].Length>.05)return null;
                return candidates[0];
            }
            if(Arm(p) is not {} first||Arm(q) is not {} last||Math.Abs(first.Length-last.Length)>.05)return null;
            double span=(first.Length+last.Length)*.5;
            var side=p+direction*span;
            var web=new Seg(side+direction*(t/2)-v*t,side+direction*(t/2)+v*(h+t),first.Id,t);
            bool Face(Seg l,V point)=>Parallel(l,v)&&Math.Abs((l.Mid-point).Cross(v))<.02;
            var inner=lines.Where(s=>Face(s,side)).ToArray();
            var outer=lines.Where(s=>Face(s,side+direction*t)).ToArray();
            var mid=side+v*(h/2);
            // At a return the outside skin may stop at the cross wall.
            // A central gap is never justified by matching end positions.
            double centerSpan=h-Math.Min(t*4,h*.33);
            if(inner.Length==0||outer.Length==0)return null;
            bool Supported(Seg[] rails,V at)
            {
                if(Covered(rails,at,v,centerSpan))return true;
                var ties=new List<Seg>();
                var window=Box.Of(at-v*(centerSpan*.5),at+v*(centerSpan*.5)).Grow(.05);
                foreach(var wall in walls.Query(window))
                {
                    var arm=wall.Edge;
                    if(wall.Status!="VERIFIED"||wall.SourceKind!="medial_axis_double"||
                        Math.Abs(arm.U.Dot(v))>1e-6||Math.Abs(arm.Width-t)>.02)continue;
                    foreach(var tip in new[]{arm.A,arm.B})
                    {
                        if(Math.Abs((tip-at).Cross(v))>.02)continue;
                        var join=new Seg(tip-v*(t/2),tip+v*(t/2),arm.Id);
                        if(rails.Any(s=>s.Dist(join.A)<.02)&&rails.Any(s=>s.Dist(join.B)<.02))ties.Add(join);
                    }
                }
                return ties.Count is >0 and <=4&&Covered(rails.Concat(ties),at,v,centerSpan);
            }
            if(!Supported(inner,mid)||!Supported(outer,mid+direction*t))return null;
            string[] portal=[a.Line.Id,b.Line.Id,a.Jamb(p).Id,b.Jamb(q).Id];
            string[] faces=[inner.OrderByDescending(s=>s.Length).First().Id,
                outer.OrderByDescending(s=>s.Length).First().Id];
            skins.Add(new(web,[..faces,..portal]));
            foreach(var (door,at,arm) in new[]{(a,p,first),(b,q,last)})
            {
                var start=at+door.Outside*(t/2);
                var end=start+direction*span;
                skins.Add(new(new(start,end,arm.Id,t),[arm.Id,..faces,..portal]));
            }
        }
        return skins;
    }

    void RestoreSlidingReturns()
    {
        var entries=SlidingReveals();
        if(entries.Count<2)return;
        var seen=new HashSet<Slide>();
        var webs=new List<(Seg Web,V Center)>();
        var ink=new Index<Seg>(plan.Edges.Where(e=>e.Width==0&&!plan.Dashed.Contains(e.Id)&&
            !ambiguousIds.Contains(e.Id)&&!fenceSource.Contains(e.Id)),e=>e.Box);
        var openings=new Index<Slide>(entries,s=>new(s.Line.Mid,s.Line.Mid));
        var walls=new Index<Result.Wall>(r.Walls,w=>w.Edge.Box.Grow(w.Edge.Width));
        var devices=new Index<Box>(plan.Devices,b=>b);
        var solids=new Index<SolidRegion>(plan.Obstructions,s=>s.Bounds);
        var painted=new Index<Seg>(plan.Edges.Where(e=>e.Width>0).Concat(plan.Filled)
            .Concat(plan.PeeledStrokes.Where(e=>e.Width>0)),e=>e.Box.Grow(e.Width));
        var previous=new List<V[]>();
        int work=0;
        foreach(var a in entries)
        {
            if(seen.Contains(a))continue;
            var u=a.Line.U;var v=a.Outside*(-1);
            var near=openings.Query(Box.Of(a.Line.Mid,a.Line.Mid+v*15000).Grow(.05)).Take(129).ToArray();
            if(near.Length>128)continue;
            var mates=near.Where(s=>!seen.Contains(s)&&SameDiscipline(a.First.Id,s.First.Id)&&
                Math.Abs(s.Depth-a.Depth)<.02&&s.Outside.Dot(v)>.9999999&&
                Math.Abs(s.Line.Length-a.Line.Length)<.02&&Math.Abs((s.Line.Mid-a.Line.Mid).Dot(u))<.02&&
                (s.Line.Mid-a.Line.Mid).Dot(v)>1400).ToArray();
            if(mates.Length!=1)continue;
            var b=mates[0];
            var area=Box.Around(new[]{a.Line.A,a.Line.B,b.Line.A,b.Line.B}).Grow(2*a.Line.Length+2*a.Depth);
            var local=ink.Query(area).Take(4097).ToArray();
            if((work+=local.Length)>400000){plan.Info("SLIDING_RETURN_LIMIT");return;}
            if(local.Length>4096)continue;
            var lines=local.Where(s=>SameDiscipline(a.First.Id,s.Id)).ToArray();
            var skins=CoreOutline(a,b,lines,walls);
            if(skins==null)continue;
            var recovered=new List<CoreSkin>();
            var witness=new HashSet<string>();
            int anchored=0;
            bool Complete(CoreSkin skin)
            {
                var e=skin.Axis;
                var box=e.Box.Grow(e.Width*.5+.02);
                var poly=Outline(e);
                var cuts=new List<(double Low,double High)>();
                foreach(var w in walls.Query(box))
                {
                    if(++work>400000)return false;
                    var other=Outline(w.Edge);
                    if(!Assembly3dGeometry.Intersects(poly,other))continue;
                    if(w.Status!="VERIFIED"||w.SourceKind!="medial_axis_double"||
                        Math.Abs(w.Edge.Width-e.Width)>.02||
                        Math.Min(Math.Abs(w.Edge.U.Cross(e.U)),Math.Abs(w.Edge.U.Dot(e.U)))>1e-6)return false;
                    if(other.Min(p=>(p-e.A).Cross(e.U))>-e.Width/2+.02||
                        other.Max(p=>(p-e.A).Cross(e.U))<e.Width/2-.02)return false;
                    cuts.Add((other.Min(p=>(p-e.A).Dot(e.U)),other.Max(p=>(p-e.A).Dot(e.U))));
                    witness.Add(w.Id);
                }
                if(cuts.Count>0)anchored++;
                double start=0;
                void Add(double lo,double hi)
                {
                    if(hi-lo>.02)
                        recovered.Add(skin with {Axis=e with {A=e.A+e.U*lo,B=e.A+e.U*hi}});
                }
                foreach(var (lo,hi) in cuts.OrderBy(c=>c.Low))
                {
                    Add(start,lo);
                    start=Math.Max(start,hi);
                }
                Add(start,e.Length);
                return true;
            }
            if(!skins.All(Complete)||recovered.Count is <1 or >16||anchored<3||witness.Count<3)continue;
            var zone=Box.Around(skins.SelectMany(s=>new[]{s.Axis.A,s.Axis.B}));
            if(words.Query(zone).Any(l=>l.Mark||l.Transport||l.Safety))continue;
            bool Blocked(CoreSkin piece)
            {
                if(piece.Axis.Length<49.99)return true;
                var poly=Outline(piece.Axis);
                var box=Box.Around(poly);
                bool Hit(V[] other)=>Assembly3dGeometry.Intersects(poly,other);
                return previous.Any(Hit)||painted.Query(box).Any(m=>m.Width>0&&Hit(Outline(m)))||
                    devices.Query(box).Any(b=>Hit(islandHull.GetValueOrDefault(b)??Hull.Corners(b)))||
                    solids.Query(box).Any(s=>r.PaintOwner(s)==null&&Hit(s.Polygon))||
                    r.DoorMotion!=null&&r.DoorMotion.Query(box).Any(m=>Hit(m.Threshold)||m.Sectors.Any(t=>t.Penetrates(poly)))||
                    passageSite!=null&&passageSite.Query(box).Any(m=>Hit(Outline(m.Span)))||
                    r.Fences.Any(f=>f.Edge.Box.Grow(150).Touch(box))||
                    r.Openings.Any(o=>o.Axis.Length>.99&&Hit(Assembly3dGeometry.BoxPoly(o.Center,o.Axis,Math.Max(o.Gross,o.Width),550)));
            }
            if(recovered.Any(Blocked))continue;
            if(r.Groups.Count>=8192||r.Walls.Count+recovered.Count>50000){plan.Info("SLIDING_GROUP_LIMIT");break;}
            string group=r.GroupId;
            foreach(var piece in recovered)
            {
                r.Walls.Add(new($"W{r.Walls.Count+1}",group,piece.Axis,"medial_axis_double",
                    piece.Sources.Distinct().ToArray(),"VERIFIED"));
                previous.Add(Outline(piece.Axis));
            }
            r.Groups.Add(new(group,"wall_partition","对开滑门周边实测墙段",recovered.Count,
                ["medial_axis_double","measured_common_support","height_unconfirmed","opposed_sliding_portals"],
                zone.Mid,"VERIFIED"));
            plan.Info("PAIRED_SLIDING_PORTALS",2);
            seen.Add(a);
            seen.Add(b);
            foreach(var skin in skins.Where(s=>Parallel(s.Axis,v)))webs.Add((skin.Axis,zone.Mid));
        }
        RepeatedRevealPosts(webs);
    }

    // An outlined corner post is independent of the boxed car symbol.
    // Require two actual sections, one at each opening of the same web,
    // corroborated by a second enclosure. Keep the original station and
    // angle even where an outline has a submillimetre drafting offset.
    void RepeatedRevealPosts(List<(Seg Web,V Center)> webs)
    {
        if(webs.Count<4||confirmedStations.Count<4)return;
        var shapes=new Index<Section>(plan.Sections.Where(s=>s.Shape=="rect"&&
            s.Width is >=250 and <=900&&s.Depth is >=250 and <=900&&s.Id.Split('+').Length==4),
            s=>new(s.Center,s.Center));
        var columns=new Index<Result.Column>(r.Columns,s=>ColumnMaterialBounds(s.Shape));
        var devices=new Index<Box>(plan.Devices,b=>b);
        var obstacles=new Index<SolidRegion>(plan.Obstructions,o=>o.Bounds);
        // A line from a neighbouring drawing block may share a corner
        // exactly after a change of basis. It does not participate in the
        // post's closed outline. Inspect four actual sides within ONE
        // discipline here without changing the general tee exclusion.
        var edges=new Index<Seg>(plan.Edges.Where(s=>s.Width==0&&s.Length is >=249.99 and <=900.01&&
            !plan.Dashed.Contains(s.Id)&&!ambiguousIds.Contains(s.Id)),e=>e.Box);
        Section? LocalSquare(V point,Seg web)
        {
            var u=web.U;var v=u.Left;
            var local=edges.Query(Box.Of(point,point).Grow(web.Width*1.6+2)).Take(129).ToArray();
            if(local.Length>128)return null;
            double size=2*web.Width;
            var sides=local.Where(s=>Math.Abs(s.Length-size)<.02&&
                Math.Min(Math.Abs(s.U.Cross(u)),Math.Abs(s.U.Dot(u)))<1e-7&&
                InPlan(s.Id,Scope(web.Id))).ToArray();
            Section? observed=null;
            foreach(var first in sides)
            {
                if(!Parallel(first,u)||(first.Mid-point).Dot(v)>0)continue;
                V center=first.Mid+v*(first.Length*.5);
                if(center.Distance(point)>1)continue;
                var frame=Assembly3dGeometry.BoxPoly(center,u,first.Length,first.Length);
                var ids=new List<string>();
                for(int j=0;j<4;j++)
                {
                    var a=frame[j];var b=frame[(j+1)%4];
                    var candidates=sides.Where(s=>SameDiscipline(s.Id,first.Id)&&
                        (s.A.Distance(a)<.001&&s.B.Distance(b)<.001||s.A.Distance(b)<.001&&s.B.Distance(a)<.001)).ToArray();
                    if(candidates.Length!=1)break;
                    ids.Add(candidates[0].Id);
                }
                if(ids.Distinct().Count()!=4)continue;
                if(observed!=null)return null;
                observed=new(center,first.Length,first.Length,u.Angle*180/Math.PI,"rect",string.Join("+",ids));
            }
            return observed;
        }
        var observed=new List<(Seg Web,V Center,Section First,Section Last)>();
        foreach(var (web,center) in webs)
        {
            var outward=web.U.Left*((web.Mid-center).Dot(web.U.Left)>0?1:-1);
            var edge=outward*(web.Width*.5);
            Section? Post(V position)
            {
                var near=shapes.Query(Box.Of(position,position).Grow(1)).Take(2).ToArray();
                if(near.Length>1)return null;
                var q=near.Length==1?near[0]:LocalSquare(position,web);
                if(q==null)return null;
                var ids=q.Id.Split('+');
                var axis=V.Polar(q.Yaw*Math.PI/180);
                if(q.Center.Distance(position)>1||Math.Abs(q.Width-q.Depth)>.02||
                    Math.Abs(q.Width-2*web.Width)>1||Math.Min(Math.Abs(axis.Dot(web.U)),Math.Abs(axis.Cross(web.U)))>1e-6||
                    ids.Any(id=>ambiguousIds.Contains(id)||!SameDiscipline(id,ids[0])||plan.Dashed.Contains(id))||
                    !InPlan(ids[0],Scope(web.Id)))return null;
                var bounds=ColumnMaterialBounds(q);
                if(columns.Query(bounds).Any()||obstacles.Query(bounds).Any()||devices.Query(bounds).Any()||
                    words.Query(bounds).Any(l=>l.Mark||l.Transport||l.Safety||l.Opening!=null))return null;
                return q;
            }
            if(Post(web.A+web.U*web.Width+edge) is {} first&&Post(web.B-web.U*web.Width+edge) is {} last&&
                SameDiscipline(first.Id.Split('+')[0],last.Id.Split('+')[0]))observed.Add((web,center,first,last));
        }
        var used=new HashSet<string>();
        int visits=0;
        foreach(var p in observed)
        {
            bool repeat=false;
            foreach(var q in observed)
            {
                if(++visits>50000){plan.Info("REVEAL_POST_LIMIT");return;}
                if(p.Center.Distance(q.Center)<p.Web.Length||Math.Abs(p.Web.Length-q.Web.Length)>.02||
                    !SameFamily(p.First,q.First)||!SameDiscipline(p.First.Id.Split('+')[0],q.First.Id.Split('+')[0]))continue;
                repeat=true;
                break;
            }
            if(!repeat||used.Contains(p.First.Id)||used.Contains(p.Last.Id))continue;
            if(r.Groups.Count>=8192||r.Columns.Count+2>50000)return;
            var id=r.GroupId;
            foreach(var s in new[]{p.First,p.Last})
            {
                used.Add(s.Id);
                r.Columns.Add(new($"C{r.Columns.Count+1}",id,s,"VERIFIED",true));
            }
            r.Groups.Add(new(id,"column_grid","滑门端部实测方柱",2,
                ["paired_reveal_posts","repeated_enclosure"],p.Web.Mid,"VERIFIED"));
            plan.Info("REVEAL_POSTS",2);
        }
    }
}
