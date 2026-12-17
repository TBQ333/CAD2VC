namespace Cad2Vc;

internal sealed partial class Spatial
{
    internal static int CheckJunctionCells()
    {
        int count=0;
        foreach(double angle in new[]{0,.198,Math.PI/2,2.71})
        foreach(int sign in new[]{1,-1})
        foreach(string sample in new[]{"L","tee","cross","split","missing","capped","mismatch","held",
                                       "column","device","door","threshold","paint","label","clearance",
                                       "shoulder","unwitnessed","third","incomplete"})
        {
            var plan=new Plan{InsUnits=4};
            V u=V.Polar(angle);
            V P(double x,double y)=>new V(-1234567.09,786265.01)+u*x+u.Left*(sign*y);
            if(sample=="label")plan.Labels.Add(new(P(0,0),false,true,false,false,"lane"));
            var s=new Spatial(plan); var r=s.r;
            string Line(double x,double y,double x2,double y2)
            {
                string id="wall/s"+plan.Edges.Count;
                plan.Edges.Add(sign==1?new(P(x,y),P(x2,y2),id):new(P(x2,y2),P(x,y),id));
                return id;
            }
            void Add(V start,V end,double width,string[] ids,bool held=false)
            {
                string id="W"+r.Walls.Count,g=r.GroupId;
                var e=sign==1?new Seg(start,end,id,width):new Seg(end,start,id,width);
                r.Groups.Add(new(g,"wall_partition","test",1,["measured_common_support"],e.Mid,"VERIFIED"));
                r.Walls.Add(new(id,g,e,"medial_axis_double",ids,held?Result.Preview:"VERIFIED"));
            }
            bool through=sample is "tee" or "cross";
            bool cross=sample=="cross";
            bool narrow=sample is "shoulder" or "unwitnessed";
            bool raw=sample is "third" or "incomplete";
            double back=sample switch{"split"=>0,"missing"=>134,_=>140};
            Add(P(-3520,0),P(-140,0),180,[Line(-3520,90,-140,90),Line(-3520,-90,cross?-140:back,-90)]);
            if(sample=="split")Line(0,-90,140,-90);
            double y=sample=="clearance"?99:90;
            Add(P(0,2480),P(0,y),280,[Line(-140,2480,-140,y),Line(140,2480,140,
                narrow?sample=="shoulder"?30:40:through||raw?90:-90)],sample=="held");
            if(narrow)Add(P(140,-30),P(4000,-30),120,[Line(140,30,4000,30),Line(140,-90,4000,-90)]);
            if(raw)
            {
                Line(140,-90,3600,-90);
                if(sample=="third")Line(140,90,3600,90);
            }
            if(through)Add(P(140,0),P(3600,0),180,[Line(140,90,3600,90),Line(140,-90,3600,-90)]);
            if(cross)Add(P(0,-90),P(0,-2490),280,[Line(-140,-2490,-140,-90),Line(140,-2490,140,-90)]);
            if(sample=="capped")Line(-140,-90,-140,90);
            if(sample=="mismatch")foreach(string id in r.Walls[1].Sources)plan.StrokeLayers[id]=17;
            if(sample=="column")r.Columns.Add(new("C0","test",new(P(0,0),180,180,0,"circle","p")));
            if(sample=="device")s.islands.Add(Box.Of(P(0,0),P(10,25)).Grow(40));
            if(sample=="threshold")r.Openings.Add(new("O1","W0","passage",P(0,0),1100,[],Gross:1100,Axis:u));
            if(sample=="door")
            {
                var leaf=new LeafSector(P(-800,-600),u,u.Left*sign,1050);
                var bound=Assembly3dGeometry.BoxPoly(P(-800,-600),u,100,200);
                r.DoorMotion=new(new Result.ReservedSwing[]{new(bound,[leaf])},m=>m.Bounds);
            }
            if(sample=="paint")plan.Obstructions.Add(new("h",Assembly3dGeometry.BoxPoly(P(0,0),u,140,80)));
            if(sign<0)r.Walls.Reverse();
            double Area()=>r.Walls.Sum(w=>w.Edge.Length*w.Edge.Width);
            double before=Area();
            s.CloseMeasuredJunctions();
            s.CloseMeasuredJunctions();
            bool close=sample is "L" or "tee" or "cross" or "split" or "shoulder" or "third";
            var polys=r.Walls.Select(w=>Assembly3dGeometry.Rect(w.Edge.A,w.Edge.B,w.Edge.Width)).ToArray();
            if(Math.Abs((Area()-before)-(close?180*280:0))>.005||
               polys.Where((p,i)=>polys.Take(i).Any(q=>Assembly3dGeometry.Intersects(p,q))).Any()||
               r.Groups.Count(g=>g.Evidence.Contains("measured_junction_cap"))!=(close?1:0))
            {
                Console.Error.WriteLine($"junction {sample} {sign} {angle} area={Area()-before}, expected={close}");
                throw new InvalidDataException();
            }
            count++;
        }
        Console.WriteLine($"PASS measured junction cells={count}");
        return count+CheckRetracedWalls();
    }

    // Exercise the complete detector as well as the junction builder.
    // Duplicates can be drawn in either direction. A distinct third rail
    // must still veto the same pair in the absence of supporting evidence.
    static int CheckRetracedWalls()
    {
        int count=0;
        foreach(double angle in new[]{0,.267,-.693,Math.PI*.5})
        foreach(bool scramble in new[]{false,true})
        foreach(string kind in new[]{"same","exact","extra","nested","stagger","corner"})
        {
            var plan=new Plan{InsUnits=4};
            V u=V.Polar(angle);
            V P(double x,double y)=>new V(-6247171.5,811932.63)+u*x+u.Left*y;
            void Trace(V a,V b,string prefix="cell")
            {
                plan.Edges.Add(new(a,b,prefix+"/r"+plan.Edges.Count));
            }
            Trace(P(-4660,90),P(-130,90));
            Trace(P(130,-90),P(-4660,-90));
            double lead=kind=="exact"?0:.001;
            Trace(P(-130+lead,90),P(-4660+lead,90),kind=="nested"?"copy":"cell");
            if(kind=="extra")Trace(P(-4660,0),P(-130,0));
            if(kind=="stagger")Trace(P(-4660,80),P(-130,80));
            if(kind=="corner")
            {
                Trace(P(-130,90),P(-130,2930));
                Trace(P(130,-90),P(130,2930));
            }
            if(scramble)plan.Edges.Reverse();
            var r=new Spatial(plan).Run();
            var walls=r.Walls.Where(w=>w.Status=="VERIFIED").ToArray();
            int expected=kind switch{"extra" or "stagger"=>0,"corner"=>2,_=>1};
            if(walls.Length!=expected||expected>0&&walls.Count(w=>w.Sources.Distinct().Count()==(kind=="exact"?2:3))!=1||
               kind=="exact"&&plan.InfoCounts.GetValueOrDefault("EXACT_EDGE_DUPLICATE")!=1||
               kind=="corner"&&Math.Abs(walls.Sum(w=>w.Edge.Width*w.Edge.Length)-(4790*180+2840*260))>.5)
            {
                Console.Error.WriteLine($"Retraced walls {kind} {scramble} {angle} walls={walls.Length}");
                throw new InvalidDataException();
            }
            count++;
        }
        Console.WriteLine($"PASS retraced faces={count}");
        return count;
    }
}
