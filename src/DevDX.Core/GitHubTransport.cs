using System.Text.Json;
using System.Text.RegularExpressions;

namespace DevDX.Core;

/// <summary>Uses gh authentication; token values and raw diagnostics are never persisted or returned.</summary>
public sealed class GhApiTransport : IGitHubTransport
{
    readonly string executable;
    readonly string directory;
    public GhApiTransport(string executable, string controlDirectory)
    {
        ProcessRunner.ValidateExecutable(executable);
        this.executable = executable;
        directory = Path.GetFullPath(controlDirectory);
        Directory.CreateDirectory(directory);
    }

    public async Task<JsonElement> Request(string method, string path, object? body, CancellationToken token)
    {
        if (method is not ("GET" or "POST") || !path.StartsWith("repos/", StringComparison.Ordinal) ||
            path.Length > 2000 || path.Any(char.IsControl) || path.Contains('\\') || path.Contains('{') || path.Contains('}'))
            throw new AgentFailure("BLOCKED_GITHUB_REQUEST");
        string[] args = body is null
            ? ["api", "--hostname", "github.com", "--method", method, "--include", "--header", "Accept: application/vnd.github+json", "--header", "X-GitHub-Api-Version: 2022-11-28", path]
            : ["api", "--hostname", "github.com", "--method", method, "--include", "--header", "Accept: application/vnd.github+json", "--header", "X-GitHub-Api-Version: 2022-11-28", "--input", "-", path];
        ProcResult result;
        try
        {
            // This process is the connector, not an AI/test process. Its official gh credential
            // environment is needed; its working directory is outside every untrusted workspace.
            result = await ProcessRunner.Run(executable, args, directory, TimeSpan.FromMinutes(2), token,
                body is null ? null : JsonSerializer.Serialize(body), stripApiKeys: false);
        }
        catch (AgentFailure e) when (e.Code == "PROCESS_TIMEOUT") { throw new GitHubApiException(0, "TIMEOUT"); }
        var normalized = result.Output.Replace("\r\n", "\n", StringComparison.Ordinal);
        var headerEnd = normalized.IndexOf("\n\n", StringComparison.Ordinal);
        var firstLineEnd = normalized.IndexOf('\n');
        var firstLine = firstLineEnd < 0 ? normalized : normalized[..firstLineEnd];
        var statusMatch = Regex.Match(firstLine, @"\AHTTP/[0-9.]+ ([0-9]{3})(?: |$)");
        int status = statusMatch.Success ? int.Parse(statusMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
        if (result.ExitCode != 0 || status is < 200 or >= 300)
        {
            if (status == 0)
            {
                var diagnosticStatus = Regex.Match(result.Error, @"\(HTTP ([0-9]{3})\)");
                if (diagnosticStatus.Success) status = int.Parse(diagnosticStatus.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            }
            var combined = result.Error + "\n" + normalized;
            var code = status == 429 || combined.Contains("rate limit", StringComparison.OrdinalIgnoreCase) ? "QUOTA"
                : status == 401 || combined.Contains("gh auth login", StringComparison.OrdinalIgnoreCase) || combined.Contains("authentication", StringComparison.OrdinalIgnoreCase) ? "AUTH"
                : status == 403 ? "PERMISSION" : status == 404 ? "NOT_FOUND" : status is 409 or 422 ? "CONFLICT" : status >= 500 || status == 0 ? "OFFLINE" : "REQUEST";
            throw new GitHubApiException(status, code);
        }
        if (status == 204) return JsonSerializer.SerializeToElement(new { });
        if (headerEnd < 0) throw new AgentFailure("BLOCKED_GITHUB_RESPONSE");
        try
        {
            using var document = JsonDocument.Parse(normalized[(headerEnd + 2)..], new JsonDocumentOptions { MaxDepth = 64 });
            return document.RootElement.Clone();
        }
        catch (JsonException) { throw new AgentFailure("BLOCKED_GITHUB_RESPONSE"); }
    }
}
