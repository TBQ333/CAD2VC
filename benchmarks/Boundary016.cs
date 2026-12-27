namespace Cad2Vc;

internal sealed partial class Spatial
{
    public static void Main()
    {
        int checks=0;
        void Assert(bool ok)
        {
            if(!ok)throw new InvalidDataException("Boundary case "+checks);
            checks++;
        }
        foreach(double angle in new[]{0,.32,1.57,2.5})
        foreach(int mirror in new[]{1,-1})
        {
            V u=V.Polar(angle),v=u.Left*mirror;
            V P(double x,double y)=>new V(-12000,17000)+u*x+v*y;
            Seg Draw(Plan p,V a,V b,bool dash=false)
            {
                var s=new Seg(a,b,"s"+p.Edges.Count);
                p.Edges.Add(s);
                if(dash)p.Dashed.Add(s.Id);
                return s;
            }
            foreach(string test in new[]{"split","oblique","transport","plain","cross","unequal"})
            {
                var p=new Plan{InsUnits=4,Review=true};
                void Station(int x,bool split)
                {
                    V Q(int dx,int dy)=>P(x+dx,dy);
                    V[] poly=[Q(0,0),Q(8000,0),Q(8000,5200),Q(split&&test=="unequal"?4000:5000,5200),
                        Q(test=="oblique"?4200:5000,7000),Q(0,7000)];
                    for(int i=0;i<poly.Length;i++)
                    {
                        var a=poly[i];var b=poly[(i+1)%poly.Length];
                        if(split&&i==0)
                        {
                            Draw(p,a,(a+b)*.5,test!="plain");
                            a=(a+b)*.5;
                        }
                        Draw(p,a,b,test!="plain");
                    }
                    var hull=Hull.Corners(new Box(new(x+1000,1300),new(x+4300,4200))).Select(q=>P(q.X,q.Y)).ToArray();
                    p.Devices.Add(Box.Around(hull));p.DeviceFootprints[p.Devices.Last()]=hull;
                }
                Station(0,false); Station(17000,true);
                if(test=="transport")p.Labels.Add(new(P(2000,2000),false,false,false,true,"conv"));
                if(test=="cross")p.Devices.Add(Box.Of(P(-1000,2000),P(1000,3200)));
                var r=new Spatial(p).Run();
                new Assembly3d(r).Run();
                bool expected=test is "split" or "oblique";
                Console.WriteLine($"{angle} {mirror} {test} {r.Fences.Count} clear {r.PreviewPlanClear.Count}");
                Assert(r.Fences.Count==(expected?13:0)&&r.Fences.All(t=>t.Status==Result.Preview));
                Assert(r.PreviewPlanClear.Count==r.Fences.Count);
            }
            foreach(double gap in new[]{0,20,250})
            {
                var p=new Plan{InsUnits=4,Review=true};
                var a=new Spatial(p);
                var l=Draw(p,P(0,0),P(5000,0));
                var h=Draw(p,P(5000,200),P(0,200));
                var mid=Draw(p,P(0,100),P(5000,100),true);
                foreach(double x in new[]{0,5000})
                {
                    Draw(p,P(x,-600),P(x,100-gap));
                    Draw(p,P(x,100+gap),P(x,800));
                }
                var band=Ridge(l,h)!;
                var pairs=new List<Strip>{band,Ridge(l,mid)!,Ridge(h,mid)!};
                var lines=p.Edges.ToArray();
                var site=new Index<int>(Enumerable.Range(0,lines.Length),i=>lines[i].Box);
                var blocked=a.RawRailVetoes(pairs,lines,site,out _);
                a.partitionWidths[0]=[200];
                p.Survey=new([new(band.Axis,0,.99,2,0)],false,0);
                Assert(a.ResolveBands(pairs,blocked,_=>true,[],lines,site).Contains(band)==(gap==0));
            }
        }
        Console.WriteLine("PASS boundary checks="+checks);
    }
}
