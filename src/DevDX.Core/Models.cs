using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace DevDX.Core;

public sealed record JobConfig(string Name, string Source, string Version, string Prompt, string Agy, string Codex, string TestExe, string[] TestArgs, int MaxLoops, int TimeoutMinutes, string AgyModel = "", string CodexModel = "", string PackageTemplate = "standard", string[]? RequiredFiles = null, int StagnationLimit = 3,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] GitHubOptions? GitHub = null);
public sealed record Finding(string Severity, string Title, string Path, string Evidence, string Id = "");
public sealed record Review(bool Complete, Finding[] Findings, FindingResolution[]? Resolved = null);
public sealed record JobRow(string Id, string Name, string Status, int Attempt, string Detail, string Updated);
public sealed record Candidate(string Version, string Zip, string Sha256, bool TestPassed, Review? Review, Review? FinalReview, string SourceSha256 = "", FindingLedger? Findings = null, string TestEvidence = "", int SchemaVersion = 2,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] GitHubCandidate? GitHub = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] GitHubCiEvidence? GitHubCi = null);

public sealed partial class JobStore
{
    public string Root { get; }
    readonly string db;
    public JobStore(string root)
    {
        Root = Path.GetFullPath(root); Directory.CreateDirectory(Root);
        db = new SqliteConnectionStringBuilder { DataSource = Path.Combine(Root, "devdx.db"), Pooling = false }.ToString();
        using var c = Open(); using var q = c.CreateCommand();
        q.CommandText = "PRAGMA user_version";
        if (Convert.ToInt32(q.ExecuteScalar()) > 3) throw new InvalidDataException("This data directory was created by a newer DevDX version");
        q.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS jobs(id TEXT PRIMARY KEY, name TEXT NOT NULL, config TEXT NOT NULL, status TEXT NOT NULL, attempt INTEGER NOT NULL DEFAULT 0, detail TEXT NOT NULL, updated TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS events(seq INTEGER PRIMARY KEY AUTOINCREMENT, id TEXT NOT NULL, status TEXT NOT NULL, detail TEXT NOT NULL, time TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS checkpoints(id TEXT PRIMARY KEY, document TEXT NOT NULL, updated TEXT NOT NULL);
            PRAGMA user_version=3;
            """;
        q.ExecuteNonQuery();
    }
    SqliteConnection Open(){var c = new SqliteConnection(db); c.Open(); using var q=c.CreateCommand();q.CommandText="PRAGMA busy_timeout=5000; PRAGMA synchronous=FULL;";q.ExecuteNonQuery();return c;}
    public string JobPath(string id) => Path.Combine(Root, "jobs", Guid.ParseExact(id,"N").ToString("N"));
    public string Create(JobConfig cfg)
    {
        Validate(cfg); var id = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(JobPath(id));
        using var c=Open(); using var q=c.CreateCommand();
        q.CommandText="INSERT INTO jobs(id,name,config,status,detail,updated) VALUES($id,$name,$cfg,'DRAFT','', $time)";
        q.Parameters.AddWithValue("$id",id); q.Parameters.AddWithValue("$name",cfg.Name); q.Parameters.AddWithValue("$cfg",JsonSerializer.Serialize(cfg)); q.Parameters.AddWithValue("$time",DateTimeOffset.UtcNow.ToString("O")); q.ExecuteNonQuery(); return id;
    }
    public JobConfig Config(string id)
    {
        using var c=Open(); using var q=c.CreateCommand(); q.CommandText="SELECT config FROM jobs WHERE id=$id";q.Parameters.AddWithValue("$id",id);
        return JsonSerializer.Deserialize<JobConfig>((string?)q.ExecuteScalar() ?? throw new InvalidOperationException("Job not found")) ?? throw new InvalidOperationException("Missing config");
    }
    public JobRow[] List()
    {
        using var c=Open(); using var q=c.CreateCommand();q.CommandText="SELECT id,name,status,attempt,detail,updated FROM jobs ORDER BY updated DESC";using var r=q.ExecuteReader();var rows=new List<JobRow>();
        while(r.Read()) rows.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetInt32(3),r.GetString(4),r.GetString(5)));return rows.ToArray();
    }
    public int StartAttempt(string id)
    {
        using var c=Open(); using var q=c.CreateCommand();q.CommandText="UPDATE jobs SET attempt=attempt+1 WHERE id=$id RETURNING attempt";q.Parameters.AddWithValue("$id",id);return Convert.ToInt32(q.ExecuteScalar() ?? throw new InvalidOperationException("Job not found"));
    }
    public void Set(string id,string status,string detail)
    {
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;
        q.CommandText="UPDATE jobs SET status=$status,detail=$detail,updated=$time WHERE id=$id; INSERT INTO events(id,status,detail,time) VALUES($id,$status,$detail,$time)";
        q.Parameters.AddWithValue("$id",id);q.Parameters.AddWithValue("$status",status);q.Parameters.AddWithValue("$detail",detail);q.Parameters.AddWithValue("$time",DateTimeOffset.UtcNow.ToString("O"));q.ExecuteNonQuery();tx.Commit();
    }
    public static void Validate(JobConfig c)
    {
        ArgumentNullException.ThrowIfNull(c);
        if(string.IsNullOrWhiteSpace(c.Name)||c.Name.Length>100||string.IsNullOrWhiteSpace(c.Prompt)||c.Prompt.Length>30000) throw new ArgumentException("Name and prompt required (prompt <= 30000 chars)");
        if(c.Name.Any(char.IsControl)||c.Prompt.Contains('\0'))throw new ArgumentException("Name and prompt contain invalid characters");
        if(c.Version is null||!Regex.IsMatch(c.Version,@"\A[0-9]{1,6}\.[0-9]{1,6}\.[0-9]{1,6}\z")) throw new ArgumentException("Use numeric x.y.z version");
        if(c.Source is null||c.Source.Length>32767||c.Source.Contains('\0'))throw new ArgumentException("Invalid source path");
        foreach(var executable in new[]{c.Agy,c.Codex,c.TestExe})
            if(string.IsNullOrWhiteSpace(executable)||executable.Length>32767||executable.Contains('\0'))throw new ArgumentException("Developer, reviewer and test executables are required");
        foreach(var model in new[]{c.AgyModel,c.CodexModel})
            if(model is null||model.Length>200||model.Any(char.IsControl))throw new ArgumentException("Invalid model name");
        if(c.MaxLoops is <1 or >20 || c.TimeoutMinutes is <1 or >120) throw new ArgumentException("Invalid loop or timeout");
        if(c.StagnationLimit is <2 or >10) throw new ArgumentException("Stagnation limit must be between 2 and 10");
        if(c.GitHub is not null) GitHubValidation.Validate(c.GitHub);
        _ = SourcePackage.ResolveRequiredFiles(c.PackageTemplate,c.RequiredFiles);
        if(c.TestArgs is null || c.TestArgs.Length>100 || c.TestArgs.Any(x=>x is null || x.Length>8000||x.Contains('\0'))) throw new ArgumentException("Invalid test arguments");
    }
}
