using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Types.Units;
using CSMath;
using System.Text.Json;

namespace Cad2Vc;

internal static class Cad007Checks
{
    public static int Run()
    {
        int tests=0;
        void Check(bool ok,string label)
        {
            if(!ok) throw new InvalidDataException(label);
            Console.WriteLine($"PASS cad007 {label}");
            tests++;
        }
        static void Line(Plan p,V a,V b)=>p.Edges.Add(new(a,b,$"l{p.Edges.Count}"));
        static Plan Grid()
        {
            var p=new Plan{InsUnits=4};
            foreach(int x in new[]{0,7000,14000})
            foreach(int y in new[]{0,8000})
            {
                var c=new V(x,y);
                p.Sections.Add(new(c,590,590,0,"circle",$"inner{x}-{y}"));
                p.Sections.Add(new(c,1200,1200,0,"rect",$"outer{x}-{y}"));
            }
            return p;
        }
        static int Clashes(Result r)
        {
            using var json=JsonSerializer.SerializeToDocument(new Assembly3d(r).Run());
            return json.RootElement.GetProperty("threeDimensionalClashes").GetInt32();
        }
        var p=Grid();
        Line(p,new(-1500,-100),new(16000,-100));Line(p,new(-1500,100),new(16000,100));
        Line(p,new(16000,-100),new(-1500,-100));
        p.Filled.Add(new(new(-1500,0),new(16000,0),"fill",200));
        p.Filled.Add(new(new(16000,0),new(-1500,0),"fill2",200));
        var r=new Spatial(p).Run();
        Check(r.Columns.Count==6&&r.Columns.All(c=>c.Shape.Shape=="rect"&&c.Shape.Id.Split('+').Length==2),
            "concentric compound column preserves envelope and both source IDs");
        Check(r.Walls.Count==1&&r.Walls.Single().Sources.Length==4&&p.InfoCounts["EXACT_EDGE_DUPLICATE"]==1&&
            !r.Issues.Any(i=>i.Detail=="DUPLICATE_SOURCE"),"reversed duplicate stroke retained; coincident fills and strip merged");
        Check(r.Columns.Count(c=>c.Embedded)==3&&Clashes(r)==0&&r.PreviewPlanClear.Count==7,
            "grid columns cut real wall material, no overlap; certified owners");
        var obstructed=Grid();
        obstructed.Obstructions.Add(new("unknown",Hull.Corners(new(new(-5,-5),new(5,5)))));
        var blocked=new Spatial(obstructed).Run();
        Check(Clashes(blocked)==0&&blocked.PreviewPlanClear.Count==5&&blocked.Columns.All(c=>
            blocked.PreviewPlanClear.Contains(c.Id)==(c.Shape.Center!=default)),
            "one real obstacle holds exactly its individual preview owner");
        blocked.Warn("AMBIGUOUS_GEOMETRY",default,blocked.Columns[0].GroupId);
        var originalRedGroup=new Spatial(Grid()).Run();
        originalRedGroup.Warn("AMBIGUOUS_GEOMETRY",default,originalRedGroup.Columns[0].GroupId);
        Check(Clashes(originalRedGroup)==0&&originalRedGroup.PreviewPlanClear.Count==0&&originalRedGroup.StructuralPlanClear.Count==0&&
            Clashes(blocked)==0&&blocked.PreviewPlanClear.Count==5&&blocked.StructuralPlanClear.Count==5&&
            !blocked.StructuralPlanClear.Contains(blocked.Columns[0].Id),
            "group red blocks both owner maps, not an independently certified split group");
        var rotated=Grid();
        for(int i=0;i<rotated.Sections.Count;i++)
            if(rotated.Sections[i].Shape=="rect") rotated.Sections[i]=rotated.Sections[i] with {Yaw=45};
        rotated.Obstructions.Add(new("corner",Hull.Corners(new(new(695,-5),new(705,5)))));
        var rotationResult=new Spatial(rotated).Run();
        Check(rotationResult.Columns.Count==6&&rotationResult.Columns.All(c=>c.Status!="VERIFIED")&&
              Clashes(rotationResult)==0&&rotationResult.StructuralPlanClear.Count==5&&
              rotationResult.Columns.All(c=>rotationResult.StructuralPlanClear.Contains(c.Id)==(c.Shape.Center!=default)),
            "45-degree 1200 mm column corner blocks at 700 mm; local peers remain physically clear");
        var dependency=new Result(new Plan());
        dependency.Groups.Add(new("Gc","column_grid","",1,[],default,"VERIFIED"));
        dependency.Groups.Add(new("Ga","wall_partition","",1,[],default,"VERIFIED"));
        dependency.Groups.Add(new("Gb","wall_partition","",1,[],default,"VERIFIED"));
        dependency.Groups.Add(new("Gd","wall_partition","",1,[],default,"VERIFIED"));
        dependency.Columns.Add(new("C1","Gc",new(new(1500,0),600,600,0,"rect","column"),"VERIFIED",true));
        dependency.Walls.Add(new("W1","Ga",new(new(0,0),new(4300,0),"a",200),"wide_polyline",["a"],"VERIFIED"));
        dependency.Walls.Add(new("W2","Gb",new(new(5300,0),new(9300,0),"b",200),"wide_polyline",["b"],"VERIFIED"));
        dependency.Walls.Add(new("W3","Gd",new(new(0,6000),new(4300,6000),"d",200),"wide_polyline",["d"],"VERIFIED"));
        dependency.Openings.Add(new("O1","W1","swing_door",new(4800,0),1000,["a","b"],"VERIFIED",1000,0,2100,new(1,0),"W2"));
        dependency.Source.Obstructions.Add(new("unknown",Hull.Corners(new(new(1495,250),new(1505,260)))));
        Check(Clashes(dependency)==0&&dependency.StructuralPlanClear.SetEquals(new[]{"W3"})&&
            dependency.PreviewPlanClear.Count==0,
            "held cutter propagates to notched wall and aperture peer; evidence-thin clear item is manual only");
        var collision=Grid();
        collision.Sections.Add(new(new(620,0),500,500,0,"circle","separate"));
        collision.Edges.Add(new(new(25000,0),new(30000,0),"id-tie",180));
        collision.Edges.Add(new(new(25000,5000),new(30000,5000),"id-tie",180));
        Check(new Spatial(collision).Run().Issues.Any(i=>i.Detail=="DUPLICATE_SOURCE"),"true ID collision remains blocked");
        var doc=new CadDocument(ACadVersion.AC1027);
        doc.Header.InsUnits=UnitsType.Millimeters;
        foreach(int y in new[]{0,240})
        foreach(int x in new[]{0,4800})
            doc.Entities.Add(new Line(new XYZ(x,y,0),new XYZ(x+3800,y,0)));
        var arc=new LwPolyline();
        arc.Vertices.Add(new LwPolyline.Vertex{Location=new XY(4800,120),Bulge=Math.Tan(Math.PI/8)});
        arc.Vertices.Add(new LwPolyline.Vertex{Location=new XY(3800,1120)});
        doc.Entities.Add(arc);
        var door=new Spatial(new Decode().Extract(doc)).Run();
        Check(door.Openings.Count==1&&door.Openings[0].Width==1000,"quarter bulge decoded as measured hinge");
        doc.Entities.Add(new Line(new XYZ(4325,-200,0),new XYZ(4325,500,0)));
        Check(new Spatial(new Decode().Extract(doc)).Run().Openings.Count==0,"bulge cannot clear real obstruction");
        Plan Cell(bool transport,bool mark)
        {
            var cell=new Plan{InsUnits=4};
            V[] corners=[default,new(7200,0),new(7200,7200),new(0,7200)];
            for(int i=0;i<4;i++)
            {
                V a=corners[i],d=(corners[(i+1)%4]-a)*(1.0/4);
                for(int j=0;j<4;j++)Line(cell,a+d*j,a+d*(j+1));
            }
            cell.Devices.Add(new(new(1200,1200),new(4900,4800)));
            if(transport||mark)cell.Labels.Add(new(new(500,1000),false,mark,false,transport,"label"));
            return cell;
        }
        var ring=new Spatial(Cell(false,false)).Run();
        Result Gate(bool obstructed)
        {
            var cell=Cell(false,false);
            cell.Edges.RemoveAt(1); // exact 1800 mm virtual gap in one of 16 segments
            var a=new V(1800,0); var b=new V(3600,0);
            cell.Sections.Add(new(a,100,100,0,"rect","jamb0"));
            cell.Sections.Add(new(b,100,100,0,"rect","jamb1"));
            cell.Arcs.Add(new(a,1800,b,a+new V(0,1800),"swing"));
            if(obstructed) cell.Obstructions.Add(new("material",Hull.Corners(new(new(2690,-10),new(2710,10)))));
            var g=new Spatial(cell).Run();
            new Assembly3d(g).Run();
            return g;
        }
        var verifiedGate=Gate(false);
        var heldGate=Gate(true);
        var twin=Cell(false,false);
        var secondCorner=new V(7200,0);
        V[] extra=[secondCorner,new(14400,0),new(14400,7200),new(7200,7200)];
        for(int k=0;k<3;k++)
        for(int j=0;j<4;j++)
        {
            V a=extra[k],d=(extra[k+1]-a)*(1.0/4);
            Line(twin,a+d*j,a+d*(j+1));
        }
        twin.Devices.Add(new(new(8400,1200),new(12100,4800)));
        var shared=new Spatial(twin).Run();
        new Assembly3d(shared).Run();
        Check(ring.Fences.Count==16&&ring.Fences.All(f=>f.Status==Result.Preview)&&Clashes(ring)==0&&
            ring.PreviewPlanClear.Count==16&&
            verifiedGate.Fences.Count==15&&verifiedGate.Openings.Count==1&&verifiedGate.PreviewPlanClear.Count==15&&
            heldGate.Fences.Count==15&&heldGate.Openings.Count==0&&heldGate.Issues.Any(i=>i.Detail=="GATE_OBSTRUCTION")&&
            heldGate.IncompleteFenceRings.Count==1&&heldGate.PreviewPlanClear.Count==0&&heldGate.StructuralPlanClear.Count==0&&
            shared.Fences.Count==28&&shared.IncompleteFenceRings.Count==1&&shared.Fences.All(f=>
                shared.StructuralPlanClear.Contains(f.Id)==!shared.IncompleteFenceRings.Contains(f.GroupId)),
            "pitched ring certified; real gate retained; blocked gate/shared unclaimable panel withhold only unsafe ring");
        Check(new Spatial(Cell(true,false)).Run().Fences.Count==0&&new Spatial(Cell(false,true)).Run().Fences.Count==0,
            "conveyor and 5S labels veto modular outline");
        Check(EquipmentRecognition.Cad007Check(),"drilled profile, thin annotation, pallet AGV conflict, mirrored and hard obstructions");
        return tests;
    }
}
