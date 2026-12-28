using System.Text.Json;
using System.Text.RegularExpressions;

namespace DevDX.Core;

public sealed record GitHubOptions(string Repository, string BaseBranch, string Workflow,
    string[] RequiredJobs, string GhExe, string Event = "push", int PollSeconds = 10, int TimeoutMinutes = 30);

public sealed record GitHubCandidate(string Repository, string BaseBranch, string BaseSha, string Branch,
    string CommitSha, string TreeSha, string SourceSha256, long WorkflowId, string Workflow, string Event,
    string JobId, int Attempt, int Iteration, string PublishState = "NONE", string PullRequestState = "NONE",
    int? PullRequestNumber = null, string PullRequestUrl = "", string DispatchState = "NONE",
    long? RunId = null, int RunAttempt = 0, int SchemaVersion = 1);

public sealed record GitHubStepEvidence(string Name, string Status, string Conclusion, int Number);
public sealed record GitHubJobEvidence(long Id, string Name, string Status, string Conclusion, GitHubStepEvidence[] Steps);
public sealed record GitHubCiEvidence(bool Passed, string Repository, string CommitSha, string Branch,
    long WorkflowId, string Workflow, string Event, long RunId, int RunAttempt, string Status,
    string Conclusion, string RunUrl, GitHubJobEvidence[] Jobs, string Summary, string CheckedAt, int SchemaVersion = 1);

public interface IGitHubProjects
{
    Task CheckBaseline(GitHubOptions options, string baselineDirectory, CancellationToken token);
    Task<GitHubCandidate> Prepare(GitHubOptions options, string jobId, int attempt, int iteration,
        string baselineDirectory, string candidateDirectory, CancellationToken token);
    Task<GitHubCiEvidence> PublishAndVerify(GitHubOptions options, GitHubCandidate candidate,
        Action<GitHubCandidate> persist, CancellationToken token);
    Task VerifyCandidate(GitHubOptions options, GitHubCandidate candidate, string sourceDirectory, CancellationToken token);
    Task VerifyEvidence(GitHubOptions options, GitHubCandidate candidate, GitHubCiEvidence evidence, CancellationToken token);
}

public interface IGitHubTransport
{
    Task<JsonElement> Request(string method, string path, object? body, CancellationToken token);
}

public sealed class GitHubApiException(int statusCode, string code) : Exception(code)
{
    public int StatusCode { get; } = statusCode;
    public string Code { get; } = code;
}
