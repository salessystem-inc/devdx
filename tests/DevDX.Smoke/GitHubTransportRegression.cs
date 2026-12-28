using DevDX.Core;
using System.Reflection;
using System.Text;
using System.Text.Json;

public static class GitHubTransportRegression
{
    static readonly UTF8Encoding Utf8 = new(false);
    static string Exe => Path.ChangeExtension(Assembly.GetExecutingAssembly().Location, OperatingSystem.IsWindows() ? ".exe" : null);
    sealed record Response(string Output, string Error = "", int ExitCode = 0);
    static void Check(bool value, string message) { if (!value) throw new Exception("GitHub transport regression: " + message); }
    public static async Task<bool> TryRunFixture(string[] args)
    {
        if (args.Length == 0 || args[0] != "api" || !File.Exists("devdx-gh-response.json")) return false;
        Console.InputEncoding = Utf8; Console.OutputEncoding = Utf8;
        var stdin = await Console.In.ReadToEndAsync();
        File.WriteAllText("devdx-gh-request.json", JsonSerializer.Serialize(new { Args = args, Stdin = stdin }), Utf8);
        var response = JsonSerializer.Deserialize<Response>(File.ReadAllText("devdx-gh-response.json"))!;
        Console.Out.Write(response.Output); Console.Error.Write(response.Error); Environment.ExitCode = response.ExitCode;
        return true;
    }
    static async Task Error(Func<Task> action, int status, string code)
    {
        try { await action(); }
        catch (GitHubApiException e) { Check(e.StatusCode == status && e.Code == code && e.Message == code, "errors expose classification only"); return; }
        throw new Exception("Expected GitHub API error " + code);
    }
    static async Task Blocked(Func<Task> action, string code)
    {
        try { await action(); } catch (AgentFailure e) when (e.Code == code) { return; }
        throw new Exception("Expected GitHub transport rejection " + code);
    }
    public static async Task Run(string parent)
    {
        var root = Path.Combine(parent, "github-transport-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try { await Cases(root); }
        finally { Directory.Delete(root, true); }
    }
    static async Task Cases(string root)
    {
        var fixture = Path.Combine(root, "devdx-gh-response.json"); var recorded = Path.Combine(root, "devdx-gh-request.json");
        void Reply(string output, string error = "", int exit = 0) => File.WriteAllText(fixture, JsonSerializer.Serialize(new Response(output, error, exit)), Utf8);
        Check(File.Exists(Exe), "native fixture exists"); var api = new GhApiTransport(Exe, root);
        foreach (var newline in new[] { "\r\n", "\n" })
        {
            Reply("HTTP/2.0 200 OK" + newline + "Content-Type: application/json" + newline + newline + "{\"message\":\"日本語\",\"id\":42}");
            var result = await api.Request("GET", "repos/tests/demo/actions/runs?per_page=100&page=2", null, CancellationToken.None);
            Check(result.GetProperty("id").GetInt32() == 42 && result.GetProperty("message").GetString() == "日本語", "headers and UTF-8 parse with both newline forms");
            using var request = JsonDocument.Parse(File.ReadAllText(recorded));
            var argv = request.RootElement.GetProperty("Args").EnumerateArray().Select(x => x.GetString()!).ToArray();
            Check(argv[0] == "api" && argv.Contains("--include") && argv[Array.IndexOf(argv, "--hostname") + 1] == "github.com", "fixed official host");
            Check(argv[^1] == "repos/tests/demo/actions/runs?per_page=100&page=2" && request.RootElement.GetProperty("Stdin").GetString() == "", "GET query stays one argument");
        }
        Reply("HTTP/1.1 201 Created\r\nContent-Type: application/json\r\n\r\n{\"sha\":\"abc\"}");
        var body = new { title = "日本語 \"quoted\" $() `literal`", labels = new[] { "one", "two" } };
        _ = await api.Request("POST", "repos/tests/demo/git/commits", body, CancellationToken.None);
        using (var request = JsonDocument.Parse(File.ReadAllText(recorded)))
        {
            var argv = request.RootElement.GetProperty("Args").EnumerateArray().Select(x => x.GetString()!).ToArray();
            Check(argv[Array.IndexOf(argv, "--input") + 1] == "-" && !argv.Any(a => a.Contains("literal", StringComparison.Ordinal)), "body goes via stdin, never shell or argv");
            Check(request.RootElement.GetProperty("Stdin").GetString() == JsonSerializer.Serialize(body), "structured body preserved exactly");
        }
        Reply("HTTP/2.0 204 No Content\r\nX-Test: dispatch\r\n\r\n");
        _ = await api.Request("POST", "repos/tests/demo/actions/workflows/1/dispatches", new { @ref = "devdx/candidate" }, CancellationToken.None);
        const string secret = "fixture-secret-must-never-escape";
        foreach (var e in new[] { (401, "AUTH", "Unauthorized"), (403, "PERMISSION", "Forbidden"), (403, "QUOTA", "API rate limit exceeded"), (429, "QUOTA", "Too many requests"), (404, "NOT_FOUND", "Not Found"), (422, "CONFLICT", "Unprocessable Entity"), (503, "OFFLINE", "Service Unavailable") })
        {
            Reply($"HTTP/2.0 {e.Item1} {e.Item3}\n\n{{\"message\":\"{secret}\"}}", "gh: " + e.Item3 + " (HTTP " + e.Item1 + ") " + secret, 1);
            await Error(async () => { await api.Request("GET", "repos/tests/demo", null, CancellationToken.None); }, e.Item1, e.Item2);
        }
        Reply("", "To get started, run gh auth login " + secret, 1);
        await Error(async () => { await api.Request("GET", "repos/tests/demo", null, CancellationToken.None); }, 0, "AUTH");
        Reply("", "connection unavailable " + secret, 1);
        await Error(async () => { await api.Request("GET", "repos/tests/demo", null, CancellationToken.None); }, 0, "OFFLINE");
        foreach (var malformed in new[] { "HTTP/2.0 200 OK\n\n{invalid}", "HTTP/2.0 200 OK\nwithout blank separator" })
        {
            Reply(malformed);
            await Blocked(async () => { await api.Request("GET", "repos/tests/demo", null, CancellationToken.None); }, "BLOCKED_GITHUB_RESPONSE");
        }
        File.Delete(recorded);
        await Blocked(async () => { await api.Request("DELETE", "repos/tests/demo", null, CancellationToken.None); }, "BLOCKED_GITHUB_REQUEST");
        await Blocked(async () => { await api.Request("GET", "https://other.example/repos/tests/demo", null, CancellationToken.None); }, "BLOCKED_GITHUB_REQUEST");
        await Blocked(async () => { await api.Request("GET", "repos/{owner}/demo", null, CancellationToken.None); }, "BLOCKED_GITHUB_REQUEST");
        Check(!File.Exists(recorded), "unsafe request rejected before process launch");
        using var stop = new CancellationTokenSource(); stop.Cancel(); var cancelled = false;
        try { await api.Request("GET", "repos/tests/demo", null, stop.Token); } catch (OperationCanceledException) { cancelled = true; }
        Check(cancelled && !File.Exists(recorded), "pre-cancelled request does not launch gh");
        Console.WriteLine("PASS: native gh fixture, fixed host, JSON stdin, UTF-8/HTTP parsing, 204, typed errors, private diagnostics and cancellation");
    }
}
