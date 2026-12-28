using System.IO.Compression;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace DevDX.Core;

public static class SourceArchive
{
    const long MaxBytes = 2L * 1024 * 1024 * 1024;
    const int MaxEntries = 100000;
    // bin, obj and dist can contain source files, e.g. bin/console. Import a clean tree.
    static readonly HashSet<string> Ignore = new(StringComparer.OrdinalIgnoreCase)
        { ".git", "node_modules", ".venv", "__pycache__", ".vs" };
    static readonly HashSet<string> Templates = new(StringComparer.OrdinalIgnoreCase)
        { ".env.example", ".env.sample", ".env.template" };
    static readonly uint[] CrcTable = CreateCrcTable();
    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    static extern int OpenNonBlocking([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    // Opening an attacker-created FIFO through File.OpenRead can block before a cancellation
    // token can be observed. Unix nonblocking/no-follow opens reject that file before reading.
    // The constants below are the public open(2) flags; no native stat struct layout is used.
    internal static FileStream OpenSourceRead(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        Plain(path);
        FileStream input;
        if (OperatingSystem.IsWindows()) input = File.OpenRead(path);
        else
        {
            var flags = OperatingSystem.IsLinux() ? 0x800 | 0x20000 | 0x80000 // NONBLOCK | NOFOLLOW | CLOEXEC
                : OperatingSystem.IsMacOS() ? 0x4 | 0x100 | 0x1000000
                : throw new PlatformNotSupportedException("Source reads require Windows, Linux or macOS");
            int descriptor;
            while ((descriptor = OpenNonBlocking(path, flags)) < 0)
            {
                var error = Marshal.GetLastPInvokeError();
                token.ThrowIfCancellationRequested();
                if (error == 4) continue; // EINTR
                throw new IOException("Cannot open source file", new Win32Exception(error));
            }
            var handle = new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
            try { input = new FileStream(handle, FileAccess.Read); }
            catch { handle.Dispose(); throw; }
        }
        try
        {
            token.ThrowIfCancellationRequested();
            if (!input.CanSeek || (File.GetAttributes(path) & FileAttributes.Directory) != 0)
                throw new InvalidDataException("Only seekable source files are supported");
            return input;
        }
        catch { input.Dispose(); throw; }
    }
    static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            var value = i;
            for (int bit = 0; bit < 8; bit++) value = (value >> 1) ^ ((value & 1) == 0 ? 0u : 0xEDB88320u);
            table[i] = value;
        }
        return table;
    }

    static bool Secret(string s) => !Templates.Contains(s) &&
        (s.Equals(".env", StringComparison.OrdinalIgnoreCase) || s.StartsWith(".env.", StringComparison.OrdinalIgnoreCase) ||
         s.Equals("id_rsa", StringComparison.OrdinalIgnoreCase) || s.Equals("id_ed25519", StringComparison.OrdinalIgnoreCase) ||
         s.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase) || s.EndsWith(".pem", StringComparison.OrdinalIgnoreCase) ||
         s.EndsWith(".key", StringComparison.OrdinalIgnoreCase) || s.Equals("credentials.json", StringComparison.OrdinalIgnoreCase));

    static string[] Parts(string path)
    {
        if (path.Length > 500 || path.Contains('\\') || path.StartsWith('/') || path.EndsWith('/'))
            throw new InvalidDataException("Unsafe archive path");
        var parts = path.Split('/');
        foreach (var part in parts)
            if (part.Length == 0 || part is "." or ".." || part.Length > 200 || part.EndsWith('.') || part.EndsWith(' ') ||
                part.Any(c => c < 32 || "<>:\"|?*".Contains(c)) ||
                Regex.IsMatch(part.Split('.')[0], @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$", RegexOptions.IgnoreCase))
                throw new InvalidDataException("Unsafe archive path");
        return parts;
    }

    static bool Excluded(string[] parts) => parts.Any(Ignore.Contains);
    static bool ProjectFile(string path) => Path.GetExtension(path).ToLowerInvariant() is ".csproj" or ".fsproj" or ".vbproj";
    static Dictionary<string, HashSet<string>> DotNetBuildRoots(IEnumerable<string> files)
    {
        var names = files.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var roots = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names.Where(ProjectFile))
        {
            var slash = name.LastIndexOf('/');
            var prefix = slash < 0 ? "" : name[..(slash + 1)];
            if (!names.Contains(prefix + "obj/project.assets.json") || !names.Contains(prefix + "obj/project.nuget.cache")) continue;
            if (!roots.TryGetValue(prefix, out var projects)) roots[prefix] = projects = new(StringComparer.OrdinalIgnoreCase);
            projects.Add(name[(slash + 1)..]);
        }
        return roots;
    }
    static bool DotNetOutput(string relative, Dictionary<string, HashSet<string>> roots)
    {
        foreach (var root in roots)
        {
            if (!relative.StartsWith(root.Key, StringComparison.OrdinalIgnoreCase)) continue;
            var path = relative[root.Key.Length..];
            if (new[] { "bin/Debug", "bin/Release", "obj/Debug", "obj/Release" }.Any(prefix =>
                path.Equals(prefix, StringComparison.OrdinalIgnoreCase) || path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))) return true;
            if (path.Equals("obj/project.assets.json", StringComparison.OrdinalIgnoreCase) ||
                path.Equals("obj/project.nuget.cache", StringComparison.OrdinalIgnoreCase)) return true;
            foreach (var project in root.Value)
                if (new[] { ".nuget.g.props", ".nuget.g.targets", ".nuget.dgspec.json" }.Any(suffix =>
                    path.Equals("obj/" + project + suffix, StringComparison.OrdinalIgnoreCase))) return true;
        }
        return false;
    }
    static void CheckSecrets(string[] parts)
    {
        if (parts.Any(Secret)) throw new InvalidDataException("Potential credential file: remove it before import");
    }
    static void Plain(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Links/reparse points are not supported");
    }
    static bool Within(string child, string parent)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return child.Equals(parent, comparison) || child.StartsWith(Path.TrimEndingDirectorySeparator(parent) + Path.DirectorySeparatorChar, comparison);
    }

    public static string Hash(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var input = OpenSourceRead(path, token);
        var expectedLength = input.Length;
        // ZIP local/central headers repeat up to 100,000 paths. The 500-character
        // path limit can use multiple UTF-8 bytes per character, so allow 512 MiB
        // for header/path metadata in addition to the unchanged 2 GiB payload cap.
        if (expectedLength > MaxBytes + 512L * 1024 * 1024) throw new InvalidDataException("Source file size limit exceeded");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        long length = 0;
        int count;
        while ((count = input.Read(buffer)) > 0)
        {
            token.ThrowIfCancellationRequested();
            length = checked(length + count);
            if (length > expectedLength) throw new InvalidDataException("Source size changed during hashing");
            hash.AppendData(buffer, 0, count);
        }
        if (length != expectedLength) throw new InvalidDataException("Source size changed during hashing");
        token.ThrowIfCancellationRequested();
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    public static SortedDictionary<string, string> Manifest(string root, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long bytes = 0;
        int entries = 0;
        var buildRoots = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        Plain(root);
        void Walk(string directory)
        {
            token.ThrowIfCancellationRequested();
            var local = Directory.EnumerateFiles(directory).Where(ProjectFile)
                .Select(path => Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/')).ToList();
            if (local.Count != 0)
            {
                var obj = Path.Combine(directory, "obj");
                foreach (var marker in new[] { "project.assets.json", "project.nuget.cache" })
                    if (File.Exists(Path.Combine(obj, marker)))
                        local.Add(Path.GetRelativePath(root, Path.Combine(obj, marker)).Replace(Path.DirectorySeparatorChar, '/'));
                foreach (var entry in DotNetBuildRoots(local)) buildRoots[entry.Key] = entry.Value;
            }
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                token.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
                var parts = Parts(relative);
                if (Excluded(parts) || DotNetOutput(relative, buildRoots)) continue;
                CheckSecrets(parts);
                Plain(path);
                if (++entries > MaxEntries) throw new InvalidDataException("Source entry limit exceeded");
                if (!names.Add(relative)) throw new InvalidDataException("Case-insensitive path collision");
                if (Directory.Exists(path)) { Walk(path); continue; }
                bytes = checked(bytes + new FileInfo(path).Length);
                if (bytes > MaxBytes) throw new InvalidDataException("Source size limit exceeded");
                result.Add(relative, Hash(path, token));
            }
        }
        Walk(root);
        return result;
    }

    static void CopyBytes(Stream input, Stream output, CancellationToken token, long? expectedLength = null, uint? expectedCrc = null)
    {
        var buffer = new byte[65536];
        long length = 0;
        uint crc = uint.MaxValue;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var count = input.Read(buffer);
            if (count == 0) break;
            length = checked(length + count);
            if (length > MaxBytes || (expectedLength is long expected && length > expected))
                throw new InvalidDataException("Invalid expanded size");
            if (expectedCrc.HasValue)
                for (int i = 0; i < count; i++) crc = (crc >> 8) ^ CrcTable[(crc ^ buffer[i]) & 0xFF];
            output.Write(buffer, 0, count);
        }
        if (expectedLength is long total && length != total) throw new InvalidDataException("Truncated archive entry");
        if (expectedCrc is uint checksum && (crc ^ uint.MaxValue) != checksum) throw new InvalidDataException("Archive entry CRC mismatch");
    }

    public static void Copy(string source, string destination, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        source = Path.GetFullPath(source);
        destination = Path.GetFullPath(destination);
        if (Within(destination, source)) throw new IOException("Copy target must be outside the source tree");
        if (Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any())
            throw new IOException("Copy target must be empty");
        var manifest = Manifest(source, token);
        Directory.CreateDirectory(destination);
        Plain(destination);
        foreach (var relative in manifest.Keys)
        {
            token.ThrowIfCancellationRequested();
            var from = Path.Combine(source, relative);
            var to = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            Plain(from);
            using (var input = OpenSourceRead(from, token))
            using (var output = new FileStream(to, FileMode.CreateNew))
                CopyBytes(input, output, token, input.Length);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(to, File.GetUnixFileMode(from) & (UnixFileMode)0x1FF);
        }
        if (!Equal(manifest, Manifest(destination, token)) || !Equal(manifest, Manifest(source, token)))
            throw new InvalidDataException("Source changed during copy");
    }

    public static bool Equal(SortedDictionary<string, string> first, SortedDictionary<string, string> second) =>
        first.Count == second.Count && first.SequenceEqual(second);

    // Commands may add outputs, but cannot rewrite the source files under test.
    public static bool ContainsUnchanged(string root, SortedDictionary<string, string> expected, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            Plain(root);
            foreach (var file in expected)
            {
                token.ThrowIfCancellationRequested();
                var path = root;
                foreach (var part in Parts(file.Key))
                {
                    path = Path.Combine(path, part);
                    Plain(path);
                }
                if (!File.Exists(path) || Hash(path, token) != file.Value) return false;
            }
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    public static void Extract(string zip, string destination, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any())
            throw new IOException("Extraction target must be empty");
        using var zipInput = OpenSourceRead(zip, token);
        using var archive = new ZipArchive(zipInput, ZipArchiveMode.Read);
        if (archive.Entries.Count > MaxEntries) throw new InvalidDataException("Too many entries");
        var buildRoots = DotNetBuildRoots(archive.Entries.Where(entry => !entry.FullName.EndsWith('/')).Select(entry => entry.FullName));
        var names = new Dictionary<string, (string Name, bool File, bool Explicit)>(StringComparer.OrdinalIgnoreCase);
        var selected = new List<(ZipArchiveEntry Entry, string Relative, bool Directory)>();
        long bytes = 0;
        // Validate the directory before writing any files.
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            var directory = entry.FullName.EndsWith('/');
            var relative = directory ? entry.FullName[..^1] : entry.FullName;
            var parts = Parts(relative);
            var kind = (entry.ExternalAttributes >> 16) & 0xF000;
            if ((entry.ExternalAttributes & 0x400) != 0 || (kind != 0 && kind != 0x8000 && kind != 0x4000))
                throw new InvalidDataException("Link/special entry rejected");
            if ((kind == 0x4000 && !directory) || (directory && (entry.Length != 0 || entry.Crc32 != 0)))
                throw new InvalidDataException("Invalid directory entry");
            if (Excluded(parts) || DotNetOutput(relative, buildRoots)) continue;
            CheckSecrets(parts);
            for (int i = 1; i <= parts.Length; i++)
            {
                var prefix = string.Join('/', parts.Take(i));
                var leaf = i == parts.Length;
                if (names.TryGetValue(prefix, out var old))
                {
                    if (old.Name != prefix) throw new InvalidDataException("Case-insensitive path collision");
                    if (old.File || (leaf && (!directory || old.Explicit)))
                        throw new InvalidDataException("Duplicate or conflicting archive entry");
                }
                names[prefix] = (prefix, leaf && !directory, leaf || old.Explicit);
                if (names.Count > MaxEntries) throw new InvalidDataException("Too many source entries");
            }
            if (!directory)
            {
                bytes = checked(bytes + entry.Length);
                if (bytes > MaxBytes) throw new InvalidDataException("Archive expanded size limit exceeded");
            }
            selected.Add((entry, relative, directory));
        }
        Directory.CreateDirectory(destination);
        Plain(destination);
        foreach (var item in selected)
        {
            token.ThrowIfCancellationRequested();
            var path = Path.Combine(destination, item.Relative);
            if (item.Directory) { Directory.CreateDirectory(path); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var input = item.Entry.Open())
            using (var output = new FileStream(path, FileMode.CreateNew))
                CopyBytes(input, output, token, item.Entry.Length, item.Entry.Crc32);
            if (!OperatingSystem.IsWindows())
            {
                var mode = (item.Entry.ExternalAttributes >> 16) & 0x1FF;
                if (mode != 0) File.SetUnixFileMode(path, (UnixFileMode)(mode | 0x180));
            }
        }
        _ = Manifest(destination, token);
    }

    public static string Package(string source, string zip, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        source = Path.GetFullPath(source);
        zip = Path.GetFullPath(zip);
        if (Within(zip, source)) throw new IOException("Archive target must be outside the source tree");
        if (File.Exists(zip) || File.Exists(zip + ".sha256") || File.Exists(zip + ".manifest.sha256"))
            throw new IOException("Archive or sidecar already exists");
        Directory.CreateDirectory(Path.GetDirectoryName(zip)!);
        var temporary = zip + ".tmp-" + Guid.NewGuid().ToString("N");
        var check = temporary + ".verify";
        var published = new List<string>();
        try
        {
            var expected = Manifest(source, token);
            using (var archive = ZipFile.Open(temporary, ZipArchiveMode.Create))
                foreach (var relative in expected.Keys)
                {
                    token.ThrowIfCancellationRequested();
                    var path = Path.Combine(source, relative);
                    Plain(path);
                    var entry = archive.CreateEntry(relative, CompressionLevel.Optimal);
                    if (!OperatingSystem.IsWindows()) entry.ExternalAttributes = (((int)File.GetUnixFileMode(path) & 0x1FF) | 0x8000) << 16;
                    using var input = OpenSourceRead(path, token);
                    using var output = entry.Open();
                    CopyBytes(input, output, token, input.Length);
                }
            Extract(temporary, check, token);
            if (!Equal(expected, Manifest(check, token)) || !Equal(expected, Manifest(source, token)))
                throw new InvalidDataException("ZIP manifest mismatch or source changed");
            var sha = Hash(temporary, token);
            File.WriteAllLines(temporary + ".manifest.sha256", expected.Select(file => file.Value + "  " + file.Key));
            File.WriteAllText(temporary + ".sha256", sha + "  " + Path.GetFileName(zip) + "\n");
            token.ThrowIfCancellationRequested();
            foreach (var suffix in new[] { "", ".manifest.sha256", ".sha256" })
            {
                File.Move(temporary + suffix, zip + suffix);
                published.Add(zip + suffix);
            }
            return sha;
        }
        catch
        {
            foreach (var path in published) File.Delete(path);
            throw;
        }
        finally
        {
            foreach (var suffix in new[] { "", ".manifest.sha256", ".sha256" })
                if (File.Exists(temporary + suffix)) File.Delete(temporary + suffix);
            if (Directory.Exists(check)) Directory.Delete(check, true);
        }
    }

    static string? TestRoot(string path)
    {
        var parts = path.Split('/');
        for (int i = 0; i < parts.Length - 1; i++)
            if (parts[i].Equals("test", StringComparison.OrdinalIgnoreCase) || parts[i].Equals("tests", StringComparison.OrdinalIgnoreCase) ||
                parts[i].EndsWith(".Tests", StringComparison.OrdinalIgnoreCase))
                return string.Join('/', parts.Take(i + 1)) + "/";
        return null;
    }

    public static bool ProtectedUnchanged(SortedDictionary<string, string> original, SortedDictionary<string, string> current)
    {
        static bool Guard(string path) => TestRoot(path) != null || path.StartsWith(".github/", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("AGENTS.md", StringComparison.OrdinalIgnoreCase) || path.Equals("LICENSE", StringComparison.OrdinalIgnoreCase);
        if (!original.Where(file => Guard(file.Key)).All(file => current.TryGetValue(file.Key, out var hash) && hash == file.Value)) return false;
        var roots = original.Keys.Select(TestRoot).Where(root => root != null).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return current.Keys.Where(path => path.StartsWith(".github/", StringComparison.OrdinalIgnoreCase) ||
            roots.Any(root => path.StartsWith(root!, StringComparison.OrdinalIgnoreCase))).All(original.ContainsKey);
    }
}
