using System.IO.Compression;

namespace Cad2Vc;

internal static class ReviewChecks
{
    public static int Run()
    {
        int tests=0;
        void Assert(bool value)
        {
            if(!value){Console.Error.WriteLine("Review check "+tests);throw new InvalidDataException();}
            tests++;
        }
        static Seg L(double a,double b,double c,double d)=>new(new(a,b),new(c,d),"s");
        Seg[] profile=[L(-1000,-300,1000,-300),L(1000,-300,1000,300),L(1000,300,-1000,300),
            L(-1000,300,-1000,-300),..Enumerable.Range(0,24).Select(i=>L(-940+80*i,-300,-940+80*i,300))];
        using var output=new MemoryStream();
        using(var zip=new ZLibStream(output,CompressionLevel.Fastest,true))
        using(var sink=new BinaryWriter(zip))
        foreach(var edge in profile)
        {
            foreach(double v in new[]{edge.A.X,edge.A.Y,edge.B.X,edge.B.Y})
                sink.Write((short)Math.Round(v*30));
            sink.Write((short)0);
        }
        var model=new TopviewRow("Straight","Conveyors",new(2000,600),new(230,110),-10,700,output.ToArray(),"Straight");
        var catalog=new TopviewCatalog([model,model with {Key="Car",Category="Mobile Robots"},
            model with {Key="Bend",Display="90 degree curve"},
            model with {Key="Wide",Size=new(2100,670)}],"INDEXED");
        var sample=new EquipmentOccurrence("station",1,"",new(0,0),model.Size,27,false,profile,true);
        var options=new ReviewModel(catalog);
        Assert(ReviewModel.Plausible(sample)&&options.Suggest(sample) is [{Model.Key:"Straight"}]);
        Assert(options.Suggest(sample with {Name="Storage rack"}).Count==0);
        Assert(!ReviewModel.Plausible(sample with {Name="Operator"})&&
            !ReviewModel.Plausible(sample with {Profile=[..profile,L(-1000,-300,1000,300)]}));
        Assert(ReviewModel.Key(sample)==ReviewModel.Key(sample with {Center=new(240,100),Angle=-36,
            Profile=profile.Reverse().ToArray()}));
        Assert(ReviewModel.Key(sample)!=ReviewModel.Key(sample with {Mirrored=true}));
        foreach(string mode in new[]{"full","lite","off","loss","collision","blocked","aperture","angled","leaf","unbound"})
        {
            var p=new Plan{InsUnits=4,Review=mode!="off"};
            if(mode=="loss")p.Miss("UNKNOWN_UNITS");
            p.DeviceOccurrences.AddRange([sample,sample with {Path="s1",Center=new(5000,0),Angle=-47},
                sample with {Path="s2",Center=new(10000,0),Mirrored=true},
                sample with {Path="s3",Center=new(15000,0),Exact=false}]);
            var r=new Result(p);
            if(mode=="collision")p.DeviceOccurrences.Add(sample with {Path="over",Center=new(200,0)});
            if(mode=="blocked")p.Obstructions.Add(new("unknown",Assembly3dGeometry.BoxPoly(default,new(1,0),80,500)));
            if(mode=="angled")p.Obstructions.Add(new("clear",Assembly3dGeometry.BoxPoly(new(-930,560),new(1,0),90,90)));
            if(mode is "leaf" or "unbound")
            {
                // A review choice cannot invade a measured swing even if
                // the jamb walls have not yet earned a lintel.
                var o=mode=="leaf"?new V(-300,-1000):new V(-600,0);
                Result.ReservedSwing motion=new(Assembly3dGeometry.BoxPoly(o+new V(600,0),new(1,0),1200,200),
                    [new LeafSector(o,new(1,0),new(0,1),1200)]);
                r.DoorMotion=new([motion],s=>s.Bounds);
            }
            if(mode=="aperture")
            {
                foreach(int sign in new[]{-1,1})
                {
                    string key=sign<0?"left":"right";
                    r.Walls.Add(new(key,"A",new(new(sign*1800,0),new(sign*3000,0),key,200),"wide_polyline",[key],"VERIFIED"));
                }
                r.Openings.Add(new("gate","left","open_passage",default,3600,["left","right"],"VERIFIED",
                    Gross:3600,Height:3000,Axis:new(1,0),Peer:"right"));
            }
            new Assembly3d(r).Run(mode=="lite"?null:catalog);
            int expected=mode switch {"off" or "loss"=>0,"collision" or "blocked" or "aperture" or "leaf" or "unbound"=>2,_=>3};
            Assert(r.Equipment.Count==expected&&r.Equipment.All(e=>e.Status==Result.Preview&&e.Catalog==null));
            if(expected>0)Assert(r.ReviewFamilies.Count==2&&r.ReviewFamilies.All(f=>f.Options.Count==(mode=="lite"?0:1))&&
                r.Equipment.Count(e=>e.Mirrored)==1);
        }
        var room=new Plan{Review=true,InsUnits=4,Dimensions=new(SingleWidth:165)};
        V[] p0=[default,new(6200,0),new(6200,4100),new(0,4100)];
        for(int i=0;i<4;i++)room.Edges.Add(new(p0[i],p0[(i+1)%4],"e"+i));
        room.Labels.Add(new(new(300,500),true,false,false,false,"office"));
        var result=new Spatial(room).Run();
        new Assembly3d(result).Run();
        Assert(result.Walls.Count==4&&result.Walls.All(w=>w.Edge.Width==165&&w.Status==Result.Preview&&
            result.PreviewPlanClear.Contains(w.Id)));
        Console.WriteLine($"PASS review and reservation checks={tests}");
        return tests;
    }
}
