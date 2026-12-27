using ACadSharp;
using ACadSharp.Entities;
using System.Text.RegularExpressions;

namespace Cad2Vc;

internal sealed partial class Decode
{
    // The reader can report a paper-space plot setting as an entity
    // failure. Keep the exception type, setting and operation tightly bound.
    internal static bool PlotSettingOnly(string? message,Exception? error) =>
        (message=="An error occurred while assigning a property using mapper"||
         message?.StartsWith("Could not read LAYOUT with handle: ",StringComparison.Ordinal)==true)&&
        error?.GetBaseException() is ArgumentOutOfRangeException e&&
        e.Message.StartsWith("The valid shade plot DPI values range from ",StringComparison.Ordinal);

    static readonly (string Name,int Code,double Mm)[] scales=
        [("mm",4,1),("cm",5,10),("m",6,1000),("in",1,25.4),("ft",2,304.8)];

    // Compare displayed architectural lengths with the independently
    // measured geometry. Never interpret free-standing labels as a scale.
    static string? DimensionHint(CadDocument doc)
    {
        var votes=new List<string>();
        foreach(var d in doc.Entities.OfType<DimensionAligned>().Take(512))
        {
            if(d.Block==null||!(d.Measurement>0))continue;
            foreach(var text in d.Block.Entities.Take(64).Select(e=>e switch
                { MText m=>m.Value, TextEntity t=>t.Value, _=>null }))
            {
                if(text==null||text.Length>128)continue;
                var m=Regex.Match(text,@"^(?:\\A[012];)?([0-9]{1,5})'\s*-?\s*([0-9]{1,2})""$");
                if(!m.Success||int.Parse(m.Groups[2].Value)>=12)continue;
                var mm=(12*int.Parse(m.Groups[1].Value)+int.Parse(m.Groups[2].Value))*25.4;
                if(mm<250)continue;
                var hit=scales.FirstOrDefault(s=>Math.Abs(d.Measurement*s.Mm-mm)<=Math.Max(13,.005*mm));
                votes.Add(hit.Name??"?");
                break;
            }
        }
        return Consensus(votes);
    }

    internal static string? Consensus(List<string> votes)
    {
        return votes.Count<3?null:votes.GroupBy(v=>v).FirstOrDefault(g=>g.Key!="?"&&g.Count()>=.8*votes.Count)?.Key;
    }

    static string? SweepHint(CadDocument doc)
    {
        int remaining=50000;
        IEnumerable<double> Radii(IEnumerable<Entity> entities,int depth,double scale)
        {
            foreach(var e in entities)
            {
                if(--remaining<0)yield break;
                if(Hidden(e))continue;
                if(e is Arc a&&Flat(a.Normal)&&Math.Abs(a.Center.Z)<Eps&&
                   Math.Abs((a.EndAngle-a.StartAngle+Math.Tau)%Math.Tau-Math.PI/2)<.03)
                    yield return scale*a.Radius;
                if(e is Insert i&&depth<12&&!Unresolved(i)&&Flat(i.Normal)&&Math.Abs(i.InsertPoint.Z)<Eps&&
                    Math.Abs(Math.Abs(i.XScale)-Math.Abs(i.YScale))<Eps)
                    foreach(double r in Radii(i.Block!.Entities,depth+1,scale*Math.Abs(i.XScale)))yield return r;
            }
        }
        var radii=Radii(doc.Entities,0,1).Take(2048).ToArray();
        var lengths=doc.Entities.OfType<Line>().Take(4096).Select(l=>
            Math.Sqrt(Math.Pow(l.EndPoint.X-l.StartPoint.X,2)+Math.Pow(l.EndPoint.Y-l.StartPoint.Y,2)))
            .Where(l=>l>0).Order().ToArray();
        var hits=scales.Where(s=>(lengths.Length<10||lengths[lengths.Length*9/10]*s.Mm is >=500 and <=30000)
            &&radii.Count(r=>r*s.Mm is >=600 and <=1500)>=Math.Max(3,.15*radii.Length)).ToArray();
        return hits.Length==1?hits[0].Name:null;
    }

    static readonly Regex NonWall=new(
        @"(?:^|[^A-Z])(?:BOOTHS?|EXHIBITORS?|AISLES?|KEEP[^A-Z]*CLEAR|NO[^A-Z]*BUILD|SYMBOLS?|COLUMNS?|DIMENSIONS?|DIMS?|NOTES?|HEADER|FOOTER|STEM-WALL|OPENINGS?|AXES|EQUIPMENT|WINDOWS?|CASEWORK|CABINETS?|A-CASE|FOOTPRINTS?|AREAS?)(?:LAYER)?(?:$|[^A-Z])|展位|通道线|禁放",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static readonly Regex OpeningLayer=new(@"(?:^|[^A-Z])(?:OPENINGS?|DOORS?)(?:$|[^A-Z])|门洞",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static readonly Regex OverlayPlan=new(
        @"(?:^|[^A-Z])(?:BOOTHS?|EXHIBITORS?|KEEP[^A-Z]*CLEAR|OPENINGS?|A-HEADER)(?:LAYER)?(?:$|[^A-Z])|展位",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    bool separateOverlays;
    readonly Dictionary<string,bool> layerRoles=new();
    bool ExcludeWall(Entity entity,bool inherited)
    {
        if(!separateOverlays)return false;
        var name=entity.Layer?.Name??"0";
        if(name=="0")return inherited;
        if(!layerRoles.TryGetValue(name,out var exclude))layerRoles[name]=exclude=NonWall.IsMatch(name);
        return exclude;
    }
}
