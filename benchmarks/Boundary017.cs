using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Tables;
using ACadSharp.Types.Units;
using CSMath;

namespace Cad2Vc;

// Synthetic only. Compile alongside engine sources with Cad2Vc.Spatial as StartupObject.
internal sealed partial class Spatial
{
    public static void Main()
    {
        int passed=0;
        void Check(bool ok,string name)
        {
            if(!ok)throw new InvalidDataException(name);
            passed++;
        }
        var doc=new CadDocument(ACadVersion.AC1027);
        doc.Header.InsUnits=UnitsType.Unitless;
        doc.Entities.Add(new Line(new XYZ(0,0,0),new XYZ(6000,0,0)));
        var noScale=new Decode().Extract(doc);
        Check(noScale.HasFatalLoss&&noScale.SuggestedUnits==null&&noScale.Edges.Count==0,"no evidence");
        for(int i=0;i<4;i++)doc.Entities.Add(new Arc{Center=new(i*2500,2500,0),Radius=900,EndAngle=Math.PI/2});
        var hint=new Decode().Extract(doc);
        Check(hint.SuggestedUnits=="mm"&&hint.HasFatalLoss&&hint.Edges.Count==0,"hint cannot authorize");
        Check(new Decode().Extract(doc,"cm").Edges[0].Length==60000,"explicit override");
        Check(Decode.Consensus(["in","in"])==null&&Decode.Consensus(["in","in","mm"])==null&&
            Decode.Consensus(["in","in","in"])=="in","dimension consensus");
        var untrusted=new Plan{InsUnits=4};
        untrusted.Info("PLOT_DPI_REVIEW");
        untrusted.Edges.Add(new(new(0,0),new(5000,0),"a"));
        untrusted.Edges.Add(new(new(0,180),new(5000,180),"b"));
        Check(new Spatial(untrusted).Run().Walls.Single().Status==Result.Preview,"plot metadata review only");
        var layer=new Layer("EXHIBIT-BOOTHS");
        doc.Layers.Add(layer);
        doc.Entities.Add(new Line(new XYZ(0,200,0),new XYZ(6000,200,0)){Layer=layer});
        var booth=new Decode().Extract(doc,"mm");
        Check(booth.Edges.Count==2&&new Spatial(booth).Run().Walls.Count==0,"overlay retained for clearance");
        foreach(var name in new[]{"A-CASE-2","A-FOOTPRINT","CABINETS","AREAS","CASEWORK"})
        {
            var overlay=new Layer(name);
            doc.Layers.Add(overlay);
            doc.Entities.Add(new Line(new XYZ(0,350,0),new XYZ(6000,350,0)){Layer=overlay});
        }
        var furnishing=new Decode().Extract(doc,"mm");
        Check(furnishing.NonWallIds.Count==6&&new Spatial(furnishing).Run().Walls.Count==0,
            "cabinet, area and projection overlays are not wall faces");
        const string mapper="An error occurred while assigning a property using mapper";
        var dpi=new ArgumentOutOfRangeException("value","The valid shade plot DPI values range from 100 to 2400.");
        Check(Decode.PlotSettingOnly(mapper,dpi)&&!Decode.PlotSettingOnly("entity",dpi)&&
            !Decode.PlotSettingOnly(mapper,new ArgumentOutOfRangeException("scale")),"narrow metadata exception");
        var scene=new CadDocument(ACadVersion.AC1027);
        scene.Header.InsUnits=UnitsType.Millimeters;
        var block=new BlockRecord("SOLID");
        scene.BlockRecords.Add(block);
        block.Entities.Add(new Line(new XYZ(0,0,0),new XYZ(1200,0,0)));
        scene.Entities.Add(new Insert(block){InsertPoint=new XYZ(0,0,1000)});
        Check(new Decode().Extract(scene).Loss.ContainsKey("NONPLANAR_INSERTS_ONLY"),"elevated scene");
        scene.Entities.Add(new Line(new XYZ(0,0,0),new XYZ(6000,0,0)));
        Check(new Decode().Extract(scene).Edges.Count==1,"keep mixed planar drawing");

        foreach(double angle in new[]{0d,.53,1.38})
        foreach(int sign in new[]{1,-1})
        {
            V u=V.Polar(angle),v=u.Left*sign;
            V P(double x,double y)=>new V(-10000,18000)+u*x+v*y;
            foreach(string mode in new[]{"room","ladder","solid","extra"})
            {
                var plan=new Plan{InsUnits=4,Review=true};
                V[] corners=[P(0,0),P(12000,0),P(12000,9000),P(0,9000)];
                for(int k=0;k<4;k++)
                {
                    if(mode=="ladder"&&k%2==1)continue;
                    var a=corners[k];var b=corners[(k+1)%4];
                    foreach(double offset in mode=="extra"?new[]{-380d,0,380,520}:new[]{-380d,0,380})
                    {
                        var n=(b-a).Unit.Left*offset;
                        string id="line"+plan.Edges.Count;
                        plan.Edges.Add(new(a+n,b+n,id));
                        if(offset==0&&mode!="solid")plan.Dashed.Add(id);
                    }
                }
                var result=new Spatial(plan).Run();
                var wide=result.Walls.Where(w=>w.SourceKind=="symmetric_section").ToArray();
                Check(mode=="room"?wide.Length==4&&wide.All(w=>w.Status==Result.Preview&&
                    Math.Abs(w.Edge.Width-760)<.01):wide.Length==0,"triple "+mode);
            }
            foreach(bool obstruction in new[]{false,true})
            {
                var plan=new Plan{InsUnits=4,Review=true};
                void LineAt(double x,double y,double x2,double y2,bool symbol=false)
                {
                    string id="s"+plan.Edges.Count;
                    plan.Edges.Add(new(P(x,y),P(x2,y2),id));
                    if(symbol){plan.OpeningLines.Add(id);plan.NonWallIds.Add(id);}
                }
                foreach(int y in new[]{0,-180})
                {
                    LineAt(-3000,y,0,y);
                    LineAt(950,y,3950,y);
                }
                LineAt(0,0,0,950,true);LineAt(40,0,40,950,true);LineAt(0,0,40,0,true);
                LineAt(0,0,0,-180,true);LineAt(950,0,950,-180,true);
                plan.Arcs.Add(new(P(0,0),950,P(950,0),P(0,950),"arc"));
                plan.OpeningLines.Add("arc");
                if(obstruction)LineAt(400,-400,400,500);
                var result=new Spatial(plan).Run();
                Check(obstruction?result.Openings.Count==0:result.Openings.Count==1&&
                    result.Openings[0].Center.Distance(P(475,-90))<.01&&plan.InfoCounts.ContainsKey("CORNER_SWING"),
                    "hinge and clearance");
            }
        }
        Console.WriteLine($"PASS {passed} synthetic cross-drawing checks");
    }
}
