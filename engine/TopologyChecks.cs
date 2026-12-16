using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using ACadSharp.Types.Units;
using CSMath;
using System.Diagnostics;

namespace Cad2Vc;

internal static class TopologyChecks
{
    public static void Run()
    {
        int total=0;
        void Check(bool ok,string name)
        {
            if(!ok) throw new InvalidDataException(name);
            Console.WriteLine($"PASS topology {name}");
            total++;
        }
        bool pressure=Environment.GetEnvironmentVariable("CAD2VC_PRESSURE")=="1";
        var timer=Stopwatch.StartNew();
        var drawing=new CadDocument(ACadVersion.AC1027);
        drawing.Header.InsUnits=UnitsType.Millimeters;
        var motor=new BlockRecord("INNER");
        var module=new BlockRecord("ASSEMBLY");
        drawing.BlockRecords.Add(motor);
        drawing.BlockRecords.Add(module);
        motor.Entities.Add(new Circle{Center=new(400,500,0),Radius=35});
        module.Entities.Add(new Insert(motor));
        int strokes=pressure?1500:20, copies=pressure?2050:4;
        for(int i=0;i<strokes;i++)
            module.Entities.Add(new Line(new XYZ(i,0,0),new XYZ(i,1050,0)));
        module.Entities.Add(new Line(new XYZ(0,0,0),new XYZ(1050,0,0)));
        module.Entities.Add(new Line(new XYZ(30,30,0),new XYZ(30,30,0)));
        module.Entities.Add(new Line(new XYZ(10,30,0),new XYZ(150,30,0)){IsInvisible=true});
        module.Entities.Add(new Arc{Center=new(600,80,0),Radius=25,StartAngle=0,EndAngle=.4});
        for(int i=0;i<copies;i++)
            drawing.Entities.Add(new Insert(module){InsertPoint=new XYZ(i%100*8500,i/100*7900,0)});
        var clipped=new Decode(true){BranchBudget=8}.Extract(drawing);
        Check(clipped.Loss.Count==0&&clipped.InfoCounts.GetValueOrDefault("EXPANSION_LIMIT")==copies&&
              clipped.DeviceOccurrences.Count==0&&clipped.Devices.Count==0&&clipped.Edges.Count==0&&
              clipped.IncompleteBranches.Count==copies,"truncated root INSERT cannot leak a partial device");
        // A real round-trip exercises the DWG reader, entity handles, nested
        // INSERTs and the logical expansion accounting. No customer file.
        using var dwg=new MemoryStream();
        DwgWriter.Write(dwg,drawing);
        using var read=new MemoryStream(dwg.ToArray(),false);
        var decoded=new Decode(true).Extract(DwgReader.Read(read));
        Check(decoded.Count>=copies*strokes && decoded.Loss.Count==0 &&
            decoded.InfoCounts.GetValueOrDefault("DENSE_LEAF_REUSED")==copies-1 &&
            decoded.InfoCounts.GetValueOrDefault("NESTED_DEVICE")==copies,"nested logical count and cache");
        Check(decoded.Devices.Count==copies&&decoded.DeviceOccurrences.Count==copies&&
              decoded.Edges.Count==0&&decoded.PeeledStrokes.Count==strokes+1&&
              decoded.DeviceOccurrences.All(o=>o.Exact&&o.Profile.Length>=strokes+16)&&
              decoded.DeviceOccurrences.Select(o=>o.Path).Distinct().Count()==copies,
              "one profile with circular hardware, independent identity and no leaked interiors");
        foreach(var code in new[]{"HIDDEN","DEGENERATE","OTHER_ARC"})
            Check(decoded.InfoCounts.GetValueOrDefault(code)==copies,code+" per instance");
        var clearance=new Clearance(decoded);
        Check(clearance.Blocked(new(8480,400),new(1,0),0,25,5)&&
              !clearance.Blocked(new(8480,400),new(1,0),0,15,5),"translated clearance uses material");
        Console.WriteLine($"nested entities={decoded.Count} islands={decoded.Devices.Count} cached={decoded.InfoCounts["CACHED_ENTITIES"]} ms={timer.ElapsedMilliseconds}");

        CadDocument OpeningWithArray(bool near,bool clip=false)
        {
            var doc=new CadDocument(ACadVersion.AC1027);
            doc.Header.InsUnits=UnitsType.Millimeters;
            var blocker=new BlockRecord("ARRAY");
            doc.BlockRecords.Add(blocker);
            blocker.Entities.Add(new Line(new XYZ(0,30,0),new XYZ(0,220,0)));
            foreach(int x in new[]{0,4800,30000})
            foreach(int y in new[]{0,240})
                doc.Entities.Add(new Line(new XYZ(x,y,0),new XYZ(x+3800,y,0)));
            doc.Entities.Add(new Arc{Center=new(3800,120,0),Radius=1000,StartAngle=0,EndAngle=Math.PI/2});
            var insert=new Insert(blocker){InsertPoint=new XYZ(near?4450:10900,0,0)};
            if(clip)
                insert.SpatialFilter=new ACadSharp.Objects.SpatialFilter();
            else
            {
                insert.ColumnSpacing=1500;
                insert.ColumnCount=2;
            }
            doc.Entities.Add(insert);
            return doc;
        }
        var nearArray=new Decode().Extract(OpeningWithArray(true));
        var nearRun=new Spatial(nearArray).Run();
        Check(nearArray.Loss.Count==0&&nearArray.Obstructions.Count==1&&nearRun.Openings.Count==0&&
              nearRun.Issues.Any(i=>i.Detail=="APERTURE_OBSTRUCTION")&&
              nearRun.Walls.Any(w=>w.Edge.Mid.X>30000&&w.Status=="VERIFIED"),
              "unsupported array holds local opening, distant measured wall survives");
        var farArray=new Spatial(new Decode().Extract(OpeningWithArray(false))).Run();
        Check(farArray.Openings.Single().Status=="VERIFIED","distant unresolved array does not hold independent door");
        var nearClip=new Spatial(new Decode().Extract(OpeningWithArray(true,true))).Run();
        Check(nearClip.Openings.Count==0&&nearClip.Issues.Any(i=>i.Detail=="APERTURE_OBSTRUCTION"),
              "unsupported clipped INSERT cannot certify a clear opening");
        var masked=OpeningWithArray(false);
        var wrapper=masked.BlockRecords.First(b=>b.Name=="ARRAY");
        var xref=new BlockRecord("SUBREFERENCE");
        masked.BlockRecords.Add(xref);
        xref.BlockEntity.XRefPath="missing-fixture-reference.dwg";
        wrapper.Entities.Add(new Insert(xref));
        Check(new Decode().Extract(masked).Loss.ContainsKey("UNRESOLVED_XREF"),"unsupported array cannot mask nested unresolved XREF");

        Plan ExhaustedTail(bool near,bool hasXref)
        {
            var doc=new CadDocument(ACadVersion.AC1027);
            doc.Header.InsUnits=UnitsType.Millimeters;
            foreach(int x in new[]{0,4800,30000})
            foreach(int y in new[]{0,240})
                doc.Entities.Add(new Line(new XYZ(x,y,0),new XYZ(x+3800,y,0)));
            doc.Entities.Add(new Arc{Center=new(3800,120,0),Radius=1000,StartAngle=0,EndAngle=Math.PI/2});
            var root=new BlockRecord("TRUNCATED");
            var tail=new BlockRecord("UNDECODED_TAIL");
            doc.BlockRecords.Add(root);
            doc.BlockRecords.Add(tail);
            root.Entities.Add(new TextEntity("THROWAWAY") {InsertPoint=new(0,0,0)});
            root.Entities.Add(new Insert(tail));
            double yLocal=near?20550:10000;
            tail.Entities.Add(new Line(new XYZ(-24985,yLocal,0),new XYZ(-24890,yLocal,0)));
            if(hasXref)
            {
                var hardDependency=new BlockRecord("TRUNCATED_XREF");
                doc.BlockRecords.Add(hardDependency);
                hardDependency.BlockEntity.XRefPath="missing-tail-fixture.dwg";
                tail.Entities.Add(new Insert(hardDependency));
            }
            doc.Entities.Add(new Insert(root){InsertPoint=new(25000,50000,0),Rotation=Math.PI/2,XScale=2});
            return new Decode(true){BranchBudget=2}.Extract(doc);
        }
        var nearTail=ExhaustedTail(true,false);
        var nearTailRun=new Spatial(nearTail).Run();
        Check(nearTail.InfoCounts.GetValueOrDefault("EXPANSION_LIMIT")==1&&nearTail.Loss.Count==0&&
              nearTail.Obstructions.Single().Bounds.Contains(new(4450,120))&&
              !nearTail.Obstructions.Single().Bounds.Contains(new(25000,50000))&&
              nearTail.IncompleteBranches.Single().Distance(new(4450,125))<.05&&
              nearTailRun.Openings.Count==0&&nearTailRun.Issues.Any(i=>i.Detail=="APERTURE_OBSTRUCTION")&&
              nearTailRun.Walls.Any(w=>w.Edge.Mid.X>30000&&w.Status=="VERIFIED"),
              "unread rotated tail blocks its actual aperture, not the distant INSERT anchor");
        var farTail=new Spatial(ExhaustedTail(false,false)).Run();
        Check(farTail.Openings.Single().Status=="VERIFIED"&&farTail.Source.Loss.Count==0,
              "bounded unread tail does not veto unrelated opening");
        var missingTail=ExhaustedTail(true,true);
        Check(missingTail.InfoCounts.GetValueOrDefault("EXPANSION_LIMIT")==1&&missingTail.Loss.ContainsKey("UNRESOLVED_XREF"),
              "expansion budget cannot hide XREF in an unread subtree");

        Plan DepthProbe(bool deepFirst)
        {
            var d=new CadDocument(ACadVersion.AC1027);
            d.Header.InsUnits=UnitsType.Millimeters;
            var bolt=new BlockRecord("BOLT");
            d.BlockRecords.Add(bolt);
            bolt.Entities.Add(new Circle{Center=new(200,200,0),Radius=30});
            var fixture=new BlockRecord("PARENT");
            d.BlockRecords.Add(fixture);
            fixture.Entities.Add(new Insert(bolt));
            for(int x=0;x<800;x+=45)
                fixture.Entities.Add(new Line(new XYZ(x,0,0),new XYZ(x,600,0)));
            BlockRecord chain=fixture;
            for(int i=0;i<23;i++)
            {
                var wrapper=new BlockRecord($"CHAIN{i}");
                d.BlockRecords.Add(wrapper);
                wrapper.Entities.Add(new Insert(chain));
                chain=wrapper;
            }
            var deep=new Insert(chain){InsertPoint=new(30000,0,0)};
            var shallow=new Insert(fixture);
            d.Entities.Add(deepFirst?deep:shallow);
            d.Entities.Add(deepFirst?shallow:deep);
            return new Decode(true).Extract(d);
        }
        var shallowFirst=DepthProbe(false);
        var deepFirst=DepthProbe(true);
        Check(shallowFirst.Loss.GetValueOrDefault("DEPTH_LIMIT")==1&&deepFirst.Loss.GetValueOrDefault("DEPTH_LIMIT")==1&&
              shallowFirst.Devices.Count==1&&deepFirst.Devices.Count==1&&
              shallowFirst.DeviceOccurrences.Count(o=>o.Exact)==1&&deepFirst.DeviceOccurrences.Count(o=>o.Exact)==1,
              "cache warm order cannot hide nested depth violation");

        var plain=new Plan();
        foreach(int x in new[]{0,4800})
        {
            foreach(int y in new[]{0,240}) plain.Edges.Add(new(new(x,y),new(x+3800,y),$"plate{x}-{y}"));
            int jamb=x==0?3800:4800;
            plain.Edges.Add(new(new(jamb,0),new(jamb,240),$"jamb{x}"));
        }
        var unmarked=new Spatial(plain).Run();
        Check(unmarked.Walls.Count==2&&unmarked.Openings.Count==0,"unmarked jamb gap remains empty; no invented swing");
        plain.Arcs.Add(new(new(3800,120),1000,new(4800,120),new(3800,1120),"hinge"));
        Check(new Spatial(plain).Run().Openings.Single().Status=="VERIFIED","swing without text retained");

        var p=new Plan{InsUnits=4};
        int id=0;
        void Line(V a,V b)=>p.Edges.Add(new(a,b,$"t{++id}"));
        void Rect(double x,double y,double w,double h)
        {
            Line(new(x,y),new(x+w,y));Line(new(x+w,y+h),new(x+w,y));
            Line(new(x,y+h),new(x+w,y+h));Line(new(x,y),new(x,y+h));
        }
        // The two support lines straddle the 4m partition. 0.72 degrees,
        // 240..245 mm, common support about 399 mm, no extrapolation.
        Line(new(3800,3900),new(4200,3900));
        Line(new(4200,4145),new(3800,4140));
        Line(new(3000,9000),new(9000,9000));
        Line(new(3000,9200),new(9000,9250)); // accumulated taper is too large
        Rect(18000,18000,6000,5000);
        p.Devices.Add(new(new(19000,19000),new(22000,21600)));
        foreach(V v in new V[]{new(18000,18000),new(20000,18000),new(22000,18000),new(24000,18000),new(24000,23000),new(18000,23000)})
            Rect(v.X-35,v.Y-35,70,70);
        foreach(double x in new[]{-12300.0,-5300})
        foreach(double y in new[]{2000.0,9600}) Rect(x,y,500,480);
        foreach(int x in new[]{34000,48000})
        {
            Rect(x,0,4100,3000);
            p.Labels.Add(new(new(x+1600,1600),false,x==34000,false,x==48000,"v"+x));
        }
        int distinct=pressure?600001:2100;
        for(int i=0;i<distinct;i++)
        {
            double y=32000+1500.0*i/distinct;
            Line(new(32000,y),new(34000,y));
        }
        var actual=new Spatial(p).Run();
        Check(actual.Issues.Any(i=>i.Detail=="LOCAL_DENSITY_CAP"&&i.GroupId!=null)&&
            actual.Issues.All(i=>i.Severity!="RED"||i.GroupId!=null)&&p.Loss.Count==0,
            "only overloaded tile is held");
        Check(actual.Walls.Count==1&&actual.Walls[0] is {Status:"VERIFIED"} wall &&
            Math.Abs(wall.Edge.Width-242.5)<.1 && wall.Edge.Mid.Distance(new(4000,4021.25))<2 &&
            wall.Edge.Length is >397 and <=400.1,"short cross-tile pier; taper and marked zones vetoed");
        Check(actual.Columns.Count==4 && actual.Columns.All(c=>c.Status=="VERIFIED"&&c.Shape.Width==500&&c.Shape.Depth==480),
            "four structural columns survive hot tile");
        Check(actual.Fences.Count==4 && actual.Fences.All(f=>f.Status=="VERIFIED"&&f.Edge.Mid.X>=18000&&f.Edge.Mid.X<=24000),
            "complete cross-tile device fence, no conveyor fence");
        Console.WriteLine($"PASS topology={total} hotEdges={distinct} ms={timer.ElapsedMilliseconds} peakBytes={Process.GetCurrentProcess().PeakWorkingSet64}");
    }
}
