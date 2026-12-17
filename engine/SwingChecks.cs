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
        foreach(string negative in new[]{"oneEdge","blocked","container","noJamb"})
        {
            if(Case(.332,true,false,negative).Openings.Count!=0)throw new InvalidDataException(negative);
            count++;
        }
        Console.WriteLine($"PASS measured swing symbols={count}");
        return count;
    }
}