using System.Text.RegularExpressions;

namespace DevDX.Core;

public static class GitHubValidation
{
    public static bool GitSha(string? value) => value is not null && Regex.IsMatch(value, @"\A[0-9a-f]{40}\z");
    public static bool Sha256(string? value) => value is not null && Regex.IsMatch(value, @"\A[0-9a-f]{64}\z");
    public static string CandidateBranch(string jobId, int attempt, int iteration) => $"devdx/{jobId}/a{attempt}/i{iteration}";

    public static void Validate(GitHubOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Repository is null || !Regex.IsMatch(options.Repository, @"\A[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9_.-]{1,100}\z") ||
            options.Repository.Split('/')[1] is "." or ".." || options.Repository.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("GitHub repository must be owner/repository without a URL or .git suffix");
        if (!Branch(options.BaseBranch) || options.BaseBranch.StartsWith("devdx/", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Invalid GitHub base branch");
        if (options.Workflow is null || !Regex.IsMatch(options.Workflow, @"\A\.github/workflows/[A-Za-z0-9_.-]+\.ya?ml\z") ||
            options.Workflow.Length > 200 || options.Workflow.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException("GitHub workflow must be .github/workflows/name.yml or .yaml");
        if (options.RequiredJobs is null || options.RequiredJobs.Length is < 1 or > 100 ||
            options.RequiredJobs.Any(n => string.IsNullOrWhiteSpace(n) || n.Length > 200 || n.Any(char.IsControl) || n.Trim() != n) ||
            options.RequiredJobs.Distinct(StringComparer.Ordinal).Count() != options.RequiredJobs.Length)
            throw new ArgumentException("At least one unique exact required GitHub job name is required");
        if (options.Event is not ("push" or "workflow_dispatch") || options.PollSeconds is < 1 or > 60 || options.TimeoutMinutes is < 1 or > 120)
            throw new ArgumentException("Invalid GitHub event, poll interval or timeout");
        if (string.IsNullOrWhiteSpace(options.GhExe) || options.GhExe.Length > 32767 || options.GhExe.Contains('\0'))
            throw new ArgumentException("GitHub CLI executable is required");
    }

    static bool Branch(string? branch) => branch is not null && branch.Length is > 0 and <= 200 &&
        Regex.IsMatch(branch, @"\A[A-Za-z0-9_][A-Za-z0-9_./-]*\z") && !branch.EndsWith('.') &&
        !branch.Contains("..", StringComparison.Ordinal) && branch.Split('/').All(p => p.Length > 0 && !p.StartsWith('.') && !p.EndsWith(".lock", StringComparison.OrdinalIgnoreCase));

    public static void ValidateCandidate(GitHubCandidate c)
    {
        ArgumentNullException.ThrowIfNull(c);
        if (c.SchemaVersion != 1 || !Guid.TryParseExact(c.JobId, "N", out _) || c.Attempt < 1 || c.Iteration is < 1 or > 20 ||
            c.Branch != CandidateBranch(c.JobId, c.Attempt, c.Iteration) || !GitSha(c.BaseSha) || !GitSha(c.CommitSha) || !GitSha(c.TreeSha) ||
            !Sha256(c.SourceSha256) || c.WorkflowId <= 0 || c.PublishState is not ("NONE" or "INTENT" or "CONFIRMED") ||
            c.PullRequestState is not ("NONE" or "INTENT" or "CONFIRMED") || c.DispatchState is not ("NONE" or "INTENT" or "CONFIRMED") ||
            c.RunId is <= 0 || c.RunAttempt < 0 || c.RunId is null && c.RunAttempt != 0 || c.RunId is not null && c.RunAttempt == 0 ||
            c.PullRequestUrl is null || c.PullRequestNumber is <= 0)
            throw new AgentFailure("BLOCKED_GITHUB_STATE");
        try { Validate(new(c.Repository, c.BaseBranch, c.Workflow, ["validation"], "gh", c.Event)); }
        catch (ArgumentException) { throw new AgentFailure("BLOCKED_GITHUB_STATE"); }
        if (c.PullRequestState != "NONE" && c.PublishState != "CONFIRMED" ||
            c.RunId is not null && (c.PublishState != "CONFIRMED" || c.PullRequestState != "CONFIRMED" || c.Event == "workflow_dispatch" && c.DispatchState == "NONE") ||
            c.PullRequestState == "CONFIRMED" && (c.PublishState != "CONFIRMED" || c.PullRequestNumber is null ||
                c.PullRequestUrl != $"https://github.com/{c.Repository}/pull/{c.PullRequestNumber}") ||
            c.PullRequestState != "CONFIRMED" && (c.PullRequestNumber is not null || c.PullRequestUrl.Length != 0) ||
            c.DispatchState != "NONE" && (c.Event != "workflow_dispatch" || c.PullRequestState != "CONFIRMED"))
            throw new AgentFailure("BLOCKED_GITHUB_STATE");
    }

    public static void ValidateCandidate(GitHubCandidate candidate, GitHubOptions options)
    {
        Validate(options); ValidateCandidate(candidate);
        if (candidate.Repository != options.Repository || candidate.BaseBranch != options.BaseBranch || candidate.Workflow != options.Workflow || candidate.Event != options.Event)
            throw new AgentFailure("BLOCKED_GITHUB_STATE");
    }

    public static void VerifyEvidence(GitHubOptions options, GitHubCandidate candidate, GitHubCiEvidence evidence) => ValidateEvidence(evidence, candidate, options);

    public static void ValidateEvidence(GitHubCiEvidence evidence, GitHubCandidate candidate, GitHubOptions options)
    {
        ValidateCandidate(candidate, options);
        if (evidence is null || evidence.SchemaVersion != 1 || evidence.Repository != candidate.Repository || evidence.CommitSha != candidate.CommitSha ||
            evidence.Branch != candidate.Branch || evidence.WorkflowId != candidate.WorkflowId || evidence.Workflow != candidate.Workflow || evidence.Event != candidate.Event ||
            evidence.RunId <= 0 || evidence.RunAttempt < 1 || evidence.RunId != candidate.RunId || evidence.RunAttempt != candidate.RunAttempt ||
            evidence.RunUrl != $"https://github.com/{candidate.Repository}/actions/runs/{evidence.RunId}" || evidence.Status != "completed" ||
            evidence.Conclusion is null || evidence.Summary is null || evidence.Summary.Length > 20000 || evidence.Jobs is null || evidence.Jobs.Length > 1000 ||
            !DateTimeOffset.TryParse(evidence.CheckedAt, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out _) ||
            candidate.PublishState != "CONFIRMED" || candidate.PullRequestState != "CONFIRMED" || candidate.Event == "workflow_dispatch" && candidate.DispatchState == "NONE")
            throw new AgentFailure("BLOCKED_GITHUB_EVIDENCE");
        if (evidence.Jobs.Any(j => j is null) || evidence.Jobs.Select(j => j.Id).Distinct().Count() != evidence.Jobs.Length || evidence.Jobs.Any(j =>
                j.Id <= 0 || string.IsNullOrWhiteSpace(j.Name) || j.Name.Length > 200 || j.Name.Any(char.IsControl) || j.Status is null || j.Conclusion is null ||
                j.Steps is null || j.Steps.Length > 1000 || j.Steps.Any(s => s is null || s.Number < 1 || string.IsNullOrWhiteSpace(s.Name) || s.Name.Length > 500 || s.Status is null || s.Conclusion is null)))
            throw new AgentFailure("BLOCKED_GITHUB_EVIDENCE");
        var passes = evidence.Conclusion == "success" && options.RequiredJobs.All(name =>
        {
            var matches = evidence.Jobs.Where(j => j.Name == name).ToArray();
            return matches.Length == 1 && matches[0].Status == "completed" && matches[0].Conclusion == "success";
        });
        if (passes != evidence.Passed) throw new AgentFailure("BLOCKED_GITHUB_EVIDENCE");
    }
}
