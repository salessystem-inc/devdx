using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DevDX.Core;

public static class SourceArchive
{
    const long MaxBytes=2L*1024*1024*1024;
    const int MaxFiles=100000;
    static readonly HashSet<string> Ignore=new(StringComparer.OrdinalIgnoreCase){".git","bin","obj","node_modules",".venv","__pycache__",".vs","dist"};
    static bool Secret(string s)=>s.Equals(".env",StringComparison.OrdinalIgnoreCase)||s.StartsWith(".env.",StringComparison.OrdinalIgnoreCase)||s.Equals("id_rsa",StringComparison.OrdinalIgnoreCase)||s.Equals("id_ed25519",StringComparison.OrdinalIgnoreCase)||s.EndsWith(".pfx",StringComparison.OrdinalIgnoreCase)||s.EndsWith(".pem",StringComparison.OrdinalIgnoreCase)||s.EndsWith(".key",StringComparison.OrdinalIgnoreCase)||s.Equals("credentials.json",StringComparison.OrdinalIgnoreCase);
    static string[] Parts(string path)
    {
        if(path.Length>500 || path.Contains('\\') || path.StartsWith('/') || path.EndsWith('/')) throw new InvalidDataException("Unsafe archive path");
        var a=path.Split('/');
        foreach(var s in a)
        {
            if(s.Length==0||s is "." or ".."||s.Length>200||s.EndsWith('.')||s.EndsWith(' ')||s.Any(c=>c<32||"<>:\"|?*".Contains(c))||Regex.IsMatch(s.Split('.')[0],@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$",RegexOptions.IgnoreCase)) throw new InvalidDataException("Unsafe archive path");
            if(Secret(s)) throw new InvalidDataException("Potential credential file: remove it before import");
        }
        return a;
    }
    static bool Excluded(string[] parts)=>parts.Any(Ignore.Contains);
    static void Plain(string p){if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Links/reparse points are not supported");}
    public static string Hash(string p){using var f=File.OpenRead(p);return Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();}
    public static SortedDictionary<string,string> Manifest(string root)
    {
        var result=new SortedDictionary<string,string>(StringComparer.Ordinal); var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase); long bytes=0;
        Plain(root);
        void Walk(string dir)
        {
            foreach(var p in Directory.EnumerateFileSystemEntries(dir))
            {
                Plain(p); var rel=Path.GetRelativePath(root,p).Replace(Path.DirectorySeparatorChar,'/');
                var parts=Parts(rel); if(Excluded(parts))continue;
                if(!names.Add(rel))throw new InvalidDataException("Case-insensitive path collision");
                if(Directory.Exists(p)){Walk(p);continue;}
                bytes=checked(bytes+new FileInfo(p).Length);if(bytes>MaxBytes||result.Count>=MaxFiles)throw new InvalidDataException("Source size limit exceeded");
                result.Add(rel,Hash(p));
            }
        }
        Walk(root);return result;
    }
    public static void Copy(string src,string dst)
    {
        var manifest=Manifest(src);Directory.CreateDirectory(dst);
        foreach(var rel in manifest.Keys){var from=Path.Combine(src,rel);var to=Path.Combine(dst,rel);Directory.CreateDirectory(Path.GetDirectoryName(to)!);File.Copy(from,to,false);}
        if(!Equal(manifest,Manifest(dst)))throw new InvalidDataException("Source changed during copy");
    }
    public static bool Equal(SortedDictionary<string,string> a,SortedDictionary<string,string> b)=>a.Count==b.Count&&a.SequenceEqual(b);
    public static void Extract(string zip,string dst)
    {
        if(Directory.Exists(dst)&&Directory.EnumerateFileSystemEntries(dst).Any())throw new IOException("Extraction target must be empty");
        Directory.CreateDirectory(dst);Plain(dst);using var z=ZipFile.OpenRead(zip);long bytes=0;var names=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        if(z.Entries.Count>MaxFiles)throw new InvalidDataException("Too many entries");
        foreach(var e in z.Entries)
        {
            var directory=e.FullName.EndsWith('/');var rel=directory?e.FullName[..^1]:e.FullName;
            var parts=Parts(rel);if(((e.ExternalAttributes>>16)&0xF000)==0xA000||(e.ExternalAttributes&0x400)!=0)throw new InvalidDataException("Link entry rejected");
            for(int i=1;i<=parts.Length;i++){var prefix=string.Join('/',parts.Take(i));if(names.TryGetValue(prefix,out var old)&&old!=prefix)throw new InvalidDataException("Case-insensitive path collision");names[prefix]=prefix;}
            if(Excluded(parts))continue;
            var path=Path.Combine(dst,rel); if(directory){Directory.CreateDirectory(path);continue;}
            bytes=checked(bytes+e.Length);if(bytes>MaxBytes)throw new InvalidDataException("Archive expanded size limit exceeded");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);using var input=e.Open();using var output=new FileStream(path,FileMode.CreateNew);
            var buffer=new byte[65536];long n=0;int count;while((count=input.Read(buffer))>0){n+=count;if(n>e.Length)throw new InvalidDataException("Invalid expanded size");output.Write(buffer,0,count);}if(n!=e.Length)throw new InvalidDataException("Truncated archive entry");
        }
        _=Manifest(dst);
    }
    public static string Package(string src,string zip)
    {
        var expected=Manifest(src);using(var z=ZipFile.Open(zip,ZipArchiveMode.Create))
        foreach(var rel in expected.Keys)z.CreateEntryFromFile(Path.Combine(src,rel),rel,CompressionLevel.Optimal);
        var check=zip+".verify";try{Extract(zip,check);if(!Equal(expected,Manifest(check)))throw new InvalidDataException("ZIP manifest mismatch");}finally{if(Directory.Exists(check))Directory.Delete(check,true);}
        File.WriteAllLines(zip+".manifest.sha256",expected.Select(p=>p.Value+"  "+p.Key));
        var sha=Hash(zip);File.WriteAllText(zip+".sha256",sha+"  "+Path.GetFileName(zip)+"\n");return sha;
    }
    public static bool ProtectedUnchanged(SortedDictionary<string,string> original,SortedDictionary<string,string> current)
    {
        static bool Guard(string s)=>s.StartsWith("tests/",StringComparison.OrdinalIgnoreCase)||s.StartsWith(".github/",StringComparison.OrdinalIgnoreCase)||s.Equals("AGENTS.md",StringComparison.OrdinalIgnoreCase)||s.Equals("LICENSE",StringComparison.OrdinalIgnoreCase);
        return original.Where(x=>Guard(x.Key)).All(x=>current.TryGetValue(x.Key,out var h)&&h==x.Value)
            &&current.Keys.Where(x=>x.StartsWith(".github/",StringComparison.OrdinalIgnoreCase)).All(original.ContainsKey);
    }
}
