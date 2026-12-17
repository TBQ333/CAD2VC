using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Cad2Vc;

// The official cache stores local millimetres as signed-16 offsets in
// a 60,000-unit square centered on the physical footprint, not the INSERT.
internal sealed record TopviewRow(string Key,string Category,V Size,V Mid,double Bottom,
    double Height,byte[] Edges,string Display="")
{
    public Seg[] Profile()
    {
        using var stream=new ZLibStream(new MemoryStream(Edges),CompressionMode.Decompress);
        double q=Math.Max(Size.X,Size.Y)/60000;
        List<Seg> lines=[];
        Span<byte> b=stackalloc byte[10];
        while(true)
        {
            int first=stream.ReadByte();
            if(first<0) break;
            b[0]=(byte)first;
            stream.ReadExactly(b[1..]);
            double X(ReadOnlySpan<byte> pair)=>BinaryPrimitives.ReadInt16LittleEndian(pair)*q;
            V a=new(X(b),X(b[2..])), c=new(X(b[4..]),X(b[6..]));
            // L2 quantizes into a square. Fitted HLR lines can project
            // slightly past the short side; never silently clamp those.
            double limit=Math.Max(Size.X,Size.Y)*.5+1e-7;
            if(lines.Count>=4096 || Math.Max(Math.Abs(a.X),Math.Abs(c.X))>limit ||
               Math.Max(Math.Abs(a.Y),Math.Abs(c.Y))>limit) throw new InvalidDataException();
            if(a.Distance(c)>.01) lines.Add(new(a,c,""));
        }
        return lines.ToArray();
    }
}

internal sealed record TopviewCatalog(List<TopviewRow> Rows,string State)
{
    // No third-party provider. Limit the loader to the Windows system DLL.
    const string Lib="winsqlite3.dll";
    const CallingConvention C=CallingConvention.Cdecl;
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Lib,CallingConvention=C)]
    static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)]string file,out nint db,int flags,nint vfs);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Lib,CallingConvention=C)]
    static extern int sqlite3_close(nint db);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Lib,CallingConvention=C)]
    static extern int sqlite3_db_readonly(nint db,[MarshalAs(UnmanagedType.LPUTF8Str)]string schema);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Lib,CallingConvention=C)]
    static extern int sqlite3_prepare_v2(nint db,[MarshalAs(UnmanagedType.LPUTF8Str)]string sql,int len,out nint statement,nint tail);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Lib,CallingConvention=C)]
    static extern int sqlite3_finalize(nint statement);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Lib,CallingConvention=C)]
    static extern int sqlite3_step(nint statement);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Lib,CallingConvention=C)]
    static extern int sqlite3_column_type(nint stmt,int i);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Lib,CallingConvention=C)]
    static extern double sqlite3_column_double(nint stmt,int i);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Lib,CallingConvention=C)]
    static extern nint sqlite3_column_text(nint stmt,int i);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Lib,CallingConvention=C)]
    static extern nint sqlite3_column_blob(nint stmt,int i);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Lib,CallingConvention=C)]
    static extern int sqlite3_column_bytes(nint stmt,int i);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Lib,CallingConvention=C)]
    static extern int sqlite3_limit(nint db,int id,int max);

    public static TopviewCatalog Read(string? path)
    {
        if(string.IsNullOrWhiteSpace(path)) return new([],"NO_DATABASE");
        try
        {
            if(!OperatingSystem.IsWindows()) return new([],"NO_PROVIDER");
            var full=Path.GetFullPath(path);
            if(full.StartsWith(@"\\",StringComparison.Ordinal) || full.AsSpan(2).Contains(':') ||
                !File.Exists(full)) return new([],"MISSING_DATABASE");
            ArtifactPaths.NoLinks(full,file:true);
            // Hold the immutable image open until SQLite finalizes. Reject
            // live snapshots instead of creating -wal / -shm or recovering.
            using var pin=new FileStream(full,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(pin.Length is <100 or >268435456 ||
                new[]{"-wal","-shm","-journal"}.Any(s=>File.Exists(full+s))) return new([],"UNSEALED_DATABASE");
            nint db=0;
            try
            {
                string uri=new Uri(full).AbsoluteUri+"?mode=ro&immutable=1";
                if(sqlite3_open_v2(uri,out db,1|0x40,0)!=0 || sqlite3_db_readonly(db,"main")!=1)
                    throw new InvalidDataException();
                sqlite3_limit(db,0,2_000_000);
                return Load(db);
            }
            finally { if(db!=0) sqlite3_close(db); }
        }
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or FormatException or NotSupportedException or DllNotFoundException or
            EntryPointNotFoundException or BadImageFormatException or System.Security.SecurityException)
        { return new([],"UNAVAILABLE_DATABASE"); }
    }

    static TopviewCatalog Load(nint db)
    {
        void Query(string sql,Action<nint> row)
        {
            if(sqlite3_prepare_v2(db,sql,-1,out nint s,0)!=0) throw new InvalidDataException();
            try
            {
                int rc;
                while((rc=sqlite3_step(s))==100) row(s);
                if(rc!=101) throw new InvalidDataException();
            }
            finally {sqlite3_finalize(s);}
        }
        Query("PRAGMA query_only=ON",_=>{});
        Query("PRAGMA trusted_schema=OFF",_=>{});
        Query("PRAGMA temp_store=MEMORY",_=>{});
        int tables=0;
        Query("SELECT name FROM sqlite_master WHERE type='table' AND name IN ('l1_index','l2_vectors') AND sql NOT LIKE 'CREATE VIRTUAL%'",_=>tables++);
        if(tables!=2) throw new InvalidDataException();
        List<TopviewRow> result=[];
        long bytes=0;
        bool named=false;
        Query("SELECT count(*) FROM pragma_table_info('l1_index') WHERE name='name'",s=>
            named=sqlite3_column_double(s,0)==1);
        string title=named?"a.name":"NULL";
        Query($"""
            SELECT a.vcid,a.catalog_type,a.bbox_x0,a.bbox_y0,a.bbox_x1,a.bbox_y1,
                   a.size_x,a.size_y,a.z_min,a.z_max,b.edges_blob,{title}
              FROM l1_index AS a LEFT JOIN l2_vectors AS b
              USING (vcid,revision,detailed_revision)
            """,s=>
        {
            string Str(int i)
            {
                if(sqlite3_column_type(s,i)!=3 || sqlite3_column_bytes(s,i) is <1 or >256)
                    throw new InvalidDataException();
                return Marshal.PtrToStringUTF8(sqlite3_column_text(s,i),sqlite3_column_bytes(s,i));
            }
            double Num(int i)
            {
                if(sqlite3_column_type(s,i) is not (1 or 2)) throw new InvalidDataException();
                double n=sqlite3_column_double(s,i);
                return Math.Abs(n)<=1e8?n:throw new InvalidDataException();
            }
            if(result.Count>=20000) throw new InvalidDataException();
            string key=Str(0), type=Str(1);
            if(!Regex.IsMatch(key,@"\A[A-Za-z0-9_-][A-Za-z0-9.{}_-]{0,127}\z")) throw new InvalidDataException();
            V lo=new(Num(2),Num(3)), hi=new(Num(4),Num(5)), size=new(Num(6),Num(7));
            if((hi-lo-size).Length>.2) throw new InvalidDataException();
            double bottom=Num(8),height=Num(9)-bottom;
            int len=sqlite3_column_bytes(s,10);
            if(sqlite3_column_type(s,10)!=4 || len is <1 or >100000 || (bytes+=len)>100_000_000)
                throw new InvalidDataException();
            byte[] blob=new byte[len];
            Marshal.Copy(sqlite3_column_blob(s,10),blob,0,len);
            string name=sqlite3_column_type(s,11)==3&&sqlite3_column_bytes(s,11) is >0 and <=256?Str(11):"";
            if(name.Length>100||name.Any(char.IsControl))name="";
            result.Add(new(key,type,size,(lo+hi)*.5,bottom,height,blob,name));
        });
        return new(result,result.Count==0?"EMPTY_DATABASE":"INDEXED");
    }
}
