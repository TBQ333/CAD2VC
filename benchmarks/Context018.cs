namespace Cad2Vc;

internal static class ContextChecks
{
    public static void Main()
    {
        ObjectChecks.Run();
        AdaptiveChecks.Run();
        var random=new Random(31819);
        int[,] confusion=new int[3,8];
        for(int i=0;i<1500;i++)
        {
            int kind=i%3;
            var u=V.Polar(random.NextDouble()*Math.Tau);
            var v=u.Left*(i%2==0?1:-1);
            var origin=new V(20000,-35000);
            V P(double x,double y)=>origin+u*x+v*y;
            double l=2400+3700*random.NextDouble(),w=90+80*random.NextDouble(),h=900+1500*random.NextDouble();
            var a=new Seg(P(0,0),P(l,0),"axis",w);
            List<Seg> ink=[];
            void Line(double x,double y,double xx,double yy)=>ink.Add(new(P(x,y),P(xx,yy),"s"+ink.Count));
            foreach(int side in new[]{-1,1})Line(0,w*.5*side,l,w*.5*side);
            if(kind==0)
                foreach(double x in new[]{0,l}){Line(x,-h,x,h);Line(x+w,-h,x+w,h*.3);}
            else if(kind==1)
            {
                Line(l,0,l,h);Line(l+w,0,l+w,h);Line(0,0,-800,0);
            }
            else
            {
                foreach(double x in new[]{0,l}){Line(x,0,x,h);Line(x+w,0,x+w,h);}
                Line(0,h,l,h);Line(0,h*.8,l,h*.8);
            }
            var result=ContextNet.Classify(a,ink,false);
            if(result.Score<=0||result.Gate is <=0 or >=1)throw new InvalidDataException("branch");
            confusion[kind,result.Label]++;
            var opposite=ContextNet.Classify(new(a.B,a.A,"reverse",w),ink,false);
            if(opposite.Label!=result.Label)throw new InvalidDataException("orientation");
        }
        for(int k=0;k<3;k++)Console.WriteLine("challenge "+k+" "+string.Join(",",Enumerable.Range(0,8).Select(i=>confusion[k,i])));
        if(Enumerable.Range(0,3).Any(k=>confusion[k,k]<450))throw new InvalidDataException("challenge regression");
        // Separate stress set: partial strokes, offset joints and parallel clutter.
        int[] correct=new int[3],falseWall=new int[3];
        int[,] automatic=new int[2,3];
        int[] recovered=new int[3];
        for(int i=0;i<3000;i++)
        {
            int k=i%3;
            double Range(double lo,double hi)=>lo+(hi-lo)*random.NextDouble();
            double l=Range(1700,8600),d=Range(75,260),h=Range(450,2100);
            var axis=new Seg(new(0,0),new(l,0),"axis",d);
            List<Seg> ink=[];
            void Line(double x,double y,double a,double b)=>ink.Add(new(new(x,y),new(a,b),"s"+ink.Count));
            foreach(double y in new[]{-.5*d,.5*d})Line(-Range(0,90),y,l+Range(0,190),y);
            double dx=Range(.6,1.6)*d;
            if(k==0)
            {
                foreach(double x in new[]{0,l})
                {
                    Line(x,-h,x,h);Line(x-dx,-h*.65,x-dx,h*.9);
                }
                Line(l*.18,0,l*.86,0);
            }
            if(k==1)
            {
                Line(0,0,0,h);Line(-dx,60,-dx,h);
                Line(l,.5*d,l+Range(400,2200),.5*d);
                Line(l*.4,-d,l*.4,d);
            }
            if(k==2)
            {
                foreach(double x in new[]{0,l}){Line(x,0,x,h);Line(x-dx,0,x-dx,h);}
                Line(0,h,l,h);Line(l*.06,h*.65,l*.9,h*.65);
            }
            for(int j=0;j<i%5;j++)Line(Range(0,l),Range(-500,500),Range(0,l),Range(-500,500));
            var guess=ContextNet.Classify(axis,ink,false);
            for(int mode=0;mode<2;mode++)
            {
                var plan=new Plan{InsUnits=4};
                plan.Edges.AddRange(ink);
                if(mode==1)plan.Survey=new(SemanticNet.Detect(plan,out bool limited),limited,0);
                var result=new Spatial(plan).Run();
                if(mode==1&&result.Walls.Any(w=>w.SourceKind=="backed_section"))
                {
                    new Assembly3d(result).Run();
                    if(result.Walls.Any(w=>w.SourceKind=="backed_section"&&result.PreviewPlanClear.Contains(w.Id)))recovered[k]++;
                }
                if(result.Walls.Any(w=>w.Status=="VERIFIED"&&Math.Abs(w.Edge.U.X)>.999&&
                    w.Edge.Dist(axis.Mid)<1&&w.Edge.Length>=l*.8))automatic[mode,k]++;
            }
            if(guess.Label==k)correct[k]++;
            if(k!=0&&guess.Label==0)falseWall[k]++;
        }
        for(int i=0;i<2;i++)Console.WriteLine($"Automatic wall mode {i} {automatic[i,0]} {automatic[i,1]} {automatic[i,2]}");
        if(recovered[0]==0||recovered[1]!=0||recovered[2]!=0||automatic[1,1]>=automatic[0,1]||
            automatic[1,2]>automatic[0,2])throw new InvalidDataException("layout risk regression");
        Console.WriteLine("Safe preview recoveries "+string.Join(",",recovered));
        Console.WriteLine("Held out stress correct per 1000: "+string.Join(",",correct)+" false wall "+string.Join(",",falseWall));
        // Frozen independent split. Offset supports and intermittent
        // double skins; no generated sample is passed to the trainer.
        int[] baseline=new int[3],joint=new int[3],preview=new int[3];
        var rng=new Random(239810);
        bool exported=false;
        for(int i=0;i<900;i++)
        {
            int k=i%3;
            var u=V.Polar(rng.NextDouble()*Math.Tau);
            var v=u.Left*(i%2==0?1:-1);
            V P(double x,double y)=>new V(15000,15000)+u*x+v*y;
            double length=3000+4000*rng.NextDouble(),width=100+140*rng.NextDouble();
            double offset=width*(.9+.2*rng.NextDouble());
            double depth=1350+700*rng.NextDouble();
            List<Seg> ink=[];
            void Stroke(double x,double y,double a,double b)=>ink.Add(new(P(x,y),P(a,b),"n"+ink.Count));
            foreach(double y in new[]{-.5*width,.5*width})
                Stroke(-width*.2,y,length+width*.25,y);
            if(k==0)
            {
                foreach(double x in new[]{0,length-offset})
                {
                    Stroke(x,-depth,x,depth);
                    Stroke(x+offset,-depth*.5,x+offset,depth);
                }
                Stroke(length*.22,0,length*.78,0);
            }
            if(k==1)
            {
                Stroke(length,0,length,depth);
                Stroke(length+offset,0,length+offset,depth);
                Stroke(0,0,-depth*.65,0);
                Stroke(length*.68,-width,length*.68,width);
            }
            if(k==2)
            {
                foreach(double x in new[]{0,length})
                {
                    Stroke(x,0,x,depth);Stroke(x+offset,0,x+offset,depth);
                }
                Stroke(0,depth,length,depth);
                Stroke(length*.1,depth*.75,length*.9,depth*.75);
            }
            for(int j=0;j<i%4;j++)
            {
                double pos=rng.NextDouble()*length;
                Stroke(pos,-750,pos+800,-980);
            }
            for(int mode=0;mode<2;mode++)
            {
                var p=new Plan{InsUnits=4,Review=true};
                p.Edges.AddRange(ink);
                if(mode==1)p.Survey=new(SemanticNet.Detect(p,out bool limited),limited,0);
                var result=new Spatial(p).Run();
                new Assembly3d(result).Run();
                bool Match(Result.Wall w)=>Math.Abs(w.Edge.U.Dot(u))>.9999&&
                    w.Edge.Dist(P(length/2,0))<.05&&w.Edge.Length>length*.65;
                if(result.Walls.Any(w=>Match(w)&&w.Status=="VERIFIED"&&result.StructuralPlanClear.Contains(w.Id)))
                    (mode==0?baseline:joint)[k]++;
                if(mode==1&&result.Walls.Any(w=>Match(w)&&w.SourceKind=="backed_section"&&result.PreviewPlanClear.Contains(w.Id)))
                {
                    preview[k]++;
                    if(k==0&&!exported&&Environment.GetEnvironmentVariable("CAD2VC_EXPORT_SYNTHETIC")=="1")
                    {
                        var doc=new ACadSharp.CadDocument(ACadSharp.ACadVersion.AC1027);
                        doc.Header.InsUnits=ACadSharp.Types.Units.UnitsType.Millimeters;
                        foreach(var e in ink)doc.Entities.Add(new ACadSharp.Entities.Line(
                            new CSMath.XYZ(e.A.X,e.A.Y,0),new CSMath.XYZ(e.B.X,e.B.Y,0)));
                        using var stream=File.Open("benchmarks/out/dual018/junction.dxf",FileMode.CreateNew);
                        ACadSharp.IO.DxfWriter.Write(stream,doc);
                        exported=true;
                    }
                }
            }
        }
        Console.WriteLine($"Independent geometry={string.Join(",",baseline)} joint={string.Join(",",joint)} extra preview={string.Join(",",preview)}");
        if(preview[1]+preview[2]>0)throw new InvalidDataException("false preview");
        if(ContextNet.DeviceRole(new(3,.99,.5),"track")!=null||
           ContextNet.DeviceRole(new(6,.99,.5),"unknown")!="robot"||
           ContextNet.DeviceRole(new(3,.85,.5),"unknown")!=null)throw new InvalidDataException("device guard");
        Console.WriteLine("PASS frame invariance and equipment guards");
    }
}
