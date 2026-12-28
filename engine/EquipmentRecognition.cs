namespace Cad2Vc;

internal static class EquipmentRecognition
{
    sealed record Decision(TopviewRow? Row,string Category,string Reason,
        int Quarter=0,double Score=0,double Margin=0);
    // The 2D catalog cannot certify how the unobserved physical 3D model
    // behaves under reflection. Only an independently trusted authority
    // can approve these exact models (and poses). The normal packaged
    // path intentionally supplies no such authority.
    internal delegate bool VerifiedMirrorEvidence(TopviewRow definitionModel,int definitionQuarter,
        TopviewRow physicalModel,int physicalQuarter);
    static Decision No(string why)=>new(null,"unknown",why);

    public static TopviewCatalog Run(Result r,string? database,bool sourceClean)
    {
        if(r.Source.DeviceOccurrences.Count==0)return new([],"NO_OCCURRENCES");
        var catalog=TopviewCatalog.Read(database);
        Recognize(r,catalog,sourceClean);
        return catalog;
    }

    internal static void Recognize(Result r,TopviewCatalog catalog,bool sourceClean,
        VerifiedMirrorEvidence? trustedMirrorEvidence=null)
    {
        var obstructions=new Index<SolidRegion>(r.Source.Obstructions,s=>s.Bounds);
        bool clean=sourceClean && !r.Source.PlotReviewOnly && !r.Source.HasFatalLoss && !r.Issues.Any(i=>i.Severity=="RED" && i.GroupId==null);
        int index=0,mirrorAnalyses=0;
        long mirrorWork=80_000_000;
        foreach(var group in r.Source.DeviceOccurrences.GroupBy(o=>o.Definition))
        {
            if(group.Count()<2 || group.Key==0) continue;
            string family=$"B{++index}";
            var good=new List<(EquipmentOccurrence Shape,Decision Match)>();
            Dictionary<string,V> unsure=[];
            // A block definition is shared but occurrences can be scaled,
            // mirrored or deformed by different parents. Cache only like poses.
            Dictionary<(double,double),Decision> shared=[];
            Dictionary<(Seg[] Profile,V Size,string Name),Decision> reflected=[];
            foreach(var o in group)
            {
                Decision match;
                if(!clean) match=No("INCOMPLETE_SOURCE");
                else if(!o.Exact) match=No("INCOMPLETE_SHAPE");
                else if(catalog.State!="INDEXED") match=No(catalog.State);
                else if(o.Mirrored)
                {
                    // Translation-only leaf replay shares this exact array;
                    // another signed pose is never cached by dimensions.
                    var key=(o.Profile,o.Size,o.Name);
                    if(!reflected.TryGetValue(key,out var prior))
                        reflected[key]=match=++mirrorAnalyses>256||mirrorWork<1
                            ?No("MIRROR_COMPARISON_LIMIT")
                            :MatchMirrored(o,catalog,trustedMirrorEvidence,ref mirrorWork);
                    else match=prior;
                }
                else
                {
                    var key=(Math.Round(o.Size.X,5),Math.Round(o.Size.Y,5));
                    if(!shared.TryGetValue(key,out var prior)) shared[key]=match=Match(o,catalog);
                    else match=prior;
                }
                if(match.Row!=null&&!ObjectEvidence.CanLoad(ObjectEvidence.Role(o),match.Category))
                    match=No("OBJECT_ROLE_CONFLICT");
                if(match.Row==null) unsure.TryAdd(match.Reason,o.Center);
                else good.Add((o,match));
            }
            // One hand of a family may not silently switch catalog IDs.
            // A certified physical counterpart can be independently held
            // or committed without poisoning the ordinary same-hand batch.
            foreach(bool mirrored in new[]{false,true})
            if(good.Where(v=>v.Shape.Mirrored==mirrored).Select(v=>v.Match.Row!.Key).Distinct().Skip(1).Any())
            {
                unsure[mirrored?"MIRROR_INCONSISTENT_VARIANTS":"INCONSISTENT_VARIANTS"]=
                    good.First(v=>v.Shape.Mirrored==mirrored).Shape.Center;
                good.RemoveAll(v=>v.Shape.Mirrored==mirrored);
            }
            // Shape matching is shared, but clearance belongs to each INSERT's
            // final signed footprint. Never cache a world-space verdict by family.
            good.RemoveAll(pair=>
            {
                var (o,m)=pair;
                if(r.BlocksShutterAccess(Assembly3dGeometry.BoxPoly(o.Center,V.Polar(o.Angle*Math.PI/180),o.Size.X,o.Size.Y)))
                {
                    unsure.TryAdd("SHUTTER_APPROACH",o.Center);
                    return true;
                }
                if(!Obstructed(o,m,obstructions)) return false;
                unsure.TryAdd("UNRESOLVED_OBSTRUCTION",o.Center);
                return true;
            });
            foreach(var hand in good.GroupBy(v=>v.Shape.Mirrored))
            {
                string id=r.GroupId;
                string variant=hand.Key?family+"M":family;
                string[] proof=hand.Key
                    ?["repeat_leaf","physical_scale","directed_profile","catalog_margin","verified_physical_reflection"]
                    :["repeat_leaf","physical_scale","directed_profile","catalog_margin"];
                r.Groups.Add(new(id,"equipment_family",variant,hand.Count(),
                    proof,hand.First().Shape.Center,"VERIFIED"));
                foreach(var (shape,match) in hand)
                {
                    var row=match.Row!;
                    V size=TurnSize(shape.Size,match.Quarter);
                    // This is an ordinary upright catalog asset and proper
                    // rotation. A negative-scale native matrix is forbidden.
                    r.Equipment.Add(new($"E{r.Equipment.Count+1}",id,"VERIFIED",match.Category,
                        shape.Center,Facing(shape,match),size.X,size.Y,row.Height,
                        0,row.Key,variant,false,shape.Path,match.Score,match.Margin,match.Reason,
                        [row.Mid.X*size.X/row.Size.X,row.Mid.Y*size.Y/row.Size.Y,row.Bottom]));
                }
            }
            if(unsure.Count==0) continue;
            string review=r.GroupId;
            var placed=good.Select(t=>t.Shape.Path).ToHashSet();
            r.Track(review,group.Where(t=>!placed.Contains(t.Path)).Select(t=>t.Path),"exact_match_unresolved");
            r.Groups.Add(new(review,"equipment_family",family,0,
                [..unsure.Keys,$"catalog_rows:{catalog.Rows.Count}",$"unresolved:{group.Count()-good.Count}"],
                unsure.First().Value,Result.Red));
            foreach(var (reason,focus) in unsure)
                r.Warn("AMBIGUOUS_GEOMETRY",focus,review,detail:"EQUIPMENT_UNRESOLVED:"+reason);
        }
    }

    static double Facing(EquipmentOccurrence o,Decision m)=>(o.Angle+90*m.Quarter+360)%360;

    static bool Obstructed(EquipmentOccurrence o,Decision m,Index<SolidRegion> index)
    {
        var size=TurnSize(o.Size,m.Quarter);
        var footprint=Assembly3dGeometry.BoxPoly(o.Center,V.Polar(Facing(o,m)*Math.PI/180),size.X,size.Y);
        var envelope=Box.Around(footprint).Grow(Assembly3dGeometry.Tol);
        int work=0;
        foreach(var obstruction in index.Query(envelope))
        {
            if(++work>65536||Touching(footprint,obstruction.Polygon)) return true;
        }
        return false;
    }

    static bool Touching(V[] footprint,V[] solid)
    {
        // Convex SAT, including exact contact. These are containment bounds
        // for unknown geometry; a normal material-overlap epsilon could pass
        // a shallow incursion and must not be used as a permission threshold.
        // Both polygon and broad-phase biases conservatively favor abstention.
        foreach(var polygon in new[]{footprint,solid})
        for(int i=0;i<polygon.Length;i++)
        {
            V side=polygon[(i+1)%polygon.Length]-polygon[i];
            if(side.Length<1e-7) continue;
            V axis=side.Unit.Left, origin=polygon[i];
            double Projection(V p)=>(p-origin).Dot(axis);
            if(footprint.Max(Projection)+Assembly3dGeometry.Tol<solid.Min(Projection) ||
               solid.Max(Projection)+Assembly3dGeometry.Tol<footprint.Min(Projection)) return false;
        }
        return true;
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
        long budget=20_000_000;
        return Match(o,o.Profile,catalog,ref budget);
    }

    static Decision MatchMirrored(EquipmentOccurrence o,TopviewCatalog catalog,
        VerifiedMirrorEvidence? trustedEvidence,ref long remaining)
    {
        if(o.Profile.Length<8) return No("MIRROR_LOW_INFORMATION");
        if(o.Profile.Length>32768) return No("MIRROR_PROFILE_LIMIT");
        long budget=Math.Min(20_000_000,remaining),initial=budget;
        try
        {
            var physical=Match(o,o.UprightProfile(),catalog,ref budget,countCatalogScan:true);
            if(physical.Row==null) return No("MIRROR_PHYSICAL_"+physical.Reason);
            var definition=Match(o,o.Profile,catalog,ref budget,countCatalogScan:true);
            if(definition.Row==null) return No("MIRROR_DEFINITION_"+definition.Reason);
            if(physical.Category!=definition.Category) return No("MIRROR_CATEGORY_CONFLICT");
            bool same=physical.Row.Key==definition.Row.Key;
            // Unique proper-pose matches on each hand are necessary, not
            // sufficient: an identical overhead outline may conceal a
            // different drive side, control panel, or interlocked door.
            if(trustedEvidence?.Invoke(definition.Row,definition.Quarter,physical.Row,physical.Quarter)!=true)
                return No(same?"MIRROR_SYMMETRY_3D_UNPROVEN":"MIRROR_COUNTERPART_3D_UNPROVEN");
            return physical with {Reason="VERIFIED_PHYSICAL_REFLECTION"};
        }
        finally {remaining-=initial-Math.Max(0,budget);}
    }

    static Decision Match(EquipmentOccurrence o,Seg[] query,TopviewCatalog catalog,ref long budget,
        bool countCatalogScan=false)
    {
        if(query.Length<8) return No("LOW_INFORMATION");
        if(query.Length>32768) return No("PROFILE_LIMIT");
        // A repeated drilled part can contain thousands of true edges.
        // Spatial candidate filtering is exact: any interval explaining a
        // source segment must intersect its tolerance-expanded bounds.
        var queryIx=query.Length>2048?new Index<Seg>(query,s=>s.Box):null;
        double best=0,next=0,ratio=0;
        TopviewRow? winner=null;
        int turn=0;
        bool withinEnvelope=false;
        foreach(var row in catalog.Rows)
        {
            if(countCatalogScan&&--budget<0) return No("COMPARISON_LIMIT");
            if(Math.Min(row.Size.X,row.Size.Y)<=0) continue;
            Seg[]? basis=null;
            for(int q=0;q<4;q++)
            {
                var sz=TurnSize(row.Size,q);
                double sx=o.Size.X/sz.X, sy=o.Size.Y/sz.Y;
                if(Math.Max(Math.Abs(sx-1),Math.Abs(sy-1))>.08 || Math.Abs(sx/sy-1)>.01) continue;
                try { basis??=row.Profile(); }
                catch(Exception e) when(e is InvalidDataException or IOException) {return No("INVALID_CANDIDATE");}
                if(queryIx==null&&(budget-=2L*query.Length*basis.Length)<0) return No("COMPARISON_LIMIT");
                if(basis.Length<1) continue;
                V Transform(V p)
                {
                    var t=Turn(p,q);
                    return new(t.X*sx,t.Y*sy);
                }
                var mapped=basis.Select(s=>new Seg(Transform(s.A),Transform(s.B),"")).ToArray();
                double tol=Math.Clamp(.0005*Math.Max(o.Size.X,o.Size.Y),.4,2);
                double fraction;
                if(queryIx==null) fraction=Math.Min(Coverage(query,mapped,tol),Coverage(mapped,query,tol));
                else
                {
                    var mappedIx=new Index<Seg>(mapped,s=>s.Box);
                    fraction=Math.Min(Coverage(query,mapped,tol,mappedIx,ref budget),
                        Coverage(mapped,query,tol,queryIx,ref budget));
                    if(budget<0) return No("COMPARISON_LIMIT");
                }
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
        long unlimited=long.MaxValue;
        return Coverage(from,against,tol,null,ref unlimited);
    }

    static double Coverage(Seg[] from,Seg[] against,double tol,Index<Seg>? ix,ref long budget)
    {
        double total=0,covered=0;
        List<(double Lo,double Hi)> hits=[];
        foreach(var s in from)
        {
            V u=s.U;
            double length=s.Length;
            total+=length;
            hits.Clear();
            if(--budget<0)return 0;
            foreach(var t in ix?.Query(s.Box.Grow(tol+.00001))??against)
            {
                if(--budget<0)return 0;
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

    static bool ObstructedInstanceCheck()
    {
        // A genuinely decoded array/clipped block creates the uncertainty.
        // Authored asymmetric linework yields a high-confidence, directed
        // catalog match under 45° INSERT rotation (no handcrafted receipt).
        Seg[] profile=[
            new(new(-1000,-300),new(1000,-300),""),new(new(1000,-300),new(1000,300),""),
            new(new(1000,300),new(-1000,300),""),new(new(-1000,300),new(-1000,-300),""),
            new(new(-910,-180),new(700,-180),""),new(new(-850,-115),new(525,-115),""),
            new(new(-770,-45),new(435,-45),""),new(new(3,49),new(830,243),"")];
        using var compressed=new MemoryStream();
        using(var z=new System.IO.Compression.ZLibStream(compressed,System.IO.Compression.CompressionLevel.Fastest,true))
        using(var sink=new BinaryWriter(z))
            foreach(var edge in profile)
            {
                sink.Write((short)Math.Round(edge.A.X*30)); sink.Write((short)Math.Round(edge.A.Y*30));
                sink.Write((short)Math.Round(edge.B.X*30)); sink.Write((short)Math.Round(edge.B.Y*30));
                sink.Write((short)0);
            }
        var catalog=new TopviewCatalog([new("TEST-CATALOG","conveyor",new(2000,600),default,0,700,
            compressed.ToArray())],"INDEXED");
        foreach(int scenario in new[]{0,1,2})
        {
            var doc=new ACadSharp.CadDocument(ACadSharp.ACadVersion.AC1027);
            doc.Header.InsUnits=ACadSharp.Types.Units.UnitsType.Millimeters;
            var device=new ACadSharp.Tables.BlockRecord("TEST_CONVEYOR");
            var blocker=new ACadSharp.Tables.BlockRecord("UNSUPPORTED_GEOMETRY");
            doc.BlockRecords.Add(device);
            doc.BlockRecords.Add(blocker);
            foreach(var edge in profile)
                device.Entities.Add(new ACadSharp.Entities.Line(new(edge.A.X,edge.A.Y,0),new(edge.B.X,edge.B.Y,0)));
            blocker.Entities.Add(new ACadSharp.Entities.Line(new(0,0,0),new(0,40,0)));
            foreach(int x in new[]{4000,14000,24000})
                doc.Entities.Add(new ACadSharp.Entities.Insert(device){InsertPoint=new(x,4000,0),Rotation=Math.PI/4});
            void AddBlock(double x,double y)
            {
                var item=new ACadSharp.Entities.Insert(blocker){InsertPoint=new(x,y,0)};
                if(scenario==1) {item.ColumnCount=2;item.ColumnSpacing=30;}
                else item.SpatialFilter=new ACadSharp.Objects.SpatialFilter();
                doc.Entities.Add(item);
            }
            if(scenario!=0)
            {
                AddBlock(4650,4650); // intersects rotated footprint; center remains far outside
                AddBlock(24830,3170); // AABB overlaps, but rotated footprint definitely misses
            }
            var p=new Decode(true).Extract(doc);
            var result=new Spatial(p).Run();
            Recognize(result,catalog,true);
            int expected=scenario==0?3:2;
            if(p.HasFatalLoss||p.Obstructions.Count!=(scenario==0?0:2)||p.DeviceOccurrences.Count!=3||
               result.Equipment.Count!=expected||result.Equipment.Any(e=>e.Status!="VERIFIED"||e.Score<.95 ||
                    Math.Abs(e.Yaw-45)>.01||e.Catalog!="TEST-CATALOG")) return false;
            if(scenario==0) continue;
            if(!result.Equipment.Select(e=>e.Center.X).Order().Zip(new[]{14000d,24000d},
                    (got,want)=>Math.Abs(got-want)<.01).All(v=>v)||
               !result.Issues.Any(i=>i is {Severity:"RED",GroupId:not null,Detail:"EQUIPMENT_UNRESOLVED:UNRESOLVED_OBSTRUCTION"}
                    &&i.Position.Distance(new(4000,4000))<.01)) return false;
        }
        var a=Assembly3dGeometry.BoxPoly(default,new(1,0),2000,600);
        var contact=Assembly3dGeometry.BoxPoly(new(1050,0),new(1,0),100,100);
        var far=Assembly3dGeometry.BoxPoly(new(1050.1,0),new(1,0),100,100);
        return Touching(a,contact)&&!Touching(a,far);
    }

    internal static bool Cad007Check()
    {
        var box=new List<Seg>{
            new(new(-1000,-300),new(1000,-300),"a"),new(new(1000,-300),new(1000,300),"b"),
            new(new(1000,300),new(-1000,300),"c"),new(new(-1000,300),new(-1000,-300),"d"),
            new(new(-700,0),new(500,0),"thin",2)};
        var holes=Enumerable.Range(0,140).Select(i=>new Section(new(-900+i%20*50,-240+i/20*50),
            12,12,0,"circle","drill"+i)).ToList();
        var o=EquipmentOccurrence.Create("profile",3,"CONVEYOR",default,new(1,0),new(0,1),box,holes,false,
            [new(new(200,100),15,new(215,100),new(200,115),"fillet")]);
        if(o==null||!o.Exact||o.Profile.Length<=2048)return false;
        using var compressed=new MemoryStream();
        using(var z=new System.IO.Compression.ZLibStream(compressed,System.IO.Compression.CompressionLevel.Fastest,true))
        using(var sink=new BinaryWriter(z))
            foreach(var e in o.Profile)
            {
                foreach(var v in new[]{e.A.X,e.A.Y,e.B.X,e.B.Y})sink.Write((short)Math.Round(v*30));
                sink.Write((short)0);
            }
        var row=new TopviewRow("FIXTURE","conveyors",o.Size,default,0,740,compressed.ToArray());
        var catalog=new TopviewCatalog([row],"INDEXED");
        var actual=Match(o,catalog);
        if(actual.Row==null||actual.Score<.95||actual.Margin<.10||
            Match(o with {Name="CRATE_AGV"},new([row with {Category="mobile robots"}],"INDEXED")).Row!=null||
            Match(o with {Name="托盘"},new([row with {Category="mobile robots"}],"INDEXED")).Row!=null)return false;
        var source=new Plan();
        source.DeviceOccurrences.Add(o);
        source.DeviceOccurrences.Add(o with {Path="other",Mirrored=true,Center=new(5000,0)});
        source.DeviceOccurrences.Add(o with {Path="blocked",Center=new(8000,0)});
        source.Obstructions.Add(new("unknown",Hull.Corners(new(new(8980,0),new(9020,60)))));
        var r=new Result(source);Recognize(r,catalog,true);
        return r.Equipment.Count==1&&r.Equipment[0].SourceId=="profile"&&
               r.Issues.Any(i=>i.Detail?.StartsWith("EQUIPMENT_UNRESOLVED:MIRROR_",StringComparison.Ordinal)==true)&&
               r.Issues.Any(i=>i.Detail=="EQUIPMENT_UNRESOLVED:UNRESOLVED_OBSTRUCTION");
    }

    public static bool Check()
    {
        Seg[] whole=[new(default,new(500,0),"")];
        Seg[] split=[new(default,new(200,0),""),new(new(500,0),new(200,0),"")];
        return Coverage(whole,split,.2)==1 && Coverage(split,whole,.2)==1 &&
            Coverage(whole,[split[0],split[0]],.2)==.4 && !Compatible("PALLET_AGV","agv") &&
            !Compatible("RACK","robot") && !Compatible("","agv") && !Compatible("AGV_DOCK","agv") &&
            !Compatible("BAGV_1","agv") && Compatible("AGV-021","agv") &&
            Turn(new(4,2),3)==new V(2,-4) && TopviewCatalog.Read(null).Rows.Count==0 &&
            ObstructedInstanceCheck();
    }
}
