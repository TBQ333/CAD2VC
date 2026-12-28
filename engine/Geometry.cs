namespace Cad2Vc;

// All geometry is in model-space millimetres. No snapped coordinate replaces the source.
internal readonly record struct V(double X, double Y)
{
    public static V operator +(V a, V b) => new(a.X + b.X, a.Y + b.Y);
    public static V operator -(V a, V b) => new(a.X - b.X, a.Y - b.Y);
    public static V operator *(V p, double n) => new(p.X * n, p.Y * n);
    public double Dot(V b) => X*b.X + Y*b.Y;
    public double Cross(V b) => X*b.Y - Y*b.X;
    public double Length => Math.Sqrt(Dot(this));
    public double Distance(V b) => (b-this).Length;
    public V Unit => this * (1 / Length);
    public V Left => new(-Y, X);
    public double Angle => Math.Atan2(Y,X);
    public static V Polar(double a) => new(Math.Cos(a),Math.Sin(a));
    public double[] XY => [X, Y];
    public bool Valid => Math.Abs(X) <= 1e12 && Math.Abs(Y) <= 1e12;
}

internal readonly record struct Seg(V A, V B, string Id, double Width=0)
{
    public double Length => A.Distance(B);
    public V D => B-A;
    public V U => D.Unit;
    public V Mid => (A+B)*.5;
    public double Dist(V p) => (A+U*Math.Clamp((p-A).Dot(U),0,Length)).Distance(p);
    public Box Box => Box.Of(A,B);
}

internal readonly record struct Box(V Min, V Max)
{
    public static Box Of(V a, V b) => new(new(Math.Min(a.X,b.X),Math.Min(a.Y,b.Y)),new(Math.Max(a.X,b.X),Math.Max(a.Y,b.Y)));
    public Box Add(V p) => new(Of(Min,p).Min,Of(Max,p).Max);
    public Box Grow(double r) => new(Min-new V(r,r),Max+new V(r,r));
    public bool Contains(V p) => Min.X<=p.X && Min.Y<=p.Y && p.X<=Max.X && p.Y<=Max.Y;
    public bool Touch(Box b) => Min.X<=b.Max.X && Min.Y<=b.Max.Y && Max.X>=b.Min.X && Max.Y>=b.Min.Y;
    public V Mid => (Min+Max)*.5;
    public V Size => Max-Min;
    public static Box Around(IEnumerable<V> points)
    {
        using var it=points.GetEnumerator();
        if(!it.MoveNext()) return default;
        Box box=new(it.Current,it.Current);
        while(it.MoveNext()) box=box.Add(it.Current);
        return box;
    }
}

// Median AABB tree. Long entities do not get duplicated into thousands of grid cells.
internal sealed class Index<T>
{
    readonly T[] items;
    readonly Func<T,Box> locate;
    sealed record Node(Box Bounds, int Lo, int Hi, Node? A=null, Node? B=null);
    readonly Node? root;
    public Index(IEnumerable<T> source, Func<T,Box> locate,bool anyOrder=false)
    {
        this.locate=locate;
        items=source.ToArray();
        if(items.Length==0)return;
        if(!anyOrder||items.Length<4096)
        {
            root=Build(0,items.Length);
            return;
        }
        // Boolean clearance queries can visit a complete set in any
        // order. Pack by Morton code once instead of sorting the same
        // half-million short strokes at every level of the tree. Leaves
        // and branches still use the exact original bounds, including
        // long strokes crossing many spatial cells.
        var boxes=new Box[items.Length];
        Box area=boxes[0]=locate(items[0]);
        for(int i=1;i<items.Length;i++)
        {
            Box b=boxes[i]=locate(items[i]);
            area=area.Add(b.Min).Add(b.Max);
        }
        static uint Spread(double value)
        {
            uint k=(uint)Math.Clamp(value,0,65535);
            k=(k|(k<<8))&0x00ff00ff;
            k=(k|(k<<4))&0x0f0f0f0f;
            k=(k|(k<<2))&0x33333333;
            return (k|(k<<1))&0x55555555;
        }
        double x=65535/Math.Max(.001,area.Size.X),y=65535/Math.Max(.001,area.Size.Y);
        var order=new ulong[items.Length];
        for(int i=0;i<items.Length;i++)
        {
            var p=boxes[i].Mid-area.Min;
            uint code=Spread(p.X*x)|(Spread(p.Y*y)<<1);
            order[i]=((ulong)code<<32)|(uint)i;
        }
        Array.Sort(order);
        Node Packed(int lo,int hi)
        {
            if(hi-lo<=12)
            {
                Box span=boxes[(int)order[lo]];
                for(int i=lo+1;i<hi;i++)
                {
                    Box b=boxes[(int)order[i]];
                    span=span.Add(b.Min).Add(b.Max);
                }
                return new(span,lo,hi);
            }
            int mid=(lo+hi)/2;
            var left=Packed(lo,mid);var right=Packed(mid,hi);
            return new(left.Bounds.Add(right.Bounds.Min).Add(right.Bounds.Max),lo,hi,left,right);
        }
        root=Packed(0,items.Length);
        permutation=Array.ConvertAll(order,k=>(int)k);
    }
    readonly int[]? permutation;
    Node Build(int lo, int hi)
    {
        var box=locate(items[lo]);
        for(int i=lo+1;i<hi;i++)
        {
            var b=locate(items[i]); box=box.Add(b.Min).Add(b.Max);
        }
        if(hi-lo<=12) return new(box,lo,hi);
        bool x=box.Size.X>=box.Size.Y;
        double Key(T a)=> x?locate(a).Mid.X:locate(a).Mid.Y;
        Array.Sort(items,lo,hi-lo,Comparer<T>.Create((a,b)=>Key(a).CompareTo(Key(b))));
        int mid=(lo+hi)/2;
        return new(box,lo,hi,Build(lo,mid),Build(mid,hi));
    }
    public IEnumerable<T> Query(Box search)
    {
        if(root==null) yield break;
        Stack<Node> stack=new();
        stack.Push(root);
        while(stack.TryPop(out var n))
        {
            if(!n.Bounds.Touch(search)) continue;
            if(n.A!=null) { stack.Push(n.B!); stack.Push(n.A); continue; }
            for(int k=n.Lo;k<n.Hi;k++)
            {
                int i=permutation==null?k:permutation[k];
                if(locate(items[i]).Touch(search)) yield return items[i];
            }
        }
    }
}

internal sealed record Section(V Center,double Width,double Depth,double Yaw,string Shape,string Id,V[]? Outline=null);
internal sealed record SolidRegion(string Id,V[] Polygon,bool FromCadSolid=false)
{
    public Box Bounds { get; } = Box.Around(Polygon);
}
internal sealed record Sweep(V Center,double Radius,V End1,V End2,string Id);
// Measured material contacts for framed openings only. This internal proof
// is not an alternative net-width or serialized blueprint authority.
internal readonly record struct MeasuredFramedSpan(V HostEnd,V PeerEnd,V HostAxis);
internal sealed record Label(V At,bool Room,bool Mark,bool Safety,bool Transport,string Id,
    string? Opening=null,double Sill=0,double? Height=null,string Caption="");

internal sealed partial class Plan
{
    public readonly List<Seg> Edges=[];
    public readonly List<Section> Sections=[];
    public readonly List<Sweep> Arcs=[];
    public readonly Dictionary<string,MeasuredFramedSpan> MeasuredFramedOpenings=new(StringComparer.Ordinal);
    public readonly List<Label> Labels=[];
    public readonly List<Box> Devices=[];
    public readonly Dictionary<Box,V[]> DeviceFootprints=[];
    public readonly List<Seg> Filled=[];
    public readonly List<SolidRegion> Obstructions=[];
    public readonly Dictionary<string,Section> SolidPostCandidates=[];
    // The source post is material everywhere else, including unrelated gates,
    // plant equipment, walls and columns. Only the same fence endpoint owns it.
    public bool OwnPost(SolidRegion obstruction,Seg edge)=>SolidPostCandidates.TryGetValue(obstruction.Id,out var p)&&
        (p.Center.Distance(edge.A)<=.03||p.Center.Distance(edge.B)<=.03);
    public readonly List<EquipmentOccurrence> DeviceOccurrences=[];
    public readonly List<Seg> PeeledStrokes=[];
    public readonly List<Section> PeeledSections=[];
    public readonly Dictionary<string,int> Loss=[];
    public int Count, InsUnits, DeclaredUnits;
    public string? SuggestedUnits, ConfirmedUnits;
    public readonly HashSet<string> NonWallIds=[],OpeningLines=[];
    // Only irrecoverable source loss belongs in the legacy blocking ledger.
    // Noise counts are independent of whether they occurred inside an INSERT.
    public readonly Dictionary<string,int> InfoCounts=[];
    public int MissingGeometryCount { get; private set; }
    public bool HasFatalLoss => Loss.Count!=0;
    public bool PlotReviewOnly=>InfoCounts.ContainsKey("PLOT_DPI_REVIEW");
    public void Info(string reason,int count=1)
    {
        if(count>0) InfoCounts[reason]=checked(InfoCounts.GetValueOrDefault(reason)+count);
    }
    public void Miss(string reason,int count=1)
    {
        if(count<=0) return;
        if(reason is "HIDDEN" or "DEGENERATE" or "OTHER_ARC" or "BULGE" or "EMPTY_POLYLINE"
            or "VARIABLE_WIDTH" or "UNSUPPORTED_ENTITY_OR_PLANE"
            or "READER_NOTIFICATION" || reason.StartsWith("FILL_",StringComparison.Ordinal))
        { Info(reason,count); return; }
        MissingGeometryCount=checked(MissingGeometryCount+count);
        // A discarded occurrence/tile cannot certify its own shape. Keep other
        // instances. Unrecoverable truncation must use a distinct fatal code.
        if(reason is "UNSUPPORTED_INSERT" or "EXPANSION_LIMIT" or "DEVICE_OCCURRENCE_LIMIT" or "GRID_HOTSPOT"
           or "ISSUE_LIMIT" or "GROUP_LIMIT" or "LOCAL_DENSITY_CAP")
        { Info(reason,count); return; }
        // Fail closed for UNKNOWN_UNITS, UNRESOLVED_XREF, BLOCK_CYCLE, DEPTH_LIMIT,
        // READER_ERROR and any unclassified global loss or incomplete safety pass.
        Loss[reason]=checked(Loss.GetValueOrDefault(reason)+count);
    }
    public Box Extents => Box.Around(Edges.SelectMany(s=>new[]{s.A,s.B})
        .Concat(Sections.Select(s=>s.Center)).Concat(Labels.Select(t=>t.At))
        .Concat(Devices.SelectMany(s=>new[]{s.Min,s.Max})).Concat(Filled.SelectMany(e=>new[]{e.A,e.B})).Concat(Obstructions.SelectMany(e=>new[]{e.Bounds.Min,e.Bounds.Max})));
}
