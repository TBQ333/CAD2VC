using ACadSharp.Entities;

namespace Cad2Vc;

// A proper rotation, never a reflection. CAD and VC always exchange the
// original world coordinates. Only the internal spatial indices, detection
// and cutting operations see the building-aligned drawing.
internal readonly record struct DrawingAxes(V X)
{
    public static DrawingAxes Identity=>new(new(1,0));
    public V Local(V p)=>new(p.Dot(X),p.Dot(X.Left));
    public V World(V p)=>X*p.X+X.Left*p.Y;
    public double Yaw(double angle)=>X==Identity.X?angle:Math.IEEERemainder(angle+X.Angle*180/Math.PI,360);
}

internal sealed partial class Plan
{
    public DrawingAxes Axes=DrawingAxes.Identity;

    public Box DrawingBounds()
    {
        if(Axes==DrawingAxes.Identity)return Extents;
        return Box.Around(Edges.Concat(Filled).SelectMany(s=>new[]{s.A,s.B})
            .Concat(Sections.Select(s=>s.Center)).Concat(Labels.Select(t=>t.At))
            .Concat(Devices.SelectMany(b=>DeviceFootprints.GetValueOrDefault(b)??Hull.Corners(b)))
            .Concat(Obstructions.SelectMany(e=>e.Polygon)).Select(Axes.World));
    }
}

internal sealed partial class Decode
{
    // A short, bounded survey. Only long straight spans vote. Use both
    // directions of a strongly dominant orthogonal family, independently
    // of entity order, nesting and line endpoint order. Never snap edges.
    static DrawingAxes SurveyAxes(IEnumerable<Entity> entities,Frame start)
    {
        var samples=new List<V>();
        var stations=new List<V>();
        int budget=1_500_000;
        var level=new List<(IEnumerable<Entity> Items,Frame Basis)>{(entities,start)};
        var seen=new HashSet<(ulong,V,V)>();
        void Measure(V a,V d)
        {
            if(d.Valid&&a.Valid&&d.Length>=3500){samples.Add(d);stations.Add(a+d*.5);}
        }
        for(int depth=0;depth<=2&&level.Count>0;depth++)
        {
            var next=new List<(IEnumerable<Entity>,Frame)>();
            foreach(var (items,w) in level)
            foreach(var e in items)
            {
                if(--budget<0||samples.Count>=100000)return DrawingAxes.Identity;
                if(Hidden(e)||Annotation(e))continue;
                switch(e)
                {
                    case Line l when Math.Abs(l.StartPoint.Z)<Eps&&Math.Abs(l.EndPoint.Z)<Eps:
                        Measure(w.Point(l.StartPoint),w.X*(l.EndPoint.X-l.StartPoint.X)+w.Y*(l.EndPoint.Y-l.StartPoint.Y));
                        break;
                    case LwPolyline p when Flat(p.Normal)&&Math.Abs(p.Elevation)<Eps:
                        var f=Ocs(w,p.Normal);
                        for(int j=0;j<p.Vertices.Count-(p.IsClosed?0:1);j++)
                        {
                            if(--budget<0||samples.Count>=100000)return DrawingAxes.Identity;
                            var v=p.Vertices[j];
                            if(Math.Abs(v.Bulge)>Eps)continue;
                            var a=v.Location;var b=p.Vertices[(j+1)%p.Vertices.Count].Location;
                            Measure(f.At(a.X,a.Y),f.X*(b.X-a.X)+f.Y*(b.Y-a.Y));
                        }
                        break;
                    case Insert i when depth<2&&Flat(i.Normal)&&!Unresolved(i)&&!i.IsMultiple&&
                        i.SpatialFilter==null&&i.XScale!=0&&i.YScale!=0:
                        var child=Ocs(w,i.Normal).Child(i);
                        if(next.Count<10000&&seen.Add((i.Block!.Handle,child.X,child.Y)))
                            next.Add((i.Block.Entities,child));
                        break;
                }
            }
            if(samples.Count>=48)break;
            level=next;
        }
        var axes=DominantAxes(samples);
        if(samples.Count<48||axes==DrawingAxes.Identity)return axes;
        // Use the longer tail of the building layout to disambiguate
        // the half-turn across +/-90 degrees. Ignore extreme outliers
        // and leave symmetric floor plans in the nearest orientation.
        var sorted=stations.Select(p=>p.Dot(axes.X)).Order().ToArray();
        int trim=sorted.Length/50;
        double mid=(sorted[(sorted.Length-1)/2]+sorted[sorted.Length/2])*.5;
        double left=mid-sorted[trim],right=sorted[^(trim+1)]-mid;
        return left>Math.Max(10000,right*1.15)?new(axes.X*(-1)):axes;
    }

    internal static DrawingAxes DominantAxes(List<V> spans)
    {
        if(spans.Count<24)return DrawingAxes.Identity;
        // Fold every direction modulo a quarter turn. A seam at +/-45
        // degrees is harmless because support is measured by dot products.
        const double quarter=Math.PI/2,tol=2e-5;
        var votes=spans.Select(v=>Math.IEEERemainder(v.Angle,quarter)).Order().ToArray();
        var reference=V.Polar(votes[votes.Length/2]);
        var aligned=spans.Where(s=>Math.Min(Math.Abs(s.Unit.Cross(reference)),
            Math.Abs(s.Unit.Dot(reference)))<tol).ToArray();
        if(aligned.Length<spans.Count*.70)return DrawingAxes.Identity;
        var angles=aligned.Select(s=>Math.IEEERemainder(s.Angle-reference.Angle,quarter)).Order().ToArray();
        var heading=V.Polar(reference.Angle+angles[angles.Length/2]);
        int n=0;
        double x=0,y=0;
        foreach(var s in aligned)
        {
            double length=Math.Min(80000,s.Length);
            if(Math.Abs(s.Dot(heading))>Math.Abs(s.Cross(heading))){x+=length;n++;}
            else y+=length;
        }
        if(Math.Min(n,aligned.Length-n)<6)return DrawingAxes.Identity;
        if(y>1.12*x)heading=heading.Left;
        if(heading.X<0)heading=heading*(-1);
        if(Math.Abs(heading.Y)<1e-9)return DrawingAxes.Identity;
        if(Math.Abs(heading.X)<1e-9)heading=new(0,1);
        return new(heading);
    }

    void VisitDrawing(IEnumerable<Entity> entities,Frame basis)
    {
        data.Axes=SurveyAxes(entities,basis);
        if(data.Axes!=DrawingAxes.Identity)
        {
            data.Info("DOMINANT_DRAWING_AXES");
            var axes=data.Axes;
            basis=new(axes.Local(basis.Origin),axes.Local(basis.X),axes.Local(basis.Y));
        }
        Visit(entities,basis,"M",0);
    }
}
