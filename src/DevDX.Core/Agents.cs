using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DevDX.Core;

public interface IAgents
{
    Task Develop(string workspace, string instruction, CancellationToken token);
    Task<Review> Review(string workspace, string instruction, string evidenceDirectory, CancellationToken token);
    Task<(bool Passed, string Evidence)> Test(string workspace, CancellationToken token);
}

public sealed class AgentFailure(string code) : Exception(code)
{
    public string Code { get; } = code;
}

public sealed record ProcResult(int ExitCode, string Output, string Error);

public static class ProcessRunner
{
    public const int OutputLimit = 2_000_000;
    static readonly TimeSpan CleanupLimit = TimeSpan.FromSeconds(5);
    static readonly TimeSpan PipeCloseLimit = TimeSpan.FromSeconds(2);

    public static void ValidateExecutable(string exe)
    {
        if (string.IsNullOrWhiteSpace(exe) || exe.Contains('\0') || !Path.IsPathFullyQualified(exe) ||
            !File.Exists(exe) || (OperatingSystem.IsWindows() && !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
            throw new AgentFailure("EXECUTABLE_REQUIRED");
    }

    public static Task<ProcResult> Run(string exe, IEnumerable<string> args, string cwd, int minutes,
        CancellationToken token, string? stdin = null, bool stripApiKeys = true) =>
        Run(exe, args, cwd, TimeSpan.FromMinutes(minutes), token, stdin, stripApiKeys);

    public static async Task<ProcResult> Run(string exe, IEnumerable<string> args, string cwd, TimeSpan timeout,
        CancellationToken token, string? stdin = null, bool stripApiKeys = true)
    {
        // A cancelled operation must not launch another executable, even briefly.
        token.ThrowIfCancellationRequested();
        ValidateExecutable(exe);
        if (timeout <= TimeSpan.Zero || timeout > TimeSpan.FromHours(2)) throw new AgentFailure("INVALID_TIMEOUT");
        var arguments = args.ToArray();
        if (arguments.Any(a => a is null || a.Contains('\0'))) throw new AgentFailure("INVALID_ARGUMENTS");
        if (OperatingSystem.IsWindows())
        {
            long commandLength = exe.Length + 2;
            foreach (var argument in arguments)
            {
                commandLength++; // separating space
                if (!argument.Any(ch => char.IsWhiteSpace(ch) || ch == '"') && argument.Length != 0)
                {
                    commandLength += argument.Length;
                    continue;
                }
                commandLength += 2;
                var slashes = 0;
                foreach (var ch in argument)
                {
                    if (ch == '\\') { slashes++; continue; }
                    commandLength += ch == '"' ? slashes * 2L + 2 : slashes + 1L;
                    slashes = 0;
                }
                commandLength += slashes * 2L;
            }
            if (commandLength >= 32767) throw new AgentFailure("ARGUMENTS_TOO_LONG");
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
        linked.CancelAfter(timeout);
        var utf8 = new UTF8Encoding(false);
        var info = new ProcessStartInfo(exe)
        {
            WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = utf8, StandardOutputEncoding = utf8, StandardErrorEncoding = utf8
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        if (stripApiKeys)
            foreach (var key in info.Environment.Keys.Where(k =>
                         k.Contains("API_KEY", StringComparison.OrdinalIgnoreCase) ||
                         k.Equals("GH_TOKEN", StringComparison.OrdinalIgnoreCase) ||
                         k.Equals("GITHUB_TOKEN", StringComparison.OrdinalIgnoreCase)).ToArray())
                info.Environment.Remove(key);
        linked.Token.ThrowIfCancellationRequested();
        using var process = Process.Start(info) ?? throw new AgentFailure("PROCESS_START_FAILED");
        var outputExceeded = 0;
        async Task<string> Drain(StreamReader reader)
        {
            var buffer = new char[4096];
            var text = new StringBuilder();
            int length;
            while ((length = await reader.ReadAsync(buffer.AsMemory(), linked.Token)) != 0)
            {
                if (text.Length + length > OutputLimit)
                {
                    Interlocked.Exchange(ref outputExceeded, 1);
                    linked.Cancel();
                    throw new AgentFailure("OUTPUT_LIMIT");
                }
                text.Append(buffer, 0, length);
            }
            return text.ToString();
        }
        async Task<IOException?> SendInput()
        {
            try
            {
                if (stdin is not null) await process.StandardInput.WriteAsync(stdin.AsMemory(), linked.Token);
                await process.StandardInput.FlushAsync(linked.Token);
                process.StandardInput.Close();
                return null;
            }
            catch (IOException error)
            {
                // A provider may reject authentication before reading stdin. Retain its nonzero
                // exit and diagnostics for classification instead of replacing them with pipe errors.
                return error;
            }
        }
        var stdout = Drain(process.StandardOutput);
        var stderr = Drain(process.StandardError);
        var input = SendInput();
        var exit = process.WaitForExitAsync(linked.Token);
        try
        {
            // Cancellation is independent of a child that keeps inherited pipes open.
            var first = await Task.WhenAny(input, exit).WaitAsync(linked.Token);
            if (first == input) await input;
            await exit.WaitAsync(linked.Token);
            try
            {
                await Task.WhenAll(input, stdout, stderr).WaitAsync(PipeCloseLimit, linked.Token);
            }
            catch (TimeoutException)
            {
                throw new AgentFailure("PROCESS_OUTPUT_NOT_CLOSED");
            }
            token.ThrowIfCancellationRequested();
            if (await input is not null && process.ExitCode == 0) throw new AgentFailure("PROCESS_INPUT_REJECTED");
            return new(process.ExitCode, await stdout, await stderr);
        }
        catch
        {
            var deadlineReached = linked.IsCancellationRequested && !token.IsCancellationRequested;
            linked.Cancel();
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().WaitAsync(CleanupLimit);
            }
            catch { /* The process may already have exited. Never turn cleanup failure into success. */ }
            var streams = Task.WhenAll(input, stdout, stderr);
            try { await streams.WaitAsync(CleanupLimit); }
            catch
            {
                // Observe late pipe errors after bounded cleanup without blocking the UI forever.
                _ = streams.ContinueWith(t => _ = t.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            if (token.IsCancellationRequested) throw new OperationCanceledException(token);
            if (Volatile.Read(ref outputExceeded) != 0) throw new AgentFailure("OUTPUT_LIMIT");
            if (deadlineReached) throw new AgentFailure("PROCESS_TIMEOUT");
            throw;
        }
    }
}

public sealed class CliAgents(JobConfig config) : IAgents
{
    public const int MaxFindings = 1000;
    public const int MaxTitle = 1000;
    public const int MaxPath = 500;
    public const int MaxEvidence = 16000;
    public const string Schema = """
        {"type":"object","additionalProperties":false,"required":["complete","findings","resolved"],"properties":{"complete":{"type":"boolean"},"findings":{"type":"array","maxItems":1000,"items":{"type":"object","additionalProperties":false,"required":["id","severity","title","path","evidence"],"properties":{"id":{"type":"string","pattern":"^(F[0-9]{6})?$","maxLength":7},"severity":{"type":"string","enum":["P0","P1","P2","P3"]},"title":{"type":"string","minLength":1,"maxLength":1000},"path":{"type":"string","minLength":1,"maxLength":500},"evidence":{"type":"string","minLength":1,"maxLength":16000}}}},"resolved":{"type":"array","maxItems":1000,"items":{"type":"object","additionalProperties":false,"required":["id","evidence"],"properties":{"id":{"type":"string","pattern":"^F[0-9]{6}$","minLength":7,"maxLength":7},"evidence":{"type":"string","minLength":1,"maxLength":16000}}}}}}
        """;

    static string FailureCode(string text)
    {
        if (Regex.IsMatch(text, @"(?<![A-Za-z0-9])quota(?![A-Za-z0-9])|resource[ _-]?exhausted|rate[ _-]?limit|\b429\b|too many requests", RegexOptions.IgnoreCase)) return "PAUSED_QUOTA";
        if (Regex.IsMatch(text, @"authentication|unauthenticated|login[ _-]?required|not[ _-]?logged|not[ _-]?authenticated|please log in|\b401\b", RegexOptions.IgnoreCase)) return "PAUSED_AUTH";
        return "PROVIDER_FAILED";
    }

    static void Check(ProcResult result)
    {
        if (result.ExitCode != 0) throw new AgentFailure(FailureCode(result.Error + "\n" + result.Output));
    }

    public async Task Probe(string cwd, CancellationToken token, bool requireDeveloper = true,
        bool requireReviewer = true, bool requireTest = true)
    {
        token.ThrowIfCancellationRequested();
        // A saved review may no longer need a developer login or a test executable.
        // New development still validates every dependency before spending a call.
        if (requireDeveloper) ProcessRunner.ValidateExecutable(config.Agy);
        if (requireReviewer) ProcessRunner.ValidateExecutable(config.Codex);
        if (requireTest) ProcessRunner.ValidateExecutable(config.TestExe);
        if (requireDeveloper)
        {
            var agy = await ProcessRunner.Run(config.Agy, ["login", "--status"], cwd, 1, token);
            if (agy.ExitCode != 0)
                throw new AgentFailure(FailureCode(agy.Output + "\n" + agy.Error) is "PAUSED_QUOTA" ? "PAUSED_QUOTA" : "PAUSED_AUTH");
        }
        if (requireReviewer)
        {
            var codex = await ProcessRunner.Run(config.Codex, ["login", "status"], cwd, 1, token);
            if (codex.ExitCode != 0)
                throw new AgentFailure(FailureCode(codex.Output + "\n" + codex.Error) is "PAUSED_QUOTA" ? "PAUSED_QUOTA" : "PAUSED_AUTH");
            if (!(codex.Output + "\n" + codex.Error).Contains("ChatGPT", StringComparison.OrdinalIgnoreCase))
                throw new AgentFailure("CODEX_SUBSCRIPTION_LOGIN_REQUIRED");
        }
    }

    public async Task Develop(string workspace, string instruction, CancellationToken token)
    {
        // Requirements + repair evidence can exceed Windows' command line limit.
        // Official stream-json mode accepts a user event on stdin and finishes after EOF.
        var args = new List<string>
        {
            "--input-format", "stream-json", "--output-format", "stream-json", "--sandbox",
            "--mode", "accept-edits", "--print-timeout", config.TimeoutMinutes + "m"
        };
        if (!string.IsNullOrWhiteSpace(config.AgyModel)) args.AddRange(["--model", config.AgyModel]);
        var input = JsonSerializer.Serialize(new { @event = "user", message = new { content = instruction } }) + "\n";
        var result = await ProcessRunner.Run(config.Agy, args, workspace, config.TimeoutMinutes, token, input);
        Check(result);
        ValidateDeveloperOutput(result.Output);
    }

    public static void ValidateDeveloperOutput(string output)
    {
        try
        {
            if (output.Length > ProcessRunner.OutputLimit) throw new InvalidDataException();
            JsonElement? terminal = null;
            using var reader = new StringReader(output);
            while (reader.ReadLine() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                using var document = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 32 });
                var item = document.RootElement;
                UniqueProperties(item);
                if (item.GetProperty("event").GetString() != "result") continue;
                if (terminal is not null) throw new InvalidDataException();
                terminal = item.GetProperty("result").Clone();
            }
            if (terminal is not { } envelope) throw new InvalidDataException();
            UniqueProperties(envelope);
            var status = envelope.GetProperty("status").GetString();
            if (string.IsNullOrWhiteSpace(status)) throw new InvalidDataException();
            if (status != "SUCCESS")
            {
                var error = envelope.TryGetProperty("error", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
                var code = FailureCode(error);
                throw new AgentFailure(code == "PROVIDER_FAILED" ? "PROVIDER_INCOMPLETE" : code);
            }
            if (envelope.GetProperty("response").ValueKind != JsonValueKind.String) throw new InvalidDataException();
            if (envelope.TryGetProperty("error", out _)) throw new InvalidDataException();
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or InvalidDataException)
        {
            throw new AgentFailure("INVALID_DEVELOPER_OUTPUT");
        }
    }

    public async Task<Review> Review(string workspace, string instruction, string evidenceDirectory, CancellationToken token)
    {
        Directory.CreateDirectory(evidenceDirectory);
        var schema = Path.Combine(evidenceDirectory, "schema.json");
        var answer = Path.Combine(evidenceDirectory, "answer.json");
        File.WriteAllText(schema, Schema);
        if (File.Exists(answer)) throw new IOException("Review answer already exists");
        var args = new List<string>
        {
            "--ask-for-approval", "never", "exec", "--sandbox", "read-only", "--skip-git-repo-check",
            "--output-schema", schema, "--output-last-message", answer
        };
        if (!string.IsNullOrWhiteSpace(config.CodexModel)) args.AddRange(["--model", config.CodexModel]);
        args.Add("-");
        var result = await ProcessRunner.Run(config.Codex, args, workspace, config.TimeoutMinutes, token, instruction);
        Check(result);
        if (!File.Exists(answer) || new FileInfo(answer).Length > ProcessRunner.OutputLimit)
            throw new AgentFailure("INVALID_REVIEW_OUTPUT");
        try { return Parse(File.ReadAllText(answer, new UTF8Encoding(false, true))); }
        catch (DecoderFallbackException) { throw new AgentFailure("INVALID_REVIEW_OUTPUT"); }
    }

    static void UniqueProperties(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
            if (!names.Add(property.Name)) throw new InvalidDataException();
    }

    static void ExactProperties(JsonElement value, params string[] expected)
    {
        UniqueProperties(value);
        var names = value.EnumerateObject().Select(x => x.Name).ToArray();
        if (names.Length != expected.Length || names.Except(expected, StringComparer.Ordinal).Any())
            throw new InvalidDataException();
    }

    static string Text(JsonElement value, string name, int maximum)
    {
        var item = value.GetProperty(name);
        if (item.ValueKind != JsonValueKind.String) throw new InvalidDataException();
        var text = item.GetString();
        if (string.IsNullOrWhiteSpace(text) || text.Length > maximum || text.Contains('\0')) throw new InvalidDataException();
        return text;
    }

    public static Review Parse(string json)
    {
        try
        {
            if (json.Length > ProcessRunner.OutputLimit) throw new InvalidDataException();
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            ExactProperties(root, "complete", "findings", "resolved");
            var complete = root.GetProperty("complete").GetBoolean();
            var findings = root.GetProperty("findings");
            if (findings.ValueKind != JsonValueKind.Array || findings.GetArrayLength() > MaxFindings) throw new InvalidDataException();
            var items = new List<Finding>();
            foreach (var finding in findings.EnumerateArray())
            {
                ExactProperties(finding, "id", "severity", "title", "path", "evidence");
                var idValue = finding.GetProperty("id");
                if (idValue.ValueKind != JsonValueKind.String) throw new InvalidDataException();
                var id = idValue.GetString()!;
                if (id.Length != 0 && !Regex.IsMatch(id, @"\AF[0-9]{6}\z")) throw new InvalidDataException();
                var severity = Text(finding, "severity", 2);
                if (severity is not ("P0" or "P1" or "P2" or "P3")) throw new InvalidDataException();
                items.Add(new(severity, Text(finding, "title", MaxTitle), Text(finding, "path", MaxPath), Text(finding, "evidence", MaxEvidence), id));
            }
            var resolved = root.GetProperty("resolved");
            if (resolved.ValueKind != JsonValueKind.Array || resolved.GetArrayLength() > MaxFindings) throw new InvalidDataException();
            var resolutions = new List<FindingResolution>();
            foreach (var item in resolved.EnumerateArray())
            {
                ExactProperties(item, "id", "evidence");
                var id = Text(item, "id", 7);
                if (!Regex.IsMatch(id, @"\AF[0-9]{6}\z")) throw new InvalidDataException();
                resolutions.Add(new(id, Text(item, "evidence", MaxEvidence)));
            }
            var result = new Review(complete, items.ToArray(), resolutions.ToArray());
            FindingTracker.ValidateReview(result);
            return result;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or InvalidDataException)
        {
            throw new AgentFailure("INVALID_REVIEW_OUTPUT");
        }
    }

    public async Task<(bool Passed, string Evidence)> Test(string workspace, CancellationToken token)
    {
        var result = await ProcessRunner.Run(config.TestExe, config.TestArgs, workspace, config.TimeoutMinutes, token);
        // Raw streams can contain credentials. Do not persist or forward them to another provider.
        return (result.ExitCode == 0, "Test exit code: " + result.ExitCode);
    }
}
