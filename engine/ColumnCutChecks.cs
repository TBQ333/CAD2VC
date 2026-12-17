namespace Cad2Vc;

internal sealed partial class Assembly3d
{
    internal static int CheckColumnCuts()
    {
        int count=0;
        void Need(bool pass,string msg)
        {
            if(!pass)throw new InvalidDataException(msg);
            count++;
        }
        foreach(double angle in new[]{0,.629,-1.17,Math.PI*.5})
        {
            V u=V.Polar(angle);
            V P(double x,double y)=>new V(681420.8,-523260.9)+u*x+u.Left*y;
            V[] Rect(double length,double width)=>Assembly3dGeometry.BoxPoly(P(0,0),u,length,width);
            Need(!ResolvedCut(Rect(12000,.0008)),"tiny strip");
            Need(!ResolvedCut([P(0,0),P(8800,0),P(8800,.00004)]),"triangular cut");
            Need(ResolvedCut(Rect(6000,.12)),"unrelated thin source");
            Need(ResolvedCut([P(0,0),P(9000,0),P(9000,.08)]),"resolved wedge");
            Assembly3d Trial(double start,double end,double y,int height=3000)
            {
                var r=new Result(new Plan{InsUnits=4,Dimensions=new(Column:height)});
                var axis=new Seg(P(start,y),P(end,y),"source",200);
                r.Groups.Add(new("GC","column_grid","frame",1,
                    ["non_collinear_lattice","occupied_corners","rack_spacing_veto"],P(0,0),"VERIFIED"));
                r.Groups.Add(new("GW","wall_partition","wall",1,["measured_common_support"],axis.Mid,"VERIFIED"));
                r.Columns.Add(new("C","GC",new(P(0,0),800,800,angle*180/Math.PI,"rect","section"),"VERIFIED",true));
                r.Walls.Add(new("W","GW",axis,"medial_axis_double",["a","b"],"VERIFIED"));
                var a=new Assembly3d(r);
                a.Run();
                Need(!a.partial&&!a.clashes.Any(),"wall column contact");
                return a;
            }
            Body[] WallPieces(Assembly3d scene)=>scene.bodies.Where(b=>b.OwnerId=="W").ToArray();
            Need(WallPieces(Trial(-400,400.00002,0)).Length==0,"near-coincident column");
            Need(WallPieces(Trial(-400,401,0)).Length==0,"column edge skin");
            Need(WallPieces(Trial(-400,406,0)).Length==1,"measured projection");
            Need(WallPieces(Trial(-100,1400,300.14)).Length==1,"flank film");
            Need(WallPieces(Trial(-100,1400,306)).Length==2,"independent face");
            Need(WallPieces(Trial(-400,401,0,2000)).Any(b=>b.ZMin==2000&&b.ZMax==3000),"short-column cap");
            Need(WallPieces(Trial(400,520,0)).Length==1,"original wall at column end");
        }
        Console.WriteLine($"PASS column cut checks={count}");
        return count;
    }
}
