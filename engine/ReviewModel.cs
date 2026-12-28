using System.Security.Cryptography;
using System.Text;

namespace Cad2Vc;

// The exact recognizer has a separate, stricter contract. This shortlist
// can never authorize loading a file. Rigid, proper rotations only.
internal sealed partial class ReviewModel(TopviewCatalog catalog)
{
    const int Grid=48;
    readonly Dictionary<string,int[]> masks=new(StringComparer.Ordinal);
    readonly TopviewRow[] available=catalog.Rows.GroupBy(r=>r.Key,StringComparer.OrdinalIgnoreCase)
        .Where(g=>g.Count()==1).Select(g=>g.Single()).Where(r=>r.Height is >=50 and <=30000&&
            Math.Min(r.Size.X,r.Size.Y)>=100&&r.Display.Length>0).ToArray();
    int probes;

    static bool Contains(string name,params string[] tokens)=>tokens.Any(s=>name.Contains(s,StringComparison.OrdinalIgnoreCase));

    public static bool Plausible(EquipmentOccurrence shape)
    {
        var s=shape.Size;
        if(ObjectEvidence.NotStandalone(ObjectEvidence.Role(shape)))return false;
        if(NamedModule(shape))return true;
        double min=Math.Min(s.X,s.Y),max=Math.Max(s.X,s.Y);
        if(!shape.Exact||min<300||max<500||max/min>10||max>30000||Hint(shape.Name)=="excluded")return false;
        if(SimpleProxy(shape))return true;
        if(shape.Profile.Length is <24 or >16000||
            Contains(shape.Name,"PERSON","OPERATOR","MANIKIN","HUMAN","STAFF","人体","工人","人员","人形",
                "DOOR","WINDOW","COLUMN","FENCE","ANNOTATION","DIMENSION","图框","标注","柱子","门洞","卷帘门","围栏"))
            return false;
        double total=0,straight=0;
        foreach(var line in shape.Profile)
        {
            double x=Math.Abs(line.D.X),y=Math.Abs(line.D.Y);
            if(x>s.X*.9&&y>s.Y*.9)return false; // diagonal box or graphic symbol
            total+=line.Length;
            if(Math.Min(x,y)<=line.Length*.005)straight+=line.Length;
        }
        return total>(s.X+s.Y)*3.15&&straight>total*.025&&
            (straight>total*.45||shape.Profile.Length>=150)&&
            (max<4000||total>(s.X+s.Y)*6);
    }

    public static string Key(EquipmentOccurrence o)
    {
        // No proprietary block names, source handles or absolute positions.
        // Scale, reflection and the local directed geometry are significant.
        static (int x,int y) Q(V p)=>((int)Math.Round(p.X*10),(int)Math.Round(p.Y*10));
        var lines=o.Profile.Select(s=>
        {
            var a=Q(s.A);var b=Q(s.B);
            return a.CompareTo(b)<=0?(a,b):(b,a);
        }).Order().ToArray();
        using MemoryStream raw=new();
        using(var w=new BinaryWriter(raw,Encoding.UTF8,true))
        {
            w.Write(o.Mirrored);
            w.Write(Math.Round(o.Size.X,2));w.Write(Math.Round(o.Size.Y,2));
            foreach(var (a,b) in lines){w.Write(a.x);w.Write(a.y);w.Write(b.x);w.Write(b.y);}
        }
        return Convert.ToHexString(SHA256.HashData(raw.ToArray())).ToLowerInvariant();
    }

    static string Category(TopviewRow row)=>row.Category.Trim().ToUpperInvariant() switch
    {
        "ROBOTS" or "INDUSTRIAL ROBOTS"=>"robot",
        "CONVEYORS"=>"conveyor",
        "PRODUCTS AND CONTAINERS"=>"container",
        "MACHINES"=>"machine",
        "PACKAGING"=>"packaging",
        "MANUAL WORKSTATIONS"=>"workstation",
        "ROBOT WORKPIECE POSITIONERS" or "ROBOT POSITIONERS"=>"positioner",
        "FACILITIES - ROBOT" when !Contains(row.Display,"EZ A","AXIS","RING","BASE","PEDESTAL","PATH","DRUM")=>"accessory",
        "MOBILE ROBOTS"=>"agv",
        _=>""
    };

    static bool Candidate(string name,string category)
    {
        if(category.Length==0)return false;
        bool storage=Contains(name,"RACK","CARTON","PALLET","CRATE","CONTAINER","料架","货架","托盘","箱体","料箱");
        bool vehicle=Contains(name,"AGV","AMR","搬运车","移动机器人");
        if(category=="agv"||vehicle)return category=="agv"&&vehicle&&!storage;
        if(storage)return category is "container" or "workstation";
        if(Contains(name,"CONVEYOR","ROLLER","输送","辊道"))return category=="conveyor";
        if(Contains(name,"CABINET","CONTROL BOX","控制柜","电柜"))return category=="accessory";
        if(Contains(name,"ROBOT","机器人","机械臂"))return category is "robot" or "accessory";
        return true;
    }

    static int[] Mask(Seg[] source,V size)
    {
        var cells=new HashSet<int>();
        double scale=(Grid-2)/Math.Max(size.X,size.Y);
        foreach(var s in source)
        {
            int n=Math.Clamp((int)Math.Ceiling(s.Length*scale*2),1,Grid*4);
            for(int i=0;i<=n;i++)
            {
                var v=(s.A+s.D*((double)i/n))*scale;
                int x=(int)Math.Floor(v.X+Grid*.5),y=(int)Math.Floor(v.Y+Grid*.5);
                if(x>=0&&x<Grid&&y>=0&&y<Grid)cells.Add(y*Grid+x);
            }
        }
        return cells.ToArray();
    }

    static int Rotate(int pos,int turn)
    {
        int x=pos%Grid,y=pos/Grid;
        return turn switch {1=>x*Grid+(Grid-1-y),2=>Grid*Grid-1-pos,3=>(Grid-1-x)*Grid+y,_=>pos};
    }

    static byte[] Field(int[] mask)
    {
        byte[] f=new byte[Grid*Grid];
        foreach(int p in mask)
        for(int dx=-2;dx<=2;dx++)
        for(int dy=-2;dy<=2;dy++)
        {
            int x=p%Grid+dx,y=p/Grid+dy;
            if(x<0||y<0||x>=Grid||y>=Grid)continue;
            int i=y*Grid+x;
            f[i]=Math.Max(f[i],(byte)((dx*dx+dy*dy) switch {0=>100,1=>85,2=>70,4=>40,5=>30,_=>10}));
        }
        return f;
    }

    public List<Result.SimilarModel> Suggest(EquipmentOccurrence shape,Vote? vote=null,string? contextRole=null)
    {
        var result=new List<Result.SimilarModel>();
        string sourceRole=ObjectEvidence.Role(shape);
        vote??=Classify(shape,false);
        if(available.Length==0||probes>2400||SimpleProxy(shape)||vote.Basis=="conflict"||
            vote.Kind is "track" or "cart" or "excluded")return result;
        var mask=Mask(shape.UprightProfile(),shape.Size);
        if(mask.Length<20)return result;
        var field=Field(mask);
        var spans=shape.Profile.Where(s=>Math.Abs(s.D.X)>shape.Size.X*.55&&Math.Abs(s.D.Y)<2||
            Math.Abs(s.D.Y)>shape.Size.Y*.55&&Math.Abs(s.D.X)<2).ToArray();
        int across=spans.Count(s=>Math.Abs(s.D.X)>Math.Abs(s.D.Y)),along=spans.Length-across;
        bool framed=across>=2&&along>=2;
        bool repeatedRails=framed&&Math.Max(across,along)>=12;
        bool compact=framed&&Math.Max(shape.Size.X,shape.Size.Y)/Math.Min(shape.Size.X,shape.Size.Y)<1.4;
        double straight=shape.Profile.Where(s=>Math.Min(Math.Abs(s.D.X),Math.Abs(s.D.Y))<=s.Length*.005)
            .Sum(s=>s.Length)/shape.Profile.Sum(s=>s.Length);
        bool mechanism=!framed&&straight<.5&&shape.Profile.Length>=400&&shape.Profile.Sum(s=>s.Length)>
            3.4*(shape.Size.X+shape.Size.Y)&&spans.Length<2;
        var candidates=new List<(TopviewRow row,string role,int turn,double fit)>();
        foreach(var row in available)
        {
            var role=Category(row);
            if(!ObjectEvidence.CanLoad(sourceRole,role)||!Candidate(shape.Name,role))continue;
            if(vote.Kind=="rail_frame")
            {if(role!="conveyor")continue;}
            else if(vote.Kind=="rack")
            {
                if(!Contains(row.Display,"RACK","SHELF","SHELVING","货架","料架"))continue;
            }
            else if(vote.Kind!="unknown"&&vote.Kind!=role)continue;
            if(repeatedRails&&role is not ("conveyor" or "container"))continue;
            if(framed&&role is ("robot" or "positioner"))continue;
            if(role=="workstation"&&vote.Kind=="unknown"&&!framed)continue;
            if(compact&&role=="conveyor"&&!Contains(shape.Name,"CONVEYOR","ROLLER","辊道","输送"))continue;
            if(role=="robot"&&!mechanism&&!Contains(shape.Name,"ROBOT","机械臂","机器人"))continue;
            if(role=="conveyor")
            {
                if(vote.Kind!="conveyor"&&!repeatedRails&&!Contains(shape.Name,"CONVEYOR","ROLLER","辊道","输送"))continue;
                if(repeatedRails&&Contains(row.Display,"CURVE","LIFT","INCLINE","VERTICAL","DIVERTER","MERGER",
                    "TURN","TRANSFER","CROSSING","90 DEG","SORTER"))continue;
            }
            if(role=="container"&&!framed&&!Contains(shape.Name,"PALLET","CONTAINER","CRATE","料箱","托盘"))continue;
            if(role=="packaging"&&!Contains(shape.Name,"PACK","包装","打包"))continue;
            if(role=="positioner"&&vote.Kind!="positioner"&&!Contains(shape.Name,"POSITIONER","变位机","回转台"))continue;
            if(role=="accessory"&&!compact&&!Contains(shape.Name,"CONTROL","CABINET","控制柜","电柜"))continue;
            for(int t=0;t<2;t++)
            {
                var size=t==0?row.Size:new(row.Size.Y,row.Size.X);
                double x=size.X/shape.Size.X,y=size.Y/shape.Size.Y;
                if(x is <.77 or >1||y is <.77 or >1||Math.Abs(x-y)>.17)continue;
                candidates.Add((row,role,t,Math.Min(x,y)));
            }
        }
        // Alphanumeric model identifiers may break a geometric tie. Never
        // let a series name bypass fit, classification or shape checks.
        static string Compact(string text)=>new(text.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
        var identifier=Compact(shape.Name);
        bool Named(TopviewRow row)
        {
            string token=Compact(row.Display);
            return token.Length>=5&&token.Any(char.IsDigit)&&identifier.Contains(token,StringComparison.Ordinal);
        }
        var ranked=new List<(double score,Result.SimilarModel option)>();
        foreach(var (row,role,turn,fit) in candidates.OrderByDescending(c=>Named(c.row)).ThenByDescending(c=>c.fit)
            .ThenBy(c=>c.row.Key,StringComparer.Ordinal).Take(100))
        {
            if(++probes>2400)break;
            var asset=Asset(row);
            if(asset.Length<20)continue;
            var target=Field(asset);
            double Affinity(int q)
            {
                double a=asset.Average(k=>(double)field[Rotate(k,q)])*.01;
                double b=mask.Average(k=>(double)target[Rotate(k,(4-q)%4)])*.01;
                return Math.Min(a,b)*.6+(a+b)*.2;
            }
            // Discount the common bounding frame in heading estimation.
            double Interior(int q)
            {
                int hits=0;double sum=0;
                foreach(int k in asset)
                {
                    double x=Math.Abs(k%Grid+.5-Grid*.5),y=Math.Abs(k/Grid+.5-Grid*.5);
                    double scale=(Grid-2)*.42/Math.Max(row.Size.X,row.Size.Y);
                    if(x>row.Size.X*scale||y>row.Size.Y*scale)continue;
                    sum+=field[Rotate(k,q)]*.01;hits++;
                }
                return hits<12?Affinity(q):sum/hits;
            }
            double f=Affinity(turn),b=Affinity(turn+2);
            double delta=.8*(f-b)+.2*(Interior(turn)-Interior(turn+2));
            if(Math.Abs(f-b)>.04&&Math.Sign(delta)!=Math.Sign(f-b))delta=f-b;
            double best=Math.Max(f,b);
            if(best<.55||role=="robot"&&best<.69||role=="positioner"&&best<.7)continue;
            bool forward=delta>=0;
            double actual=forward?f:b;
            if(actual<best-.01){forward=f>=b;actual=best;delta=f-b;}
            if(actual<.55||role=="robot"&&actual<.69||role=="positioner"&&actual<.7)continue;
            ranked.Add(((Named(row)?.04:0)+actual*.68+fit*.30+Math.Min(.02,Math.Abs(delta)*.1),
                new(row,role,forward?turn:turn+2,actual,Math.Abs(delta))));
        }
        // Weighted prior only among previously qualified, rigid alternatives.
        // Geometry still determines the pose, mirror policy and clearances.
        foreach(var item in ranked.OrderByDescending(t=>t.score+(vote.Kind=="unknown"&&
            t.option.Role==contextRole ? .025 : 0)).ThenBy(t=>t.option.Model.Key,StringComparer.Ordinal))
        {
            if(result.Any(x=>x.Model.Key==item.option.Model.Key))continue;
            if(result.Count>0&&result[0].Role!=item.option.Role)continue;
            var alt=ranked.Where(t=>t.option.Model.Key==item.option.Model.Key&&
                t.option.Quarter%2!=item.option.Quarter%2).ToList();
            result.Add(alt.Count==0?item.option:item.option with
                {HeadingGap=Math.Min(item.option.HeadingGap,Math.Abs(item.score-alt[0].score))});
            if(result.Count==3)break;
        }
        return result;
    }
}
