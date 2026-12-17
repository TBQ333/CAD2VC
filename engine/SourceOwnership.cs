namespace Cad2Vc;

// A CAD SOLID sometimes paints a profile drawn again as a closed outline.
// Claim only the same material. A coincident lost-INSERT bound, a different
// occurrence or a merely similar centre is never such evidence.
internal sealed partial class Result
{
    readonly Dictionary<SolidRegion,string> columnPaint=new(ReferenceEqualityComparer.Instance);
    public bool OwnedByColumn(SolidRegion s,string owner)=>columnPaint.GetValueOrDefault(s)==owner;
    public string? PaintOwner(SolidRegion s)=>columnPaint.GetValueOrDefault(s);

    static bool SameOccurrence(string a,string b)
    {
        int i=a.LastIndexOf('/'), j=b.LastIndexOf('/');
        return i>0&&i==j&&a.AsSpan(0,i).SequenceEqual(b.AsSpan(0,j));
    }

    internal static bool SamePaint(Section s,SolidRegion b)
    {
        if(!b.FromCadSolid||s.Shape!="rect"||b.Polygon.Length!=4)return false;
        var outline=Assembly3dGeometry.BoxPoly(s.Center,V.Polar(s.Yaw*Math.PI/180),s.Width,s.Depth);
        const double tol=Assembly3dGeometry.Tol;
        return outline.All(p=>b.Polygon.Any(q=>p.Distance(q)<=tol))&&
            b.Polygon.All(q=>outline.Any(p=>p.Distance(q)<=tol));
    }

    public void BindColumnFills()
    {
        if(Columns.Count==0||Source.HasFatalLoss)return;
        var grids=Groups.Where(g=>g.Kind=="column_grid"&&
            (g.Evidence.Contains("non_collinear_lattice")&&g.Evidence.Contains("occupied_corners")&&
             g.Evidence.Contains("rack_spacing_veto")||g.Evidence.Contains("paired_axes")||g.Evidence.Contains("frame_symbol")))
            .Select(g=>g.Id).ToHashSet(StringComparer.Ordinal);
        var paint=new Index<SolidRegion>(Source.Obstructions.Where(b=>b.FromCadSolid&&b.Polygon.Length==4),b=>b.Bounds);
        var claimed=new Dictionary<SolidRegion,int>(ReferenceEqualityComparer.Instance);
        const double tol=Assembly3dGeometry.Tol;
        for(int i=0;i<Columns.Count;i++)
        {
            var c=Columns[i];
            if(c.Shape is not {Shape:"rect"} s||!grids.Contains(c.GroupId))continue;
            var ids=s.Id.Split('+');
            if(ids.Length>=256)continue;
            bool Same(SolidRegion b)=>!ids.Contains(b.Id)&&ids.Any(id=>SameOccurrence(id,b.Id))&&
                SamePaint(s,b);
            var hits=paint.Query(Box.Of(s.Center,s.Center).Grow(tol)).Take(513).ToArray();
            if(hits.Length>512)continue;
            var exact=hits.Where(Same).Take(2).ToArray();
            if(exact.Length==1&&!claimed.TryAdd(exact[0],i))claimed[exact[0]]=-1;
        }
        foreach(var (solid,i) in claimed)
        {
            if(i<0)continue;
            var c=Columns[i];
            columnPaint.Add(solid,c.Id);
            Columns[i]=c with {Shape=c.Shape with {Id=c.Shape.Id+"+"+solid.Id}};
            Source.Info("COLUMN_OUTLINE_FILL_BOUND");
        }
    }
}