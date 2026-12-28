using System.Diagnostics;
using System.Text.Json;

namespace Cad2Vc;

// Read-only inference over the original stroke graph. Geometry results enter
// only during reconciliation, never as labels or features.
internal static partial class SemanticNet
{
    internal static int CheckSemantic()
    {
        int n=0;
        void Test(bool ok){if(!ok)throw new InvalidDataException($"Semantic test {n}");n++;}
        Test(Predict([1,.5,.85,0,1,.5,0,0,0]).Label==0);
        Test(Predict([.1,-1,.92,1,.5,1,1,0,3]).Label==1);
        Test(Predict([0,0,1,0,0,0,2,1.5,0]).Label==2);
        var p=new Plan();
        var truths=new List<V>();
        foreach(double angle in new[]{0,.41,1.99})
        foreach(int sign in new[]{1,-1})
        {
            var origin=new V(truths.Count*40000,2000);
            truths.Add(origin);
            V u=V.Polar(angle),v=u.Left*sign;
            V Point(double x,double y)=>origin+u*x+v*y;
            void Line(double a,double b,double c,double d)=>
                p.Edges.Add(new(Point(a,b),Point(c,d),p.Edges.Count.ToString()));
            Line(-3600,-100,3600,-100);
            Line(3600,100,-3600,100);
            foreach(int x in new[]{-3600,3600})Line(x,-800,x,800);
        }
        var direct=Detect(p,out bool truncated);
        var isolated=Infer(p,out bool capped);
        Test(!truncated&&!capped&&direct.SequenceEqual(isolated));
        foreach(var origin in truths)
        {
            var v=isolated.Single(z=>z.Axis.Mid.Distance(origin)<.1);
            Test(v.Label==0);
            Test(Math.Abs(v.Axis.Width-200)<.001);
        }
        return n;
    }

    internal static (int Label,double Score) Predict(double[] x)
    {
        if(x.Length!=9||x.Any(v=>!double.IsFinite(v)))throw new InvalidDataException();
        var logits=C.ToArray();
        for(int h=0;h<B.Length;h++)
        {
            double a=B[h];
            for(int i=0;i<x.Length;i++)a+=x[i]*W[i*B.Length+h];
            double t=Math.Tanh(a);
            for(int j=0;j<3;j++)logits[j]+=t*V2[h*3+j];
        }
        double max=logits.Max();
        return (Array.IndexOf(logits,max),1/logits.Sum(v=>Math.Exp(v-max)));
    }

    internal sealed record Vote(Seg Axis,int Label,double Score,int Supports,int Bars,
        ContextNet.Result Context=default,bool Adjusted=false,int Prior=0,double Initial=0,bool Dense=false);
    sealed record Finding(Vote Vote,string Reason,string? Group);
    static double[] Features(Plan p,Seg span,Seg a,Seg b,Seg[] local,Index<Section> sections)
    {
        int bars=0,peers=0;
        bool left=false,right=false,capA=false,capB=false;
        V u=span.U;
        double l=span.Length,d=span.Width;
        foreach(var q in local)
        {
            if(q.Id==a.Id||q.Id==b.Id||q.Length<10)continue;
            double x=(q.A-span.A).Dot(u),y=(q.B-span.A).Dot(u);
            double h=(q.Mid-span.A).Cross(u);
            if(Math.Abs(q.U.Dot(u))<.02)
            {
                double at=(x+y)/2;
                if(q.Dist(span.A+u*at)>d*.55)continue;
                if(at>15&&at<l-15&&q.Length>=d*.7)bars++;
                if(Math.Abs(at)<15){if(q.Length>d*1.4)left=true;else if(q.Length>=d*.75)capA=true;}
                if(Math.Abs(at-l)<15){if(q.Length>d*1.4)right=true;else if(q.Length>=d*.75)capB=true;}
            }
            else if(Math.Abs(q.U.Cross(u))<.01)
            {
                if(Math.Abs(h)<600&&Math.Min(l,Math.Max(x,y))-Math.Max(0,Math.Min(x,y))>.4*l)peers++;
                if(Math.Abs(Math.Abs(h)-d*.5)<5&&q.Length>300)
                {
                    if(Math.Abs(Math.Max(x,y))<15)left=true;
                    if(Math.Abs(Math.Min(x,y)-l)<15)right=true;
                }
            }
        }
        int posts=sections.Query(span.Box.Grow(180)).Take(256).Count(s=>
            s.Width is >=25 and <=185&&s.Depth is >=25 and <=185&&span.Dist(s.Center)<Math.Max(80,d));
        return [Math.Log(l/3000),Math.Log(d/120),l/Math.Max(a.Length,b.Length),
            p.Dashed.Contains(a.Id)||p.Dashed.Contains(b.Id)?1:0,
            (left?.5:0)+(right?.5:0),(capA?.5:0)+(capB?.5:0),
            Math.Log(1+Math.Min(20,bars)),Math.Log(1+Math.Min(12,peers)),Math.Min(4,posts)];
    }

    internal static List<Vote> Detect(Plan p,out bool limited)
    {
        limited=false;
        List<Vote> votes=[];
        var edges=p.Edges.Where(x=>x.Length>=10).ToArray();
        var index=new Index<int>(Enumerable.Range(0,edges.Length),i=>edges[i].Box);
        var sections=new Index<Section>(p.Sections,s=>new(s.Center,s.Center));
        int work=0;
        for(int i=0;i<edges.Length;i++)
        {
            var a=edges[i];
            if(a.Length<800)continue;
            var hits=index.Query(a.Box.Grow(650)).Take(769).ToArray();
            if((work+=hits.Length)>8000000||votes.Count>=30000){limited=true;break;}
            if(hits.Length>768){limited=true;continue;}
            V u=a.U;
            foreach(int j in hits)
            {
                if(votes.Count>=30000){limited=true;return votes;}
                if(j<=i)continue;
                var b=edges[j];
                if(b.Length<800||Math.Abs(u.Cross(b.U))>.001)continue;
                double y=u.Cross(b.Mid-a.A);
                if(Math.Abs(y) is <22 or >600)continue;
                double t=(b.Mid-a.A).Dot(u);
                double lo=Math.Max(0,t-b.Length*.5),hi=Math.Min(a.Length,t+b.Length*.5);
                if(hi-lo<800||hi-lo<Math.Max(a.Length,b.Length)*.4)continue;
                V start=a.A+u.Left*(y*.5);
                var span=new Seg(start+u*lo,start+u*hi,"ai",Math.Abs(y));
                var local=index.Query(span.Box.Grow(650)).Take(769).Select(k=>edges[k]).ToArray();
                if((work+=local.Length)>8000000){limited=true;return votes;}
                if(local.Length>768){limited=true;continue;}
                var x=Features(p,span,a,b,local,sections);
                var (label,score)=Predict(x);
                int supports=(int)(x[4]*2+x[8]),bars=(int)Math.Round(Math.Exp(x[6])-1);
                // A larger context can expose a distant back of a cabinet.
                // Skip crowded windows instead of sampling a biased prefix.
                var window=index.Query(span.Box.Grow(1250)).Take(65).Select(k=>edges[k]).ToArray();
                bool dense=window.Length>64;
                var context=dense?Multi(span,local,x[3]>0):ContextNet.Classify(span,window,x[3]>0);
                votes.Add(Decide(span,label,score,supports,bars,context,dense));
            }
        }
        return votes;
    }

    internal sealed record Survey(List<Vote> Votes,bool Limited,long Ms)
    {
        public List<Probe> Independent {get;init;}=[];
    }

    internal static Survey? SurveyPlan(Plan plan)
    {
        var clock=Stopwatch.StartNew();
        try
        {
            var votes=Infer(plan,out bool limited);
            var probes=Propose(plan,new Index<Seg>(plan.Edges,e=>e.Box));
            return new(votes,limited,clock.ElapsedMilliseconds){Independent=probes};
        }
        catch(Exception e)
        {
            Console.WriteLine($"semantic=fallback reason={e.GetType().Name}");
            return null;
        }
    }

    internal static void Run(Result r,string sha,string output,string? svg,bool enabled,bool audit=false)
    {
        var timer=Stopwatch.StartNew();
        string file=Path.ChangeExtension(output,"semantic.json");
        try
        {
            if(!enabled||r.Source.Survey is not {} survey)return;
            var (votes,limited,inferenceMs)=survey;
            var lines=r.Walls.Select(w=>(w.Edge,w.GroupId,Wall:true))
                .Concat(r.Fences.Select(f=>(f.Edge,f.GroupId,Wall:false))).ToArray();
            var groups=r.Groups.ToDictionary(g=>g.Id);
            var ix=new Index<int>(Enumerable.Range(0,lines.Length),i=>lines[i].Edge.Box.Grow(lines[i].Edge.Width));
            List<Finding> found=[];
            int agreed=0;
            foreach(var v in votes.OrderByDescending(v=>v.Score))
            {
                if(v.Score<.9)continue;
                var s=v.Axis;
                var match=ix.Query(s.Box.Grow(s.Width)).Take(128).Select(k=>lines[k])
                    .Where(q=>Math.Abs(s.U.Cross(q.Edge.U))<.01&&q.Edge.Dist(s.Mid)<Math.Max(s.Width,q.Edge.Width)*.55)
                    .OrderBy(q=>q.Edge.Dist(s.Mid)).FirstOrDefault();
                if(match.GroupId!=null)
                {
                    var g=groups[match.GroupId];
                    bool optional=g.Evidence.Contains("offset_outline")||g.Evidence.Contains("isolated_return");
                    if(!optional&&v.Label==(match.Wall&&!g.Evidence.Contains("joint_measured_panel")?0:1)){agreed++;continue;}
                    if(optional&&v.Label!=0)continue;
                    found.Add(new(v,optional?"outline":"conflict",match.GroupId));
                }
                else if(v.Label<2&&v.Supports>=1&&v.Bars<=3&&s.Length>=1800)
                    found.Add(new(v,"candidate",null));
            }
            var independent=survey.Independent.Where(t=>t.Prediction.Label<2&&t.Prediction.Score>=.94)
                .Where(t=>!ix.Query(t.Axis.Box.Grow(300)).Take(128).Select(k=>lines[k].Edge)
                    .Any(e=>Math.Abs(e.U.Cross(t.Axis.U))<.01&&e.Dist(t.Axis.Mid)<Math.Max(150,e.Width)));
            if(!r.Source.HasFatalLoss&&lines.Length>0)
                foreach(var t in independent.OrderByDescending(t=>t.Prediction.Score).Take(128))
                    found.Add(new(new(t.Axis,t.Prediction.Label,t.Prediction.Score,0,0,t.Prediction),"candidate",null));
            List<Finding> selected=[];
            foreach(var f in found.OrderBy(f=>f.Reason=="outline"?0:f.Reason=="conflict"?1:2)
                .ThenByDescending(f=>f.Vote.Axis.Length*f.Vote.Score))
            {
                if(selected.Any(q=>q.Vote.Axis.Mid.Distance(f.Vote.Axis.Mid)<1800||
                   f.Group!=null&&f.Group==q.Group))continue;
                if(selected.Count(q=>q.Reason==f.Reason)>=16)continue;
                selected.Add(f);
                if(selected.Count==48)break;
            }
            if(svg!=null&&selected.Count>0)
            {
                var diagram=new Diagram(r);
                for(int i=0;i<selected.Count;i++)
                {
                    var s=selected[i].Vote.Axis;
                    diagram.Save(Path.Combine(svg,$"{sha[..12]}-AI{i+1}.svg"),s.Mid,null,s);
                }
            }
            var axes=r.Source.Axes;
            var reviews=EvaluateGroups(r);
            var report=new{model="ContextNet-2",sha,limited,reviews,
                probes=survey.Independent.Count,dense=votes.Count(v=>v.Dense),
                changed=votes.Count(v=>v.Label!=v.Prior),
                evaluated=votes.Count(t=>t.Context.Score>0),adjusted=votes.Count(t=>t.Adjusted),
                distribution=Enumerable.Range(0,8).Select(i=>votes.Count(t=>t.Context.Score>0&&t.Context.Label==i)),
                devices=r.ReviewFamilies.Select(f=>{
                    var raw=ContextNet.Equipment(f.Sample);
                    var role=ContextNet.DeviceRole(raw,f.Prediction.Kind);
                    if(role!=null&&!ObjectEvidence.CanLoad(ObjectEvidence.Role(f.Sample),role))role=null;
                    if(f.Options.Count>0&&!f.Options.Any(o=>o.Role==role))role=null;
                    return new{group=f.Group,role,context=raw};
                })
                    .Where(f=>f.role!=null).Take(128)
                    .Select(f=>new{f.group,f.role,score=Math.Round(f.context.Score,4)}),scanned=votes.Count,agreed,elapsedMs=timer.ElapsedMilliseconds+inferenceMs,
                classes=Enumerable.Range(0,3).Select(j=>votes.Count(q=>q.Label==j)),
                items=selected.Select(f=>new{reason=f.Reason,group=f.Group,label=f.Vote.Label,
                    context=f.Vote.Context.Label,confidence=Math.Round(f.Vote.Context.Score,4),
                    score=Math.Round(f.Vote.Score,4),a=axes.World(f.Vote.Axis.A).XY,b=axes.World(f.Vote.Axis.B).XY})};
            if(audit)WriteAudit(r,output,sha,survey,reviews);
            Program.Atomic(file,JsonSerializer.SerializeToUtf8Bytes(report));
            Console.WriteLine($"semantic=ok votes={votes.Count} review={selected.Count} ms={timer.ElapsedMilliseconds+inferenceMs}");
        }
        catch(Exception e){Console.WriteLine($"semantic=fallback reason={e.GetType().Name}");}
    }
}
