namespace Cad2Vc;

internal sealed partial class Plan
{
    // Anonymous style identity only. No layer name leaves the decoder.
    public readonly Dictionary<string,ulong> StrokeLayers=new(StringComparer.Ordinal);
    public readonly HashSet<string> SymbolStrokes=new(StringComparer.Ordinal);
}

internal sealed partial class Decode
{
    // A closed marker crossed by a corner-to-corner diagonal is often a
    // fixture, duct or small panel. Keep the physical strokes in Clearance.
    void ProtectCompactSymbol(int begin,Frame frame)
    {
        int count=data.Edges.Count-begin;
        if(count is <5 or >24)return;
        var basis=frame.X.Unit;
        V Local(V p)=>new((p-frame.Origin).Dot(basis),(p-frame.Origin).Dot(basis.Left));
        var lines=data.Edges.GetRange(begin,count);
        var box=Box.Around(lines.SelectMany(e=>new[]{Local(e.A),Local(e.B)}));
        if(Math.Max(box.Size.X,box.Size.Y)>4000||Math.Min(box.Size.X,box.Size.Y)<100)return;
        bool diagonal=false;
        int sides=0;
        foreach(var line in lines)
        {
            var a=Local(line.A); var b=Local(line.B);
            bool fullX=Math.Abs(a.X-b.X)>=box.Size.X-.1,fullY=Math.Abs(a.Y-b.Y)>=box.Size.Y-.1;
            if(fullX&&fullY)diagonal=true;
            if(fullX&&Math.Abs(a.Y-b.Y)<.1)
            {
                if(Math.Abs(a.Y-box.Min.Y)<.1)sides|=1;
                if(Math.Abs(a.Y-box.Max.Y)<.1)sides|=2;
            }
            if(fullY&&Math.Abs(a.X-b.X)<.1)
            {
                if(Math.Abs(a.X-box.Min.X)<.1)sides|=4;
                if(Math.Abs(a.X-box.Max.X)<.1)sides|=8;
            }
        }
        if(!diagonal||sides!=15)return;
        foreach(var line in lines)data.SymbolStrokes.Add(line.Id);
        data.Info("CROSSED_BLOCK_SYMBOL");
    }
}

internal sealed partial class Spatial
{
    static string Scope(string id)
    {
        int end=id.LastIndexOf('/');
        return end>0?id[..end]:"";
    }

    // A pair of independent architectural openings teaches the drawing's
    // actual local support style. Only use this extra evidence in the
    // occupied area; it is never a rule about a named layer or a coordinate.
    readonly Dictionary<ulong,HashSet<int>> partitionWidths=[];
    readonly HashSet<string> architecturalScopes=new(StringComparer.Ordinal);
    Box? frameBounds;
    ulong Surface(string id)=>plan.StrokeLayers.GetValueOrDefault(id);
    void LearnPartitions()
    {
        if(measuredSwings.Count<2)return;
        var distinct=measuredSwings.GroupBy(s=>s.Span.Mid).Select(g=>g.First())
            .Where(s=>Surface(s.StartJamb.Id)==Surface(s.EndJamb.Id)).ToArray();
        foreach(var group in distinct.GroupBy(s=>Surface(s.StartJamb.Id)))
        {
            if(group.Count()<2)continue;
            partitionWidths[group.Key]=group.GroupBy(s=>(int)Math.Round(s.Span.Width))
                .Where(g=>g.Count()>=2).Select(g=>g.Key).ToHashSet();
            foreach(var scope in group.GroupBy(s=>Scope(s.StartJamb.Id)))
                if(scope.Count()>=2)architecturalScopes.Add(scope.Key);
        }
        if(confirmedStations.Count>=12&&partitionWidths.Count!=0)
            frameBounds=Box.Around(confirmedStations.Select(s=>s.Center)).Grow(3000);
    }

    bool SameDiscipline(string a,string b)=>Surface(a)==Surface(b)&&Scope(a)==Scope(b);
    bool NearFrame(Seg s)=>frameBounds is {} bounds&&bounds.Contains(s.Mid);
    bool SupportedStyle(string id)=>partitionWidths.ContainsKey(Surface(id))||architecturalScopes.Contains(Scope(id));

    // Independent sections or a pair of measured abutments are needed
    // before unrelated INSERTs can be interpreted as the skins of one wall.
    bool EligibleStrip(Strip p,Index<int> site,Seg[] strokes)
    {
        if(plan.SymbolStrokes.Contains(p.A.Id)||plan.SymbolStrokes.Contains(p.B.Id))return false;
        // The four edges of a compact freestanding closed outline are
        // not two independent faces of a pier. Demand an external support
        // at one end. A real jamb may also be recovered by RecoverJambWalls.
        if(p.Axis.Length<3*p.Axis.Width-.05&&
            Math.Abs(p.A.Length-p.Axis.Length)<.05&&Math.Abs(p.B.Length-p.Axis.Length)<.05&&
            SameDiscipline(p.A.Id,p.B.Id))
        {
            bool Capped(V end)=>site.Query(Box.Of(end,end).Grow(p.Axis.Width*.51)).Take(256).Any(e=>
                Math.Abs(strokes[e].Length-p.Axis.Width)<.05&&strokes[e].Mid.Distance(end)<.05&&
                Math.Abs(strokes[e].U.Dot(p.Axis.U))<.00001&&SameDiscipline(strokes[e].Id,p.A.Id));
            if(Capped(p.Axis.A)&&Capped(p.Axis.B)&&
                !site.Query(p.Axis.Box.Grow(p.Axis.Width*.51)).Take(257).Any(i=>{
                    var t=strokes[i];
                    return t.Id!=p.A.Id&&t.Id!=p.B.Id&&t.Length>p.Axis.Width+.05&&
                        (t.Dist(p.Axis.A)<p.Axis.Width*.5+.05||t.Dist(p.Axis.B)<p.Axis.Width*.5+.05);
                }))
            {plan.Info("COMPACT_CLOSED_FITTING");return false;}
        }
        if(!NearFrame(p.Axis))return true;
        bool known=SupportedStyle(p.A.Id)&&SupportedStyle(p.B.Id);
        if(known&&SameDiscipline(p.A.Id,p.B.Id))return true;
        if(known&&architecturalScopes.Contains(Scope(p.A.Id))&&Scope(p.A.Id)==Scope(p.B.Id))return true;
        if(!SameDiscipline(p.A.Id,p.B.Id)||p.Axis.Length<Math.Max(2000,6*p.Axis.Width))return false;
        bool Attached(V end)
        {
            int visits=0;
            foreach(int i in site.Query(Box.Of(end,end).Grow(p.Axis.Width*.55)))
            {
                if(++visits>512)break;
                var e=strokes[i];
                if(e.Length>=1500&&Math.Abs(e.U.Dot(p.Axis.U))<.01&&e.Dist(end)<=p.Axis.Width*.55&&
                   SupportedStyle(e.Id))return true;
            }
            return false;
        }
        return Attached(p.Axis.A)&&Attached(p.Axis.B);
    }

    // A local band may be drawn with central seams or insulation. Require
    // a recurring measured width, true outer supports, corroboration from
    // the local wall network and no denser parallel array or opening.
    static bool ContinuousBearing(List<(double lo,double hi)> spans,double width)
    {
        double lo=double.PositiveInfinity,hi=double.NegativeInfinity;
        foreach(var s in spans.OrderBy(s=>s.lo))
        {
            if(s.lo>hi+.01)lo=s.lo;
            hi=Math.Max(hi,s.hi);
            if(lo<=-width*.5+.1&&hi>=width*.5-.1&&hi-lo>=2*width-.01)return true;
        }
        return false;
    }

    HashSet<Strip> WallNetwork(List<Strip> pairs,HashSet<Strip> veto,Func<Strip,bool> conflicts)
    {
        HashSet<Strip> accepted=[];
        if(partitionWidths.Count==0||rawRailSite==null)return accepted;
        var site=rawRailSite;
        var seeds=pairs.Where(p=>!veto.Contains(p)&&!conflicts(p)&&SameDiscipline(p.A.Id,p.B.Id)&&
            p.Axis.Length>=Math.Max(2000,p.Axis.Width*6));
        foreach(var g in seeds.GroupBy(p=>(layer:Surface(p.A.Id),width:(int)Math.Round(p.Axis.Width))))
            if(partitionWidths.TryGetValue(g.Key.layer,out var widths)&&g.Select(p=>p.A.Id).Distinct().Take(6).Count()>=6)
                widths.Add(g.Key.width);

        var proposals=new List<(Strip p,int score)>();
        int visits=0;
        foreach(var p in pairs)
        {
            if(!veto.Contains(p)&&!conflicts(p))continue;
            if(!SameDiscipline(p.A.Id,p.B.Id)||!partitionWidths.TryGetValue(Surface(p.A.Id),out var widths)||
                !widths.Contains((int)Math.Round(p.Axis.Width))||p.Axis.Length<Math.Max(300,p.Axis.Width*1.5)||
                Math.Abs(p.A.U.Cross(p.B.U))>.0001)continue;
            var edge=p.Axis;
            if(words.Query(edge.Box.Grow(edge.Width)).Any(l=>l.Mark||l.Transport||l.Opening!=null||l.Safety))continue;
            var u=edge.U;
            double half=edge.Width*.5;
            HashSet<int> tracks=[];
            bool bad=false,start=false,end=false,capStart=false,capEnd=false;
            List<(double lo,double hi)> left=[],right=[];
            int local=0;
            foreach(var index in site.Query(edge.Box.Grow(half+2)))
            {
                if(++visits>2_000_000||++local>4096){bad=true;break;}
                var s=rawRailStrokes[index];
                if(s.Id==p.A.Id||s.Id==p.B.Id||plan.SymbolStrokes.Contains(s.Id))continue;
                double t0=(s.A-edge.A).Dot(u),t1=(s.B-edge.A).Dot(u);
                double x=(s.A-edge.A).Dot(u.Left),y=(s.B-edge.A).Dot(u.Left);
                if(Math.Abs(s.U.Cross(u))<.0001)
                {
                    if(Math.Abs(x)<half-1&&Math.Min(edge.Length,Math.Max(t0,t1))-Math.Max(0,Math.Min(t0,t1))>=250)
                        tracks.Add((int)Math.Round(x));
                    if(tracks.Count>2){bad=true;break;}
                    continue;
                }
                if(!SameDiscipline(p.A.Id,s.Id)||Math.Abs(s.U.Dot(u))>.002)continue;
                if(plan.Review&&!plan.Dashed.Contains(s.Id)&&Math.Abs(s.U.Dot(u))<=.0001)
                {
                    var span=(Math.Min(x,y),Math.Max(x,y));
                    if(Math.Max(Math.Abs(t0),Math.Abs(t1))<.1)left.Add(span);
                    if(Math.Max(Math.Abs(t0-edge.Length),Math.Abs(t1-edge.Length))<.1)right.Add(span);
                }
                bool cap=Math.Min(x,y)<=-half+.1&&Math.Max(x,y)>=half-.1;
                bool touch=Math.Min(Math.Abs(Math.Abs(x)-half),Math.Abs(Math.Abs(y)-half))<.1;
                if(!cap&&!touch)continue;
                if(Math.Abs(t0)<.1){start=true;capStart|=cap;}
                if(Math.Abs(t0-edge.Length)<.1){end=true;capEnd|=cap;}
            }
            if(visits>2_000_000){plan.Info("PARTITION_NETWORK_BUDGET");break;}
            if(bad)continue;
            // A centreline split can hide both bearings. Do not infer a
            // free end, stretch either skin or close a measured break.
            if(left.Count is >=2 and <=128&&ContinuousBearing(left,edge.Width))start=capStart=true;
            if(right.Count is >=2 and <=128&&ContinuousBearing(right,edge.Width))end=capEnd=true;
            if(!start||!end)continue;
            if(!capStart&&!capEnd&&edge.Length<2000)continue;
            if(tracks.Count==2&&(!capStart||!capEnd))continue;
            proposals.Add((p,(capStart?2:0)+(capEnd?2:0)+(tracks.Count==0?1:0)));
        }
        if(proposals.Count==0)return accepted;
        static Box Bounds(Strip p)=>p.Axis.Box.Grow(p.Axis.Width*.5);
        static bool Competes(Strip a,Strip b)
        {
            if(a==b||Math.Abs(a.Axis.U.Cross(b.Axis.U))>.01)return false;
            return Assembly3dGeometry.Intersects(Assembly3dGeometry.Rect(a.Axis.A,a.Axis.B,a.Axis.Width),
                Assembly3dGeometry.Rect(b.Axis.A,b.Axis.B,b.Axis.Width));
        }
        var fixedBands=new Index<Strip>(pairs.Where(p=>!veto.Contains(p)&&!conflicts(p)),Bounds);
        var nearby=new Index<(Strip p,int score)>(proposals,q=>Bounds(q.p));
        foreach(var (p,score) in proposals)
        {
            if(fixedBands.Query(Bounds(p)).Any(t=>Competes(p,t))||
               nearby.Query(Bounds(p)).Any(t=>t.score>=score&&Competes(p,t.p)))continue;
            accepted.Add(p);
        }
        plan.Info("PARTITION_NETWORK_RESOLVED",accepted.Count);
        return accepted;
    }
}