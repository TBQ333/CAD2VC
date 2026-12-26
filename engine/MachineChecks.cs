using System.IO.Compression;
namespace Cad2Vc;

internal static class MachineChecks
{
    internal static int Run()
    {
        int n=0;
        void Check(bool ok){if(!ok)throw new InvalidDataException($"equipment test {n}");n++;}
        static Seg L(int x,int y,int a,int b)=>new(new(x,y),new(a,b),"");
        Seg[] frame=[L(-500,-300,500,-300),L(-500,-300,-500,300),L(-500,300,500,300),L(500,300,500,-300)];
        Seg[] strokes=[..frame,..Enumerable.Range(0,28).Select(i=>L(-450+i*10,-250,-450+i*10,50))];
        using var raw=new MemoryStream();
        using(var z=new ZLibStream(raw,CompressionLevel.Fastest,true))
        using(var w=new BinaryWriter(z))
        foreach(var line in strokes)
        {
            foreach(double x in new[]{line.A.X,line.A.Y,line.B.X,line.B.Y})w.Write((short)Math.Round(x*60));
            w.Write((short)0);
        }
        var row=new TopviewRow("a","Machines",new(1000,600),new(15,-12),-20,800,raw.ToArray(),"mill");
        var db=new TopviewCatalog([row,row with {Key="b"},row with {Key="c"}],"INDEXED");
        var m=new ReviewModel(db);
        var part=new EquipmentOccurrence("p",1,"",default,row.Size,0,false,strokes,true);
        foreach(var (label,kind) in new[]{("ROLLER BED","conveyor"),("机器人","robot"),("物料车","cart"),
            ("Robot controller cabinet","accessory"),("CNC","machine"),("walkway","excluded"),("工作台","workstation"),
            ("storage rack","rack"),("mobile AGV","agv"),("Door","excluded"),("地轨","track"),("托盘","container")})
            Check(ReviewModel.Hint(label)==kind);
        Check(m.Classify(part,true) is {Kind:"machine",Basis:"knn"});
        Check(m.Classify(part,false).Kind=="unknown");
        var conflict=part with {Name="robot"};
        Check(m.Suggest(conflict,m.Classify(conflict,true)).Count==0);
        Check(!ReviewModel.Plausible(part with {Name="walk way"}));
        Check(!ReviewModel.Plausible(part with {Profile=frame}));
        Check(ReviewModel.Plausible(part with {Name="料车",Profile=frame}));
        Check(!ReviewModel.Plausible(part with {Name="料车",Profile=frame,Exact=false}));
        Check(ReviewModel.Key(part)!=ReviewModel.Key(part with {Profile=[..frame,..frame,..frame]}));
        foreach(int angle in new[]{0,17,90,147,180,270})
        foreach(bool flip in new[]{false,true})
        {
            V Transform(V p)=>flip?p*(-1):p;
            var a=part with {Angle=angle,Profile=strokes.Select(s=>new Seg(Transform(s.A),Transform(s.B),"")).ToArray()};
            var options=m.Suggest(a,m.Classify(a,true));
            Check(options.Count==3&&options[0].Quarter==(flip?2:0)&&options[0].HeadingGap>.035);
            Check(ReviewModel.Key(a)==ReviewModel.Key(a with {Angle=angle+22,Center=new(345,-12)}));
            Check(ReviewModel.Key(a)!=ReviewModel.Key(a with {Mirrored=true}));
        }
        return n;
    }
}
