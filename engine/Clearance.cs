namespace Cad2Vc;

// Independent physical plan-view query, not the filtered recognition stream.
// A peeled occurrence's lines and sections still exist as real geometry.
internal sealed class Clearance(Plan plan)
{
    const double Tol=.01; // ignore only boundary numerical contact (0.01 mm)
    const int Limit=1_000_000;
    readonly Index<Seg> strokes=new(plan.Edges.Concat(plan.Filled).Concat(plan.PeeledStrokes),
        s=>s.Width==0?s.Box:Box.Around(Stroke(s)),anyOrder:true);
    readonly Index<Section> sections=new(plan.Sections.Concat(plan.PeeledSections),s=>
        s.Shape=="circle"?Box.Of(s.Center,s.Center).Grow(s.Width/2):Box.Around(Outline(s)),anyOrder:true);
    readonly Index<SolidRegion> fills=new(plan.Obstructions,s=>s.Bounds,anyOrder:true);
    readonly Index<Plan.LeafCopy> copies=new(plan.LeafCopies,c=>c.Bounds,anyOrder:true);
    int work;

    static V[] Stroke(Seg e)
    {
        V n=e.U.Left*(e.Width/2);
        return [e.A+n,e.B+n,e.B-n,e.A-n];
    }

    static V[] Outline(Section s)
    {
        if(s.Outline is { Length: >=3 }) return s.Outline;
        V x=V.Polar(s.Yaw*Math.PI/180), y=x.Left*(s.Depth/2);
        x=x*(s.Width/2);
        return [s.Center-x-y,s.Center+x-y,s.Center+x+y,s.Center-x+y];
    }

    bool Take()
    {
        if(work<Limit) {work++;return true;}
        if(work==Limit) {plan.Info("CLEARANCE_BUDGET");work++;}
        return false;
    }

    public bool Blocked(V origin,V u,double lo,double hi,double half,IReadOnlySet<string>? glazing=null)
    {
        work=0; // exhaustion vetoes this aperture only
        if(hi-lo<=2*Tol||half<=Tol) return true;
        V v=u.Left;
        var left=origin+u*lo; var right=origin+u*hi;
        var bounds=Box.Around(new[]{left+v*half,left-v*half,right+v*half,right-v*half});
        V Local(V p) => new((p-origin).Dot(u),(p-origin).Dot(v));
        Box inner=new(new(lo+Tol,-half+Tol),new(hi-Tol,half-Tol));
        bool Poly(V[] vertices)
        {
            var p=vertices.Select(Local).ToArray();
            bool inside=false;
            V center=inner.Mid;
            for(int i=0;i<p.Length;i++)
            {
                var a=p[i]; var b=p[(i+1)%p.Length];
                if(inner.Contains(a)||Segment(a,b,inner)) return true;
                if((a.Y>center.Y)!=(b.Y>center.Y)&&
                   a.X+(b.X-a.X)*(center.Y-a.Y)/(b.Y-a.Y)>center.X) inside=!inside;
            }
            return inside;
        }
        foreach(var e in strokes.Query(bounds))
        {
            if(!Take()) return true;
            if(e.Width==0)
            {
                if(glazing?.Contains(e.Id)==true) continue;
                if(Segment(Local(e.A),Local(e.B),inner)) return true;
            }
            else if(Poly(Stroke(e))) return true;
        }
        foreach(var p in sections.Query(bounds))
        {
            if(!Take()) return true;
            if(p.Shape=="circle")
            {
                V c=Local(p.Center);
                double dx=c.X-Math.Clamp(c.X,inner.Min.X,inner.Max.X);
                double dy=c.Y-Math.Clamp(c.Y,inner.Min.Y,inner.Max.Y);
                if(dx*dx+dy*dy<p.Width*p.Width/4) return true;
            }
            else if(Poly(Outline(p))) return true;
        }
        foreach(var copy in copies.Query(bounds))
            if(!Take()||copy.Material.Value.Blocked(origin-copy.Shift,u,lo,hi,half)) return true;
        foreach(var fill in fills.Query(bounds))
        {
            if(!Take()||Poly(fill.Polygon)) return true;
        }
        return false;
    }

    static bool Segment(V a,V b,Box window)
    {
        double lo=0,hi=1;
        bool Clip(double p,double q,double min,double max)
        {
            if(Math.Abs(q-p)<1e-10) return p>min&&p<max;
            double x=(min-p)/(q-p),y=(max-p)/(q-p);
            lo=Math.Max(lo,Math.Min(x,y)); hi=Math.Min(hi,Math.Max(x,y));
            return hi>lo;
        }
        return Clip(a.X,b.X,window.Min.X,window.Max.X)&&Clip(a.Y,b.Y,window.Min.Y,window.Max.Y);
    }
}
