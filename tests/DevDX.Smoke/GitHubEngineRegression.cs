using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DevDX.Core;

public static class GitHubEngineRegression
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("GitHub engine regression: " + message);
    }

    public static async Task Run(string root)
    {
        var scope = Path.Combine(root, "github-engine-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scope);
        try
        {
            var source = Path.Combine(scope, "source"); Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, "app.txt"), "original");
            Directory.CreateDirectory(Path.Combine(source, ".github", "workflows"));
            File.WriteAllText(Path.Combine(source, ".github", "workflows", "ci.yml"), "trusted workflow fixture");
            var original = SourceArchive.Manifest(source);
            var store = new JobStore(Path.Combine(scope, "store"));
            var options = new GitHubOptions("fixture/project", "main", ".github/workflows/ci.yml", ["build"], "fake-gh", PollSeconds: 1, TimeoutMinutes: 1);
            var config = new JobConfig("GitHub engine", source, "0.3.0", "Implement a verified change", "fake", "fake", "fake", [], 5, 1, GitHub: options);
            JobRow Row(string id) => store.List().Single(r => r.Id == id);
            async Task<string> RunCase(Agent agent, GitHub github, JobConfig? selected = null)
            {
                var id = store.Create(selected ?? config);
                await new Engine(store, _ => agent, _ => github).Run(id, _ => { }, CancellationToken.None);
                return id;
            }

            var badBaselineAgent = new Agent(); var badBaselineGit = new GitHub { RejectBaseline = true };
            var badBaseline = await RunCase(badBaselineAgent, badBaselineGit);
            Check(Row(badBaseline).Status == "BLOCKED_GITHUB_BASELINE" && badBaselineAgent.Develops == 0 && badBaselineGit.Prepared.Count == 0,
                "invalid GitHub baseline is rejected before paid development or object creation");

            var repairAgent = new Agent(); var repairGit = new GitHub { FailFirstCandidate = true };
            var repaired = await RunCase(repairAgent, repairGit);
            Check(Row(repaired).Status == "APPROVAL_REQUIRED", "CI failure repairs to an approved candidate: " + Row(repaired).Detail);
            Check(repairAgent.Develops == 2 && repairAgent.Tests == 2 && repairAgent.Reviews == 3,
                "CI repair performs two real development/test rounds and a fresh final review");
            Check(repairGit.Prepared.Select(c => c.CommitSha).Distinct().Count() == 2 && repairGit.Prepared.Select(c => c.Branch).Distinct().Count() == 2,
                "repair receives a new frozen commit and candidate branch");
            Check(repairAgent.DevelopInstructions[1].Contains("GITHUB CI", StringComparison.Ordinal) &&
                repairAgent.DevelopInstructions[1].Contains("Build application", StringComparison.Ordinal), "CI step evidence reaches repair");
            var final = store.Checkpoint(repaired)!;
            var zip = Path.Combine(store.JobPath(repaired), final.Frozen!.RelativeZip.Replace('/', Path.DirectorySeparatorChar));
            var package = SourcePackage.Verify(zip);
            var candidate = JsonSerializer.Deserialize<Candidate>(File.ReadAllText(Path.Combine(Path.GetDirectoryName(zip)!, "candidate.json")))!;
            Check(package.Context.CommitSha == final.GitHub!.CommitSha && package.Context.Repository == options.Repository &&
                candidate.GitHub?.CommitSha == final.GitHub.CommitSha && candidate.GitHubCi?.CommitSha == final.GitHub.CommitSha &&
                candidate.GitHubCi?.Passed == true, "ZIP, evidence and CI identify the same final commit");
            Check(repairAgent.ReviewInstructions.TakeLast(2).All(p => p.Contains(final.GitHub.CommitSha, StringComparison.Ordinal)),
                "independent and final review identify the exact final commit");
            Check(Directory.GetFiles(store.JobPath(repaired), "candidate.json", SearchOption.AllDirectories).Length == 2,
                "failed and passing candidate evidence are retained");

            var staleAgent = new Agent(); var staleGit = new GitHub { FailFinalCi = true };
            var stale = await RunCase(staleAgent, staleGit, config with { MaxLoops = 1 });
            Check(Row(stale).Status == "BLOCKED_LIMIT" && store.Checkpoint(stale)!.GitHubCi?.Passed == false,
                "CI failure at final refresh overrides earlier success: " + Row(stale).Detail);
            Check(staleAgent.Reviews == 2 && staleGit.Publications == 2, "remote recheck occurs after final review");
            var movedGit = new GitHub { FailFinalSourceCheck = true };
            var moved = await RunCase(new Agent(), movedGit);
            Check(Row(moved).Status == "BLOCKED_GITHUB_BRANCH_CHANGED" && movedGit.Publications == 1,
                "a changed remote candidate is blocked immediately before approval");
            var stagnantAgent = new Agent(); var stagnantGit = new GitHub { AlwaysFail = true };
            var stagnant = await RunCase(stagnantAgent, stagnantGit, config with { MaxLoops = 10, StagnationLimit = 3 });
            Check(Row(stagnant).Status == "BLOCKED_STAGNATION" && stagnantAgent.Develops == 3 &&
                store.Checkpoint(stagnant)!.Repeats == 3, "CI failure stagnates after three rounds despite new SHA/run IDs");
            var localAgent = new Agent { LocalPass = false }; var localGit = new GitHub();
            var local = await RunCase(localAgent, localGit, config with { MaxLoops = 1 });
            Check(Row(local).Status == "BLOCKED_LIMIT" && localGit.Publications == 0 && localAgent.Reviews == 1,
                "failed local tests never publish a branch or trigger CI");
            Check(store.Checkpoint(local)!.GitHubCi is null, "unexecuted CI is not recorded as passing");
            var protectedAgent = new Agent { ChangeWorkflow = true }; var protectedGit = new GitHub();
            var protectedJob = await RunCase(protectedAgent, protectedGit);
            Check(Row(protectedJob).Status == "BLOCKED_POLICY" && protectedGit.Prepared.Count == 0 && protectedGit.Publications == 0,
                "modified workflows stop before any GitHub candidate creation");
            var foreignAgent = new Agent(); var foreignGit = new GitHub { ForeignEvidence = true };
            var foreign = await RunCase(foreignAgent, foreignGit);
            Check(Row(foreign).Status == "BLOCKED_GITHUB_EVIDENCE" && foreignAgent.Reviews == 0,
                "CI success for another commit never reaches review or approval");

            var pausedAgent = new Agent(); var pausedGit = new GitHub { PauseFirstCi = true };
            var paused = await RunCase(pausedAgent, pausedGit);
            Check(Row(paused).Status == "PAUSED_GITHUB_OFFLINE" && store.Checkpoint(paused)!.Phase == "GITHUB_CI",
                "uncertain CI preserves its resumable stage");
            await new Engine(store, _ => pausedAgent, _ => pausedGit).Resume(paused, _ => { }, CancellationToken.None);
            Check(Row(paused).Status == "APPROVAL_REQUIRED" && pausedAgent.Develops == 1 && pausedAgent.Tests == 1 &&
                pausedAgent.Reviews == 2 && pausedGit.Prepared.Count == 1, "CI resume retains development, freeze and test");

            var finalPausedAgent = new Agent(); var finalPausedGit = new GitHub { PauseFinalNewAttempt = true };
            var finalPaused = await RunCase(finalPausedAgent, finalPausedGit);
            var interrupted = store.Checkpoint(finalPaused)!;
            Check(Row(finalPaused).Status == "PAUSED_GITHUB_OFFLINE" && interrupted.Phase == "GITHUB_FINAL_VERIFY" &&
                interrupted.GitHub!.RunAttempt == 2 && interrupted.GitHubCi is null, "new run attempt clears old CI before interruption");
            Check(store.Recovery(finalPaused).CanResume, "interrupted final verification remains resumable");
            await new Engine(store, _ => finalPausedAgent, _ => finalPausedGit).Resume(finalPaused, _ => { }, CancellationToken.None);
            Check(Row(finalPaused).Status == "APPROVAL_REQUIRED" && store.Checkpoint(finalPaused)!.GitHubCi!.RunAttempt == 2 &&
                finalPausedAgent.Develops == 1 && finalPausedAgent.Tests == 1 && finalPausedAgent.Reviews == 2,
                "final recheck resumes new attempt without repeating AI or local tests: " + Row(finalPaused).Detail);
            foreach(var failNewRun in new[]{false,true})
            {
                var evidenceAgent=new Agent();var evidenceGit=new GitHub();
                var evidenceId=await RunCase(evidenceAgent,evidenceGit,config with{MaxLoops=1});
                Check(Row(evidenceId).Status=="APPROVAL_REQUIRED","fixture writes a verified candidate report");
                var prior=store.Checkpoint(evidenceId)!;
                var priorReport=Directory.GetFiles(store.JobPath(evidenceId),"candidate.json",SearchOption.AllDirectories).Single();
                var priorBytes=File.ReadAllText(priorReport);
                store.Set(evidenceId,"PAUSED","Simulate crash after report write, before final status publication");
                evidenceGit.RunAttemptOverride=2;evidenceGit.AlwaysFail=failNewRun;
                await new Engine(store,_=>evidenceAgent,_=>evidenceGit).Resume(evidenceId,_=>{},CancellationToken.None);
                Check(Row(evidenceId).Status==(failNewRun?"BLOCKED_LIMIT":"APPROVAL_REQUIRED"),
                    "new run evidence renews a pre-crash report without stale approval: "+Row(evidenceId).Detail);
                var renewed=JsonSerializer.Deserialize<Candidate>(File.ReadAllText(priorReport))!;
                Check(renewed.GitHubCi!.RunAttempt==2&&renewed.GitHubCi.Passed==!failNewRun,
                    "renewed candidate report records the new run result");
                var archived=Path.Combine(Path.GetDirectoryName(priorReport)!,
                    $"candidate-ci-{prior.GitHubCi!.RunId}-attempt-{prior.GitHubCi.RunAttempt}.json");
                Check(File.ReadAllText(archived)==priorBytes,"prior CI observation is preserved byte for byte");
                Check(evidenceAgent.Develops==1&&evidenceAgent.Tests==1&&evidenceAgent.Reviews==2,
                    "report renewal does not repeat completed AI or local tests");
            }
            Check(SourceArchive.Equal(original, SourceArchive.Manifest(source)), "all cases preserve original source");
            Console.WriteLine("PASS: GitHub engine repair, exact commit gates, final refresh, stagnation, source protection and recovery");
        }
        finally { Directory.Delete(scope, true); }
    }

    static string SourceDigest(string directory)
    {
        var manifest = string.Concat(SourceArchive.Manifest(directory).Select(f => f.Value + "  " + f.Key + "\n"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(manifest))).ToLowerInvariant();
    }

    sealed class Agent : IAgents
    {
        public int Develops, Tests, Reviews;
        public bool LocalPass = true, ChangeWorkflow;
        public List<string> DevelopInstructions = [], ReviewInstructions = [];
        public Task Develop(string workspace, string instruction, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Develops++; DevelopInstructions.Add(instruction);
            File.WriteAllText(Path.Combine(workspace, "app.txt"), "implemented change");
            if (ChangeWorkflow) File.AppendAllText(Path.Combine(workspace, ".github", "workflows", "ci.yml"), " untrusted alteration");
            return Task.CompletedTask;
        }
        public Task<(bool Passed, string Evidence)> Test(string workspace, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Tests++;
            return Task.FromResult((LocalPass, LocalPass ? "local verification passed" : "local verification failed"));
        }
        public Task<Review> Review(string workspace, string instruction, string evidenceDirectory, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Reviews++; ReviewInstructions.Add(instruction);
            return Task.FromResult(new Review(true, []));
        }
    }

    sealed class GitHub : IGitHubProjects
    {
        public List<GitHubCandidate> Prepared = [];
        public int Publications, SourceChecks, BaselineChecks,RunAttemptOverride=1;
        public bool FailFirstCandidate, AlwaysFail, FailFinalCi, ForeignEvidence, PauseFirstCi, PauseFinalNewAttempt, FailFinalSourceCheck, RejectBaseline;
        public Task CheckBaseline(GitHubOptions options, string baselineDirectory, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); BaselineChecks++;
            if(RejectBaseline)throw new AgentFailure("BLOCKED_GITHUB_BASELINE");
            Check(File.ReadAllText(Path.Combine(baselineDirectory, "app.txt")) == "original", "preflight uses the preserved baseline");
            return Task.CompletedTask;
        }
        public Task<GitHubCandidate> Prepare(GitHubOptions options, string jobId, int attempt, int iteration,
            string baselineDirectory, string candidateDirectory, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Check(File.ReadAllText(Path.Combine(baselineDirectory, "app.txt")) == "original", "connector receives original baseline");
            var digest = SourceDigest(candidateDirectory);
            var commit = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(jobId + "/" + attempt + "/" + iteration + "/" + digest))).ToLowerInvariant()[..40];
            var candidate = new GitHubCandidate(options.Repository, options.BaseBranch, new string('a', 40),
                GitHubValidation.CandidateBranch(jobId, attempt, iteration), commit, new string('b', 40), digest,
                42, options.Workflow, options.Event, jobId, attempt, iteration);
            Prepared.Add(candidate); return Task.FromResult(candidate);
        }
        public Task VerifyCandidate(GitHubOptions options, GitHubCandidate candidate, string sourceDirectory, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); SourceChecks++;
            if (FailFinalSourceCheck && SourceChecks == 2) throw new AgentFailure("BLOCKED_GITHUB_BRANCH_CHANGED");
            GitHubValidation.ValidateCandidate(candidate, options);
            Check(candidate.SourceSha256 == SourceDigest(sourceDirectory), "connector verifies frozen source before remote use");
            return Task.CompletedTask;
        }
        public Task<GitHubCiEvidence> PublishAndVerify(GitHubOptions options, GitHubCandidate candidate,
            Action<GitHubCandidate> persist, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Publications++;
            var runAttempt = PauseFinalNewAttempt && Publications >= 2 ? 2 : Math.Max(RunAttemptOverride, candidate.RunAttempt);
            var current = candidate with
            {
                PublishState = "CONFIRMED", PullRequestState = "CONFIRMED", PullRequestNumber = 200 + candidate.Iteration,
                PullRequestUrl = $"https://github.com/{candidate.Repository}/pull/{200 + candidate.Iteration}",
                RunId = 1000 + candidate.Iteration, RunAttempt = runAttempt
            };
            persist(current);
            if (PauseFirstCi && Publications == 1 || PauseFinalNewAttempt && Publications == 2)
                throw new AgentFailure("PAUSED_GITHUB_OFFLINE");
            var passed = !AlwaysFail && !(FailFirstCandidate && current.Iteration == 1) && !(FailFinalCi && Publications >= 2);
            var conclusion = passed ? "success" : "failure";
            var evidence = new GitHubCiEvidence(passed, current.Repository,
                ForeignEvidence ? new string('f', 40) : current.CommitSha, current.Branch, current.WorkflowId,
                current.Workflow, current.Event, current.RunId!.Value, current.RunAttempt, "completed", conclusion,
                $"https://github.com/{current.Repository}/actions/runs/{current.RunId}",
                [new(10000 + current.Iteration, "build", "completed", conclusion, [new("Build application", "completed", conclusion, 1)])],
                "CI " + conclusion + "; candidate " + current.CommitSha + "; run " + current.RunId + "; attempt " + current.RunAttempt,
                DateTimeOffset.UtcNow.ToString("O"));
            return Task.FromResult(evidence);
        }
        public Task VerifyEvidence(GitHubOptions options, GitHubCandidate candidate, GitHubCiEvidence evidence, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); GitHubValidation.VerifyEvidence(options, candidate, evidence);
            return Task.CompletedTask;
        }
    }
}
