using DevDX.Core;
using System.Text.Json;

public static class EngineRegression
{
    static void Check(bool value, string message)
    {
        if (!value) throw new Exception("Engine regression: " + message);
    }

    static void RejectConfiguration(JobConfig config)
    {
        try { JobStore.Validate(config); }
        catch (ArgumentException) { return; }
        throw new Exception("Engine regression: invalid configuration was accepted");
    }

    public static async Task Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "devdx-engine-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "source");
            Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, "app.txt"), "original");
            var store = new JobStore(Path.Combine(root, "store"));
            var config = new JobConfig("regression", source, "0.1.1", "fix the application", "fake", "fake", "fake", [], 1, 1);
            JobRow Row(string id) => store.List().Single(row => row.Id == id);
            Candidate ReadCandidate(string id) => JsonSerializer.Deserialize<Candidate>(
                File.ReadAllText(Directory.GetFiles(store.JobPath(id), "candidate.json", SearchOption.AllDirectories).Single()))!;
            async Task<string> Execute(ScenarioAgent agent, CancellationToken token = default, JobConfig? cfg = null)
            {
                var id = store.Create(cfg ?? config);
                await new Engine(store, _ => agent).Run(id, _ => { }, token);
                return id;
            }

            // Reports may be generated, but tested source must stay identical to the frozen candidate.
            var changed = new ScenarioAgent { OnTest = w => File.WriteAllText(Path.Combine(w, "app.txt"), "changed during test") };
            var changedId = await Execute(changed);
            Check(Row(changedId).Status == "FAILED" && Row(changedId).Detail == "TEST_WORKSPACE_CHANGED", "mutating tests cannot approve a candidate");
            Check(changed.Reviews == 0, "mutated test source does not reach review");
            var deletedId = await Execute(new ScenarioAgent { OnTest = w => File.Delete(Path.Combine(w, "app.txt")) });
            Check(Row(deletedId).Status == "FAILED" && Row(deletedId).Detail == "TEST_WORKSPACE_CHANGED", "deleted candidate file is detected");
            // Permission-only changes can make a passing workspace differ from the delivered source.
            foreach (var stage in new[] { "test", "review", "final" })
            {
                string? changedFile = null;
                FileAttributes attributes = default;
                UnixFileMode mode = default;
                void ChangePermissions(string workspace)
                {
                    changedFile = Path.Combine(workspace, "app.txt");
                    attributes = File.GetAttributes(changedFile);
                    if (OperatingSystem.IsWindows()) File.SetAttributes(changedFile, attributes ^ FileAttributes.ReadOnly);
                    else { mode = File.GetUnixFileMode(changedFile); File.SetUnixFileMode(changedFile, mode ^ UnixFileMode.UserExecute); }
                }
                try
                {
                    var permissionId = await Execute(new ScenarioAgent
                    {
                        OnTest = w => { if (stage == "test") ChangePermissions(w); },
                        ReviewResult = (w, n) =>
                        {
                            if (stage == "review" && n == 1 || stage == "final" && n == 2) ChangePermissions(w);
                            return new(true, []);
                        }
                    });
                    Check(Row(permissionId).Status == "FAILED" && Row(permissionId).Detail == (stage == "test" ? "TEST_WORKSPACE_CHANGED" : "REVIEW_WORKSPACE_CHANGED"),
                        stage + " permission-only source mutation cannot approve a candidate");
                }
                finally
                {
                    if (changedFile is not null)
                    {
                        if (OperatingSystem.IsWindows()) File.SetAttributes(changedFile, attributes);
                        else File.SetUnixFileMode(changedFile, mode);
                    }
                }
            }
            var addedReviewOutput = await Execute(new ScenarioAgent { ReviewResult = (w, _) =>
            {
                Directory.CreateDirectory(Path.Combine(w, "node_modules"));
                File.WriteAllText(Path.Combine(w, "node_modules", "generated.txt"), "review must remain read-only");
                return new(true, []);
            }});
            Check(Row(addedReviewOutput).Status == "FAILED" && Row(addedReviewOutput).Detail == "REVIEW_WORKSPACE_CHANGED", "read-only review cannot hide writes in excluded paths");
            var outputsId = await Execute(new ScenarioAgent { OnTest = w =>
            {
                Directory.CreateDirectory(Path.Combine(w, "TestResults"));
                File.WriteAllText(Path.Combine(w, "TestResults", "result.txt"), "passed");
                Directory.CreateDirectory(Path.Combine(w, "bin"));
                File.WriteAllText(Path.Combine(w, "bin", "generated.txt"), "generated output");
            }});
            Check(Row(outputsId).Status == "APPROVAL_REQUIRED", "ordinary test output files are allowed");

            var failedTests = new ScenarioAgent { TestPassed = false };
            var failedId = await Execute(failedTests);
            Check(Row(failedId).Status == "BLOCKED_LIMIT" && failedTests.Reviews == 1, "clean review cannot override failed tests");
            Check(!ReadCandidate(failedId).TestPassed && ReadCandidate(failedId).FinalReview is null, "failed test evidence stays failed");
            var incomplete = new ScenarioAgent { ReviewResult = (_, _) => new Review(false, []) };
            var incompleteId = await Execute(incomplete);
            Check(Row(incompleteId).Status == "BLOCKED_LIMIT" && incomplete.Reviews == 1, "incomplete empty review is not approval");
            var finalBlocked = new ScenarioAgent { ReviewResult = (_, n) => n == 1 ? new Review(true, []) :
                new Review(true, [new Finding("P2", "Final review defect", "app.txt", "Final review still finds a defect")]) };
            var finalId = await Execute(finalBlocked);
            Check(Row(finalId).Status == "BLOCKED_LIMIT" && finalBlocked.Reviews == 2, "final-only finding blocks approval");
            Check(ReadCandidate(finalId).FinalReview!.Findings.Single().Severity == "P2", "final finding is retained in candidate evidence");

            var changedReviewId = await Execute(new ScenarioAgent { ReviewResult = (w, _) =>
            {
                File.WriteAllText(Path.Combine(w, "app.txt"), "changed during review");
                return new Review(true, []);
            }});
            Check(Row(changedReviewId).Status == "FAILED" && Row(changedReviewId).Detail == "REVIEW_WORKSPACE_CHANGED", "review source mutation is rejected");
            var tamperedArtifactId = await Execute(new ScenarioAgent { ReviewResult = (w, n) =>
            {
                if (n == 2) File.AppendAllText(Directory.GetFiles(Directory.GetParent(w)!.FullName, "Source_*.zip").Single(), "changed");
                return new Review(true, []);
            }});
            Check(Row(tamperedArtifactId).Status == "FAILED" && Row(tamperedArtifactId).Detail == "ARTIFACT_CHANGED", "artifact tampering after final review is rejected");

            using (var cancelFinal = new CancellationTokenSource())
            {
                var cancelled = new ScenarioAgent { ReviewResult = (_, n) =>
                {
                    if (n == 2) cancelFinal.Cancel();
                    return new Review(true, []);
                }};
                var id = await Execute(cancelled, cancelFinal.Token);
                Check(Row(id).Status == "PAUSED", "cancellation during final review wins over approval");
                Check(Directory.GetFiles(store.JobPath(id), "candidate.json", SearchOption.AllDirectories).Length == 0, "cancelled final review is not saved as a verified candidate");
            }
            using (var cancelDevelop = new CancellationTokenSource())
            {
                var cancelled = new ScenarioAgent { OnDevelop = (_, _) => { cancelDevelop.Cancel(); return Task.CompletedTask; } };
                var id = await Execute(cancelled, cancelDevelop.Token);
                Check(Row(id).Status == "PAUSED" && cancelled.Tests == 0, "cancellation after development stops before tests");
            }
            using (var cancelTest = new CancellationTokenSource())
            {
                var cancelled = new ScenarioAgent { OnTest = _ => cancelTest.Cancel() };
                var id = await Execute(cancelled, cancelTest.Token);
                Check(Row(id).Status == "PAUSED" && cancelled.Reviews == 0, "cancellation after tests stops before reviews");
            }

            // Retry uses the archive even if the user's original source has changed in the meantime.
            var retryId = await Execute(new ScenarioAgent { TestPassed = false });
            File.WriteAllText(Path.Combine(source, "app.txt"), "external edit after first attempt");
            var retry = new ScenarioAgent();
            await new Engine(store, _ => retry).Run(retryId, _ => { }, CancellationToken.None);
            Check(Row(retryId).Status == "APPROVAL_REQUIRED" && Row(retryId).Attempt == 2, "retry completes in a new attempt");
            Check(retry.InputBeforeDevelop == "original", "retry imports the preserved original baseline");
            Check(File.ReadAllText(Path.Combine(source, "app.txt")) == "external edit after first attempt", "retry does not edit original source");
            File.WriteAllText(Path.Combine(source, "app.txt"), "original");

            var corruptId = await Execute(new ScenarioAgent { TestPassed = false });
            File.AppendAllText(Path.Combine(store.JobPath(corruptId), "baseline.zip"), "changed");
            var corruptRetry = new ScenarioAgent();
            await new Engine(store, _ => corruptRetry).Run(corruptId, _ => { }, CancellationToken.None);
            Check(Row(corruptId).Status == "FAILED" && corruptRetry.Develops == 0, "corrupt baseline cannot reach the developer");

            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var blockedAgent = new ScenarioAgent { OnDevelop = async (_, t) =>
            {
                entered.TrySetResult(true);
                await release.Task.WaitAsync(t);
            }};
            var concurrentId = store.Create(config);
            var otherId = store.Create(config with { Name = "second job" });
            var first = new Engine(store, _ => blockedAgent).Run(concurrentId, _ => { }, CancellationToken.None);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                var rejected = false;
                try { await new Engine(new JobStore(store.Root), _ => new ScenarioAgent()).Run(concurrentId, _ => { }, CancellationToken.None); }
                catch (AgentFailure e) when (e.Code == "RUNNER_BUSY") { rejected = true; }
                Check(rejected, "concurrent execution of the same job is rejected");
                Check(Row(concurrentId).Attempt == 1, "duplicate execution cannot increment attempt");
                var originalStatus = Row(concurrentId);
                Check(new JobStore(store.Root).RecoverInterrupted() == 0 && Row(concurrentId) == originalStatus,
                    "startup recovery in another GUI cannot pause a live runner");
                var secondAgent = new ScenarioAgent();
                var secondRejected = false;
                try { await new Engine(new JobStore(store.Root), _ => secondAgent).Run(otherId, _ => { }, CancellationToken.None); }
                catch (AgentFailure e) when (e.Code == "RUNNER_BUSY") { secondRejected = true; }
                Check(secondRejected && secondAgent.Develops == 0, "another job cannot start while the store runner is occupied");
                Check(Row(otherId).Status == "DRAFT" && Row(otherId).Attempt == 0, "busy runner leaves the second job unchanged");
                Check(Row(concurrentId) == originalStatus, "rejected second job leaves the active job unchanged");
            }
            finally
            {
                release.TrySetResult(true);
                await first;
            }
            Check(Row(concurrentId).Status == "APPROVAL_REQUIRED", "first concurrent job finishes normally");
            await new Engine(new JobStore(store.Root), _ => new ScenarioAgent()).Run(otherId, _ => { }, CancellationToken.None);
            Check(Row(otherId).Status == "APPROVAL_REQUIRED" && Row(otherId).Attempt == 1, "store runner lease is released after completion");
            var terminalRejected = false;
            try { await new Engine(store, _ => new ScenarioAgent()).Run(concurrentId, _ => { }, CancellationToken.None); }
            catch (InvalidOperationException) { terminalRejected = true; }
            Check(terminalRejected && Row(concurrentId).Attempt == 1, "approved candidate cannot be rerun in place");

            var stagnant = new ScenarioAgent { TestPassed = false };
            var stagnantId = await Execute(stagnant, cfg: config with { MaxLoops = 5 });
            Check(Row(stagnantId).Status == "BLOCKED_STAGNATION" && stagnant.Develops == 3, "identical blocking evidence stops after three loops");

            JobStore.Validate(config);
            RejectConfiguration(config with { Version = "0.1.1\n" });
            RejectConfiguration(config with { Version = null! });
            RejectConfiguration(config with { Source = null! });
            RejectConfiguration(config with { TestExe = "" });
            RejectConfiguration(config with { TestArgs = ["test\0argument"] });
            RejectConfiguration(config with { CodexModel = "model\noption" });
            RejectConfiguration(config with { Name = "name\nsecond line" });
            Console.WriteLine("PASS: engine regression gates, test-source integrity, cancellation boundaries, immutable baseline retry, concurrent lease and strict configuration");
        }
        finally { Directory.Delete(root, true); }
    }

    sealed class ScenarioAgent : IAgents
    {
        public bool TestPassed { get; init; } = true;
        public Func<string, CancellationToken, Task>? OnDevelop { get; init; }
        public Action<string>? OnTest { get; init; }
        public Func<string, int, Review>? ReviewResult { get; init; }
        public int Develops { get; private set; }
        public int Tests { get; private set; }
        public int Reviews { get; private set; }
        public string? InputBeforeDevelop { get; private set; }
        public async Task Develop(string workspace, string instruction, CancellationToken token)
        {
            Develops++;
            InputBeforeDevelop = File.ReadAllText(Path.Combine(workspace, "app.txt"));
            File.WriteAllText(Path.Combine(workspace, "app.txt"), "candidate");
            if (OnDevelop is not null) await OnDevelop(workspace, token);
        }
        public Task<(bool Passed, string Evidence)> Test(string workspace, CancellationToken token)
        {
            Tests++;
            OnTest?.Invoke(workspace);
            return Task.FromResult((TestPassed, TestPassed ? "test passed" : "test failed"));
        }
        public Task<Review> Review(string workspace, string instruction, string evidenceDirectory, CancellationToken token)
        {
            Reviews++;
            return Task.FromResult(ReviewResult?.Invoke(workspace, Reviews) ?? new Review(true, []));
        }
    }
}
