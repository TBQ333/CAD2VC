using System.Globalization;

namespace Cad2Vc;

// Drawing-wide fallback dimensions in millimetres. Preserve explicit CAD
// values. A non-default profile must go through the same volume/void tests.
internal sealed record Dimensions(int Wall=3000,int Column=3000,int Fence=2000,int Door=2100,
    int Proxy=1600,int SingleWidth=200)
{
    public static Dimensions Parse(string? text)
    {
        if(text==null)return new();
        var fields=text.Split(',');
        if(fields.Length!=6||fields.Any(s=>s.Length is 0 or >5))throw new ArgumentException();
        int[] v=fields.Select(s=>int.Parse(s,NumberStyles.None,CultureInfo.InvariantCulture)).ToArray();
        if(v[0] is <1000 or >60000||v[1] is <300 or >60000||v[2] is <400 or >12000||
            v[3]<500||v[3]>v[0]||v[4] is <50 or >30000||v[5] is <50 or >1200)
            throw new ArgumentOutOfRangeException();
        return new(v[0],v[1],v[2],v[3],v[4],v[5]);
    }

    public object Json()=>new {wall=Wall,column=Column,fence=Fence,door=Door,proxy=Proxy,singleWidth=SingleWidth};
}

internal sealed partial class Plan
{
    public Dimensions Dimensions=new();
    public bool Review;
}
