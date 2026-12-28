using DevDX.Core;

public static class ProtectedModeRegression
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("Protected mode regression: " + message);
    }

    public static async Task Run(string root)
    {
        if (OperatingSystem.IsWindows())
        {
            Console.WriteLine("SKIP: protected Unix executable-mode checks (Windows package modes are normalized to 644)");
            return;
        }
        var scope = Path.Combine(root, "protected-modes"); Directory.CreateDirectory(scope);
        var source = Path.Combine(scope, "source"); Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "app.txt"), "source");
        foreach (var relative in new[] { "tests/check.sh", ".github/check.sh", "LICENSE", "AGENTS.md" })
        {
            var path = Path.Combine(source, relative); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "Preserved protected content\n");
            File.SetUnixFileMode(path, (UnixFileMode)0x1ED);
        }
        var store = new JobStore(Path.Combine(scope, "store"));
        var config = new JobConfig("protected modes", source, "0.2.1", "Implement app changes", "fake", "fake", "fake", [], 3, 1);
        JobRow Row(string id) => store.List().Single(row => row.Id == id);

        foreach (var relative in new[] { "tests/check.sh", ".github/check.sh", "LICENSE", "AGENTS.md" })
        {
            var agent = new ModeAgent { PathToChange = relative };
            var id = store.Create(config);
            await new Engine(store, _ => agent).Run(id, _ => { }, CancellationToken.None);
            Check(Row(id).Status == "BLOCKED_POLICY" && agent.Tests == 0 && agent.Reviews == 0,
                "Developer cannot remove protected executable mode: " + relative);
            Check(Directory.GetFiles(store.JobPath(id), "candidate.json", SearchOption.AllDirectories).Length == 0,
                "A protected mode violation cannot produce candidate evidence");
            Check(File.GetUnixFileMode(Path.Combine(source, relative)) == (UnixFileMode)0x1ED,
                "Original protected mode is untouched");
        }

        // Canonical 755 means that read/group differences normalized by packaging are not
        // mistaken for a removal of the portable executable contract.
        var normalize = new ModeAgent { PathToChange = "tests/check.sh", TargetMode = (UnixFileMode)0x1E8 };
        var normalizeId = store.Create(config);
        await new Engine(store, _ => normalize).Run(normalizeId, _ => { }, CancellationToken.None);
        Check(Row(normalizeId).Status == "APPROVAL_REQUIRED" && normalize.Tests == 1 && normalize.Reviews == 2,
            "Normalizable protected modes with execution retained still pass");

        var boundary = new ModeAgent { PathToChange = "tests/check.sh", TargetMode = (UnixFileMode)0x1ED };
        var boundaryId = store.Create(config);
        await new Engine(store, _ => boundary).Run(boundaryId, state =>
        {
            if (!OperatingSystem.IsWindows() && state.StartsWith("PACKAGE", StringComparison.Ordinal))
                File.SetUnixFileMode(boundary.ChangedPath!, (UnixFileMode)0x1A4);
        }, CancellationToken.None);
        Check(Row(boundaryId).Status == "FAILED" && Row(boundaryId).Detail == "SOURCE_CHANGED" && boundary.Tests == 0,
            "Mode changes after the policy check and before freezing cannot enter tests");

        var application = new ModeAgent { PathToChange = "app.txt", TargetMode = (UnixFileMode)0x1ED };
        var applicationId = store.Create(config);
        await new Engine(store, _ => application).Run(applicationId, _ => { }, CancellationToken.None);
        Check(Row(applicationId).Status == "APPROVAL_REQUIRED", "Developer may set executable mode on unprotected application source");

        // Initial test creation is allowed; once frozen, those tests become protected too.
        var newSource = Path.Combine(scope, "new-source"); Directory.CreateDirectory(newSource);
        File.WriteAllText(Path.Combine(newSource, "app.txt"), "source");
        var newlyCreated = new ModeAgent { CreateFirstIteration = true, PathToChange = "tests/new.sh" };
        var newlyCreatedId = store.Create(config with { Source = newSource });
        await new Engine(store, _ => newlyCreated).Run(newlyCreatedId, _ => { }, CancellationToken.None);
        Check(Row(newlyCreatedId).Status == "BLOCKED_POLICY" && newlyCreated.Develops == 2 && newlyCreated.Tests == 1 && newlyCreated.Reviews == 1,
            "Executable mode is also protected for a test first created in the prior candidate");
        Console.WriteLine("PASS: protected developer executable modes, original-source preservation, new-test mode continuity and canonical/unprotected mode controls");
    }

    sealed class ModeAgent : IAgents
    {
        public string PathToChange { get; init; } = "tests/check.sh";
        public UnixFileMode TargetMode { get; init; } = (UnixFileMode)0x1A4;
        public bool CreateFirstIteration { get; init; }
        public int Develops, Tests, Reviews;
        public string? ChangedPath { get; private set; }

        public Task Develop(string workspace, string instruction, CancellationToken token)
        {
            Develops++;
            File.WriteAllText(Path.Combine(workspace, "app.txt"), "requested application change");
            var target = Path.Combine(workspace, PathToChange);
            ChangedPath = target;
            if (CreateFirstIteration && Develops == 1)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllText(target, "#!/bin/sh\nexit 0\n");
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(target, (UnixFileMode)0x1ED);
            }
            else if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(target, TargetMode);
            return Task.CompletedTask;
        }

        public Task<(bool Passed, string Evidence)> Test(string workspace, CancellationToken token)
        {
            Tests++;
            return Task.FromResult((!CreateFirstIteration, CreateFirstIteration ? "first candidate test failed" : "fixture test passed"));
        }

        public Task<Review> Review(string workspace, string instruction, string evidenceDirectory, CancellationToken token)
        {
            Reviews++; return Task.FromResult(new Review(true, []));
        }
    }
}
