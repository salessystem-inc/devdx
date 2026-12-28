using DevDX.Core;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

static class SourcePackageRegression
{
    static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        catch (IOException) { return; }
        throw new Exception("Expected source package rejection");
    }
    static void Cancel(Action action)
    {
        try { action(); }
        catch (OperationCanceledException) { return; }
        throw new Exception("Expected source package cancellation");
    }
    static void Write(string root, string path, string content)
    {
        var target = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, content, new UTF8Encoding(false));
    }
    static string Alter(string original, string output, Action<ZipArchive> change)
    {
        File.Copy(original, output);
        using var archive = ZipFile.Open(output, ZipArchiveMode.Update);
        change(archive);
        return output;
    }
    static string Read(ZipArchive archive, string name)
    {
        using var reader = new StreamReader(archive.GetEntry(name)!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }
    static void Replace(ZipArchive archive, string name, string text)
    {
        var entry = archive.GetEntry(name);
        var mode = entry?.ExternalAttributes ?? unchecked((int)0x81A40000);
        entry?.Delete();
        entry = archive.CreateEntry(name, CompressionLevel.NoCompression);
        entry.ExternalAttributes = mode;
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(text);
    }

    public static void Run(string parent)
    {
        var root = Path.Combine(parent, "source-package-regression");
        Directory.CreateDirectory(root);
        var source = Path.Combine(root, "source");
        Write(source, "README.md", "# ソース / source\n");
        Write(source, "LICENSE", "User supplied license, unchanged.\n");
        Write(source, "VERSION", "7.4.2\n");
        Write(source, "CHANGELOG.md", "User history\n");
        Write(source, "SOURCE_MANIFEST.sha256", "User-owned top-level file\n");
        Write(source, "src/日本語.txt", "UTF-8 payload: こんにちは\n");
        Write(source, "bin/console", "#!/bin/sh\nprintf 'test'\n");
        Write(source, "dist/source.js", "export const value = 42;\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Path.Combine(source, "bin/console"), (UnixFileMode)0x1ED);
        var context = new PackageContext("4e4dc1c1f04f4d078dba38b14b530993", 2, 3, "0.2.0-rc.2.3");
        var required = SourcePackage.ResolveRequiredFiles("oss", ["src/日本語.txt", "README.md"]);
        Check(required.Length == 5 && required.Contains("LICENSE"), "OSS contract plus additional files");
        Check(SourcePackage.ResolveRequiredFiles("standard").Length == 0, "Standard contract remains language independent");
        Reject(() => SourcePackage.ResolveRequiredFiles("unknown"));
        foreach (var paths in new[] { new[] { "../secret" }, new[] { "a\\b" }, new[] { "a", "A" }, new[] { ".DEVDX-PACKAGE/info" }, new[] { "bad\nname" }, new[] { "README.md", "README.md" } })
            Reject(() => SourcePackage.ValidateRequiredFiles(paths));
        Reject(() => SourcePackage.ResolveRequiredFiles("oss", ["readme.md"]));
        Reject(() => SourcePackage.ValidateRequiredFiles(Enumerable.Range(0, 101).Select(i => "file" + i).ToArray()));

        var expected = SourceArchive.Manifest(source);
        var originalLicense = File.ReadAllBytes(Path.Combine(source, "LICENSE"));
        var zip = Path.Combine(root, "Source_0.2.0-rc.2.3.zip");
        Write(zip + ".verify", "keep.txt", "existing user data");
        var receipt = SourcePackage.Package(source, zip, context, required);
        Check(receipt.Context == context && receipt.FileCount == expected.Count && receipt.Zip == Path.GetFullPath(zip), "Package identity and count");
        Check(SourceArchive.Hash(zip) == receipt.Sha256, "Package byte checksum");
        Check(SourcePackage.IsStandardPackage(zip), "Standardized ZIP detection");
        Check(File.ReadAllText(zip + ".sha256") == receipt.Sha256 + "  " + Path.GetFileName(zip) + "\n", "External ZIP checksum contract");
        var manifest = File.ReadAllText(zip + ".manifest.sha256");
        Check(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(manifest))).ToLowerInvariant() == receipt.SourceSha256, "Source fingerprint covers exact payload manifest");
        Check(File.ReadAllText(Path.Combine(zip + ".verify", "keep.txt")) == "existing user data", "Owned verification cleanup only");
        Check(File.ReadAllBytes(Path.Combine(source, "LICENSE")).SequenceEqual(originalLicense), "Source license preserved");
        using (var archive = ZipFile.OpenRead(zip))
        {
            Check(archive.Entries.Count == expected.Count + 5, "Exactly five generated metadata entries");
            Check(Read(archive, ".devdx-package/SOURCE_MANIFEST.sha256") == manifest, "Embedded manifest equals external payload manifest");
            Check(Read(archive, "SOURCE_MANIFEST.sha256") == "User-owned top-level file\n", "Existing top-level manifest not overwritten");
            Check(archive.Entries.Select(e => e.FullName).SequenceEqual(archive.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal)), "Archive entries sorted deterministically");
            Check(archive.Entries.All(e => e.LastWriteTime.Year == 2000), "Canonical archive timestamps");
        }
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)) File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-12));
        var second = SourcePackage.Package(source, Path.Combine(root, "second.zip"), context, required.Reverse().ToArray());
        Check(second.Sha256 == receipt.Sha256, "Same source and context produce identical ZIP bytes despite mtime/path/required-order changes");
        var verified = SourcePackage.Verify(zip);
        Check(verified.Sha256 == receipt.Sha256 && verified.SourceSha256 == receipt.SourceSha256, "Independent package verification");
        var extracted = Path.Combine(root, "payload");
        SourcePackage.ExtractPayload(zip, extracted);
        Check(SourceArchive.Equal(expected, SourceArchive.Manifest(extracted)), "Payload extraction retains source and removes only generated metadata");
        Check(!Directory.Exists(Path.Combine(extracted, SourcePackage.MetadataDirectory)), "Envelope not sent to developer or test command");
        if (!OperatingSystem.IsWindows()) Check((File.GetUnixFileMode(Path.Combine(extracted, "bin/console")) & UnixFileMode.UserExecute) != 0, "Unix executable mode preserved");

        SourcePackage.Import(zip, Path.Combine(root, "import-zip"));
        Check(SourceArchive.Equal(expected, SourceArchive.Manifest(Path.Combine(root, "import-zip"))), "Standard ZIP re-import");
        var full = Path.Combine(root, "full-package");
        SourceArchive.Extract(zip, full);
        SourcePackage.Import(full, Path.Combine(root, "import-folder"));
        Check(SourceArchive.Equal(expected, SourceArchive.Manifest(Path.Combine(root, "import-folder"))), "Extracted package folder re-import");
        Check(File.Exists(Path.Combine(full, ".devdx-package/package.json")), "Import never deletes original package metadata");
        SourcePackage.Import(source, Path.Combine(root, "import-plain-folder"));
        var plainZip = Path.Combine(root, "plain.zip");
        SourceArchive.Package(source, plainZip);
        Check(!SourcePackage.IsStandardPackage(plainZip), "Plain ZIP detection");
        SourcePackage.Import(plainZip, Path.Combine(root, "import-plain-zip"));
        Check(SourceArchive.Equal(expected, SourceArchive.Manifest(Path.Combine(root, "import-plain-zip"))), "Legacy ZIP import");

        var existingBytes = File.ReadAllBytes(zip);
        Reject(() => SourcePackage.Package(source, zip, context));
        Check(existingBytes.SequenceEqual(File.ReadAllBytes(zip)), "Candidate never overwritten");
        var sidecarZip = Path.Combine(root, "sidecar.zip");
        File.WriteAllText(sidecarZip + ".sha256", "keep");
        Reject(() => SourcePackage.Package(source, sidecarZip, context));
        Check(!File.Exists(sidecarZip) && File.ReadAllText(sidecarZip + ".sha256") == "keep", "Existing sidecar preserved");
        Reject(() => SourcePackage.Package(source, Path.Combine(source, "inside.zip"), context));
        Reject(() => SourcePackage.Package(source, Path.Combine(root, "missing-required.zip"), context, ["missing-file"]));
        Check(!File.Exists(Path.Combine(root, "missing-required.zip")), "Missing required file does not publish candidate");
        Reject(() => SourcePackage.Package(source, Path.Combine(root, "wrong-context.zip"), context with { Iteration = 4 }));
        var empty = Path.Combine(root, "empty"); Directory.CreateDirectory(empty);
        Reject(() => SourcePackage.Package(empty, Path.Combine(root, "empty.zip"), context));
        Directory.CreateDirectory(Path.Combine(source, ".DEVDX-PACKAGE"));
        Reject(() => SourcePackage.Package(source, Path.Combine(root, "collision.zip"), context));
        Directory.Delete(Path.Combine(source, ".DEVDX-PACKAGE"));

        var altered = Alter(zip, Path.Combine(root, "altered.zip"), archive => Replace(archive, "src/日本語.txt", "changed source"));
        Reject(() => SourcePackage.Verify(altered));
        var untouchedTarget = Path.Combine(root, "bad-import-target");
        Reject(() => SourcePackage.Import(altered, untouchedTarget));
        Check(!Directory.Exists(untouchedTarget), "Invalid envelope is rejected before destination writes");
        var injected = Alter(zip, Path.Combine(root, "injected.zip"), archive => Replace(archive, ".git/hidden", "unexpected"));
        Reject(() => SourcePackage.Verify(injected));
        var unknown = Alter(zip, Path.Combine(root, "unknown-metadata.zip"), archive => Replace(archive, ".devdx-package/extra.txt", "unexpected"));
        Reject(() => SourcePackage.Verify(unknown));
        var incomplete = Alter(zip, Path.Combine(root, "incomplete.zip"), archive => archive.GetEntry(".devdx-package/SOURCE_TREE.txt")!.Delete());
        Check(SourcePackage.IsStandardPackage(incomplete), "Malformed reserved envelope must not fall back to plain ZIP");
        Reject(() => SourcePackage.Import(incomplete, Path.Combine(root, "bad-fallback")));
        var duplicateProperty = Alter(zip, Path.Combine(root, "duplicate-property.zip"), archive =>
        {
            var text = Read(archive, ".devdx-package/package.json");
            Replace(archive, ".devdx-package/package.json", text.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 1, \"schemaVersion\": 1", StringComparison.Ordinal));
        });
        Reject(() => SourcePackage.Verify(duplicateProperty));
        var unknownProperty = Alter(zip, Path.Combine(root, "unknown-property.zip"), archive =>
        {
            var json = JsonNode.Parse(Read(archive, ".devdx-package/package.json"))!;
            json["unexpected"] = "value";
            Replace(archive, ".devdx-package/package.json", json.ToJsonString());
        });
        Reject(() => SourcePackage.Verify(unknownProperty));
        var bomManifest = Alter(zip, Path.Combine(root, "bom-manifest.zip"), archive =>
            Replace(archive, ".devdx-package/SOURCE_MANIFEST.sha256", "\uFEFF" + Read(archive, ".devdx-package/SOURCE_MANIFEST.sha256")));
        Reject(() => SourcePackage.Verify(bomManifest));
        var wrongMode = Alter(zip, Path.Combine(root, "mode-changed.zip"), archive =>
        {
            var entry = archive.GetEntry("README.md")!;
            entry.ExternalAttributes = unchecked((int)0x81ED0000);
        });
        Reject(() => SourcePackage.Verify(wrongMode));
        Write(full, ".devdx-package/.git/hidden", "unexpected metadata directory");
        Reject(() => SourcePackage.Import(full, Path.Combine(root, "hidden-metadata-folder")));
        Directory.Delete(Path.Combine(full, ".devdx-package/.git"), true);
        Write(full, "README.md", "edited after extraction");
        Reject(() => SourcePackage.Import(full, Path.Combine(root, "edited-folder-import")));

        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        var cancelledZip = Path.Combine(root, "cancelled.zip");
        Cancel(() => SourcePackage.Package(source, cancelledZip, context, token: cancellation.Token));
        Cancel(() => SourcePackage.Verify(zip, cancellation.Token));
        Cancel(() => SourcePackage.ExtractPayload(zip, Path.Combine(root, "cancelled-extract"), cancellation.Token));
        Cancel(() => SourcePackage.Import(zip, Path.Combine(root, "cancelled-import"), cancellation.Token));
        Check(!File.Exists(cancelledZip), "Cancelled package not published");
        Console.WriteLine("PASS: standardized source packages, templates, deterministic metadata, manifests and modes, verified ZIP/folder re-import, payload preservation, tamper rejection, no-clobber publication, cancellation");
    }
}
