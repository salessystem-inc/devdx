using DevDX.Core;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;

public static class RealBuildRegression
{
    static void Check(bool value, string message)
    {
        if (!value) throw new Exception("Real build regression: " + message);
    }

    static string DotNet()
    {
        var name = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        var configured = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(Path.Combine(configured, name)))
            return Path.GetFullPath(Path.Combine(configured, name));
        var runtime = new DirectoryInfo(RuntimeEnvironment.GetRuntimeDirectory());
        var installation = runtime.Parent?.Parent?.Parent;
        if (installation is not null && File.Exists(Path.Combine(installation.FullName, name)))
            return Path.Combine(installation.FullName, name);
        throw new Exception("Real build regression requires the .NET 10 SDK; set DOTNET_ROOT");
    }

    public static async Task Run(string parent)
    {
        var root = Path.Combine(parent, "real-build");
        var source = Path.Combine(root, "source");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "BuildProbe.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
              </PropertyGroup>
            </Project>
            """);
        // No packages or remote feeds are needed for this real compiler/runtime test.
        File.WriteAllText(Path.Combine(source, "NuGet.Config"), "<configuration><packageSources><clear /></packageSources></configuration>");
        File.WriteAllText(Path.Combine(source, "Program.cs"), "Console.WriteLine(Logic.Value); return Logic.Value == 42 ? 0 : 1;\n");
        const string original = "public static class Logic { public const int Value = 41; }\n";
        File.WriteAllText(Path.Combine(source, "Logic.cs"), original);
        foreach (var directory in new[] { "bin", "obj", "dist" }) Directory.CreateDirectory(Path.Combine(source, directory));
        File.WriteAllText(Path.Combine(source, "bin", "console"), "handwritten console source\n");
        File.WriteAllText(Path.Combine(source, "obj", "handwritten.txt"), "handwritten source\n");
        File.WriteAllText(Path.Combine(source, "dist", "keep.txt"), "distribution source\n");
        var originalManifest = SourceArchive.Manifest(source);
        var dotnet = DotNet();
        var store = new JobStore(Path.Combine(root, "store"));
        var config = new JobConfig("real .NET build", source, "0.1.1", "Change Logic.Value to 42", "fake", "fake", dotnet, ["run"], 1, 2);
        var id = store.Create(config);
        var agent = new BuildAgent(dotnet);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        await new Engine(store, _ => agent).Run(id, _ => { }, timeout.Token);
        var result = store.List().Single(row => row.Id == id);
        Check(result.Status == "APPROVAL_REQUIRED", $"expected approval, got {result.Status}: {result.Detail}; {agent.Diagnostics}");
        Check(agent.Develops == 1 && agent.Tests == 1 && agent.Reviews == 2, "one build, one execution, independent review and final review");
        Check(agent.DeveloperAssets is not null && agent.TestAssets is not null && agent.DeveloperAssets != agent.TestAssets,
            "restore generated different absolute project paths in the developer and test clones");
        var candidatePath = Directory.GetFiles(store.JobPath(id), "candidate.json", SearchOption.AllDirectories).Single();
        var candidate = JsonSerializer.Deserialize<Candidate>(File.ReadAllText(candidatePath))!;
        Check(candidate.TestPassed && SourceArchive.Hash(candidate.Zip) == candidate.Sha256, "passing test applies to intact candidate archive");
        using (var archive = ZipFile.OpenRead(candidate.Zip))
        {
            var names = archive.Entries.Select(entry => entry.FullName).ToHashSet(StringComparer.Ordinal);
            var metadata = new[] { "README.txt", "package.json", "SOURCE_MANIFEST.sha256", "SOURCE_TREE.txt", "SOURCE_MODES.txt" }.Select(name => SourcePackage.MetadataDirectory + "/" + name);
            Check(names.SetEquals(originalManifest.Keys.Concat(metadata)), "candidate contains every source file, exactly five metadata files and no generated outputs");
            var receipt = SourcePackage.Verify(candidate.Zip);
            Check(receipt.SourceSha256 == candidate.SourceSha256 && receipt.Context.JobId == id, "standard package provenance matches candidate report");
            Check(!names.Any(name => name.StartsWith("bin/Release/", StringComparison.Ordinal) || name.StartsWith("obj/Release/", StringComparison.Ordinal)), "compiled outputs excluded");
            Check(names.Contains("bin/console") && names.Contains("obj/handwritten.txt") && names.Contains("dist/keep.txt"), "handwritten bin/obj/dist files retained");
            using var logic = new StreamReader(archive.GetEntry("Logic.cs")!.Open());
            Check(logic.ReadToEnd().Contains("Value = 42", StringComparison.Ordinal), "candidate contains the implemented change");
        }
        Check(SourceArchive.Equal(originalManifest, SourceArchive.Manifest(source)), "original source is untouched by development and testing");
        Console.WriteLine("PASS: real .NET build, generated output exclusion, test-clone restore/run, immutable candidate, original-source isolation");
    }

    sealed class BuildAgent(string dotnet) : IAgents
    {
        public int Develops { get; private set; }
        public int Tests { get; private set; }
        public int Reviews { get; private set; }
        public string? DeveloperAssets { get; private set; }
        public string? TestAssets { get; private set; }
        public string Diagnostics { get; private set; } = "";

        public async Task Develop(string workspace, string instruction, CancellationToken token)
        {
            Develops++;
            File.WriteAllText(Path.Combine(workspace, "Logic.cs"), "public static class Logic { public const int Value = 42; }\n");
            var result = await ProcessRunner.Run(dotnet, ["build", "BuildProbe.csproj", "--configuration", "Release", "--nologo", "--disable-build-servers"], workspace, 2, token);
            Diagnostics = result.Output + result.Error;
            Check(result.ExitCode == 0, "developer compiler failed: " + Diagnostics);
            DeveloperAssets = File.ReadAllText(Path.Combine(workspace, "obj", "project.assets.json"));
            Check(File.Exists(Path.Combine(workspace, "bin", "Release", "net10.0", "BuildProbe.dll")), "real developer build created an assembly");
        }

        public async Task<(bool Passed, string Evidence)> Test(string workspace, CancellationToken token)
        {
            Tests++;
            Check(!File.Exists(Path.Combine(workspace, "obj", "project.assets.json")), "candidate excludes developer restore artifacts before test");
            var result = await ProcessRunner.Run(dotnet, ["run", "--project", "BuildProbe.csproj", "--configuration", "Release", "--no-launch-profile", "--disable-build-servers"], workspace, 2, token);
            Diagnostics = result.Output + result.Error;
            TestAssets = File.ReadAllText(Path.Combine(workspace, "obj", "project.assets.json"));
            var passed = result.ExitCode == 0 && result.Output.Split('\n').Any(line => line.Trim() == "42");
            return (passed, "Real dotnet run exit code: " + result.ExitCode);
        }

        public Task<Review> Review(string workspace, string instruction, string evidenceDirectory, CancellationToken token)
        {
            Reviews++;
            return Task.FromResult(new Review(true, []));
        }
    }
}
