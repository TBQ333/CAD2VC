namespace Cad2Vc;

internal sealed partial class Result
{
    public readonly List<ReviewFamily> ReviewFamilies=[];
    public sealed record ReviewFamily(string Group,string Key,EquipmentOccurrence Sample,int Observed,
        int Eligible,List<SimilarModel> Options,ReviewModel.Vote Prediction)
    {
        public List<string> SimilarSignatures {get;}=[];
        public object Json()=>new
        {
            similarSignatures=SimilarSignatures,semanticClass=Prediction.Kind,semanticSource=Prediction.Basis,neighborCount=Prediction.Neighbors,
            voteShare=Prediction.Support,groupId=Group,signature=Key,observed=Observed,eligible=Eligible,reflected=Sample.Mirrored,
            widthMm=Sample.Size.X,depthMm=Sample.Size.Y,options=Options.Select(x=>x.Json())
        };
    }
    public sealed record SimilarModel(TopviewRow Model,string Role,int Quarter,double Affinity,double HeadingGap=0)
    {
        public object Json()=>new
        {
            catalogId=Model.Key,name=Model.Display,category=Role,quarterTurn=Quarter,
            sizeMm=new[]{Model.Size.X,Model.Size.Y,Model.Height},
            originToCenterMm=new[]{Model.Mid.X,Model.Mid.Y,Model.Bottom},
            outlineScore=Math.Round(Affinity,4),headingGap=Math.Round(HeadingGap,4),
            confirmDirection=HeadingGap<.035
        };
    }
}

internal sealed partial class Assembly3d
{
    // Each offered proxy reserves a whole measured footprint. A suggested
    // rigid alternative must fit entirely inside it at its actual scale.
    // Assessed geometry (including overhead members and voids) always wins.
    void ReviewEquipment(TopviewCatalog catalog)
    {
        if(!r.Source.Review||partial||r.Source.HasFatalLoss||r.Source.PlotReviewOnly||
            r.Issues.Any(i=>i.Severity=="RED"&&i.GroupId==null))return;
        var exact=r.Equipment.Select(e=>e.SourceId).ToHashSet(StringComparer.Ordinal);
        var used=new HashSet<string>(StringComparer.Ordinal);
        var sources=r.Walls.SelectMany(w=>w.Sources).Concat(r.Columns.SelectMany(c=>c.Shape.Id.Split('+')))
            .Concat(r.Fences.Select(f=>f.Edge.Id)).Concat(r.Openings.SelectMany(o=>o.Sources));
        foreach(var item in sources)
        {
            var path=item;
            for(int i=0;i<40;i++)
            {
                used.Add(path);
                int slash=path.LastIndexOf('/');
                if(slash<1)break;
                path=path[..slash];
            }
        }
        var machineIx=new Index<Body>(bodies.Concat(voids.Select(v=>v.Hole)),b=>b.Bounds);
        var material=new Index<SolidRegion>(r.Source.Obstructions,b=>b.Bounds);
        int visited=0;
        bool Clear(Body p)
        {
            if(OccupiesDoorMotion(p))return false;
            foreach(var b in machineIx.Query(p.Bounds.Grow(.1)))
            {
                if(++visited>2_000_000||Overlap(p,b))return false;
            }
            foreach(var b in material.Query(p.Bounds.Grow(.1)))
            {
                if(++visited>2_000_000||ColumnTouchesObstruction(p,b.Polygon))return false;
            }
            return true;
        }
        static bool Overlap(Body a,Body b)=>b.Polygon!=null?
            Assembly3dGeometry.Intersects(a.Polygon!,b.Polygon):
            Assembly3dGeometry.CircleIntersects(b.Cylinder!.Center,b.Cylinder.Radius,a.Polygon!);

        var proposals=new List<(EquipmentOccurrence part,string family,Body body)>();
        var counts=new Dictionary<string,int>();
        var dimension=r.Source.Dimensions.Proxy;
        var profileKeys=new Dictionary<(Seg[],V,bool),string>();
        string Fingerprint(EquipmentOccurrence o)
        {
            var key=(o.Profile,o.Size,o.Mirrored);
            if(!profileKeys.TryGetValue(key,out var sig))profileKeys[key]=sig=ReviewModel.Key(o);
            return sig;
        }
        var definitions=r.Source.DeviceOccurrences.Where(o=>o.Definition!=0).GroupBy(x=>x.Definition).ToList();
        var bins=definitions.Where(g=>g.Count()>=2)
            .Select((g,i)=>(group:(IEnumerable<EquipmentOccurrence>)g,id:$"B{i+1}")).OrderByDescending(t=>t.group.Count()).ToList();
        var exemplars=bins.SelectMany(b=>b.group.Take(4)).Where(ReviewModel.Plausible).Take(256).ToList();
        int extra=0,comparisons=0;
        foreach(var one in definitions.Where(g=>g.Count()==1).Select(g=>g.First()).Take(4096))
        {
            if(!ReviewModel.Plausible(one)||exact.Contains(one.Path)||used.Contains(one.Path))continue;
            bool named=ReviewModel.Hint(one.Name) is "conveyor" or "workstation" or "machine" or "robot" or "accessory" or "rack";
            if(!named&&!exemplars.Any(o=>++comparisons<=50000&&ReviewModel.Related(one,o)))continue;
            bins.Add((new[]{one},$"S{++extra}"));
            if(extra>=64)break;
        }
        // Coalesce only identical signed profiles from separate definitions.
        // Variants differing even in one internal line keep independent votes.
        var owners=new Dictionary<(string,string),string>();
        var merged=new Dictionary<string,List<EquipmentOccurrence>>();
        foreach(var (set,key) in bins)
        foreach(var part in set)
        {
            if(!part.Exact||exact.Contains(part.Path)||used.Contains(part.Path))continue;
            var token=(Fingerprint(part),ReviewModel.Hint(part.Name));
            if(!owners.TryGetValue(token,out var target))owners[token]=target=key;
            if(!merged.TryGetValue(target,out var list))merged[target]=list=[];
            list.Add(part);
        }
        bins=merged.Select(kv=>(group:(IEnumerable<EquipmentOccurrence>)kv.Value,id:kv.Key)).ToList();
        foreach(var (group,id) in bins)
        {
            if(visited>2_000_000||proposals.Count>=8000||counts.Count>=128)
            {r.Source.Info("FAMILY_REVIEW_LIMIT");break;}
            var split=group
                .GroupBy(o=>(o.Mirrored,W:Math.Round(o.Size.X,2),D:Math.Round(o.Size.Y,2),
                    Profile:Fingerprint(o)));
            int variant=0;
            foreach(var parts in split)
            {
                if(++variant>16||counts.Count>=128)break;
                var sample=parts.First();
                if(!ReviewModel.Plausible(sample))continue;
                string family=id+(sample.Mirrored?"M":"")+"-"+variant;
                counts[family]=parts.Count();
                foreach(var o in parts)
                {
                    if(visited>2_000_000||proposals.Count>=8000)break;
                    if(o.Profile.Length!=sample.Profile.Length||o.Size.Distance(sample.Size)>.01)continue;
                    var shape=Assembly3dGeometry.BoxPoly(o.Center,V.Polar(o.Angle*Math.PI/180),o.Size.X,o.Size.Y);
                    var block=Shape("","equipment",Result.Preview,0,dimension,shape);
                    if(r.BlocksShutterAccess(shape))r.Source.Info("EQUIPMENT_SHUTTER_APPROACH");
                    else if(Clear(block))proposals.Add((o,family,block));
                    else r.Source.Info("EQUIPMENT_BLOCKED_BY_PLAN");
                }
            }
        }
        // Append only after reserving all existing placements. A caption
        // cannot displace a previous candidate, even across family splits.
        int captions=0;
        var primary=new Index<Body>(proposals.Select(t=>t.body),b=>b.Bounds);
        var free=r.Source.DeviceOccurrences.Where(o=>!exact.Contains(o.Path)&&!used.Contains(o.Path));
        foreach(var batch in r.Source.RegisteredRectangles(free))
        {
            if(counts.Count>=128||visited>2_000_000)break;
            string family=$"L{++captions}";
            counts[family]=batch.Length;
            foreach(var o in batch)
            {
                if(proposals.Count>=8000||visited>2_000_000)break;
                var shape=Assembly3dGeometry.BoxPoly(o.Center,V.Polar(o.Angle*Math.PI/180),o.Size.X,o.Size.Y);
                var block=Shape("","equipment",Result.Preview,0,dimension,shape);
                if(r.BlocksShutterAccess(shape)||!Clear(block)||
                    primary.Query(block.Bounds.Grow(.1)).Any(p=>++visited>2_000_000||Overlap(block,p)))continue;
                proposals.Add((o,family,block));
            }
        }
        // Do not arbitrarily choose a winner where two drawing occurrences
        // overlap. A single bad station only disqualifies its incident pair.
        var ix=new Index<int>(Enumerable.Range(0,proposals.Count),i=>proposals[i].body.Bounds);
        var held=new HashSet<int>();
        for(int i=0;i<proposals.Count;i++)
        {
            var (_,_,a)=proposals[i];
            foreach(int j in ix.Query(a.Bounds))
            {
                if(++visited>4_000_000){r.Source.Info("FAMILY_CONFLICT_LIMIT");return;}
                if(i>=j||!Overlap(a,proposals[j].body))continue;
                // A sparse, labeled storage/cart envelope must never suppress a
                // more detailed machine at the same location.
                bool sparseA=proposals[i].part.Profile.Length<24,sparseB=proposals[j].part.Profile.Length<24;
                bool addA=proposals[i].family.StartsWith("S"),addB=proposals[j].family.StartsWith("S");
                if(addA!=addB){held.Add(addA?i:j);continue;}
                if(sparseA||!sparseB)held.Add(i);
                if(sparseB||!sparseA)held.Add(j);
            }
        }
        r.Source.Info("EQUIPMENT_INSTANCE_CONFLICT",held.Count);
        var shapeSearch=new ReviewModel(catalog);
        var families=proposals.Where((_,i)=>!held.Contains(i)).GroupBy(t=>t.family)
            .OrderBy(g=>g.Key.StartsWith('L')).ThenByDescending(g=>g.Count()).Take(64).ToArray();
        var signatures=new HashSet<string>();
        foreach(var g in families)
        {
            if(r.Groups.Count>=8192||bodies.Count+g.Count()>Cap)break;
            var sample=g.First().part;
            string sig=ReviewModel.Key(sample);
            if(!signatures.Add(sig)){r.Source.Info("DUPLICATE_FAMILY_SIGNATURE");continue;}
            string group=r.GroupId;
            var prediction=shapeSearch.Classify(sample,r.Source.InferStrokes);
            var context=r.Source.Survey!=null?ContextNet.Equipment(sample):default;
            var role=ContextNet.DeviceRole(context,prediction.Kind);
            var options=shapeSearch.Suggest(sample,prediction,context.Score>=.98?role:null);
            r.Source.Info("DEVICE_CLASS_"+prediction.Basis.ToUpperInvariant(),g.Count());
            r.ReviewFamilies.Add(new(group,sig,sample,counts[g.Key],g.Count(),options,prediction));
            r.Groups.Add(new(group,"equipment_family",g.Key,g.Count(),
                ["repeated_leaf_envelope","manual_model_choice",sample.Mirrored?"reflected_footprint":"direct_footprint"],
                sample.Center));
            foreach(var (o,family,body) in g)
            {
                string id=$"E{r.Equipment.Count+1}";
                r.Equipment.Add(new(id,group,Result.Preview,"placeholder",o.Center,o.Angle,o.Size.X,o.Size.Y,
                    dimension,0,null,family,o.Mirrored,o.Path,0,0,"DIMENSIONAL_PROXY",null));
                bodies.Add(body with {Id=$"B{bodies.Count+1}",OwnerId=id});
            }
            r.Source.Info("EQUIPMENT_REVIEW_ELIGIBLE",g.Count());
        }
        foreach(var f in r.ReviewFamilies)
        foreach(var other in r.ReviewFamilies)
            if(f!=other&&f.SimilarSignatures.Count<64&&f.Prediction.Kind==other.Prediction.Kind&&
               ReviewModel.Related(f.Sample,other.Sample))f.SimilarSignatures.Add(other.Key);
        r.LinkMachines();
    }
}
