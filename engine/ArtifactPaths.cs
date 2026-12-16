namespace Cad2Vc;

internal static class ArtifactPaths
{
    public static string Full(string raw)
    {
        if(string.IsNullOrWhiteSpace(raw)) throw new ArgumentException();
        const string reserved="<>:\"|?*";
        if(OperatingSystem.IsWindows())
        {
            var root=Path.GetPathRoot(raw);
            if(Path.IsPathRooted(raw)&&(!Path.IsPathFullyQualified(raw)||root?.Length!=3||root[1]!=':'))
                throw new ArgumentException();
            if(raw[(root?.Length??0)..].Any(c=>reserved.Contains(c)||char.IsControl(c)))
                throw new ArgumentException();
            foreach(string part in raw[(root?.Length??0)..].Split(['\\','/'],StringSplitOptions.RemoveEmptyEntries))
            {
                if(part is "." or "..") continue; // containment is checked after canonicalization
                if(part.EndsWith(' ')||part.EndsWith('.')) throw new ArgumentException();
                string name=part.Split('.')[0].TrimEnd().ToUpperInvariant();
                if(name is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
                    (name.Length==4 && (name.StartsWith("COM")||name.StartsWith("LPT")) &&
                    "123456789¹²³".Contains(name[3]))) throw new ArgumentException();
            }
        }
        return Path.GetFullPath(raw);
    }

    public static string Relative(string parent,string path)
    {
        string rel=Path.GetRelativePath(parent,path);
        if(Path.IsPathRooted(rel)||rel.Split(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar).Contains(".."))
            throw new ArgumentException();
        return rel.Replace('\\','/');
    }

    public static void NoLinks(string path,bool file=false)
    {
        // Inspect each existing ancestor so a junction pointing outside the
        // parent through a currently missing suffix is also rejected.
        string root=Path.GetPathRoot(path)!;
        string cursor=root;
        string[] parts=path[root.Length..].Split([Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        for(int i=0;i<parts.Length;i++)
        {
            cursor=Path.Combine(cursor,parts[i]);
            FileAttributes attributes;
            try { attributes=File.GetAttributes(cursor); }
            catch(FileNotFoundException) { continue; }
            catch(DirectoryNotFoundException) { continue; }
            if((attributes&FileAttributes.ReparsePoint)!=0) throw new IOException();
            bool dir=(attributes&FileAttributes.Directory)!=0;
            if(dir==(file&&i==parts.Length-1)) throw new IOException();
        }
    }
}
