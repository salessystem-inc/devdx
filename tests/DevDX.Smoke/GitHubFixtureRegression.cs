using DevDX.Core;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

public static partial class GitHubConnectorRegression
{
    // Server effects and responses are separate, so a lost HTTP response can be injected after
    // the branch, PR or workflow was actually accepted. This fixture never contacts GitHub.
    sealed class Fixture : IDisposable
    {
        public const string Repository = "tests/demo";
        public string Root { get; }
        public string BaselineDirectory { get; }
        public string CandidateDirectory { get; }
        public GitHubOptions Options { get; }
        public FakeApi Api { get; }
        public GitHubProjects Projects { get; }
        public GitHubCandidate? Persisted { get; private set; }
        public Fixture(string parent, string eventName = "push")
        {
            Root = Path.Combine(parent, Guid.NewGuid().ToString("N"));
            BaselineDirectory = Path.Combine(Root, "baseline"); CandidateDirectory = Path.Combine(Root, "candidate");
            Write(BaselineDirectory, "app.txt", "original source\n");
            Write(BaselineDirectory, ".github/workflows/ci.yml", "name: CI\non: [push, workflow_dispatch]\njobs: {}\n");
            Write(BaselineDirectory, "tests/check.txt", "protected test\n");
            foreach (var path in Directory.GetFiles(BaselineDirectory, "*", SearchOption.AllDirectories))
                Write(CandidateDirectory, Path.GetRelativePath(BaselineDirectory, path), File.ReadAllText(path));
            File.WriteAllText(Path.Combine(CandidateDirectory, "app.txt"), "candidate source\n", new UTF8Encoding(false));
            Options = new(Repository, "main", ".github/workflows/ci.yml", ["test (windows-latest)", "test (ubuntu-latest)"],
                Environment.ProcessPath ?? throw new InvalidOperationException("Missing process executable"), eventName, 1, 1);
            Api = new FakeApi(BaselineDirectory, () => Persisted);
            Projects = new GitHubProjects(Api, (_, token) => { token.ThrowIfCancellationRequested(); return Task.CompletedTask; });
        }
        static void Write(string root, string path, string content)
        {
            var target = Path.Combine(root, path); Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, content, new UTF8Encoding(false));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(target, (UnixFileMode)0x1A4);
        }
        public Task<GitHubCandidate> Prepare() => Projects.Prepare(Options,
            "92f1f4ecb7e441e091792b8e06c59927", 1, 1, BaselineDirectory, CandidateDirectory, CancellationToken.None);
        public void Save(GitHubCandidate candidate) => Persisted = candidate;
        public Task<GitHubCiEvidence> Publish(GitHubCandidate candidate) => Projects.PublishAndVerify(Options, candidate, Save, CancellationToken.None);
        public void Dispose() { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
    }
    sealed record TreeEntry(string Path, string Mode, string Type, string Sha);
    sealed record Job(long Id, string Name, string Status, string Conclusion, int Attempt, string HeadSha);
    sealed class WorkflowRun(long id, int number, int attempt, GitHubCandidate candidate)
    {
        public long Id = id;
        public int Number = number;
        public int Attempt = attempt;
        public string HeadSha = candidate.CommitSha;
        public string Repository = candidate.Repository;
        public string Branch = candidate.Branch;
        public long WorkflowId = candidate.WorkflowId;
        public string Path = candidate.Workflow;
        public string Event = candidate.Event;
        public string Status = "completed";
        public string Conclusion = "success";
        public List<Job> Jobs = [];
        public object Document() => new
        {
            id = Id, run_number = Number, run_attempt = Attempt, head_sha = HeadSha, head_branch = Branch,
            workflow_id = WorkflowId, path = Path, @event = Event, status = Status, conclusion = Conclusion,
            html_url = $"https://github.com/{Repository}/actions/runs/{Id}",
            repository = new { full_name = Repository }, head_repository = new { full_name = Repository },
            created_at = $"2026-12-28T00:{Number % 60:00}:00Z", updated_at = "2026-12-28T01:00:00Z"
        };
    }
    sealed class FakeApi : IGitHubTransport
    {
        public const string RepoPrefix = "repos/" + Fixture.Repository + "/";
        public string BaseSha { get; } = new('a', 40);
        public string BaseTree { get; } = new('b', 40);
        public Dictionary<string, byte[]> Blobs = new(StringComparer.Ordinal);
        public Dictionary<string, TreeEntry[]> Trees = new(StringComparer.Ordinal);
        public Dictionary<string, string> Refs = new(StringComparer.Ordinal);
        public Dictionary<string, (string Tree, string Parent, string Message)> Commits = new(StringComparer.Ordinal);
        public List<WorkflowRun> Runs = [];
        public List<(long RunId, int Attempt, int Page)> JobRequests = [];
        public List<(int Number, string Head, string Base, string HeadSha, string Body)> PullRequests = [];
        public int RefWrites, PrWrites, DispatchWrites;
        public bool Truncated, LoseRefResponse, LosePrResponse, LoseDispatchResponse;
        public bool DurableIntents = true;
        public GitHubCandidate? RunOnDispatch;
        public Action? AfterJobsResponse;
        readonly Func<GitHubCandidate?> persisted;
        public FakeApi(string baseline, Func<GitHubCandidate?> persisted)
        {
            this.persisted = persisted;
            var entries = new List<TreeEntry>();
            foreach (var path in Directory.GetFiles(baseline, "*", SearchOption.AllDirectories))
            {
                var bytes = File.ReadAllBytes(path); var sha = BlobSha(bytes); Blobs[sha] = bytes;
                entries.Add(new(Path.GetRelativePath(baseline, path).Replace('\\', '/'), "100644", "blob", sha));
            }
            Trees[BaseTree] = entries.OrderBy(e => e.Path, StringComparer.Ordinal).ToArray();
            Commits[BaseSha] = (BaseTree, new string('0', 40), "baseline"); Refs["main"] = BaseSha;
        }
        public static string BlobSha(byte[] bytes)
        {
            var prefix = Encoding.ASCII.GetBytes("blob " + bytes.Length + "\0");
            return Convert.ToHexString(SHA1.HashData(prefix.Concat(bytes).ToArray())).ToLowerInvariant();
        }
        static string ObjectSha(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value))).ToLowerInvariant()[..40];
        static JsonElement Json(object? value) => JsonSerializer.SerializeToElement(value);
        static string Text(JsonElement body, string key) => body.GetProperty(key).GetString()!;
        static object RefDocument(string branch, string sha) => new { @ref = "refs/heads/" + branch, @object = new { type = "commit", sha } };
        object PrDocument((int Number, string Head, string Base, string HeadSha, string Body) pr) => new
        {
            number = pr.Number, state = "open", merged = false, draft = false, body = pr.Body,
            html_url = $"https://github.com/{Fixture.Repository}/pull/{pr.Number}",
            head = new { @ref = pr.Head, sha = Refs.GetValueOrDefault(pr.Head, pr.HeadSha), repo = new { full_name = Fixture.Repository } },
            @base = new { @ref = pr.Base, sha = Refs.GetValueOrDefault(pr.Base, BaseSha), repo = new { full_name = Fixture.Repository } }
        };
        public WorkflowRun AddRun(GitHubCandidate candidate, long id = 7001, int number = 1, int attempt = 1)
        {
            var run = new WorkflowRun(id, number, attempt, candidate);
            run.Jobs.Add(new(8001, "test (windows-latest)", "completed", "success", attempt, candidate.CommitSha));
            run.Jobs.Add(new(8002, "test (ubuntu-latest)", "completed", "success", attempt, candidate.CommitSha));
            Runs.Add(run); return run;
        }
        public Task<JsonElement> Request(string method, string path, object? body, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var parts = path.TrimStart('/').Split('?', 2); var route = Uri.UnescapeDataString(parts[0]);
            var query = parts.Length == 1 ? new Dictionary<string, string>() : parts[1].Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Split('=', 2)).ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p.Length == 2 ? p[1] : ""));
            var page = query.TryGetValue("page", out var pageText) ? int.Parse(pageText) : 1;
            var limit = query.TryGetValue("per_page", out var limitText) ? int.Parse(limitText) : 100;
            var data = Json(body); object response;
            if (route == "repos/" + Fixture.Repository && method == "GET")
                response = new { full_name = Fixture.Repository, default_branch = "main", archived = false, disabled = false, permissions = new { push = true, pull = true } };
            else if (route.StartsWith(RepoPrefix + "git/ref/heads/", StringComparison.Ordinal) && method == "GET")
            {
                var branch = route[(RepoPrefix + "git/ref/heads/").Length..];
                if (!Refs.TryGetValue(branch, out var sha)) throw new GitHubApiException(404, "NOT_FOUND");
                response = RefDocument(branch, sha);
            }
            else if (route.StartsWith(RepoPrefix + "git/commits/", StringComparison.Ordinal) && method == "GET")
            {
                var sha = route[(RepoPrefix + "git/commits/").Length..];
                if (!Commits.TryGetValue(sha, out var c)) throw new GitHubApiException(404, "NOT_FOUND");
                response = new { sha, tree = new { sha = c.Tree }, parents = new[] { new { sha = c.Parent } }, message = c.Message };
            }
            else if (route.StartsWith(RepoPrefix + "git/trees/", StringComparison.Ordinal) && method == "GET")
            {
                var sha = route[(RepoPrefix + "git/trees/").Length..];
                if (!Trees.TryGetValue(sha, out var entries)) throw new GitHubApiException(404, "NOT_FOUND");
                response = new { sha, truncated = Truncated, tree = entries.Select(e => new { path = e.Path, mode = e.Mode, type = e.Type, sha = e.Sha, size = Blobs.GetValueOrDefault(e.Sha)?.Length ?? 0 }) };
            }
            else if (route.StartsWith(RepoPrefix + "git/blobs/", StringComparison.Ordinal) && method == "GET")
            {
                var sha = route[(RepoPrefix + "git/blobs/").Length..];
                if (!Blobs.TryGetValue(sha, out var bytes)) throw new GitHubApiException(404, "NOT_FOUND");
                response = new { sha, encoding = "base64", content = Convert.ToBase64String(bytes), size = bytes.Length };
            }
            else if (route == RepoPrefix + "git/blobs" && method == "POST")
            {
                var bytes = Text(data, "encoding") == "base64" ? Convert.FromBase64String(Text(data, "content")) : Encoding.UTF8.GetBytes(Text(data, "content"));
                var sha = BlobSha(bytes); Blobs[sha] = bytes; response = new { sha };
            }
            else if (route == RepoPrefix + "git/trees" && method == "POST")
            {
                var entries = data.TryGetProperty("base_tree", out var baseTree) ? Trees[baseTree.GetString()!].ToDictionary(e => e.Path) : new Dictionary<string, TreeEntry>();
                foreach (var entry in data.GetProperty("tree").EnumerateArray())
                {
                    var entryPath = Text(entry, "path");
                    if (entry.TryGetProperty("sha", out var shaValue) && shaValue.ValueKind == JsonValueKind.Null) { entries.Remove(entryPath); continue; }
                    var blob = entry.TryGetProperty("sha", out shaValue) ? shaValue.GetString()! : BlobSha(Encoding.UTF8.GetBytes(Text(entry, "content")));
                    if (entry.TryGetProperty("content", out var content)) Blobs[blob] = Encoding.UTF8.GetBytes(content.GetString()!);
                    entries[entryPath] = new(entryPath, Text(entry, "mode"), Text(entry, "type"), blob);
                }
                var tree = entries.Values.OrderBy(e => e.Path, StringComparer.Ordinal).ToArray(); var sha = ObjectSha(tree);
                Trees[sha] = tree; response = new { sha, truncated = false, tree = tree.Select(e => new { path = e.Path, mode = e.Mode, type = e.Type, sha = e.Sha }) };
            }
            else if (route == RepoPrefix + "git/commits" && method == "POST")
            {
                var sha = ObjectSha(data); var tree = Text(data, "tree"); var parent = data.GetProperty("parents")[0].GetString()!;
                Commits[sha] = (tree, parent, Text(data, "message")); response = new { sha, tree = new { sha = tree }, parents = new[] { new { sha = parent } }, message = Text(data, "message") };
            }
            else if (route == RepoPrefix + "git/refs" && method == "POST")
            {
                DurableIntents &= persisted()?.PublishState is not (null or "NONE");
                var branch = Text(data, "ref")["refs/heads/".Length..]; var sha = Text(data, "sha");
                if (Refs.ContainsKey(branch)) throw new GitHubApiException(422, "ALREADY_EXISTS");
                RefWrites++; Refs[branch] = sha;
                if (LoseRefResponse) { LoseRefResponse = false; throw new GitHubApiException(503, "RESPONSE_LOST"); }
                response = RefDocument(branch, sha);
            }
            else if (route == RepoPrefix + "pulls" && method == "GET")
                response = PullRequests.Skip((page - 1) * limit).Take(limit).Select(PrDocument).ToArray();
            else if (route == RepoPrefix + "pulls" && method == "POST")
            {
                DurableIntents &= persisted()?.PullRequestState is not (null or "NONE");
                var head = Text(data, "head"); if (head.Contains(':')) head = head[(head.IndexOf(':') + 1)..];
                var pr = (Number: PullRequests.Count + 1, Head: head, Base: Text(data, "base"), HeadSha: Refs[head], Body: Text(data, "body"));
                PrWrites++; PullRequests.Add(pr);
                if (LosePrResponse) { LosePrResponse = false; throw new GitHubApiException(503, "RESPONSE_LOST"); }
                response = PrDocument(pr);
            }
            else if (route.StartsWith(RepoPrefix + "pulls/", StringComparison.Ordinal) && method == "GET")
                response = PrDocument(PullRequests.Single(p => p.Number == int.Parse(route[(RepoPrefix + "pulls/").Length..])));
            else if (route.StartsWith(RepoPrefix + "actions/workflows/", StringComparison.Ordinal) && route.EndsWith("/dispatches", StringComparison.Ordinal) && method == "POST")
            {
                DurableIntents &= persisted()?.DispatchState is not (null or "NONE"); DispatchWrites++;
                if (RunOnDispatch is not null) AddRun(RunOnDispatch);
                if (LoseDispatchResponse) { LoseDispatchResponse = false; throw new GitHubApiException(503, "RESPONSE_LOST"); }
                response = new { };
            }
            else if (route.StartsWith(RepoPrefix + "actions/workflows/", StringComparison.Ordinal) && route.EndsWith("/runs", StringComparison.Ordinal) && method == "GET")
                response = new { total_count = Runs.Count, workflow_runs = Runs.OrderByDescending(r => r.Number).ThenByDescending(r => r.Id).Skip((page - 1) * limit).Take(limit).Select(r => r.Document()).ToArray() };
            else if (route.StartsWith(RepoPrefix + "actions/workflows/", StringComparison.Ordinal) && method == "GET")
                response = new { id = 501L, name = "CI", path = ".github/workflows/ci.yml", state = "active" };
            else if (route.StartsWith(RepoPrefix + "actions/runs/", StringComparison.Ordinal) && method == "GET")
            {
                var suffix = route[(RepoPrefix + "actions/runs/").Length..].Split('/'); var run = Runs.Single(r => r.Id == long.Parse(suffix[0]));
                if (suffix.Length == 1) response = run.Document();
                else if (suffix[^1] == "jobs")
                {
                    var attempt = suffix.Length >= 4 && suffix[1] == "attempts" ? int.Parse(suffix[2]) : run.Attempt;
                    JobRequests.Add((run.Id, attempt, page));
                    response = new { total_count = run.Jobs.Count, jobs = run.Jobs.Skip((page - 1) * limit).Take(limit).Select(j => new
                    {
                        id = j.Id, name = j.Name, status = j.Status, conclusion = j.Conclusion, run_id = run.Id, run_attempt = j.Attempt, head_sha = j.HeadSha,
                        steps = new[] { new { name = "Run regression", status = j.Status, conclusion = j.Conclusion, number = 1 } }
                    }).ToArray() };
                    var after = AfterJobsResponse; AfterJobsResponse = null; after?.Invoke();
                }
                else if (suffix.Length == 3 && suffix[1] == "attempts") response = run.Document();
                else throw new Exception("Unhandled fixture run route: " + path);
            }
            else throw new Exception("Unhandled fixture request: " + method + " " + path);
            return Task.FromResult(Json(response));
        }
    }
}
