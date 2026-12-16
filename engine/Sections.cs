namespace Cad2Vc;

internal static class Sections
{
    public static Section? H(V[] ring,string id)
    {
        V origin=ring[0];
        V a=ring[1]-origin;
        if(a.Length<1) return null;
        V u=a.Unit;
        var p=ring.Select(q=>new V((q-origin).Dot(u),(q-origin).Dot(u.Left))).ToArray();
        for(int k=0;k<p.Length;k++)
        {
            var d=p[(k+1)%p.Length]-p[k];
            if(Math.Min(Math.Abs(d.X),Math.Abs(d.Y))>.05||d.Length<1) return null;
        }

        static double[] Levels(IEnumerable<double> source)
        {
            var sorted=source.OrderBy(x=>x);
            List<double> bins=[];
            foreach(var x in sorted)
                if(bins.Count==0||x-bins[^1]>.05) bins.Add(x);
            return bins.ToArray();
        }
        double[] x=Levels(p.Select(q=>q.X)), y=Levels(p.Select(q=>q.Y));
        if(x.Length!=4||y.Length!=4) return null;
        double dx=x[3]-x[0],dy=y[3]-y[0];
        if(dx is <200 or >1500 || dy is <200 or >1500) return null;
        if(Math.Abs(x[3]+x[0]-x[2]-x[1])>2 || Math.Abs(y[3]+y[0]-y[2]-y[1])>2) return null;
        var points=p.Select(q=>(Array.FindIndex(x,t=>Math.Abs(t-q.X)<=.05),Array.FindIndex(y,t=>Math.Abs(t-q.Y)<=.05))).ToArray();
        (int,int)[] expected=[(0,0),(3,0),(3,1),(2,1),(2,2),(3,2),(3,3),(0,3),(0,2),(1,2),(1,1),(0,1)];
        bool Same(bool swap)
        {
            foreach(int sign in new[]{1,-1})
            for(int offset=0;offset<12;offset++)
            {
                bool match=true;
                for(int j=0;j<12;j++)
                {
                    var (a,b)=points[j];
                    if((swap?(b,a):(a,b))!=expected[(offset+j*sign+12)%12]) {match=false;break;}
                }
                if(match) return true;
            }
            return false;
        }
        if(!Same(false)&&!Same(true)) return null;
        V center=origin+u*((x[0]+x[3])/2)+u.Left*((y[0]+y[3])/2);
        return new(center,Math.Max(dx,dy),Math.Min(dx,dy),(dx>=dy?u:u.Left).Angle*180/Math.PI,"h_steel",id,ring);
    }
}
