using System.Text.Json;

namespace Cad2Vc;

internal static class OwnershipChecks
{
    internal static int Run()
    {
        int n=0;
        void Check(bool ok,string name)
        {
            if(!ok)throw new InvalidDataException(name);
            Console.WriteLine("PASS ownership "+name);
            n++;
        }
        static Result RunGrid(string mode,double yaw,bool wall)
        {
            var p=new Plan{InsUnits=4};
            var u=V.Polar(yaw*Math.PI/180);
            foreach(int x in new[]{0,7100,14200})
            foreach(int y in new[]{0,8300})
            {
                var center=u*x+u.Left*y;
                string origin=$"M/occurrence{x}_{y}/";
                p.Sections.Add(new(center,790,610,yaw,"rect",origin+"outline"));
                var corners=Assembly3dGeometry.BoxPoly(center,u,790,610);
                bool target=x==0&&y==0;
                if(target&&mode=="shift")corners[1]+=u*2;
                if(target&&mode=="other")origin="M/different/";
                if(target&&mode=="obstacle")p.Obstructions.Add(new("real",Hull.Corners(Box.Of(center,center).Grow(30))));
                p.Obstructions.Add(new(origin+"fill",corners.Reverse().ToArray(),!target||mode!="lost"));
                if(target&&mode=="duplicate")p.Obstructions.Add(new(origin+"second",corners,true));
            }
            if(wall)
            {
                foreach(int side in new[]{-1,1})
                    p.Edges.Add(new(u*(-3000)+u.Left*(side*110),u*17100+u.Left*(side*110),"face"+side));
            }
            var r=new Spatial(p).Run();
            using var report=JsonSerializer.SerializeToDocument(new Assembly3d(r).Run());
            if(report.RootElement.GetProperty("committedClashes").GetInt32()!=0)
                throw new InvalidDataException("material collision");
            return r;
        }
        foreach(double yaw in new[]{0,37,90,173})
        {
            var r=RunGrid("same",yaw,true);
            Check(r.Columns.Count==6&&r.Columns.All(c=>c.Status=="VERIFIED"&&
                c.Shape.Id.Split('+').Length==2&&r.StructuralPlanClear.Contains(c.Id))&&
                r.Walls.Count==1&&r.Walls.All(w=>w.Status=="VERIFIED"&&r.StructuralPlanClear.Contains(w.Id)),
                $"same occurrence rotated {yaw} degrees with trimmed wall");
        }
        foreach(string mode in new[]{"other","shift","obstacle","lost","duplicate"})
        {
            var r=RunGrid(mode,26,false);
            Check(r.Columns.Count==6&&r.Columns.Count(c=>c.Status=="VERIFIED")==5&&
                !r.StructuralPlanClear.Contains(r.Columns.Single(c=>c.Shape.Center==default).Id),
                mode+" stays blocked without vetoing the grid");
        }
        foreach(double angle in new[]{0.0,.652,-1.37})
        {
            V u=V.Polar(angle);
            var p=new Plan{InsUnits=4};
            foreach(int x in new[]{0,7300,14100,15200,22000})
            foreach(int y in new[]{0,8100,16200,24300})
            {
                var pos=u*x+u.Left*y;
                if(x==7300&&y==8100)continue;
                string path=$"M/block{x}_{y}/";
                var s=new Section(pos,810,740,angle*180/Math.PI,"rect",path+"boundary");
                p.Sections.Add(s);
                p.ProfileSymbols[s.Id]=33;
                p.Obstructions.Add(new(path+"paint",Assembly3dGeometry.BoxPoly(pos,u,s.Width,s.Depth),true));
            }
            foreach(int x in new[]{2500,8800})foreach(int y in new[]{4500,11300})
                p.Sections.Add(new(u*x+u.Left*y,700,700,0,"circle",$"station{x}_{y}"));
            var r=new Spatial(p).Run();
            new Assembly3d(r).Run();
            Check(r.Columns.Count==19&&r.Columns.All(c=>c.Status=="VERIFIED"&&c.Shape.Shape=="rect"),
                "joint pair is supported on both axes, missing cell and independent process array are not columns");
        }
        return n;
    }
}