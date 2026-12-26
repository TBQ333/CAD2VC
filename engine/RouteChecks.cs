namespace Cad2Vc;

internal static class RouteChecks
{
    public static int Run()
    {
        int count=0;
        void Check(bool ok)
        {
            if(!ok)throw new InvalidDataException("route check "+count);
            count++;
        }
        static Seg L(double a,double b,double c,double d)=>new(new(a,b),new(c,d),"s");
        Seg[] profile=[L(-1000,-300,1000,-300),L(-1000,300,1000,300),
            ..Enumerable.Range(0,25).Select(i=>L(-960+80*i,-300,-960+80*i,300))];
        var a=new EquipmentOccurrence("a",1,"Conveyor",default,new(2000,600),0,false,profile,true);
        var b=a with {Path="b",Center=new(2020,0)};
        Check(ReviewModel.NamedModule(a));
        Check(!ReviewModel.NamedModule(a with {Name=""}));
        Check(ReviewModel.Separate([a,b],[]));
        Check(!ReviewModel.Separate([a,b with {Center=new(1,0)}],[]));
        Check(!ReviewModel.Separate([a,b],profile));
        foreach(int angle in new[]{0,37,90,183})
        foreach(int mode in new[]{0,1,2,3})
        {
            var u=V.Polar(angle*Math.PI/180);
            var p=new Plan{InsUnits=4,Review=true};
            p.DeviceOccurrences.AddRange([a with {Angle=angle},
                b with {Angle=angle+180,Center=u*(mode==3?2300:2020)}]);
            if(mode!=0)p.ProcessPorts.Add(new(u*(-1000),-1));
            if(mode==2)p.ProcessPorts.Add(new(u*3020,-1));
            var r=new Result(p);
            new Assembly3d(r).Run();
            Check(r.Flows.Count==2);
            Check(r.Flows.Values.All(f=>f.Segments==(mode==3?1:2)));
            Check(mode==3?r.Flows.Values.Count(f=>f.Direction!=null)==1:
                r.Flows.Values.All(f=>f.Evidence==(mode==0?"axis_only":mode==1?"ports":"conflicting_ports")));
            Check(mode==1?r.Flows.Values.All(f=>f.Direction is double d&&Math.Cos((d-angle)*Math.PI/180)>.99999):
                mode==3||r.Flows.Values.All(f=>f.Direction==null));
        }
        return count;
    }
}
