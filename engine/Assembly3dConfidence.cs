namespace Cad2Vc;

internal sealed partial class Assembly3d
{
    void HoldMixed(string a,string aState,string b,string bState)
    {
        if(aState=="VERIFIED"&&bState!="VERIFIED") heldOwners.Add(a);
        if(bState=="VERIFIED"&&aState!="VERIFIED") heldOwners.Add(b);
    }

    void ApplyConfidenceHolds()
    {
        if(heldOwners.Count==0) return;
        issues.Add("CONFIDENCE_INTERFACE_UNRESOLVED");
        var groups=r.Walls.Select(e=>(e.Id,e.GroupId)).Concat(r.Columns.Select(e=>(e.Id,e.GroupId)))
            .Concat(r.Fences.Select(e=>(e.Id,e.GroupId))).Concat(r.Equipment.Select(e=>(e.Id,e.GroupId))).ToDictionary(t=>t.Id,t=>t.GroupId);
        foreach(var o in r.Openings.Where(o=>heldOwners.Contains(o.Id))) heldOwners.Add(o.HostId);
        var periodic=r.Groups.Where(Periodic).Select(g=>g.Id).ToHashSet(StringComparer.Ordinal);
        bool IsPeriodicColumn(string owner)=>groups.TryGetValue(owner,out var group)&&periodic.Contains(group);
        var held=heldOwners.Where(id=>groups.ContainsKey(id)&&!IsPeriodicColumn(id)).Select(id=>groups[id]).ToHashSet();
        foreach(var (id,g) in groups) if(held.Contains(g)) heldOwners.Add(id);
        for(int i=0;i<r.Groups.Count;i++)
        {
            var g=r.Groups[i];
            if(g.Status!="VERIFIED"||!held.Contains(g.Id)) continue;
            r.Groups[i]=g with {Status=Result.Preview,Evidence=[..g.Evidence,"confidence_interface_unresolved"]};
            r.Warn("AMBIGUOUS_GEOMETRY",g.Focus,g.Id,detail:"CONFIDENCE_INTERFACE_UNRESOLVED");
        }
        for(int i=0;i<r.Walls.Count;i++) if(heldOwners.Contains(r.Walls[i].Id))
            r.Walls[i]=r.Walls[i] with {Status=Result.Preview};
        for(int i=0;i<r.Columns.Count;i++) if(heldOwners.Contains(r.Columns[i].Id)&&!IsPeriodicColumn(r.Columns[i].Id))
            r.Columns[i]=r.Columns[i] with {Status=Result.Preview};
        for(int i=0;i<r.Fences.Count;i++) if(heldOwners.Contains(r.Fences[i].Id))
            r.Fences[i]=r.Fences[i] with {Status=Result.Preview};
        for(int i=0;i<r.Equipment.Count;i++) if(heldOwners.Contains(r.Equipment[i].Id))
            r.Equipment[i]=r.Equipment[i] with {Status=Result.Preview,Catalog=null};
        for(int i=0;i<r.Openings.Count;i++)
        {
            var o=r.Openings[i];
            if(!heldOwners.Contains(o.Id)&&!heldOwners.Contains(o.HostId)&&(o.Peer==null||!heldOwners.Contains(o.Peer))) continue;
            heldOwners.Add(o.Id);
            r.Openings[i]=o with {Status=Result.Preview};
        }
        // The geometric held set still records each colliding periodic column.
        // We split owners after the clearance certificates have been computed,
        // keeping each exported owner in a same-status group.
        Body Gate(Body a)=>heldOwners.Contains(a.OwnerId)&&!IsPeriodicColumn(a.OwnerId)?a with {Status=Result.Preview}:a;
        for(int i=0;i<bodies.Count;i++) bodies[i]=Gate(bodies[i]);
        for(int i=0;i<voids.Count;i++)
        {
            var v=voids[i]; voids[i]=(Gate(v.Hole),v.Host,v.Peer,v.Kind);
        }
        for(int i=0;i<clashes.Count;i++) clashes[i]=(Gate(clashes[i].Left),Gate(clashes[i].Right));
        for(int i=0;i<intrusions.Count;i++) intrusions[i]=(Gate(intrusions[i].Hole),Gate(intrusions[i].Solid));
    }
}
