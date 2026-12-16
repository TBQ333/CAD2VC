namespace Cad2Vc;

internal static class Assembly3dGeometry
{
    public const double Tol=.02;
    const double Eps=1e-7;

    public static V[] Rect(V start,V end,double width)
    {
        V off=(end-start).Unit.Left*(width/2);
        return [start-off,end-off,end+off,start+off];
    }

    public static V[] BoxPoly(V center,V axis,double width,double depth)
    {
        V t=axis*(width/2), n=axis.Left*(depth/2);
        return [center-t-n,center+t-n,center+t+n,center-t+n];
    }

    public static double Area(V[] p)
    {
        if(p.Length<3) return 0;
        V o=p[0];
        double a=0;
        for(int i=1;i+1<p.Length;i++) a+=(p[i]-o).Cross(p[i+1]-o);
        return a/2;
    }

    public static V[] Clip(V[] poly,V a,V b,bool inside)
    {
        List<V> result=[];
        V u=(b-a).Unit;
        if(!inside) u=u*(-1);
        for(int i=0;i<poly.Length;i++)
        {
            V p=poly[i],q=poly[(i+1)%poly.Length];
            double d=u.Cross(p-a),e=u.Cross(q-a);
            if(Math.Abs(d)<Eps) d=0;
            if(Math.Abs(e)<Eps) e=0;
            if(d>=0) result.Add(p);
            if(d*e<0) result.Add(p+(q-p)*(d/(d-e)));
        }
        var vertices=result.ToArray();
        return Area(vertices)>Eps?vertices:[];
    }

    // Source and cutter are convex, counter-clockwise. Every emitted piece
    // occupies a disjoint exterior half-plane of the cutter.
    public static IEnumerable<V[]> Except(V[] source,V[] cutter)
    {
        var remaining=source;
        for(int k=0;k<cutter.Length&&remaining.Length>=3;k++)
        {
            var a=cutter[k]; var b=cutter[(k+1)%cutter.Length];
            if(a.Distance(b)<Eps) continue;
            var exterior=Clip(remaining,a,b,false);
            if(exterior.Length>=3) yield return exterior;
            remaining=Clip(remaining,a,b,true);
        }
    }

    public static bool Intersects(V[] a,V[] b)
    {
        foreach(var poly in new[]{a,b})
        for(int k=0;k<poly.Length;k++)
        {
            V d=poly[(k+1)%poly.Length]-poly[k];
            if(d.Length<Eps) continue;
            V u=d.Unit.Left;
            double Project(V q)=>(q-poly[k]).Dot(u);
            if(Math.Min(a.Max(Project),b.Max(Project))-Math.Max(a.Min(Project),b.Min(Project))<=Tol)
                return false;
        }
        return true;
    }

    public static bool CircleIntersects(V center,double radius,V[] p)
    {
        bool inside=true;
        double nearest=double.PositiveInfinity;
        for(int i=0;i<p.Length;i++)
        {
            V a=p[i],b=p[(i+1)%p.Length];
            if(a.Distance(b)<Eps) continue;
            Seg e=new(a,b,"");
            if(e.D.Cross(center-a)<0) inside=false;
            nearest=Math.Min(nearest,e.Dist(center));
        }
        return inside||nearest<radius-Tol;
    }

    // Circumscription ensures that an exact cylinder fits the wall notch.
    // Return an overcut bound with geometry instead of promising exact contact.
    public static V[] CircleCut(V center,double radius)
    {
        int n=Math.Clamp((int)Math.Ceiling(Math.PI/Math.Acos(radius/(radius+.08))),16,256);
        double outer=radius/Math.Cos(Math.PI/n);
        return Enumerable.Range(0,n).Select(i=>center+V.Polar(i*Math.Tau/n)*outer).ToArray();
    }

    public static bool Junction(Seg a,Seg b)=>Join(a,b,out _,out _);

    public static bool Join(Seg a,Seg b,out double t,out double s)
    {
        t=s=0;
        var u=a.U; var v=b.U; double det=u.Cross(v);
        if(Math.Abs(det)<Math.Sin(Math.PI/12)) return false;
        var d=b.A-a.A;
        t=d.Cross(v)/det; s=d.Cross(u)/det;
        return t>=-Tol&&t<=a.Length+Tol&&s>=-Tol&&s<=b.Length+Tol;
    }
}
