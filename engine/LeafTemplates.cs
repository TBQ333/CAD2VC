namespace Cad2Vc;

// A dense leaf is peeled once per exact signed linear transform. Parent
// containers, clipped/XREF inserts and changed scales never share a template.
// Prototypes own physical material, not instance paths or world placements.
internal sealed partial class Plan
{
    public sealed record LeafCopy(Box Bounds,V Shift,Lazy<Clearance> Material);
    public readonly List<LeafCopy> LeafCopies=[];
    public readonly List<V> IncompleteBranches=[];
    public readonly List<V> UnresolvedInsertCenters=[];
}

internal sealed partial class Decode
{
    sealed record Template(V Anchor,Box Island,V[] Hull,Box Bounds,Lazy<Clearance> Material,
        EquipmentOccurrence? Shape,int Count,KeyValuePair<string,int>[] Info);
    readonly Dictionary<(ulong Definition,V X,V Y,int Depth),Template> templates=[];

    void Occurrence(EquipmentOccurrence? occurrence)
    {
        if(occurrence==null) return;
        if(data.DeviceOccurrences.Count<50000) data.DeviceOccurrences.Add(occurrence);
        else data.Miss("DEVICE_OCCURRENCE_LIMIT");
    }

    bool Replay(ulong handle,Frame w,string path,int depth)
    {
        if(!templates.TryGetValue((handle,w.X,w.Y,depth),out var t)) return false;
        var shift=w.Origin-t.Anchor;
        Box Move(Box b)=>new(b.Min+shift,b.Max+shift);
        var material=Move(t.Bounds);
        if(!material.Min.Valid||!material.Max.Valid||!w.Origin.Valid) return false;
        var box=Move(t.Island);
        data.Devices.Add(box);
        data.DeviceFootprints[box]=Array.ConvertAll(t.Hull,v=>v+shift);
        data.LeafCopies.Add(new(material,shift,t.Material));
        if(t.Shape is { } shape)
            Occurrence(shape with { Center=shape.Center+shift, Path=path });
        // These are logical source entities, not new work/geometry allocations.
        data.Count=checked(data.Count+t.Count);
        foreach(var (reason,value) in t.Info) data.Info(reason,value);
        data.Info("DENSE_LEAF_REUSED");
        data.Info("CACHED_ENTITIES",t.Count);
        return true;
    }

    void SaveTemplate(ulong handle,Frame frame,int depth,Box island,List<Seg> lines,int fillStart,int sectionStart,
        EquipmentOccurrence? shape,int count,Dictionary<string,int> before)
    {
        // Clearance against a copy is an exact inverse-translation query, not
        // a filled bounding box. The latter falsely blocks clear interior gaps.
        var material=new Plan();
        material.Edges.AddRange(lines);
        material.Filled.AddRange(data.Filled.Skip(fillStart));
        material.Sections.AddRange(data.Sections.Skip(sectionStart));
        var extents=material.Extents;
        double pad=material.Sections.Select(s=>s.Width+s.Depth).DefaultIfEmpty().Max();
        foreach(var s in material.Edges.Concat(material.Filled)) pad=Math.Max(pad,Math.Abs(s.Width));
        var delta=data.InfoCounts.Select(k=>new KeyValuePair<string,int>(k.Key,k.Value-before.GetValueOrDefault(k.Key)))
            .Where(k=>k.Value>0).ToArray();
        templates[(handle,frame.X,frame.Y,depth)]=new(frame.Origin,island,data.DeviceFootprints[island],extents.Grow(pad),
            new Lazy<Clearance>(()=>new Clearance(material)),shape,count,delta);
    }
}
