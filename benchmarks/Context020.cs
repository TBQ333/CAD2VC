namespace Cad2Vc;

// Unit tests only. No external drawing or trained example is read here.
internal static class ObjectChecks
{
    public static void Run()
    {
        static void Check(bool ok){if(!ok)throw new InvalidDataException("Object evidence check");}
        static EquipmentOccurrence Sample(string name)=>new("",1,name,default,new(1500,800),0,false,[],true);
        foreach(string label in new[]{"industrial door","人物 human","robot cover","window frame","风口"})
            Check(ObjectEvidence.NotStandalone(ObjectEvidence.Role(Sample(label))));
        foreach(var (label,expected) in new[]{("Turn table","turntable"),("移动机器人","agv"),
            ("Control cabinet","cabinet"),("robot track","track"),("称重台","inspection"),
            ("物料车","cart"),("PRINTER",""),("BRACKET",""),("mechanical housing","")})
            Check(ObjectEvidence.Role(Sample(label))==expected);
        Check(!ObjectEvidence.CanLoad("track","robot")&&!ObjectEvidence.CanLoad("component","robot"));
        Check(!ObjectEvidence.CanLoad("turntable","robot")&&ObjectEvidence.CanLoad("turntable","positioner"));
        foreach(double angle in new[]{0,.8,2.1})
        {
            var u=V.Polar(angle);
            V P(double x,double y)=>new V(-4500,3532)+u*x+u.Left*y;
            Seg S(double x,double y,double z,string id)=>new(P(x,y),P(z,y),id);
            var left=S(-3000,0,5500,"left");var right=S(5600,60,-5000,"right");
            var cut=Spatial.CommonSkin(S(0,0,5400,"left"),left,S(5200,60,50,"right"),u.Left*30,60);
            Check(cut!=null&&cut.Value.A.Distance(P(50,30))<.001&&cut.Value.B.Distance(P(5200,30))<.001);
            Check(Spatial.CommonSkin(S(0,0,5400,"left"),left,S(-4000,60,-50,"right"),u.Left*30,60)==null);
            var map=new[]{left,right}.ToLookup(s=>s.Id);
            var raw=new SemanticNet.Assessment("test",1,.98,"source");
            var boundary=new Result.Boundary([S(0,0,900,"left"),S(900,60,0,"right")],false,true,false);
            Check(SemanticNet.BoundaryAdvice(raw,boundary,map).why=="through_lines");
            Check(SemanticNet.BoundaryAdvice(raw,boundary with {Witness=true},map).role=="hold");
            Check(SemanticNet.BoundaryAdvice(raw,boundary with {Witness=true,Crossing=false},map).role=="fence");
            Check(SemanticNet.BoundaryAdvice(raw,boundary with {Sides=[left,right]},map).role=="hold");
        }
        Console.WriteLine("PASS object evidence, fence spans and protected gaps");
    }
}
