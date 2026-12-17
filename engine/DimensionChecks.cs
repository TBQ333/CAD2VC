namespace Cad2Vc;

internal sealed partial class Assembly3d
{
    internal static int CheckDimensions()
    {
        int count=0;
        foreach(var text in new[]{"4500,7800,2450,3200,1200,180","6100,2400,1600,2200,1400,300",
            "3300,5000,2300,3300,400,100"})
        {
            var d=Dimensions.Parse(text);
            var r=new Result(new Plan{Dimensions=d});
            void Wall(string id,double a,double b)=>r.Walls.Add(new(id,"G",new(new(a,0),new(b,0),id,200),
                "wide_polyline",[id],"VERIFIED"));
            Wall("A",-3000,0);Wall("B",1000,3500);
            r.Columns.Add(new("C","Q",new(new(-1500,0),400,400,0,"rect","profile"),"VERIFIED",true));
            r.Openings.Add(new("O","A","swing_door",new(500,0),1000,["A","B"],"VERIFIED",Gross:1000,Axis:new(1,0),Peer:"B"));
            r.Fences.Add(new("F","K",new(new(-500,5000),new(2900,5000),"p"),true,true,"D","VERIFIED"));
            var model=new Assembly3d(r);
            model.Run();
            if(model.partial||model.clashes.Count+model.intrusions.Count>0||
                model.bodies.Single(b=>b.Role=="column").ZMax!=d.Column||
                model.bodies.Where(b=>b.Role=="wall_body").Max(b=>b.ZMax)!=d.Wall||
                model.bodies.Any(b=>b.Role=="wall_body"&&b.ZMin==d.Column)!=(d.Column<d.Wall)||
                model.bodies.Count(b=>b.Role=="fence_post"&&b.ZMax==d.Fence)!=3||
                model.bodies.Count(b=>b.Role=="fence_panel"&&b.ZMax==d.Fence-100)!=2||
                model.bodies.Count(b=>b.Role=="lintel"&&b.ZMin==d.Door&&b.ZMax==d.Wall)!=(d.Door==d.Wall?0:1)||
                model.voids.Single().Hole.ZMax!=d.Door)throw new InvalidDataException();
            count++;
        }
        foreach(var bad in new[]{"5000,3000,2000,5100,1500,200","3000,0,1000,2100,2000,200",
            "1000.1,2000,500,1000,1000,200","1,2,3,4","NaN,3000,2000,2100,1200,200"})
        {
            try{Dimensions.Parse(bad);throw new InvalidDataException();}
            catch(Exception e) when(e is ArgumentException or FormatException){count++;}
        }
        Console.WriteLine($"PASS drawing profiles={count}");
        return count;
    }
}
