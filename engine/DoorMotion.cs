namespace Cad2Vc;

// A measured symbol is enough to protect free space, even before both
// wall hosts have been identified. No lintel is inferred from this alone.
internal sealed record LeafSector(V Pivot,V Closed,V Open,double Radius)
{
    const double Tol=Assembly3dGeometry.Tol;
    internal Box Bounds {get;}=Box.Of(Pivot,Pivot+(Closed+Open)*Radius)
        .Add(Pivot+Closed*Radius).Add(Pivot+Open*Radius);

    // Inputs are convex counter-clockwise footprints. Intersect the two
    // inward half-planes and minimize the distance to the hinge on every
    // remaining edge. An inflated fan of triangles would hit the far jamb.
    internal bool Penetrates(V[] polygon)
    {
        V[] Trim(V[] source,V normal)
        {
            V p=Pivot+normal*Tol;
            return Assembly3dGeometry.Clip(source,p,p-normal.Left,true);
        }
        var sector=Trim(Trim(polygon,Closed),Open);
        for(int i=0;i<sector.Length;i++)
        {
            V p=sector[i]-Pivot,d=sector[(i+1)%sector.Length]-sector[i];
            double t=d.Dot(d)<1e-18?0:Math.Clamp(-p.Dot(d)/d.Dot(d),0,1);
            if((p+d*t).Length<Radius-Tol)return true;
        }
        return false;
    }

    internal bool Penetrates(V center,double radius)
    {
        V p=center-Pivot;
        V closest=Closed*Math.Max(0,p.Dot(Closed))+Open*Math.Max(0,p.Dot(Open));
        if(closest.Length>Radius)closest=closest.Unit*Radius;
        return closest.Distance(p)<radius-Tol;
    }
}

internal sealed partial class Result
{
    internal sealed record ReservedSwing(V[] Threshold,LeafSector[] Sectors)
    {
        public Box Bounds {get;}=Sectors.Aggregate(Box.Around(Threshold),
            (bounds,s)=>bounds.Add(s.Bounds.Min).Add(s.Bounds.Max));
    }
    internal Index<ReservedSwing>? DoorMotion;
}

internal sealed partial class Assembly3d
{
    bool OccupiesDoorMotion(Body body)
    {
        if(r.DoorMotion==null||body.ZMin>=r.Source.Dimensions.Door-Assembly3dGeometry.Tol||
           body.ZMax<=Assembly3dGeometry.Tol)return false;
        int work=0;
        foreach(var door in r.DoorMotion.Query(body.Bounds))
        {
            if(++work>512)return true;
            if(body.Polygon is {} poly)
            {
                if(Assembly3dGeometry.Intersects(poly,door.Threshold)||
                   door.Sectors.Any(s=>s.Penetrates(poly)))return true;
            }
            else if(body.Cylinder is {} c&&
                (Assembly3dGeometry.CircleIntersects(c.Center,c.Radius,door.Threshold)||
                 door.Sectors.Any(s=>s.Penetrates(c.Center,c.Radius))))return true;
        }
        return false;
    }

    void HoldDoorMotion()
    {
        if(r.DoorMotion==null)return;
        int count=0;
        foreach(var body in bodies)
            if(OccupiesDoorMotion(body)&&heldOwners.Add(body.OwnerId))count++;
        if(count==0)return;
        issues.Add("DOOR_MOTION_CONFLICT");
        r.Source.Info("DOOR_MOTION_CONFLICT",count);
    }
}
