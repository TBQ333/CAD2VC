namespace Cad2Vc;

internal sealed partial class Assembly3d
{
    internal static int CheckColumnJambs()
    {
        int count=0;
        foreach(double angle in new[]{0,.481,Math.PI/2,-1.8})
        foreach(int sign in new[]{1,-1})
        foreach(string kind in new[]{"measured","reversed","perpendicular","tall","fullHeight","gap","touch",
                                       "short","round","obstruction","motion","disabled","weak","unverified"})
        {
            var p=new Plan{InsUnits=4,Review=kind!="disabled",Dimensions=new(
                Column:kind=="short"?2700:kind=="tall"?4600:3000,Door:kind=="fullHeight"?3000:2100)};
            var r=new Result(p);
            V u=V.Polar(angle);
            V P(double x,double y)=>new V(4217234.9,-1524677.3)+u*x+u.Left*(y*sign);
            V hinge=P(0,0),peer=P(1240,0);
            var host=kind=="perpendicular"?new Seg(P(-110,-1700),P(-110,110),"w",220):
                new Seg(P(-1670,0),hinge,"w",220);
            r.Groups.Add(new("gw","wall_partition","host",1,["measured_common_support","height_unconfirmed"],
                host.Mid,"VERIFIED"));
            r.Walls.Add(new("W","gw",host,"medial_axis_double",["a","b"],"VERIFIED"));
            string status=kind=="unverified"?Result.Preview:"VERIFIED";
            var center=P(1590+(kind=="gap"?1:0),kind=="touch"?370:0);
            r.Groups.Add(new("gc","column_grid","frame",1,["frame_symbol","measured_abutment"],center,status));
            r.Columns.Add(new("C","gc",new(center,700,700,angle*180/Math.PI,kind=="round"?"circle":"rect","c"),status));
            var gap=kind=="reversed"?new Seg(peer,hinge,"d",220):new Seg(hinge,peer,"d",220);
            var sweep=new Result.ReservedSwing(Assembly3dGeometry.Rect(hinge,peer,220),[new(hinge,u,u.Left*sign,1240)]);
            r.DoorMotion=new(new[]{sweep},x=>x.Bounds);
            var actual=new Result.JambSpan(gap,sweep,kind=="weak"?["left","right"]:["left","right","arc"]);
            r.MeasuredJambs.Add(actual);
            r.MeasuredJambs.Add(actual);
            if(kind is "motion" or "obstruction")
                p.Obstructions.Add(new("x",Assembly3dGeometry.BoxPoly(P(470,kind=="motion"?750:0),u,140,90)));
            var model=new Assembly3d(r);
            model.Run();
            bool valid=kind is "measured" or "reversed" or "perpendicular" or "tall" or "fullHeight";
            if(model.partial||model.clashes.Count!=0||model.intrusions.Count!=0||
                model.voids.Count!=(valid?1:0)||r.Openings.Count!=model.voids.Count||
                model.bodies.Count(b=>b.Role=="lintel")!=(valid&&kind!="fullHeight"?1:0)||
                valid&&(r.Openings.Single().Axis.Dot(u)<.99999||r.Openings.Single().Peer!="C"||
                    !r.StructuralPlanClear.Contains("W")||!r.StructuralPlanClear.Contains("C")||
                    Math.Abs(r.ColumnJambDepth.Single().Value-220)>.01))
            {
                Console.Error.WriteLine($"Column jamb {kind} {angle} {sign} count={r.Openings.Count}");
                throw new InvalidDataException();
            }
            count++;
        }
        Console.WriteLine($"PASS column supported openings={count}");
        return count;
    }
}
