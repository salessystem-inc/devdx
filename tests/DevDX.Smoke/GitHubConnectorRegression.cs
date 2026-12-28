using DevDX.Core;
using System.Text;

public static partial class GitHubConnectorRegression
{
    static void Check(bool value, string message)
    {
        if (!value) throw new Exception("GitHub connector regression: " + message);
    }
    static async Task Reject(Func<Task> action, string message)
    {
        try { await action(); }
        catch (AgentFailure) { return; }
        catch (InvalidDataException) { return; }
        catch (GitHubApiException) { return; }
        throw new Exception("GitHub connector regression: accepted " + message);
    }
    public static async Task Run(string parent)
    {
        var root = Path.Combine(parent, "github-connector-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await ValidCandidate(root);
            await BaselineRefusal(root);
            await RequiredJobGates(root);
            await RunIdentityGates(root);
            await NewerRunAndAttempt(root);
            await Pages(root);
            await LostResponses(root);
            await FinalVerification(root);
            Console.WriteLine("PASS: GitHub REST fixture, exact source commit, baseline refusal, required matrix jobs, run identity, latest attempts, pagination, mutation reconciliation and final revalidation");
        }
        finally { Directory.Delete(root, true); }
    }
    static async Task ValidCandidate(string root)
    {
        using var f = new Fixture(root);
        var candidate = await f.Prepare();
        Check(candidate.Repository == Fixture.Repository && candidate.BaseSha == f.Api.BaseSha, "candidate binds repository and baseline commit");
        Check(candidate.Branch.StartsWith("devdx/", StringComparison.Ordinal) && candidate.CommitSha != f.Api.BaseSha, "dedicated branch and new commit");
        Check(f.Api.RefWrites == 0 && f.Api.PrWrites == 0 && f.Api.DispatchWrites == 0, "prepare creates only unattached Git objects");
        var tree = f.Api.Trees[candidate.TreeSha];
        Check(tree.Single(x => x.Path == "app.txt").Sha == FakeApi.BlobSha(Encoding.UTF8.GetBytes("candidate source\n")), "exact candidate blob bytes");
        Check(tree.Any(x => x.Path == ".github/workflows/ci.yml"), "existing workflow survives construction");
        Check(!tree.Any(x => x.Path.StartsWith(".devdx-package/", StringComparison.Ordinal)), "ZIP envelope is not source");
        f.Api.AddRun(candidate);
        var result = await f.Publish(candidate);
        Check(result.Passed && result.CommitSha == candidate.CommitSha && result.RunAttempt == 1, "successful candidate CI evidence");
        Check(f.Api.RefWrites == 1 && f.Api.PrWrites == 1 && f.Api.DispatchWrites == 0, "one branch and PR, no push-event dispatch");
        Check(f.Persisted?.PullRequestNumber is > 0 && f.Persisted.RunId == result.RunId, "PR and run identities persisted");
        Check(f.Api.DurableIntents, "side effects have durable intent before request");
        await f.Projects.VerifyCandidate(f.Options, f.Persisted!, f.CandidateDirectory, CancellationToken.None);
        await f.Projects.VerifyEvidence(f.Options, f.Persisted!, result, CancellationToken.None);
        Check(File.ReadAllText(Path.Combine(f.BaselineDirectory, "app.txt")) == "original source\n", "original baseline preserved");
    }
    static async Task BaselineRefusal(string root)
    {
        foreach (var mutation in new[] { "different-content", "missing-file", "extra-file", "truncated-tree", "symbolic-link", "submodule" })
        {
            using var f = new Fixture(root);
            if (mutation == "different-content") File.WriteAllText(Path.Combine(f.BaselineDirectory, "app.txt"), "unrelated project");
            if (mutation == "missing-file") File.Delete(Path.Combine(f.BaselineDirectory, "app.txt"));
            if (mutation == "extra-file") File.WriteAllText(Path.Combine(f.BaselineDirectory, "extra.txt"), "not in selected repository");
            if (mutation == "truncated-tree") f.Api.Truncated = true;
            if (mutation is "symbolic-link" or "submodule")
            {
                var entries = f.Api.Trees[f.Api.BaseTree].ToArray();
                entries[0] = entries[0] with { Mode = mutation == "symbolic-link" ? "120000" : "160000", Type = mutation == "submodule" ? "commit" : "blob" };
                f.Api.Trees[f.Api.BaseTree] = entries;
            }
            await Reject(async () => { await f.Prepare(); }, "baseline " + mutation);
            Check(f.Api.RefWrites == 0 && f.Api.PrWrites == 0 && f.Api.DispatchWrites == 0, "invalid baseline cannot publish: " + mutation);
        }
        if (!OperatingSystem.IsWindows())
        {
            using var f = new Fixture(root);
            File.SetUnixFileMode(Path.Combine(f.BaselineDirectory, "app.txt"), (UnixFileMode)0x1ED);
            await Reject(async () => { await f.Prepare(); }, "baseline executable-bit mismatch");
            Check(f.Api.RefWrites == 0, "mode mismatch rejected before publication");
        }
    }
    static async Task RequiredJobGates(string root)
    {
        foreach (var scenario in new[] { "failure", "cancelled", "skipped", "neutral", "missing", "duplicate", "wrong-attempt", "wrong-head" })
        {
            using var f = new Fixture(root);
            var candidate = await f.Prepare(); var run = f.Api.AddRun(candidate); var first = run.Jobs[0];
            if (scenario is "failure" or "cancelled" or "skipped" or "neutral")
            {
                run.Jobs[0] = first with { Conclusion = scenario };
                if (scenario is "failure" or "cancelled") run.Conclusion = scenario;
            }
            if (scenario == "missing") run.Jobs.RemoveAt(0);
            if (scenario == "duplicate") run.Jobs.Add(first with { Id = 9009 });
            if (scenario == "wrong-attempt") run.Jobs[0] = first with { Attempt = 9 };
            if (scenario == "wrong-head") run.Jobs[0] = first with { HeadSha = new string('e', 40) };
            try { Check(!(await f.Publish(candidate)).Passed, "nonpassing job cannot pass: " + scenario); }
            catch (AgentFailure) { }
            catch (InvalidDataException) { }
        }
    }
    static async Task RunIdentityGates(string root)
    {
        foreach (var scenario in new[] { "wrong-head", "wrong-branch", "wrong-repo", "wrong-workflow", "wrong-path", "wrong-event" })
        {
            using var f = new Fixture(root);
            var candidate = await f.Prepare(); var run = f.Api.AddRun(candidate);
            switch (scenario)
            {
                case "wrong-head": run.HeadSha = new string('e', 40); break;
                case "wrong-branch": run.Branch = "main"; break;
                case "wrong-repo": run.Repository = "unrelated/repository"; break;
                case "wrong-workflow": run.WorkflowId++; break;
                case "wrong-path": run.Path = ".github/workflows/untrusted.yml"; break;
                case "wrong-event": run.Event = "pull_request"; break;
            }
            using var stop = new CancellationTokenSource();
            var projects = new GitHubProjects(f.Api, (_, token) => { stop.Cancel(); token.ThrowIfCancellationRequested(); return Task.CompletedTask; });
            try { Check(!(await projects.PublishAndVerify(f.Options, candidate, f.Save, stop.Token)).Passed, "mismatched run cannot pass: " + scenario); }
            catch (AgentFailure) { }
            catch (InvalidDataException) { }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }
    static async Task NewerRunAndAttempt(string root)
    {
        using (var f = new Fixture(root))
        {
            var candidate = await f.Prepare(); f.Api.AddRun(candidate, id: 7001, number: 10);
            var latest = f.Api.AddRun(candidate, id: 7002, number: 11); latest.Conclusion = "failure";
            latest.Jobs[0] = latest.Jobs[0] with { Conclusion = "failure" };
            var result = await f.Publish(candidate);
            Check(!result.Passed && result.RunId == latest.Id, "newest failure blocks old success");
        }
        using (var f = new Fixture(root))
        {
            var candidate = await f.Prepare(); f.Api.AddRun(candidate, attempt: 2);
            var result = await f.Publish(candidate);
            Check(result.Passed && result.RunAttempt == 2 && f.Api.JobRequests.All(x => x.Attempt == 2), "jobs from latest run attempt only");
        }
        using (var f = new Fixture(root))
        {
            var candidate = await f.Prepare(); f.Api.AddRun(candidate, id: 7001, number: 10);
            var newest = f.Api.AddRun(candidate, id: 7002, number: 11);
            var accepted = await f.Publish(candidate);
            Check(accepted.RunId == newest.Id, "fixture selected newer run before deletion");
            f.Api.Runs.Remove(newest);
            await Reject(async () => { await f.Publish(f.Persisted!); }, "fallback to older green run after newer run is deleted");
        }
        using (var f = new Fixture(root))
        {
            var candidate = await f.Prepare(); f.Api.AddRun(candidate);
            var pending = f.Api.AddRun(candidate, id: 7002, number: 2); pending.Status = "queued"; pending.Conclusion = "";
            using var stop = new CancellationTokenSource();
            var projects = new GitHubProjects(f.Api, (_, token) => { stop.Cancel(); token.ThrowIfCancellationRequested(); return Task.CompletedTask; });
            var blocked = false;
            try { await projects.PublishAndVerify(f.Options, candidate, f.Save, stop.Token); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { blocked = true; }
            catch (AgentFailure) { blocked = true; }
            Check(blocked && f.Persisted?.RunId == pending.Id, "new pending run is retained and blocks reuse of old success");
        }
    }
    static async Task Pages(string root)
    {
        using var f = new Fixture(root);
        var candidate = await f.Prepare(); var run = f.Api.AddRun(candidate); run.Jobs.Clear();
        for (var i = 0; i < 100; i++) run.Jobs.Add(new(10000 + i, "optional " + i, "completed", "success", 1, candidate.CommitSha));
        run.Jobs.Add(new(20001, f.Options.RequiredJobs[0], "completed", "success", 1, candidate.CommitSha));
        run.Jobs.Add(new(20002, f.Options.RequiredJobs[1], "completed", "success", 1, candidate.CommitSha));
        var result = await f.Publish(candidate);
        Check(result.Passed && f.Api.JobRequests.Any(x => x.Page == 2), "required jobs on page two are verified");
    }
    static async Task LostResponses(string root)
    {
        foreach (var operation in new[] { "branch", "pr" })
        {
            using var f = new Fixture(root);
            var candidate = await f.Prepare(); f.Api.AddRun(candidate);
            if (operation == "branch") f.Api.LoseRefResponse = true; else f.Api.LosePrResponse = true;
            GitHubCiEvidence? result = null;
            try { result = await f.Publish(candidate); } catch (AgentFailure) { } catch (GitHubApiException) { }
            if (result is null) result = await f.Publish(f.Persisted ?? candidate);
            Check(result.Passed && f.Api.RefWrites == 1 && f.Api.PrWrites == 1, "lost " + operation + " response reconciles without duplicate");
        }
        using (var f = new Fixture(root, "workflow_dispatch"))
        {
            var candidate = await f.Prepare(); f.Api.LoseDispatchResponse = true; f.Api.RunOnDispatch = candidate;
            GitHubCiEvidence? result = null;
            try { result = await f.Publish(candidate); } catch (AgentFailure) { } catch (GitHubApiException) { }
            if (result is null) result = await f.Publish(f.Persisted ?? candidate);
            Check(result.Passed && f.Api.DispatchWrites == 1, "lost dispatch with matching run is not redispatched");
        }
        using (var f = new Fixture(root, "workflow_dispatch"))
        {
            var candidate = await f.Prepare(); f.Api.LoseDispatchResponse = true;
            try { await f.Publish(candidate); } catch (AgentFailure) { } catch (GitHubApiException) { }
            using var stop = new CancellationTokenSource();
            var projects = new GitHubProjects(f.Api, (_, token) => { stop.Cancel(); token.ThrowIfCancellationRequested(); return Task.CompletedTask; });
            try { await projects.PublishAndVerify(f.Options, f.Persisted ?? candidate, f.Save, stop.Token); }
            catch (AgentFailure) { } catch (GitHubApiException) { } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            Check(f.Api.DispatchWrites == 1, "uncertain dispatch without visible run is never replayed");
        }
    }
    static async Task FinalVerification(string root)
    {
        using (var f = new Fixture(root))
        {
            var candidate = await f.Prepare(); f.Api.AddRun(candidate); var evidence = await f.Publish(candidate);
            f.Api.AfterJobsResponse = () =>
            {
                var newer = f.Api.AddRun(candidate, id: 7002, number: 2); newer.Conclusion = "failure";
                newer.Jobs[0] = newer.Jobs[0] with { Conclusion = "failure" };
            };
            await Reject(() => f.Projects.VerifyEvidence(f.Options, f.Persisted!, evidence, CancellationToken.None),
                "new run created during final evidence refresh");
        }
        using (var f = new Fixture(root))
        {
            var candidate = await f.Prepare(); var run = f.Api.AddRun(candidate); var evidence = await f.Publish(candidate);
            run.Attempt = 2; run.Conclusion = "failure"; run.Jobs[0] = run.Jobs[0] with { Attempt = 2, Conclusion = "failure" };
            await Reject(() => f.Projects.VerifyEvidence(f.Options, f.Persisted!, evidence, CancellationToken.None), "stale evidence after failed rerun");
        }
        foreach (var mutation in new[] { "branch", "base", "local-source" })
        {
            using var f = new Fixture(root);
            var candidate = await f.Prepare(); f.Api.AddRun(candidate); await f.Publish(candidate);
            if (mutation == "branch") f.Api.Refs[candidate.Branch] = new string('e', 40);
            if (mutation == "base") f.Api.Refs["main"] = new string('e', 40);
            if (mutation == "local-source") File.WriteAllText(Path.Combine(f.CandidateDirectory, "app.txt"), "after freeze");
            await Reject(() => f.Projects.VerifyCandidate(f.Options, f.Persisted!, f.CandidateDirectory, CancellationToken.None), "final candidate drift: " + mutation);
        }
    }
}
