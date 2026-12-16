namespace Cad2Vc;

internal sealed partial class Spatial
{
    sealed record ExteriorRailBundle(Strip Outside,string[] Rails);
    sealed record MeasuredTrack(double Offset,string[] Sources,bool FullSupport);
    sealed record RawTrace(MeasuredTrack[] Tracks);
    readonly Dictionary<Strip,RawTrace> independentlyCheckable=[];
    Seg[] rawRailStrokes=[];
    Index<int>? rawRailSite;

    // The medial-pair generator deliberately ignores small spacings. Establish
    // actual simultaneous track count from raw measured geometry before any
    // ordinary pair can be emitted. A 3/4-track band is held until an independent
    // exterior proof succeeds; guessing the widest surviving pair is unsafe.
    HashSet<Strip> RawRailVetoes(List<Strip> pairs,Seg[] strokes,Index<int> site,out HashSet<string> heldSources)
    {
        heldSources=new(StringComparer.Ordinal);
        independentlyCheckable.Clear();
        rawRailStrokes=strokes;
        rawRailSite=site;
        HashSet<Strip> held=[];
        if(pairs.Count>100_000)return pairs.ToHashSet();
        int work=0;
        foreach(var p in pairs)
        {
            var axis=p.Axis;
            if(work>3_000_000){held.Add(p);continue;}
            V u=axis.U,n=u.Left;
            double half=axis.Width*.5,max=half+.05;
            bool aIsLeft=(p.A.Mid-axis.A).Dot(n)<(p.B.Mid-axis.A).Dot(n);
            // Both known fitted faces count even on the legacy slightly
            // tapered two-face path. Additional raw tracks cannot use that
            // exception to make a three-track band look two-track.
            List<(double Offset,double Lo,double Hi,string Id)> rails=
                [(-half,0,axis.Length,aIsLeft?p.A.Id:p.B.Id),(half,0,axis.Length,aIsLeft?p.B.Id:p.A.Id)];
            int visits=0;
            bool cap=false;
            foreach(int index in site.Query(axis.Box.Grow(max)))
            {
                if(++work>3_000_000||++visits>4096){cap=true;break;}
                var s=strokes[index];
                if(s.Id==p.A.Id||s.Id==p.B.Id)continue;
                double angular=Math.Abs(s.U.Cross(u));
                if(s.Width!=0||angular>Math.Sin(Math.PI/180))continue;
                V a=s.A-axis.A,b=s.B-axis.A;
                double at=a.Dot(u),bt=b.Dot(u);
                double lo=Math.Max(0,Math.Min(at,bt)),hi=Math.Min(axis.Length,Math.Max(at,bt));
                if(hi-lo<.05)continue;
                double ai=a.Dot(n),bi=b.Dot(n);
                double lowOffset=ai+(bi-ai)*(lo-at)/(bt-at),highOffset=ai+(bi-ai)*(hi-at)/(bt-at);
                if(Math.Abs(lowOffset)>max||Math.Abs(highOffset)>max)continue;
                if(angular>1e-6){cap=true;break;} // unresolved intervening nonparallel geometry
                if(rails.Count>=64){cap=true;break;}
                rails.Add(((lowOffset+highOffset)*.5,lo,hi,s.Id));
            }
            if(cap)
            {
                held.Add(p);
                heldSources.UnionWith(rails.Select(r=>r.Id));
                continue;
            }
            if(rails.Count<3)continue;
            List<MeasuredTrack> tracks=[];
            List<(double Position,int Delta)> events=[];
            var sorted=rails.OrderBy(r=>r.Offset).ToArray();
            for(int i=0;i<sorted.Length;)
            {
                int begin=i++;
                while(i<sorted.Length&&sorted[i].Offset-sorted[begin].Offset<=.05)i++;
                var spans=sorted[begin..i].OrderBy(r=>r.Lo).ToArray();
                double lo=spans[0].Lo,hi=spans[0].Hi;
                bool hasSupport=false,fullSupport=false;
                void CompleteRun()
                {
                    if(hi-lo<299.9999)return;
                    events.Add((lo,1));
                    events.Add((hi-299.9999,-1));
                    hasSupport=true;
                    fullSupport|=lo<=.05&&hi>=axis.Length-.05;
                }
                foreach(var r in spans.Skip(1))
                {
                    // Join physically touching fragments *before* constructing
                    // the shared-start interval: trim-after-merge is essential.
                    if(r.Lo<=hi+.05){hi=Math.Max(hi,r.Hi);continue;}
                    CompleteRun();
                    lo=r.Lo;hi=r.Hi;
                }
                CompleteRun();
                if(hasSupport)tracks.Add(new(spans[0].Offset,spans.Select(t=>t.Id).Distinct().ToArray(),fullSupport));
            }
            int active=0,peak=0;
            foreach(var e in events.OrderBy(e=>e.Position).ThenByDescending(e=>e.Delta))
                peak=Math.Max(peak,active+=e.Delta);
            // Three distinct physical tracks with incomplete co-support are
            // not a measured two-face wall either. Decline rather than join
            // unlike longitudinal sub-ranges.
            if(tracks.Count<3)continue;
            held.Add(p);
            heldSources.UnionWith(tracks.SelectMany(t=>t.Sources));
            if(peak!=tracks.Count||tracks.Count is <3 or >4||tracks.Any(t=>!t.FullSupport)||
               p.Axis.Width is <100 or >500||Math.Abs(p.A.U.Cross(u))>1e-7||Math.Abs(p.B.U.Cross(u))>1e-7||
               Math.Abs(tracks[0].Offset+half)>.05||Math.Abs(tracks[^1].Offset-half)>.05||
               !(tracks[0].Sources.Contains(p.A.Id)&&tracks[^1].Sources.Contains(p.B.Id)||
                 tracks[0].Sources.Contains(p.B.Id)&&tracks[^1].Sources.Contains(p.A.Id)))continue;
            independentlyCheckable[p]=new(tracks.ToArray());
        }
        if(held.Count==0)return held;
        var bands=new Index<Strip>(held,p=>p.Axis.Box.Grow(p.Axis.Width*.5+.05));
        foreach(var p in pairs)
        {
            var s=p.Axis;
            foreach(var band in bands.Query(s.Box))
            {
                if(++work>4_000_000){held.Add(p);independentlyCheckable.Remove(p);break;}
                var t=band.Axis;
                if(t.Width<=s.Width+.05||Math.Abs(s.U.Cross(t.U))>1e-6)continue;
                double a=(s.A-t.A).Dot(t.U),b=(s.B-t.A).Dot(t.U);
                if(Math.Min(t.Length,Math.Max(a,b))-Math.Max(0,Math.Min(a,b))<299.9999)continue;
                if(Math.Abs((s.Mid-t.A).Cross(t.U))+s.Width*.5>t.Width*.5+.05)continue;
                held.Add(p);
                independentlyCheckable.Remove(p);
                break;
            }
        }
        return held;
    }

    Dictionary<Strip,ExteriorRailBundle> ExteriorRails(List<Strip> pairs,HashSet<Strip> rawVeto)
    {
        Dictionary<Strip,ExteriorRailBundle> result=[];
        if(independentlyCheckable.Count==0||rawRailSite==null)return result;
        var site=rawRailSite;
        var incident=pairs.SelectMany(s=>new[]{(s.A.Id,s),(s.B.Id,s)}).ToLookup(x=>x.Id,x=>x.s);
        long work=0;
        bool Overlaps(Seg a,Seg b)
        {
            V u=a.U;
            double x=(b.A-a.A).Dot(u),y=(b.B-a.A).Dot(u);
            return Math.Min(a.Length,Math.Max(x,y))-Math.Max(0,Math.Min(x,y))>5;
        }
        bool PlainSupport(Strip s)
        {
            if(rawVeto.Contains(s))return false;
            int probes=0;
            foreach(var rail in new[]{s.A.Id,s.B.Id})
            foreach(var p in incident[rail])
            {
                if(++work>1_000_000||++probes>64)return false;
                if(p!=s&&(Overlaps(s.Axis,p.Axis)||Overlaps(p.Axis,s.Axis)))return false;
            }
            return true;
        }
        var supports=new Index<Strip>(pairs.Where(PlainSupport),s=>s.Axis.Box);
        foreach(var (outside,proof) in independentlyCheckable)
        {
            if(work>1_000_000)break;
            var sources=proof.Tracks.SelectMany(t=>t.Sources).ToHashSet(StringComparer.Ordinal);
            var target=outside.Axis;
            bool incomplete=false;
            bool Continuity(bool start)
            {
                V p=start?target.A:target.B,u=target.U*(start?-1:1);
                int probes=0;
                foreach(var witness in supports.Query(Box.Of(p,p).Grow(80)))
                {
                    if(++work>1_000_000||++probes>64){incomplete=true;return false;}
                    if(sources.Contains(witness.A.Id)||sources.Contains(witness.B.Id)||
                       Math.Abs(witness.Axis.Width-target.Width)>.05||
                       Math.Abs(witness.Axis.U.Cross(u))>1e-7)continue;
                    var existing=witness.Axis;
                    double a=(existing.A-p).Dot(u),b=(existing.B-p).Dot(u);
                    V near=a<=b?existing.A:existing.B;
                    double nearT=Math.Min(a,b);
                    if(nearT>=-.05&&nearT<=80&&Math.Max(a,b)>=300&&Math.Abs((near-p).Cross(u))<=.05)return true;
                }
                return false;
            }
            bool Competing(MeasuredTrack track,bool start)
            {
                V p=(start?target.A:target.B)+target.U.Left*track.Offset;
                V u=target.U*(start?-1:1);
                var bounds=Box.Of(p-u*.05,p+u*380).Grow(.05);
                int probes=0;
                List<(double Lo,double Hi)> spans=[];
                foreach(int index in site.Query(bounds))
                {
                    if(++work>1_000_000||++probes>64){incomplete=true;return false;}
                    var s=rawRailStrokes[index];
                    var a=s.A-p;var b=s.B-p;
                    if(Math.Abs(s.U.Cross(u))>1e-7||Math.Abs(a.Cross(u))>.05||Math.Abs(b.Cross(u))>.05)continue;
                    double at=a.Dot(u),bt=b.Dot(u);
                    double lo=Math.Max(0,Math.Min(at,bt)),hi=Math.Min(380,Math.Max(at,bt));
                    if(hi-lo>.05)spans.Add((lo,hi));
                }
                double end=0;bool begun=false;
                foreach(var span in spans.OrderBy(span=>span.Lo))
                {
                    if(!begun){if(span.Lo>80)break;begun=true;end=span.Hi;}
                    else if(span.Lo<=end+.05)end=Math.Max(end,span.Hi);
                    else break;
                    if(end>=300)return true;
                }
                return false;
            }
            if(words.Query(target.Box.Grow(target.Width*.5+80))
                .Any(w=>w.Opening!=null&&target.Dist(w.At)<=target.Width*.5+80)||
                !Continuity(true)||!Continuity(false))continue;
            var interior=proof.Tracks.Skip(1).SkipLast(1);
            if(interior.Any(t=>Competing(t,true)||Competing(t,false))||incomplete)continue;
            result[outside]=new(outside,sources.Order(StringComparer.Ordinal).ToArray());
        }
        // The guard remains closed for every unproved broad or nested pair.
        // Only an actual measured external span with independent witnesses
        // is permitted to enter the unchanged standard wall assembly.
        foreach(var outside in result.Keys)rawVeto.Remove(outside);
        return result;
    }
}
