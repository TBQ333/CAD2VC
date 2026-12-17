namespace Cad2Vc;

internal static class SwingChecks
{
    public static int Run()
    {
        int count=0;
        static Result Case(double angle,bool twin,bool reversed,string mode)
        {
            var p=new Plan{InsUnits=4};
            var u=V.Polar(angle);
            V P(double x,double y=0)=>new V(16650,-2950)+u*x+u.Left*(reversed?-y:y);
            void Line(V a,V b)=>p.Edges.Add(new(a,b,$"e{p.Edges.Count}"));
            double gap=twin?1600:1000;
            foreach(int side in new[]{-1,1})
            {
                double x=side==1?gap:0;
                if(mode!="noJamb"||side==-1)Line(P(x,-100),P(x,100));
                foreach(int face in new[]{-100,100})
                    Line(P(x,face),P(x+side*(side==1?5700:120),face));
                if(side==-1||twin)
                {
                    double radius=(twin?gap/2:gap)-20;
                    V pivot=P(x-side*20);
                    V free=P(x-side*40,radius);
                    p.Arcs.Add(new(pivot,radius,P(twin?gap/2:gap),free,"arc"+side));
                    Line(P(x),P(x,radius));
                    if(mode!="oneEdge"||side==1)Line(P(x-side*40),free);
                    Line(P(x),P(x-side*40));
                    Line(P(x,radius),free);
                }
            }
            if(mode=="blocked")Line(P(420,-200),P(420,200));
            if(mode=="container")p.Obstructions.Add(new("unrelated",Assembly3dGeometry.BoxPoly(P(699),u,90,90)));
            if(mode=="sill")
            {
                // A line at the face of the doorway meets an unrelated,
                // longer rail. Their false ridge is entirely in the swing.
                Line(P(0,100),P(gap,100));
                Line(P(230,290),P(gap+770,290));
            }
            if(mode=="ghost")
                foreach(int face in new[]{-100,100})Line(P(0,face),P(gap,face));
            var r=new Spatial(p).Run();
            new Assembly3d(r).Run();
            return r;
        }
        foreach(double angle in new[]{0,.627,Math.PI/2})
        foreach(bool twin in new[]{true,false})
        foreach(bool reversed in new[]{true,false})
        {
            var r=Case(angle,twin,reversed,"ghost");
            if(r.Openings.Count!=1||r.Openings[0] is not {Kind:"swing_door",Sill:0,Status:"VERIFIED"} opening||
                Math.Abs(opening.Width-(twin?1600:1000))>.001||r.Walls.Count!=2||
                r.Walls.Any(w=>!r.StructuralPlanClear.Contains(w.Id)))
                throw new InvalidDataException($"Door symbol {angle} twin={twin} reverse={reversed} ({r.Openings.Count}/{r.Walls.Count})");
            count++;
        }
        foreach(double angle in new[]{0,.627,Math.PI/2,2.607})
        foreach(bool twin in new[]{true,false})
        foreach(bool reversed in new[]{true,false})
        {
            var r=Case(angle,twin,reversed,"sill");
            if(r.Openings.Count!=1||r.Openings[0].Status!="VERIFIED"||r.Walls.Count!=2||
               r.Walls.Any(w=>!r.StructuralPlanClear.Contains(w.Id)))
                throw new InvalidDataException($"Sill ridge {angle} {twin} {reversed}: {r.Walls.Count}");
            V u=V.Polar(angle),v=reversed?u.Left*(-1):u.Left;
            var center=new V(552831.05,-348233.1);
            var sector=new LeafSector(center,u,v,1000);
            V P(double x,double y)=>center+u*x+v*y;
            V[] Box(double x,double y,double w,double d)=>Assembly3dGeometry.BoxPoly(P(x,y),u,w,d);
            if(sector.Penetrates(Box(1100,0,200,800))|| // tangency
                sector.Penetrates(Box(915,915,90,90))|| // outside disk
                sector.Penetrates(Box(600,-20,200,40))|| // wrong side
                !sector.Penetrates(Box(500,600,100,100))||
                !sector.Penetrates(Box(500,500,3100,40))|| // crossing, no corner inside
                !sector.Penetrates(Box(0,0,4000,4000))||
                sector.Penetrates(P(1100,0),100)||
                !sector.Penetrates(P(1050,0),100)||
                sector.Penetrates(P(-250,800),200))
                throw new InvalidDataException("Door swept clearance");
            count+=2;
        }
        foreach(string negative in new[]{"oneEdge","blocked","container","noJamb"})
        {
            if(Case(.332,true,false,negative).Openings.Count!=0)throw new InvalidDataException(negative);
            count++;
        }
        // A longer, independent wall crossing a swing must be held, not
        // shortened to guess the designer's intent. Its neighbor stays clear.
        foreach(var mode in new[]{"crosses","tangent","behind"})
        {
            var result=new Result(new Plan{InsUnits=4,Review=true});
            var dir=new V(1,0);
            Result.ReservedSwing reservation=new(Assembly3dGeometry.BoxPoly(new(500,0),dir,1000,200),
                [new LeafSector(default,dir,dir.Left,1000)]);
            result.DoorMotion=new([reservation],s=>s.Bounds);
            double y=mode switch {"crosses"=>550,"tangent"=>1100,_=>-550};
            foreach(string id in new[]{"left","right"})
            {
                double a=id=="left"?-200:5100;
                result.Walls.Add(new(id,id,new(new(a,y),new(a+2400,y),id,200),"wide_polyline",[id],"VERIFIED"));
                result.Groups.Add(new(id,"wall_partition","wall",1,["measured_common_support"],new(a,y),"VERIFIED"));
            }
            new Assembly3d(result).Run();
            if((result.Walls[0].Status=="VERIFIED")!=(mode!="crosses")||
               result.StructuralPlanClear.Contains("left")!=(mode!="crosses")||
               !result.StructuralPlanClear.Contains("right")||result.Walls[1].Status!="VERIFIED")
                throw new InvalidDataException("Local motion hold "+mode);
            count++;
        }
        Console.WriteLine($"PASS measured swing symbols={count}");
        return count;
    }
}