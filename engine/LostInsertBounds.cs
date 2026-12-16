using ACadSharp.Entities;
using ACadSharp.Tables;
using CSMath;

namespace Cad2Vc;

internal sealed partial class Decode
{
    readonly record struct Box3(XYZ Min,XYZ Max)
    {
        public Box3 Add(XYZ p)=>new(new(Math.Min(Min.X,p.X),Math.Min(Min.Y,p.Y),Math.Min(Min.Z,p.Z)),
            new(Math.Max(Max.X,p.X),Math.Max(Max.Y,p.Y),Math.Max(Max.Z,p.Z)));
        public Box3 Union(Box3 b)=>Add(b.Min).Add(b.Max);
        public Box3 Grow(double n)=>new(new(Min.X-n,Min.Y-n,Min.Z-n),new(Max.X+n,Max.Y+n,Max.Z+n));
        public IEnumerable<XYZ> Corners()
        {
            for(int i=0;i<8;i++) yield return new((i&1)==0?Min.X:Max.X,(i&2)==0?Min.Y:Max.Y,
                (i&4)==0?Min.Z:Max.Z);
        }
        public bool Valid=>Corners().All(v=>new V(v.X,v.Y).Valid&&Math.Abs(v.Z)<=1e12);
    }

    sealed record DefinitionAudit(Box3? Bounds,string? Fatal);
    readonly Dictionary<(BlockRecord Block,int Depth),DefinitionAudit> lostAudits=[];
    readonly HashSet<BlockRecord> reviewing=[];
    int remainingAudit=400000;

    static bool Hidden(Entity e)=>e.IsInvisible||!e.Layer.IsOn||((int)e.Layer.Flags&1)!=0;

    static bool Unresolved(Insert i)=>i.Block==null || !string.IsNullOrEmpty(i.Block.BlockEntity.XRefPath) ||
        ((int)i.Block.BlockEntity.Flags&12)!=0;

    static Box3? Transform(Insert i,Box3 from)
    {
        var n=i.Normal;
        double length=Math.Sqrt(n.X*n.X+n.Y*n.Y+n.Z*n.Z);
        if(length<1e-8||!double.IsFinite(length)) return null;
        n=n*(1/length);
        // DWG arbitrary-axis OCS basis. For an array take a single full
        // enclosure of first/last row and column; never expand occurrences.
        XYZ yOrZ=Math.Abs(n.X)<1.0/64&&Math.Abs(n.Y)<1.0/64?new(0,1,0):new(0,0,1);
        XYZ x=XYZ.Cross(yOrZ,n);
        x=x*(1/Math.Sqrt(x.X*x.X+x.Y*x.Y+x.Z*x.Z));
        XYZ y=XYZ.Cross(n,x);
        double s=Math.Sin(i.Rotation),c=Math.Cos(i.Rotation);
        XYZ a=x*c+y*s,b=y*c-x*s;
        XYZ ToWorld(XYZ p)=>x*p.X+y*p.Y+n*p.Z;
        XYZ anchor=ToWorld(i.InsertPoint), basePoint=i.Block!.BlockEntity.BasePoint;
        XYZ Translate(XYZ p)
        {
            var d=p-basePoint;
            return anchor+a*(d.X*i.XScale)+b*(d.Y*i.YScale)+n*(d.Z*i.ZScale);
        }
        var first=Translate(from.Min);
        var result=new Box3(first,first);
        foreach(var v in from.Corners()) result=result.Add(Translate(v));
        double col=Math.Max(0,i.ColumnCount-1)*i.ColumnSpacing;
        double row=Math.Max(0,i.RowCount-1)*i.RowSpacing;
        var initial=result;
        // Include both block-metric and already-scaled spacing conventions.
        foreach(var u in new[]{0.0,col,col*i.XScale})
        foreach(var v in new[]{0.0,row,row*i.YScale})
        {
            XYZ shift=a*u+b*v;
            result=result.Add(initial.Min+shift).Add(initial.Max+shift);
        }
        return result.Valid?result:null;
    }

    DefinitionAudit Audit(BlockRecord block,int depth)
    {
        if(depth>24) return new(null,"DEPTH_LIMIT");
        var key=(block,depth);
        if(lostAudits.TryGetValue(key,out var prior)) return prior;
        if(!reviewing.Add(block)) return new(null,"BLOCK_CYCLE");
        try
        {
            Box3? bounds=null;
            bool unbounded=false;
            foreach(var e in block.Entities)
            {
                if(--remainingAudit<0) return new(null,"INSERT_INTEGRITY_BUDGET");
                if(Hidden(e)||e is TextEntity or MText or AttributeEntity) continue;
                Box3? found;
                if(e is Insert child)
                {
                    if(Unresolved(child)) return new(null,"UNRESOLVED_XREF");
                    var audit=Audit(child.Block!,depth+1);
                    if(audit.Fatal!=null && audit.Fatal!="UNBOUNDED_INSERT") return audit;
                    if(audit.Fatal!=null) unbounded=true;
                    if(audit.Bounds==null) continue;
                    found=Transform(child,audit.Bounds.Value);
                }
                else
                {
                    BoundingBox native;
                    try {native=e.GetBoundingBox();}
                    catch(Exception ex) when(ex is NotSupportedException or NotImplementedException or InvalidOperationException or ArgumentException)
                    {unbounded=true;continue;}
                    if(native.Extent is not (BoundingBoxExtent.Finite or BoundingBoxExtent.Point))
                    { unbounded=true; continue; }
                    found=new Box3(native.Min,native.Max);
                    if(e is Circle circle)
                    {
                        // For a non-default OCS the world centre may rotate
                        // away from the entity coordinates. Enclose its full
                        // radial support before transforming the INSERT.
                        var center=circle.Center;
                        double r=Math.Abs(circle.Radius)+Math.Abs(circle.Thickness);
                        if(circle.Normal.Z!=1 || circle.Normal.X!=0 || circle.Normal.Y!=0)
                        {
                            r+=Math.Sqrt(center.X*center.X+center.Y*center.Y+center.Z*center.Z);
                            center=default;
                        }
                        found=found.Value.Union(new Box3(center,center).Grow(r));
                    }
                    if(e is Line line) found=found.Value.Grow(Math.Abs(line.Thickness));
                    if(e is LwPolyline poly && poly.Vertices.Count>0)
                    {
                        // Bound varying widths and bulged critical segments.
                        double radius=poly.Vertices.Max(v=>Math.Sqrt(v.Location.X*v.Location.X+v.Location.Y*v.Location.Y));
                        double bulge=poly.Vertices.Max(v=>Math.Abs(v.Bulge));
                        double width=Math.Max(Math.Abs(poly.ConstantWidth),poly.Vertices.Max(v=>Math.Max(Math.Abs(v.StartWidth),Math.Abs(v.EndWidth))));
                        double envelope=(1+2*bulge)*radius+Math.Abs(poly.Elevation)+width+Math.Abs(poly.Thickness);
                        found=found.Value.Union(new Box3(default,default).Grow(envelope));
                    }
                    if(e is Polyline2D old && old.Vertices.Count>0)
                    {
                        double radius=old.Vertices.Max(v=>Math.Sqrt(v.Location.X*v.Location.X+v.Location.Y*v.Location.Y+v.Location.Z*v.Location.Z));
                        double bulge=old.Vertices.Max(v=>Math.Abs(v.Bulge));
                        double width=Math.Max(Math.Max(Math.Abs(old.StartWidth),Math.Abs(old.EndWidth)),
                            old.Vertices.Max(v=>Math.Max(Math.Abs(v.StartWidth),Math.Abs(v.EndWidth))));
                        found=found.Value.Union(new Box3(default,default).Grow((1+2*bulge)*radius+
                            Math.Abs(old.Elevation)+width+Math.Abs(old.Thickness)));
                    }
                }
                if(found is {Valid:true} box) bounds=bounds==null?box:bounds.Value.Union(box);
                else unbounded=true;
            }
            var report=new DefinitionAudit(bounds,unbounded?"UNBOUNDED_INSERT":null);
            if(lostAudits.Count<50000) lostAudits[key]=report;
            return report;
        }
        finally {reviewing.Remove(block);}
    }

    void HoldInsert(Insert i,Frame parent,int depth,string id,bool truncated=false)
    {
        var audit=Audit(i.Block!,depth);
        if(audit.Fatal!=null) {data.Miss(audit.Fatal);return;}
        if(!truncated) data.Miss("UNSUPPORTED_INSERT");
        if(audit.Bounds==null) return; // no visible physical content
        var envelope=Transform(i,audit.Bounds.Value);
        if(envelope is not { } box) {data.Miss("UNBOUNDED_INSERT");return;}
        var world=Box.Around(box.Corners().Select(p=>parent.At(p.X,p.Y))).Grow(.05);
        if(!world.Min.Valid||!world.Max.Valid) {data.Miss("UNBOUNDED_INSERT");return;}
        // Not a wall, object, or replacement. Hold independent opening and
        // structural checks that intersect this unresolved material only.
        data.Obstructions.Add(new(id,Hull.Corners(world)));
        if(truncated) data.IncompleteBranches.Add(world.Mid);
        else data.UnresolvedInsertCenters.Add(world.Mid);
    }
}
