using ACadSharp.Entities;

namespace Cad2Vc;

internal static class Blockage
{
    // This fallback retains a known foreground fill shape; it does not
    // turn non-wall material into a wall or infer a shape from unknown data.
    public static bool Solid(Solid solid,Func<double,double,V> map,out V[] boundary)
    {
        boundary=[];
        V At(CSMath.XYZ p)=>map(solid.Normal.Z*p.X,p.Y);
        if(solid.Normal.X!=0||solid.Normal.Y!=0||Math.Abs(solid.Normal.Z)!=1||solid.Thickness!=0)
            return false;
        CSMath.XYZ[] raw=[solid.FirstCorner,solid.SecondCorner,solid.FourthCorner,solid.ThirdCorner];
        if(raw.Any(p=>p.Z!=0)) return false;
        var p=raw.Select(At).ToArray();
        if(p.Any(v=>!v.Valid)) return false;
        int sign=0;
        for(int k=0;k<4;k++)
        {
            var u=p[(k+1)%4]-p[k]; var v=p[(k+2)%4]-p[(k+1)%4];
            double cross=u.Cross(v);
            if(Math.Abs(cross)<.01||(sign!=0&&Math.Sign(cross)!=sign)) return false;
            sign=Math.Sign(cross);
        }
        boundary=p;
        return true;
    }
}
