namespace Cad2Vc;

internal sealed partial class Assembly3d
{
    void ApertureVolumes()
    {
        var wall=r.Walls.ToDictionary(w=>w.Id);
        var gateSections=new Index<Section>(r.Source.Sections.Where(s=>s.Width<200&&s.Depth<200),s=>Box.Of(s.Center,s.Center));
        foreach(var o in r.Openings)
        {
            if(voids.Count>=Cap) {Miss("APERTURE_LIMIT");return;}
            if(!o.Center.Valid||Math.Abs(o.Axis.Length-1)>.001||o.Width<1||!double.IsFinite(o.Width))
            {Miss("INVALID_APERTURE_GEOMETRY");continue;}
            double thick;
            if(o.Kind=="safety_gate")
            {
                if(o.PostAnchors is not {Length:2} points) {Miss("MISSING_SAFETY_GATE_ANCHOR");continue;}
                thick=70;
                foreach(var p in points)
                foreach(var section in gateSections.Query(Box.Of(p,p).Grow(.03)))
                {
                    V u=V.Polar(section.Yaw*Math.PI/180),v=o.Axis.Left;
                    double width=section.Shape=="circle"?section.Width:
                        Math.Abs(u.Dot(v))*section.Width+Math.Abs(u.Cross(v))*section.Depth;
                    thick=Math.Max(thick,width);
                }
            }
            else if(wall.TryGetValue(o.HostId,out var a)&&o.Peer!=null&&wall.TryGetValue(o.Peer,out var b))
                thick=Math.Max(a.Edge.Width,b.Edge.Width);
            else {Miss("INVALID_APERTURE_HOST");continue;}
            voids.Add((new($"V{voids.Count+1}",o.Id,"aperture_void",o.Status,o.Sill,o.Sill+(o.Height??r.Source.Dimensions.Door),
                Assembly3dGeometry.BoxPoly(o.Center,o.Axis,o.Width,thick),null),o.HostId,o.Peer,o.Kind));
        }
    }

    void MeasureVoids()
    {
        var idx=new Index<Body>(bodies,b=>b.Bounds);
        long lookups=0;
        foreach(var v in voids)
        foreach(var b in idx.Query(v.Hole.Bounds))
        {
            if(++lookups>1_000_000||intrusions.Count>=10000) {Miss("APERTURE_VOLUME_BUDGET");return;}
            if(Hit(v.Hole,b)) intrusions.Add((v.Hole,b));
        }
    }
}
