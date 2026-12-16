using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Tables;
using ACadSharp.Types.Units;
using CSMath;
using System.Text.Json;

namespace Cad2Vc;

internal static class Cad008FenceChecks
{
    public static int Run()
    {
        int tests=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidDataException(label);
            Console.WriteLine($"PASS cad008 {label}");tests++;
        }
        static Plan Cell(bool pattern=true,double gap=175)
        {
            Plan p=new(){InsUnits=4};
            V[] corners=[default,new(7200,0),new(7200,6200),new(0,6200)];
            for(int i=0;i<4;i++)
            {
                string id=$"edge{i}";
                p.Edges.Add(new(corners[i],corners[(i+1)%4],id));
                if(pattern)p.Dashed.Add(id);
            }
            p.Devices.Add(new(new(gap,550),new(2750,3950)));
            p.Devices.Add(new(new(3700,650),new(6250,4700)));
            return p;
        }
        var dashed=new Spatial(Cell()).Run();
        Check(dashed.Fences.Count==4&&dashed.Groups.Any(g=>g.Evidence.Contains("dashed_perimeter")),
            "two separated stations with 175 mm minimum offset and two-axis broken-line perimeter");
        var plain=Cell(false);
        var solo=Cell();solo.Devices.RemoveAt(1);
        Check(new Spatial(plain).Run().Fences.Count==0&&new Spatial(solo).Run().Fences.Count==0&&
              new Spatial(Cell(gap:149)).Run().Fences.Count==0,"bare box, isolated dash and 149 mm machine frame abstain");
        var crossing=Cell();
        crossing.Devices.Add(new(new(-1500,1050),new(500,2450)));
        var outsideTooClose=Cell();
        outsideTooClose.Devices.Add(new(new(-1500,1050),new(-149,2450)));
        var outsideClear=Cell();
        outsideClear.Devices.Add(new(new(-1500,1050),new(-151,2450)));
        Check(new Spatial(crossing).Run().Fences.Count==0&&
            new Spatial(outsideTooClose).Run().Fences.Count==0&&
            new Spatial(outsideClear).Run().Fences.Count==4,
            "outside-centred hull crossing and 149 mm veto, 151 mm clear");
        // A box intersecting the perimeter AABB is not sufficient to
        // veto the real rail when its convex footprint stays clear.
        var corner=Cell();
        var box=new Box(new(-1100,-1100),new(600,600));
        corner.Devices.Add(box);
        corner.DeviceFootprints[box]=[new(-1100,-1100),new(600,-1100),new(600,-500),new(-500,600),new(-1100,600)];
        Check(new Spatial(corner).Run().Fences.Count==0,"off-centre convex hull crossing is still a veto");
        var clearCorner=Cell();
        clearCorner.Devices.Add(box);
        clearCorner.DeviceFootprints[box]=[new(-1100,-1100),new(600,-1100),new(600,-950),new(-950,600),new(-1100,600)];
        Check(new Spatial(clearCorner).Run().Fences.Count==4,
            "overlapping AABB alone does not veto nonintersecting convex hull");
        foreach(bool belt in new[]{true,false})
        {
            var blocked=Cell();
            blocked.Labels.Add(new(new(300,1200),false,!belt,false,belt,"floor"));
            Check(new Spatial(blocked).Run().Fences.Count==0,belt?"transport veto":"5S veto");
        }
        var ticks=Cell(false);
        for(int i=1;i<=4;i++)
        {
            ticks.Edges.Add(new(new(900*i,-50),new(900*i,50),$"x{i}"));
            ticks.Edges.Add(new(new(-50,900*i),new(50,900*i),$"y{i}"));
        }
        var cadence=new Spatial(ticks).Run();
        Check(cadence.Fences.Count==4&&cadence.Fences.All(f=>f.Status==Result.Preview)&&
            cadence.Groups.Any(g=>g.Evidence.Contains("perimeter_cadence")),"cross-tick cadence stays preview");
        var doc=new CadDocument(ACadVersion.AC1027);
        doc.Header.InsUnits=UnitsType.Millimeters;
        var module=new BlockRecord("CELL_A");
        doc.BlockRecords.Add(module);
        for(int i=0;i<14;i++)module.Entities.Add(new Line(new XYZ(100*i,0,0),new XYZ(100*i,1000,0)));
        module.Entities.Add(new Circle{Center=new XYZ(200,200,0),Radius=45});
        module.Entities.Add(new Circle{Center=new XYZ(-300,0,0),Radius=45});
        foreach(int x in new[]{0,8000})
            doc.Entities.Add(new Insert(module){InsertPoint=new XYZ(x,0,0),Rotation=Math.PI/2});
        var replay=new Decode().Extract(doc);
        Check(replay.LeafCopies.Count==1&&replay.Terminals.Count==2&&
            replay.Terminals.Select(t=>t.Id).Distinct().Count()==2&&
            replay.Terminals.Any(t=>t.Center.Distance(new(8000,-300))<.001),
            "cache replays transformed terminal once, not an internal bolt");
        var linetype=new LineType("CAD008_TEST_DASH");
        linetype.AddSegment(new LineType.Segment{Length=15});
        linetype.AddSegment(new LineType.Segment{Length=-5});
        doc.LineTypes.Add(linetype);
        var layer=new Layer("CELL_B"){LineType=linetype};
        doc.Layers.Add(layer);
        doc.Entities.Add(new Line(new XYZ(11000,0,0),new XYZ(14000,0,0)){Layer=layer});
        doc.Entities.Add(new Line(new XYZ(11000,10,0),new XYZ(14000,10,0)){LineType=linetype});
        doc.Entities.Add(new Line(new XYZ(11000,20,0),new XYZ(14000,20,0)){Layer=layer,LineType=LineType.Continuous});
        Check(new Decode().Extract(doc).Dashed.Count==2,"entity, layer dash inheritance and continuous override");
        var zero=doc.Layers.Single(t=>t.Name=="0");
        zero.LineType=linetype;
        var continuous=new Layer("CAD008_TEST_CONTINUOUS"){LineType=LineType.Continuous};
        doc.Layers.Add(continuous);
        var railSet=new BlockRecord("CAD008_NESTED_STYLE");
        doc.BlockRecords.Add(railSet);
        railSet.Entities.Add(new Line(new XYZ(0,0,0),new XYZ(2000,0,0)){Layer=zero,LineType=LineType.ByLayer});
        doc.Entities.Add(new Insert(railSet){Layer=continuous,InsertPoint=new XYZ(20000,0,0)});
        doc.Entities.Add(new Insert(railSet){Layer=layer,InsertPoint=new XYZ(24000,0,0)});
        var styled=new Decode().Extract(doc);
        var solidRail=styled.Edges.Single(s=>s.A.X==20000);
        var dashRail=styled.Edges.Single(s=>s.A.X==24000);
        Check(!styled.Dashed.Contains(solidRail.Id)&&styled.Dashed.Contains(dashRail.Id),
            "nested layer 0 inherits false Continuous and true dash independently");

        static Plan Wall()
        {
            Plan p=new(){InsUnits=4};
            foreach(int x in new[]{0,4800})
            foreach(int y in new[]{0,240})
                p.Edges.Add(new(new(x,y),new(x+3800,y),$"w{x}:{y}"));
            return p;
        }
        var pair=Wall();
        pair.Arcs.Add(new(new(3800,120),500,new(4300,120),new(3800,620),"left"));
        Check(new Spatial(pair).Run().Openings.Count==0,"lone half arc abstains");
        pair.Arcs.Add(new(new(4800,120),500,new(4800,620),new(4300,120),"right"));
        var door=new Spatial(pair).Run().Openings.Single();
        Check(door.Width==1000&&door.Sources.Contains("left")&&door.Sources.Contains("right"),
            "paired 90-degree leaves meet at midpoint");
        pair.PeeledStrokes.Add(new(new(4200,0),new(4200,270),"hidden"));
        Check(new Spatial(pair).Run().Openings.Count==0,"peeled obstruction vetoes twin door");
        var frame=Wall();
        frame.Arcs.Add(new(new(3840,120),920,new(4760,120),new(3840,1040),"leaf"));
        Check(new Spatial(frame).Run().Openings.Count==0,"short radius alone cannot invent a frame");
        foreach(int x in new[]{3840,4760})frame.Edges.Add(new(new(x,0),new(x,240),$"j{x}"));
        var framed=new Spatial(frame).Run().Openings.Single();
        Check(framed.Width==920&&framed.Gross==1000&&framed.Sources.Contains("j3840")&&framed.Sources.Contains("j4760"),
            "two real 40 mm returns: gross 1000, clear 920");
        var asym=Wall();
        // Both throws measured, unequal 40 and 90 mm offsets;
        // the midpoint of NET is 4275, not the GROSS midpoint 4300.
        asym.Arcs.Add(new(new(3840,120),870,new(4710,120),new(3840,990),"leaf-asym"));
        foreach(int x in new[]{3840,4710})asym.Edges.Add(new(new(x,0),new(x,240),$"k{x}"));
        var measured=new Spatial(asym).Run();
        var opening=measured.Openings.Single();
        var grossSpan=asym.MeasuredFramedOpenings[opening.Id];
        Check(opening.Center.Distance(new(4275,120))<1e-6&&opening.Width==870&&opening.Gross==1000&&
            Math.Min(grossSpan.HostEnd.X,grossSpan.PeerEnd.X)==3800&&
            Math.Max(grossSpan.HostEnd.X,grossSpan.PeerEnd.X)==4800,
            "asymmetric frame separates physical host ends and clear-width midpoint");
        using(var doc3d=JsonSerializer.SerializeToDocument(new Assembly3d(measured).Run()))
        {
            static (double lo,double hi) Along(JsonElement row)
            {
                var x=row.GetProperty("polygonMm").EnumerateArray().Select(v=>v[0].GetDouble()).ToArray();
                return(x.Min(),x.Max());
            }
            var j=doc3d.RootElement;
            var lintel=j.GetProperty("volumes").EnumerateArray().Single(v=>v.GetProperty("role").GetString()=="lintel");
            var aperture=j.GetProperty("apertures").EnumerateArray().Single();
            Check(Along(lintel)==(3800,4800)&&Along(aperture)==(3840,4710)&&
                j.GetProperty("apertureIntrusions").GetArrayLength()==0,
                "gross lintel seats on both walls; net 3D void stays unchanged");
        }
        var blockedFrame=Wall();
        blockedFrame.Arcs.Add(new(new(3840,120),870,new(4710,120),new(3840,990),"leaf-asym"));
        foreach(int x in new[]{3840,4710,4100})blockedFrame.Edges.Add(new(new(x,0),new(x,240),$"k{x}"));
        Check(new Spatial(blockedFrame).Run().Openings.Count==0&&blockedFrame.MeasuredFramedOpenings.Count==0,
            "obstructed framed opening does not leave a 3D lintel span");
        return tests;
    }
}
