namespace Cad2Vc;

internal static class DividerChecks
{
    public static int Run()
    {
        int count=0;
        foreach(var mode in new[]{"review","transport","floor","one","noFeed","off","unproven","offScale"})
        foreach(double angle in new[]{0,.36,2.191})
        {
            var plan=new Plan{InsUnits=4,Review=mode!="off"};
            var u=V.Polar(angle);
            V Local(double x,double y)=>new V(-8000,7777)+u*x+u.Left*(angle>2?-y:y);
            V[] feed=Assembly3dGeometry.BoxPoly(Local(8600,3950),u,20500,900);
            if(mode!="noFeed")
            {
                var belt=Box.Around(feed);
                plan.Devices.Add(belt);
                plan.DeviceFootprints[belt]=feed;
            }
            for(int i=0;i<(mode=="one"?1:4);i++)
            {
                V P(double x,double y)=>Local(i*4620+x,y);
                var vertices=new[]{P(0,0),P(4400,0),P(4400,5200),P(0,5200)};
                for(int j=0;j<4;j++)plan.Edges.Add(new(vertices[j],vertices[(j+1)%4],$"cell{i}/{j}"));
                var center=P(2500,2300);
                var size=new V(1420,1100);
                var profile=Assembly3dGeometry.BoxPoly(center,u,size.X,size.Y);
                var device=Box.Around(profile);
                plan.Devices.Add(device);
                plan.DeviceFootprints[device]=profile;
                var component=Enumerable.Range(0,40).Select(k=>new Seg(new(k*15,0),new(k*15,750),$"e{k}")).ToArray();
                plan.DeviceOccurrences.Add(new($"maker{i}",mode=="offScale"?(ulong)(i+1):1,"",center,size,
                    angle*180/Math.PI,angle>2,component,mode!="unproven"));
                if(mode is "transport" or "floor")plan.Labels.Add(new(P(200,600),false,mode=="floor",false,mode=="transport","label"+i));
            }
            var r=new Spatial(plan).Run();
            new Assembly3d(r).Run();
            var panels=r.Fences;
            if(mode=="review")
            {
                if(panels.Count!=24||r.Groups.Count(g=>g.Evidence.Contains("open_station_divider"))!=4||
                    panels.Any(f=>f.Status!=Result.Preview||!r.StructuralPlanClear.Contains(f.Id)||
                        r.PreviewPlanClear.Contains(f.Id)||Assembly3dGeometry.Intersects(feed,
                            Assembly3dGeometry.Rect(f.Edge.A,f.Edge.B,100))))
                    throw new InvalidDataException("dividers");
            }
            else if(panels.Count!=0)throw new InvalidDataException(mode);
            count++;
        }
        Console.WriteLine($"PASS open work-cell dividers={count}");
        return count;
    }
}
