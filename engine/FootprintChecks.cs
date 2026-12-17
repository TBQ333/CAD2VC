namespace Cad2Vc;

internal static class FootprintChecks
{
    public static int Run()
    {
        int count=0;
        void Need(bool ok,string label)
        {
            if(!ok)throw new InvalidDataException(label);
            count++;
        }
        foreach(double angle in new[]{0,.013,.463,.79,1.19,Math.PI*.5,-.67,2.379})
        {
            V u=V.Polar(angle);
            V P(double x,double y)=>new V(-3271000.537,7317762.5)+u*x+u.Left*y;
            var hull=Hull.Of(new[]{P(3000,400),P(-3000,-400),P(3000,-400),P(-3000,400),P(2700,0)});
            Need(Hull.Near(hull,P(0,0),50),"conveyor interior");
            Need(Hull.Near(hull,P(3030,440),50),"radial corner allowance");
            Need(!Hull.Near(hull,P(3031,440),50),"outside radial allowance");
            Need(!Hull.Near(hull,P(0,450.1),50),"clear of device face");
            var plan=new Plan{InsUnits=4};
            var box=Box.Around(hull);
            plan.Devices.Add(box);
            plan.DeviceFootprints[box]=hull;
            foreach(int y in new[]{-110,110,1090,1310})
                plan.Edges.Add(new(P(-1600,y),P(1600,y),"rail"+y));
            var walls=new Spatial(plan).Run().Walls;
            Need(walls.Count==1&&walls[0].Status=="VERIFIED"&&walls[0].Edge.Mid.Distance(P(0,1200))<.01,
                "rotate device and adjacent partition together");
        }
        Console.WriteLine($"PASS rotated device footprints={count}");
        return count;
    }
}
