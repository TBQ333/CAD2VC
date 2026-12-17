namespace Cad2Vc;

internal sealed partial class Assembly3d
{
    internal static int CheckFenceStations()
    {
        int count=0;
        foreach(double angle in new[]{0,.423,Math.PI/2,2.78})
        foreach(int flip in new[]{1,-1})
        foreach(bool reverse in new[]{true,false})
        foreach(string sample in new[]{"module","explicit","off_axis","partial","legacy","short_tail","crowded"})
        {
            V u=V.Polar(angle)*flip;
            V P(double x,double y=0)=>new V(-750660.4,3456123)+u*x+u.Left*y;
            var plan=new Plan{InsUnits=4,Review=sample!="legacy"};
            double length=sample=="short_tail"?4140:4850;
            var src=new Seg(P(0),P(length),"rail");
            plan.Edges.Add(src);
            var r=new Result(plan);
            r.Groups.Add(new("G","fence_ring","rail",1,["post_support"],src.Mid,"VERIFIED"));
            r.Fences.Add(new("F","G",reverse?new(src.B,src.A,src.Id):src,true,true,"D","VERIFIED"));
            void Post(int x,double y=0,int size=106)=>
                plan.Sections.Add(new(P(x,y),size,size,angle*180/Math.PI,"rect","pin"+x));
            Post(0); Post((int)length);
            if(sample is "explicit" or "legacy" or "partial" or "crowded")Post(1450);
            if(sample is "explicit" or "legacy")Post(2860);
            if(sample=="off_axis")Post(1450,.1);
            if(sample=="crowded")Post(1500);
            var scene=new Assembly3d(r);
            scene.Run();
            double[] expected=sample switch
            {
                "explicit"=>[0,1450,2860,4850],
                "partial"=>[0,1450,3450,4850],
                "short_tail"=>[0,1380,2760,4140],
                _=>[0,2000,4000,4850]
            };
            var posts=scene.bodies.Where(b=>b.Role=="fence_post").ToArray();
            if(scene.partial||scene.clashes.Count!=0||posts.Length!=expected.Length||
               expected.Any(x=>!posts.Any(p=>p.Anchor!.Value.Distance(P(x))<.001))||
               scene.spans.Count!=expected.Length-1||scene.spans.Any(seg=>seg.A.Distance(seg.B)>Module+.001)||
               sample=="explicit"&&posts.Any(p=>Math.Abs(Assembly3dGeometry.Area(p.Polygon!)-106*106)>.01)||
               scene.heldOwners.Contains("F")!=(sample=="crowded"))
            {
                Console.Error.WriteLine($"Fence stations {sample} {angle} {flip} {reverse}");
                throw new InvalidDataException();
            }
            count++;
        }
        Console.WriteLine($"PASS measured fence stations={count}");
        return count;
    }
}
