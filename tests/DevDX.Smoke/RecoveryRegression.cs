using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using DevDX.Core;
using Microsoft.Data.Sqlite;

public static class RecoveryRegression
{
    static void Check(bool ok, string message)
    { if (!ok) throw new Exception("Recovery regression: " + message); }
    static string Exe => Path.ChangeExtension(Assembly.GetExecutingAssembly().Location, OperatingSystem.IsWindows() ? ".exe" : null);
    static JobConfig Config(string source, int loops = 4) => new("Recovery", source, "1.2.3", "Repair app.txt", "fake", "fake", "fake", [], loops, 1);
    static JobRow Row(JobStore store, string id) => store.List().Single(row => row.Id == id);
    static void Crash() => Environment.Exit(73);

    public static async Task<bool> TryRunFixture(string[] args)
    {
        if (args.Length != 4 || args[0] != "--recovery-fixture") return false;
        var store = new JobStore(args[1]); var phase = args[3];
        var agent = new Fake();
        agent.OnDevelop = (work, _) =>
        {
            if (phase == "develop") { File.WriteAllText(Path.Combine(work, "app.txt"), "uncommitted partial work"); Crash(); }
        };
        agent.OnTest = work =>
        {
            if (phase == "test") { File.WriteAllText(Path.Combine(work, "app.txt"), "uncommitted test mutation"); Crash(); }
        };
        agent.OnReview = (_, number) =>
        {
            if (phase == "review" || phase == "final" && number == 2) Crash();
            return new(true, []);
        };
        await new Engine(store, _ => agent).Run(args[2], status =>
        {
            if (phase == "decide" && status.StartsWith("DECIDE", StringComparison.Ordinal)) Crash();
        }, CancellationToken.None);
        throw new Exception("Crash fixture unexpectedly returned");
    }

    public static async Task Run(string parent)
    {
        var root = Path.Combine(parent, "recovery-regression"); Directory.CreateDirectory(root);
        var source = Path.Combine(root, "source"); Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "app.txt"), "original");
        foreach (var phase in new[] { "develop", "test", "review", "final", "decide" })
        {
            var storeRoot = Path.Combine(root, "crash-" + phase); var store = new JobStore(storeRoot);
            var id = store.Create(Config(source));
            var start = new ProcessStartInfo(Exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in new[] { "--recovery-fixture", storeRoot, id, phase }) start.ArgumentList.Add(argument);
            using (var child = Process.Start(start)!)
            {
                var stdout = child.StandardOutput.ReadToEndAsync(); var stderr = child.StandardError.ReadToEndAsync();
                try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(45)); }
                catch { if (!child.HasExited) child.Kill(entireProcessTree: true); throw; }
                Check(child.ExitCode == 73, "real child process interrupted at " + phase + ": " + await stderr + await stdout);
            }
            var reopened = new JobStore(storeRoot);
            var before = reopened.Checkpoint(id)!;
            Check(before is not null && Row(reopened, id).Attempt == 1, "checkpoint committed before crash at " + phase);
            Check(reopened.RecoverInterrupted() == 1 && reopened.RecoverInterrupted() == 0, "abandoned status reconciled once at " + phase);
            Check(Row(reopened, id).Status == "PAUSED_RECOVERY" && reopened.Recovery(id).CanResume, "explicit recovery offered at " + phase);
            var restored = new Fake();
            await new Engine(reopened, _ => restored).Resume(id, _ => { }, CancellationToken.None);
            Check(Row(reopened, id).Status == "APPROVAL_REQUIRED", "recovered pipeline approves at " + phase + ": " + Row(reopened, id));
            Check(Row(reopened, id).Attempt == 1 && reopened.Checkpoint(id)!.Iteration == 1, "resume keeps attempt and iteration at " + phase);
            Check(restored.Develops == (phase == "develop" ? 1 : 0), "committed development never repeated at " + phase);
            Check(restored.Tests == (phase is "develop" or "test" ? 1 : 0), "committed test never repeated at " + phase);
            Check(restored.Reviews == (phase == "decide" ? 0 : phase == "final" ? 1 : 2), "only unfinished review stages rerun at " + phase);
            if (phase == "develop") Check(restored.DevelopInput == "original", "partial developer source not trusted after crash");
            if (phase == "test") Check(restored.TestInput == "candidate", "partial test workspace not reused after crash");
            Check(File.ReadAllText(Path.Combine(source, "app.txt")) == "original", "original source retained at " + phase);
        }

        var jobs = new JobStore(Path.Combine(root, "scenarios"));
        // Auth/quota interruptions resume the exact frozen candidate and keep completed tests.
        var quota = jobs.Create(Config(source));
        await new Engine(jobs, _ => new Fake { OnReview = (_, _) => throw new AgentFailure("PAUSED_QUOTA") }).Run(quota, _ => { }, CancellationToken.None);
        var saved = jobs.Checkpoint(quota)!;
        Check(Row(jobs, quota).Status == "PAUSED_QUOTA" && saved.TestPassed == true && saved.Phase == "REVIEW", "quota keeps committed test");
        var afterQuota = new Fake();
        await new Engine(new JobStore(jobs.Root), _ => afterQuota).Resume(quota, _ => { }, CancellationToken.None);
        Check(afterQuota.Develops == 0 && afterQuota.Tests == 0 && afterQuota.Reviews == 2 && Row(jobs, quota).Status == "APPROVAL_REQUIRED", "quota resume reuses only validated results");

        // An interrupted repair continues from the last frozen candidate, retaining issue identity.
        var repair = jobs.Create(Config(source));
        var first = new Fake
        {
            OnDevelop = (_, n) => { if (n == 2) throw new AgentFailure("PAUSED_AUTH"); },
            OnReview = (_, _) => new(true, [new("P1", "Defect", "app.txt", "A concrete defect remains")])
        };
        await new Engine(jobs, _ => first).Run(repair, _ => { }, CancellationToken.None);
        Check(jobs.Checkpoint(repair)!.Iteration == 2 && jobs.Ledger(repair).Findings.Single().Id == "F000001", "repair checkpoint keeps known issue");
        var second = new Fake { OnReview = (_, _) => new(true, [], [new("F000001", "The repaired candidate independently satisfies the regression condition")]) };
        await new Engine(new JobStore(jobs.Root), _ => second).Resume(repair, _ => { }, CancellationToken.None);
        Check(second.DevelopInput == "candidate" && Row(jobs, repair).Attempt == 1 && Row(jobs, repair).Status == "APPROVAL_REQUIRED", "repair resumes last candidate, not original baseline");
        Check(jobs.Ledger(repair).Findings.Single().Status == FindingTracker.VerifiedFixed && jobs.Ledger(repair).History.Any(x => x.Stage == "FINAL_REVIEW"), "independent and final resolution history retained");

        // A clean-looking final report must explicitly re-confirm previously blocking fixes.
        var omission = jobs.Create(Config(source, loops: 3));
        var omit = new Fake { OnReview = (_, n) => n == 1
            ? new(true, [new("P2", "Bug", "app.txt", "Concrete bug")])
            : n % 2 == 0 ? new(true, [], [new("F000001", "Verified fix")]) : new(true, []) };
        await new Engine(jobs, _ => omit).Run(omission, _ => { }, CancellationToken.None);
        Check(Row(jobs, omission).Status == "BLOCKED_LIMIT" && omit.Reviews == 5, "missing final reconfirmation cannot approve");
        var p3 = jobs.Create(Config(source));
        await new Engine(jobs, _ => new Fake { OnReview = (_, _) => new(true, [new("P3", "Cosmetic", "app.txt", "Minor presentation improvement")]) }).Run(p3, _ => { }, CancellationToken.None);
        Check(Row(jobs, p3).Status == "APPROVAL_REQUIRED" && jobs.Ledger(p3).Findings.Single().Status == FindingTracker.Open, "P3 remains visible without blocking");

        // Corruption or a changed configuration cannot reuse previously passing evidence.
        foreach (var corruption in new[] { "zip", "config", "schema" })
        {
            var id = jobs.Create(Config(source));
            await new Engine(jobs, _ => new Fake { OnReview = (_, _) => throw new AgentFailure("PAUSED_AUTH") }).Run(id, _ => { }, CancellationToken.None);
            var cp = jobs.Checkpoint(id)!;
            if (corruption == "zip") File.AppendAllText(Path.Combine(jobs.JobPath(id), cp.Frozen!.RelativeZip), "changed");
            else
            {
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(jobs.Root, "devdx.db"), Pooling = false }.ToString()); connection.Open();
                using var query = connection.CreateCommand();
                query.CommandText = corruption == "config" ? "UPDATE jobs SET config=$value WHERE id=$id" : "UPDATE checkpoints SET document=$value WHERE id=$id";
                query.Parameters.AddWithValue("$id", id);
                query.Parameters.AddWithValue("$value", corruption == "config" ? JsonSerializer.Serialize(Config(source) with { Prompt = "Changed after verification" }) : JsonSerializer.Serialize(cp with { SchemaVersion = 99 }));
                query.ExecuteNonQuery();
            }
            var agent = new Fake();
            try { await new Engine(new JobStore(jobs.Root), _ => agent).Resume(id, _ => { }, CancellationToken.None); }
            catch (InvalidOperationException) when (corruption == "schema") { }
            Check(Row(jobs, id).Status != "APPROVAL_REQUIRED" && agent.Develops + agent.Tests + agent.Reviews == 0, corruption + " rejected before provider calls");
            if (corruption == "schema") Check(!jobs.Recovery(id).CanResume, "invalid schema not offered as resumable");
        }

        // Existing v0.1 data receives additive schema changes without losing jobs/events.
        var legacyRoot = Path.Combine(root, "legacy"); Directory.CreateDirectory(legacyRoot);
        var legacyId = Guid.NewGuid().ToString("N");
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(legacyRoot, "devdx.db"), Pooling = false }.ToString()))
        {
            connection.Open(); using var query = connection.CreateCommand();
            query.CommandText = """
                CREATE TABLE jobs(id TEXT PRIMARY KEY,name TEXT NOT NULL,config TEXT NOT NULL,status TEXT NOT NULL,attempt INTEGER NOT NULL DEFAULT 0,detail TEXT NOT NULL,updated TEXT NOT NULL);
                CREATE TABLE events(seq INTEGER PRIMARY KEY AUTOINCREMENT,id TEXT NOT NULL,status TEXT NOT NULL,detail TEXT NOT NULL,time TEXT NOT NULL);
                INSERT INTO jobs VALUES($id,'legacy',$config,'DEVELOP',1,'interrupted old version','old-time');
                INSERT INTO events(id,status,detail,time) VALUES($id,'DRAFT','legacy event','old-time');
                """;
            query.Parameters.AddWithValue("$id", legacyId);
            query.Parameters.AddWithValue("$config", JsonSerializer.Serialize(new { Name = "legacy", Source = source, Version = "1.2.3", Prompt = "fix", Agy = "fake", Codex = "fake", TestExe = "fake", TestArgs = Array.Empty<string>(), MaxLoops = 4, TimeoutMinutes = 1, AgyModel = "", CodexModel = "" }));
            query.ExecuteNonQuery();
        }
        var migrated = new JobStore(legacyRoot);
        Check(migrated.List().Length == 1 && migrated.Events(legacyId).Single().Detail == "legacy event", "legacy jobs/events retained");
        Check(migrated.Config(legacyId).PackageTemplate == "standard" && migrated.Config(legacyId).StagnationLimit == 3, "old config receives safe defaults");
        Check(migrated.RecoverInterrupted() == 1 && !migrated.Recovery(legacyId).CanResume, "legacy interrupted job needs baseline retry");
        await new Engine(migrated, _ => new Fake()).Run(legacyId, _ => { }, CancellationToken.None);
        Check(Row(migrated, legacyId).Status == "APPROVAL_REQUIRED" && Row(migrated, legacyId).Attempt == 2, "legacy job can execute new checkpointed attempt");
        Console.WriteLine("PASS: real-process interruption at five stages, checkpoint resume, no completed-stage replay, immutable retry input, final reconfirmation, quota/auth recovery, integrity guards and v0.1 database migration");
    }

    sealed class Fake : IAgents
    {
        public Action<string, int>? OnDevelop { get; set; }
        public Action<string>? OnTest { get; set; }
        public Func<string, int, Review>? OnReview { get; set; }
        public int Develops, Tests, Reviews;
        public string? DevelopInput, TestInput;
        public Task Develop(string workspace, string instruction, CancellationToken token)
        {
            Develops++; DevelopInput = File.ReadAllText(Path.Combine(workspace, "app.txt"));
            File.WriteAllText(Path.Combine(workspace, "app.txt"), "candidate");
            OnDevelop?.Invoke(workspace, Develops); return Task.CompletedTask;
        }
        public Task<(bool Passed, string Evidence)> Test(string workspace, CancellationToken token)
        {
            Tests++; TestInput = File.ReadAllText(Path.Combine(workspace, "app.txt")); OnTest?.Invoke(workspace);
            return Task.FromResult((true, "test passed"));
        }
        public Task<Review> Review(string workspace, string instruction, string evidenceDirectory, CancellationToken token)
        { Reviews++; return Task.FromResult(OnReview?.Invoke(workspace, Reviews) ?? new Review(true, [])); }
    }
}
