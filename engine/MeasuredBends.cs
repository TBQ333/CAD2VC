namespace Cad2Vc;

internal sealed partial class Plan
{
    // Non-quarter curves must never enter hinge classification.
    public readonly List<Sweep> BendArcs=[];
    public void KeepBend(Sweep arc)
    {
        if(!arc.Center.Valid||!arc.End1.Valid||!arc.End2.Valid)return;
        if(BendArcs.Count>=32768){Info("BEND_ARC_LIMIT");return;}
        BendArcs.Add(arc);
    }
}

internal sealed partial class Result
{
    public sealed record Bend(string First,string Last,string[] Sources,bool Optional,(Seg Axis,V[] Skin)[] Sections);
    public readonly List<Bend> Bends=[];
}

internal sealed partial class Spatial
{
    readonly record struct ArcEnd(Sweep Arc,V Start,V Finish);

    // The wall end fixes the two material corners. A radius alone, a
    // door leaf, an isolated circular outline or one tangency cannot vote.
    void ProposeBends()
    {
        if(plan.HasFatalLoss||r.Walls.Count<2||plan.Arcs.Count+plan.BendArcs.Count<2)return;
        var arcs=plan.Arcs.Concat(plan.BendArcs).Where(a=>a.Radius is >=400 and <=50000&&
            a.Center.Valid&&a.End1.Valid&&a.End2.Valid).Take(65537).ToArray();
        if(arcs.Length>65536){plan.Info("BEND_INDEX_LIMIT");return;}
        var points=new Index<ArcEnd>(arcs.SelectMany(a=>new[]{new ArcEnd(a,a.End1,a.End2),
            new ArcEnd(a,a.End2,a.End1)}),p=>Box.Of(p.Start,p.Start));
        var optional=r.Groups.Where(g=>g.Evidence.Contains("offset_outline")).Select(g=>g.Id).ToHashSet();
        List<WallTip> tips=[];
        for(int i=0;i<r.Walls.Count;i++)
        {
            var w=r.Walls[i];var s=w.Edge;
            if(w.SourceKind!="medial_axis_double"||w.Sources.Length<2||
               w.Status!="VERIFIED"&&!optional.Contains(w.GroupId)||s.Width is <59.99 or >550.01||
               !SameDiscipline(w.Sources[0],w.Sources[1])||s.Length<s.Width)continue;
            tips.Add(new(i,true,s.A,s.U*(-1),s.Width));
            tips.Add(new(i,false,s.B,s.U,s.Width));
        }
        if(tips.Count<2)return;
        var caps=new Index<WallTip>(tips,t=>Box.Of(t.Point,t.Point));
        var machines=new Index<Box>(plan.Devices,b=>b);
        var forbidden=new Index<Face>(rooms.Where(f=>f.kind=="forbidden").Select(x=>x.face),f=>f.Bounds);
        int visits=0,segments=0;
        var consumed=new HashSet<WallTip>();
        static bool Attached(ArcEnd end,WallTip t,V corner)
        {
            var shift=end.Start-corner;
            if(Math.Abs(shift.Dot(t.Out))>Math.Min(6,t.Width*.04)||
               Math.Abs(shift.Cross(t.Out))>.05)return false;
            var radial=(end.Start-end.Arc.Center).Unit;
            return Math.Abs(radial.Dot(t.Out))<.055&&(end.Finish-end.Start).Dot(t.Out)>0;
        }
        foreach(var t in tips)
        {
            if(consumed.Contains(t))continue;
            var w=r.Walls[t.Index];var style=w.Sources[0];
            var side=t.Out.Left*(t.Width*.5);
            ArcEnd[] Side(V corner)=>points.Query(Box.Of(corner,corner).Grow(6.1)).Take(65)
                .Where(a=>SameDiscipline(a.Arc.Id,style)&&Attached(a,t,corner)).Take(9).ToArray();
            var first=Side(t.Point+side);var second=Side(t.Point-side);
            if(first.Length is 0 or >8||second.Length is 0 or >8)continue;
            List<(WallTip peer,ArcEnd inner,ArcEnd outer)> matches=[];
            foreach(var a in first)
            foreach(var b in second)
            {
                if(a.Arc.Id==b.Arc.Id||a.Arc.Center.Distance(b.Arc.Center)>.02||
                   Math.Abs(Math.Abs(a.Arc.Radius-b.Arc.Radius)-t.Width)>.02)continue;
                var middle=(a.Finish+b.Finish)*.5;
                foreach(var other in caps.Query(Box.Of(middle,middle).Grow(6.1)).Take(65))
                {
                    if(++visits>200000){plan.Info("BEND_SEARCH_LIMIT");return;}
                    if(other.Index<=t.Index||consumed.Contains(other)||Math.Abs(t.Width-other.Width)>.02)continue;
                    var peer=r.Walls[other.Index];
                    if(peer.Status!=w.Status||!SameDiscipline(peer.Sources[0],style))continue;
                    var off=other.Out.Left*(other.Width*.5);
                    if(!Attached(new(a.Arc,a.Finish,a.Start),other,other.Point-off)||
                       !Attached(new(b.Arc,b.Finish,b.Start),other,other.Point+off))continue;
                    var (inner,outer)=a.Arc.Radius<b.Arc.Radius?(a,b):(b,a);
                    if(matches.Any(m=>m.peer==other&&m.inner.Arc.Center.Distance(inner.Arc.Center)<.02&&
                        m.inner.Start.Distance(inner.Start)<.02&&m.inner.Finish.Distance(inner.Finish)<.02))continue;
                    matches.Add((other,inner,outer));
                }
            }
            if(matches.Count!=1)continue;
            var (last,iArc,oArc)=matches[0];
            var slices=BendSections(t,last,iArc,oArc);
            if(slices.Length<2)continue;
            if((segments+=slices.Length)>8192){plan.Info("BEND_SECTION_LIMIT");return;}
            bool review=optional.Contains(w.GroupId);
            bool Blocked((Seg Axis,V[] Skin) part)
            {
                var poly=part.Skin;
                var bounds=Box.Around(poly).Grow(.02);
                if(words.Query(bounds).Any(l=>l.Mark||l.Transport||l.Opening!=null)||
                   forbidden.Query(bounds).Any(f=>f.Inside(part.Axis.Mid))||
                   machines.Query(bounds).Any(b=>Assembly3dGeometry.Intersects(poly,islandHull.GetValueOrDefault(b)??Hull.Corners(b))))return true;
                if(passageSite==null)return false;
                return passageSite.Query(review?bounds.Grow(Approach):bounds).Any(g=>{
                    var q=g.Span;
                    return Assembly3dGeometry.Intersects(poly,Outline(review?q with {Width=q.Width+Approach*2}:q));
                });
            }
            if(slices.Any(Blocked))continue;
            consumed.Add(t);consumed.Add(last);
            r.Bends.Add(new(w.Id,r.Walls[last.Index].Id,[iArc.Arc.Id,oArc.Arc.Id],review,slices));
        }
    }

    // Each extrusion shares a radial face with the next. Subdivide by
    // sagitta and check actual radii, including both as-drafted skew ends.
    static (Seg Axis,V[] Skin)[] BendSections(WallTip t,WallTip peer,ArcEnd inner,ArcEnd outer)
    {
        var center=inner.Arc.Center;
        var ri=inner.Arc.Radius;var ro=outer.Arc.Radius;
        var start=t.Point-center;var end=peer.Point-center;
        double angle=Math.Atan2(start.Cross(end),start.Dot(end));
        if(Math.Abs(angle) is <.16 or >3.02)return [];
        double step=Math.Min(.16,2*Math.Acos(1-.55/ro));
        int n=Math.Max(2,(int)Math.Ceiling(Math.Abs(angle)/step));
        if(n>384)return [];
        (V,V) Pair(int k)
        {
            if(k==0||k==n)
            {
                var cap=k==0?t:peer;
                V d=cap.Out.Left*(cap.Width*.5);
                if((cap.Point-center).Dot(d)<0)d=d*(-1);
                return (cap.Point-d,cap.Point+d);
            }
            var radial=V.Polar(start.Angle+angle*k/n);
            return (center+radial*ri,center+radial*ro);
        }
        var result=new (Seg,V[])[n];
        var (a,b)=Pair(0);
        bool Fits(V p,V q,double radius)=>Math.Abs(q.Distance(center)-radius)<.95&&
            Math.Abs(p.Distance(center)-radius)<.95&&new Seg(p,q,"").Dist(center)>radius-.95;
        for(int k=0;k<n;k++)
        {
            var (c,d)=Pair(k+1);
            if(a.Distance(c)<1||b.Distance(d)<1||!Fits(a,c,ri)||!Fits(b,d,ro))return [];
            V[] poly=[a,b,d,c];
            if(angle<0)Array.Reverse(poly);
            for(int j=0;j<4;j++)
                if((poly[(j+1)%4]-poly[j]).Cross(poly[(j+2)%4]-poly[(j+1)%4])<=.01)return [];
            var s=new Seg((a+b)*.5,(c+d)*.5,inner.Arc.Id+"+"+outer.Arc.Id,t.Width);
            result[k]=(s,poly);
            a=c;b=d;
        }
        return result;
    }
}

internal sealed partial class Assembly3d
{
    // Assess the entire bend before changing the plan. Failed evidence can
    // never remove a straight wall or leave an isolated half of a curve.
    void AddBends()
    {
        if(partial||r.Bends.Count==0||r.StructuralPlanClear.Count==0)return;
        var material=new Index<Body>(bodies.Concat(voids.Select(v=>v.Hole)),b=>b.Bounds);
        var supplies=bodies.Where(b=>b.Role=="wall_body").ToLookup(b=>b.OwnerId);
        var ink=new Index<SolidRegion>(r.Source.Obstructions,s=>s.Bounds);
        List<Body> added=[];
        int visits=0;
        foreach(var bend in r.Bends)
        {
            if(!r.StructuralPlanClear.Contains(bend.First)||!r.StructuralPlanClear.Contains(bend.Last))continue;
            string status=bend.Optional?Result.Preview:"VERIFIED";
            var first=bend.Sections[0];var final=bend.Sections[^1];
            // Confirm that a column cut did not remove the physical face.
            bool Meets(string id,V p,V[] skin)=>supplies[id].Any(b=>b.Polygon is {} poly&&b.Status==status&&
                b.ZMin==Floor&&b.ZMax==WallTop&&poly.Any(a=>a.Distance(p)<=first.Axis.Width*.51)&&
                poly.Count(a=>skin.Any(q=>q.Distance(a)<.02))==2);
            if(!Meets(bend.First,first.Axis.A,first.Skin)||!Meets(bend.Last,final.Axis.B,final.Skin))continue;
            if(r.Groups.Count>=8192||r.Walls.Count+bend.Sections.Length>50000||bodies.Count+bend.Sections.Length>Cap)
            {r.Source.Info("BEND_VOLUME_LIMIT");return;}
            bool Blocked(V[] poly)
            {
                var shape=Shape("","wall_body",status,Floor,WallTop,poly);
                if(OccupiesDoorMotion(shape))return true;
                foreach(var b in material.Query(shape.Bounds))
                    if(++visits>1000000||Hit(shape,b))return true;
                foreach(var b in added)
                    if(++visits>1000000||b.Bounds.Touch(shape.Bounds)&&Hit(shape,b))return true;
                foreach(var s in ink.Query(shape.Bounds))
                    if(++visits>1000000||Assembly3dGeometry.Intersects(poly,s.Polygon))return true;
                return false;
            }
            if(bend.Sections.Any(t=>Blocked(t.Skin)))
            {
                if(visits>1000000){r.Source.Info("BEND_MATERIAL_LIMIT");return;}
                r.Source.Info("BEND_CLEARANCE_HOLD");continue;
            }
            string gid=r.GroupId;
            var tags=new[]{"medial_axis_double","measured_common_support","height_unconfirmed","concentric_bend"};
            if(bend.Optional)tags=[..tags,"offset_outline","projected_portal_clear"];
            r.Groups.Add(new(gid,"wall_partition",bend.Optional?"外侧双线圆角（需确认用途）":"两端相接的实测弧墙",
                bend.Sections.Length,tags,first.Axis.A,status));
            foreach(var (axis,skin) in bend.Sections)
            {
                string owner=$"W{r.Walls.Count+1}";
                var body=Shape(owner,"wall_body",status,Floor,WallTop,skin);
                if(!TryAdd(body))return;
                added.Add(body);
                r.Walls.Add(new(owner,gid,axis,"medial_axis_double",bend.Sources,status));
                r.StructuralPlanClear.Add(owner);
                if(!bend.Optional&&r.PreviewPlanClear.Contains(bend.First)&&r.PreviewPlanClear.Contains(bend.Last))
                    r.PreviewPlanClear.Add(owner);
            }
            r.Source.Info(bend.Optional?"OFFSET_BEND_REVIEW":"MEASURED_BEND");
        }
    }
}
