namespace Cad2Vc;

// Label anchors are points, not leader associations. Resolve only exact,
// repeated symbols with mutually unique, consistent local registrations.
internal sealed partial class Plan
{
    internal readonly Dictionary<string,string> RegisteredRoles=new(StringComparer.Ordinal);

    internal static string Caption(string value)
    {
        string s=value.Trim();
        if(s.Length>256)return "";
        if(s.StartsWith(@"{\F",StringComparison.Ordinal)&&s.EndsWith('}')&&s.IndexOf(';')>2)
            s=s[(s.IndexOf(';')+1)..^1].Trim();
        return s switch
        {
            "料车" or "物料车" or "齐套料车" or "人工料车" or "手推车" or "CART" or
            "MATERIAL CART" or "KIT CART" or "TROLLEY"=>"cart",
            "工作台" or "工位台" or "WORKBENCH" or "WORKSTATION"=>"workstation",
            "料架" or "货架" or "STORAGE RACK" or "SHELVING"=>"rack",
            _=>""
        };
    }

    internal IEnumerable<EquipmentOccurrence[]> RegisteredRectangles(IEnumerable<EquipmentOccurrence> free)
    {
        RegisteredRoles.Clear();
        if(!Labels.Any(t=>t.Caption!=""))yield break;
        var labels=new Index<Label>(Labels,t=>new(t.At,t.At));
        var matches=new List<(EquipmentOccurrence Part,string Kind,V Offset,string Anchor)>();
        var taken=new Dictionary<string,int>();
        int budget=200000;
        foreach(var o in free)
        {
            if(--budget<0)yield break;
            if(!o.Exact||o.Profile.Length!=4||o.Definition==0||ObjectEvidence.Role(o)!=""||
                ReviewModel.Hint(o.Name)!="")continue;
            var axis=V.Polar(o.Angle*Math.PI/180);
            var box=Box.Around(Assembly3dGeometry.BoxPoly(o.Center,axis,o.Size.X,o.Size.Y));
            Label? unique=null;
            V offset=default;
            bool conflict=false;
            foreach(var caption in labels.Query(box))
            {
                if(--budget<0)yield break;
                var delta=caption.At-o.Center;
                var q=new V(delta.Dot(axis),delta.Dot(axis.Left)*(o.Mirrored?-1:1));
                if(Math.Abs(q.X)>o.Size.X*.5||Math.Abs(q.Y)>o.Size.Y*.5)continue;
                if(caption.Caption!="")taken[caption.Id]=taken.GetValueOrDefault(caption.Id)+1;
                if(unique!=null||caption.Caption==""||caption.Mark||caption.Safety||caption.Room||
                    caption.Transport||caption.Opening!=null||Math.Abs(q.X)>.45*o.Size.X||
                    Math.Abs(q.Y)>.45*o.Size.Y)conflict=true;
                unique=caption;
                offset=q;
            }
            if(conflict||unique==null)continue;
            var part=o with {Name=RoleToken(unique.Caption)};
            if(ReviewModel.Plausible(part))matches.Add((part,unique.Caption,offset,unique.Id));
        }
        foreach(var g in matches.GroupBy(x=>(x.Part.Definition,x.Part.Mirrored,Key:ReviewModel.Key(x.Part))))
        {
            var f=g.First();
            if(g.Count()<2||g.Any(x=>taken[x.Anchor]!=1||x.Kind!=f.Kind||x.Offset.Distance(f.Offset)>1)||
                !g.Any(x=>x.Part.Center.Distance(f.Part.Center)>Math.Min(f.Part.Size.X,f.Part.Size.Y)))continue;
            foreach(var x in g)RegisteredRoles[x.Part.Path]=x.Kind;
            yield return g.Select(x=>x.Part).ToArray();
        }
        static string RoleToken(string kind)=>kind switch
        {
            "cart"=>"MATERIAL CART","rack"=>"STORAGE RACK","workstation"=>"WORKBENCH",
            _=>throw new InvalidOperationException()
        };
    }
}
