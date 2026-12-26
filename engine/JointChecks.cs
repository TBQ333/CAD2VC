namespace Cad2Vc;

internal sealed partial class Spatial
{
    internal static int CheckJointPlacement()
    {
        int count=0;
        void Check(bool valid,string name)
        {
            if(!valid){Console.Error.WriteLine($"joint {count}: {name}");throw new InvalidDataException();}
            count++;
        }
        foreach(double angle in new[]{0,.37,Math.PI/2,2.3})
        foreach(int mirror in new[]{1,-1})
        {
            V u=V.Polar(angle),v=u.Left*mirror;
            V P(double x,double y)=>new V(631594.1,-74613.9)+u*x+v*y;
            var p=new Plan{InsUnits=4,Review=true};
            var a=new Spatial(p);
            Seg Draw(double x,double y,double x1,double y1)
            {
                var s=new Seg(P(x,y),P(x1,y1),"e"+p.Edges.Count);
                p.Edges.Add(s);
                return s;
            }
            var l=Draw(0,0,5000,0);
            var h=Draw(5000,200,0,200);
            var centre=Draw(0,100,5000,100);
            var end=Draw(0,-500,0,700);
            Draw(5000,-500,5000,700);
            var band=Ridge(l,h)!;
            var pairs=new List<Strip>{band,Ridge(l,centre)!,Ridge(h,centre)!};
            var lines=p.Edges.ToArray();
            var site=new Index<int>(Enumerable.Range(0,lines.Length),i=>lines[i].Box);
            var blocked=a.RawRailVetoes(pairs,lines,site,out _);
            bool Selected()=>a.ResolveBands(pairs,blocked,_=>true,[],lines,site).SetEquals([band]);
            a.partitionWidths[0]=[200];
            p.Dashed.Add(centre.Id);
            Check(!Selected(),"no inference");
            p.Survey=new(SemanticNet.Detect(p,out var limited),limited,0);
            Check(Selected(),"anchored double skins with dashed guide");
            p.Dashed.Clear();
            Check(!Selected(),"competing solid line");
            p.Dashed.UnionWith([centre.Id,end.Id]);
            Check(!Selected(),"missing bearing");
            p.Dashed.Remove(end.Id);
            p.Survey=new([new(band.Axis,2,.99,2,0)],false,0);
            Check(!Selected(),"machine prediction");
            p.Survey=new([new(band.Axis with {Width=250},0,.99,2,0)],false,0);
            Check(!Selected(),"wrong width");
            p.Survey=new([new(band.Axis,0,.99,2,0)],false,0);
            a.partitionWidths.Clear();
            Check(!Selected(),"unknown wall family");

            var votes=new List<SemanticNet.Vote>();
            p.Survey=new(votes,false,0);
            void Cell(int x)
            {
                var ring=new[]{Draw(x,0,x+4800,0),Draw(x+4800,0,x+4800,4200),
                    Draw(x+4800,4200,x,4200),Draw(x,4200,x,0)};
                foreach(int i in new[]{0,1,3})
                {
                    var s=ring[i];
                    var delta=s.U.Left*(-mirror*60);
                    p.Edges.Add(new(s.A+delta,s.B+delta,"e"+p.Edges.Count));
                    votes.Add(new(s with {A=s.A+delta*.5,B=s.B+delta*.5,Width=60},1,.98,2,0));
                }
                a.jointCells.Add(new(ring,4800*4200,Box.Around(ring.Select(s=>s.A))));
            }
            Cell(20000);
            a.ResolvePanels();
            Check(a.r.Walls.Count==0,"single box");
            Cell(27000);
            a.ResolvePanels();
            Check(a.r.Walls.Count==6&&a.r.Walls.All(w=>w.Status==Result.Preview&&
                w.Edge.Width==60&&w.Sources.Length==2),"repeated open panels "+a.r.Walls.Count);
            Check(a.r.Walls.All(w=>Math.Abs((w.Edge.Mid-P(0,4200)).Dot(v))>1000),"access left open");
        }
        foreach(var kind in new[]{"supported","transport","plain","unlabelled","single","crossed"})
        {
            var p=new Plan{InsUnits=4,Review=true};
            V[] corners=[new(0,0),new(26000,0),new(26000,23000),new(0,23000)];
            for(int i=0;i<4;i++)
            {
                string id="rim"+i;
                p.Edges.Add(new(corners[i],corners[(i+1)%4],id));
                if(kind!="plain")p.Dashed.Add(id);
            }
            p.Devices.Add(new(new(5000,5000),new(11000,17000)));
            if(kind!="single")p.Devices.Add(new(new(14000,5000),new(21000,17000)));
            if(kind=="crossed")p.Devices.Add(new(new(-1000,5000),new(1000,7000)));
            if(kind!="unlabelled")p.Labels.Add(new(new(2000,2000),false,false,true,kind=="transport","note"));
            var r=new Spatial(p).Run();
            Check(r.Fences.Count==(kind=="supported"?4:0),"wide perimeter "+kind);
        }
        return count;
    }
}
