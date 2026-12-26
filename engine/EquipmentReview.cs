namespace Cad2Vc;

internal sealed partial class Result
{
    public readonly List<ReviewFamily> ReviewFamilies=[];
    public sealed record ReviewFamily(string Group,string Key,EquipmentOccurrence Sample,int Observed,
        int Eligible,List<SimilarModel> Options,ReviewModel.Vote Prediction)
    {
        public object Json()=>new
        {
            semanticClass=Prediction.Kind,semanticSource=Prediction.Basis,neighborCount=Prediction.Neighbors,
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
        if(!r.Source.Review||partial||r.Source.HasFatalLoss||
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
        var bins=r.Source.DeviceOccurrences.GroupBy(x=>x.Definition).Where(g=>g.Key!=0&&g.Count()>=2)
            .Select((g,i)=>(group:g,id:$"B{i+1}")).OrderByDescending(t=>t.group.Count());
        foreach(var (group,id) in bins)
        {
            if(visited>2_000_000||proposals.Count>=8000||counts.Count>=128)
            {r.Source.Info("FAMILY_REVIEW_LIMIT");break;}
            var split=group.Where(o=>o.Exact&&!exact.Contains(o.Path)&&!used.Contains(o.Path))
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
                if(sparseA||!sparseB)held.Add(i);
                if(sparseB||!sparseA)held.Add(j);
            }
        }
        r.Source.Info("EQUIPMENT_INSTANCE_CONFLICT",held.Count);
        var shapeSearch=new ReviewModel(catalog);
        var families=proposals.Where((_,i)=>!held.Contains(i)).GroupBy(t=>t.family)
            .OrderByDescending(g=>g.Count()).Take(64).ToArray();
        var signatures=new HashSet<string>();
        foreach(var g in families)
        {
            if(r.Groups.Count>=8192||bodies.Count+g.Count()>Cap)break;
            var sample=g.First().part;
            string sig=ReviewModel.Key(sample);
            if(!signatures.Add(sig)){r.Source.Info("DUPLICATE_FAMILY_SIGNATURE");continue;}
            string group=r.GroupId;
            var prediction=shapeSearch.Classify(sample,r.Source.InferStrokes);
            var options=shapeSearch.Suggest(sample,prediction);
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
    }
}
