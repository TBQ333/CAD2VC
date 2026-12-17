namespace Cad2Vc;

// Procedural evidence only. Verify scale and handedness independently
// of how entities, layers and coordinates were authored.
internal sealed partial class Spatial
{
    internal static int CheckPerimeter()
    {
        int n=0;
        void Check(bool ok,string kind)
        {
            if(!ok)throw new InvalidDataException("perimeter: "+kind);
            n++;
        }
        foreach(double angle in new[]{0,.475,Math.PI/4,Math.PI/2,2.1,-1.319})
        foreach(int mirror in new[]{1,-1})
        {
            V u=V.Polar(angle),v=u.Left*mirror;
            V P(double x,double y)=>new V(3124578.9,-475771.33)+u*x+v*y;
            var spans=Enumerable.Range(0,25).Select(i=>i%2==0?u*(8900-i):v*(3950+i)).ToList();
            spans.Add(V.Polar(.29+angle)*13000);
            var axes=Decode.DominantAxes(spans);
            Check(Math.Abs(u.Cross(axes.X))<1e-8,"dominant direction");
            var point=P(22,3401);
            Check(axes.World(axes.Local(point)).Distance(point)<1e-6,"WCS round trip");
            double local=axes.Local(v).Angle*180/Math.PI;
            Check(V.Polar(axes.Yaw(local)*Math.PI/180).Distance(v)<1e-9,"model heading");
            spans.Reverse();
            Check(Decode.DominantAxes(spans)==axes,"order");
            Check(Decode.DominantAxes(Enumerable.Repeat(u*5400,40).ToList())==DrawingAxes.Identity,
                "parallel equipment tracks alone");
            foreach(string kind in new[]{"ok","one","moved","nonconcentric","obstacle"})
            {
                var p=new Plan{InsUnits=4};
                var a=new Spatial(p);
                foreach(double radius in new[]{1850d,2010d})
                {
                    if(kind=="one"&&radius==2010)continue;
                    var center=P(kind=="nonconcentric"&&radius==2010?42:0,0);
                    p.KeepBend(new(center,radius,P(radius,0),P(0,radius),"s/a"+radius));
                }
                a.r.Walls.Add(new("A","G1",new(P(1930,-2600),P(1930,0),"s/d",160),
                    "medial_axis_double",["s/x","s/y"],"VERIFIED"));
                a.r.Walls.Add(new("B","G2",new(P(-3900,1930),P(kind=="moved"?-10:0,1930),"s/w",160),
                    "medial_axis_double",["s/z","s/t"],"VERIFIED"));
                if(kind=="obstacle")p.Devices.Add(Box.Of(P(1365,1365),P(1365,1365)).Grow(200));
                a.ProposeBends();
                Check(a.r.Bends.Count==(kind=="ok"?1:0),"bend "+kind);
                if(kind!="ok")continue;
                var parts=a.r.Bends.Single().Sections;
                Check(parts.Length>=3&&parts.All(t=>Assembly3dGeometry.Area(t.Skin)>0&&
                    t.Skin.All(z=>Math.Abs(z.Distance(P(0,0))-1930)<=80.0001)),"bend material");
                Check(parts.Zip(parts.Skip(1)).All(pair=>pair.First.Skin.Intersect(pair.Second.Skin).Count()==2&&
                    !Assembly3dGeometry.Intersects(pair.First.Skin,pair.Second.Skin)),"joined facets");
            }
            foreach(string kind in new[]{"review","off","no_device","one_face","no_holes","extra_plate","line"})
            {
                var p=new Plan{InsUnits=4,Review=kind!="off"};
                void Edge(V a,V b)=>p.Edges.Add(new(a,b,"work/e"+p.Edges.Count));
                void Post(V center)
                {
                    var corners=Assembly3dGeometry.BoxPoly(center,u,44,44);
                    for(int j=0;j<4;j++)Edge(corners[j],corners[(j+1)%4]);
                    if(kind=="no_holes")return;
                    foreach(var at in Assembly3dGeometry.BoxPoly(center,u,112,112))
                        p.Sections.Add(new(at,13,13,0,"circle","work/b"+p.Sections.Count));
                }
                void Arm(V first,V last,V axis,bool single)
                {
                    foreach(int side in new[]{1,-1})
                    {
                        if(single&&side<0)continue;
                        var offset=axis.Left*(22*side);
                        Edge(first+axis*22+offset,last-axis*22+offset);
                    }
                }
                Post(P(0,0));Post(P(1450,0));Post(P(2900,0));
                Arm(P(0,0),P(2900,0),u,false);
                if(kind!="line")
                {
                    Post(P(-100,80));Post(P(-100,1770));
                    Arm(P(-100,80),P(-100,1770),v,kind=="one_face");
                }
                if(kind=="extra_plate")Post(P(4350,0));
                var analyzer=new Spatial(p);
                var mid=P(1200,950);
                if(kind!="no_device")analyzer.islands.Add(Box.Of(mid,mid).Grow(315));
                analyzer.ReviewBoltedRails();
                var f=analyzer.r.Fences;
                bool expect=kind is "review" or "extra_plate";
                Check(f.Count==(expect?2:0),"guard "+kind);
                if(expect)Check(f.All(t=>t.Status==Result.Preview&&Math.Abs(t.Edge.Width-44)<.01)&&
                    f.Sum(t=>t.Survey!.Stations.Length)==5&&Math.Abs(f.Sum(t=>t.Edge.Length)-4590)<.01,
                    "measured supports only");
            }
            foreach(bool separate in new[]{true,false})
            {
                var p=new Plan{InsUnits=4};
                p.Edges.Add(new(P(-25,-100),P(-25,100),"m/j0"));
                p.Edges.Add(new(P(975,-100),P(975,100),"m/j1"));
                foreach(var (id,offset) in new[]{("m/a/",0d),("m/b/",separate?.2:1e-8)})
                {
                    V L(double x,double y)=>P(x+offset,y);
                    p.Arcs.Add(new(L(0,0),975,L(975,0),L(25,Math.Sqrt(975*975-625)),id+"arc"));
                    p.Edges.Add(new(L(-25,0),L(-25,975),id+"l"));
                    p.Edges.Add(new(L(25,0),L(25,975),id+"r"));
                    p.Edges.Add(new(L(-25,0),L(25,0),id+"a"));
                    p.Edges.Add(new(L(-25,975),L(25,975),id+"b"));
                }
                var analyzer=new Spatial(p);
                analyzer.MeasureSwingSymbols();
                Check(analyzer.measuredSwings.Count==(separate?0:1),"coincident leaf instances");
            }
            {
                var p=new Plan{Review=true,InsUnits=4};
                var result=new Result(p);
                var shutter=new Seg(P(-1200,0),P(1200,0),"opening",160);
                result.ReserveShutterAccess([shutter]);
                V[] Footprint(double x,double y)=>Assembly3dGeometry.BoxPoly(P(x,y),u,1200,600);
                Check(result.BlocksShutterAccess(Footprint(0,380)),"shutter face");
                Check(result.BlocksShutterAccess(Footprint(-1650,-830)),"other side partial overlap");
                Check(!result.BlocksShutterAccess(Footprint(1800,500)),"beside reveal");
                Check(!result.BlocksShutterAccess(Footprint(0,-1580)),"beyond approach");
                var profile=Enumerable.Range(0,25).Select(i=>new Seg(new(-600+i*50,-300),
                    new(-600+i*50,300),"profile")).ToArray();
                var unit=new EquipmentOccurrence("at-gate",1,"",P(0,380),new(1200,600),
                    angle*180/Math.PI,mirror<0,profile,true);
                p.DeviceOccurrences.AddRange([unit,unit with {Path="beside",Center=P(2550,380)}]);
                new Assembly3d(result).Run();
                Check(result.Equipment is [{SourceId:"beside"}]&&result.ReviewFamilies is [{Observed:2,Eligible:1}],
                    "keep unrelated stations of the same family");
            }
            foreach(bool broken in new[]{true,false})
            {
                var p=new Plan{InsUnits=4};
                void Edge(V a,V b)=>p.Edges.Add(new(a,b,"floor/e"+p.Edges.Count));
                var box=new[]{P(-850,-1300),P(850,-1300),P(850,1300),P(-850,1300)};
                for(int j=0;j<4;j++)Edge(box[j],box[(j+1)%4]);
                Edge(box[0],box[2]);
                if(!broken)Edge(box[1],box[3]);
                Check(CrossedCore(p.Edges.ToArray(),u,v,P(0,0),3650,1800)!=broken,"lift symbol");
            }
        }
        return n;
    }
}
