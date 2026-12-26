using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using ACadSharp.Types.Units;
using CSMath;

namespace Cad2Vc;

internal static class Checks
{
    public static int Run()
    {
        int count=0;
        void Assert(bool condition,string label)
        {
            if(!condition) throw new InvalidDataException(label);
            Console.WriteLine($"PASS {label}");
            count++;
        }
        void Line(Plan p,V a,V b)=>p.Edges.Add(new(a,b,$"s{p.Edges.Count}"));
        void Rect(Plan p,double x,double y,double w,double h)
        {
            Line(p,new(x,y),new(x+w,y)); Line(p,new(x+w,y+h),new(x+w,y));
            Line(p,new(x,y+h),new(x+w,y+h)); Line(p,new(x,y),new(x,y+h));
        }
        foreach(double mm in new[]{120,200,240,350})
        {
            Plan p=new();
            V origin=new(5234321,-1948284), d=V.Polar(.437), n=d.Left*mm;
            Line(p,origin,origin+d*9000); Line(p,origin+n+d*6500,origin+n+d*500);
            var axis=new Spatial(p).Run().Walls.Single().Edge;
            Assert(Math.Abs(axis.Width-mm)<1e-5 && axis.A.Distance(origin+d*500+n*.5)<.01&&Math.Abs(axis.Length-6000)<.01,$"reverse pair {mm}");
        }
        Plan room=new();
        Rect(room,0,0,9000,5000); Line(room,new(4100,0),new(4100,5000));
        room.Labels.Add(new(new(100,100),true,false,false,false,"room"));
        room.Labels.Add(new(new(6000,100),false,true,false,false,"aisle"));
        var office=new Spatial(room).Run();
        Assert(office.Walls.Count==4 && office.Walls.All(s=>s.Edge.Mid.X<=4100),"split T and exclude aisle");
        Plan grid=new();
        V u=V.Polar(.41);
        for(int i=0;i<3;i++)
        for(int j=0;j<4;j++)
        {
            grid.Sections.Add(new(u*(6200*i)+u.Left*(7900*j),500,500,0,"circle",$"s{i}-{j}"));
            grid.Sections.Add(new(new(50000+i*1400,j*1200),250,250,0,"circle",$"r{i}-{j}"));
        }
        var cols=new Spatial(grid).Run().Columns;
        Assert(cols.Count==12 && cols.All(c=>c.Shape.Width==500),"rotated lattice rejects rack");
        Plan cell=new();
        Rect(cell,0,0,6000,5200);
        cell.Devices.Add(new(new(1300,1250),new(4950,4100)));
        foreach(var v in new V[]{new(0,0),new(6000,0),new(6000,5200),new(0,5200)})
            cell.Sections.Add(new(v,60,60,0,"circle","post"));
        var barrier=new Spatial(cell).Run();
        Assert(barrier.Fences.Count==4&&barrier.Fences.Sum(f=>(f.First?1:0)+(f.Last?1:0))==4,"perimeter and post dedup");
        cell.Labels.Add(new(new(1000,1000),false,false,false,true,"conveyor"));
        Assert(new Spatial(cell).Run().Fences.Count==0,"transport veto");
        Plan door=new();
        foreach(double y in new[]{0,240})
        {
            Line(door,new(0,y),new(4000,y)); Line(door,new(4900,y),new(8500,y));
        }
        Assert(new Spatial(door).Run().Openings.Count==0,"gap alone not a door");
        door.Arcs.Add(new(new(4000,120),900,new(4900,120),new(4000,1020),"a"));
        var opening=new Spatial(door).Run().Openings.Single();
        Assert(opening.Width==900 && opening.Center==new V(4450,120),"swing witness preserves opening");
        Plan ambiguous=new();
        for(int i=0;i<3;i++) Line(ambiguous,new(0,i*180),new(10000,i*180));
        Assert(new Spatial(ambiguous).Run().Walls.Count==0,"no arbitrary triple-rail wall");
        Plan mixed=new();
        for(int i=-1;i<=1;i++)
        for(int j=-1;j<=1;j++)
            mixed.Sections.Add(new(new(4700*i+650*j,6200*j),440,440,0,i==0&&j==0?"circle":"rect",$"x{i}-{j}"));
        Assert(new Spatial(mixed).Run().Columns.Count==9,"mixed-profile lattice");
        door.Sections.Add(new(new(6800,120),410,380,0,"rect","col"));
        Assert(new Spatial(door).Run().Columns.Single().Embedded,"embedded wall section");
        Plan nested=new();
        Rect(nested,0,0,20000,18000); Rect(nested,4000,3000,8000,4500);
        nested.Labels.Add(new(new(5000,4000),false,true,false,false,"m"));
        nested.Labels.Add(new(new(1600,9000),true,false,false,false,"b"));
        var envelope=new Spatial(nested).Run();
        Assert(envelope.Walls.Count==4 && envelope.Walls.All(w=>w.Edge.Length>17000),"nested mark assigned only once");
        Assert(envelope.Walls.Sum(w=>Math.Abs(w.Edge.Length-20200)<1?1:0)==2
            && envelope.Walls.Sum(w=>Math.Abs(w.Edge.Length-17800)<1?1:0)==2,"L-end caps");
        var native=new CadDocument(ACadVersion.AC1027);
        native.Header.InsUnits=UnitsType.Meters;
        var block=new BlockRecord("SUB");
        native.BlockRecords.Add(block);
        block.BlockEntity.BasePoint=new XYZ(1,2,0);
        block.Entities.Add(new Line(new XYZ(1,2,0),new XYZ(8,2,0)));
        block.Entities.Add(new Line(new XYZ(2,2.2,0),new XYZ(8,2.2,0)));
        native.Entities.Add(new Insert(block){InsertPoint=new XYZ(10,9,0),Rotation=Math.PI/2});
        var nativeResult=new Spatial(new Decode().Extract(native)).Run();
        var refEdge=nativeResult.Walls.Single().Edge;
        Assert(refEdge.A.Distance(new(9900,10000))<.001&&refEdge.B.Distance(new(9900,16000))<.001,
            "metre INSERT rotation and base point");
        foreach(string ext in new[]{"dwg","dxf"})
        {
            using var buf=new MemoryStream();
            if(ext=="dwg") DwgWriter.Write(buf,native);
            else DxfWriter.Write(buf,native);
            using var read=new MemoryStream(buf.ToArray());
            CadDocument copy=ext=="dwg"?DwgReader.Read(read):DxfReader.Read(read);
            var decoded=new Spatial(new Decode().Extract(copy)).Run();
            var segment=decoded.Walls.Single().Edge;
            Assert(segment.A.Distance(refEdge.A)<.001&&segment.B.Distance(refEdge.B)<.001,ext+" native round-trip");
        }
        var rackBlock=new BlockRecord("LEAF");
        native.BlockRecords.Add(rackBlock);
        void RackLoop(double x,double y,double dx,double dy)
        {
            var loop=new LwPolyline {IsClosed=true};
            foreach(var pt in new XY[]{new(x,y),new(x+dx,y),new(x+dx,y+dy),new(x,y+dy)})
                loop.Vertices.Add(new LwPolyline.Vertex{Location=pt});
            rackBlock.Entities.Add(loop);
        }
        RackLoop(0,0,7,2);
        for(int col=0;col<4;col++)
        for(int row=0;row<2;row++) RackLoop(2*col+.1,1.5*row+.1,.25,.25);
        native.Entities.Add(new Insert(rackBlock){InsertPoint=new XYZ(24,18,0)});
        native.Entities.Add(new Insert(rackBlock){InsertPoint=new XYZ(24,20.24,0)});
        var rackPlan=new Decode().Extract(native);
        Assert(rackPlan.Devices.Count==2 && new Spatial(rackPlan).Run().Walls.Count==1,"rack leafs do not form phantom aisle walls");
        native.Header.InsUnits=UnitsType.Unitless;
        var noUnits=new Decode().Extract(native);
        Assert(noUnits.Edges.Count==0&&noUnits.Loss.ContainsKey("UNKNOWN_UNITS"),"do not invent units");
        native.Header.InsUnits=UnitsType.Meters;
        block.BlockEntity.XRefPath="dependency";
        var unresolved=new Decode().Extract(native);
        Assert(unresolved.Edges.Count==0&&unresolved.Loss.ContainsKey("UNRESOLVED_XREF"),"xref abstain");
        var transport=new CadDocument(ACadVersion.AC1027);
        transport.Header.InsUnits=UnitsType.Millimeters;
        var module=new BlockRecord("MACHINE");
        transport.BlockRecords.Add(module);
        for(int x=1200;x<5000;x+=280) module.Entities.Add(new Line(new XYZ(x,1050,0),new XYZ(x,2150,0)));
        module.Entities.Add(new TextEntity("输送线"){InsertPoint=new XYZ(2850,1600,0)});
        transport.Entities.Add(new Insert(module));
        XYZ[] points=[new(0,0,0),new(6200,0,0),new(6200,4700,0),new(0,4700,0)];
        for(int i=0;i<4;i++)
        {
            transport.Entities.Add(new Line(points[i],points[(i+1)%4]));
            transport.Entities.Add(new Circle{Center=points[i],Radius=45});
        }
        var peeled=new Decode().Extract(transport);
        Assert(peeled.Devices.Count==1 && peeled.Labels.Count==0 &&
            new Spatial(peeled).Run().Fences.Count==4,"leaf transport annotation cannot veto safety fence");

        var cliRoot=Path.Combine(AppContext.BaseDirectory,"qa-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(cliRoot);
        string drawing=Path.Combine(cliRoot,"source.dxf");
        string good=Path.Combine(cliRoot,"good");
        string output=Path.Combine(good,"b.json");
        string svg=Path.Combine(good,"slices");
        string sibling=Path.Combine(good,"..","escape");
        int Launch(string target)=>Program.Main(["recognize","--input",drawing,"--output",output,"--svg-dir",target]);
        try
        {
            DxfWriter.Write(drawing,transport);
            Assert(Launch(sibling)==2&&!Directory.Exists(good)&&!Directory.Exists(sibling),"CLI rejects sibling before any output");
            if(OperatingSystem.IsWindows())
            {
                Assert(Launch("C:relative")==2&&!Directory.Exists(good),"CLI rejects drive-relative historical path");
                Assert(Launch(@"\rooted-without-drive")==2&&!Directory.Exists(good),"CLI rejects root without drive");
            }
            Assert(Launch(svg)==0&&File.Exists(output)&&Directory.EnumerateFiles(svg,"*.svg").Any(),"CLI emits only contained slices");
            using var bs=System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(output));
            foreach(var group in bs.RootElement.GetProperty("groups").EnumerateArray())
            {
                var rel=group.GetProperty("svgSliceRelPath").GetString()!;
                if(!rel.StartsWith("slices/",StringComparison.Ordinal)||!File.Exists(Path.Combine(good,rel)))
                    throw new InvalidDataException();
            }
        }
        finally
        {
            if(Directory.Exists(svg))
            {
                foreach(var s in Directory.EnumerateFiles(svg,"*.svg")) File.Delete(s);
                Directory.Delete(svg);
            }
            File.Delete(output);
            if(Directory.Exists(good)) Directory.Delete(good);
            File.Delete(drawing);
            Directory.Delete(cliRoot);
        }
        Assert(Fills.Selftest(),"solid/hatch measured wall extraction");
        Plan valid=new();
        Line(valid,new(13000,0),new(22000,0)); Line(valid,new(14000,240),new(21000,240));
        var signed=new Spatial(valid).Run();
        Assert(signed.Walls.Single().Status=="VERIFIED"&&signed.Groups.Single().Status=="VERIFIED","clean measured wall commits");
        valid.Miss("UNRESOLVED_XREF");
        Assert(new Spatial(valid).Run().Walls.Single().Status==Result.Preview,"global loss blocks measured wall");
        var h=Sections.H(new V[]{new(0,0),new(480,0),new(480,60),new(280,60),new(280,340),new(480,340),
            new(480,400),new(0,400),new(0,340),new(200,340),new(200,60),new(0,60)}.Select(v=>
                new V(4500,-6700)+V.Polar(.61)*v.X+V.Polar(.61).Left*v.Y).ToArray(),"h");
        Assert(h is {Shape:"h_steel"}&&Math.Abs(h.Width-480)<1e-6&&Math.Abs(h.Yaw-.61*180/Math.PI)<1e-6,"rotated closed H profile");
        foreach(var kind in new[]{"rolling_door","sliding_door","open_passage","window","light_curtain","conveyor_pass_through"})
        {
            var aperture=new Plan();
            foreach(double y in new[]{0,240})
            {
                Line(aperture,new(0,y),new(3800,y)); Line(aperture,new(5100,y),new(9400,y));
            }
            Line(aperture,new(3800,0),new(3800,240)); Line(aperture,new(5100,0),new(5100,240));
            var at=new V(4450,120);
            bool window=kind=="window";
            if(window)
            {
                Line(aperture,new(3800,70),new(5100,70)); Line(aperture,new(3800,170),new(5100,170));
            }
            aperture.Labels.Add(new(at,false,false,false,false,"typed",kind,window?950:0));
            var p=new Spatial(aperture).Run();
            Assert(p.Openings.Single().Status=="VERIFIED"&&p.Openings.Single().Sill==(window?950:0)&&
                p.Openings.Single().Width==1300,kind+" independent jamb proof");
            Line(aperture,new(4430,-30),new(4430,250));
            Assert(new Spatial(aperture).Run().Openings.Count==0,kind+" rejects occupied gap");
        }
        V across=V.Polar(.7), side=across.Left;
        var exact=new Plan();
        var near=new Seg(across*300+side*150,across*700+side*150,"near",50);
        exact.Filled.Add(near);
        Assert(!new Clearance(exact).Blocked(default,across,0,1000,60),"oblique nearby AABB is not a physical obstruction");
        exact.Filled.Add(new(across*450-side*190,across*450+side*190,"fill-cross",90));
        Assert(new Clearance(exact).Blocked(default,across,0,1000,60),"filled wall blocks aperture");
        var shortPart=new Plan();
        shortPart.Edges.Add(new(new(900,-10),new(900,10),"short"));
        Assert(new Clearance(shortPart).Blocked(default,new(1,0),65,1100,70),"short stroke blocks safety aperture");
        var revealed=new Plan();
        revealed.PeeledSections.Add(new(new(460,20),260,260,0,"circle","device-leaf"));
        Assert(new Clearance(revealed).Blocked(default,new(1,0),0,1300,110),"peeled section remains physical evidence");
        var jamb=new Plan();
        jamb.Edges.Add(new(new(0,-150),new(0,150),"jamb",200));
        Assert(new Clearance(jamb).Blocked(default,new(1,0),0,1300,150),"thick jamb is not exempted");
        var island=new Plan();
        island.Obstructions.Add(new("small-polygon",[new(350,-100),new(620,-100),new(620,100),new(350,100)]));
        Assert(new Clearance(island).Blocked(default,new(1,0),65,1175,65),"exact compact SOLID blocks safety gate");
        count+=Assembly3d.Check();
        Assert(EquipmentRecognition.Check(),"equipment mapping and offline fallback");
        TopologyChecks.Run();
        int extra=Cad007Checks.Run()+Cad007LostChecks.Run();
        Console.WriteLine($"PASS cad007={extra}");
        int cad008=Cad008WallColumnChecks.Run()+Cad008FenceChecks.Run()+Cad008EquipmentChecks.Run();
        Console.WriteLine($"PASS cad008={cad008}");
        int ownership=OwnershipChecks.Run();
        Console.WriteLine($"PASS ownership={ownership}");
        int cad009=ownership+SwingChecks.Run()+NetworkChecks.Run()+Assembly3d.CheckDimensions()
                       +DividerChecks.Run()+ReviewChecks.Run()+Assembly3d.CheckColumnCuts()+FootprintChecks.Run()
                       +Spatial.CheckJunctionCells()+Assembly3d.CheckFenceStations()+Assembly3d.CheckColumnJambs();
        Console.WriteLine($"PASS cad009={cad009}");
        Console.WriteLine($"PASS cad010={Spatial.CheckPerimeter()}");
        Console.WriteLine($"PASS cad011={SemanticNet.CheckSemantic()}");
        Console.WriteLine($"PASS cad012={Spatial.CheckJointPlacement()}");
        Console.WriteLine($"PASS cad013={Spatial.CheckSurvey()}");
        Console.WriteLine($"PASS cad015={RouteChecks.Run()}");
        Console.WriteLine($"PASS cad014={MachineChecks.Run()}");
        Console.WriteLine($"PASS total={count}");
        return 0;
    }
}
