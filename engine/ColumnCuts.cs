namespace Cad2Vc;

internal sealed partial class Assembly3d
{
    // Only inspect products of a real intersection. Never filter an input
    // outline or use world-aligned thickness for oblique footprints.
    static bool ResolvedCut(V[] polygon)
    {
        const double tol=Assembly3dGeometry.Tol;
        if(polygon.Length<3)return false;
        double area=Assembly3dGeometry.Area(polygon);
        if(area>tol*Box.Around(polygon).Size.Length)return true;
        for(int i=0;i<polygon.Length;i++)
        {
            V edge=polygon[(i+1)%polygon.Length]-polygon[i];
            if(edge.Length<1e-8)continue;
            V normal=edge.Unit.Left;
            if(!polygon.Any(p=>(p-polygon[i]).Dot(normal)>tol))return false;
        }
        return area>0;
    }

    // CAD outlines and filled structural sections can differ slightly at
    // the same face. Only a full-height, verified rectangular grid column
    // may absorb a cut confined to a single measured face. Keep any real
    // pier extending past a corner, a rotated crossing or a cap above it.
    bool ColumnSkin(Body column,Body piece,Seg source)
    {
        const double tol=Assembly3dGeometry.Tol;
        if(column.Polygon is not {Length:4} face||column.Status!="VERIFIED"||
           column.ZMin>Floor||column.ZMax<WallTop||piece.Polygon is not {} polygon)return false;
        double limit=Math.Min(5,Math.Min(source.Width,source.Length)*.01);
        if(Assembly3dGeometry.Area(polygon)>source.Width*source.Length*.01)return false;
        for(int i=0;i<4;i++)
        {
            V a=face[i],edge=face[(i+1)%4]-a;
            if(edge.Length<=tol)continue;
            V dir=edge.Unit;
            if(Math.Min(Math.Abs(dir.Cross(source.U)),Math.Abs(dir.Dot(source.U)))>.0001)continue;
            bool onFace=true;
            foreach(var p in polygon)
            {
                double along=(p-a).Dot(dir),outside=(p-a).Cross(dir);
                if(along< -tol||along>edge.Length+tol||outside< -tol||outside>limit)
                {onFace=false;break;}
            }
            if(onFace)return true;
        }
        return false;
    }
}
