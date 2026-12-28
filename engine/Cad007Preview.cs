namespace Cad2Vc;

internal sealed partial class Assembly3d
{
    // Per-owner attestations for a complete assessed plan, never a survey
    // certificate or a VERIFIED upgrade. StructuralPlanClear is for all
    // placement paths; PreviewPlanClear further requires affirmative evidence.
    void CertifyPreviews()
    {
        var clear=r.PreviewPlanClear;
        var structural=r.StructuralPlanClear;
        clear.Clear();
        structural.Clear();
        if(partial || r.Source.HasFatalLoss || r.Issues.Any(i=>i.Severity=="RED"&&i.GroupId==null)) return;
        var red=r.Issues.Where(i=>i.Severity=="RED").Select(i=>i.GroupId).ToHashSet();
        var groups=r.Groups.Where(g=>(g.Status is "VERIFIED" or Result.Preview) && !red.Contains(g.Id))
            .ToDictionary(g=>g.Id);
        var owners=r.Walls.Select(w=>(w.Id,w.GroupId,w.Status)).Concat(r.Columns.Select(c=>(c.Id,c.GroupId,c.Status)))
            .Concat(r.Fences.Select(f=>(f.Id,f.GroupId,f.Status))).ToArray();
        var blocked=new HashSet<string>(heldOwners);
        var bodiesSeen=new HashSet<string>();
        var obstacles=new Index<SolidRegion>(r.Source.Obstructions,s=>s.Bounds);
        var fences=r.Fences.ToDictionary(f=>f.Id);
        var columnIds=r.Columns.Select(c=>c.Id).ToHashSet(StringComparer.Ordinal);
        bool OwnMaterial(Body body,SolidRegion region)
        {
            if(r.PaintOwner(region) is not {} owner)
                return body.Role=="wall_body"&&body.Polygon is {} p&&r.FlushProfile(region,p);
            if(body.OwnerId==owner)return true;
            // The exact column footprint may abut a wall without cutting it.
            // Do not extend this contact allowance to unknown solids.
            return body.Role=="wall_body"&&body.Polygon is {} wall&&
                !Assembly3dGeometry.Intersects(wall,region.Polygon);
        }
        foreach(var body in bodies)
        {
            bodiesSeen.Add(body.OwnerId);
            if(obstacles.Query(body.Bounds.Grow(Assembly3dGeometry.Tol)).Any(s=>
                !OwnMaterial(body,s)&&(!columnIds.Contains(body.OwnerId)||ColumnTouchesObstruction(body,s.Polygon))&&
                (!fences.TryGetValue(body.OwnerId,out var f)||!r.Source.OwnPost(s,f.Edge))))
            {
                // Conservative even for concave fills, intentionally counting
                // exact boundary contact against unknown physical material.
                blocked.Add(body.OwnerId);
            }
        }
        foreach(var (a,b) in clashes) {blocked.Add(a.OwnerId);blocked.Add(b.OwnerId);}
        foreach(var (hole,solid) in intrusions) {blocked.Add(hole.OwnerId);blocked.Add(solid.OwnerId);}
        foreach(var (id,gid,status) in owners)
            if(!bodiesSeen.Contains(id)||!groups.ContainsKey(gid)||status is not ("VERIFIED" or Result.Preview))
                blocked.Add(id);

        // One unresolved aperture holds both hosts. A shared opening/trimmed
        // body can depend on another owner; propagate failures without loops.
        var voidIndex=voids.ToDictionary(v=>v.Hole.OwnerId,v=>v.Hole);
        foreach(var o in r.Openings)
        {
            fences.TryGetValue(o.HostId,out var host);
            fences.TryGetValue(o.Peer??"",out var peer);
            if(o.Status is not ("VERIFIED" or Result.Preview)||o.Peer==null||o.HostId==o.Peer||
               o.Sources.Distinct().Take(2).Count()!=2||
               !voidIndex.TryGetValue(o.Id,out var hole)||
               obstacles.Query(hole.Bounds).Any(s=>(host==null||!r.Source.OwnPost(s,host.Edge))&&
                   (peer==null||!r.Source.OwnPost(s,peer.Edge))))
                blocked.Add(o.Id);
            structureDependencies.Add((o.HostId,o.Id));
            structureDependencies.Add((o.Id,o.HostId));
            if(o.Peer!=null)
            {
                structureDependencies.Add((o.Peer,o.Id));
                structureDependencies.Add((o.Id,o.Peer));
            }
        }
        // A bridge used by face search is not physical. A rejected gate or
        // unclaimable shared panel withholds the ring through every path.
        foreach(var f in r.Fences)
            if(r.IncompleteFenceRings.Contains(f.GroupId)) blocked.Add(f.Id);

        // An incomplete fence would appear to protect a cell it no longer encloses.
        var rings=r.Fences.GroupBy(f=>f.GroupId).Select(g=>g.ToArray()).ToArray();
        foreach(var ring in rings)
        foreach(var f in ring.Skip(1))
        {
            structureDependencies.Add((ring[0].Id,f.Id));
            structureDependencies.Add((f.Id,ring[0].Id));
        }
        var edges=structureDependencies.ToLookup(e=>e.Support,e=>e.Dependent);
        var queue=new Queue<string>(blocked);
        while(queue.TryDequeue(out var id))
            foreach(var dependent in edges[id]) if(blocked.Add(dependent)) queue.Enqueue(dependent);

        foreach(var (id,_,_) in owners)
            if(!blocked.Contains(id)) structural.Add(id);
        foreach(var w in r.Walls)
            if(structural.Contains(w.Id)&&groups.TryGetValue(w.GroupId,out var g)&&
                !g.Evidence.Contains("offset_outline")&&!g.Evidence.Contains("isolated_return")&&
                ((w.SourceKind is "medial_axis_double" or "hatch_solid" or "wide_polyline")&&g.Kind=="wall_partition"&&
                 g.Evidence.Contains("measured_common_support")&&g.Evidence.Contains("height_unconfirmed")||
                 w.SourceKind=="single_supported"&&g.Kind=="wall_partition"&&g.Evidence.Contains("assumed_width_and_height")||
                 w.SourceKind=="backed_section"&&g.Kind=="wall_partition"&&g.Evidence.Contains("internal_guide")||
                 w.SourceKind=="symmetric_section"&&g.Kind=="wall_partition"&&g.Evidence.Contains("perpendicular_return")||
                 w.SourceKind=="single_line_room"&&g.Kind=="wall_loop"&&g.Evidence.Contains("explicit_room_label")))
                clear.Add(w.Id);
        foreach(var c in r.Columns)
            if(structural.Contains(c.Id)&&groups.TryGetValue(c.GroupId,out var g)&&g.Kind=="column_grid"&&
               (g.Evidence.Contains("non_collinear_lattice")&&g.Evidence.Contains("occupied_corners")&&
                g.Evidence.Contains("rack_spacing_veto")||c.Status=="VERIFIED"&&g.Evidence.Contains("frame_symbol")&&
                g.Evidence.Contains("measured_abutment")||c.Status=="VERIFIED"&&
                (g.Evidence.Contains("opposed_wall_ends")||g.Evidence.Contains("aligned_wall_terminal"))&&
                g.Evidence.Contains("coincident_sections")||c.Status=="VERIFIED"&&
                g.Evidence.Contains("paired_reveal_posts")&&g.Evidence.Contains("repeated_enclosure")))clear.Add(c.Id);
        foreach(var f in r.Fences)
            if(structural.Contains(f.Id)&&groups.TryGetValue(f.GroupId,out var g)&&g.Kind=="fence_ring"&&
               g.Evidence.Contains("supported_boundary")&&g.Evidence.Contains("outside_dense_leaf_or_cluster")&&
               g.Evidence.Any(v=>v is "safety_anchor" or "swing_gap" or "post_support" or "modular_perimeter" or "safety_perimeter")) clear.Add(f.Id);
        // The user's expressly approved subset also has to be geometrically
        // self-contained, even if every physical part is individually clear.
        queue=new Queue<string>(owners.Select(e=>e.Id).Where(id=>!clear.Contains(id)));
        var previewBlocked=new HashSet<string>(queue);
        while(queue.TryDequeue(out var id))
            foreach(var dependent in edges[id]) if(previewBlocked.Add(dependent)) queue.Enqueue(dependent);
        clear.ExceptWith(previewBlocked);
    }
}
