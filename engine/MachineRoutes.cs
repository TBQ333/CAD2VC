namespace Cad2Vc;

internal sealed partial class ReviewModel
{
    // Preserve the independent transforms of complete submachines. A
    // shared base, overlapping parts or uncovered parent geometry veto it.
    internal static bool Separate(IReadOnlyList<EquipmentOccurrence> parts,IReadOnlyList<Seg> lines)
    {
        if(parts.Count is <2 or >24||lines.Count>5000||
           parts.Any(o=>!Plausible(o)||o.Profile.Length<24||
               Hint(o.Name) is "" or "track" or "excluded"))return false;
        if(lines.Any(s=>!parts.Any(o=>s.Id.StartsWith(o.Path+"/",StringComparison.Ordinal))))return false;
        var boxes=parts.Select(o=>Assembly3dGeometry.BoxPoly(o.Center,V.Polar(o.Angle*Math.PI/180),o.Size.X,o.Size.Y)).ToList();
        for(int i=0;i<boxes.Count;i++)
            for(int j=0;j<i;j++)if(Assembly3dGeometry.Intersects(boxes[i],boxes[j]))return false;
        return true;
    }

    // Different anonymous block definitions may represent the same unit.
    // Independent variants retain separate signatures and confirmations.
    internal static bool Related(EquipmentOccurrence a,EquipmentOccurrence b)
    {
        if(a.Mirrored!=b.Mirrored||a.Size.Distance(b.Size)>Math.Min(a.Size.X,a.Size.Y)*.015||
           a.Profile.Length<80||b.Profile.Length<80||Hint(a.Name)!=Hint(b.Name))return false;
        var x=Mask(a.Profile,a.Size);var y=Mask(b.Profile,b.Size);
        if(Math.Min(x.Length,y.Length)<80)return false;
        var ax=Field(x);var by=Field(y);
        return Math.Min(x.Average(i=>(double)by[i]),y.Average(i=>(double)ax[i]))>=90;
    }
    internal static bool NamedModule(EquipmentOccurrence o)
    {
        if(!o.Exact||Hint(o.Name)!="conveyor"||o.Profile.Length<6)return false;
        double l=Math.Max(o.Size.X,o.Size.Y),w=Math.Min(o.Size.X,o.Size.Y);
        if(w<300||l<500||l>30000||l<w*1.3||l>w*35)return false;
        bool x=o.Size.X>=o.Size.Y;
        var rails=o.Profile.Where(s=>x?Math.Abs(s.D.Y)<1&&Math.Abs(s.D.X)>=l*.93:
            Math.Abs(s.D.X)<1&&Math.Abs(s.D.Y)>=l*.93).Select(s=>x?s.Mid.Y:s.Mid.X).ToArray();
        return rails.Length>=2&&rails.Max()-rails.Min()>.72*w&&
            o.Profile.Count(s=>x?Math.Abs(s.D.X)<1&&Math.Abs(s.D.Y)>.7*w:
                Math.Abs(s.D.Y)<1&&Math.Abs(s.D.X)>.7*w)>=4;
    }
}

internal sealed partial class Plan
{
    public sealed record Port(V Point,int Kind);
    public readonly List<Port> ProcessPorts=[];
}

internal sealed partial class Result
{
    internal sealed record Flow(string Owner,string Run,int Segments,double? Direction,string Evidence);
    internal readonly Dictionary<string,Flow> Flows=new();
    internal void LinkMachines()
    {
        var hints=ReviewFamilies.ToDictionary(f=>f.Group,f=>f.Prediction.Kind);
        var ports=new Index<Plan.Port>(Source.ProcessPorts,p=>Box.Of(p.Point,p.Point));
        var rows=Equipment.Where(e=>hints.ContainsKey(e.GroupId)).ToArray();
        var belts=rows.Where(e=>hints[e.GroupId] is "conveyor" or "rail_frame"&&
            Math.Max(e.Width,e.Depth)>=1.3*Math.Min(e.Width,e.Depth)).ToArray();
        static V Unit(EquipmentPlacement e)=>V.Polar((e.Yaw+(e.Depth>e.Width?90:0))*Math.PI/180);
        static double L(EquipmentPlacement e)=>Math.Max(e.Width,e.Depth);
        static double W(EquipmentPlacement e)=>Math.Min(e.Width,e.Depth);
        static V End(EquipmentPlacement e,int sign)=>e.Center+Unit(e)*(sign*L(e)/2);
        var tips=belts.SelectMany(e=>new[]{-1,1}.Select(sign=>(e,sign,p:End(e,sign)))).ToArray();
        var ix=new Index<int>(Enumerable.Range(0,tips.Length),i=>Box.Of(tips[i].p,tips[i].p));
        var match=new Dictionary<int,int>();
        int budget=150000;
        foreach(int i in Enumerable.Range(0,tips.Length))
        {
            var a=tips[i];
            int found=-1;
            foreach(int j in ix.Query(Box.Of(a.p,a.p).Grow(100)))
            {
                if(--budget<0){Source.Info("TRANSFER_GRAPH_LIMIT");return;}
                var b=tips[j];
                if(i==j||a.e==b.e||Math.Abs(W(a.e)-W(b.e))>.08*W(a.e))continue;
                V u=Unit(a.e)*a.sign,v=Unit(b.e)*b.sign,d=b.p-a.p;
                if(u.Dot(v)>-.9999||Math.Abs(u.Cross(d))>Math.Min(15,.03*W(a.e))||
                    d.Dot(u)<-.01||d.Dot(u)>Math.Min(100,.10*W(a.e)))continue;
                if(found>=0){found=-1;break;}
                found=j;
            }
            if(found>=0)match[i]=found;
        }
        var seen=new HashSet<int>();int run=0;
        var linked=new HashSet<string>();
        for(int i=0;i<belts.Length;i++)
        {
            if(!seen.Add(i))continue;
            var chain=new List<int>{i};
            for(int t=0;t<chain.Count;t++)
            foreach(int k in new[]{2*chain[t],2*chain[t]+1})
                if(match.TryGetValue(k,out int j)&&match.GetValueOrDefault(j,-1)==k&&seen.Add(j/2))chain.Add(j/2);
            bool named=chain.Any(j=>hints[belts[j].GroupId]=="conveyor");
            if(chain.Count<2&&!named)continue;
            var axis=Unit(belts[i]);
            var signs=new HashSet<int>();
            foreach(int j in chain)
            foreach(int side in new[]{-1,1})
            {
                var e=belts[j];var p=End(e,side);
                double reach=Math.Min(W(e)*.4,L(e)*.18);
                foreach(var port in ports.Query(Box.Of(p,p).Grow(reach)))
                {
                    if(--budget<0){Source.Info("TRANSFER_PORT_LIMIT");return;}
                    if(port.Kind!=0&&port.Point.Distance(p)<=reach)
                        signs.Add(port.Kind*side*Math.Sign(axis.Dot(Unit(e))));
                }
            }
            string id="T"+(++run);
            foreach(int j in chain)
            {
                var e=belts[j];linked.Add(e.Id);
                V direction=Unit(e);
                if(signs.Count==1&&Math.Sign(direction.Dot(axis))!=signs.First())direction=direction*(-1);
                Flows[e.Id]=new(e.Id,id,chain.Count,signs.Count==1?Source.Axes.Yaw(direction.Angle*180/Math.PI):null,
                    signs.Count switch {0=>"axis_only",1=>"ports",_=>"conflicting_ports"});
            }
            Source.Info("TRANSPORT_MODULES",chain.Count);
        }
        // Nearby conveyor endpoints or a labeled operating side supply
        // suggestions only. Do not assume a machine's +X is its front.
        var linkedTips=tips.Where(t=>linked.Contains(t.e.Id)).ToArray();
        var access=new Index<int>(Enumerable.Range(0,linkedTips.Length),i=>Box.Of(linkedTips[i].p,linkedTips[i].p));
        foreach(var e in rows.Where(e=>!linked.Contains(e.Id)&&hints[e.GroupId] is not ("rail_frame" or "conveyor")))
        {
            var u=Unit(e);
            var manual=new HashSet<int>();var adjacent=new HashSet<int>();
            var region=Box.Of(e.Center,e.Center).Grow(L(e)+500);
            int Side(V p)
            {
                V d=p-e.Center;
                double a=d.Dot(u),b=d.Dot(u.Left);
                if(Math.Abs(Math.Abs(a)-L(e)/2)<=Math.Min(500,L(e)*.3)&&Math.Abs(b)<W(e)*.4)return a>0?0:2;
                if(Math.Abs(Math.Abs(b)-W(e)/2)<=Math.Min(500,W(e)*.3)&&Math.Abs(a)<L(e)*.4)return b>0?1:3;
                return -1;
            }
            foreach(var t in ports.Query(region))
            {
                if(--budget<0)return;
                int s=Side(t.Point);if(s>=0&&t.Kind==0)manual.Add(s);
            }
            foreach(int j in access.Query(region))
            {
                if(--budget<0)return;
                var t=linkedTips[j];int s=Side(t.p);
                if(s>=0&&V.Polar(u.Angle+s*Math.PI/2).Dot(Unit(t.e)*t.sign)<-.98)adjacent.Add(s);
            }
            var sides=manual.Count>0?manual:adjacent;
            if(sides.Count==1)Flows[e.Id]=new(e.Id,"",0,Source.Axes.Yaw(u.Angle*180/Math.PI+90*sides.First()),
                manual.Count>0?"operator":"interface");
        }
    }
}
