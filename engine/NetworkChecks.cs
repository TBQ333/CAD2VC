namespace Cad2Vc;

internal static class NetworkChecks
{
    public static int Run()
    {
        int count=0;
        foreach(double rotation in new[]{0,.499,2.49})
        foreach(bool shared in new[]{false,true})
        foreach(string condition in new[]{"band","transport","cross","dense"})
        {
            var plan=new Plan{InsUnits=4};
            var u=V.Polar(rotation);
            V P(double x,double y)=>new V(-34000,108200)+u*x+u.Left*y;
            void Line(double x,double y,double a,double b,bool target=false)
            {
                string id="t/"+plan.Edges.Count;
                plan.Edges.Add(new(P(x,y),P(a,b),id));
                plan.StrokeLayers[id]=shared?0UL:51UL;
                if(target&&condition=="cross")plan.SymbolStrokes.Add(id);
            }
            foreach(double y in new[]{4100,8450})
            {
                foreach(double h in new[]{-120,120})
                {
                    Line(-2500,y+h,0,y+h);
                    Line(1000,y+h,4000,y+h);
                }
                foreach(double x in new[]{0,1000})Line(x,y-120,x,y+120);
                Line(0,y,0,y+980);Line(40,y,40,y+980);
                Line(0,y,40,y);Line(0,y+980,40,y+980);
                plan.Arcs.Add(new(P(20,y),980,P(1000,y),P(40,y+980),"d"+y));
            }
            foreach(double y in new[]{-120,10,120})Line(0,y,4000,y,true);
            foreach(double x in new[]{0,4000})Line(x,-120,x,120,true);
            if(condition=="transport")plan.Labels.Add(new(P(2000,0),false,false,false,true,"belt"));
            if(condition=="dense")foreach(double y in new[]{-80,-50,70})Line(0,y,4000,y);
            var r=new Spatial(plan).Run();
            var target=r.Walls.Where(w=>w.Edge.Mid.Distance(P(2000,0))<200&&w.Status=="VERIFIED").ToArray();
            if(r.Openings.Count!=2||target.Length!=(condition=="band"?1:0)||
                target.Any(w=>Math.Abs(w.Edge.Width-240)>.01||w.Edge.Mid.Distance(P(2000,0))>.01))
            {
                Console.Error.WriteLine($"Network: {condition}, rotation={rotation}, n={target.Length}, openings={r.Openings.Count}");
                throw new InvalidDataException();
            }
            count++;
        }
        Console.WriteLine($"PASS measured partition network={count}");
        return count;
    }
}
