namespace Cad2Vc;

// Features use a metric candidate frame. Folding both image axes makes the
// classifier independent of stroke direction and reflection. Never use the
// folded image to infer a pose: only the source transform carries handedness.
internal static partial class ContextNet
{
    internal static readonly string[] Roles=["wall","fence","background","conveyor","rack","workstation","robot","machine"];
    internal readonly record struct Result(int Label,double Score,double Gate);

    // Retain the compact expert for clean sparse windows. The augmented
    // model supplies new evidence on weak, fragmented or crowded inputs.
    internal static Result Classify(Seg axis,IEnumerable<Seg> strokes,bool dashed)
    {
        var ink=strokes as Seg[]??strokes.ToArray();
        var baseVote=Compact(axis,ink,dashed);
        if(baseVote.Score>=.90||baseVote.Label==1&&baseVote.Score>=.5)return baseVote;
        var alternative=AdaptiveNet.Classify(axis,ink,dashed);
        return alternative.Score>baseVote.Score?alternative:baseVote;
    }

    static Result Compact(Seg axis,IEnumerable<Seg> strokes,bool dashed)
    {
        double length=axis.Length,width=axis.Width;
        if(!(length>0&&width>0&&double.IsFinite(length+width)))return default;
        Span<double> input=stackalloc double[57];
        input.Clear();
        input[0]=Math.Log(length/3000);
        input[1]=Math.Log(width/120);
        input[2]=dashed?1:0;
        var u=axis.U;var v=u.Left;var center=axis.Mid;
        double height=Math.Max(2000,width*1.5);
        foreach(var e in strokes)
        {
            if(e.Length<=9.99)continue;
            var p=e.A-center;
            double x=p.Dot(u),y=p.Dot(v),a=e.D.Dot(u),b=e.D.Dot(v);
            double dx=Math.Abs(a),dy=Math.Abs(b);
            input[3]++;
            if(dx>.65*length&&dy<.03*dx)input[4]++;
            if(dy>Math.Min(500,width*.7)&&dx<.03*dy)input[5]++;
            if(dx>.1*dy&&dy>.1*dx)input[6]++;
            if(Math.Abs(x+a*.5)>.43*length&&dy>width*.9)input[7]++;
            if(e.Length<220)input[8]++;
            for(int i=0;i<=16;i++)
            {
                double t=i/16d;
                int col=(int)(Math.Abs((x+t*a)/length)*12);
                int row=(int)(Math.Abs((y+t*b)/height)*12);
                if((uint)col<8&&(uint)row<6)input[9+row*8+col]=1;
            }
        }
        if(input[3]<2||input[3]>64)return default;
        for(int i=3;i<9;i++)input[i]=Math.Log(1+input[i]);
        return Predict(input);
    }

    internal static Result Predict(Span<double> x)
    {
        for(int i=0;i<x.Length;i++)x[i]=(x[i]-Mean[i])/Scale[i];
        Span<double> hidden=stackalloc double[40];
        double mix=Bias[0];
        for(int j=0;j<20;j++)
        {
            double a=Vb[j],b=Ib[j];
            for(int i=0;i<9;i++)a+=x[i]*Vw[i*20+j];
            for(int i=0;i<48;i++)b+=x[i+9]*Iw[i*20+j];
            hidden[j]=Math.Tanh(a);
            hidden[j+20]=Math.Tanh(b);
            mix+=hidden[j]*Gate[j]+hidden[j+20]*Gate[j+20];
        }
        double g=1/(1+Math.Exp(-Math.Clamp(mix,-32,32)));
        Span<double> logits=stackalloc double[8];
        int best=0;
        for(int j=0;j<8;j++)
        {
            double value=Offset[j];
            for(int i=0;i<40;i++)value+=hidden[i]*(i<20?g:1-g)*Out[i*8+j];
            logits[j]=value;
            if(value>logits[best])best=j;
        }
        double sum=0;
        foreach(var value in logits)sum+=Math.Exp(value-logits[best]);
        return new(best,1/sum,g);
    }

    internal static Result Equipment(EquipmentOccurrence shape)
    {
        var s=shape.Size;
        bool horizontal=s.X>=s.Y;
        double length=Math.Max(s.X,s.Y),width=Math.Min(s.X,s.Y);
        if(length is <800 or >12000||width is <350 or >3200||shape.Profile.Length is <6 or >16000)return default;
        // Larger inputs require two sampled views, each within the original budget.
        if(shape.Profile.Length>4096)
        {
            var frame=new Seg(horizontal?new(-length/2,0):new(0,-length/2),
                              horizontal?new(length/2,0):new(0,length/2),"profile",width);
            var a=AdaptiveNet.Classify(frame,SemanticNet.Tile(frame,shape.Profile,24),false);
            var b=AdaptiveNet.Classify(frame,SemanticNet.Tile(frame,shape.Profile,48),false);
            if(a.Label!=b.Label||a.Label is not (6 or 7)||Math.Min(a.Score,b.Score)<.92)return default;
            var expected=ObjectEvidence.Role(shape);
            if(expected!=""&&expected!=Roles[a.Label])return default;
            return a with {Score=Math.Min(a.Score,b.Score)};
        }
        var d=horizontal?new V(length*.5,0):new V(0,length*.5);
        var profile=shape.Profile.Length<=64?shape.Profile:
            shape.Profile.OrderByDescending(e=>e.Length).Take(24).ToArray();
        var result=Classify(new(d*(-1),d,"profile",width),profile,false);
        if(result.Label<3||result.Score<.92)return default;
        if(result.Label==5&&(width<480||length/width>3.5))return default;
        if(result.Label==3)
        {
            if(length<width*1.6)return default;
            var bars=shape.Profile.Where(e=>Math.Abs(e.U.Dot(d.Unit))<.01&&e.Length>width*.55)
                .Select(e=>e.Mid.Dot(d.Unit)).Where(x=>Math.Abs(x)<length*.46).Order().ToArray();
            int count=0;
            double last=double.NegativeInfinity;
            foreach(double x in bars)if(x-last>.03*length){last=x;count++;}
            if(count<5||bars[^1]-bars[0]<length*.5)return default;
        }
        return result;
    }

    internal static string? DeviceRole(Result result,string prior)
    {
        if(result.Score<.92||result.Label<3)return null;
        var role=Roles[result.Label];
        return prior=="unknown"||prior==role||prior=="rail_frame"&&role=="conveyor"?role:null;
    }
}
