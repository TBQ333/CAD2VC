namespace Cad2Vc;

internal static partial class SemanticNet
{
    // Keep evidence close to the axis and at BOTH junctions. Never let
    // traversal order or the first dense corner consume the whole tile.
    internal static Seg[] Tile(Seg axis,Seg[] ink,int count)
    {
        if(ink.Length<=count)return ink;
        double half=axis.Length*.5;
        var u=axis.U;
        return ink.Select(e=>{
            var p=e.Mid-axis.Mid;
            int bin=(int)Math.Clamp(Math.Floor((p.Dot(u)/half+1)*3),0,5);
            double distance=Math.Abs(p.Cross(u))+Math.Max(0,Math.Abs(p.Dot(u))-half);
            return (e,bin,distance);
        }).GroupBy(q=>q.bin).SelectMany(g=>g.OrderBy(q=>q.distance)
            .ThenByDescending(q=>q.e.Length).ThenBy(q=>q.e.Mid.X).ThenBy(q=>q.e.Mid.Y)
            .Take(count).Select((q,i)=>(q,i)))
            .OrderBy(t=>t.i).ThenBy(t=>t.q.distance).ThenBy(t=>t.q.bin)
            .Take(count).Select(t=>t.q.e).ToArray();
    }

    internal static ContextNet.Result Multi(Seg axis,Seg[] local,bool dashed)
    {
        var near=AdaptiveNet.Classify(axis,Tile(axis,local,18),dashed);
        if(local.Length<=18)return near;
        var wide=AdaptiveNet.Classify(axis,Tile(axis,local,42),dashed);
        if(near.Label!=wide.Label)return near with {Score=near.Score*.65};
        return near with {Score=(near.Score+wide.Score)*.5};
    }

    internal static Vote Decide(Seg span,int label,double score,int supports,int bars,
        ContextNet.Result context,bool dense)
    {
        var prior=new Vote(span,label,score,supports,bars,context,false,label,score,dense);
        if(context.Score<=0)return prior;
        int next=context.Label<2?context.Label:2;
        if(next==label)
        {
            if(label==2||context.Score<(label==0?.94:.91)||score>=context.Score||
                supports<2||bars>2)return prior;
            double fused=.25*score+.75*context.Score;
            // Compressed windows may suggest a review, never unlock a solid.
            if(dense&&fused>=(label==0?.96:.90))return prior;
            return prior with { Score=fused, Adjusted=true };
        }
        // A conflict can withhold weak structural evidence. Upward changes
        // require separate geometric reconstruction, never a label alone.
        if(label<2&&score<.96&&context.Score>=.965&&supports<2&&
            (context.Label==2||next==1&&bars>=3))
            return prior with { Label=next,Score=context.Score,Adjusted=true };
        return prior;
    }

    internal sealed record Probe(Seg Axis,ContextNet.Result Prediction,string Origin);
    // Independent of pairing and the spatial solver. Widths are hypotheses
    // for inference only, never coordinates for constructing a VC object.
    internal static Probe ProbeAxis(Plan p,Index<Seg> site,Seg e,string origin)
    {
        var ink=site.Query(e.Box.Grow(800)).Take(769).ToArray();
        if(ink.Length>768)ink=site.Query(e.Box.Grow(180)).Take(769).ToArray();
        if(ink.Length>768)return new(e,default,"saturated");
        bool dashed=p.Dashed.Contains(e.Id);
        var first=Multi(e with {Width=100},ink,dashed);
        var second=Multi(e with {Width=200},ink,dashed);
        var result=first with {Score=first.Label==second.Label?
            Math.Min(first.Score,second.Score):first.Score*.5};
        return new(e,result,origin);
    }

    internal static List<Probe> Propose(Plan p,Index<Seg> site)
    {
        var seeds=p.Edges.Where(e=>e.Length>=450&&e.Width==0)
            .GroupBy(e=>(Math.Floor(e.Mid.X/4000),Math.Floor(e.Mid.Y/4000)))
            .SelectMany(g=>g.OrderByDescending(e=>p.Dashed.Contains(e.Id)).ThenByDescending(e=>e.Length)
                .Take(6).Select((e,i)=>(e,i)))
            .OrderBy(t=>t.i).ThenByDescending(t=>t.e.Length).Take(4096);
        return seeds.Select(t=>ProbeAxis(p,site,t.e,"single")).ToList();
    }
}
