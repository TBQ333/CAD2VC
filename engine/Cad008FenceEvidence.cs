using ACadSharp.Entities;
using ACadSharp.Tables;

namespace Cad2Vc;

internal sealed partial class Plan
{
    // Side table keeps the large Seg value type unchanged. Arrangement retains
    // source IDs; splitting one stroke must never create a second witness.
    internal readonly HashSet<string> Dashed=new(StringComparer.Ordinal);
    internal readonly List<Section> Terminals=[];
}

internal sealed partial class Decode
{
    static bool Discrete(LineType? t)
    {
        if(t==null || string.Equals(t.Name,"CONTINUOUS",StringComparison.OrdinalIgnoreCase))return false;
        bool ink=false,blank=false;
        int n=0;
        foreach(var s in t.Segments)
        {
            if(++n>64||s.IsShape||s.IsText)return false;
            ink|=s.Length>0;
            blank|=s.Length<0;
        }
        // Names such as HIDDEN are not proof: require actual ink + pen up.
        return ink&&blank;
    }
    static bool LayerPattern(Entity item,bool? inheritedLayerZero)=>
        item.Layer?.Name=="0"&&inheritedLayerZero is { } inherited ? inherited : Discrete(item.Layer?.LineType);

    static bool Pattern(Entity item,bool block,bool? inheritedLayerZero)
    {
        var t=item.LineType;
        if(t==null||string.Equals(t.Name,"BYLAYER",StringComparison.OrdinalIgnoreCase))
            return LayerPattern(item,inheritedLayerZero);
        if(string.Equals(t.Name,"BYBLOCK",StringComparison.OrdinalIgnoreCase))return block;
        return Discrete(t);
    }
}

internal sealed partial class Spatial
{
    sealed record Perimeter(bool Pattern,bool Ticks,bool Aisle,bool Complete);

    // All edges are physical WCS edges. Virtual gates count toward neither
    // rhythm nor support. Faces are CCW, so only a line on the right can
    // witness an external aisle. A second nearby wall skin vetoes inference.
    Perimeter PerimeterEvidence(Seg[] rails,Face face,Index<Seg> ticks,
        Index<Seg> structuralLines,int distinctIslands,double occupancy)
    {
        var reject=new Perimeter(false,false,false,false);
        if(rails.Length is <3 or >128 || face.Ring.Length-rails.Length>1 ||
            rails.Any(s=>s.Length<180||s.Width>35) ||
            face.Area*2/rails.Sum(x=>x.Length)<950 ||
            rails.Select(e=>e.Id).Distinct().Count()<3 ||
            face.Ring.Any(e=>e.Id[0]=='~'&&e.Length>3500))return reject;
        List<V> patterned=[],pitched=[],aisles=[];
        double total=0,broken=0;
        int work=0;
        HashSet<string> ids=rails.Select(e=>e.Id).ToHashSet();
        foreach(var rail in rails)
        {
            V u=rail.U;
            total+=rail.Length;
            if(plan.Dashed.Contains(rail.Id)){broken+=rail.Length; patterned.Add(u);}
            if(rail.Length<750)continue;
            List<(double t,double width)> stations=[];
            foreach(var tick in ticks.Query(rail.Box.Grow(120)))
            {
                if(++work>32768) {plan.Info("FENCE_LOCAL_PROBE_CAP");return reject;}
                if(ids.Contains(tick.Id)||Math.Abs(tick.U.Dot(u))>.025 ||
                   Math.Abs((tick.Mid-rail.A).Cross(u))>5)continue;
                double t=(tick.Mid-rail.A).Dot(u);
                if(t>20&&t<rail.Length-20)stations.Add((t,tick.Length));
            }
            stations.Sort();
            for(int k=3;k<stations.Count;k++)
            {
                var a=stations[k-3];var b=stations[k-2];var c=stations[k-1];var d=stations[k];
                double step=b.t-a.t;
                if(step is <300 or >2500 || Math.Abs(c.t-b.t-step)>step*.04 ||
                    Math.Abs(d.t-c.t-step)>step*.04 ||
                    Math.Max(Math.Abs(a.width-b.width),Math.Max(Math.Abs(a.width-c.width),Math.Abs(a.width-d.width)))>3)continue;
                pitched.Add(u);
                break;
            }
            foreach(var e in structuralLines.Query(rail.Box.Grow(4000)))
            {
                if(++work>32768) {plan.Info("FENCE_LOCAL_PROBE_CAP");return reject;}
                if(ids.Contains(e.Id)||Math.Abs(e.U.Cross(u))>.01)continue;
                double lo=(e.A-rail.A).Dot(u),hi=(e.B-rail.A).Dot(u);
                double overlap=Math.Min(Math.Max(lo,hi),rail.Length)-Math.Max(0,Math.Min(lo,hi));
                if(overlap<rail.Length*.65)continue;
                double outside=(e.Mid-rail.A).Cross(u);
                if(Math.Abs(outside) is >=50 and <=550)return reject;
                if(outside is >=850 and <=4000 && e.Length>=1500)aisles.Add(u);
            }
        }
        static bool Axes(List<V> v)=>v.Count>=2&&v.Any(x=>Math.Abs(x.Cross(v[0]))>.7);
        bool pattern=broken>=total*.7&&Axes(patterned);
        bool cadence=Axes(pitched);
        bool aisle=Axes(aisles);
        // A multi-machine installation alone is not proof. Independently
        // measured exterior parallel aisles, real ticks or a dash pattern
        // on two axes must agree. Never build a closed loop from an AABB.
        bool occupied=occupancy is >=.10 and <=.88;
        bool complete=occupied && (pattern&&(distinctIslands>=2||aisle||pitched.Count>0)
            ||cadence || aisle&&distinctIslands>=2);
        return new(pattern,cadence,aisle,complete);
    }
}
