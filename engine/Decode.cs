using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CSMath;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Cad2Vc;

internal sealed partial class Decode(bool captureEquipment=false)
{
    readonly Plan data=new();
    readonly HashSet<ulong> active=[];
    // Protect against recursive expansion bombs, not the logical instance
    // count: an ordinary plant already exceeds three million expanded items.
    internal int BranchBudget { get; init; }=12_000_000;
    int budget;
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

    public static (Plan data,string sha) FilePlan(string path,bool captureEquipment=false,string? units=null)
    {
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        string sha=Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();
        file.Position=0;
        int warnings=0, errors=0, plot=0;
        NotificationEventHandler notify=(_,args)=>
        {
            if(args.NotificationType==NotificationType.Error)
            {
                if(PlotSettingOnly(args.Message,args.Exception))plot++;
                else errors++;
            }
            else if(args.NotificationType!=NotificationType.None)warnings++;
        };
        CadDocument doc=Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".dwg"=>DwgReader.Read(file,notify),
            ".dxf"=>DxfReader.Read(file,notify),
            _=>throw new InvalidDataException()
        };
        var d=new Decode(captureEquipment).Extract(doc,units);
        if(plot>0&&errors==0&&d.Edges.Count>0&&!d.HasFatalLoss)d.Info("PLOT_DPI_REVIEW",plot);
        else errors+=plot;
        if(errors>0) d.Miss("READER_ERROR",errors);
        if(warnings>0) d.Miss("READER_NOTIFICATION",warnings);
        return (d,sha);
    }

    public Plan Extract(CadDocument document,string? units=null)
    {
        data.DeclaredUnits=(int)document.Header.InsUnits;
        data.InsUnits=data.DeclaredUnits;
        data.ConfirmedUnits=units;
        if(units!=null)
        {
            data.InsUnits=scales.FirstOrDefault(s=>s.Name==units).Code;
            if(data.InsUnits==0)throw new ArgumentException(nameof(units));
        }
        var hint=DimensionHint(document);
        data.SuggestedUnits=hint;
        double mm=data.InsUnits switch
        {
            1=>25.4, 2=>304.8, 4=>1, 5=>10, 6=>1000, 7=>1_000_000, 10=>914.4, 13=>.001, 14=>100, _=>0
        };
        if(mm==0||units==null&&hint!=null&&scales.First(s=>s.Name==hint).Code!=data.InsUnits)
        {
            data.SuggestedUnits??=SweepHint(document);
            data.Miss(mm==0?"UNKNOWN_UNITS":"UNIT_CONFLICT");
            data.Count=document.Entities.Count();
            return data;
        }
        if(document.Entities.Any()&&document.Entities.All(e=>e is Insert i&&!Unresolved(i)&&
            (!Flat(i.Normal)||Math.Abs(i.InsertPoint.Z)>Eps||Math.Abs(i.Block!.BlockEntity.BasePoint.Z)>Eps)))
        {
            data.Count=document.Entities.Count();
            data.Miss("NONPLANAR_INSERTS_ONLY",data.Count);
            return data;
        }
        separateOverlays=document.Layers.Any(l=>OverlayPlan.IsMatch(l.Name));
        VisitDrawing(document.Entities,new(default,new(mm,0),new(0,mm)));
        return data;
    }

    // ELLIPSE stores a WCS axis vector. Transform both semiaxes, including
    // a negative normal and signed insert scales, before deciding whether
    // it represents a circular quarter sweep in the actual floor plan.
    static Sweep? CircularLeaf(Ellipse e,Frame w,string id)
    {
        if(!Flat(e.Normal)||Math.Abs(e.Center.Z)>Eps||Math.Abs(e.MajorAxisEndPoint.Z)>Eps||
            !double.IsFinite(e.RadiusRatio)||e.RadiusRatio<=0)return null;
        var a=e.MajorAxisEndPoint;
        var u=w.X*a.X+w.Y*a.Y;
        var v=(w.Y*a.X-w.X*a.Y)*(e.Normal.Z*e.RadiusRatio);
        double radius=u.Length;
        if(radius is <350 or >5000||Math.Abs(v.Length-radius)>.01||
            Math.Abs(u.Unit.Dot(v.Unit))>Eps)return null;
        double turn=(e.EndParameter-e.StartParameter+Math.Tau)%Math.Tau;
        if(Math.Abs(turn-Math.PI/2)>=.03)return null;
        var center=w.Point(e.Center);
        V Tip(double t)=>center+u*Math.Cos(t)+v*Math.Sin(t);
        var p=Tip(e.StartParameter);var q=Tip(e.EndParameter);
        return center.Valid&&p.Valid&&q.Valid?new(center,radius,p,q,id):null;
    }

    static bool Flat(XYZ n) => Math.Abs(n.X)<Eps && Math.Abs(n.Y)<Eps && Math.Abs(Math.Abs(n.Z)-1)<Eps;
    static Frame Ocs(Frame w,XYZ n) => n.Z<0 ? new(w.Origin,w.X*(-1),w.Y) : w;

    void Visit(IEnumerable<Entity> entities, Frame w, string path, int depth,ulong blockHandle=0,string? blockName=null,bool blockPattern=false,bool? layerZeroPattern=null,bool nonWall=false)
    {
        if(depth>24) { data.Miss("DEPTH_LIMIT"); return; }
        int ordinal=0, begin=data.Edges.Count, start=data.Sections.Count;
        int labelStart=data.Labels.Count, arcStart=data.Arcs.Count, fillStart=data.Filled.Count;
        int curveStart=data.BendArcs.Count;
        int obstructionStart=data.Obstructions.Count, lossStart=data.MissingGeometryCount;
        int counted=data.Count, devices=data.Devices.Count, occurrences=data.DeviceOccurrences.Count;
        var prior=depth>0&&blockHandle!=0?new Dictionary<string,int>(data.InfoCounts):null;
        bool leaf=depth>0;
        foreach(var entity in entities)
        {
            if(depth==0) budget=BranchBudget;
            if(--budget<0) break;
            data.Count++;
            string id=path+"/"+entity.Handle.ToString("X")+":"+ordinal++;
            if(Hidden(entity))
            { data.Miss("HIDDEN"); continue; }
            int firstEdge=data.Edges.Count,firstArc=data.Arcs.Count,firstBend=data.BendArcs.Count;
            switch(entity)
            {
                case Insert i:
                    leaf=false;
                    if(Unresolved(i))
                    { data.Miss("UNRESOLVED_XREF"); continue; }
                    if(!Flat(i.Normal)||Math.Abs(i.InsertPoint.Z)>Eps||Math.Abs(i.Block!.BlockEntity.BasePoint.Z)>Eps
                        ||i.IsMultiple || i.SpatialFilter!=null || i.XScale==0 || i.YScale==0)
                    { HoldInsert(i,w,depth+1,id); continue; }
                    if(!active.Add(i.Block!.Handle)) { data.Miss("BLOCK_CYCLE"); continue; }
                    var child=Ocs(w,i.Normal).Child(i);
                    if(depth>=24||!Replay(i.Block.Handle,child,id,depth+1))
                        Visit(i.Block.Entities,child,id,depth+1,i.Block.Handle,i.Block.Name,
                            Pattern(i,blockPattern,layerZeroPattern),LayerPattern(i,layerZeroPattern),ExcludeWall(i,nonWall));
                    active.Remove(i.Block.Handle);
                    if(depth==0&&budget<0)
                        HoldInsert(i,w,1,id,truncated:true);
                    break;
                case Solid or Hatch:
                    if(Fills.Try(entity,w.At,id,out var axis,out var reason)) data.Filled.Add(axis);
                    else if(entity is Solid solid&&Blockage.Solid(solid,w.At,out var blocker))
                    {
                        data.Obstructions.Add(new(id,blocker,FromCadSolid:true));
                        V x=blocker[1]-blocker[0],y=blocker[2]-blocker[1];
                        if(Math.Min(x.Length,y.Length)>=30&&Math.Max(x.Length,y.Length)<200&&
                           Math.Max(x.Length,y.Length)<1.4*Math.Min(x.Length,y.Length)&&
                           Math.Abs(x.Unit.Dot(y.Unit))<.0001&&
                           (blocker[0]+blocker[2]-blocker[1]-blocker[3]).Length<.01)
                        {
                            var post=new Section((blocker[0]+blocker[2])*.5,x.Length,y.Length,
                                x.Angle*180/Math.PI,"rect",id);
                            data.Sections.Add(post);data.SolidPostCandidates[id]=post;
                        }
                    }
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
                case Ellipse el when CircularLeaf(el,w,id) is {} circular:
                    data.Arcs.Add(circular);
                    data.Info("CIRCULAR_ELLIPSE_SWEEP");
                    break;
                case Arc a when Flat(a.Normal)&&Math.Abs(a.Center.Z)<Eps&&w.Similar:
                    if(Math.Abs((a.EndAngle-a.StartAngle+Math.Tau)%Math.Tau-Math.PI/2)<.03)
                    {
                        var m=Ocs(w,a.Normal);
                        V tip(double angle)=>m.Point(a.Center)+m.X*(a.Radius*Math.Cos(angle))+m.Y*(a.Radius*Math.Sin(angle));
                        data.Arcs.Add(new(m.Point(a.Center),w.X.Length*a.Radius,tip(a.StartAngle),tip(a.EndAngle),id));
                    }
                    else
                    {
                        double turn=(a.EndAngle-a.StartAngle+Math.Tau)%Math.Tau;
                        double radius=w.X.Length*a.Radius;
                        if(radius is >=400 and <=50000&&turn is >=.17 and <=3)
                        {
                            var basis=Ocs(w,a.Normal);
                            V end(double t)=>basis.Point(a.Center)+basis.X*(a.Radius*Math.Cos(t))+basis.Y*(a.Radius*Math.Sin(t));
                            data.KeepBend(new(basis.Point(a.Center),radius,end(a.StartAngle),end(a.EndAngle),id));
                        }
                        data.Miss("OTHER_ARC");
                    }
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
            if(entity is not Insert)
            {
                ulong layer=entity.Layer?.Handle??0;
                if(separateOverlays&&OpeningLayer.IsMatch(entity.Layer?.Name??""))
                {
                    for(int k=firstEdge;k<data.Edges.Count;k++)
                    {
                        data.OpeningLines.Add(data.Edges[k].Id);
                        data.StrokeLayers[data.Edges[k].Id]=layer;
                    }
                    for(int k=firstArc;k<data.Arcs.Count;k++)data.OpeningLines.Add(data.Arcs[k].Id);
                }
                if(data.Edges.Count>firstEdge&&ExcludeWall(entity,nonWall))
                    for(int k=firstEdge;k<data.Edges.Count;k++)data.NonWallIds.Add(data.Edges[k].Id);
                for(int k=firstEdge;k<data.Edges.Count;k++)
                    if(data.Edges[k].Length>=60)data.StrokeLayers[data.Edges[k].Id]=layer;
                for(int k=firstArc;k<data.Arcs.Count;k++)
                    if(data.Arcs[k].Radius>=400)data.StrokeLayers[data.Arcs[k].Id]=layer;
                for(int k=firstBend;k<data.BendArcs.Count;k++)data.StrokeLayers[data.BendArcs[k].Id]=layer;
                if(entity is Solid or Hatch)data.StrokeLayers[id]=layer;
            }
            if(entity is not Insert && data.Edges.Count>firstEdge && Pattern(entity,blockPattern,layerZeroPattern))
                for(int k=firstEdge;k<data.Edges.Count;k++)
                    if(data.Edges[k].Length>=300) data.Dashed.Add(data.Edges[k].Id);
        }

        if(depth>0 && budget<0)
        {
            if(depth==1)
            {
                // Roll back the recognisable portion of the truncated root
                // INSERT as a unit. It cannot supply half a room or a false
                // candidate. The root caller independently audits the entire
                // definition, including undispatched geometry and references.
                data.Miss("EXPANSION_LIMIT");
                data.PeeledStrokes.AddRange(data.Edges.Skip(begin));
                data.PeeledStrokes.AddRange(data.Filled.Skip(fillStart));
                data.PeeledSections.AddRange(data.Sections.Skip(start));
                data.Edges.RemoveRange(begin,data.Edges.Count-begin);
                data.Filled.RemoveRange(fillStart,data.Filled.Count-fillStart);
                data.Sections.RemoveRange(start,data.Sections.Count-start);
                data.Labels.RemoveRange(labelStart,data.Labels.Count-labelStart);
                data.Arcs.RemoveRange(arcStart,data.Arcs.Count-arcStart);
                data.BendArcs.RemoveRange(curveStart,data.BendArcs.Count-curveStart);
                data.DeviceOccurrences.RemoveRange(occurrences,data.DeviceOccurrences.Count-occurrences);
                data.Devices.RemoveRange(devices,data.Devices.Count-devices);
            }
            return;
        }

        EquipmentOccurrence? occurrence=null;
        void Capture()
        {
            if(!captureEquipment || data.Edges.Count-begin>5000 || data.Sections.Count-start>512) return;
            bool other=data.Arcs.Count-arcStart>256||data.Filled.Count!=fillStart||
                data.Obstructions.Count!=obstructionStart||data.MissingGeometryCount!=lossStart;
            occurrence=EquipmentOccurrence.Create(path,blockHandle,blockName,w.Origin,w.X,w.Y,
                data.Edges.GetRange(begin,data.Edges.Count-begin),data.Sections.GetRange(start,data.Sections.Count-start),other,
                other?null:data.Arcs.GetRange(arcStart,data.Arcs.Count-arcStart));
            Occurrence(occurrence);
        }
        if(leaf&&blockHandle!=0&&data.Sections.Count==start+1&&data.Edges.Count==begin&&
           data.Arcs.Count==arcStart&&data.Filled.Count==fillStart&&data.MissingGeometryCount==lossStart&&
           data.Obstructions.Count==obstructionStart+1&&Result.SamePaint(data.Sections[start],data.Obstructions[obstructionStart]))
            data.ProfileSymbols[data.Sections[start].Id]=blockHandle;
        if(leaf)
        {
            Capture();
            if(data.Arcs.Count==arcStart)ProtectCompactSymbol(begin,w);
        }
        // A small containing block may incorporate motor/bolt subblocks, but
        // never absorb an already peeled island, a room or a fence.
        if(depth==0 || data.Edges.Count-begin<4 || data.Devices.Count!=devices ||
            data.MissingGeometryCount!=lossStart || data.Labels.Skip(labelStart).Any(l=>l.Room||l.Safety||l.Mark)) return;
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
        if(!leaf)
        {
            if(local.Count<12 || Math.Max(bounds.Size.X,bounds.Size.Y)>12000 ||
                local.Any(e=>e.Width>=80||e.Length>9000) || local.Count(e=>e.Length<1800)<local.Count*.7) return;
            // Preserve complete independent modules in an otherwise
            // transparent nested carrier. Never split a shared machine base.
            var modules=data.DeviceOccurrences.GetRange(occurrences,data.DeviceOccurrences.Count-occurrences);
            if(captureEquipment&&data.Sections.Count==start&&data.Arcs.Count==arcStart&&
               data.Filled.Count==fillStart&&ReviewModel.Separate(modules,local))
            {
                data.Info("SEPARATE_NESTED_MODULES",modules.Count);
            }
            else
            {
            // Replace minor part occurrences with one assembly candidate.
            data.DeviceOccurrences.RemoveRange(occurrences,data.DeviceOccurrences.Count-occurrences);
            Capture();
            data.Info("NESTED_DEVICE");
            }
        }
        data.Devices.Add(bounds);
        data.DeviceFootprints[bounds]=Hull.Of(local.SelectMany(e=>new[]{e.A,e.B}));
        // Remove ownership only for role recognition; their material can
        // still obstruct a physical aperture after a machine is peeled.
        if(prior!=null && data.Obstructions.Count==obstructionStart && templates.Count<50000)
            SaveTemplate(blockHandle,w,depth,bounds,local,fillStart,start,occurrence,data.Count-counted,prior,path);
        data.PeeledStrokes.AddRange(local);
        data.PeeledStrokes.AddRange(data.Filled.Skip(fillStart));
        data.PeeledSections.AddRange(data.Sections.Skip(start));
        data.Edges.RemoveRange(begin,local.Count);
        data.Sections.RemoveRange(start,data.Sections.Count-start);
        // A peeled machine occurrence owns its text and sweeps as well as its
        // strokes. Its inner belt label cannot veto a physically separate ring.
        data.Labels.RemoveRange(labelStart,data.Labels.Count-labelStart);
        data.Arcs.RemoveRange(arcStart,data.Arcs.Count-arcStart);
        data.BendArcs.RemoveRange(curveStart,data.BendArcs.Count-curveStart);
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
        int pathStart=data.Edges.Count;
        for(int k=0;k<n;k++)
        {
            var a=vertices[k]; var b=vertices[(k+1)%vertices.Length];
            if(Math.Abs(a.Bulge)>Eps)
            {
                // A signed quarter-circle bulge is a real hinge witness, not
                // a chord across the gap. Reflection reverses its signed side.
                var chord=b.P-a.P;
                double bulge=w.X.Cross(w.Y)<0?-a.Bulge:a.Bulge;
                if(w.Similar&&width==0&&a.S==0&&a.E==0&&
                    Math.Abs(Math.Abs(4*Math.Atan(bulge))-Math.PI*.5)<.01)
                {
                    var center=(a.P+b.P)*.5+chord.Left*((1-bulge*bulge)/(4*bulge));
                    double radius=center.Distance(a.P);
                    if(radius is >=400 and <=5000 && center.Valid)
                    {
                        data.Arcs.Add(new(center,radius,a.P,b.P,id+":"+k));
                        data.Info("BULGE_HINGE_CANDIDATE");
                        continue;
                    }
                }
                if(w.Similar&&width==0&&a.S==0&&a.E==0&&Math.Abs(4*Math.Atan(bulge)) is >=.17 and <=3)
                {
                    var center=(a.P+b.P)*.5+chord.Left*((1-bulge*bulge)/(4*bulge));
                    double radius=center.Distance(a.P);
                    if(radius is >=400 and <=50000)data.KeepBend(new(center,radius,a.P,b.P,id+":"+k));
                }
                data.Miss("BULGE");continue;
            }
            if(Math.Abs(a.S-a.E)>Eps || (!w.Similar&&(width!=0||a.S!=0))) {data.Miss("VARIABLE_WIDTH");continue;}
            Edge(a.P,b.P,id+":"+k,(width!=0?width:a.S)*w.X.Length);
        }
        if(!closed&&data.Edges.Count-pathStart==n)data.KeepPath(pathStart);
    }

    void Text(V pos,string? value,string id)
    {
        string s=Regex.Replace(value??"",@"\\U\+([0-9A-Fa-f]{4})",m=>((char)Convert.ToInt32(m.Groups[1].Value,16)).ToString()).ToUpperInvariant();
        bool Has(params string[] words)=>words.Any(s.Contains);
        if(data.ProcessPorts.Count<20000)
        {
            int? role=s.Trim() switch
            {
                "上料口" or "进料口" or "INFEED" or "INLET" or "INPUT"=>-1,
                "出料口" or "下料口" or "OUTFEED" or "OUTLET" or "OUTPUT"=>1,
                "操作面" or "操作侧" or "OPERATOR SIDE" or "FRONT"=>0,
                _=>(int?)null
            };
            if(role.HasValue)data.ProcessPorts.Add(new(pos,role.Value));
        }
        var opening=OpeningText.Read(s);
        data.Labels.Add(new(pos,Has("办公室","配电间","值班室","工具间","车间","仓库","厂房","OFFICE","ROOM","WORKSHOP"),
            Has("通道","暂存","成品区","叉车","划线","物流区","5S","AISLE","FORKLIFT","STAGING"),
            Has("围栏","护栏","安全门","防护网","FENCE","GUARD"),opening.Kind!="conveyor_pass_through"&&Has("输送","辊道","滚筒","CONVEYOR"),id,
            opening.Kind,opening.Sill,opening.Height,Plan.Caption(s)));
    }
}
