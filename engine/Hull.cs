namespace Cad2Vc;

internal static class Hull
{
    public static V[] Of(IEnumerable<V> points)
    {
        var p=points.Distinct().OrderBy(v=>v.X).ThenBy(v=>v.Y).ToArray();
        if(p.Length<3) return p;
        List<V> output=[];
        void Append(V x,int min)
        {
            while(output.Count>=min+2 && (output[^1]-output[^2]).Cross(x-output[^1])<=1e-7) output.RemoveAt(output.Count-1);
            output.Add(x);
        }
        foreach(var x in p) Append(x,0);
        int bottom=output.Count-1;
        for(int i=p.Length-2;i>=0;i--) Append(p[i],bottom);
        return output.Take(output.Count-1).ToArray();
    }

    public static V[] Corners(Box b)=>[b.Min,new(b.Max.X,b.Min.Y),b.Max,new(b.Min.X,b.Max.Y)];

    // Counter-clockwise convex footprints. The box is only an index
    // bound. Distances to edges and vertices must remain invariant under
    // rotation, including near a corner of a thin transport assembly.
    public static bool Near(V[] polygon,V point,double margin)
    {
        if(polygon.Length<3)return true;
        bool inside=true;
        for(int i=0;i<polygon.Length;i++)
        {
            V a=polygon[i],edge=polygon[(i+1)%polygon.Length]-a,offset=point-a;
            double d=edge.Dot(edge);
            if(d<1e-14)continue;
            if(edge.Cross(offset)<0)inside=false;
            double t=Math.Clamp(offset.Dot(edge)/d,0,1);
            if((offset-edge*t).Length<=margin+1e-7)return true;
        }
        return inside;
    }

    public static double Distance(Seg a,Seg b)
    {
        var off=b.A-a.A;
        double cross=a.D.Cross(b.D);
        if(Math.Abs(cross)>1e-8)
        {
            double x=off.Cross(b.D)/cross,y=off.Cross(a.D)/cross;
            if(x>=0&&x<=1&&y>=0&&y<=1) return 0;
        }
        return Math.Min(Math.Min(a.Dist(b.A),a.Dist(b.B)),Math.Min(b.Dist(a.A),b.Dist(a.B)));
    }
}
