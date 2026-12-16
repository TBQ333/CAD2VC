using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CSMath;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Cad2Vc;

internal sealed class Decode(bool captureEquipment=false)
{
    readonly Plan data=new();
    readonly HashSet<ulong> active=[];
    int budget=3_000_000;
    const double Eps=1e-7;
    readonly record struct Frame(V Origin,V X,V Y)
    {
        public V At(double x,double y) => Origin+X*x+Y*y;
        public V Point(XYZ p) => At(p.X,p.Y);
        public bool Similar => Math.Abs(X.Unit.Dot(Y.Unit))<Eps && Math.Abs(X.Length/Y.Length-1)<Eps;
        public Frame Child(Insert i)
        {
            var u=V.Polar(i.Rotation);
            var x=(X*u.X+Y*u.Y)*i.XScale;
            var y=(X*u.Left.X+Y*u.Left.Y)*i.YScale;
            var b=i.Block.BlockEntity.BasePoint;
            return new(Point(i.InsertPoint)-x*b.X-y*b.Y,x,y);
        }
    }

    public static (Plan data,string sha) FilePlan(string path,bool captureEquipment=false)
    {
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        string sha=Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();
        file.Position=0;
        int warnings=0;
        NotificationEventHandler notify=(_,args)=>{if(args.NotificationType!=NotificationType.None) warnings++;};
        CadDocument doc=Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".dwg"=>DwgReader.Read(file,notify),
            ".dxf"=>DxfReader.Read(file,notify),
            _=>throw new InvalidDataException()
        };
        var d=new Decode(captureEquipment).Extract(doc);
        if(warnings>0) d.Miss("READER_NOTIFICATION",warnings);
        return (d,sha);
    }

    public Plan Extract(CadDocument document)
    {
        data.InsUnits=(int)document.Header.InsUnits;
        double mm=data.InsUnits switch
        {
            1=>25.4, 2=>304.8, 4=>1, 5=>10, 6=>1000, 7=>1_000_000, 10=>914.4, 13=>.001, 14=>100, _=>0
        };
        if(mm==0) { data.Miss("UNKNOWN_UNITS"); data.Count=document.Entities.Count(); return data; }
        Visit(document.Entities,new(default,new(mm,0),new(0,mm)),"M",0);
        return data;
    }

    static bool Flat(XYZ n) => Math.Abs(n.X)<Eps && Math.Abs(n.Y)<Eps && Math.Abs(Math.Abs(n.Z)-1)<Eps;
    static Frame Ocs(Frame w,XYZ n) => n.Z<0 ? new(w.Origin,w.X*(-1),w.Y) : w;

    void Visit(IEnumerable<Entity> entities, Frame w, string path, int depth,ulong blockHandle=0,string? blockName=null)
    {
        if(depth>24) { data.Miss("DEPTH_LIMIT"); return; }
        int ordinal=0, begin=data.Edges.Count, start=data.Sections.Count;
        int labelStart=data.Labels.Count, arcStart=data.Arcs.Count, fillStart=data.Filled.Count;
        int obstructionStart=data.Obstructions.Count, lossStart=data.Loss.Values.Sum();
        bool leaf=depth>0;
        foreach(var entity in entities)
        {
            if(--budget<0) { data.Miss("EXPANSION_LIMIT"); return; }
            data.Count++;
            string id=path+"/"+entity.Handle.ToString("X")+":"+ordinal++;
            if(entity.IsInvisible || !entity.Layer.IsOn || ((int)entity.Layer.Flags&1)!=0)
            { data.Miss("HIDDEN"); continue; }
            switch(entity)
            {
                case Insert i:
                    leaf=false;
                    if(i.Block==null || !string.IsNullOrEmpty(i.Block.BlockEntity.XRefPath)
                        || ((int)i.Block.BlockEntity.Flags&12)!=0)
                    { data.Miss("UNRESOLVED_XREF"); continue; }
                    if(!Flat(i.Normal)||Math.Abs(i.InsertPoint.Z)>Eps||Math.Abs(i.Block.BlockEntity.BasePoint.Z)>Eps
                        ||i.IsMultiple || i.SpatialFilter!=null || i.XScale==0 || i.YScale==0)
                    { data.Miss("UNSUPPORTED_INSERT"); continue; }
                    if(!active.Add(i.Block.Handle)) { data.Miss("BLOCK_CYCLE"); continue; }
                    Visit(i.Block.Entities,Ocs(w,i.Normal).Child(i),id,depth+1,i.Block.Handle,i.Block.Name);
                    active.Remove(i.Block.Handle);
                    break;
                case Solid or Hatch:
                    if(Fills.Try(entity,w.At,id,out var axis,out var reason)) data.Filled.Add(axis);
                    else if(entity is Solid solid&&Blockage.Solid(solid,w.At,out var blocker)) data.Obstructions.Add(new(id,blocker));
                    else data.Miss(reason);
                    break;
                case Line l when Math.Abs(l.StartPoint.Z)<Eps && Math.Abs(l.EndPoint.Z)<Eps:
                    Edge(w.Point(l.StartPoint),w.Point(l.EndPoint),id);
                    break;
                case LwPolyline p when Flat(p.Normal)&&Math.Abs(p.Elevation)<Eps:
                    var f=Ocs(w,p.Normal);
                    Poly(p.Vertices.Select(v=>(f.At(v.Location.X,v.Location.Y),v.Bulge,v.StartWidth,v.EndWidth)).ToArray(),
                        p.IsClosed,p.ConstantWidth,f,id);
                    break;
                case Polyline2D p when Flat(p.Normal)&&Math.Abs(p.Elevation)<Eps:
                    var g=Ocs(w,p.Normal);
                    Poly(p.Vertices.Select(v=>(g.Point(v.Location),v.Bulge,
                        v.StartWidth==0&&v.EndWidth==0?p.StartWidth:v.StartWidth,
                        v.StartWidth==0&&v.EndWidth==0?p.EndWidth:v.EndWidth)).ToArray(),
                        p.IsClosed,0,g,id);
                    break;
                case Arc a when Flat(a.Normal)&&Math.Abs(a.Center.Z)<Eps&&w.Similar:
                    if(Math.Abs((a.EndAngle-a.StartAngle+Math.Tau)%Math.Tau-Math.PI/2)<.03)
                    {
                        var m=Ocs(w,a.Normal);
                        V tip(double angle)=>m.Point(a.Center)+m.X*(a.Radius*Math.Cos(angle))+m.Y*(a.Radius*Math.Sin(angle));
                        data.Arcs.Add(new(m.Point(a.Center),w.X.Length*a.Radius,tip(a.StartAngle),tip(a.EndAngle),id));
                    }
                    else data.Miss("OTHER_ARC");
                    break;
                case Circle c when c is not Arc && Flat(c.Normal)&&Math.Abs(c.Center.Z)<Eps&&w.Similar:
                    double d=2*c.Radius*w.X.Length;
                    data.Sections.Add(new(Ocs(w,c.Normal).Point(c.Center),d,d,0,"circle",id));
                    break;
                case TextEntity t when Flat(t.Normal)&&Math.Abs(t.InsertPoint.Z)<Eps:
                    Text(Ocs(w,t.Normal).Point(t.InsertPoint),t.Value,id);
                    break;
                case MText m when Flat(m.Normal)&&Math.Abs(m.InsertPoint.Z)<Eps:
                    Text(w.Point(m.InsertPoint),m.Value,id);
                    break;
                default: data.Miss("UNSUPPORTED_ENTITY_OR_PLANE"); break;
            }
        }

        if(captureEquipment && leaf && data.Edges.Count-begin<=5000 && data.Sections.Count-start<=512)
        {
            bool other=data.Arcs.Count!=arcStart||data.Filled.Count!=fillStart||
                data.Obstructions.Count!=obstructionStart||data.Loss.Values.Sum()!=lossStart;
            var occurrence=EquipmentOccurrence.Create(path,blockHandle,blockName,w.Origin,w.X,w.Y,
                data.Edges.GetRange(begin,data.Edges.Count-begin),data.Sections.GetRange(start,data.Sections.Count-start),other);
            if(occurrence!=null)
            {
                if(data.DeviceOccurrences.Count<50000) data.DeviceOccurrences.Add(occurrence);
                else if(!data.Loss.ContainsKey("DEVICE_OCCURRENCE_LIMIT")) data.Miss("DEVICE_OCCURRENCE_LIMIT");
            }
        }
        // A dense leaf, never its enclosing container, may own internal machine strokes.
        if(!leaf || data.Edges.Count-begin<4) return;
        // Repeated compact supports are a machine/rack signal even when all
        // the feet were extracted as sections before density clustering.
        var supports=data.Sections.Skip(start).Where(s=>s.Width is >=150 and <=500 && s.Depth<=500).Take(257).ToArray();
        bool rack=supports.Length is >=6 and <=256 && supports.Count(s=>supports.Count(t=>
            t!=s && Math.Abs(t.Width-s.Width)<10 && Math.Abs(t.Depth-s.Depth)<10 &&
            s.Center.Distance(t.Center) is >100 and <3000)>=2)>=6;
        if(!rack && data.Edges.Count-begin<12) return;
        var local=data.Edges.GetRange(begin,data.Edges.Count-begin);
        var bounds=Box.Around(local.SelectMany(e=>new[]{e.A,e.B}));
        if(Math.Min(bounds.Size.X,bounds.Size.Y)<350||Math.Max(bounds.Size.X,bounds.Size.Y)>20000
            || (!rack&&local.Count(e=>e.Length<1800)<local.Count*.55)) return;
        data.Devices.Add(bounds);
        data.DeviceFootprints[bounds]=Hull.Of(local.SelectMany(e=>new[]{e.A,e.B}));
        // Remove ownership only for role recognition; their material can
        // still obstruct a physical aperture after a machine is peeled.
        data.PeeledStrokes.AddRange(local);
        data.PeeledStrokes.AddRange(data.Filled.Skip(fillStart));
        data.PeeledSections.AddRange(data.Sections.Skip(start));
        data.Edges.RemoveRange(begin,local.Count);
        data.Sections.RemoveRange(start,data.Sections.Count-start);
        // A peeled machine occurrence owns its text and sweeps as well as its
        // strokes. Its inner belt label cannot veto a physically separate ring.
        data.Labels.RemoveRange(labelStart,data.Labels.Count-labelStart);
        data.Arcs.RemoveRange(arcStart,data.Arcs.Count-arcStart);
        data.Filled.RemoveRange(fillStart,data.Filled.Count-fillStart);

    }

    void Edge(V a,V b,string id,double width=0)
    {
        if(!a.Valid||!b.Valid||!double.IsFinite(width)) throw new InvalidDataException();
        if(a.Distance(b)>.001) data.Edges.Add(new(a,b,id,width));
        else data.Miss("DEGENERATE");
    }

    void Poly((V P,double Bulge,double S,double E)[] vertices, bool closed,double width,Frame w,string id)
    {
        if(vertices.Length<2) { data.Miss("EMPTY_POLYLINE"); return; }
        int n=vertices.Length-(closed?0:1);
        if(closed && n==12 && width==0 && vertices.All(q=>q.S==0&&q.E==0&&Math.Abs(q.Bulge)<Eps)
            && Sections.H(vertices.Select(v=>v.P).ToArray(),id) is { } profile)
        { data.Sections.Add(profile); return; }
        // Preserve complete closed sections before planar overlay splits their
        // edges against rails, embedded walls or equipment details.
        if(closed && n==4 && width==0 && vertices.All(q=>q.S==0&&q.E==0&&Math.Abs(q.Bulge)<Eps))
        {
            var p=vertices.Select(v=>v.P).ToArray();
            V x=p[1]-p[0], y=p[2]-p[1];
            if(x.Length<y.Length) (x,y)=(y,x);
            if(y.Length>=30 && x.Length<=1500 && x.Length<=2.5*y.Length &&
                Math.Abs(x.Unit.Dot(y.Unit))<.001 && (p[0]+p[2]-p[1]-p[3]).Length<=.05)
            {
                data.Sections.Add(new((p[0]+p[2])*.5,x.Length,y.Length,x.Angle*180/Math.PI,"rect",id));
                return;
            }
        }
        for(int k=0;k<n;k++)
        {
            var a=vertices[k]; var b=vertices[(k+1)%vertices.Length];
            if(Math.Abs(a.Bulge)>Eps) {data.Miss("BULGE");continue;}
            if(Math.Abs(a.S-a.E)>Eps || (!w.Similar&&(width!=0||a.S!=0))) {data.Miss("VARIABLE_WIDTH");continue;}
            Edge(a.P,b.P,id+":"+k,(width!=0?width:a.S)*w.X.Length);
        }
    }

    void Text(V pos,string? value,string id)
    {
        string s=Regex.Replace(value??"",@"\\U\+([0-9A-Fa-f]{4})",m=>((char)Convert.ToInt32(m.Groups[1].Value,16)).ToString()).ToUpperInvariant();
        bool Has(params string[] words)=>words.Any(s.Contains);
        var opening=OpeningText.Read(s);
        data.Labels.Add(new(pos,Has("办公室","配电间","值班室","工具间","车间","仓库","厂房","OFFICE","ROOM","WORKSHOP"),
            Has("通道","暂存","成品区","叉车","划线","物流区","5S","AISLE","FORKLIFT","STAGING"),
            Has("围栏","护栏","安全门","防护网","FENCE","GUARD"),opening.Kind!="conveyor_pass_through"&&Has("输送","辊道","滚筒","CONVEYOR"),id,
            opening.Kind,opening.Sill,opening.Height));
    }
}
