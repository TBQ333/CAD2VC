namespace Cad2Vc;

internal sealed partial class Assembly3d
{
    internal static int Check()
    {
        int count=0;
        void Require(bool ok,string topic)
        {
            if(!ok) throw new InvalidDataException();
            Console.WriteLine("PASS "+topic);count++;
        }
        Result Scene()=>new(new Plan());
        void Wall(Result s,string id,V a,V b,double width)=>s.Walls.Add(new(id,"S",new(a,b,id,width),
            "wide_polyline",[id],"VERIFIED"));
        var l=Scene();
        Wall(l,"W1",new(0,0),new(6800,0),240);
        Wall(l,"W2",new(6800,0),new(6800,3300),300);
        var lm=new Assembly3d(l);lm.Run();
        Require(!lm.partial&&lm.clashes.Count==0&&lm.bodies.Any(b=>b.Bounds.Max.X>6949),"3D L cap and flush face");
        var t=Scene();
        Wall(t,"W1",new(0,0),new(4200,0),200);
        Wall(t,"W2",new(2250,0),new(2250,7100),250);
        var tm=new Assembly3d(t);tm.Run();
        Require(!tm.partial&&tm.clashes.Count==0&&tm.bodies.Where(b=>b.OwnerId=="W2").Min(b=>b.Bounds.Min.Y)>=99.99,
            "3D T main-through and branch plane");
        var x=Scene();
        Wall(x,"W1",new(-3800,0),new(6100,0),220);
        Wall(x,"W2",new(100,-3600),new(100,4800),220);
        var xm=new Assembly3d(x);xm.Run();
        Require(!xm.partial&&xm.clashes.Count==0&&xm.bodies.Count(b=>b.OwnerId=="W2")==2,"3D cross splits non-priority wall");
        var angle=Scene();
        Wall(angle,"W1",new(-4000,0),new(7200,0),230);
        Wall(angle,"W2",new(280,0),new(3500,4900),185);
        angle.Columns.Add(new("C1","S",new(new(-1450,0),320,320,0,"circle","C1"),"VERIFIED",true));
        var am=new Assembly3d(angle);am.Run();
        Require(!am.partial&&am.clashes.Count==0&&am.bodies.Count>3&&am.bodies.Any(b=>b.Cylinder!=null),
            "3D oblique cut and exact circle against circumscribed relief");
        var aperture=Scene();
        Wall(aperture,"W1",new(0,0),new(3500,0),220);
        Wall(aperture,"W2",new(4700,0),new(8500,0),220);
        aperture.Openings.Add(new("O1","W1","window",new(4100,0),1200,["a","b"],"VERIFIED",1200,500,2000,new(1,0),"W2"));
        var mm=new Assembly3d(aperture);mm.Run();
        Require(!mm.partial&&mm.clashes.Count==0&&mm.bodies.Single(b=>b.Role=="sill").ZMax==500&&
            mm.bodies.Single(b=>b.Role=="lintel").ZMin==2500,"3D window exact vertical void");
        aperture.Openings[0]=aperture.Openings[0] with {Kind="swing_door",Sill=0};
        var dm=new Assembly3d(aperture);dm.Run();
        Require(!dm.partial&&dm.clashes.Count==0&&dm.bodies.All(b=>b.Role!="sill")&&
            dm.bodies.Single(b=>b.Role=="lintel").ZMin==2000,"3D door no sill");
        var fence=Scene();
        fence.Fences.Add(new("F1","S",new(new(0,0),new(3370,0),"f1"),true,true,"D","VERIFIED"));
        fence.Fences.Add(new("F2","S",new(new(3370,0),new(3370,1880),"f2"),false,true,"D","VERIFIED"));
        var fm=new Assembly3d(fence);fm.Run();
        Require(!fm.partial&&fm.clashes.Count==0&&fm.spans.Count==3&&fm.spans[0].A.Distance(fm.spans[0].B)==2000&&
            fm.spans[1].A.Distance(fm.spans[1].B)==1370&&fm.bodies.Count(b=>b.Role=="fence_post")==4,
            "3370 fence exact remainder and shared corner post");
        var v1=new Body("B1","W1","wall_body","VERIFIED",0,2200,
            Assembly3dGeometry.BoxPoly(default,new(1,0),400,400),null);
        var v2=new Body("B2","C1","column","VERIFIED",2200,3000,null,new(new(150,0),80));
        var v3=new Body("B3","C1","column","VERIFIED",2199,3000,null,new(new(150,0),80));
        var v4=new Body("B4","C1","column","VERIFIED",2199,3000,null,new(new(276,195),80));
        Require(!Hit(v1,v2)&&Hit(v1,v3)&&Hit(v1,v4),"3D analytic circle, true Z contact and overlap");
        var v5=new Body("B5","C1","column","VERIFIED",2199,3000,null,new(new(270,270),80));
        Require(!Hit(v1,v5),"cylinder corner AABB near miss");
        var mixed=Scene();
        Wall(mixed,"W1",new(0,0),new(4100,0),220);
        mixed.Walls.Add(new("W2","Preview",new(new(4100,0),new(4100,3000),"raw",200),"single_line_room",["raw"]));
        var mix=new Assembly3d(mixed);mix.Run();
        var retained=mix.bodies.Where(b=>b.OwnerId=="W1").ToArray();
        Require(retained.Max(b=>b.Bounds.Max.X)==4100&&retained.All(b=>b.Status==Result.Preview)&&
                mixed.Walls[0].Status==Result.Preview&&mix.issues.Contains("CONFIDENCE_INTERFACE_UNRESOLVED"),
            "preview endpoint cannot extend confirmed wall; mixed seam downgraded");
        var split=Scene();
        Wall(split,"W1",new(0,0),new(4100,0),220);
        split.Columns.Add(new("C1","Preview",new(new(2100,0),330,330,0,"rect","uncertain"),Embedded:true));
        var splitm=new Assembly3d(split);splitm.Run();
        Require(splitm.clashes.Count==1&&splitm.bodies.Count(b=>b.OwnerId=="W1")==1&&
                split.Walls.Single().Status==Result.Preview&&splitm.issues.Contains("CONFIDENCE_INTERFACE_UNRESOLVED"),
            "preview embedded section cannot carve confirmed wall; retain physical overlap report");
        var noisy=Scene();
        Wall(noisy,"W1",new(0,0),new(4800,0),200);
        foreach(string info in new[]{"HIDDEN","DEGENERATE","OTHER_ARC","BULGE","VARIABLE_WIDTH",
            "EMPTY_POLYLINE","FILL_OPEN","FILL_NOT_RECTANGLE","FILL_LOOP_COUNT","FILL_PLANE",
            "FILL_NOT_STRIP","FILL_NONLINEAR_PATH","UNSUPPORTED_ENTITY_OR_PLANE","UNSUPPORTED_INSERT","READER_NOTIFICATION"})
            noisy.Source.Miss(info,128);
        var cleanEvidence=new Assembly3d(noisy);
        using var receipt=System.Text.Json.JsonSerializer.SerializeToDocument(cleanEvidence.Run());
        Require(noisy.Source.MissingGeometryCount==128 && !noisy.Source.HasFatalLoss &&
            noisy.Source.InfoCounts.Count==15 && noisy.Source.InfoCounts.Values.All(v=>v==128) &&
            receipt.RootElement.GetProperty("automatic3dPlacementAllowed").GetBoolean(),
            "3D harmless CAD annotations preserve automatic local placement");
        mixed.Walls.Add(new("W3","Unrelated",new(new(20000,0),new(28000,0),"c",220),"wide_polyline",["c"],"VERIFIED"));
        mixed.Walls[0]=mixed.Walls[0] with {Status="VERIFIED"};
        using var isolated=System.Text.Json.JsonSerializer.SerializeToDocument(new Assembly3d(mixed).Run());
        Require(mixed.Walls[0].Status==Result.Preview&&mixed.Walls[2].Status=="VERIFIED"&&
            isolated.RootElement.GetProperty("automatic3dPlacementAllowed").GetBoolean(),
            "3D held seam cannot veto independent confirmed building");
        var occluded=Scene();
        Wall(occluded,"W1",new(-200,0),new(200,0),180);
        occluded.Columns.Add(new("C1","COLUMN",new(default,800,800,0,"rect","pillar"),"VERIFIED",true));
        occluded.Walls.Add(new("W2","FAR",new(new(11000,0),new(19000,0),"far",220),"wide_polyline",["far"],"VERIFIED"));
        var filtered=new Assembly3d(occluded);
        using var far=System.Text.Json.JsonSerializer.SerializeToDocument(filtered.Run());
        Require(!filtered.partial && filtered.issues.Contains("WALL_COMPLETELY_OCCLUDED") &&
            filtered.bodies.Any(b=>b.OwnerId=="W2"&&b.Status=="VERIFIED") &&
            filtered.bodies.Any(b=>b.OwnerId=="W1"&&b.Status==Result.Preview) &&
            far.RootElement.GetProperty("committedClashes").GetInt32()==0 &&
            far.RootElement.GetProperty("automatic3dPlacementAllowed").GetBoolean(),
            "3D occluded short pier held locally; distant wall retained");
        foreach(string loss in new[]{"UNKNOWN_UNITS","UNRESOLVED_XREF","READER_ERROR","BLOCK_CYCLE","DEPTH_LIMIT"})
        {
            var bad=Scene();
            Wall(bad,"W1",new(0,0),new(4800,0),200);
            Wall(bad,"W2",new(800,40),new(3900,40),200); // unresolved parallel overlap
            bad.Source.Miss(loss);
            var assessed=new Assembly3d(bad);
            using var json=System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(assessed.Run()));
            var report=json.RootElement;
            Require(report.GetProperty("status").GetString()=="PARTIAL"&&
                report.GetProperty("threeDimensionalClashes").ValueKind==System.Text.Json.JsonValueKind.Null&&
                report.GetProperty("committedClashes").ValueKind==System.Text.Json.JsonValueKind.Null&&
                !report.GetProperty("automatic3dPlacementAllowed").GetBoolean()&&assessed.clashes.Count==1&&
                assessed.bodies.Count==2, "3D incomplete source retains local evidence, blocks assembly: "+loss);
        }
        return count;
    }
}
