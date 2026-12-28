using System.Reflection;
using System.Text;
using DevDX.Core;

public static class EngineProbeRegression
{
    static string Exe => Path.ChangeExtension(Assembly.GetExecutingAssembly().Location, OperatingSystem.IsWindows() ? ".exe" : null);
    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("Engine probe regression: " + message);
    }

    // Only the explicit fixture model is intercepted; login calls use ProviderRegression.
    public static async Task<bool> TryRunFixture(string[] args)
    {
        var answerIndex = Array.IndexOf(args, "--output-last-message");
        var clean = args.Contains("devdx-engine-probe-clean");
        var repair = args.Contains("devdx-engine-probe-repair");
        if (answerIndex < 0 || !clean && !repair) return false;
        _ = await Console.In.ReadToEndAsync();
        var report = repair
            ? "{\"complete\":true,\"findings\":[{\"id\":\"\",\"severity\":\"P2\",\"title\":\"Repair required\",\"path\":\"app.txt\",\"evidence\":\"The requested output remains missing.\"}],\"resolved\":[]}"
            : "{\"complete\":true,\"findings\":[],\"resolved\":[]}";
        File.WriteAllText(args[answerIndex + 1], report, new UTF8Encoding(false));
        return true;
    }

    public static async Task Run(string root)
    {
        var scope = Path.Combine(root, "engine-probes"); Directory.CreateDirectory(scope);
        var source = Path.Combine(scope, "source"); Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "app.txt"), "original");
        var store = new JobStore(Path.Combine(scope, "store"));
        JobRow Row(string id) => store.List().Single(row => row.Id == id);
        var config = new JobConfig("resumed provider requirements", source, "0.2.1", "Implement app changes",
            Path.Combine(scope, "missing-developer.exe"), Exe, Exe, ["--process-fixture", "utf8"], 3, 1,
            CodexModel: "devdx-engine-probe-clean");

        foreach (var phase in new[] { "LOCAL_VERIFY", "REVIEW", "FINAL_REVIEW", "DECIDE" })
        {
            var cfg = phase == "LOCAL_VERIFY" ? config : config with { TestExe = Path.Combine(scope, "missing-completed-test.exe") };
            var id = store.Create(cfg);
            var initial = new PausingAgent(phase);
            await new Engine(store, _ => initial).Run(id, state =>
            {
                if (phase == "DECIDE" && state.StartsWith("DECIDE", StringComparison.Ordinal))
                    throw new IOException("Fixture interruption after committed final review");
            }, CancellationToken.None);
            var before = store.Checkpoint(id)!;
            Check(before.Phase == phase && store.Recovery(id).CanResume, "Checkpoint prepared at " + phase);
            await new Engine(new JobStore(store.Root)).Resume(id, _ => { }, CancellationToken.None);
            Check(Row(id).Status == "APPROVAL_REQUIRED" && Row(id).Attempt == 1,
                "Resume completes without unavailable completed-stage executables at " + phase + ": " + Row(id));
            var probeLog = Path.Combine(store.JobPath(id), "probe-called.txt");
            if (phase == "DECIDE") Check(!File.Exists(probeLog), "Completed decision needs no provider login");
            else Check(File.ReadAllLines(probeLog).SequenceEqual(new[] { "reviewer" }), "Only reviewer login is needed at " + phase);
            Check(Directory.GetFiles(store.JobPath(id), "answer.json", SearchOption.AllDirectories).Length ==
                (phase == "DECIDE" ? 0 : phase == "FINAL_REVIEW" ? 1 : 2), "Only unfinished review calls run at " + phase);
        }

        // Skipping completed providers must not let a later repair run without its full preflight.
        foreach (var phase in new[] { "REVIEW", "DECIDE" })
        {
            var id = store.Create(config with { CodexModel = "devdx-engine-probe-repair" });
            await new Engine(store, _ => new PausingAgent(phase, failTest: phase == "DECIDE")).Run(id, state =>
            {
                if (phase == "DECIDE" && state.StartsWith("DECIDE", StringComparison.Ordinal))
                    throw new IOException("Fixture interruption before failed-test decision");
            }, CancellationToken.None);
            Check(store.Checkpoint(id)!.Phase == phase, "Repair fixture checkpoint at " + phase);
            await new Engine(store).Resume(id, _ => { }, CancellationToken.None);
            Check(Row(id).Status == "FAILED" && Row(id).Detail == "EXECUTABLE_REQUIRED" && store.Checkpoint(id)!.Phase == "DEVELOP",
                "A repair after " + phase + " requires the missing developer before it can run");
            Check(store.Checkpoint(id)!.Iteration == 2 && Directory.GetFiles(store.JobPath(id), "received-developer.txt", SearchOption.AllDirectories).Length == 0,
                "Incomplete development preflight makes no developer call");
            var probeLog = Path.Combine(store.JobPath(id), "probe-called.txt");
            if (phase == "DECIDE") Check(!File.Exists(probeLog), "Invalid full preflight fails before any login call");
            else Check(File.ReadAllLines(probeLog).SequenceEqual(new[] { "reviewer" }), "Prior reviewer login does not stand in for development preflight");
        }
        Check(File.ReadAllText(Path.Combine(source, "app.txt")) == "original", "Original source is unchanged across recovery preflights");
        Console.WriteLine("PASS: native CLI recovery probes only unfinished stages, decision replay makes no provider call and repair re-entry requires complete preflight");
    }

    sealed class PausingAgent(string phase, bool failTest = false) : IAgents
    {
        int reviews;
        public Task Develop(string workspace, string instruction, CancellationToken token) => Task.CompletedTask;
        public Task<(bool Passed, string Evidence)> Test(string workspace, CancellationToken token)
        {
            if (phase == "LOCAL_VERIFY") throw new AgentFailure("PAUSED_QUOTA");
            return Task.FromResult((!failTest, failTest ? "fixture failure" : "fixture passed"));
        }
        public Task<Review> Review(string workspace, string instruction, string evidenceDirectory, CancellationToken token)
        {
            reviews++;
            if (phase == "REVIEW" || phase == "FINAL_REVIEW" && reviews == 2) throw new AgentFailure("PAUSED_QUOTA");
            return Task.FromResult(new Review(true, []));
        }
    }
}
