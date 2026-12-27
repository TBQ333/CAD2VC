using System.Text;

namespace Cad2Vc;

internal sealed class Diagram(Result r)
{
    readonly Index<Seg> geometry=new(r.Source.Edges,e=>e.Box);
    readonly Index<Section> symbols=new(r.Source.Sections,p=>Box.Of(p.Center,p.Center).Grow(Math.Max(p.Width,p.Depth)));
    // Compare all choices at the same metric scale in the actual drawing
    // orientation. The arrow is model +X, not a claimed process direction.
    void Comparison(string path,Result.ReviewFamily family)
    {
        var s=family.Sample with {Angle=r.Source.Axes.Yaw(family.Sample.Angle)};
        var output=new StringBuilder(65536);
        output.Append("<svg xmlns='http://www.w3.org/2000/svg' viewBox='-7500 -7500 15000 15000' width='1000' height='1000'>")
            .Append("<rect x='-7500' y='-7500' width='15000' height='15000' fill='#0e1929'/>");
        void Text(int x,int y,int size,string text,string color="dde9f5")
        {
            output.Append($"<text x='{x}' y='{y}' fill='#{color}' font-size='{size}'>")
                .Append(System.Security.SecurityElement.Escape(text)).Append("</text>");
        }
        Text(-6860,-6630,430,$"{family.Group}   设备俯视对照    {family.Eligible} / {family.Observed} 个位置可确认");
        Text(-6860,-6030,278,$"样例朝向 {s.Angle:F1}°   {(s.Mirrored?"镜像族，单独确认左右手":"正向族")}   灰线为 CAD，箭头为模型 +X 轴","94bed8");
        var heading=V.Polar(s.Angle*Math.PI/180);
        var rect=Assembly3dGeometry.BoxPoly(default,heading,s.Size.X,s.Size.Y);
        var bounds=Box.Around(rect);
        double scale=Math.Min(5650/bounds.Size.X,4090/bounds.Size.Y);
        void Panel(int n,Result.SimilarModel? option)
        {
            int x=n%2==0?-3530:3530,y=n<2?-2730:3290;
            output.Append($"<rect x='{x-3390}' y='{y-2910}' width='6780' height='5740' fill='#17273a'/>");
            string title=option==null?"C   按 CAD 长宽占位":$"B{n}   {option.Model.Display}";
            Text(x-3090,y-2390,Math.Min(340,5500/Math.Max(1,title.Length)),title,"ffcf89");
            string size=option==null?$"{s.Size.X:F0} × {s.Size.Y:F0} mm":
                $"{option.Model.Size.X:F0} × {option.Model.Size.Y:F0} × {option.Model.Height:F0} mm    +{90*option.Quarter}°";
            if(option is not null&&option.HeadingGap<.035)size+="   核对正反";
            Text(x-3090,y+2450,Math.Min(282,6000/size.Length),size);
            void Draw(IEnumerable<Seg> lines,V u,string color,int pen)
            {
                V Point(V p)=>new(x+scale*p.Dot(new(u.X,-u.Y)),y-scale*p.Dot(new(u.Y,u.X)));
                output.Append($"<path fill='none' stroke='#{color}' stroke-width='{pen}' d='");
                foreach(var line in lines.Take(6000))
                {
                    var a=Point(line.A);var b=Point(line.B);
                    output.Append($"M{a.X:F1} {a.Y:F1}L{b.X:F1} {b.Y:F1}");
                }
                output.Append("'/>");
            }
            var u=option==null?heading:V.Polar(heading.Angle+option.Quarter*Math.PI/2);
            Draw(s.UprightProfile(),heading,option==null?"94c7e4":"5d748c",19);
            var source=Assembly3dGeometry.BoxPoly(default,new(1,0),s.Size.X,s.Size.Y);
            Draw(Enumerable.Range(0,4).Select(k=>new Seg(source[k],source[(k+1)%4],"")),heading,"4eccad",22);
            if(option!=null)Draw(option.Model.Profile(),u,"86f2dc",21);
            double k0=880/scale;
            Draw([new(default,new(k0,0),""),new(new(k0*.68,k0*.20),new(k0,0),""),
                new(new(k0*.68,-k0*.20),new(k0,0),"")],u,"ff985f",65);
        }
        Panel(0,null);
        for(int i=0;i<family.Options.Count;i++)Panel(i+1,family.Options[i]);
        Text(-6860,6950,250,"B 仅供人工选型，不能确认型号。反向时在选项后加 R。C 用于尺寸占位。","aac3d8");
        output.Append("</svg>");
        Program.Atomic(path,Encoding.UTF8.GetBytes(output.ToString()));
    }

    public void Save(string path,V p,string? focus=null,Seg? suggestion=null)
    {
        if(r.ReviewFamilies.FirstOrDefault(f=>f.Group==focus) is {} family)
        {Comparison(path,family);return;}
        var axes=r.Source.Axes;
        Box clip=Box.Of(p,p).Grow(7500*(Math.Abs(axes.X.X)+Math.Abs(axes.X.Y)));
        StringBuilder sb=new();
        sb.Append("<svg xmlns='http://www.w3.org/2000/svg' viewBox='-7500 -7500 15000 15000' width='900' height='900'>")
          .Append("<rect x='-7500' y='-7500' width='15000' height='15000' fill='#111c2b'/><g transform='scale(1,-1)' fill='none'>");
        void Stroke(Seg e,string color,double width)
        {
            // Clip numerically, so exported SVG doesn't contain full lengths or coordinates.
            double lo=0,hi=1;
            bool Test(double a,double delta)
            {
                if(delta==0) return Math.Abs(a)<=7500;
                double x=(-7500-a)/delta,y=(7500-a)/delta;
                lo=Math.Max(lo,Math.Min(x,y)); hi=Math.Min(hi,Math.Max(x,y));
                return hi>=lo;
            }
            var u=axes.World(e.A-p);var world=axes.World(e.D);
            if(!Test(u.X,world.X)||!Test(u.Y,world.Y)) return;
            var a=u+world*lo; var b=u+world*hi;
            sb.Append($"<path d='M{a.X:F2} {a.Y:F2}L{b.X:F2} {b.Y:F2}' stroke='#{color}' stroke-width='{width:F1}'/>");
        }
        void Symbol(Section s,string color,int stroke)
        {
            var c=axes.World(s.Center-p);
            if(Math.Abs(c.X)>7500||Math.Abs(c.Y)>7500)return;
            if(s.Shape=="circle") sb.Append($"<circle cx='{c.X:F2}' cy='{c.Y:F2}' r='{s.Width/2:F2}' stroke='#{color}' stroke-width='{stroke}'/>");
            else sb.Append($"<rect x='{-s.Width/2:F2}' y='{-s.Depth/2:F2}' width='{s.Width:F2}' height='{s.Depth:F2}' transform='translate({c.X:F2},{c.Y:F2}) rotate({axes.Yaw(s.Yaw):F4})' stroke='#{color}' stroke-width='{stroke}'/>");
        }
        foreach(var s in geometry.Query(clip).Take(25000)) Stroke(s,"748598",11);
        foreach(var s in symbols.Query(clip).Take(10000)) Symbol(s,"748598",11);
        foreach(var w in r.Walls.Where(w=>clip.Touch(w.Edge.Box)))
            if(w.GroupId!=focus&&w.Status!="RED_UNRESOLVED")
                Stroke(w.Edge,w.Status=="VERIFIED"?"34e0bc":"a898cf",w.Status=="VERIFIED"?36:26);
        foreach(var c in r.Columns.Where(c=>clip.Grow(1500).Contains(c.Shape.Center))) Symbol(c.Shape,"ffb347",42);
        foreach(var f in r.Fences.Where(f=>clip.Touch(f.Edge.Box)))
            Stroke(f.Edge,f.GroupId==focus?"ffca72":"c980ff",f.GroupId==focus?85:42);
        foreach(var w in r.Walls.Where(w=>w.GroupId==focus&&clip.Touch(w.Edge.Box)))
            Stroke(w.Edge,"ffca72",85);
        foreach(var o in r.Openings.Where(o=>clip.Contains(o.Center)))
        {
            var delta=o.Axis*(o.Width*.5);
            Stroke(new(o.Center-delta,o.Center+delta,o.Id),"f28f9f",90);
        }
        if(focus!=null)
            foreach(var s in geometry.Query(clip).Take(25000).Where(s=>r.Highlight(focus,s.Id)).Take(512))
                Stroke(s,"ffca72",55);
        if(suggestion is {} ai)Stroke(ai,"ffda51",110);
        sb.Append("</g><text x='-7260' y='7180' fill='#eee' font-size='240'>15 m | plan candidates only</text></svg>");
        Program.Atomic(path,Encoding.UTF8.GetBytes(sb.ToString()));
    }
}
