using System.Diagnostics;

namespace Cad2Vc;

// Same signed-off distribution, separate process. The worker has no file
// arguments, drawing names, structural decisions or placement authority.
internal static partial class SemanticNet
{
    const int EdgeLimit=250000, SectionLimit=150000;
    static void WritePoint(BinaryWriter w,V p){w.Write(p.X);w.Write(p.Y);}
    static V ReadPoint(BinaryReader r)
    {
        var p=new V(r.ReadDouble(),r.ReadDouble());
        if(!p.Valid)throw new InvalidDataException();
        return p;
    }

    internal static int Worker()
    {
        using var input=new BinaryReader(Console.OpenStandardInput());
        using var output=new BinaryWriter(Console.OpenStandardOutput());
        int n=input.ReadInt32(),m=input.ReadInt32();
        if(n is <0 or >EdgeLimit||m is <0 or >SectionLimit)return 2;
        var plan=new Plan();
        for(int i=0;i<n;i++)
        {
            string id=i.ToString();
            plan.Edges.Add(new(ReadPoint(input),ReadPoint(input),id));
            if(input.ReadBoolean())plan.Dashed.Add(id);
        }
        for(int i=0;i<m;i++)
            plan.Sections.Add(new(ReadPoint(input),input.ReadDouble(),input.ReadDouble(),0,"",""));
        var votes=Detect(plan,out bool limited);
        output.Write(limited);
        output.Write(votes.Count);
        foreach(var v in votes)
        {
            WritePoint(output,v.Axis.A);WritePoint(output,v.Axis.B);
            output.Write(v.Axis.Width);output.Write(v.Label);output.Write(v.Score);
            output.Write(v.Supports);output.Write(v.Bars);
            output.Write(v.Context.Label);output.Write(v.Context.Score);
            output.Write(v.Context.Gate);output.Write(v.Adjusted);
            output.Write(v.Prior);output.Write(v.Initial);output.Write(v.Dense);
        }
        return 0;
    }

    static List<Vote> Infer(Plan plan,out bool limited)
    {
        if(plan.Edges.Count>EdgeLimit||plan.Sections.Count>SectionLimit)throw new InvalidDataException();
        var start=new ProcessStartInfo(Environment.ProcessPath!){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true};
        if(Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Path.GetFullPath(Environment.GetCommandLineArgs()[0]));
        start.ArgumentList.Add("semantic-worker");
        using var child=Process.Start(start)??throw new IOException();
        try
        {
            var send=Task.Run(()=>{
                using var w=new BinaryWriter(child.StandardInput.BaseStream);
                w.Write(plan.Edges.Count);w.Write(plan.Sections.Count);
                foreach(var e in plan.Edges)
                {
                    WritePoint(w,e.A);WritePoint(w,e.B);w.Write(plan.Dashed.Contains(e.Id));
                }
                foreach(var s in plan.Sections)
                {
                    WritePoint(w,s.Center);w.Write(s.Width);w.Write(s.Depth);
                }
            });
            var receive=Task.Run(()=>{
                using var r=new BinaryReader(child.StandardOutput.BaseStream);
                bool truncated=r.ReadBoolean();
                int count=r.ReadInt32();
                if(count is <0 or >30000)throw new InvalidDataException();
                var list=new List<Vote>(count);
                for(int i=0;i<count;i++)
                {
                    var s=new Seg(ReadPoint(r),ReadPoint(r),"ai",r.ReadDouble());
                    var v=new Vote(s,r.ReadInt32(),r.ReadDouble(),r.ReadInt32(),r.ReadInt32(),
                        new(r.ReadInt32(),r.ReadDouble(),r.ReadDouble()),r.ReadBoolean(),
                        r.ReadInt32(),r.ReadDouble(),r.ReadBoolean());
                    if(v.Prior is <0 or >2||!(v.Initial>=0&&v.Initial<=1))throw new InvalidDataException();
                    if(v.Context.Label is <0 or >=8||!(v.Context.Score>=0&&v.Context.Score<=1&&
                       v.Context.Gate>=0&&v.Context.Gate<=1))throw new InvalidDataException();
                    if(v.Label is <0 or >2||!(v.Score>=0&&v.Score<=1)||!(s.Width>0&&s.Length>0))
                        throw new InvalidDataException();
                    list.Add(v);
                }
                return (list,truncated);
            });
            if(!child.WaitForExit(12000))throw new TimeoutException();
            Task.WaitAll(send,receive);
            if(child.ExitCode!=0)throw new IOException();
            limited=receive.Result.truncated;
            return receive.Result.list;
        }
        finally {if(!child.HasExited)child.Kill();}
    }
}
