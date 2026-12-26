namespace Cad2Vc;

internal sealed partial class ReviewModel
{
    internal sealed record Vote(string Kind,string Basis,int Neighbors=0,double Support=0);
    // Text is a constraint, never a placement authorization. Distinguish
    // accessories and nested parts before looking for technology names.
    public static string Hint(string name)
    {
        if(Contains(name,"WALKWAY","WALK WAY","AISLE","FOOTPATH","通道","走道","人行","消防","FIRE HOSE",
            "DORLIB","WIN2D","PERSON","OPERATOR","MANIKIN","HUMAN","STAFF","人体","工人","人员","人形",
            "DOOR","WINDOW","COLUMN","FENCE","ANNOTATION","DIMENSION","图框","标注","柱子","门洞","卷帘门","围栏",
            "线槽","风口","上封盖","CABLE TRAY","SWEEP AREA","ENVELOPE ONLY"))return "excluded";
        if(Contains(name,"控制柜","电柜","CABINET","CONTROL BOX"))return "accessory";
        if(Contains(name,"导轨","地轨","LINEAR TRACK","ROBOT TRACK"))return "track";
        if(Contains(name,"物料车","料车","TROLLEY","MATERIAL CART"))return "cart";
        if(Contains(name,"AGV","AMR","移动机器人"))return "agv";
        if(Contains(name,"输送","辊道","CONVEYOR","ROLLER BED"))return "conveyor";
        if(Contains(name,"料架","货架","STORAGE RACK","SHELVING"))return "rack";
        if(Contains(name,"托盘","料箱","PALLET","CRATE","CONTAINER"))return "container";
        if(Contains(name,"工作台","工位台","WORKBENCH","WORKSTATION"))return "workstation";
        if(Contains(name,"转盘","回转台","变位机","POSITIONER","TURNTABLE"))return "positioner";
        if(Contains(name,"机器人","机械臂","ROBOT"))return "robot";
        if(Contains(name,"机床","加工中心","CNC","MILLING MACHINE","LATHE"))return "machine";
        return "";
    }
    static bool SimpleProxy(EquipmentOccurrence o)
    {
        if(Hint(o.Name) is not ("cart" or "agv" or "rack" or "workstation" or "container" or "accessory")
            ||o.Profile.Length is <4 or >23)return false;
        var s=o.Size;
        bool Side(bool horizontal,int sign)=>o.Profile.Any(e=>
            horizontal? Math.Abs(e.D.Y)<.1&&Math.Abs(e.D.X)>s.X*.97&&Math.Abs(e.A.Y-sign*s.Y/2)<.1
            :Math.Abs(e.D.X)<.1&&Math.Abs(e.D.Y)>s.Y*.97&&Math.Abs(e.A.X-sign*s.X/2)<.1);
        return new[]{1,-1}.All(i=>Side(true,i)&&Side(false,i))&&
            o.Profile.All(e=>Math.Min(Math.Abs(e.D.X),Math.Abs(e.D.Y))<.1);
    }

    // Lazy distance-weighted kNN over labeled local catalog examples.
    // Balance the shortlist per class. Neither a large database of robot
    // variants nor one nearest neighbor alone can establish a category.
    int semanticBudget=7200;
    int[] Asset(TopviewRow row)
    {
        if(!masks.TryGetValue(row.Key,out var asset))
        {
            try{asset=Mask(row.Profile(),row.Size);}
            catch(Exception e) when(e is InvalidDataException or IOException){asset=[];}
            masks[row.Key]=asset;
        }
        return asset;
    }
    public Vote Classify(EquipmentOccurrence o,bool enabled)
    {
        string hint=Hint(o.Name);
        Vote fallback=hint==""?new("unknown","none"):new(hint,"text");
        if(hint==""&&o.Profile.Length>=24)
        {
            bool Crossbars(bool alongX)
            {
                double length=alongX?o.Size.X:o.Size.Y,depth=alongX?o.Size.Y:o.Size.X;
                if(length<depth*1.6)return false;
                var axes=o.Profile.Where(s=>alongX?Math.Abs(s.D.X)<1&&Math.Abs(s.D.Y)>.55*depth:
                    Math.Abs(s.D.Y)<1&&Math.Abs(s.D.X)>.55*depth)
                    .Select(s=>alongX?s.Mid.X:s.Mid.Y).Where(x=>Math.Abs(x)<.43*length).Order().ToArray();
                // Multiple outlines of one rail cannot supply a full series.
                double last=double.NegativeInfinity;int count=0;
                foreach(double x in axes)if(x-last>.035*length){last=x;count++;}
                return count>=6&&axes.Last()-axes.First()>length*.5;
            }
            if(Crossbars(true)||Crossbars(false))return new("rail_frame","geometry");
        }
        if(!enabled||available.Length==0||o.Profile.Length<24||semanticBudget<144)return fallback;
        var mask=Mask(o.UprightProfile(),o.Size);
        if(mask.Length<20)return fallback;
        var field=Field(mask);
        double Distance(V v)=>Math.Max(Math.Abs(Math.Log(v.X/o.Size.X)),Math.Abs(Math.Log(v.Y/o.Size.Y)));
        var near=available.Select(row=>(row,role:Category(row),d:Math.Min(Distance(row.Size),Distance(new(row.Size.Y,row.Size.X)))))
            .Where(t=>t.role!=""&&t.d<.35).GroupBy(t=>t.role)
            .SelectMany(g=>g.OrderBy(t=>t.d).ThenBy(t=>t.row.Key,StringComparer.Ordinal).Take(16));
        var samples=new List<(string role,double score)>();
        foreach(var (row,role,d) in near)
        {
            semanticBudget--;
            var asset=Asset(row);
            if(asset.Length<20)continue;
            var target=Field(asset);
            double score=0;
            for(int q=0;q<4;q++)
            {
                double a=asset.Average(k=>(double)field[Rotate(k,q)])*.01;
                double b=mask.Average(k=>(double)target[Rotate(k,(4-q)%4)])*.01;
                score=Math.Max(score,Math.Min(a,b)*.65+(a+b)*.175);
            }
            if(score>.52)samples.Add((role,score-.22*d));
        }
        var top=samples.OrderByDescending(t=>t.score).Take(7).ToArray();
        if(top.Length<3||top[0].score<.63)return fallback;
        var groups=top.GroupBy(t=>t.role).Select(g=>(role:g.Key,n:g.Count(),w:g.Sum(t=>Math.Exp(14*(t.score-1)))))
            .OrderByDescending(t=>t.w).ToArray();
        var winner=groups[0];double support=winner.w/groups.Sum(t=>t.w);
        if(winner.n<3||support<.68||winner.role!=top[0].role)return fallback;
        return new(hint==""?winner.role:hint,hint==""?"knn":hint==winner.role?"agreement":"conflict",
            top.Length,Math.Round(support,3));
    }
}
