using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace DevDX.Core;

public sealed record FrozenSource(string RelativeZip, string ZipSha256, string SourceSha256, string Version);

// A phase describes the NEXT operation. InFlight has no committed result.
// Partial work and output from an interrupted operation never count as success.
public sealed record RunCheckpoint(
    int SchemaVersion, string JobId, int Attempt, int Iteration, int TotalIteration,
    string ConfigHash, string BaselineSha256, string Phase,
    string InputZip, string InputSha256, FrozenSource? Frozen,
    bool? TestPassed, string TestEvidence, Review? Review, Review? FinalReview,
    FindingLedger Ledger, string Feedback, string LastFingerprint, int Repeats,
    int OperationSequence = 0, string InFlight = "", int DecisionIteration = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] GitHubCandidate? GitHub = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] GitHubCiEvidence? GitHubCi = null);

public sealed record RecoveryInfo(bool CanResume, string Phase, string Detail);
public sealed record JobEvent(long Sequence, string Status, string Detail, string Time);

internal static class RunnerLease
{
    public static FileStream Acquire(string root)
    {
        try { return new FileStream(Path.Combine(root, "runner.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new AgentFailure("RUNNER_BUSY"); }
    }
}

internal static class AtomicFile
{
    public static void Write(string path, string text)
    {
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var bytes = new UTF8Encoding(false).GetBytes(text);
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

public sealed partial class JobStore
{
    static readonly JsonSerializerOptions StateJson = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 32
    };
    static readonly HashSet<string> ActiveStatuses = new(StringComparer.Ordinal)
    {
        "IMPORT", "PROBE", "DEVELOP", "PACKAGE", "LOCAL_VERIFY", "REVIEW", "FINAL_REVIEW",
        "FIX_REQUIRED", "RECOVERING", "DECIDE", "GITHUB_BASELINE", "GITHUB_PREPARE", "GITHUB_CI", "GITHUB_FINAL_VERIFY"
    };
    static readonly HashSet<string> TerminalStatuses = new(StringComparer.Ordinal)
    {
        "APPROVAL_REQUIRED", "BLOCKED_LIMIT", "BLOCKED_STAGNATION", "BLOCKED_POLICY",
        "BLOCKED_REVIEW_SIZE", "BLOCKED_INTEGRITY"
    };

    public RunCheckpoint? Checkpoint(string id)
    {
        _ = JobPath(id);
        using var connection = Open();
        using var query = connection.CreateCommand();
        query.CommandText = "SELECT document FROM checkpoints WHERE id=$id";
        query.Parameters.AddWithValue("$id", id);
        if (query.ExecuteScalar() is not string text) return null;
        if (text.Length > 32_000_000) throw new AgentFailure("INVALID_CHECKPOINT");
        try
        {
            var checkpoint = JsonSerializer.Deserialize<RunCheckpoint>(text, StateJson)
                ?? throw new AgentFailure("INVALID_CHECKPOINT");
            ValidateCheckpoint(checkpoint, id);
            return checkpoint;
        }
        catch (Exception e) when (e is JsonException or ArgumentException or NullReferenceException)
        { throw new AgentFailure("INVALID_CHECKPOINT"); }
    }

    public static void ValidateCheckpoint(RunCheckpoint cp, string id)
    {
        static bool Hash(string? hash) => hash is not null && Regex.IsMatch(hash, @"\A[0-9a-f]{64}\z");
        if (cp.SchemaVersion != 1 || cp.JobId != id || cp.Attempt < 1 || cp.Iteration < 1 || cp.TotalIteration < cp.Iteration ||
            cp.Iteration > 20 || !Hash(cp.ConfigHash) || !Hash(cp.BaselineSha256) || !Hash(cp.InputSha256) ||
            cp.Phase is not ("DEVELOP" or "LOCAL_VERIFY" or "GITHUB_CI" or "REVIEW" or "FINAL_REVIEW" or "DECIDE" or "GITHUB_FINAL_VERIFY" or "COMPLETE") ||
            cp.InFlight is not ("" or "DEVELOP" or "GITHUB_PREPARE" or "LOCAL_VERIFY" or "GITHUB_CI" or "REVIEW" or "FINAL_REVIEW" or "GITHUB_FINAL_VERIFY") ||
            cp.OperationSequence < 0 || cp.Repeats < 0 || cp.DecisionIteration < 0 || cp.DecisionIteration > cp.TotalIteration || cp.Feedback is null || cp.Feedback.Length > 120000 ||
            cp.TestEvidence is null || cp.TestEvidence.Length > 24000 || cp.LastFingerprint is null)
            throw new AgentFailure("INVALID_CHECKPOINT");
        if ((cp.InputZip == "baseline.zip") != (cp.Iteration == 1) || cp.InputZip != "baseline.zip" && !ValidCandidatePath(cp.InputZip, cp.Attempt))
            throw new AgentFailure("INVALID_CHECKPOINT");
        if (cp.Frozen is { } frozen &&
            (!ValidCandidatePath(frozen.RelativeZip, cp.Attempt) || !Hash(frozen.ZipSha256) || !Hash(frozen.SourceSha256) ||
             string.IsNullOrWhiteSpace(frozen.Version))) throw new AgentFailure("INVALID_CHECKPOINT");
        if (cp.Phase != "DEVELOP" && cp.Frozen is null) throw new AgentFailure("INVALID_CHECKPOINT");
        if (cp.Phase is "GITHUB_CI" or "REVIEW" or "FINAL_REVIEW" or "DECIDE" or "GITHUB_FINAL_VERIFY" or "COMPLETE" && cp.TestPassed is null)
            throw new AgentFailure("INVALID_CHECKPOINT");
        if (cp.Phase is "FINAL_REVIEW" or "DECIDE" or "GITHUB_FINAL_VERIFY" or "COMPLETE" && cp.Review is null)
            throw new AgentFailure("INVALID_CHECKPOINT");
        if (cp.Phase is "COMPLETE" or "GITHUB_FINAL_VERIFY" && cp.FinalReview is null) throw new AgentFailure("INVALID_CHECKPOINT");
        if (cp.GitHub is not null)
        {
            GitHubValidation.ValidateCandidate(cp.GitHub);
            if (cp.GitHub.JobId != cp.JobId || cp.GitHub.Attempt != cp.Attempt || cp.GitHub.Iteration != cp.Iteration ||
                cp.Frozen is null || cp.GitHub.SourceSha256 != cp.Frozen.SourceSha256)
                throw new AgentFailure("INVALID_CHECKPOINT_GITHUB");
        }
        if ((cp.Phase is "GITHUB_CI" or "GITHUB_FINAL_VERIFY" || cp.GitHubCi is not null) && cp.GitHub is null)
            throw new AgentFailure("INVALID_CHECKPOINT_GITHUB");
        FindingTracker.Validate(cp.Ledger);
        if (cp.Review is not null) FindingTracker.ValidateReview(cp.Review);
        if (cp.FinalReview is not null) FindingTracker.ValidateReview(cp.FinalReview);
    }

    static bool ValidCandidatePath(string? path, int attempt) => path is not null &&
        Regex.IsMatch(path, @"\Aattempt-" + attempt + @"/iteration-[0-9]{1,2}/(?:candidate-[0-9a-f]{32}|c-[0-9a-f]{16})/Source_[0-9.]+-rc\.[0-9.]+\.zip\z");

    public FindingLedger Ledger(string id) => Checkpoint(id)?.Ledger ?? FindingLedger.Empty;

    public RecoveryInfo Recovery(string id)
    {
        var row = List().Single(x => x.Id == id);
        try
        {
            var cp = Checkpoint(id);
            if (cp is null) return new(false, "", "保存済みの再開地点はありません。基準版から再試行できます。");
            if (cp.Attempt != row.Attempt) return new(false, cp.Phase, "試行番号と保存済みの再開情報が一致しません。保存領域を確認してください。");
            if (TerminalStatuses.Contains(row.Status))
                return new(false, cp.Phase, row.Status == "APPROVAL_REQUIRED" ? "この候補は全ゲートを通過しています。" : "停止理由を確認してください。再試行は基準版から新しい試行を開始します。");
            return new(true, cp.Phase, cp.InFlight.Length == 0
                ? "保存済みの成果物を照合し、未完了の工程から再開します。"
                : "前回の " + cp.InFlight + " は結果未確定です。部分的な作業は採用せず、新しい作業領域でその工程を再実行します。");
        }
        catch (AgentFailure) { return new(false, "", "保存された再開情報が不正です。自動で成功扱いや再実行はしません。"); }
    }

    public JobEvent[] Events(string id)
    {
        using var connection = Open(); using var query = connection.CreateCommand();
        query.CommandText = "SELECT seq,status,detail,time FROM events WHERE id=$id ORDER BY seq DESC LIMIT 500";
        query.Parameters.AddWithValue("$id", id);
        using var reader = query.ExecuteReader(); var rows = new List<JobEvent>();
        while (reader.Read()) rows.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
        return rows.ToArray();
    }

    public void SaveCheckpoint(RunCheckpoint checkpoint, string status, string detail)
    {
        ValidateCheckpoint(checkpoint, checkpoint.JobId);
        var document = JsonSerializer.Serialize(checkpoint, StateJson);
        if (document.Length > 32_000_000) throw new AgentFailure("CHECKPOINT_SIZE_LIMIT");
        using var connection = Open(); using var transaction = connection.BeginTransaction();
        using var query = connection.CreateCommand(); query.Transaction = transaction;
        var time = DateTimeOffset.UtcNow.ToString("O");
        query.CommandText = """
            INSERT INTO checkpoints(id,document,updated) VALUES($id,$document,$time)
            ON CONFLICT(id) DO UPDATE SET document=$document,updated=$time;
            UPDATE jobs SET attempt=$attempt,status=$status,detail=$detail,updated=$time WHERE id=$id;
            INSERT INTO events(id,status,detail,time) VALUES($id,$status,$detail,$time);
            """;
        query.Parameters.AddWithValue("$id", checkpoint.JobId); query.Parameters.AddWithValue("$document", document);
        query.Parameters.AddWithValue("$attempt", checkpoint.Attempt);
        query.Parameters.AddWithValue("$status", status); query.Parameters.AddWithValue("$detail", detail);
        query.Parameters.AddWithValue("$time", time); query.ExecuteNonQuery(); transaction.Commit();
    }

    // On startup only observe the lease. Never launch AI or test executables automatically.
    // A second GUI leaves an actual running job untouched.
    public int RecoverInterrupted()
    {
        FileStream lease;
        try { lease = RunnerLease.Acquire(Root); }
        catch (AgentFailure e) when (e.Code == "RUNNER_BUSY") { return 0; }
        using (lease)
        {
            var rows = List().Where(x => ActiveStatuses.Contains(x.Status)).ToArray();
            foreach (var row in rows)
                Set(row.Id, "PAUSED_RECOVERY", "前回の実行が終了しました。保存された地点を確認してから再開してください。");
            return rows.Length;
        }
    }
}
