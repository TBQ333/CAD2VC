namespace Cad2Vc;

internal sealed partial class Result
{
    // Keep the spatial issue and the original RED_UNRESOLVED group. Empty
    // groups cannot authorize a placement. Only classify their diagnostic
    // severity after all physical holds and dependency checks are final.
    public void ClassifyFindings()
    {
        if(!Source.Review||Source.HasFatalLoss||StructuralPlanClear.Count==0||
           Issues.Any(i=>i.Severity=="RED"&&i.GroupId==null))return;
        var rejected=Groups.Where(g=>g.MemberCount==0&&g.Status==Red).Select(g=>g.Id).ToHashSet();
        for(int i=0;i<Issues.Count;i++)
        {
            var problem=Issues[i];
            if(problem is not {Severity:"RED",GroupId:{} group,Detail:{} reason,Code:"AMBIGUOUS_GEOMETRY"}||
               !rejected.Contains(group))continue;
            string? level=reason switch
            {
                "UNLABELED_CLOSED_FACE" or "AMBIGUOUS_ISLAND_EDGE" or "AMBIGUOUS_MULTI_RAIL"=>"INFO",
                "LOCAL_DENSITY_CAP" or "LOCAL_UNSUPPORTED_INSERT"=>"YELLOW",
                _ when reason.StartsWith("EQUIPMENT_UNRESOLVED:",StringComparison.Ordinal)&&
                    !reason.Contains("OBSTRUCTION")=>"INFO",
                _=>null
            };
            if(level==null)continue;
            Issues[i]=problem with {Severity=level};
            Source.Info(level=="INFO"?"DIAGNOSTIC_ONLY":"LOCAL_REVIEW_ONLY");
        }
    }

    public IEnumerable<(string key,V focus)> SliceTargets()
    {
        var active=Groups.Where(g=>g.MemberCount>0&&g.Status==Preview);
        var dividers=active.Where(g=>g.Evidence.Contains("open_station_divider"));
        var equipment=ReviewFamilies.Select(f=>(f.Group,f.Sample.Center));
        var urgent=Issues.Where(i=>i.Severity=="RED").Select(i=>(i.Id,i.Position));
        var other=active.Where(g=>g.Kind!="equipment_family").Select(g=>(g.Id,g.Focus));
        // Put actionable review choices first. Preserve some capacity for
        // blockers and a representative cutout per diagnostic class.
        return urgent.Take(5).Concat(dividers.Take(10).Select(g=>(g.Id,g.Focus)))
            .Concat(equipment.Take(40)).Concat(other.Take(18)).Concat(urgent)
            .Concat(equipment).Concat(other)
            .Concat(Issues.GroupBy(i=>i.Detail).Select(g=>(g.First().Id,g.First().Position)))
            .Concat(Groups.Select(g=>(g.Id,g.Focus))).Concat(Issues.Select(i=>(i.Id,i.Position)))
            .DistinctBy(t=>t.Item1).Take(64);
    }
}
