using System.Text.RegularExpressions;

namespace Cad2Vc;

internal static class ObjectEvidence
{
    // Public role names only. Never emit the block name, text or drawing path.
    static readonly Regex Terms=new(@"[^A-Z0-9]+",RegexOptions.CultureInvariant);
    static readonly Regex ArmCode=new(@"(?:^|[^A-Z0-9])(?:KR|IRB|MOTOMAN|LR MATE|R-2000|M-)[ -]?\d{2,5}(?!\d)",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    internal static string Role(EquipmentOccurrence o)
    {
        string name=o.Name.ToUpperInvariant();
        string tokens=" "+Terms.Replace(name," ")+" ";
        bool Has(params string[] words)=>words.Any(w=>tokens.Contains(" "+w+" ",StringComparison.Ordinal));
        bool Cn(params string[] words)=>words.Any(w=>name.Contains(w,StringComparison.Ordinal));
        if(Cn("工作范围","旋转范围","安全距离","预留区","停靠区","维修区域")||
           Has("REACH ENVELOPE","CLEARANCE ZONE","WORKING RANGE","SAFETY ZONE"))return "symbol";
        if(Cn("门扇","窗框","防火门","人形","人偶","消防","灭火器","走道","图例","操作人员")||
           Has("MANNEQUIN","MANN","WORKER","DOOR","WINDOW","WALKWAY","FIRE EXTINGUISHER","LEGEND"))return "symbol";
        if(Cn("封盖","盖板","外罩","线槽","出风口","安装板","底座板","气缸板","防护罩")||
           Has("COVER","BASE PLATE","CABLE TRAY","MOUNTING PLATE","SHROUD"))return "component";
        if(Cn("控制柜","电控柜","配电柜")||Has("CONTROL CABINET","CONTROL BOX","ELECTRICAL CABINET"))return "cabinet";
        if(Cn("回转支架","旋转支架")||Has("SWING BRACKET","PIVOT STAND","SCHWENKBOCK"))return "pivot";
        if(Cn("检重","称重")||Has("CHECKWEIGHER","WEIGHT CHECK","WEIGHING STATION"))return "inspection";
        if(Cn("扫码器","读码器")||Has("BARCODE READER","BARCODE SCANNER"))return "scanner";
        if(Cn("移动机器人","无人搬运车")||Has("AGV","AMR"))return "agv";
        if(Cn("托盘输送","托盘转运机")||Has("PALLET CONVEYOR"))return "conveyor";
        if(Cn("导轨","地轨","滑轨")||Has("GUIDE RAIL","LINEAR AXIS","TRACK UNIT"))return "track";
        if(Cn("转盘","转台","回转台")||Has("ROTARY TABLE","TURN TABLE","TURNTABLE"))return "turntable";
        string hint=ReviewModel.Hint(name);
        if(hint=="excluded")return "symbol";
        if(hint=="container")return "carrier";
        if(hint!="")return hint;
        // A model series alone is insufficient for a symbol, reach circle or spare part.
        if(o.Profile.Length>=150&&ArmCode.IsMatch(name)&&!Has("BASE","FLANGE","TOOL","ENVELOPE")&&
            !Cn("底座","工具","范围")&&o.Profile.Count(e=>Math.Min(Math.Abs(e.D.X),Math.Abs(e.D.Y))>.05*e.Length)>=20)
            return "robot";
        return "";
    }

    internal static bool NotStandalone(string role)=>role is "symbol" or "component";
    internal static bool CanLoad(string role,string category)=>role switch
    {
        "symbol" or "component"=>false,
        "track" or "pivot" or "inspection" or "scanner"=>category==role,
        "cabinet"=>category=="accessory",
        "turntable"=>category=="positioner",
        "agv"=>category=="agv",
        _=>true
    };
}

internal sealed partial class Result
{
    internal sealed record Boundary(Seg[] Sides,bool Witness,bool Crossing,bool Veto);
    internal readonly Dictionary<string,Boundary> Boundaries=[];
}

internal static partial class SemanticNet
{
    internal static Assessment BoundaryAdvice(Assessment raw,Result.Boundary face,ILookup<string,Seg> edges)
    {
        // A planar walk contains only the interval between junctions.
        // Its source entity may continue through many unrelated bays.
        var sides=face.Sides;
        int overshoots=0;
        var runs=sides.GroupBy(s=>s.Id).ToArray();
        foreach(var run in runs)
        {
            var list=edges[run.Key].Take(2).ToArray();
            if(list.Length!=1)continue;
            var e=list[0];
            if(e.Length<1||run.Any(s=>e.Dist(s.A)>.1||e.Dist(s.B)>.1))continue;
            var endpoints=run.SelectMany(s=>new[]{(s.A-e.A).Dot(e.U),(s.B-e.A).Dot(e.U)}).ToArray();
            double extent=endpoints.Max()-endpoints.Min();
            if(e.Length>3*extent&&e.Length-extent>2_000)overshoots++;
        }
        if(face.Veto)return raw with {role="non_target",why="passage"};
        if(!face.Witness&&overshoots>=2&&overshoots*3>=runs.Length)
            return raw with {role="non_target",why="through_lines"};
        if(face.Witness&&!face.Crossing&&raw.label==1&&raw.score>=.75)
            return raw with {role="fence",why="supports"};
        if(raw.label==2&&raw.score>=.75)return raw;
        return raw with {role="hold",why=face.Crossing?"crossing":face.Witness?"conflict":"no_mount"};
    }
}
