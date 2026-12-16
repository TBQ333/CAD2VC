namespace Cad2Vc;

internal static class EquipmentRecognition
{
    sealed record Decision(TopviewRow? Row,string Category,string Reason,
        int Quarter=0,double Score=0,double Margin=0);
    static Decision No(string why)=>new(null,"unknown",why);

    public static void Run(Result r,string? database,bool sourceClean)
    {
        if(r.Source.DeviceOccurrences.Count==0) return;
        var catalog=TopviewCatalog.Read(database);
        bool clean=sourceClean && !r.Issues.Any(i=>i.Severity=="RED" && i.GroupId==null);
        int index=0;
        foreach(var group in r.Source.DeviceOccurrences.GroupBy(o=>o.Definition))
        {
            if(group.Count()<2 || group.Key==0) continue;
            string family=$"B{++index}";
            var good=new List<(EquipmentOccurrence Shape,Decision Match)>();
            Dictionary<string,V> unsure=[];
            // A block definition is shared but occurrences can be scaled,
            // mirrored or deformed by different parents. Cache only like poses.
            Dictionary<(double,double),Decision> shared=[];
            foreach(var o in group)
            {
                Decision match;
                if(!clean) match=No("INCOMPLETE_SOURCE");
                else if(o.Mirrored) match=No("REFLECTION_UNSUPPORTED");
                else if(!o.Exact) match=No("INCOMPLETE_SHAPE");
                else if(catalog.State!="INDEXED") match=No(catalog.State);
                else
                {
                    var key=(Math.Round(o.Size.X,5),Math.Round(o.Size.Y,5));
                    if(!shared.TryGetValue(key,out var prior)) shared[key]=match=Match(o,catalog);
                    else match=prior;
                }
                if(match.Row==null) unsure.TryAdd(match.Reason,o.Center);
                else good.Add((o,match));
            }
            // One family may not silently switch catalog IDs from clone to clone.
            if(good.Select(v=>v.Match.Row!.Key).Distinct().Skip(1).Any())
            {
                unsure["INCONSISTENT_VARIANTS"]=group.First().Center;
                good.Clear();
            }
            if(good.Count>0)
            {
                string id=r.GroupId;
                r.Groups.Add(new(id,"equipment_family",family,good.Count,
                    ["repeat_leaf","physical_scale","directed_profile","catalog_margin"],good[0].Shape.Center,"VERIFIED"));
                foreach(var (shape,match) in good)
                {
                    var row=match.Row!;
                    V size=TurnSize(shape.Size,match.Quarter);
                    r.Equipment.Add(new($"E{r.Equipment.Count+1}",id,"VERIFIED",match.Category,
                        shape.Center,(shape.Angle+90*match.Quarter+360)%360,size.X,size.Y,row.Height,
                        0,row.Key,family,false,shape.Path,match.Score,match.Margin,"DIRECTED_CONTOUR",
                        [row.Mid.X*size.X/row.Size.X,row.Mid.Y*size.Y/row.Size.Y,row.Bottom]));
                }
            }
            if(unsure.Count==0) continue;
            string review=r.GroupId;
            r.Groups.Add(new(review,"equipment_family",family,0,
                [..unsure.Keys,$"catalog_rows:{catalog.Rows.Count}",$"unresolved:{group.Count()-good.Count}"],
                unsure.First().Value,Result.Red));
            foreach(var (reason,focus) in unsure)
                r.Warn("AMBIGUOUS_GEOMETRY",focus,review,detail:"EQUIPMENT_UNRESOLVED:"+reason);
        }
    }

    static V TurnSize(V size,int q)=>q%2==0?size:new(size.Y,size.X);
    static V Turn(V p,int q)=>q switch { 0=>p,1=>p.Left,2=>p*(-1),_=>p.Left*(-1) };

    static string Role(string label)=>label.Trim().ToLowerInvariant() switch
    {
        "conveyor" or "conveyors"=>"conveyor",
        "industrial robots" or "robots" or "robot"=>"robot",
        "agv" or "amr" or "mobile robots"=>"agv",
        "products and containers" or "container"=>"container",
        "machines" or "machine"=>"machine",
        _=>"unknown"
    };

    static bool Compatible(string raw,string category)
    {
        string name=raw.ToUpperInvariant();
        bool Any(params string[] keys)=>keys.Any(name.Contains);
        bool stationary=Any("PALLET","CRATE","CARTON","RACK","CONTAINER","STORAGE","托盘","板条箱","料箱","货架");
        bool vehicle=System.Text.RegularExpressions.Regex.IsMatch(name,@"(?:^|[^A-Z0-9])(?:AGV|AMR|MOBILE[ _-]ROBOT)(?:$|[^A-Z])") ||
            Any("搬运车","移动机器人");
        if(Any("DOCK","STATION","PARKING","CHARG","ZONE","PATH","停靠","停放","充电","通道","区域","路径"))
            return false;
        if(stationary && category!="container") return false;
        if(vehicle && category!="agv") return false;
        if(category=="agv" && (!vehicle||stationary)) return false;
        if(category=="robot" && !Any("ROBOT","机械臂","机器人")) return false;
        if(Any("CONVEYOR","ROLLER","输送","辊道") && category!="conveyor") return false;
        return category!="unknown";
    }

    static Decision Match(EquipmentOccurrence o,TopviewCatalog catalog)
    {
        var query=o.Profile;
        if(query.Length<8 || query.Length>2048) return No("LOW_INFORMATION");
        double best=0,next=0,ratio=0;
        TopviewRow? winner=null;
        int turn=0;
        bool withinEnvelope=false;
        long budget=20_000_000;
        foreach(var row in catalog.Rows)
        {
            if(Math.Min(row.Size.X,row.Size.Y)<=0) continue;
            Seg[]? basis=null;
            for(int q=0;q<4;q++)
            {
                var sz=TurnSize(row.Size,q);
                double sx=o.Size.X/sz.X, sy=o.Size.Y/sz.Y;
                if(Math.Max(Math.Abs(sx-1),Math.Abs(sy-1))>.08 || Math.Abs(sx/sy-1)>.01) continue;
                try { basis??=row.Profile(); }
                catch(Exception e) when(e is InvalidDataException or IOException) {return No("INVALID_CANDIDATE");}
                if((budget-=2L*query.Length*basis.Length)<0) return No("COMPARISON_LIMIT");
                if(basis.Length<1) continue;
                V Transform(V p)
                {
                    var t=Turn(p,q);
                    return new(t.X*sx,t.Y*sy);
                }
                var mapped=basis.Select(s=>new Seg(Transform(s.A),Transform(s.B),"")).ToArray();
                double tol=Math.Clamp(.0005*Math.Max(o.Size.X,o.Size.Y),.4,2);
                double fraction=Math.Min(Coverage(query,mapped,tol),Coverage(mapped,query,tol));
                double deviation=Math.Max(Math.Abs(sx-1),Math.Abs(sy-1));
                double score=fraction*(1-deviation*.5);
                if(score>best)
                {
                    next=best;best=score;winner=row;turn=q;ratio=deviation;
                    // Fitted lines beyond the physical footprint compete for
                    // ambiguity, but never certify a larger object as smaller.
                    double tolerance=Math.Max(row.Size.X,row.Size.Y)/60000+.15;
                    withinEnvelope=basis.All(e=>Inside(e.A)&&Inside(e.B));
                    bool Inside(V p)=>Math.Abs(p.X)<=row.Size.X*.5+tolerance &&
                        Math.Abs(p.Y)<=row.Size.Y*.5+tolerance;
                }
                else next=Math.Max(next,score);
            }
        }
        if(winner==null || best<.95 || ratio>.05) return No("SHAPE_OR_SIZE");
        if(best-next<.10) return No("POSE_OR_CATALOG_TIE");
        string role=Role(winner.Category);
        if(!Compatible(o.Name,role)) return No("SEMANTIC_CONFLICT");
        if(!withinEnvelope || winner.Height<=0 || catalog.Rows.Count(v=>v.Key==winner.Key)!=1) return No("UNRESOLVED_ASSET");
        return new(winner,role,"DIRECTED_CONTOUR",turn,best,best-next);
    }

    // Interval union on the source segment, not point-count or vertex order.
    // A split polyline can explain a single stroke; double-drawing does not
    // increase the covered length. Both directions of coverage must pass.
    static double Coverage(Seg[] from,Seg[] against,double tol)
    {
        double total=0,covered=0;
        List<(double Lo,double Hi)> hits=[];
        foreach(var s in from)
        {
            V u=s.U;
            double length=s.Length;
            total+=length;
            hits.Clear();
            foreach(var t in against)
            {
                var p=t.A-s.A;
                var q=t.B-s.A;
                if(Math.Abs(p.Cross(u))>tol || Math.Abs(q.Cross(u))>tol) continue;
                double x=p.Dot(u),y=q.Dot(u);
                double lo=Math.Max(0,Math.Min(x,y)),hi=Math.Min(length,Math.Max(x,y));
                if(hi>lo) hits.Add((lo,hi));
            }
            double edge=0;
            hits.Sort();
            foreach(var (lo,hi) in hits)
            {
                covered+=Math.Max(0,hi-Math.Max(lo,edge));
                edge=Math.Max(edge,hi);
            }
        }
        return total>0 ? Math.Min(1,covered/total) : 0;
    }

    public static bool Check()
    {
        Seg[] whole=[new(default,new(500,0),"")];
        Seg[] split=[new(default,new(200,0),""),new(new(500,0),new(200,0),"")];
        return Coverage(whole,split,.2)==1 && Coverage(split,whole,.2)==1 &&
            Coverage(whole,[split[0],split[0]],.2)==.4 && !Compatible("PALLET_AGV","agv") &&
            !Compatible("RACK","robot") && !Compatible("","agv") && !Compatible("AGV_DOCK","agv") &&
            !Compatible("BAGV_1","agv") && Compatible("AGV-021","agv") &&
            Turn(new(4,2),3)==new V(2,-4) && TopviewCatalog.Read(null).Rows.Count==0;
    }
}
