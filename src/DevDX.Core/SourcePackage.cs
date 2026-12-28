using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace DevDX.Core;

public sealed record PackageContext(string JobId, int Attempt, int Iteration, string Version,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CommitSha = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Repository = null);
public sealed record PackageReceipt(string Zip, string Sha256, string SourceSha256, PackageContext Context, int FileCount, string[] RequiredFiles);

/// <summary>A language-independent, versioned envelope around an unchanged source snapshot.</summary>
public static class SourcePackage
{
    public const string MetadataDirectory = ".devdx-package";
    public const string Format = "DevDX.CompleteSource/v1";
    const string Prefix = MetadataDirectory + "/";
    const string ManifestPath = Prefix + "SOURCE_MANIFEST.sha256";
    const string TreePath = Prefix + "SOURCE_TREE.txt";
    const string ModesPath = Prefix + "SOURCE_MODES.txt";
    const string MetadataPath = Prefix + "package.json";
    const string GuidePath = Prefix + "README.txt";
    static readonly string[] MetadataPaths = [GuidePath, ManifestPath, TreePath, ModesPath, MetadataPath];
    static readonly DateTimeOffset ArchiveTime = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
    static readonly UTF8Encoding Utf8 = new(false, true);
    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    const string Guide = "DevDX Complete Source Package v1\n\n" +
        "This directory contains generated package metadata. All other files are the source payload.\n" +
        "SOURCE_MANIFEST.sha256 lists SHA-256 hashes of payload files only (UTF-8, LF, ordinal order).\n" +
        "SOURCE_TREE.txt lists the same paths. SOURCE_MODES.txt records canonical 100644/100755 file modes.\n" +
        "package.json records the job, attempt, iteration,\n" +
        "version, required-file contract and SHA-256 of the exact manifest bytes.\n" +
        "The external .sha256 sidecar hashes the complete ZIP. These hashes are integrity checks, not signatures.\n" +
        "Import this ZIP into DevDX to verify the envelope and recover the source payload.\n" +
        "The source's existing README, VERSION and license are preserved, not generated or replaced.\n\n" +
        "このフォルダは DevDX が生成した梱包情報です。その他のファイルがソース本体です。\n" +
        "既存の README・VERSION・ライセンスは上書きしていません。DevDX への再取り込みでは\n" +
        "梱包情報とソースの整合性を検証し、ソース本体だけを開発・テスト領域へ展開します。\n";

    sealed record Metadata(int SchemaVersion, string Format, PackageContext Context, string SourceSha256, int FileCount, string[] RequiredFiles);

    static bool Within(string child, string parent)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return child.Equals(parent, comparison) || child.StartsWith(Path.TrimEndingDirectorySeparator(parent) + Path.DirectorySeparatorChar, comparison);
    }

    static void ContextValid(PackageContext context)
    {
        if (context is null || !Guid.TryParseExact(context.JobId, "N", out _) || context.Attempt < 1 || context.Iteration < 1 ||
            context.Version is null || !Regex.IsMatch(context.Version, @"\A[0-9]{1,6}\.[0-9]{1,6}\.[0-9]{1,6}(?:-rc\.[0-9]{1,10}\.[0-9]{1,10})?\z"))
            throw new InvalidDataException("Invalid package context");
        var suffix = "-rc.";
        var index = context.Version.IndexOf(suffix, StringComparison.Ordinal);
        if (index >= 0 && context.Version[(index + suffix.Length)..] != context.Attempt + "." + context.Iteration)
            throw new InvalidDataException("Package version does not match attempt and iteration");
        if ((context.CommitSha is null) != (context.Repository is null) || context.CommitSha is not null &&
            (!Regex.IsMatch(context.CommitSha, @"\A[0-9a-f]{40}\z") ||
             !Regex.IsMatch(context.Repository!, @"\A[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9_.-]{1,100}\z")))
            throw new InvalidDataException("Invalid source commit identity");
    }

    static bool Reserved(string path) => path.Split('/')[0].Equals(MetadataDirectory, StringComparison.OrdinalIgnoreCase);

    public static void ValidateRequiredFiles(string[]? requiredFiles)
    {
        if (requiredFiles is null) return;
        if (requiredFiles.Length > 100) throw new InvalidDataException("At most 100 required source paths are supported");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in requiredFiles)
        {
            if (string.IsNullOrWhiteSpace(path) || path.Length > 500 || path.Contains('\\') || !seen.Add(path) || Reserved(path))
                throw new InvalidDataException("Invalid or duplicate required source path");
            foreach (var part in path.Split('/'))
                if (part.Length == 0 || part is "." or ".." || part.Length > 200 || part.EndsWith('.') || part.EndsWith(' ') ||
                    part.Any(c => c < 32 || "<>:\"|?*".Contains(c)) ||
                    Regex.IsMatch(part.Split('.')[0], @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$", RegexOptions.IgnoreCase))
                    throw new InvalidDataException("Unsafe required source path");
        }
    }

    public static string[] ResolveRequiredFiles(string template, string[]? extra = null)
    {
        ValidateRequiredFiles(extra);
        string[] defaults = template switch
        {
            "standard" => [],
            "oss" => ["README.md", "LICENSE", "VERSION", "CHANGELOG.md"],
            _ => throw new InvalidDataException("Unknown source package template")
        };
        var required = defaults.Concat(extra ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        ValidateRequiredFiles(required);
        return required;
    }

    static string TextManifest(SortedDictionary<string, string> files) => string.Concat(files.Select(file => file.Value + "  " + file.Key + "\n"));
    static string TextTree(SortedDictionary<string, string> files) => string.Concat(files.Keys.Select(path => path + "\n"));
    static string TextModes(SortedDictionary<string, int> modes) => string.Concat(modes.Select(file => (file.Value == 0x1ED ? "100755" : "100644") + "  " + file.Key + "\n"));
    static string Digest(string text) => Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(text))).ToLowerInvariant();
    static string ReadUtf8(string path, CancellationToken token)
    {
        try
        {
            using var input = SourceArchive.OpenSourceRead(path, token);
            var length = input.Length;
            if (length > 60000000) throw new InvalidDataException("Package metadata size limit exceeded");
            var bytes = new byte[checked((int)length)];
            var offset = 0;
            while (offset < bytes.Length)
            {
                token.ThrowIfCancellationRequested();
                var count = input.Read(bytes, offset, Math.Min(65536, bytes.Length - offset));
                if (count == 0) throw new InvalidDataException("Package metadata size changed during verification");
                offset += count;
            }
            token.ThrowIfCancellationRequested();
            if (input.ReadByte() != -1) throw new InvalidDataException("Package metadata size changed during verification");
            return Utf8.GetString(bytes);
        }
        catch (DecoderFallbackException e) { throw new InvalidDataException("Package metadata must be UTF-8 without a BOM", e); }
    }
    static void MetadataSizeValid(string path, long length)
    {
        if (path == MetadataPath && length > 131072 || path == GuidePath && length > 8192 ||
            path == ManifestPath && length > 60000000 || path == TreePath && length > 51000000 ||
            path == ModesPath && length > 52000000)
            throw new InvalidDataException("Package metadata size limit exceeded");
    }
    static void RequiredPresent(SortedDictionary<string, string> source, string[] requiredFiles)
    {
        foreach (var path in requiredFiles)
            if (!source.ContainsKey(path)) throw new InvalidDataException("Required source file missing: " + path);
    }

    static void NoReservedSource(string source)
    {
        if (Directory.EnumerateFileSystemEntries(source).Any(path => Path.GetFileName(path).Equals(MetadataDirectory, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Reserved package metadata directory exists; import the verified source package instead");
    }

    static string TemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "devdx-package-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    static void WriteEntry(ZipArchive archive, string name, Action<Stream> write, int mode = 0x1A4)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.NoCompression);
        entry.LastWriteTime = ArchiveTime;
        entry.ExternalAttributes = (0x8000 | mode) << 16;
        using var output = entry.Open();
        write(output);
    }

    static void CopyFile(string path, Stream output, long expectedLength, CancellationToken token)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("Source link rejected");
        using var input = SourceArchive.OpenSourceRead(path, token);
        var buffer = new byte[65536];
        long copied = 0;
        int count;
        while ((count = input.Read(buffer)) > 0)
        {
            token.ThrowIfCancellationRequested();
            copied = checked(copied + count);
            if (copied > expectedLength) throw new InvalidDataException("Source size changed during packaging");
            output.Write(buffer, 0, count);
        }
        if (copied != expectedLength) throw new InvalidDataException("Source size changed during packaging");
        token.ThrowIfCancellationRequested();
    }

    public static PackageReceipt Package(string source, string zip, PackageContext context, string[]? requiredFiles = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ContextValid(context);
        ValidateRequiredFiles(requiredFiles);
        var required = (requiredFiles ?? []).Order(StringComparer.Ordinal).ToArray();
        source = Path.GetFullPath(source); zip = Path.GetFullPath(zip);
        if (Path.GetFileName(zip).Any(char.IsControl)) throw new InvalidDataException("Unsafe package filename");
        if (Within(zip, source)) throw new IOException("Package target must be outside the source tree");
        foreach (var suffix in new[] { "", ".sha256", ".manifest.sha256" })
            if (File.Exists(zip + suffix) || Directory.Exists(zip + suffix)) throw new IOException("Package or sidecar already exists");
        NoReservedSource(source);
        var sourceFiles = SourceArchive.Manifest(source, token);
        if (sourceFiles.Count == 0 || sourceFiles.Count > 99995) throw new InvalidDataException("Source package must contain between 1 and 99995 files");
        var sourceLengths = sourceFiles.Keys.ToDictionary(path => path, path => new FileInfo(Path.Combine(source, path)).Length, StringComparer.Ordinal);
        if (sourceLengths.Values.Sum() > 2L * 1024 * 1024 * 1024) throw new InvalidDataException("Source package size limit exceeded");
        var modes = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var path in sourceFiles.Keys)
        {
            token.ThrowIfCancellationRequested();
            var executable = !OperatingSystem.IsWindows() && (File.GetUnixFileMode(Path.Combine(source, path)) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
            modes.Add(path, executable ? 0x1ED : 0x1A4);
        }
        RequiredPresent(sourceFiles, required);
        var manifest = TextManifest(sourceFiles);
        var sourceHash = Digest(manifest);
        var metadata = new Metadata(1, Format, context, sourceHash, sourceFiles.Count, required);
        var generated = new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [ManifestPath] = Utf8.GetBytes(manifest), [TreePath] = Utf8.GetBytes(TextTree(sourceFiles)), [ModesPath] = Utf8.GetBytes(TextModes(modes)),
            [MetadataPath] = Utf8.GetBytes(JsonSerializer.Serialize(metadata, Json) + "\n"), [GuidePath] = Utf8.GetBytes(Guide)
        };
        Directory.CreateDirectory(Path.GetDirectoryName(zip)!);
        var temporary = zip + ".tmp-" + Guid.NewGuid().ToString("N");
        var published = new List<string>();
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(output, ZipArchiveMode.Create, false, Utf8))
                foreach (var path in sourceFiles.Keys.Concat(generated.Keys).Order(StringComparer.Ordinal))
                {
                    token.ThrowIfCancellationRequested();
                    if (generated.TryGetValue(path, out var bytes)) WriteEntry(archive, path, stream => stream.Write(bytes));
                    else
                    {
                        var original = Path.Combine(source, path);
                        WriteEntry(archive, path, stream => CopyFile(original, stream, sourceLengths[path], token), modes[path]);
                    }
                }
            var verified = Verify(temporary, token);
            if (verified.SourceSha256 != sourceHash || !SourceArchive.Equal(sourceFiles, SourceArchive.Manifest(source, token)))
                throw new InvalidDataException("Source changed during packaging");
            if (!OperatingSystem.IsWindows())
                foreach (var path in sourceFiles.Keys)
                {
                    var executable = (File.GetUnixFileMode(Path.Combine(source, path)) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
                    if (modes[path] != (executable ? 0x1ED : 0x1A4)) throw new InvalidDataException("Source permissions changed during packaging");
                }
            File.WriteAllText(temporary + ".manifest.sha256", manifest, Utf8);
            File.WriteAllText(temporary + ".sha256", verified.Sha256 + "  " + Path.GetFileName(zip) + "\n", Utf8);
            token.ThrowIfCancellationRequested();
            foreach (var suffix in new[] { "", ".manifest.sha256", ".sha256" })
            {
                File.Move(temporary + suffix, zip + suffix);
                published.Add(zip + suffix);
            }
            return verified with { Zip = zip };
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
        }
    }

    /// <summary>Detects the reserved envelope namespace, including malformed envelopes which must then fail verification.</summary>
    public static bool IsStandardPackage(string zip, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var zipInput = SourceArchive.OpenSourceRead(zip, token);
        using var archive = new ZipArchive(zipInput, ZipArchiveMode.Read);
        if (archive.Entries.Count > 100000) throw new InvalidDataException("Too many ZIP entries");
        return archive.Entries.Any(entry => Reserved(entry.FullName.Replace('\\', '/')));
    }

    static void UniqueProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException("Duplicate package metadata property");
                UniqueProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var child in element.EnumerateArray()) UniqueProperties(child);
    }

    static PackageReceipt ReadVerified(string zip, string extracted, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var initialHash = SourceArchive.Hash(zip, token);
        string[] members;
        var modes = new SortedDictionary<string, int>(StringComparer.Ordinal);
        using (var zipInput = SourceArchive.OpenSourceRead(zip, token))
        using (var archive = new ZipArchive(zipInput, ZipArchiveMode.Read))
        {
            if (archive.Entries.Count > 100000 || archive.Entries.Any(entry => entry.FullName.EndsWith('/')))
                throw new InvalidDataException("Unexpected source package entries");
            members = archive.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal).ToArray();
            if (!members.Where(Reserved).SequenceEqual(MetadataPaths.Order(StringComparer.Ordinal)))
                throw new InvalidDataException("Missing or unknown package metadata files");
            foreach (var entry in archive.Entries)
            {
                token.ThrowIfCancellationRequested();
                MetadataSizeValid(entry.FullName, entry.Length);
                var mode = (entry.ExternalAttributes >> 16) & 0xFFFF;
                if (mode != 0x81A4 && mode != 0x81ED || Reserved(entry.FullName) && mode != 0x81A4)
                    throw new InvalidDataException("Invalid source package file permissions");
                if (!Reserved(entry.FullName) && !modes.TryAdd(entry.FullName, mode & 0x1FF))
                    throw new InvalidDataException("Duplicate source package path");
            }
        }
        SourceArchive.Extract(zip, extracted, token);
        var allFiles = SourceArchive.Manifest(extracted, token);
        if (!members.SequenceEqual(allFiles.Keys)) throw new InvalidDataException("Unexpected or filtered source package files");
        var metadata = ReadDirectory(extracted, allFiles, modes, token);
        token.ThrowIfCancellationRequested();
        var finalHash = SourceArchive.Hash(zip, token);
        if (finalHash != initialHash) throw new InvalidDataException("Source package changed during verification");
        return new(Path.GetFullPath(zip), finalHash, metadata.SourceSha256, metadata.Context, metadata.FileCount, metadata.RequiredFiles);
    }

    static Metadata ReadDirectory(string extracted, SortedDictionary<string, string> allFiles, SortedDictionary<string, int>? archiveModes, CancellationToken token)
    {
        if (!allFiles.Keys.Where(Reserved).SequenceEqual(MetadataPaths.Order(StringComparer.Ordinal)))
            throw new InvalidDataException("Missing or unknown package metadata files");
        var metadataRoot = Path.Combine(extracted, MetadataDirectory);
        if (!Directory.Exists(metadataRoot) || !Directory.EnumerateFileSystemEntries(metadataRoot).Select(Path.GetFileName).Order(StringComparer.Ordinal)
            .SequenceEqual(MetadataPaths.Select(Path.GetFileName).Order(StringComparer.Ordinal)))
            throw new InvalidDataException("Unexpected package metadata directory");
        foreach (var path in MetadataPaths) MetadataSizeValid(path, new FileInfo(Path.Combine(extracted, path)).Length);
        var sourceFiles = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in allFiles)
            if (!Reserved(file.Key)) sourceFiles.Add(file.Key, file.Value);
        Metadata metadata;
        try
        {
            var metadataText = ReadUtf8(Path.Combine(extracted, MetadataPath), token);
            using var document = JsonDocument.Parse(metadataText, new JsonDocumentOptions { MaxDepth = 8 });
            UniqueProperties(document.RootElement);
            metadata = JsonSerializer.Deserialize<Metadata>(metadataText, Json) ?? throw new InvalidDataException("Package metadata missing");
        }
        catch (JsonException e) { throw new InvalidDataException("Invalid package metadata", e); }
        ContextValid(metadata.Context);
        ValidateRequiredFiles(metadata.RequiredFiles);
        if (metadata.SchemaVersion != 1 || metadata.Format != Format || metadata.RequiredFiles is null ||
            !metadata.RequiredFiles.SequenceEqual(metadata.RequiredFiles.Order(StringComparer.Ordinal)) ||
            metadata.FileCount != sourceFiles.Count || sourceFiles.Count == 0)
            throw new InvalidDataException("Invalid source package contract");
        RequiredPresent(sourceFiles, metadata.RequiredFiles);
        var modesText = ReadUtf8(Path.Combine(extracted, ModesPath), token);
        var modeLines = modesText.Split('\n');
        if (modeLines.Length != sourceFiles.Count + 1 || modeLines[^1] != "") throw new InvalidDataException("Invalid source mode manifest");
        int index = 0;
        var declaredModes = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var path in sourceFiles.Keys)
        {
            token.ThrowIfCancellationRequested();
            var line = modeLines[index++];
            if (line.Length < 9 || line[6..8] != "  " || line[8..] != path || line[..6] is not ("100644" or "100755"))
                throw new InvalidDataException("Invalid source mode manifest");
            var mode = line[..6] == "100755" ? 0x1ED : 0x1A4;
            declaredModes.Add(path, mode);
            if (!OperatingSystem.IsWindows() && ((int)File.GetUnixFileMode(Path.Combine(extracted, path)) & 0x1FF) != mode)
                throw new InvalidDataException("Source file permissions do not match package metadata");
        }
        if (archiveModes is not null && !declaredModes.SequenceEqual(archiveModes)) throw new InvalidDataException("ZIP permissions do not match package metadata");
        var manifest = TextManifest(sourceFiles);
        if (metadata.SourceSha256 != Digest(manifest) || ReadUtf8(Path.Combine(extracted, ManifestPath), token) != manifest ||
            ReadUtf8(Path.Combine(extracted, TreePath), token) != TextTree(sourceFiles) ||
            ReadUtf8(Path.Combine(extracted, GuidePath), token) != Guide)
            throw new InvalidDataException("Source package manifest or metadata mismatch");
        token.ThrowIfCancellationRequested();
        return metadata;
    }

    public static PackageReceipt Verify(string zip, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var temporary = TemporaryDirectory();
        try { return ReadVerified(zip, temporary, token); }
        finally { Directory.Delete(temporary, true); }
    }

    /// <summary>Verifies the entire envelope before touching the caller's empty destination.</summary>
    public static PackageReceipt ExtractPayload(string zip, string destination, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var temporary = TemporaryDirectory();
        try
        {
            var receipt = ReadVerified(zip, temporary, token);
            Directory.Delete(Path.Combine(temporary, MetadataDirectory), true);
            SourceArchive.Copy(temporary, destination, token);
            return receipt;
        }
        finally { Directory.Delete(temporary, true); }
    }

    /// <summary>Imports plain source or a verified package without copying its generated metadata into the working source.</summary>
    public static void Import(string sourceFileOrFolder, string destination, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var source = Path.GetFullPath(sourceFileOrFolder);
        if (Directory.Exists(source))
        {
            if (Within(Path.GetFullPath(destination), source)) throw new IOException("Import target must be outside the source tree");
            if (!Directory.EnumerateFileSystemEntries(source).Any(path => Path.GetFileName(path).Equals(MetadataDirectory, StringComparison.OrdinalIgnoreCase)))
            {
                SourceArchive.Copy(source, destination, token);
                return;
            }
            _ = ReadDirectory(source, SourceArchive.Manifest(source, token), null, token);
            var temporary = TemporaryDirectory();
            try
            {
                SourceArchive.Copy(source, temporary, token);
                var allFiles = SourceArchive.Manifest(temporary, token);
                _ = ReadDirectory(temporary, allFiles, null, token);
                Directory.Delete(Path.Combine(temporary, MetadataDirectory), true);
                SourceArchive.Copy(temporary, destination, token);
            }
            finally { Directory.Delete(temporary, true); }
        }
        else if (File.Exists(source))
        {
            if (IsStandardPackage(source, token)) ExtractPayload(source, destination, token);
            else SourceArchive.Extract(source, destination, token);
        }
        else throw new FileNotFoundException("Import source was not found", source);
    }
}
