using System.Text.Json;
using DevDX.Core;

public static class RecoveryBoundaryRegression
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("Recovery boundary regression: " + message);
    }

    public static async Task Run(string root)
    {
        var scope = Path.Combine(root, "recovery-boundaries-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scope);
        try
        {
            var source = Path.Combine(scope, "source"); Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, "app.txt"), "original source");
            var originalManifest = SourceArchive.Manifest(source);
            var store = new JobStore(Path.Combine(scope, "store"));
            var config = new JobConfig("recovery boundaries", source, "0.2.0", "Implement the requested change",
                "fake", "fake", "fake", [], 5, 1);
            await DecisionReplay(store, config);
            await CancelledAttempt(store, config);
            await ReplacedBaseline(store, config, scope);
            await InconsistentAttempt(store, config);
            Check(SourceArchive.Equal(originalManifest, SourceArchive.Manifest(source)), "All boundary cases preserve the user's original source");
            Console.WriteLine("PASS: idempotent DECIDE recovery, cancellation before initial/retry checkpoints, atomic attempt identity, baseline-plus-sidecar replacement rejection and source preservation");
        }
        finally { Directory.Delete(scope, true); }
    }

    static async Task DecisionReplay(JobStore store, JobConfig config)
    {
        var id = store.Create(config);
        var agent = new BoundaryAgent { TestPassed = false };
        var engine = new Engine(store, _ => agent);
        // Throw only after SaveCheckpoint has committed FIX_REQUIRED. A real process loss in
        // this same boundary leaves the identical saved decision for the next process to resume.
        static void InterruptAfterDecision(string state)
        {
            if (state.StartsWith("FIX_REQUIRED", StringComparison.Ordinal))
                throw new IOException("Fixture interruption after committed decision");
        }
        await engine.Run(id, InterruptAfterDecision, CancellationToken.None);
        var first = store.Checkpoint(id)!;
        Check(first.Phase == "DECIDE" && first.Iteration == 1 && first.Repeats == 1 && agent.Develops == 1,
            "First interruption preserves one real candidate and one decision");
        Check(store.Recovery(id).CanResume, "Interrupted decision is resumable");
        await engine.Resume(id, InterruptAfterDecision, CancellationToken.None);
        var second = store.Checkpoint(id)!;
        Check(second.Iteration == 2 && second.Repeats == 2 && agent.Develops == 2 && agent.Tests == 2 && agent.Reviews == 2,
            "Replaying the first decision advances to a second real iteration without double counting");
        await engine.Resume(id, _ => { }, CancellationToken.None);
        var last = store.Checkpoint(id)!;
        Check(store.List().Single(row => row.Id == id).Status == "BLOCKED_STAGNATION" &&
            last.Iteration == 3 && last.Repeats == 3 && agent.Develops == 3 && agent.Tests == 3 && agent.Reviews == 3,
            "Three-iteration stagnation budget requires three actual development/test/review rounds");
        Check(Directory.GetFiles(store.JobPath(id), "candidate.json", SearchOption.AllDirectories).Length == 3,
            "Each real candidate retains one immutable evidence file");
    }

    static async Task CancelledAttempt(JobStore store, JobConfig config)
    {
        var fresh = store.Create(config);
        var freshAgent = new BoundaryAgent();
        var freshEngine = new Engine(store, _ => freshAgent);
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            await freshEngine.Run(fresh, _ => { }, cancelled.Token);
        }
        Check(store.List().Single(row => row.Id == fresh).Attempt == 0 && store.Checkpoint(fresh) is null,
            "Cancellation before first checkpoint does not publish an incomplete attempt");
        Check(freshAgent.Develops == 0 && freshAgent.Tests == 0 && freshAgent.Reviews == 0 && !store.Recovery(fresh).CanResume,
            "Pre-cancelled new job calls no agent and does not advertise a nonexistent checkpoint");
        await freshEngine.Run(fresh, _ => { }, CancellationToken.None);
        Check(store.List().Single(row => row.Id == fresh).Status == "APPROVAL_REQUIRED" &&
            store.List().Single(row => row.Id == fresh).Attempt == 1, "Fresh retry can complete the first committed attempt");

        var duringImport = store.Create(config);
        var importAgent = new BoundaryAgent();
        using (var cancelImport = new CancellationTokenSource())
        {
            await new Engine(store, _ => importAgent).Run(duringImport, state =>
            {
                if (state == "IMPORT") cancelImport.Cancel();
            }, cancelImport.Token);
        }
        Check(store.List().Single(row => row.Id == duringImport).Attempt == 0 && store.Checkpoint(duringImport) is null && importAgent.Develops == 0,
            "Cancellation during initial import also leaves attempt identity uncommitted");

        var paused = store.Create(config);
        var pauseAgent = new BoundaryAgent { PauseDevelop = true };
        var pauseEngine = new Engine(store, _ => pauseAgent);
        await pauseEngine.Run(paused, _ => { }, CancellationToken.None);
        var before = JsonSerializer.Serialize(store.Checkpoint(paused));
        Check(store.List().Single(row => row.Id == paused).Status == "PAUSED_QUOTA" && store.Checkpoint(paused)!.Attempt == 1,
            "Fixture has a resumable existing attempt");
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            await pauseEngine.Run(paused, _ => { }, cancelled.Token);
        }
        Check(store.List().Single(row => row.Id == paused).Attempt == 1 &&
            JsonSerializer.Serialize(store.Checkpoint(paused)) == before && pauseAgent.Develops == 1,
            "Cancelled baseline retry preserves both old checkpoint and matching attempt number");
        Check(store.Recovery(paused).CanResume, "Previously committed checkpoint remains resumable after cancelled retry");
        var resumed = new BoundaryAgent();
        await new Engine(store, _ => resumed).Resume(paused, _ => { }, CancellationToken.None);
        Check(store.List().Single(row => row.Id == paused).Status == "APPROVAL_REQUIRED" &&
            store.List().Single(row => row.Id == paused).Attempt == 1 && resumed.Inputs.SequenceEqual(new[]{"original source"}),
            "Resume reuses the committed attempt with clean baseline bytes, not partial developer output");
    }

    static async Task ReplacedBaseline(JobStore store, JobConfig config, string scope)
    {
        var id = store.Create(config with { MaxLoops = 1 });
        var agent = new BoundaryAgent { TestPassed = false };
        var factoryCalls = 0;
        var engine = new Engine(store, _ => { factoryCalls++; return agent; });
        await engine.Run(id, _ => { }, CancellationToken.None);
        var before = store.Checkpoint(id)!;
        var beforeJson = JsonSerializer.Serialize(before);
        var calls = (factoryCalls, agent.Develops, agent.Tests, agent.Reviews);
        var replacement = Path.Combine(scope, "replacement"); Directory.CreateDirectory(replacement);
        File.WriteAllText(Path.Combine(replacement, "app.txt"), "replacement baseline");
        var replacementZip = Path.Combine(scope, "replacement.zip");
        var replacementHash = SourceArchive.Package(replacement, replacementZip);
        Check(replacementHash != before.BaselineSha256, "Replacement differs from the persisted baseline");
        var baseline = Path.Combine(store.JobPath(id), "baseline.zip");
        File.Move(replacementZip, baseline, overwrite: true);
        File.WriteAllText(baseline + ".sha256", replacementHash);
        await engine.Run(id, _ => { }, CancellationToken.None);
        Check(store.List().Single(row => row.Id == id).Detail == "BASELINE_CHANGED" &&
            store.List().Single(row => row.Id == id).Attempt == before.Attempt,
            "New attempt rejects a replaced baseline even when its sidecar matches");
        Check(JsonSerializer.Serialize(store.Checkpoint(id)) == beforeJson &&
            calls == (factoryCalls, agent.Develops, agent.Tests, agent.Reviews),
            "Rejected baseline cannot overwrite checkpoint provenance or invoke any agent");
        await engine.Resume(id, _ => { }, CancellationToken.None);
        Check(store.List().Single(row => row.Id == id).Detail == "BASELINE_CHANGED" &&
            calls == (factoryCalls, agent.Develops, agent.Tests, agent.Reviews),
            "Resume also rejects replacement before any agent factory or call");
    }

    static async Task InconsistentAttempt(JobStore store, JobConfig config)
    {
        var id = store.Create(config);
        await new Engine(store, _ => new BoundaryAgent { PauseDevelop = true }).Run(id, _ => { }, CancellationToken.None);
        store.StartAttempt(id); // Simulate the inconsistent identity produced by the previous implementation.
        Check(!store.Recovery(id).CanResume, "Mismatched row/checkpoint identities cannot advertise resumability");
        var factoryCalled = false;
        var rejected = false;
        try
        {
            await new Engine(store, _ => { factoryCalled = true; return new BoundaryAgent(); })
                .Resume(id, _ => { }, CancellationToken.None);
        }
        catch (InvalidOperationException) { rejected = true; }
        Check(rejected && !factoryCalled, "Resume rejects inconsistent identity before constructing an agent");
    }

    sealed class BoundaryAgent : IAgents
    {
        public bool TestPassed { get; init; } = true;
        public bool PauseDevelop { get; init; }
        public int Develops, Tests, Reviews;
        public List<string> Inputs { get; } = [];
        public Task Develop(string workspace, string instruction, CancellationToken token)
        {
            Develops++; Inputs.Add(File.ReadAllText(Path.Combine(workspace, "app.txt")));
            File.WriteAllText(Path.Combine(workspace, "app.txt"), "candidate source");
            if (PauseDevelop) throw new AgentFailure("PAUSED_QUOTA");
            return Task.CompletedTask;
        }
        public Task<(bool Passed, string Evidence)> Test(string workspace, CancellationToken token)
        {
            Tests++; return Task.FromResult((TestPassed, TestPassed ? "test passed" : "test failed"));
        }
        public Task<Review> Review(string workspace, string instruction, string evidenceDirectory, CancellationToken token)
        {
            Reviews++; return Task.FromResult(new Review(true, []));
        }
    }
}
