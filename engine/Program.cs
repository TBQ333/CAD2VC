using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cad2Vc;

internal static class Program
{
    public static int Main(string[] args)
    {
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        try
        {
            if(args is ["semantic-worker"])return SemanticNet.Worker();
            if(args is ["selftest"]) return Checks.Run();
            if(args.Length<5 || args[0]!="recognize" || args.Length%2==0) throw new ArgumentException();
            Dictionary<string,string> options=[];
            for(int i=1;i<args.Length;i+=2)
            {
                if(args[i] is not ("--input" or "--output" or "--svg-dir" or "--source-label" or "--topview-db" or "--profile-mm" or "--review" or "--ai" or "--units")) throw new ArgumentException();
                options.Add(args[i],args[i+1]);
            }
            string input=Path.GetFullPath(options["--input"]);
            string output=ArtifactPaths.Full(options["--output"]);
            string folder=Path.GetDirectoryName(output)!;
            string? svg=options.TryGetValue("--svg-dir",out var dir)?ArtifactPaths.Full(dir):null;
            string label=options.GetValueOrDefault("--source-label","ANON");
            if(!Regex.IsMatch(label,@"\A[A-Za-z0-9_-][A-Za-z0-9_.-]{0,47}\z")||
               !string.Equals(Path.GetExtension(output),".json",StringComparison.OrdinalIgnoreCase)) throw new ArgumentException();

            ArtifactPaths.NoLinks(output,file:true);
            if(svg!=null)
            {
                ArtifactPaths.Relative(folder,svg);
                ArtifactPaths.NoLinks(svg);
            }
            var timer=Stopwatch.StartNew();
            string? topview=options.GetValueOrDefault("--topview-db");
            var profile=Dimensions.Parse(options.GetValueOrDefault("--profile-mm"));
            var mode=options.GetValueOrDefault("--review","off");
            if(mode is not ("batch" or "off"))throw new ArgumentException();
            var ai=options.GetValueOrDefault("--ai",mode=="batch"?"on":"off");
            if(ai is not ("on" or "off" or "audit"))throw new ArgumentException();
            var (plan,sha)=Decode.FilePlan(input,topview!=null||mode=="batch",options.GetValueOrDefault("--units"));
            long decodeMs=timer.ElapsedMilliseconds;
            plan.Dimensions=profile;
            plan.Review=mode=="batch";
            plan.InferStrokes=ai!="off";
            var result=new Spatial(plan).Run();
            long spatialMs=timer.ElapsedMilliseconds;
            var catalog=EquipmentRecognition.Run(result,topview,!plan.HasFatalLoss&&
                !result.Issues.Any(i=>i.Severity=="RED"&&i.GroupId==null));
            long matchMs=timer.ElapsedMilliseconds;
            var assembly=new Assembly3d(result).Run(catalog);
            long assemblyMs=timer.ElapsedMilliseconds;
            var bounds=plan.Extents;
            foreach(var (code,n) in plan.Loss) result.Warn(code,bounds.Mid,null,"RED",$"Count: {n}");
            if(result.Groups.Count==0) result.Warn("NO_STRUCTURAL_EVIDENCE",bounds.Mid);
            result.ClassifyFindings();
            Directory.CreateDirectory(folder);
            Dictionary<string,string> slices=[];
            if(svg!=null)
            {
                Directory.CreateDirectory(svg);
                var render=new Diagram(result);
                foreach(var (key,point) in result.SliceTargets())
                {
                    string file=Path.Combine(svg,$"{sha[..12]}-{key}.svg");
                    string relative=ArtifactPaths.Relative(folder,file);
                    render.Save(file,point,key);
                    slices[key]=relative;
                }
            }
            Console.WriteLine($"timingMs decode={decodeMs} spatial={spatialMs-decodeMs} catalog={matchMs-spatialMs} assembly={assemblyMs-matchMs} slices={timer.ElapsedMilliseconds-assemblyMs}");
            object obj=Contract(result,sha,label,timer.Elapsed.TotalMilliseconds,slices,assembly);
            Atomic(output,JsonSerializer.SerializeToUtf8Bytes(obj));
            SemanticNet.Run(result,sha,output,svg,ai!="off",ai=="audit");
            Console.WriteLine($"spatial_offline walls={result.Walls.Count} columns={result.Columns.Count} fences={result.Fences.Count} openings={result.Openings.Count} elapsedMs={timer.ElapsedMilliseconds} peakWorkingSet={Process.GetCurrentProcess().PeakWorkingSet64}");
            return 0;
        }
        catch(Exception ex)
        {
            // External files and reader errors can include raw drawing paths.
            Console.Error.WriteLine($"CAD2VC failed ({ex.GetType().Name}). recognize --input drawing --output blueprint.v1.json [--svg-dir slices] [--source-label ALIAS] [--topview-db file] [--review batch] [--ai on|off|audit] [--units mm|cm|m|in|ft] [--profile-mm wall,column,fence,door,proxy,singleWidth] | selftest");
            return 2;
        }
    }

    public static void Atomic(string file,byte[] payload)
    {
        ArtifactPaths.NoLinks(file,file:true);
        string tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var s=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) s.Write(payload);
            File.Move(tmp,file,true);
        }
        finally { if(File.Exists(tmp)) File.Delete(tmp); }
    }

    static object Contract(Result r,string sha,string alias,double ms,Dictionary<string,string> paths,object assembly)
    {
        var p=r.Source;
        var b=p.DrawingBounds();
        var axes=p.Axes;
        object OpeningJson(Result.Opening o)
        {
            var value=new{id=o.Id,hostId=o.HostId,status=o.Status,kind=o.Kind,centerMm=axes.World(o.Center).XY,
                clearWidthMm=o.Width,grossWidthMm=o.Gross,clearHeightMm=o.Height??p.Dimensions.Door,sillHeightMm=o.Sill,
                axisMm=axes.World(o.Axis).XY,peerHostId=o.Peer,postAnchorsMm=o.PostAnchors?.Select(x=>axes.World(x).XY).ToArray(),functionalSafety="NOT_ASSESSED",sourceIds=o.Sources,
                assumptionNote=o.Height.HasValue?"planar aperture bound; physical height and safety not assessed":
                    "planar aperture bound; height assumed; 3D clearance and safety not assessed"};
            if(!r.ColumnJambDepth.TryGetValue(o.Id,out var thickness))return value;
            var entry=JsonSerializer.SerializeToNode(value)!;
            entry["columnJambDepthMm"]=thickness;
            return entry;
        }
        return new
        {
            schemaVersion="blueprint.v1", recognitionMode="spatial_offline", engineVersion="0.3.1",units="mm",
            dimensionsMm=p.Dimensions.Json(),
            source=new { fileName=alias,sha256=sha,entityCount=p.Count,elapsedMs=ms,insUnits=p.InsUnits,
                declaredUnits=p.DeclaredUnits,suggestedUnits=p.SuggestedUnits,confirmedUnits=p.ConfirmedUnits,
                boundsMm=new[]{b.Min.X,b.Min.Y,b.Max.X,b.Max.Y},coverage=!p.HasFatalLoss?"COMPLETE":"PARTIAL",
                lossCounts=p.Loss,fatalLossCounts=p.Loss,infoCounts=p.InfoCounts,modelSpaceOnly=true, deviceIslands=p.Devices.Count },
            placement3D="BLUEPRINT_PARAMETER_ENVELOPES",requiresReview=true,assembly3d=assembly,
            structuralPlanClear=r.Walls.Select(w=>w.Id).Concat(r.Columns.Select(c=>c.Id)).Concat(r.Fences.Select(f=>f.Id))
                .ToDictionary(id=>id,id=>r.StructuralPlanClear.Contains(id)),
            previewPlanClear=r.Walls.Select(w=>w.Id).Concat(r.Columns.Select(c=>c.Id)).Concat(r.Fences.Select(f=>f.Id))
                .ToDictionary(id=>id,id=>r.PreviewPlanClear.Contains(id)),
            groups=r.Groups.Select(g=>new{id=g.Id,kind=g.Kind,label=g.Label,status=g.Status,memberCount=g.MemberCount,
                evidence=g.Evidence,svgSliceRelPath=paths.GetValueOrDefault(g.Id)}),
            walls=r.Walls.Select(w=>new{id=w.Id,groupId=w.GroupId,status=w.Status,startMm=axes.World(w.Edge.A).XY,endMm=axes.World(w.Edge.B).XY,
                thicknessMm=w.Edge.Width,heightMm=p.Dimensions.Wall,elevationMm=0,sourceKind=w.SourceKind,sourceIds=w.Sources,
                assumptionNote=w.SourceKind.StartsWith("single")?"width, height and elevation assumed":"height and elevation assumed"}),
            columns=r.Columns.Select(c=>new{id=c.Id,groupId=c.GroupId,status=c.Status,centerMm=axes.World(c.Shape.Center).XY,
                shape=c.Shape.Shape,widthMm=c.Shape.Width,depthMm=c.Shape.Depth,heightMm=p.Dimensions.Column,yawDeg=axes.Yaw(c.Shape.Yaw),
                embeddedInWall=c.Embedded,sourceIds=c.Shape.Id.Split('+'),assumptionNote="height assumed"}),
            fences=r.Fences.Select(f=>new{id=f.Id,groupId=f.GroupId,status=f.Status,startMm=axes.World(f.Edge.A).XY,endMm=axes.World(f.Edge.B).XY,
                heightMm=p.Dimensions.Fence,keepStartPost=f.First,keepEndPost=f.Last,enclosedIslandId=f.Island,sourceIds=f.Survey?.Sources??[f.Edge.Id],
                assumptionNote="height assumed"}),
            openings=r.Openings.Select(OpeningJson),
            equipment=r.Equipment.Select(e=>e.Json(axes)),
            candidateReview=r.CandidateReview(),
            processHints=r.Flows.Values.Select(f=>new{ownerId=f.Owner,run=f.Run,segments=f.Segments,yawDeg=f.Direction,evidence=f.Evidence}),
            equipmentReview=r.ReviewFamilies.Select(f=>f.Json()),
            issues=r.Issues.Select(i=>new{id=i.Id,code=i.Code,summary=i.Detail==null?i.Code:i.Code+": "+i.Detail,
                severity=i.Severity,positionMm=axes.World(i.Position).XY,groupId=i.GroupId,svgSliceRelPath=paths.GetValueOrDefault(i.Id)})
        };
    }
}
