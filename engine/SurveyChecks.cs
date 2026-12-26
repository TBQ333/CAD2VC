namespace Cad2Vc;

internal sealed partial class Spatial
{
    internal static int CheckSurvey()
    {
        int count=0;
        void Check(bool ok,string title)
        {
            if(!ok){Console.Error.WriteLine($"Survey {count} {title}");throw new InvalidDataException();}
            count++;
        }
        foreach(double angle in new[]{0,.32,1.57,2.5})
        foreach(int mirror in new[]{1,-1})
        {
            var u=V.Polar(angle);var v=u.Left*mirror;
            V P(double x,double y)=>new V(311092.2,-81946.1)+u*x+v*y;
            Plan Blank()=>new(){InsUnits=4,Review=true};
            Seg Draw(Plan p,V a,V b,bool dash=false)
            {
                var s=new Seg(a,b,"s"+p.Edges.Count);
                p.Edges.Add(s);
                if(dash)p.Dashed.Add(s.Id);
                return s;
            }
            foreach(string test in new[]{"exact","bare","label","block","short"})
            {
                var p=Blank();
                if(test=="label")p.Labels.Add(new(P(100,100),false,true,false,false,"mark"));
                if(test=="block")p.Devices.Add(Box.Of(P(60,60),P(180,180)));
                var s=new Spatial(p);
                void Rim(V start,V finish,Seg left,Seg right)
                {
                    var id=s.r.GroupId;
                    s.r.Groups.Add(new(id,"wall_partition","",1,["offset_outline"],start));
                    s.r.Walls.Add(new("w"+id,id,new(start,finish,left.Id,240),"medial_axis_double",[left.Id,right.Id]));
                }
                Rim(P(-4000,120),P(0,120),Draw(p,P(-4000,0),P(0,0)),
                    Draw(p,P(-4000,240),P(test=="short"?190:240,240),true));
                Rim(P(120,-3700),P(120,0),Draw(p,P(0,0),P(0,-3700)),
                    Draw(p,P(240,test=="bare"?0:240),P(240,-3700),true));
                s.SurveyRim();
                Check(Math.Abs(s.r.Walls[0].Edge.Length-(test=="exact"?4240:4000))<.01,"corner "+test);
            }
            foreach(bool full in new[]{true,false})
            {
                var p=Blank();
                var s=new Spatial(p);
                foreach(int x in new[]{0,2200})
                {
                    int inside=x==0?120:x-120,outside=x==0?-120:x+120;
                    var a=Draw(p,P(inside,-2000),P(inside,0));
                    var b=Draw(p,P(outside,-2000),P(outside,240),true);
                    string id=s.r.GroupId;
                    s.r.Groups.Add(new(id,"wall_partition","",1,["offset_outline"],P(x,0)));
                    s.r.Walls.Add(new("w"+id,id,new(P(x,-2000),P(x,0),a.Id,240),
                        "medial_axis_double",[a.Id,b.Id]));
                }
                Draw(p,P(-120,240),P(2320,240),true);
                if(full)Draw(p,P(120,0),P(2080,0));
                s.SurveyRim();
                Check(s.r.Walls.Count==(full?3:2)&&s.r.Walls.All(w=>w.Status==Result.Preview),"measured return");
            }
            foreach(int excess in new[]{0,1,3})
            {
                var p=Blank();
                var s=new Spatial(p);
                var votes=new List<SemanticNet.Vote>();
                p.Survey=new(votes,false,0);
                foreach(int x in new[]{0,8500})
                {
                    var ring=new[]{Draw(p,P(x,0),P(x+5500,0)),Draw(p,P(x+5500,0),P(x+5500,4600)),
                        Draw(p,P(x+5500,4600),P(x,4600)),Draw(p,P(x,4600),P(x,0))};
                    foreach(int i in new[]{0,1,3})
                    {
                        var e=ring[i];var delta=e.U.Left*(-mirror*70);
                        var mate=Draw(p,e.A+delta,e.B+delta+e.U*(70*excess));
                        votes.Add(new(e with {A=e.A+delta*.5,B=e.B+delta*.5,Width=70},1,.99,2,0));
                    }
                    s.jointCells.Add(new(ring,5500*4600,Box.Around(ring.Select(t=>t.A))));
                }
                s.ResolvePanels();
                Check(s.r.Walls.Count==(excess<=1?6:0),"asymmetric supports");
            }
            foreach(string test in new[]{"paired","single","transport","plain","cross","unequal"})
            {
                var p=Blank();
                void Station(int x,bool changed)
                {
                    V Q(int dx,int dy)=>P(x+dx,dy);
                    V[] poly=[Q(0,0),Q(8000,0),Q(8000,5200),Q(changed?4000:5000,5200),
                        Q(changed?4000:5000,7000),Q(0,7000)];
                    for(int i=0;i<poly.Length;i++)Draw(p,poly[i],poly[(i+1)%poly.Length],test!="plain");
                    var box=new Box(new(x+1000,1300),new(x+4300,4200));
                    var hull=Hull.Corners(box).Select(q=>P(q.X,q.Y)).ToArray();
                    p.Devices.Add(Box.Around(hull));p.DeviceFootprints[p.Devices.Last()]=hull;
                }
                Station(0,false);
                if(test!="single")Station(17000,test=="unequal");
                if(test=="transport")p.Labels.Add(new(P(2000,2000),false,false,false,true,"conv"));
                if(test=="cross")p.Devices.Add(Box.Of(P(-1000,2000),P(1000,3200)));
                var r=new Spatial(p).Run();
                new Assembly3d(r).Run();
                Check(r.PreviewPlanClear.Count==r.Fences.Count&&r.Fences.Count==(test=="paired"?12:0)&&r.Fences.All(t=>t.Status==Result.Preview),
                    "guard "+test+" "+r.Fences.Count);
            }
            {
                var p=Blank();
                Draw(p,P(0,0),P(9000,0));Draw(p,P(9000,0),P(9000,5000));
                Draw(p,P(9000,5000),P(0,5000));Draw(p,P(0,5000),P(0,0));Draw(p,P(4500,0),P(4500,5000));
                foreach(int x in new[]{1000,6500})p.Labels.Add(new(P(x,2000),true,false,false,false,"label"+x));
                var r=new Spatial(p).Run();
                new Assembly3d(r).Run();
                Check(r.Walls.Count==7&&r.Walls.Select(w=>w.GroupId).Distinct().Count()==1&&
                    r.PreviewPlanClear.Count==7,"shared room "+r.Walls.Count+" "+r.PreviewPlanClear.Count);
            }
        }
        return count;
    }
}
