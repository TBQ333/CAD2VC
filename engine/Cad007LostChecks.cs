using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Tables;
using ACadSharp.Types.Units;
using CSMath;

namespace Cad2Vc;

internal static class Cad007LostChecks
{
    public static int Run()
    {
        int tests=0;
        void Check(bool ok,string label)
        {
            if(!ok) throw new InvalidDataException(label);
            Console.WriteLine($"PASS cad007 lost {label}");
            tests++;
        }

        static CadDocument Plant()
        {
            var doc=new CadDocument(ACadVersion.AC1027);
            doc.Header.InsUnits=UnitsType.Millimeters;
            foreach(int x in new[]{0,4800,30000})
            foreach(int y in new[]{0,240})
                doc.Entities.Add(new Line(new XYZ(x,y,0),new XYZ(x+3800,y,0)));
            doc.Entities.Add(new Arc{Center=new(3800,120,0),Radius=1000,StartAngle=0,EndAngle=Math.PI/2});
            return doc;
        }
        static BlockRecord Frame(CadDocument doc,bool blocker,bool missing=false)
        {
            var root=new BlockRecord("FIXTURE-SHEET");
            var child=new BlockRecord("FIXTURE-SHEET-CONTENT");
            doc.BlockRecords.Add(root);
            doc.BlockRecords.Add(child);
            root.Entities.Add(new Insert(child));
            XYZ[] corner=[new(-10000,-20000,0),new(840000,-20000,0),new(840000,143000,0),new(-10000,143000,0)];
            for(int i=0;i<corner.Length;i++)
                child.Entities.Add(new Line(corner[i],corner[(i+1)%corner.Length]));
            if(blocker) child.Entities.Add(new Line(new XYZ(4450,25,0),new XYZ(4450,220,0)));
            child.Entities.Add(new TextEntity("FIXTURE ANNOTATION"){InsertPoint=new(0,0,0),Height=14000});
            if(missing)
            {
                var xref=new BlockRecord("FIXTURE-EXTERNAL");
                doc.BlockRecords.Add(xref);
                xref.BlockEntity.XRefPath="absent-synthetic-reference.dwg";
                child.Entities.Add(new Insert(xref){InsertPoint=new(700000,80000,0)});
            }
            return root;
        }
        static Result Evaluate(bool blocker,XY[]? boundary=null,bool enabled=true, bool missing=false)
        {
            var doc=Plant();
            var root=Frame(doc,blocker,missing);
            doc.Entities.Add(new Insert(root){SpatialFilter=new ACadSharp.Objects.SpatialFilter{
                DisplayBoundary=enabled,Normal=XYZ.AxisZ,Origin=default,BoundaryPoints=boundary?.ToList()??[]}});
            return new Spatial(new Decode().Extract(doc)).Run();
        }
        static bool FarWall(Result r)=>r.Walls.Any(w=>w.Edge.Mid.X>30000&&w.Status=="VERIFIED");

        var outline=Evaluate(false);
        Check(!outline.Source.HasFatalLoss&&outline.Source.InfoCounts.GetValueOrDefault("LOCAL_INSERT_GEOMETRY")==1&&
              outline.Source.Obstructions.Count>4&&outline.Source.Obstructions.Max(o=>o.Bounds.Size.X)<1100&&
              outline.Openings.Single().Status=="VERIFIED"&&FarWall(outline),
              "plant-sized empty sheet frame never creates filled factory box");

        var inner=Evaluate(true);
        Check(!inner.Source.HasFatalLoss&&inner.Openings.Count==0&&FarWall(inner)&&
              inner.Issues.Any(i=>i.Detail=="APERTURE_OBSTRUCTION"),
              "same plant-sized wrapper retains actual blocking tail but keeps remote wall");

        var outside=Evaluate(true,[new(60000,10000),new(90000,20000)]);
        Check(!outside.Source.HasFatalLoss&&outside.Source.Obstructions.Count==0&&
              outside.Openings.Single().Status=="VERIFIED"&&FarWall(outside),
              "regular noninverted XCLIP discards only material outside its visible window");

        var inside=Evaluate(true,[new(4400,0),new(4500,240)]);
        Check(!inside.Source.HasFatalLoss&&inside.Source.Obstructions.Count==1&&
              inside.Openings.Count==0&&FarWall(inside)&&inside.Issues.Any(i=>i.Detail=="APERTURE_OBSTRUCTION"),
              "same regular XCLIP keeps blocker crossing the gap when visible");

        var disabled=Evaluate(true,[new(60000,10000),new(90000,20000)],enabled:false);
        Check(!disabled.Source.HasFatalLoss&&disabled.Openings.Count==0&&FarWall(disabled),
              "disabled clip cannot remove actual physical obstruction");

        var lost=Evaluate(true,[new(60000,10000),new(90000,20000)],missing:true);
        Check(lost.Source.Loss.ContainsKey("UNRESOLVED_XREF")&&lost.Walls.All(w=>w.Status!="VERIFIED"),
              "clip exclusions never hide missing reference integrity");

        var grid=Plant();
        var small=new BlockRecord("SPARSE-FIXTURE-ARRAY");
        grid.BlockRecords.Add(small);
        small.Entities.Add(new Line(new XYZ(0,25,0),new XYZ(0,220,0)));
        grid.Entities.Add(new Insert(small){InsertPoint=new(4000,0,0),ColumnCount=3,ColumnSpacing=11000});
        var array=new Spatial(new Decode().Extract(grid)).Run();
        Check(!array.Source.HasFatalLoss&&array.Source.Obstructions.Count==3&&
              array.Source.Obstructions.Max(o=>o.Bounds.Size.X)<1&&array.Openings.Count==0&&FarWall(array),
              "sparse long array holds only three physical occurrences");
        return tests;
    }
}
