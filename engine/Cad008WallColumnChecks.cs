using System.Text.Json;

namespace Cad2Vc;

internal static class Cad008WallColumnChecks
{
    public static int Run()
    {
        int checks=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidDataException(label);
            Console.WriteLine($"PASS cad008 structure {label}");
            checks++;
        }
        void Edge(Plan p,double a,double b,double y)=>p.Edges.Add(new(new(a,y),new(b,y),$"rail{p.Edges.Count}"));
        Plan Rails(int count,bool forward=true,bool contested=false,string? veto=null)
        {
            var p=new Plan{InsUnits=4};
            double width=count==5?480:400;
            for(int i=0;i<count;i++)Edge(p,0,8000,width*i/(count-1));
            foreach(double y in new[]{0,width})
            {
                Edge(p,-6500,0,y);
                if(forward)Edge(p,8000,14800,y);
            }
            if(contested)Edge(p,8000,14800,width/2);
            if(veto!=null)p.Labels.Add(new(new(4000,width/2),false,veto=="5s",false,veto=="transport","veto",
                veto=="opening"?"swing_door":null));
            return p;
        }
        static Result.Wall[] Exterior(Result r)
        {
            var groups=r.Groups.Where(g=>g.Evidence.Contains("exterior_rail_continuity")).Select(g=>g.Id).ToHashSet();
            return r.Walls.Where(w=>groups.Contains(w.GroupId)).ToArray();
        }
        foreach(int n in new[]{3,4})
        {
            var p=Rails(n);
            if(n==4)p.Edges.Reverse();
            var s=new Spatial(p).Run();
            var resolved=Exterior(s);
            Check(resolved.Length==1&&resolved[0].Sources.Length==2&&
                Math.Abs(resolved[0].Edge.Width-400)<1e-8&&
                Math.Abs(resolved[0].Edge.Length-8000)<1e-8&&
                Math.Abs(resolved[0].Edge.Mid.Y-200)<1e-8,
                $"{n} raw rails keep exact exterior width and emit no continuation gap");
        }
        Check(Exterior(new Spatial(Rails(5)).Run()).Length==0,"five tracks cannot become a nominal wall");
        foreach(double width in new[]{120,100})
        {
            Plan crowded=new(){InsUnits=4};
            for(int k=0;k<5;k++)Edge(crowded,0,8000,width*k/4);
            foreach(double y in new[]{0,width}){Edge(crowded,-6500,0,y);Edge(crowded,8000,14800,y);}
            var tooDense=new Spatial(crowded).Run();
            Check(!tooDense.Walls.Any(w=>w.Edge.Mid.X>0&&w.Edge.Mid.X<8000)&&
                crowded.InfoCounts.GetValueOrDefault("RAW_RAIL_DENSITY_OR_BUDGET")>0,
                $"five real close tracks remain blocked at {width} mm even when pair generation misses intermediate rails");
        }
        Plan crowdedProbe=new(){InsUnits=4};
        foreach(double y in new[]{0,120})Edge(crowdedProbe,0,8000,y);
        for(int i=0;i<70;i++)Edge(crowdedProbe,i,8000-i,60);
        Check(new Spatial(crowdedProbe).Run().Walls.Count==0&&
            crowdedProbe.InfoCounts.GetValueOrDefault("RAW_RAIL_DENSITY_OR_BUDGET")>0,
            "more than 64 unresolved raw rail probes cannot imply a clean or unopposed exterior");
        Plan Compact(int count,double breadth,bool sutured,bool splitSupport=false)
        {
            var compact=new Plan{InsUnits=4};
            for(int k=0;k<count;k++)
            {
                double y=breadth*k/(count-1);
                if(splitSupport&&k>0&&k<count-1)
                {
                    for(int x=0;x<8000;x+=250)Edge(compact,x,x+250,y);
                }
                else Edge(compact,0,8000,y);
            }
            if(sutured)
                foreach(double y in new[]{0,breadth}){Edge(compact,-6500,0,y);Edge(compact,8000,14800,y);}
            return compact;
        }
        static bool MidSpan(Result r)=>r.Walls.Any(w=>w.Edge.Mid.X>0&&w.Edge.Mid.X<8000);
        foreach(var (count,breadth) in new[]{(3,120.0),(4,105.0)})
        {
            Check(!MidSpan(new Spatial(Compact(count,breadth,false)).Run()),
                $"unsupported {count} raw rails at {breadth} mm cannot fall back to a deceptively plain pair");
            var resolved=Exterior(new Spatial(Compact(count,breadth,true)).Run());
            Check(resolved.Length==1&&Math.Abs(resolved[0].Edge.Width-breadth)<1e-8&&
                Math.Abs(resolved[0].Edge.Length-8000)<1e-8,
                $"independently continued {count} actual rails at {breadth} mm keep exact measured exterior");
        }
        Check(new Spatial(Compact(2,120,false)).Run().Walls.Count==1,
            "ordinary two-face wall is not required to prove a nonexistent helper rail");
        Check(Exterior(new Spatial(Compact(3,120,true,splitSupport:true)).Run()).Length==1,
            "short touching fragments form one concurrent raw track, not multiple rails or no rail");
        var transition=Compact(2,120,true);
        Edge(transition,0,4250,35);Edge(transition,3750,8000,80);
        Check(!MidSpan(new Spatial(transition).Run()),
            "longitudinally changing raw track support cannot be collapsed into one plain pair");
        var continuedInterior=Compact(3,120,true);
        Edge(continuedInterior,8070,8340,60);
        Check(!MidSpan(new Spatial(continuedInterior).Run()),
            "independently extended inner track competes even when 60 mm prevents an ordinary internal pair");
        var nestedCompetition=Compact(4,270,true);
        foreach(double y in new[]{90,180}){Edge(nestedCompetition,-6500,0,y);Edge(nestedCompetition,8000,14800,y);}
        Check(!MidSpan(new Spatial(nestedCompetition).Run()),
            "verified inner stubs cannot rescue a nested pair in an unproved wider raw bundle");
        Check(Exterior(new Spatial(Rails(3,forward:false)).Run()).Length==0&&
              Exterior(new Spatial(Rails(3,contested:true)).Run()).Length==0,
              "one-ended or competing continuations stay unresolved");
        Check(new[]{"transport","5s","opening"}.All(v=>Exterior(new Spatial(Rails(3,veto:v)).Run()).Length==0),
            "transport, floor marking and independent door mark veto multi-rail inference");

        var compounds=new Plan{InsUnits=4};
        foreach(int x in new[]{0,6500,13000})
        foreach(int y in new[]{0,7600})
        {
            V at=new(x,y);
            var offset=new V(x==0?1.5:x==6500?43:50,0);
            compounds.Sections.Add(new(at,1450,1350,0,"rect",$"outer{x}-{y}"));
            compounds.Sections.Add(new(at+offset,1290,1100,0,"rect",$"inner{x}-{y}"));
        }
        var r=new Spatial(compounds).Run();
        Check(r.Columns.Count==6&&r.Columns.All(c=>c.Shape.Width==1450&&c.Shape.Depth==1350&&c.Shape.Id.Contains('+'))&&
            compounds.InfoCounts.GetValueOrDefault("CONTAINED_OFFSET_COLUMN_MERGED")==6,
            "1.5, 43 and 50 mm offset contained profiles merge without moving measured exterior");

        var mixed=new Plan{InsUnits=4};
        foreach(int x in new[]{0,6500,13000})
        foreach(int y in new[]{0,7600})
        {
            var c=new V(x,y);
            mixed.Sections.Add(new(c,1200,1200,0,"circle",$"round{x}-{y}"));
            mixed.Sections.Add(new(c+new V(20,0),1000,1000,0,"rect",$"square{x}-{y}"));
        }
        var mixedR=new Spatial(mixed).Run();
        Check(mixedR.Columns.Count==12&&mixedR.Columns.All(c=>!c.Shape.Id.Contains('+')),
            "near centers cannot merge independent known protruding circle/square material");

        static string[] Evidence()=>["non_collinear_lattice","occupied_corners","rack_spacing_veto"];
        static void Column(Result r,int id,V at,double width=500,double yaw=0,bool embedded=false,string status="VERIFIED") =>
            r.Columns.Add(new($"C{id}","G1",new(at,width,width,yaw,"rect",$"col{id}"),status,embedded));
        static void Wall(Result r,int id,V a,V b,string status="VERIFIED")
        {
            var gid=r.GroupId;
            r.Groups.Add(new(gid,"wall_partition","",1,["measured_common_support","height_unconfirmed"],a,status));
            r.Walls.Add(new($"W{id}",gid,new(a,b,$"wall{id}",200),"medial_axis_double",[$"wall{id}"],status));
        }
        var held=new Result(new Plan{InsUnits=4});
        held.Groups.Add(new("G1","column_grid","",6,Evidence(),default,"VERIFIED"));
        Column(held,1,default,1200,45);
        Column(held,2,new(7000,0),1200,45);
        Column(held,3,new(0,8000));
        Column(held,4,new(130,8000)); // real overlap; permit neither owner
        Column(held,5,new(7000,8000));
        Column(held,6,new(14000,8000));
        held.Source.Obstructions.Add(new("true-block",Hull.Corners(new(new(695,-4),new(705,4)))));
        held.Source.Obstructions.Add(new("diagonal-near-miss",Hull.Corners(new(new(7695,695),new(7705,705)))));
        using var body1=JsonSerializer.SerializeToDocument(new Assembly3d(held).Run());
        Check(held.Columns.Where(c=>c.Status=="VERIFIED").Select(c=>c.Id).ToHashSet().SetEquals(["C2","C5","C6"])&&
            held.Columns.All(c=>held.Groups.Single(g=>g.Id==c.GroupId).Status==c.Status)&&
            held.StructuralPlanClear.SetEquals(["C2","C5","C6"])&&
            body1.RootElement.GetProperty("committedClashes").GetInt32()==0,
            "oriented obstacle hit, bounding-box near miss and two colliding pillars isolate individual owners");

        var shortWall=new Result(new Plan{InsUnits=4});
        shortWall.Groups.Add(new("G1","column_grid","",4,Evidence(),default,Result.Preview));
        Column(shortWall,1,default,1200,0,true,Result.Preview);
        Column(shortWall,2,new(8000,0),status:Result.Preview);
        Column(shortWall,3,new(0,8000),status:Result.Preview);
        Column(shortWall,4,new(8000,8000),status:Result.Preview);
        Wall(shortWall,1,new(-250,0),new(250,0),Result.Preview);
        Wall(shortWall,2,new(1600,0),new(4300,0),Result.Preview);
        shortWall.Openings.Add(new("O1","W1","swing_door",new(925,0),1350,["r0","r1"],Result.Preview,1350,0,2100,new(1,0),"W2"));
        using var body2=JsonSerializer.SerializeToDocument(new Assembly3d(shortWall).Run());
        Check(shortWall.Walls[0].Status==Result.Red&&shortWall.Walls[0].Sources.Length==1&&
            !body2.RootElement.GetProperty("volumes").EnumerateArray().Any(v=>v.GetProperty("ownerId").GetString()=="W1")&&
            body2.RootElement.GetProperty("threeDimensionalClashes").GetInt32()==0&&
            shortWall.Columns.All(c=>c.Status=="VERIFIED")&&
            shortWall.Openings.Count==0&&shortWall.Issues.Any(i=>i.Detail=="APERTURE_HOST_SUBSUMED_BY_COLUMN"),
            "certain measured column subsumes short wall without ghost or unsupported aperture");

        var inset=new Result(new Plan{InsUnits=4});
        inset.Groups.Add(new("G1","column_grid","",4,Evidence(),default,"VERIFIED"));
        Column(inset,1,new(2400,0),600,0,true);
        Column(inset,2,new(8900,0));
        Column(inset,3,new(2400,7600));
        Column(inset,4,new(8900,7600));
        Wall(inset,1,new(0,0),new(4800,0));
        using var body3=JsonSerializer.SerializeToDocument(new Assembly3d(inset).Run());
        Check(body3.RootElement.GetProperty("volumes").EnumerateArray().Count(v=>v.GetProperty("ownerId").GetString()=="W1")==2&&
            body3.RootElement.GetProperty("threeDimensionalClashes").GetInt32()==0&&
            inset.StructuralPlanClear.Contains("C1")&&inset.Walls[0].Status=="VERIFIED",
            "confirmed embedded column trims only its actual material and keeps both wall fragments");

        var axis=V.Polar(.42);
        var peerAxis=V.Polar(.42045); // slightly non-parallel measured partner, within the reader's limit
        V near=axis*3800,far=axis*4800+axis.Left*1.25;
        Result Frame(bool hasSpan,bool wallCut)
        {
            var plan=new Plan{InsUnits=4};
            var s=new Result(plan);
            if(wallCut)
            {
                s.Groups.Add(new("G1","column_grid","",1,Evidence(),far,"VERIFIED"));
                Column(s,9,far,width:700,embedded:true);
            }
            Wall(s,1,default,near);
            Wall(s,2,far,far+peerAxis*4200);
            Wall(s,3,axis.Left*11200,axis.Left*11200+axis*4200);
            s.Openings.Add(new("O1","W1","swing_door",near+axis*475,870,
                ["wall1","wall2","jamb1","jamb2","leaf"],"VERIFIED",1000,0,2100,axis,"W2"));
            if(hasSpan)plan.MeasuredFramedOpenings["O1"]=new(near,far,axis);
            return s;
        }
        var angled=Frame(true,false);
        using var frameReport=JsonSerializer.SerializeToDocument(new Assembly3d(angled).Run());
        var lintel=frameReport.RootElement.GetProperty("volumes").EnumerateArray()
            .Single(v=>v.GetProperty("ownerId").GetString()=="O1");
        Dictionary<string,V> expected=new()
        {
            ["host_l"]=near-axis.Left*100,["host_r"]=near+axis.Left*100,
            ["peer_l"]=far-peerAxis.Left*100,["peer_r"]=far+peerAxis.Left*100
        };
        V[] contour=lintel.GetProperty("polygonMm").EnumerateArray().Select(p=>new V(p[0].GetDouble(),p[1].GetDouble())).ToArray();
        Check(contour.Length==4&&expected.Values.All(p=>contour.Any(q=>p.Distance(q)<=.00001))&&
            lintel.GetProperty("role").GetString()=="lintel"&&lintel.GetProperty("zMinMm").GetDouble()==2100&&
            lintel.GetProperty("zMaxMm").GetDouble()==3000&&
            frameReport.RootElement.GetProperty("committedClashes").GetInt32()==0&&
            frameReport.RootElement.GetProperty("apertureIntrusions").GetArrayLength()==0,
            "asymmetric frame spans both real WCS faces of tilted hosts, not net width or a vertical frame");
        bool LocalFrameHold(bool hasSpan,bool wallCut)
        {
            var s=Frame(hasSpan,wallCut);
            using var evidence=JsonSerializer.SerializeToDocument(new Assembly3d(s).Run());
            return s.Openings.Count==0&&s.Issues.Any(i=>i.Detail=="UNPROVEN_FRAMED_LINTEL_CONTACT")&&
                !evidence.RootElement.GetProperty("volumes").EnumerateArray().Any(v=>v.GetProperty("ownerId").GetString()=="O1")&&
                evidence.RootElement.GetProperty("status").GetString()=="ASSESSED"&&
                s.StructuralPlanClear.Contains("W3")&&s.Walls.Single(w=>w.Id=="W3").Status=="VERIFIED";
        }
        Check(LocalFrameHold(false,false)&&LocalFrameHold(true,true),
            "missing gross provenance or a physically trimmed contact holds only the framed opening");
        return checks;
    }
}