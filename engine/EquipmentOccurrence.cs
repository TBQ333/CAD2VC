namespace Cad2Vc;

// Local coordinates retain the metric scale of the INSERT. Transform the
// actual WCS vertices back onto its signed axes; the offset is not the
// INSERT anchor (the definition may have a non-zero base point).
internal sealed record EquipmentOccurrence(string Path, ulong Definition, string Name,
    V Center, V Size, double Angle, bool Mirrored, Seg[] Profile, bool Exact)
{
    // The decoder's signed basis mirrors its local Y axis for negative
    // determinantal INSERTs. Keep the measured center and local X heading
    // but project into the right-handed basis used by a proper VC pose.
    internal Seg[] UprightProfile()=>!Mirrored?Profile:
        Profile.Select(s=>new Seg(new(s.A.X,-s.A.Y),new(s.B.X,-s.B.Y),s.Id,s.Width)).ToArray();

    public static EquipmentOccurrence? Create(string path, ulong blockHandle, string? blockName,
        V origin,V x,V y,List<Seg> edges,List<Section> sections,bool hasOtherGeometry,List<Sweep>? arcs=null)
    {
        if (edges.Count + sections.Count*4 < 4 || edges.Count>5000 || sections.Count>512
            || x.Length<1e-10 || y.Length<1e-10 || !origin.Valid) return null;
        V u=x.Unit, v=u.Left;
        bool mirrored=x.Cross(y)<0;
        if(mirrored) v=v*(-1);
        bool exact=!hasOtherGeometry && Math.Abs(u.Dot(y.Unit))<1e-8;
        V Local(V p)=>new((p-origin).Dot(u),(p-origin).Dot(v));
        List<Seg> profile=[];
        foreach(var e in edges)
        {
            if(e.Width<0||e.Width>3) exact=false;
            profile.Add(new(Local(e.A),Local(e.B),e.Id));
        }
        foreach(var s in sections)
        {
            if(s.Shape=="circle")
            {
                // Retain bearings/holes without inventing corners. Local
                // cardinal extrema keep the diameter even on rotated INSERTs.
                var c=Local(s.Center);
                double radius=s.Width*.5;
                if(!c.Valid||!double.IsFinite(radius)||radius<=0) return null;
                int sides=Math.Clamp(4*(int)Math.Ceiling(Math.PI/(4*Math.Acos(1-Math.Min(.25/radius,1)))),16,128);
                for(int k=0;k<sides;k++)
                    profile.Add(new(c+V.Polar(Math.Tau*k/sides)*radius,c+V.Polar(Math.Tau*((k+1)%sides)/sides)*radius,s.Id));
                continue;
            }
            if(s.Shape!="rect") return null;
            var a=V.Polar(s.Yaw*Math.PI/180);
            V i=a*(s.Width*.5), j=a.Left*(s.Depth*.5);
            V[] corners=[s.Center-i-j,s.Center+i-j,s.Center+i+j,s.Center-i+j];
            for(int k=0;k<4;k++) profile.Add(new(Local(corners[k]),Local(corners[(k+1)%4]),s.Id));
        }
        var bounds=Box.Around(profile.SelectMany(s=>new[]{s.A,s.B}));
        V size=bounds.Size;
        if(!size.Valid || Math.Min(size.X,size.Y)<150 || Math.Max(size.X,size.Y)>30000) return null;
        // Interior lineweight may annotate a genuine profile. Never
        // pretend a thickened exterior is the same measured envelope.
        bool Inside(V p,double pad)=>p.X>=bounds.Min.X+pad&&p.X<=bounds.Max.X-pad&&
            p.Y>=bounds.Min.Y+pad&&p.Y<=bounds.Max.Y-pad;
        foreach(var e in edges)
            if(e.Width!=0&&(!Inside(Local(e.A),e.Width*.5)||!Inside(Local(e.B),e.Width*.5))) exact=false;
        if(arcs!=null)
        foreach(var arc in arcs)
        {
            // Include small fillets, never simply discard an unknown sweep.
            var c=Local(arc.Center);
            if(!Inside(c,arc.Radius)||arc.Radius is <=0 or >120) {exact=false;break;}
            V a=Local(arc.End1)-c,b=Local(arc.End2)-c;
            double angle=Math.Atan2(a.Cross(b),a.Dot(b));
            int n=Math.Clamp((int)Math.Ceiling(Math.Abs(angle)/(2*Math.Acos(1-Math.Min(.25/arc.Radius,1)))),2,32);
            V Step(int k)=>c+V.Polar(a.Angle+angle*k/n)*arc.Radius;
            for(int j=0;j<n;j++)profile.Add(new(Step(j),Step(j+1),arc.Id));
        }
        var center=origin+u*bounds.Mid.X+v*bounds.Mid.Y;
        if(!center.Valid) return null;
        return new(path,blockHandle,blockName??"",center,size,u.Angle*180/Math.PI,mirrored,
            profile.Select(s=>new Seg(s.A-bounds.Mid,s.B-bounds.Mid,s.Id)).ToArray(),exact);
    }
}

internal sealed record EquipmentPlacement(string Id,string GroupId,string Status,string Category,
    V Center,double Yaw,double Width,double Depth,double Height,double Elevation,string? Catalog,
    string Family,bool Mirrored,string SourceId,double Score,double Margin,string Reason,
    double[]? OriginToCenterMm)
{
    public object Json(DrawingAxes axes)=>new
    {
        id=Id,groupId=GroupId,status=Status,category=Category,centerMm=axes.World(Center).XY,
        yawDeg=axes.Yaw(Yaw),sizeMm=new[]{Width,Depth,Height},elevationMm=Elevation,
        vcCatalogHint=Status=="VERIFIED"?Catalog:null,blockFamily=Family,mirrored=Mirrored,
        sourceIds=new[]{SourceId},matchScore=Score,matchMargin=Margin,matchReason=Reason,
        catalogOriginToCenterMm=OriginToCenterMm
    };
}
