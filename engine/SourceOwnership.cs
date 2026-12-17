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

    // A small, isolated paint+outline INSERT from a proven frame family
    // is measured material even when its spacing cannot prove a column.
    // A flush side is not a cutter. Retain the original obstruction for
    // all other purposes, including door, gate and equipment clearance.
    readonly HashSet<SolidRegion> knownProfiles=new(ReferenceEqualityComparer.Instance);

    public bool FlushProfile(SolidRegion region,V[] wall)
    {
        if(!knownProfiles.Contains(region)||Assembly3dGeometry.Intersects(wall,region.Polygon))return false;
        const double tol=Assembly3dGeometry.Tol;
        for(int i=0;i<wall.Length;i++)
        {
            var a=wall[i];var b=wall[(i+1)%wall.Length];
            if(a.Distance(b)<=tol)continue;
            var u=(b-a).Unit;
            var face=region.Polygon;
            for(int j=0;j<face.Length;j++)
            {
                var p=face[j]-a;var q=face[(j+1)%face.Length]-a;
                if(Math.Abs(p.Cross(u))>tol||Math.Abs(q.Cross(u))>tol)continue;
                var lo=Math.Min(p.Dot(u),q.Dot(u));var hi=Math.Max(p.Dot(u),q.Dot(u));
                if(Math.Min(hi,a.Distance(b))-Math.Max(lo,0)>tol)return true;
            }
        }
        return false;
    }

    void IndexFramePaint(Index<SolidRegion> paint)
    {
        if(Source.ProfileSymbols.Count==0)return;
        var frames=Groups.Where(g=>g.Kind=="column_grid"&&g.Evidence.Contains("non_collinear_lattice")
            &&g.Evidence.Contains("occupied_corners")&&g.Evidence.Contains("rack_spacing_veto"))
            .Select(g=>g.Id).ToHashSet(StringComparer.Ordinal);
        var proven=Columns.Where(c=>frames.Contains(c.GroupId)).SelectMany(c=>c.Shape.Id.Split('+'))
            .Select(id=>Source.ProfileSymbols.GetValueOrDefault(id)).Where(h=>h!=0)
            .GroupBy(h=>h).Where(g=>g.Take(4).Count()==4).Select(g=>g.Key).ToHashSet();
        if(proven.Count==0)return;
        int work=0;
        foreach(var s in Source.Sections)
        {
            if(!proven.Contains(Source.ProfileSymbols.GetValueOrDefault(s.Id)))continue;
            var near=paint.Query(Box.Of(s.Center,s.Center)).Take(65).ToArray();
            if((work+=near.Length)>500_000){Source.Info("PROFILE_CONTACT_LIMIT");break;}
            if(near.Length>64)continue;
            var same=near.Where(b=>b.Id!=s.Id&&SameOccurrence(s.Id,b.Id)&&SamePaint(s,b)).Take(2).ToArray();
            if(same.Length==1&&!columnPaint.ContainsKey(same[0]))knownProfiles.Add(same[0]);
        }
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
        IndexFramePaint(paint);
    }
}