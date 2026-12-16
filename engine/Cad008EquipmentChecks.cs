namespace Cad2Vc;

internal static class Cad008EquipmentChecks
{
    public static int Run()
    {
        int count=0;
        void Check(bool ok,string label)
        {
            if(!ok) throw new InvalidDataException(label);
            Console.WriteLine($"PASS cad008 equipment {label}");
            count++;
        }

        static Seg S(double x,double y,double a,double b)=>new(new(x,y),new(a,b),"fixture");
        Seg[] outline=[S(-1000,-300,1000,-300),S(1000,-300,1000,300),S(1000,300,-1000,300),S(-1000,300,-1000,-300)];
        double[] marks=[64,127,198,242];
        Seg[] sym=[..outline,..marks.SelectMany(m=>new[]{S(-930,m,-120,m),S(-930,-m,-120,-m)})];
        Seg[] asym=[..outline,..marks.Select(m=>S(-930,-m,-120,-m)),S(-850,-266,-283,-152)];
        Seg Flip(Seg s)=>new(new(s.A.X,-s.A.Y),new(s.B.X,-s.B.Y),s.Id);

        static TopviewRow Catalog(string key,Seg[] shape,string category="conveyors",V mid=default,double bottom=0)
        {
            using var output=new MemoryStream();
            using(var zip=new System.IO.Compression.ZLibStream(output,System.IO.Compression.CompressionLevel.Fastest,true))
            using(var sink=new BinaryWriter(zip))
            foreach(var edge in shape)
            {
                foreach(double v in new[]{edge.A.X,edge.A.Y,edge.B.X,edge.B.Y})
                    sink.Write((short)Math.Round(v*30));
                sink.Write((short)0);
            }
            return new(key,category,new(2000,600),mid,bottom,720,output.ToArray());
        }
        V u=V.Polar(37*Math.PI/180);
        EquipmentOccurrence Instance(Seg[] basis,double x,double y,int signX=1,int signY=1,string name="TEST_CONVEYOR")
        {
            V origin=new(x,y), h=u*signX, v=u.Left*signY;
            V World(V p)=>origin+h*p.X+v*p.Y;
            return EquipmentOccurrence.Create($"eq:{x}:{y}",1,name,origin,h,v,
                basis.Select(s=>new Seg(World(s.A),World(s.B),s.Id)).ToList(),[],false)
                ??throw new InvalidDataException("missing synthetic device occurrence");
        }
        Result Assess(TopviewRow[] rows,EquipmentOccurrence[] shapes,
            EquipmentRecognition.VerifiedMirrorEvidence? evidence=null,SolidRegion? obstacle=null)
        {
            var plan=new Plan();
            plan.DeviceOccurrences.AddRange(shapes);
            if(obstacle!=null) plan.Obstructions.Add(obstacle);
            var r=new Result(plan);
            EquipmentRecognition.Recognize(r,new(rows.ToList(),"INDEXED"),true,evidence);
            return r;
        }
        static bool Reason(Result r,string key)=>r.Issues.Any(i=>i.Detail=="EQUIPMENT_UNRESOLVED:"+key);
        static bool Yaw(double angle,double expected)=>Math.Abs((angle-expected+540)%360-180)<.000001;
        bool MirrorGeometry(EquipmentOccurrence o,Seg[] original,int signX,int signY)
        {
            V x=V.Polar(o.Angle*Math.PI/180),y=x.Left;
            V worldX=u*signX,worldY=u.Left*signY;
            var upright=o.UprightProfile();
            return upright.Length==original.Length && upright.Zip(original,(after,before)=>
                (x*after.A.X+y*after.A.Y-worldX*before.A.X-worldY*before.A.Y).Length<.000001 &&
                (x*after.B.X+y*after.B.Y-worldX*before.B.X-worldY*before.B.Y).Length<.000001).All(v=>v);
        }

        var sx=Instance(asym,100000,110000,-1,1);
        var sy=Instance(asym,105000,110000,1,-1);
        var both=Instance(asym,110000,110000,-1,-1);
        Check(sx.Mirrored&&sy.Mirrored&&!both.Mirrored&&sx.Exact&&sy.Exact&&both.Exact&&
            MirrorGeometry(sx,asym,-1,1)&&MirrorGeometry(sy,asym,1,-1)&&MirrorGeometry(both,asym,-1,-1),
            "negative X/Y and double reflection preserve world geometry in proper axes");

        var symmetric=Catalog("FIXTURE-SYMMETRIC",sym);
        var ordinary=Instance(sym,20000,40000);
        var mirrorY=Instance(sym,24000,40000,1,-1);
        var mirrorX=Instance(sym,28000,40000,-1,1);
        var r=Assess([symmetric],[ordinary,mirrorY,mirrorX]);
        Check(r.Equipment.Count==1&&r.Equipment[0].SourceId==ordinary.Path&&
            Reason(r,"MIRROR_SYMMETRY_3D_UNPROVEN"),
            "same catalog and symmetric top view do not certify the hidden third dimension");

        int approvals=0;
        bool Symmetry(TopviewRow a,int aq,TopviewRow b,int bq)
        {
            approvals++;
            return ReferenceEquals(a,symmetric)&&ReferenceEquals(b,symmetric)&&aq==0&&bq==0;
        }
        r=Assess([symmetric],[ordinary,mirrorY,mirrorX],Symmetry);
        Check(approvals==2&&r.Equipment.Count==3&&r.Equipment.All(e=>!e.Mirrored&&e.Catalog==symmetric.Key&&
            e.Score>=.95&&e.Margin>=.10)&&Yaw(r.Equipment.Single(e=>e.SourceId==mirrorX.Path).Yaw,217)&&
            Yaw(r.Equipment.Single(e=>e.SourceId==mirrorY.Path).Yaw,37)&&
            r.Equipment.Single(e=>e.SourceId==mirrorX.Path).Center.Distance(mirrorX.Center)<.000001,
            "independent symmetry certificate permits a right-handed physical pose and exact center");

        var original=Catalog("FIXTURE-LEFT",asym);
        var counterpart=Catalog("FIXTURE-RIGHT",asym.Select(Flip).ToArray(),mid:new(80,-20),bottom:120);
        var left=Instance(asym,60000,30000);
        var right=Instance(asym,65000,30000,1,-1);
        r=Assess([original],[left,right]);
        Check(r.Equipment.Count==1&&r.Equipment[0].Catalog==original.Key&&Reason(r,"MIRROR_PHYSICAL_SHAPE_OR_SIZE"),
            "one nonsymmetric native product cannot be placed as its opposite hand");

        r=Assess([original,counterpart],[left,right]);
        Check(r.Equipment.Count==1&&r.Equipment[0].SourceId==left.Path&&Reason(r,"MIRROR_COUNTERPART_3D_UNPROVEN"),
            "two exact planar catalog matches are still not a physical left/right certificate");

        bool Twin(TopviewRow a,int aq,TopviewRow b,int bq)=>
            ReferenceEquals(a,original)&&ReferenceEquals(b,counterpart)&&aq==0&&bq==0;
        r=Assess([original,counterpart],[left,right],Twin);
        var body=r.Equipment.SingleOrDefault(e=>e.SourceId==right.Path);
        Check(r.Equipment.Count==2&&body is {Mirrored:false,Reason:"VERIFIED_PHYSICAL_REFLECTION"}&&
            body.Catalog==counterpart.Key&&body.OriginToCenterMm is [var dx,var dy,var dz]&&
            Math.Abs(dx-80)<.000001&&Math.Abs(dy+20)<.000001&&dz==120&&Yaw(body.Yaw,37)&&
            r.Equipment.Select(e=>e.GroupId).Distinct().Count()==2,
            "certified alternate manufacturer asset keeps own anchor with upright yaw and separate family");

        var blocked=Instance(asym,70000,30000,1,-1);
        r=Assess([original,counterpart],[left,right,blocked],Twin,new SolidRegion("held",
            Hull.Corners(new(blocked.Center-new V(20,20),blocked.Center+new V(20,20)))));
        Check(r.Equipment.Count==2&&r.Equipment.All(e=>e.SourceId!=blocked.Path)&&
            Reason(r,"UNRESOLVED_OBSTRUCTION"),"one certified mirror obstruction stays local to its occurrence");

        var vehicle=Catalog("MOBILE-FIXTURE",sym,"mobile robots");
        r=Assess([vehicle],[Instance(sym,160000,200000,name:"CRATE_AGV"),
            Instance(sym,165000,200000,1,-1,"CRATE_AGV")],(_,_,_,_)=>true);
        Check(r.Equipment.Count==0&&Reason(r,"MIRROR_PHYSICAL_SEMANTIC_CONFLICT"),
            "independent certificate cannot override crate or transport semantics");

        Seg[] centered=[..outline,..marks.SelectMany(m=>new[]{S(-930,m,930,m),S(-930,-m,930,-m)})];
        var tied=Catalog("FIXTURE-POSE-TIE",centered);
        bool called=false;
        r=Assess([tied],[Instance(centered,180000,210000),Instance(centered,185000,210000,1,-1)],
            (_,_,_,_)=>{called=true;return true;});
        Check(r.Equipment.Count==0&&!called&&Reason(r,"MIRROR_PHYSICAL_POSE_OR_CATALOG_TIE"),
            "orientation tie is never rescued by a certificate; catalog margin is unchanged");
        return count;
    }
}
