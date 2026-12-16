using System.Text;

namespace Cad2Vc;

internal sealed class Diagram(Result r)
{
    readonly Index<Seg> geometry=new(r.Source.Edges,e=>e.Box);
    readonly Index<Section> symbols=new(r.Source.Sections,p=>Box.Of(p.Center,p.Center).Grow(Math.Max(p.Width,p.Depth)));
    public void Save(string path,V p)
    {
        Box clip=Box.Of(p,p).Grow(7500);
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
            var u=e.A-p;
            if(!Test(u.X,e.D.X)||!Test(u.Y,e.D.Y)) return;
            var a=u+e.D*lo; var b=u+e.D*hi;
            sb.Append($"<path d='M{a.X:F2} {a.Y:F2}L{b.X:F2} {b.Y:F2}' stroke='#{color}' stroke-width='{width:F1}'/>");
        }
        void Symbol(Section s,string color,int stroke)
        {
            var c=s.Center-p;
            if(s.Shape=="circle") sb.Append($"<circle cx='{c.X:F2}' cy='{c.Y:F2}' r='{s.Width/2:F2}' stroke='#{color}' stroke-width='{stroke}'/>");
            else sb.Append($"<rect x='{-s.Width/2:F2}' y='{-s.Depth/2:F2}' width='{s.Width:F2}' height='{s.Depth:F2}' transform='translate({c.X:F2},{c.Y:F2}) rotate({s.Yaw:F4})' stroke='#{color}' stroke-width='{stroke}'/>");
        }
        foreach(var s in geometry.Query(clip).Take(25000)) Stroke(s,"748598",11);
        foreach(var s in symbols.Query(clip).Take(10000)) Symbol(s,"748598",11);
        foreach(var w in r.Walls.Where(w=>clip.Touch(w.Edge.Box))) Stroke(w.Edge,"34e0bc",36);
        foreach(var c in r.Columns.Where(c=>clip.Grow(1500).Contains(c.Shape.Center))) Symbol(c.Shape,"ffb347",42);
        foreach(var f in r.Fences.Where(f=>clip.Touch(f.Edge.Box))) Stroke(f.Edge,"c980ff",42);
        foreach(var o in r.Openings.Where(o=>clip.Contains(o.Center))) Symbol(new(o.Center,205,205,0,"circle",o.Id),"f28f9f",40);
        sb.Append("</g><text x='-7260' y='7180' fill='#eee' font-size='240'>15 m | plan candidates only</text></svg>");
        Program.Atomic(path,Encoding.UTF8.GetBytes(sb.ToString()));
    }
}
