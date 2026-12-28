namespace Cad2Vc;

internal static class AdaptiveChecks
{
    public static void Run()
    {
        var origin=new V(0,0);
        var axis=new Seg(origin,new(4000,0),"axis",120);
        var ink=Enumerable.Range(0,150).Select(i=>new Seg(new(i*25,-100),new(i*25,100),i.ToString())).ToArray();
        if(!SemanticNet.Tile(axis,ink,42).SequenceEqual(SemanticNet.Tile(axis,ink.Reverse().ToArray(),42))||
           SemanticNet.Multi(axis,ink,false).Score<=0)throw new InvalidDataException("crowded");
        var veto=SemanticNet.Decide(axis,0,.92,0,1,new(2,.99,.5),true);
        if(veto.Label!=2||!veto.Adjusted||SemanticNet.Decide(axis,2,.99,0,0,new(0,1,.2),true).Label!=2)
            throw new InvalidDataException("conflict");
        int recovered=0;
        foreach(int kind in new[]{0,1,2,3})
        foreach(int length in new[]{2400,3300,4800,6000})
        {
            var p=new Plan{InsUnits=4,Review=true};
            void Add(int a,int b,int x,int y)=>p.Edges.Add(new(new(a,b),new(x,y),"s"+p.Edges.Count));
            foreach(int x in new[]{0,length})
                foreach(int offset in new[]{-100,100})Add(x+offset,-1800,x+offset,1800);
            Add(0,0,kind==2?length-500:length,0);
            if(kind==1)p.Dashed.Add("s4");
            if(kind==3)Add(length/2,-900,length/2,900);
            var probes=SemanticNet.Propose(p,new Index<Seg>(p.Edges,s=>s.Box));
            if(!probes.Any(t=>t.Axis.Id=="s4"))throw new InvalidDataException("missing independent seed");
            p.Survey=new(SemanticNet.Detect(p,out bool limited),limited,0){Independent=probes};
            var r=new Spatial(p).Run();
            new Assembly3d(r).Run();
            foreach(var w in r.Walls.Where(w=>w.SourceKind=="single_supported"))
            {
                if(kind!=0||w.Status!=Result.Preview||Math.Abs(w.Edge.Length-length+200)>.001)
                    throw new InvalidDataException("invalid single");
                if(r.PreviewPlanClear.Contains(w.Id))
                {
                    recovered++;
                    if(recovered==1&&Environment.GetEnvironmentVariable("CAD2VC_EXPORT_SINGLE")=="1")
                    {
                        var doc=new ACadSharp.CadDocument(ACadSharp.ACadVersion.AC1027);
                        doc.Header.InsUnits=ACadSharp.Types.Units.UnitsType.Millimeters;
                        foreach(var e in p.Edges)doc.Entities.Add(new ACadSharp.Entities.Line(
                            new CSMath.XYZ(e.A.X,e.A.Y,0),new CSMath.XYZ(e.B.X,e.B.Y,0)));
                        using var stream=File.Open("benchmarks/out/dual019/single.dxf",FileMode.CreateNew);
                        ACadSharp.IO.DxfWriter.Write(stream,doc);
                    }
                }
            }
        }
        Console.WriteLine("Independent single previews "+recovered);
        if(recovered==0)throw new InvalidDataException("no single");
    }
}
