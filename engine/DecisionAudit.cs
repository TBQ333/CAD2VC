using System.Text.Json;

namespace Cad2Vc;

internal static partial class SemanticNet
{
    // Each row is a hypothesis about a source or its neighbourhood.
    // No anonymous neighbour is ever treated as the owner of the group.
    internal sealed record Assessment(string group,int label,double score,string basis);
    static Assessment[] EvaluateGroups(Result r)
    {
        var p=r.Source;
        var site=new Index<Seg>(p.Edges,e=>e.Box);
        var devices=p.DeviceOccurrences.ToLookup(e=>e.Path);
        var edges=p.Edges.ToLookup(e=>e.Id);
        return r.Groups.Where(g=>g.Status==Result.Red).Take(8192).Select(g=>{
            var ids=r.SourceKeys(g.Id);
            var shape=ids.SelectMany(id=>devices[id]).FirstOrDefault();
            if(shape!=null)
            {
                var c=ContextNet.Equipment(shape);
                return new Assessment(g.Id,c.Label,Math.Round(c.Score,4),"profile");
            }
            var strokes=ids.SelectMany(id=>edges[id]).Where(e=>e.Length>=300)
                .OrderByDescending(e=>e.Length).Take(3).ToArray();
            bool nearby=strokes.Length==0;
            if(nearby)strokes=site.Query(Box.Of(g.Focus,g.Focus).Grow(1500)).Take(768)
                .Where(e=>e.Length>=300&&e.Dist(g.Focus)<=1500)
                .OrderBy(e=>e.Dist(g.Focus)).Take(3).ToArray();
            var votes=strokes.Select(e=>ProbeAxis(p,site,e,"review").Prediction)
                .Where(c=>c.Score>0).ToArray();
            if(votes.Length==0)return new Assessment(g.Id,0,0,"empty");
            var top=votes.GroupBy(c=>c.Label).OrderByDescending(b=>b.Sum(c=>c.Score)).First();
            return new Assessment(g.Id,top.Key,Math.Round(top.Sum(c=>c.Score)/votes.Length,4),
                nearby?"nearby":"source");
        }).ToArray();
    }

    static void WriteAudit(Result r,string output,string sha,Survey survey,Assessment[] reviews)
    {
        var axes=r.Source.Axes;
        var path=Path.ChangeExtension(output,"audit.json");
        var data=new{sha,survey.Limited,reviews,
            pairs=survey.Votes.Select(v=>new{a=axes.World(v.Axis.A).XY,b=axes.World(v.Axis.B).XY,
                v.Axis.Width,v.Prior,v.Initial,v.Label,v.Score,v.Dense,v.Supports,v.Bars,v.Context,
                reason=v.Label!=v.Prior?"reclassify":v.Adjusted?"boost":v.Context.Score==0?"no_context":
                v.Context.Label!=v.Prior?"disagree":v.Supports<2?"weak_support":v.Bars>2?"bars":"retain"}),
            independent=survey.Independent.Select(t=>new{a=axes.World(t.Axis.A).XY,
                b=axes.World(t.Axis.B).XY,t.Prediction,t.Origin})};
        Program.Atomic(path,JsonSerializer.SerializeToUtf8Bytes(data));
    }
}
