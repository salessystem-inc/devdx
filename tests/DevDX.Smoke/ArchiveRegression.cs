using DevDX.Core;
using System.IO.Compression;
using System.Runtime.InteropServices;

static class ArchiveRegression
{
    [DllImport("libc", EntryPoint = "mkfifo", SetLastError = true)]
    static extern int MakeFifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);

    static void Assert(bool value, string message) { if (!value) throw new Exception(message); }
    static void RejectPromptly(Action action)
    {
        var result = Task.Run(() => Reject(action));
        Assert(result.Wait(TimeSpan.FromSeconds(5)), "Special source file must be rejected without waiting for a reader/writer");
        result.GetAwaiter().GetResult();
    }
    static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        catch (IOException) { return; }
        throw new Exception("Expected archive rejection");
    }
    static void Cancelled(Action action)
    {
        try { action(); }
        catch (OperationCanceledException) { return; }
        throw new Exception("Expected archive cancellation");
    }
    static void Write(string root, string relative, string content)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
    static void Zip(string path, params string[] names)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var name in names)
        {
            var entry = archive.CreateEntry(name);
            if (!name.EndsWith('/')) using (var output = new StreamWriter(entry.Open())) output.Write("data");
        }
    }

    public static void Run(string parent)
    {
        var root = Path.Combine(parent, "archive-regression");
        Directory.CreateDirectory(root);
        var source = Path.Combine(root, "source");
        Write(source, "bin/console", "#!/bin/sh\nexit 0\n");
        Write(source, "obj/model.cs", "// source, not a build artifact\n");
        Write(source, "dist/index.php", "<?php echo 'source';\n");
        Write(source, ".env.example", "SERVICE_URL=https://example.invalid\n");
        Write(source, ".env.sample", "TOKEN=replace-me\n");
        Write(source, ".env.template", "TOKEN=replace-me\n");
        Write(source, "node_modules/ignored.js", "dependency cache");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Path.Combine(source, "bin/console"), (UnixFileMode)0x1ED);
        var expected = SourceArchive.Manifest(source);
        Assert(expected.ContainsKey("bin/console") && expected.ContainsKey("obj/model.cs") && expected.ContainsKey("dist/index.php"), "Preserve source in bin/obj/dist");
        Assert(expected.Count == 6, "Allow only named env templates and exclude dependency cache");
        var copy = Path.Combine(root, "copy");
        SourceArchive.Copy(source, copy);
        Assert(SourceArchive.Equal(expected, SourceArchive.Manifest(copy)), "Folder import retains full source");
        var zip = Path.Combine(root, "candidate.zip");
        Write(zip + ".verify", "keep.txt", "user data");
        SourceArchive.Package(source, zip);
        Assert(File.ReadAllText(Path.Combine(zip + ".verify", "keep.txt")) == "user data", "Packaging preserves pre-existing verification directories");
        var extracted = Path.Combine(root, "extracted");
        SourceArchive.Extract(zip, extracted);
        Assert(SourceArchive.Equal(expected, SourceArchive.Manifest(extracted)), "ZIP import retains full source");
        if (!OperatingSystem.IsWindows())
            Assert((File.GetUnixFileMode(Path.Combine(extracted, "bin/console")) & UnixFileMode.UserExecute) != 0, "Executable mode round trip");
        var originalZip = File.ReadAllBytes(zip);
        Reject(() => SourceArchive.Package(source, zip));
        Assert(File.ReadAllBytes(zip).SequenceEqual(originalZip), "Never replace an existing candidate ZIP");
        Write(source, ".env.production", "TOKEN=secret");
        Reject(() => SourceArchive.Manifest(source));
        File.Delete(Path.Combine(source, ".env.production"));

        var dotnet = Path.Combine(root, "dotnet");
        Write(dotnet, "App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        Write(dotnet, "App.cs", "// source");
        Write(dotnet, "obj/project.assets.json", "{\"version\":3}");
        Write(dotnet, "obj/project.nuget.cache", "{}");
        Write(dotnet, "obj/App.csproj.nuget.g.props", "<Project />");
        Write(dotnet, "obj/Release/net10.0/App.AssemblyInfo.cs", "// generated");
        Write(dotnet, "bin/Release/net10.0/App.dll", "generated binary");
        Write(dotnet, "bin/console", "source console");
        Write(dotnet, "obj/model.cs", "source model");
        Write(dotnet, "dist/app.js", "source distribution");
        var dotnetManifest = SourceArchive.Manifest(dotnet);
        Assert(dotnetManifest.Count == 5 && dotnetManifest.ContainsKey("obj/model.cs"), "Skip only recognized .NET outputs while preserving source");
        var rawDotnet = Path.Combine(root, "dotnet-with-outputs.zip");
        ZipFile.CreateFromDirectory(dotnet, rawDotnet);
        var importedDotnet = Path.Combine(root, "dotnet-import");
        SourceArchive.Extract(rawDotnet, importedDotnet);
        Assert(SourceArchive.Equal(dotnetManifest, SourceArchive.Manifest(importedDotnet)), "ZIP and folder .NET artifact policy agree");

        foreach (var names in new[] { new[] { "same.txt", "same.txt" }, new[] { "file", "file/child.txt" }, new[] { "A/a", "a/b" }, new[] { "normal.txt", "../outside.txt" } })
        {
            var bad = Path.Combine(root, "bad-" + Guid.NewGuid().ToString("N") + ".zip");
            Zip(bad, names);
            var destination = bad + ".extract";
            Reject(() => SourceArchive.Extract(bad, destination));
            Assert(!Directory.Exists(destination), "Invalid ZIP rejected before writing files");
        }
        var linkZip = Path.Combine(root, "link.zip");
        using (var archive = ZipFile.Open(linkZip, ZipArchiveMode.Create))
            archive.CreateEntry("link").ExternalAttributes = unchecked((int)0xA1FF0000);
        Reject(() => SourceArchive.Extract(linkZip, Path.Combine(root, "link-output")));
        var corrupt = Path.Combine(root, "corrupt.zip");
        using (var archive = ZipFile.Open(corrupt, ZipArchiveMode.Create))
        using (var output = new StreamWriter(archive.CreateEntry("data.txt", CompressionLevel.NoCompression).Open())) output.Write("known data");
        var corruptBytes = File.ReadAllBytes(corrupt);
        var payloadOffset = 30 + BitConverter.ToUInt16(corruptBytes, 26) + BitConverter.ToUInt16(corruptBytes, 28);
        corruptBytes[payloadOffset] ^= 1;
        File.WriteAllBytes(corrupt, corruptBytes);
        Reject(() => SourceArchive.Extract(corrupt, Path.Combine(root, "corrupt-output")));

        Assert(SourceArchive.ContainsUnchanged(copy, expected), "Original candidate files present");
        Write(copy, "bin/Release/result.txt", "test output");
        Assert(SourceArchive.ContainsUnchanged(copy, expected), "Extra test outputs tolerated");
        Write(copy, "obj/model.cs", "changed");
        Assert(!SourceArchive.ContainsUnchanged(copy, expected), "Changed candidate file detected");
        File.Delete(Path.Combine(copy, "obj/model.cs"));
        Assert(!SourceArchive.ContainsUnchanged(copy, expected), "Missing candidate file detected");
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(copy, "obj/model.cs"), Path.Combine(source, "obj/model.cs"));
            Reject(() => SourceArchive.ContainsUnchanged(copy, expected));
            File.Delete(Path.Combine(copy, "obj/model.cs"));
        }

        var original = new SortedDictionary<string, string>(StringComparer.Ordinal)
            { ["tests/test_case.py"] = "a", ["test/check.cs"] = "b", ["src/Project.Tests/check.cs"] = "c", ["app.cs"] = "d" };
        foreach (var injection in new[] { "tests/conftest.py", "test/Directory.Build.targets", "src/Project.Tests/Directory.Build.props" })
        {
            var changed = new SortedDictionary<string, string>(original, StringComparer.Ordinal) { [injection] = "skip-tests" };
            Assert(!SourceArchive.ProtectedUnchanged(original, changed), "Reject new configuration in existing test tree");
        }
        Assert(SourceArchive.ProtectedUnchanged(new(StringComparer.Ordinal) { ["app.cs"] = "a" }, new(StringComparer.Ordinal) { ["app.cs"] = "b", ["tests/new_test.cs"] = "c" }), "Allow initial tests for a new project");

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            var special = Path.Combine(root, "special-source"); Directory.CreateDirectory(special);
            var fifo = Path.Combine(special, "named-pipe");
            Assert(MakeFifo(fifo, 0x180) == 0, "Create a real Unix FIFO for the no-hang regression");
            RejectPromptly(() => SourceArchive.Hash(fifo));
            RejectPromptly(() => SourceArchive.Manifest(special));
            RejectPromptly(() => SourceArchive.Copy(special, Path.Combine(root, "fifo-copy")));
            RejectPromptly(() => SourceArchive.Package(special, Path.Combine(root, "fifo-source.zip")));
            RejectPromptly(() => SourceArchive.Extract(fifo, Path.Combine(root, "fifo-extract")));
            RejectPromptly(() => SourcePackage.IsStandardPackage(fifo));
            RejectPromptly(() => SourcePackage.Import(fifo, Path.Combine(root, "fifo-import")));
            RejectPromptly(() => SourcePackage.Package(special, Path.Combine(root, "fifo-standard.zip"),
                new PackageContext("4e4dc1c1f04f4d078dba38b14b530993", 1, 1, "0.2.1-rc.1.1")));
            RejectPromptly(() => WorkspaceIntegrity.Capture(special));
            Assert(!File.Exists(Path.Combine(root, "fifo-source.zip")) && !File.Exists(Path.Combine(root, "fifo-standard.zip")),
                "Nonseekable source cannot publish a partial source candidate");
            // Hashing also remains bounded for seekable streams whose length would exceed source/ZIP limits.
            var oversized = Path.Combine(root, "oversized");
            using (var file = File.Create(oversized)) file.SetLength(2L * 1024 * 1024 * 1024 + 513L * 1024 * 1024);
            RejectPromptly(() => SourceArchive.Hash(oversized));
            File.Delete(oversized);
        }

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Cancelled(() => SourceArchive.Manifest(source, cancellation.Token));
        Cancelled(() => SourceArchive.Hash(zip, cancellation.Token));
        Cancelled(() => SourceArchive.Copy(source, Path.Combine(root, "cancel-copy"), cancellation.Token));
        Cancelled(() => SourceArchive.Extract(zip, Path.Combine(root, "cancel-extract"), cancellation.Token));
        var cancelledZip = Path.Combine(root, "cancel-package.zip");
        Cancelled(() => SourceArchive.Package(source, cancelledZip, cancellation.Token));
        Assert(!File.Exists(cancelledZip), "Cancelled package is not published");
        Console.WriteLine("PASS: archive source preservation, scoped .NET outputs, template policy, safe publication, invalid ZIPs, FIFO/nonseekable source rejection, bounded hashing, candidate immutability, test injection guards, cancellation");
    }
}
