namespace Cad2Vc;

internal sealed partial class Result
{
    readonly Dictionary<string,(HashSet<string> ids,string cause)> inputs=[];
    internal void Track(string group,IEnumerable<string> sources,string cause)
    {
        if(!Source.Review)return;
        if(!inputs.TryGetValue(group,out var entry))inputs[group]=entry=([],cause);
        entry.ids.UnionWith(sources);
    }

    // Exact occurrence references only. Shared support is not proof that
    // an entire loop was reconstructed. These links never authorize geometry.
    internal IEnumerable<string> SourceKeys(string group)=>inputs.TryGetValue(group,out var row)?row.ids:[];
    internal bool Highlight(string? group,string id)=>group!=null&&inputs.TryGetValue(group,out var a)&&a.ids.Contains(id);

    internal IEnumerable<object> CandidateReview()
    {
        var bySource=new Dictionary<string,List<string>>();
        void Add(string source,string owner)
        {
            if(!bySource.TryGetValue(source,out var ids))bySource[source]=ids=[];
            if(ids.Count<64)ids.Add(owner);
        }
        foreach(var w in Walls.Where(w=>w.Status!=Red))
            foreach(string s in w.Sources)Add(s,w.Id);
        foreach(var f in Fences.Where(f=>f.Status!=Red))
            foreach(string s in f.Survey?.Sources??[f.Edge.Id])Add(s,f.Id);
        foreach(var e in Equipment.Where(e=>e.Status!=Red))Add(e.SourceId,e.Id);
        foreach(var g in Groups.Where(g=>g.Status==Red))
        {
            var (ids,cause)=inputs.GetValueOrDefault(g.Id,([],g.Evidence.FirstOrDefault()??"unknown"));
            var links=new SortedSet<string>(StringComparer.Ordinal);
            int matched=0;
            foreach(string id in ids)
                if(bySource.TryGetValue(id,out var owners))
                {
                    matched++;
                    foreach(string key in owners)if(links.Count<1024)links.Add(key);
                }
            if(EnclosedWalls.TryGetValue(g.Id,out var column)&&StructuralPlanClear.Contains(column))
            {
                links.Add(column);
                cause="column_occupies";
            }
            yield return new {groupId=g.Id,cause,positionMm=Source.Axes.World(g.Focus).XY,
                sources=ids.Count,matched,owners=links};
        }
    }
}
