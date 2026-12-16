using ACadSharp.Entities;
using CSMath;

namespace Cad2Vc;

internal sealed partial class Decode
{
    // A container's aggregate bounds are acquisition evidence, not material.
    // Retain the old conservative envelope for compact, un-clipped blocks
    // (and small arrays); never use the union as occupancy for plant wrappers.
    const double LocalHoldSpan=8000, SupportStep=1000;
    int remainingSupports=400000;
    static bool Annotation(Entity e)=>e is TextEntity or MText or AttributeEntity or Dimension or Leader;

    static Box3 SpanBox(XYZ a,XYZ b,double pad=0)=>new Box3(a,a).Add(b).Grow(pad);

    static Box3? EntityAudit(Entity e)
    {
        if(e is Line l) return SpanBox(l.StartPoint,l.EndPoint,Math.Abs(l.Thickness));
        if(PolylineSupports(e) is { } segments)
        {
            Box3? result=null;
            foreach(var (a,b,bulge,pad) in segments)
            {
                var piece=SpanBox(a,b,pad+BulgeExtent(a,b,bulge));
                result=result==null?piece:result.Value.Union(piece);
            }
            if(result!=null) return result;
        }
        BoundingBox native;
        try { native=e.GetBoundingBox(); }
        catch(Exception ex) when(ex is NotSupportedException or NotImplementedException or InvalidOperationException or ArgumentException)
        { return null; }
        if(native.Extent is not (BoundingBoxExtent.Finite or BoundingBoxExtent.Point)) return null;
        var bound=new Box3(native.Min,native.Max);
        if(e is Circle circle)
        {
            // Non-default OCS may rotate the supplied centre. Include the
            // whole radial support when no tighter bound is certified.
            var c=circle.Center;
            double radius=Math.Abs(circle.Radius)+Math.Abs(circle.Thickness);
            if(circle.Normal.X!=0||circle.Normal.Y!=0||circle.Normal.Z!=1)
            {
                radius+=Math.Sqrt(c.X*c.X+c.Y*c.Y+c.Z*c.Z);
                c=default;
            }
            bound=bound.Union(new Box3(c,c).Grow(radius));
        }
        if(e is LwPolyline poly && poly.Vertices.Count>0)
        {
            double radius=poly.Vertices.Max(v=>Math.Sqrt(v.Location.X*v.Location.X+v.Location.Y*v.Location.Y));
            double bulge=poly.Vertices.Max(v=>Math.Abs(v.Bulge));
            double width=Math.Max(Math.Abs(poly.ConstantWidth),poly.Vertices.Max(v=>Math.Max(Math.Abs(v.StartWidth),Math.Abs(v.EndWidth))));
            bound=bound.Union(new Box3(default,default).Grow((1+2*bulge)*radius+Math.Abs(poly.Elevation)+
                width+Math.Abs(poly.Thickness)));
        }
        if(e is Polyline2D old && old.Vertices.Count>0)
        {
            double radius=old.Vertices.Max(v=>Math.Sqrt(v.Location.X*v.Location.X+v.Location.Y*v.Location.Y+v.Location.Z*v.Location.Z));
            double bulge=old.Vertices.Max(v=>Math.Abs(v.Bulge));
            double width=Math.Max(Math.Max(Math.Abs(old.StartWidth),Math.Abs(old.EndWidth)),
                old.Vertices.Max(v=>Math.Max(Math.Abs(v.StartWidth),Math.Abs(v.EndWidth))));
            bound=bound.Union(new Box3(default,default).Grow((1+2*bulge)*radius+Math.Abs(old.Elevation)+
                width+Math.Abs(old.Thickness)));
        }
        return bound;
    }

    static double BulgeExtent(XYZ a,XYZ b,double bulge)
    {
        var d=b-a;
        return Math.Abs(bulge)*.5*Math.Sqrt(d.X*d.X+d.Y*d.Y+d.Z*d.Z);
    }

    static IEnumerable<(XYZ A,XYZ B,double Bulge,double Pad)>? PolylineSupports(Entity e)
    {
        static IEnumerable<(XYZ,XYZ,double,double)> Pair(
            (XYZ Point,double Bulge,double Width)[] vertices,bool closed,double thickness)
        {
            for(int k=0;k<vertices.Length-(closed?0:1)&&vertices.Length>=2;k++)
            {
                var v=vertices[k];
                yield return (v.Point,vertices[(k+1)%vertices.Length].Point,v.Bulge,v.Width+thickness);
            }
        }
        if(e is LwPolyline lw && Flat(lw.Normal))
            return Pair(lw.Vertices.Select(v=>(new XYZ(lw.Normal.Z*v.Location.X,v.Location.Y,lw.Normal.Z*lw.Elevation),v.Bulge,
                Math.Max(Math.Abs(lw.ConstantWidth),Math.Max(Math.Abs(v.StartWidth),Math.Abs(v.EndWidth))))).ToArray(),
                lw.IsClosed,Math.Abs(lw.Thickness));
        if(e is Polyline2D old && Flat(old.Normal) && old.Elevation==0 &&
            old.Vertices.All(v=>v.Location.Z==0))
            return Pair(old.Vertices.Select(v=>(new XYZ(old.Normal.Z*v.Location.X,v.Location.Y,0),v.Bulge,
                Math.Max(Math.Max(Math.Abs(old.StartWidth),Math.Abs(old.EndWidth)),Math.Max(Math.Abs(v.StartWidth),Math.Abs(v.EndWidth))))).ToArray(),
                old.IsClosed,Math.Abs(old.Thickness));
        return null;
    }

    // DXF SPATIAL_FILTER stores WCS-to-clip and the original inverse INSERT
    // matrices. Undo the first, apply the second and clip in block space.
    // A convex AABB of the real boundary deliberately retains concave corners.
    // Don't narrow on disabled, inverted/extended, tilted, or suspect filters.
    static Box? ClipWindow(Insert insert)
    {
        var f=insert.SpatialFilter;
        if(f is null||!f.DisplayBoundary||insert.IsMultiple||f.XDictionary!=null||
           !Flat(f.Normal)||f.ClipFrontPlane||f.ClipBackPlane||
           f.BoundaryPoints.Count is <2 or >128) return null;
        var a=f.InsertTransform; var b=f.InverseInsertTransform;
        if(a.M02!=0||a.M12!=0||b.M02!=0||b.M12!=0) return null;
        double det=a.M00*a.M11-a.M10*a.M01, inv=b.M00*b.M11-b.M10*b.M01;
        if(!double.IsFinite(det)||!double.IsFinite(inv)||Math.Abs(det)<1e-12||Math.Abs(inv)<1e-12)
            return null;
        var points=f.BoundaryPoints.Select(p=>new V(p.X,p.Y)).ToArray();
        if(points.Any(p=>!p.Valid)) return null;
        if(points.Length==2)
        {
            var rect=Box.Of(points[0],points[1]);
            if(rect.Size.X<=0||rect.Size.Y<=0) return null;
            points=Hull.Corners(rect);
        }
        V InBlock(V p)
        {
            double x=p.X-a.M03, y=p.Y-a.M13;
            double wX=(a.M11*x-a.M01*y)/det,wY=(a.M00*y-a.M10*x)/det;
            return new(b.M00*wX+b.M01*wY+b.M03,b.M10*wX+b.M11*wY+b.M13);
        }
        var vertices=points.Select(InBlock).ToArray();
        if(vertices.Any(p=>!p.Valid)||Hull.Of(vertices).Length<3) return null;
        return Box.Around(vertices).Grow(.02);
    }

    // Nullable support is a known-disjoint clip result; the invalid flag
    // distinguishes a bad transform so nothing unbounded can be certified.
    readonly record struct Projected(Box? Box,bool Invalid=false);

    void HoldLostGeometry(Insert root,Frame parent,int depth,string id,bool truncated,Box broad)
    {
        var rootClip=ClipWindow(root);
        bool refined=rootClip!=null||Math.Max(broad.Size.X,broad.Size.Y)>LocalHoldSpan;
        V? focus=null;
        void Add(Box b)
        {
            data.Obstructions.Add(new(id,Hull.Corners(b)));
            focus??=b.Mid;
        }
        if(!refined) Add(broad);
        else
        {
            int generated=data.Obstructions.Count;
            string? error=Collect(root,depth,b=>new(Box.Around(b.Corners().Select(p=>parent.At(p.X,p.Y)))),rootClip);
            if(error is not null)
            {
                data.Obstructions.RemoveRange(generated,data.Obstructions.Count-generated);
                data.Miss(error);
                return;
            }
            data.Info("LOCAL_INSERT_GEOMETRY");
        }
        if(focus is {} at)
        {
            if(truncated) data.IncompleteBranches.Add(at);
            else data.UnresolvedInsertCenters.Add(at);
        }

        string? Collect(Insert insert,int level,Func<Box3,Projected> higher,Box? aperture,
            (int Column,int Row,bool ScaleColumn,bool ScaleRow)? cell=null)
        {
            if(level>24) return "DEPTH_LIMIT";
            if(insert.IsMultiple&&cell==null)
            {
                int columns=insert.ColumnSpacing==0?1:Math.Max(1,(int)insert.ColumnCount);
                int rows=insert.RowSpacing==0?1:Math.Max(1,(int)insert.RowCount);
                if((long)columns*rows>remainingSupports) return "INSERT_LOCAL_SUPPORT_BUDGET";
                for(int x=0;x<columns;x++)
                for(int y=0;y<rows;y++)
                for(int sx=0;sx<=(x!=0&&insert.XScale!=1?1:0);sx++)
                for(int sy=0;sy<=(y!=0&&insert.YScale!=1?1:0);sy++)
                {
                    if(--remainingSupports<0) return "INSERT_LOCAL_SUPPORT_BUDGET";
                    if(Collect(insert,level,higher,aperture,(x,y,sx!=0,sy!=0)) is {} issue) return issue;
                }
                return null;
            }
            Projected Project(Box3 b)
            {
                if(!b.Valid) return new(null,true);
                if(aperture is {} clip)
                {
                    double x0=Math.Max(clip.Min.X,b.Min.X), y0=Math.Max(clip.Min.Y,b.Min.Y);
                    double x1=Math.Min(clip.Max.X,b.Max.X), y1=Math.Min(clip.Max.Y,b.Max.Y);
                    if(x0>x1||y0>y1) return new(null);
                    b=new(new(x0,y0,b.Min.Z),new(x1,y1,b.Max.Z));
                }
                return Transform(insert,b,cell) is {} moved?higher(moved):new(null,true);
            }
            string? Emit(Projected p)
            {
                if(p.Invalid) return "UNBOUNDED_INSERT";
                if(p.Box is not {} box) return null;
                box=box.Grow(.05);
                if(!box.Min.Valid||!box.Max.Valid) return "UNBOUNDED_INSERT";
                if(--remainingSupports<0) return "INSERT_LOCAL_SUPPORT_BUDGET";
                Add(box);
                return null;
            }
            string? Stroke(XYZ a,XYZ b,double bulge,double pad)
            {
                // Only straight spans are split. Arc envelopes and widths
                // stay conservative; never replace a curved blocker by a chord.
                var bound=Project(SpanBox(a,b,pad+BulgeExtent(a,b,bulge)));
                if(bound.Invalid||bound.Box is not {} box||bulge!=0) return Emit(bound);
                // Crossing the window can clip both original endpoints.
                // Subdivide in source space using the clipped bound's size as
                // well as the full transformed size without the local clip.
                var full=Transform(insert,SpanBox(a,b),cell);
                var estimate=full is {} all?higher(all):new(null,true);
                if(estimate.Invalid) return "UNBOUNDED_INSERT";
                var extent=estimate.Box?.Size??box.Size;
                double n=Math.Ceiling(Math.Max(extent.X,extent.Y)/SupportStep);
                if(n<2) return Emit(bound);
                if(n>65536||n>remainingSupports) return "INSERT_LOCAL_SUPPORT_BUDGET";
                int pieces=(int)n;
                for(int k=0;k<pieces;k++)
                {
                    var p=a+(b-a)*((double)k/pieces);
                    var q=a+(b-a)*((double)(k+1)/pieces);
                    if(Emit(Project(SpanBox(p,q,pad))) is {} error) return error;
                }
                return null;
            }
            foreach(var entity in insert.Block!.Entities)
            {
                if(--remainingSupports<0) return "INSERT_LOCAL_SUPPORT_BUDGET";
                if(Hidden(entity)||Annotation(entity)) continue;
                if(entity is Insert nested)
                {
                    // Entire reference integrity was checked before any
                    // clipping; skipping a geometry piece cannot hide an XREF.
                    if(Unresolved(nested)) return "UNRESOLVED_XREF";
                    if(Collect(nested,level+1,Project,ClipWindow(nested)) is {} error) return error;
                    continue;
                }
                if(entity is Line l)
                {
                    if(Stroke(l.StartPoint,l.EndPoint,0,Math.Abs(l.Thickness)) is {} error) return error;
                    continue;
                }
                if(PolylineSupports(entity) is {} segments)
                {
                    foreach(var (a,b,bulge,pad) in segments)
                    {
                        if(--remainingSupports<0) return "INSERT_LOCAL_SUPPORT_BUDGET";
                        if(Stroke(a,b,bulge,pad) is {} error) return error;
                    }
                    continue;
                }
                if(EntityAudit(entity) is not {} physical) return "UNBOUNDED_INSERT";
                if(Emit(Project(physical)) is {} issue) return issue;
            }
            return null;
        }
    }
}
