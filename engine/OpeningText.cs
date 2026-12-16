using System.Globalization;
using System.Text.RegularExpressions;

namespace Cad2Vc;

internal static class OpeningText
{
    // Exact role signatures, not prose containing a keyword. Phonetic and
    // vendor block-name guessing cannot authorize placement.
    static readonly (string Kind,string Pattern)[] Types=[
        ("rolling_door",@"卷帘门|ROLLING DOOR|ROLLER SHUTTER"),
        ("sliding_door",@"推拉门|移门|SLIDING DOOR"),
        ("open_passage",@"常开口|敞开通道|OPEN PASSAGE"),
        ("window",@"窗|窗户|WINDOW"),
        ("light_curtain",@"光幕|LIGHT CURTAIN"),
        ("conveyor_pass_through",@"输送穿墙口|输送线穿墙口|输送口|CONVEYOR PASS(?: THROUGH|-THROUGH)")
    ];
    public static (string? Kind,double Sill,double? Height) Read(string raw)
    {
        // MTEXT layer processing leaves common separators untouched; consume
        // only complete signatures with optional numeric dimensions in mm.
        string text=raw.Trim().Replace(@"\P"," ").Replace("{","").Replace("}","");
        foreach(var (kind,roles) in Types)
        {
            var m=Regex.Match(text,@"^(?:"+roles+@")(?:\s+(?:SILL|窗台)\s*[:=]\s*(?<s>[0-9]{2,4})(?:\s*MM)?)?(?:\s+(?:H|高)\s*[:=]\s*(?<h>[0-9]{3,4})(?:\s*MM)?)?$");
            if(!m.Success) continue;
            double sill=m.Groups["s"].Success?double.Parse(m.Groups["s"].Value,CultureInfo.InvariantCulture):0;
            double? h=m.Groups["h"].Success?double.Parse(m.Groups["h"].Value,CultureInfo.InvariantCulture):null;
            if((kind!="window"&&sill!=0)||sill>3200||h is <300 or >9000) return default;
            return (kind,sill,h);
        }
        return default;
    }
}
