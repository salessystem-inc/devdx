using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DevDX.Core;

/// <summary>GitHub.com integration with immutable candidate branches and exact-source CI gates.</summary>
public sealed class GitHubProjects(IGitHubTransport transport, Func<TimeSpan, CancellationToken, Task>? delay = null) : IGitHubProjects
{
    const int MaxFiles = 5000;
    const long MaxBlobBytes = 16_000_000;
    const int MaxPages = 10;
    readonly Func<TimeSpan, CancellationToken, Task> wait = delay ?? Task.Delay;
    sealed record FileEntry(string Path, string Mode, string Sha, string Sha256);
    sealed record Snapshot(SortedDictionary<string, FileEntry> Files, string Digest);
    static string Prefix(GitHubOptions o) => "repos/" + o.Repository;
    static string Encode(string text) => Uri.EscapeDataString(text);
    public static GitHubProjects Create(GitHubOptions options, string controlDirectory)
    {
        GitHubValidation.Validate(options);
        return new(new GhApiTransport(options.GhExe, Path.Combine(controlDirectory, "github-control")));
    }
    static string Text(JsonElement json, string key, int max = 1000)
    {
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty(key, out var item) || item.ValueKind != JsonValueKind.String)
            throw new AgentFailure("BLOCKED_GITHUB_RESPONSE");
        var value = item.GetString()!;
        if (value.Length > max || value.Contains('\0')) throw new AgentFailure("BLOCKED_GITHUB_RESPONSE");
        return value;
    }
    static string OptionalText(JsonElement json, string key, int max = 1000)
    {
        if (!json.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null) return "";
        return Text(json, key, max);
    }
    static JsonElement Object(JsonElement json, string key)
    {
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty(key, out var item) || item.ValueKind != JsonValueKind.Object)
            throw new AgentFailure("BLOCKED_GITHUB_RESPONSE");
        return item;
    }
    static JsonElement[] Array(JsonElement json, string key, int maximum = 100000)
    {
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty(key, out var item) || item.ValueKind != JsonValueKind.Array || item.GetArrayLength() > maximum)
            throw new AgentFailure("BLOCKED_GITHUB_RESPONSE");
        return item.EnumerateArray().ToArray();
    }
    static long Number(JsonElement json, string key)
    {
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty(key, out var item) || item.ValueKind != JsonValueKind.Number || !item.TryGetInt64(out var value) || value < 0)
            throw new AgentFailure("BLOCKED_GITHUB_RESPONSE");
        return value;
    }
    static bool Bool(JsonElement json, string key)
    {
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty(key, out var item) || item.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new AgentFailure("BLOCKED_GITHUB_RESPONSE");
        return item.GetBoolean();
    }
    static string Sha(JsonElement json, string key = "sha")
    {
        var sha = Text(json, key, 40);
        if (!GitHubValidation.GitSha(sha)) throw new AgentFailure("BLOCKED_GITHUB_RESPONSE");
        return sha;
    }
    static AgentFailure ApiFailure(GitHubApiException e) => new(e.Code switch
    {
        "AUTH" => "PAUSED_GITHUB_AUTH", "QUOTA" => "PAUSED_GITHUB_QUOTA", "TIMEOUT" => "PAUSED_GITHUB_TIMEOUT",
        "OFFLINE" => "PAUSED_GITHUB_OFFLINE", "PERMISSION" => "BLOCKED_GITHUB_PERMISSION", _ => "BLOCKED_GITHUB_REQUEST"
    });
    async Task<JsonElement> Request(string method, string path, object? body, CancellationToken token)
    {
        try { return await transport.Request(method, path, body, token); }
        catch (GitHubApiException e) { throw ApiFailure(e); }
    }
    async Task<JsonElement?> GetOptional(string path, CancellationToken token)
    {
        try { return await transport.Request("GET", path, null, token); }
        catch (GitHubApiException e) when (e.StatusCode == 404) { return null; }
        catch (GitHubApiException e) { throw ApiFailure(e); }
    }
    static string Mode(string path) => !OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) &
        (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0 ? "100755" : "100644";
    static byte[] ReadBytes(string path, CancellationToken token)
    {
        using var input = SourceArchive.OpenSourceRead(path, token);
        if (input.Length > MaxBlobBytes) throw new AgentFailure("BLOCKED_GITHUB_FILE_LIMIT");
        var bytes = new byte[checked((int)input.Length)]; var offset = 0;
        while (offset < bytes.Length)
        {
            token.ThrowIfCancellationRequested();
            var count = input.Read(bytes, offset, Math.Min(65536, bytes.Length - offset));
            if (count == 0) throw new AgentFailure("BLOCKED_GITHUB_SOURCE_CHANGED");
            offset += count;
        }
        if (input.ReadByte() != -1) throw new AgentFailure("BLOCKED_GITHUB_SOURCE_CHANGED");
        return bytes;
    }
    static string BlobSha(byte[] bytes)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        hash.AppendData(Encoding.ASCII.GetBytes("blob " + bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\0"));
        hash.AppendData(bytes);
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }
    static Snapshot Local(string directory, CancellationToken token)
    {
        var manifest = SourceArchive.Manifest(directory, token);
        if (manifest.Count is 0 or > MaxFiles) throw new AgentFailure("BLOCKED_GITHUB_FILE_LIMIT");
        var files = new SortedDictionary<string, FileEntry>(StringComparer.Ordinal);
        foreach (var entry in manifest)
        {
            var path = Path.Combine(directory, entry.Key); var bytes = ReadBytes(path, token);
            var sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            if (entry.Value != sha256) throw new AgentFailure("BLOCKED_GITHUB_SOURCE_CHANGED");
            if (entry.Key.Split('/')[0].Equals(SourcePackage.MetadataDirectory, StringComparison.OrdinalIgnoreCase))
                throw new AgentFailure("BLOCKED_GITHUB_UNSUPPORTED_FILE");
            if (bytes.Length < 1024 && Encoding.UTF8.GetString(bytes).Replace("\r\n", "\n", StringComparison.Ordinal).StartsWith("version https://git-lfs.github.com/spec/v1\n", StringComparison.Ordinal))
                throw new AgentFailure("BLOCKED_GITHUB_UNSUPPORTED_FILE");
            files.Add(entry.Key, new(entry.Key, Mode(path), BlobSha(bytes), sha256));
        }
        var text = string.Concat(manifest.Select(f => f.Value + "  " + f.Key + "\n"));
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        if (!SourceArchive.Equal(manifest, SourceArchive.Manifest(directory, token))) throw new AgentFailure("BLOCKED_GITHUB_SOURCE_CHANGED");
        return new(files, digest);
    }
    static bool Equal(Snapshot left, Snapshot right) => left.Digest == right.Digest && left.Files.Count == right.Files.Count &&
        left.Files.All(p => right.Files.TryGetValue(p.Key, out var item) && item == p.Value);
    async Task EnsureRepository(GitHubOptions o, CancellationToken token)
    {
        var repo = await Request("GET", Prefix(o), null, token);
        if (!Text(repo, "full_name").Equals(o.Repository, StringComparison.OrdinalIgnoreCase)) throw new AgentFailure("BLOCKED_GITHUB_REPOSITORY");
        if (!Bool(Object(repo, "permissions"), "push") || Bool(repo, "archived") || Bool(repo, "disabled"))
            throw new AgentFailure("BLOCKED_GITHUB_PERMISSION");
    }
    async Task<long> Workflow(GitHubOptions o, CancellationToken token)
    {
        var workflow = await Request("GET", Prefix(o) + "/actions/workflows/" + Encode(Path.GetFileName(o.Workflow)), null, token);
        if (Text(workflow, "path") != o.Workflow || Text(workflow, "state") != "active" || Number(workflow, "id") == 0)
            throw new AgentFailure("BLOCKED_GITHUB_WORKFLOW");
        return Number(workflow, "id");
    }
    async Task<string?> Ref(GitHubOptions o, string branch, CancellationToken token)
    {
        var item = await GetOptional(Prefix(o) + "/git/ref/heads/" + Encode(branch), token);
        if (item is null) return null;
        if (Text(item.Value, "ref") != "refs/heads/" + branch || Text(Object(item.Value, "object"), "type") != "commit")
            throw new AgentFailure("BLOCKED_GITHUB_RESPONSE");
        return Sha(Object(item.Value, "object"));
    }
    async Task<(string Tree, string[] Parents)> Commit(GitHubOptions o, string sha, CancellationToken token)
    {
        var commit = await Request("GET", Prefix(o) + "/git/commits/" + sha, null, token);
        if (Sha(commit) != sha) throw new AgentFailure("BLOCKED_GITHUB_RESPONSE");
        return (Sha(Object(commit, "tree")), Array(commit, "parents", 100).Select(p => Sha(p)).ToArray());
    }
    async Task<SortedDictionary<string, FileEntry>> Tree(GitHubOptions o, string sha, CancellationToken token)
    {
        var tree = await Request("GET", Prefix(o) + "/git/trees/" + sha + "?recursive=1", null, token);
        if (Sha(tree) != sha || Bool(tree, "truncated")) throw new AgentFailure("BLOCKED_GITHUB_TREE_LIMIT");
        var result = new SortedDictionary<string, FileEntry>(StringComparer.Ordinal);
        var insensitive = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Array(tree, "tree", MaxFiles * 10))
        {
            var path = Text(item, "path", 500); var type = Text(item, "type", 20); var mode = Text(item, "mode", 10);
            if (type == "tree" && mode == "040000") continue;
            if (type != "blob" || mode is not ("100644" or "100755")) throw new AgentFailure("BLOCKED_GITHUB_UNSUPPORTED_FILE");
            if (!insensitive.Add(path) || result.Count >= MaxFiles) throw new AgentFailure("BLOCKED_GITHUB_TREE_LIMIT");
            result.Add(path, new(path, mode, Sha(item), ""));
        }
        return result;
    }
    static bool Matches(Snapshot local, SortedDictionary<string, FileEntry> remote) => local.Files.Count == remote.Count &&
        local.Files.All(p => remote.TryGetValue(p.Key, out var file) && file.Sha == p.Value.Sha && file.Mode == p.Value.Mode);

    static async Task<T> Timed<T>(GitHubOptions o, CancellationToken token, Func<CancellationToken, Task<T>> action)
    {
        GitHubValidation.Validate(o);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(o.TimeoutMinutes));
        try { return await action(timeout.Token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new AgentFailure("PAUSED_GITHUB_TIMEOUT"); }
    }
    static async Task Timed(GitHubOptions o, CancellationToken token, Func<CancellationToken, Task> action) =>
        await Timed(o, token, async ct => { await action(ct); return true; });

    public Task CheckBaseline(GitHubOptions o, string baselineDirectory, CancellationToken token) => Timed(o, token, async ct =>
    {
        var baseline = Local(baselineDirectory, ct);
        if (!baseline.Files.ContainsKey(o.Workflow)) throw new AgentFailure("BLOCKED_GITHUB_WORKFLOW");
        await EnsureRepository(o, ct);
        await Workflow(o, ct);
        var baseSha = await Ref(o, o.BaseBranch, ct) ?? throw new AgentFailure("BLOCKED_GITHUB_BASELINE");
        var commit = await Commit(o, baseSha, ct);
        if (!Matches(baseline, await Tree(o, commit.Tree, ct))) throw new AgentFailure("BLOCKED_GITHUB_BASELINE");
    });

    public Task<GitHubCandidate> Prepare(GitHubOptions o, string jobId, int attempt, int iteration,
        string baselineDirectory, string candidateDirectory, CancellationToken token) =>
        Timed(o, token, ct => PrepareCore(o, jobId, attempt, iteration, baselineDirectory, candidateDirectory, ct));

    async Task<GitHubCandidate> PrepareCore(GitHubOptions o, string jobId, int attempt, int iteration,
        string baselineDirectory, string candidateDirectory, CancellationToken token)
    {
        GitHubValidation.Validate(o);
        if (!Guid.TryParseExact(jobId, "N", out _) || attempt < 1 || iteration is < 1 or > 20) throw new ArgumentException("Invalid candidate identity");
        var baseline = Local(baselineDirectory, token); var source = Local(candidateDirectory, token);
        var baselineCi = baseline.Files.Where(p => p.Key.StartsWith(".github/", StringComparison.OrdinalIgnoreCase)).ToArray();
        var candidateCi = source.Files.Where(p => p.Key.StartsWith(".github/", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (!baselineCi.SequenceEqual(candidateCi) || !baseline.Files.ContainsKey(o.Workflow)) throw new AgentFailure("BLOCKED_GITHUB_WORKFLOW");
        await EnsureRepository(o, token);
        var workflowId = await Workflow(o, token);
        var baseSha = await Ref(o, o.BaseBranch, token) ?? throw new AgentFailure("BLOCKED_GITHUB_BASELINE");
        var baseCommit = await Commit(o, baseSha, token);
        var baseTree = await Tree(o, baseCommit.Tree, token);
        if (!Matches(baseline, baseTree)) throw new AgentFailure("BLOCKED_GITHUB_BASELINE");
        var entries = new List<object>();
        foreach (var file in source.Files.Values)
        {
            token.ThrowIfCancellationRequested();
            if (!baseTree.TryGetValue(file.Path, out var old) || old.Sha != file.Sha)
            {
                var bytes = ReadBytes(Path.Combine(candidateDirectory, file.Path), token);
                if (BlobSha(bytes) != file.Sha) throw new AgentFailure("BLOCKED_GITHUB_SOURCE_CHANGED");
                var blob = await Request("POST", Prefix(o) + "/git/blobs", new { content = Convert.ToBase64String(bytes), encoding = "base64" }, token);
                if (Sha(blob) != file.Sha) throw new AgentFailure("BLOCKED_GITHUB_RESPONSE");
            }
            entries.Add(new { path = file.Path, mode = file.Mode, type = "blob", sha = file.Sha });
        }
        var createdTree = await Request("POST", Prefix(o) + "/git/trees", new { tree = entries.ToArray() }, token);
        var treeSha = Sha(createdTree);
        if (!Matches(source, await Tree(o, treeSha, token))) throw new AgentFailure("BLOCKED_GITHUB_SOURCE_CHANGED");
        if (await Ref(o, o.BaseBranch, token) != baseSha) throw new AgentFailure("BLOCKED_GITHUB_BASE_CHANGED");
        var createdCommit = await Request("POST", Prefix(o) + "/git/commits", new
        {
            message = $"DevDX candidate {jobId} / attempt {attempt} / iteration {iteration}", tree = treeSha, parents = new[] { baseSha }
        }, token);
        var commitSha = Sha(createdCommit);
        var confirmed = await Commit(o, commitSha, token);
        if (confirmed.Tree != treeSha || !confirmed.Parents.SequenceEqual(new[] { baseSha }) || !Equal(source, Local(candidateDirectory, token)))
            throw new AgentFailure("BLOCKED_GITHUB_SOURCE_CHANGED");
        var candidate = new GitHubCandidate(o.Repository, o.BaseBranch, baseSha, GitHubValidation.CandidateBranch(jobId, attempt, iteration),
            commitSha, treeSha, source.Digest, workflowId, o.Workflow, o.Event, jobId, attempt, iteration);
        GitHubValidation.ValidateCandidate(candidate, o);
        return candidate;
    }

    public Task VerifyCandidate(GitHubOptions o, GitHubCandidate candidate, string sourceDirectory, CancellationToken token) =>
        Timed(o, token, ct => VerifyCandidateCore(o, candidate, sourceDirectory, ct));
    async Task VerifyCandidateCore(GitHubOptions o, GitHubCandidate candidate, string sourceDirectory, CancellationToken token)
    {
        GitHubValidation.ValidateCandidate(candidate, o);
        var source = Local(sourceDirectory, token);
        if (source.Digest != candidate.SourceSha256) throw new AgentFailure("BLOCKED_GITHUB_SOURCE_CHANGED");
        var commit = await Commit(o, candidate.CommitSha, token);
        if (commit.Tree != candidate.TreeSha || !commit.Parents.SequenceEqual(new[] { candidate.BaseSha }) ||
            !Matches(source, await Tree(o, candidate.TreeSha, token))) throw new AgentFailure("BLOCKED_GITHUB_SOURCE_CHANGED");
        await VerifyRemoteIdentity(o, candidate, token, requirePublished: candidate.PublishState == "CONFIRMED");
    }
    async Task VerifyRemoteIdentity(GitHubOptions o, GitHubCandidate c, CancellationToken token, bool requirePublished)
    {
        if (await Workflow(o, token) != c.WorkflowId) throw new AgentFailure("BLOCKED_GITHUB_WORKFLOW");
        if (await Ref(o, c.BaseBranch, token) != c.BaseSha) throw new AgentFailure("BLOCKED_GITHUB_BASE_CHANGED");
        var sha = await Ref(o, c.Branch, token);
        if (sha is not null && sha != c.CommitSha || requirePublished && sha is null)
            throw new AgentFailure("BLOCKED_GITHUB_BRANCH_CHANGED");
        if (c.PullRequestState == "CONFIRMED")
        {
            var pr = await Request("GET", Prefix(o) + "/pulls/" + c.PullRequestNumber, null, token);
            CheckPr(o, c, pr);
        }
    }
    static string Marker(GitHubCandidate c) => $"<!-- devdx:{c.JobId}:{c.Attempt}:{c.Iteration}:{c.CommitSha} -->";
    static void CheckPr(GitHubOptions o, GitHubCandidate c, JsonElement pr)
    {
        var number = Number(pr, "number"); var head = Object(pr, "head"); var basis = Object(pr, "base");
        if (number is <= 0 or > int.MaxValue || Text(pr, "state") != "open" || Text(head, "ref") != c.Branch || Sha(head) != c.CommitSha ||
            !Text(Object(head, "repo"), "full_name").Equals(o.Repository, StringComparison.OrdinalIgnoreCase) ||
            Text(basis, "ref") != c.BaseBranch || Sha(basis) != c.BaseSha ||
            !Text(Object(basis, "repo"), "full_name").Equals(o.Repository, StringComparison.OrdinalIgnoreCase) ||
            !Text(pr, "html_url").Equals($"https://github.com/{o.Repository}/pull/{number}", StringComparison.OrdinalIgnoreCase) ||
            !Text(pr, "body", 65536).Contains(Marker(c), StringComparison.Ordinal) || c.PullRequestNumber is not null && c.PullRequestNumber != number)
            throw new AgentFailure("BLOCKED_GITHUB_PR_CHANGED");
    }
    async Task<JsonElement?> FindPr(GitHubOptions o, GitHubCandidate c, CancellationToken token)
    {
        JsonElement? found = null;
        for (var page = 1; page <= MaxPages; page++)
        {
            var list = await Request("GET", Prefix(o) + "/pulls?state=all&head=" + Encode(o.Repository.Split('/')[0] + ":" + c.Branch) +
                "&base=" + Encode(c.BaseBranch) + "&per_page=100&page=" + page, null, token);
            if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > 100) throw new AgentFailure("BLOCKED_GITHUB_RESPONSE");
            foreach (var pr in list.EnumerateArray())
            {
                CheckPr(o, c, pr);
                if (found is not null) throw new AgentFailure("BLOCKED_GITHUB_PR_CHANGED");
                found = pr.Clone();
            }
            if (list.GetArrayLength() < 100) return found;
        }
        throw new AgentFailure("BLOCKED_GITHUB_PAGE_LIMIT");
    }
    async Task<GitHubCandidate> Publish(GitHubOptions o, GitHubCandidate c, Action<GitHubCandidate> persist, CancellationToken token)
    {
        await VerifyRemoteIdentity(o, c, token, requirePublished: c.PublishState == "CONFIRMED");
        var branchSha = await Ref(o, c.Branch, token);
        if (branchSha is null)
        {
            if (c.PublishState != "NONE") throw new AgentFailure("PAUSED_GITHUB_UNCERTAIN");
            c = c with { PublishState = "INTENT" }; persist(c);
            try
            {
                await transport.Request("POST", Prefix(o) + "/git/refs", new { @ref = "refs/heads/" + c.Branch, sha = c.CommitSha }, token);
            }
            catch (GitHubApiException e)
            {
                var actual = await Ref(o, c.Branch, token);
                if (actual != c.CommitSha)
                {
                    if (e.StatusCode is >= 400 and < 500 && e.StatusCode != 409 && e.StatusCode != 422)
                    { c = c with { PublishState = "NONE" }; persist(c); throw ApiFailure(e); }
                    throw new AgentFailure(actual is null ? "PAUSED_GITHUB_UNCERTAIN" : "BLOCKED_GITHUB_BRANCH_CHANGED");
                }
            }
            if (await Ref(o, c.Branch, token) != c.CommitSha) throw new AgentFailure("PAUSED_GITHUB_UNCERTAIN");
        }
        else if (branchSha != c.CommitSha) throw new AgentFailure("BLOCKED_GITHUB_BRANCH_CHANGED");
        if (c.PublishState != "CONFIRMED") { c = c with { PublishState = "CONFIRMED" }; persist(c); }
        var pr = c.PullRequestState == "CONFIRMED"
            ? await Request("GET", Prefix(o) + "/pulls/" + c.PullRequestNumber, null, token)
            : await FindPr(o, c, token);
        if (pr is null)
        {
            if (c.PullRequestState != "NONE") throw new AgentFailure("PAUSED_GITHUB_UNCERTAIN");
            c = c with { PullRequestState = "INTENT" }; persist(c);
            try
            {
                pr = await transport.Request("POST", Prefix(o) + "/pulls", new
                {
                    title = $"DevDX candidate / attempt {c.Attempt} / iteration {c.Iteration}", head = c.Branch, @base = c.BaseBranch,
                    body = Marker(c) + "\n\nDevDX frozen candidate. Commit: `" + c.CommitSha + "`.\n\nIndependent review, required CI jobs, and source-package consistency must pass before approval.\n\n自動作成された候補です。独立レビュー・必須 CI・ソース ZIP の整合性を確認してから承認してください。"
                }, token);
            }
            catch (GitHubApiException e)
            {
                pr = await FindPr(o, c, token);
                if (pr is null)
                {
                    if (e.StatusCode is >= 400 and < 500) { c = c with { PullRequestState = "NONE" }; persist(c); throw ApiFailure(e); }
                    throw new AgentFailure("PAUSED_GITHUB_UNCERTAIN");
                }
            }
        }
        CheckPr(o, c, pr.Value);
        if (c.PullRequestState != "CONFIRMED")
        {
            c = c with { PullRequestState = "CONFIRMED", PullRequestNumber = checked((int)Number(pr.Value, "number")), PullRequestUrl = $"https://github.com/{o.Repository}/pull/{Number(pr.Value, "number")}" };
            persist(c);
        }
        return c;
    }
    static void CheckRun(GitHubCandidate c, JsonElement run)
    {
        if (Number(run, "id") == 0 || Number(run, "run_number") == 0 || Number(run, "run_attempt") is < 1 or > int.MaxValue || Number(run, "workflow_id") != c.WorkflowId ||
            Sha(run, "head_sha") != c.CommitSha || Text(run, "head_branch") != c.Branch || Text(run, "event") != c.Event ||
            Text(run, "path") != c.Workflow || !Text(Object(run, "repository"), "full_name").Equals(c.Repository, StringComparison.OrdinalIgnoreCase) ||
            !Text(Object(run, "head_repository"), "full_name").Equals(c.Repository, StringComparison.OrdinalIgnoreCase) ||
            !Text(run, "html_url").Equals($"https://github.com/{c.Repository}/actions/runs/{Number(run, "id")}", StringComparison.OrdinalIgnoreCase))
            throw new AgentFailure("BLOCKED_GITHUB_RUN_MISMATCH");
    }
    async Task<JsonElement?> LatestRun(GitHubOptions o, GitHubCandidate c, CancellationToken token)
    {
        var collected = new Dictionary<long, JsonElement>();
        long total = -1;
        for (var page = 1; page <= MaxPages; page++)
        {
            var response = await Request("GET", Prefix(o) + "/actions/workflows/" + c.WorkflowId + "/runs?head_sha=" + c.CommitSha +
                "&branch=" + Encode(c.Branch) + "&event=" + Encode(c.Event) + "&per_page=100&page=" + page, null, token);
            var count = Number(response, "total_count");
            if (count > MaxPages * 100) throw new AgentFailure("BLOCKED_GITHUB_PAGE_LIMIT");
            if (total >= 0 && total != count) throw new AgentFailure("PAUSED_GITHUB_CHANGED");
            total = count;
            var runs = Array(response, "workflow_runs", 100);
            foreach (var run in runs)
            {
                CheckRun(c, run);
                if (!collected.TryAdd(Number(run, "id"), run.Clone())) throw new AgentFailure("PAUSED_GITHUB_CHANGED");
            }
            if (collected.Count == total)
                return collected.Count == 0 ? null : collected.Values.OrderByDescending(r => Number(r, "run_number")).ThenByDescending(r => Number(r, "id")).First();
            if (runs.Length == 0 || collected.Count > total) throw new AgentFailure("BLOCKED_GITHUB_RESPONSE");
        }
        throw new AgentFailure("BLOCKED_GITHUB_PAGE_LIMIT");
    }
    async Task<GitHubJobEvidence[]> Jobs(GitHubOptions o, GitHubCandidate c, long runId, int attempt, CancellationToken token)
    {
        var jobs = new Dictionary<long, GitHubJobEvidence>(); long total = -1;
        for (var page = 1; page <= MaxPages; page++)
        {
            var response = await Request("GET", Prefix(o) + "/actions/runs/" + runId + "/attempts/" + attempt + "/jobs?per_page=100&page=" + page, null, token);
            var count = Number(response, "total_count");
            if (count > MaxPages * 100) throw new AgentFailure("BLOCKED_GITHUB_PAGE_LIMIT");
            if (total >= 0 && total != count) throw new AgentFailure("PAUSED_GITHUB_CHANGED");
            total = count;
            var pageJobs = Array(response, "jobs", 100);
            foreach (var job in pageJobs)
            {
                if (Number(job, "run_id") != runId || Number(job, "run_attempt") != attempt || Sha(job, "head_sha") != c.CommitSha)
                    throw new AgentFailure("BLOCKED_GITHUB_RUN_MISMATCH");
                var name = Text(job, "name", 200);
                if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl)) throw new AgentFailure("BLOCKED_GITHUB_RESPONSE");
                var steps = Array(job, "steps", 1000).Select(step => new GitHubStepEvidence(Text(step, "name", 500),
                    Text(step, "status", 32), OptionalText(step, "conclusion", 32), checked((int)Number(step, "number")))).ToArray();
                var item = new GitHubJobEvidence(Number(job, "id"), name, Text(job, "status", 32), OptionalText(job, "conclusion", 32), steps);
                if (item.Id <= 0 || !jobs.TryAdd(item.Id, item)) throw new AgentFailure("PAUSED_GITHUB_CHANGED");
            }
            if (jobs.Count == total) return jobs.Values.OrderBy(j => j.Id).ToArray();
            if (pageJobs.Length == 0 || jobs.Count > total) throw new AgentFailure("BLOCKED_GITHUB_RESPONSE");
        }
        throw new AgentFailure("BLOCKED_GITHUB_PAGE_LIMIT");
    }
    static GitHubCiEvidence Evidence(GitHubOptions o, GitHubCandidate c, JsonElement run, GitHubJobEvidence[] jobs)
    {
        var conclusion = OptionalText(run, "conclusion", 32);
        var passed = conclusion == "success" && o.RequiredJobs.All(name =>
        {
            var matches = jobs.Where(j => j.Name == name).ToArray();
            return matches.Length == 1 && matches[0].Status == "completed" && matches[0].Conclusion == "success";
        });
        var details = new StringBuilder();
        details.Append("GitHub CI: ").Append(conclusion).Append(". Commit ").Append(c.CommitSha).Append("; run ").Append(Number(run, "id"))
            .Append(" attempt ").Append(Number(run, "run_attempt")).AppendLine(".");
        foreach (var name in o.RequiredJobs)
        {
            var matches = jobs.Where(j => j.Name == name).ToArray();
            if (matches.Length != 1) details.Append("Required job '").Append(name).Append("': ").Append(matches.Length == 0 ? "missing" : "ambiguous duplicate name").AppendLine(".");
            else
            {
                var job = matches[0];
                details.Append("Required job '").Append(name).Append("': ").Append(job.Status).Append('/').Append(job.Conclusion).AppendLine(".");
                foreach (var step in job.Steps.Where(s => s.Conclusion is not ("" or "success" or "skipped")).Take(10))
                {
                    // Metadata only: raw logs/annotations can contain credentials or customer data.
                    details.Append("  Step ").Append(step.Number).Append(" '").Append(step.Name.Replace('\n', ' ').Replace('\r', ' ')).Append("': ").Append(step.Conclusion).AppendLine(".");
                    if (details.Length > 16000) break;
                }
            }
            if (details.Length > 16000) break;
        }
        if (details.Length > 18000) details.Length = 18000;
        return new(passed, c.Repository, c.CommitSha, c.Branch, c.WorkflowId, c.Workflow, c.Event, Number(run, "id"),
            checked((int)Number(run, "run_attempt")), Text(run, "status", 32), conclusion,
            $"https://github.com/{c.Repository}/actions/runs/{Number(run, "id")}", jobs, details.ToString(), DateTimeOffset.UtcNow.ToString("O"));
    }
    public async Task<GitHubCiEvidence> PublishAndVerify(GitHubOptions o, GitHubCandidate candidate,
        Action<GitHubCandidate> persist, CancellationToken token)
    {
        GitHubValidation.ValidateCandidate(candidate, o);
        ArgumentNullException.ThrowIfNull(persist);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(o.TimeoutMinutes));
        var ct = timeout.Token;
        var c = candidate;
        void Save(GitHubCandidate next) { GitHubValidation.ValidateCandidate(next, o); persist(next); c = next; }
        try
        {
            c = await Publish(o, c, Save, ct);
            if (c.Event == "workflow_dispatch" && c.DispatchState == "NONE")
            {
                var prior = await LatestRun(o, c, ct);
                if (prior is not null) Save(c with { DispatchState = "CONFIRMED" });
                else
                {
                    Save(c with { DispatchState = "INTENT" });
                    try
                    {
                        await transport.Request("POST", Prefix(o) + "/actions/workflows/" + c.WorkflowId + "/dispatches", new { @ref = c.Branch }, ct);
                        Save(c with { DispatchState = "CONFIRMED" });
                    }
                    catch (GitHubApiException e)
                    {
                        if (e.StatusCode is >= 400 and < 500)
                        { Save(c with { DispatchState = "NONE" }); throw ApiFailure(e); }
                        // The request may already have started a run. Persisted INTENT forbids
                        // replay; only exact-identity run discovery can resolve the uncertainty.
                    }
                }
            }
            var maximumPolls = checked(o.TimeoutMinutes * 60 / o.PollSeconds + 1);
            for (var poll = 0; poll < maximumPolls; poll++)
            {
                ct.ThrowIfCancellationRequested();
                await VerifyRemoteIdentity(o, c, ct, requirePublished: true);
                var latest = await LatestRun(o, c, ct);
                if (latest is not null)
                {
                    var listed = latest.Value; var runId = Number(listed, "id");
                    var run = await Request("GET", Prefix(o) + "/actions/runs/" + runId, null, ct);
                    CheckRun(c, run);
                    if (Number(run, "id") != runId) throw new AgentFailure("BLOCKED_GITHUB_RUN_MISMATCH");
                    var attempt = checked((int)Number(run, "run_attempt"));
                    if (c.RunId is not null && (runId < c.RunId || runId == c.RunId && attempt < c.RunAttempt))
                        throw new AgentFailure("PAUSED_GITHUB_CHANGED");
                    if (c.RunId != runId || c.RunAttempt != attempt || c.Event == "workflow_dispatch" && c.DispatchState != "CONFIRMED")
                        Save(c with { RunId = runId, RunAttempt = attempt, DispatchState = c.Event == "workflow_dispatch" ? "CONFIRMED" : "NONE" });
                    if (Text(run, "status", 32) == "completed")
                    {
                        var jobs = await Jobs(o, c, runId, attempt, ct);
                        var verifyRun = await Request("GET", Prefix(o) + "/actions/runs/" + runId, null, ct);
                        CheckRun(c, verifyRun);
                        var newest = await LatestRun(o, c, ct);
                        if (Number(verifyRun, "id") == runId && Number(verifyRun, "run_attempt") == attempt && Text(verifyRun, "status", 32) == "completed" &&
                            OptionalText(verifyRun, "conclusion", 32) == OptionalText(run, "conclusion", 32) && newest is not null &&
                            Number(newest.Value, "id") == runId && Number(newest.Value, "run_attempt") == attempt)
                        {
                            var evidence = Evidence(o, c, verifyRun, jobs);
                            GitHubValidation.ValidateEvidence(evidence, c, o);
                            await VerifyRemoteIdentity(o, c, ct, requirePublished: true);
                            var finalLatest = await LatestRun(o, c, ct);
                            if (finalLatest is not null && Number(finalLatest.Value, "id") == runId &&
                                Number(finalLatest.Value, "run_attempt") == attempt && Text(finalLatest.Value, "status", 32) == "completed" &&
                                OptionalText(finalLatest.Value, "conclusion", 32) == evidence.Conclusion)
                                return evidence;
                        }
                    }
                }
                if (poll + 1 < maximumPolls) await wait(TimeSpan.FromSeconds(o.PollSeconds), ct);
            }
            throw new AgentFailure(c.DispatchState == "INTENT" ? "PAUSED_GITHUB_UNCERTAIN" : "PAUSED_GITHUB_TIMEOUT");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new AgentFailure(c.DispatchState == "INTENT" ? "PAUSED_GITHUB_UNCERTAIN" : "PAUSED_GITHUB_TIMEOUT"); }
    }

    public Task VerifyEvidence(GitHubOptions o, GitHubCandidate c, GitHubCiEvidence evidence, CancellationToken token) =>
        Timed(o, token, ct => VerifyEvidenceCore(o, c, evidence, ct));
    async Task VerifyEvidenceCore(GitHubOptions o, GitHubCandidate c, GitHubCiEvidence evidence, CancellationToken token)
    {
        GitHubValidation.ValidateEvidence(evidence, c, o);
        await VerifyRemoteIdentity(o, c, token, requirePublished: true);
        var latest = await LatestRun(o, c, token);
        if (latest is null || Number(latest.Value, "id") != evidence.RunId || Number(latest.Value, "run_attempt") != evidence.RunAttempt)
            throw new AgentFailure("PAUSED_GITHUB_CHANGED");
        var run = await Request("GET", Prefix(o) + "/actions/runs/" + evidence.RunId, null, token);
        CheckRun(c, run);
        if (Number(run, "id") != evidence.RunId || Number(run, "run_attempt") != evidence.RunAttempt || Text(run, "status", 32) != "completed")
            throw new AgentFailure("PAUSED_GITHUB_CHANGED");
        var current = Evidence(o, c, run, await Jobs(o, c, evidence.RunId, evidence.RunAttempt, token)) with { CheckedAt = evidence.CheckedAt };
        GitHubValidation.ValidateEvidence(current, c, o);
        if (JsonSerializer.Serialize(current) != JsonSerializer.Serialize(evidence)) throw new AgentFailure("PAUSED_GITHUB_CHANGED");
        await VerifyRemoteIdentity(o, c, token, requirePublished: true);
        var finalLatest = await LatestRun(o, c, token);
        if (finalLatest is null || Number(finalLatest.Value, "id") != evidence.RunId || Number(finalLatest.Value, "run_attempt") != evidence.RunAttempt ||
            Text(finalLatest.Value, "status", 32) != "completed" || OptionalText(finalLatest.Value, "conclusion", 32) != evidence.Conclusion)
            throw new AgentFailure("PAUSED_GITHUB_CHANGED");
    }
}
