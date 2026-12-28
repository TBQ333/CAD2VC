namespace Cad2Vc;

// Features use a metric candidate frame. Folding both image axes makes the
// classifier independent of stroke direction and reflection. Never use the
// folded image to infer a pose: only the source transform carries handedness.
internal static partial class AdaptiveNet
{
    internal static ContextNet.Result Classify(Seg axis,IEnumerable<Seg> strokes,bool dashed)
    {
        double length=axis.Length,width=axis.Width;
        if(!(length>0&&width>0&&double.IsFinite(length+width)))return default;
        Span<double> input=stackalloc double[117];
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
                int col=(int)(Math.Abs((x+t*a)/length)*18);
                int row=(int)(Math.Abs((y+t*b)/height)*18);
                if((uint)col<12&&(uint)row<9)input[9+row*12+col]=1;
            }
        }
        if(input[3]<2||input[3]>64)return default;
        for(int i=3;i<9;i++)input[i]=Math.Log(1+input[i]);
        return Predict(input);
    }

    internal static ContextNet.Result Predict(Span<double> x)
    {
        for(int i=0;i<x.Length;i++)x[i]=(x[i]-Mean[i])/Scale[i];
        Span<double> hidden=stackalloc double[64];
        double mix=Bias[0];
        for(int j=0;j<32;j++)
        {
            double a=Vb[j],b=Ib[j];
            for(int i=0;i<9;i++)a+=x[i]*Vw[i*32+j];
            for(int i=0;i<108;i++)b+=x[i+9]*Iw[i*32+j];
            hidden[j]=Math.Tanh(a);
            hidden[j+32]=Math.Tanh(b);
            mix+=hidden[j]*Gate[j]+hidden[j+32]*Gate[j+32];
        }
        double g=1/(1+Math.Exp(-Math.Clamp(mix,-32,32)));
        Span<double> logits=stackalloc double[8];
        int best=0;
        for(int j=0;j<8;j++)
        {
            double value=Offset[j];
            for(int i=0;i<64;i++)value+=hidden[i]*(i<32?g:1-g)*Out[i*8+j];
            logits[j]=value;
            if(value>logits[best])best=j;
        }
        double sum=0;
        foreach(var value in logits)sum+=Math.Exp(value-logits[best]);
        return new(best,1/sum,g);
    }

}

