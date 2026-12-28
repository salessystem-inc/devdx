using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using DevDX.Core;

internal static class ProviderRegression
{
    static readonly UTF8Encoding Utf8 = new(false);
    static string Exe => Path.ChangeExtension(Assembly.GetExecutingAssembly().Location, OperatingSystem.IsWindows() ? ".exe" : null);
    static void Assert(bool ok, string message) { if (!ok) throw new Exception("Provider regression: " + message); }
    static async Task Failure(Func<Task> action, string code)
    {
        try { await action(); } catch (AgentFailure e) when (e.Code == code) { return; }
        throw new Exception("Expected AgentFailure: " + code);
    }
    static async Task WaitFile(string file)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!File.Exists(file)) await Task.Delay(25, deadline.Token);
    }
    static void KillFixture(string marker)
    {
        if (!File.Exists(marker) || !int.TryParse(File.ReadAllText(marker), out var pid)) return;
        try { using var p = Process.GetProcessById(pid); if (!p.HasExited) p.Kill(true); p.WaitForExit(5000); }
        catch (ArgumentException) { } catch (InvalidOperationException) { }
    }
    static void Mark(string path)
    {
        File.WriteAllText(path+".tmp",Environment.ProcessId.ToString());
        File.Move(path+".tmp",path);
    }

    // Dispatched before normal smoke tests. Every child is this test executable; no paid AI calls.
    public static async Task<bool> TryRunFixture(string[] args)
    {
        if (args.Length == 0) return false;
        Console.InputEncoding = Utf8; Console.OutputEncoding = Utf8;
        if (args[0] == "login")
        {
            var provider = args.Contains("--status") ? "developer" : "reviewer";
            File.AppendAllText("probe-called.txt", provider + "\n");
            if (File.Exists("fixture-" + provider + "-quota"))
            { Console.Error.WriteLine("429 rate limit"); Environment.ExitCode = 1; return true; }
            if (File.Exists("fixture-" + provider + "-auth"))
            { Console.Error.WriteLine("login required"); Environment.ExitCode = 1; return true; }
            Console.WriteLine("Logged in using ChatGPT"); return true;
        }
        if (args.Contains("--input-format"))
        {
            Assert(!args.Contains("-p"), "No prompt on argv");
            Assert(args[Array.IndexOf(args,"--input-format")+1] == "stream-json" && args[Array.IndexOf(args,"--output-format")+1] == "stream-json", "Stream format");
            Assert(args.Contains("--sandbox") && args[Array.IndexOf(args,"--mode")+1] == "accept-edits", "Developer permissions");
            if (args.Contains("early-error")) { Console.Error.WriteLine("429 rate limit"); Environment.ExitCode = 1; return true; }
            var line = await Console.In.ReadLineAsync();
            Assert(line != null && await Console.In.ReadLineAsync() == null, "One input event and EOF");
            using var message = JsonDocument.Parse(line!);
            Assert(message.RootElement.GetProperty("event").GetString() == "user", "User event");
            File.WriteAllText("received-developer.txt", message.RootElement.GetProperty("message").GetProperty("content").GetString()!, Utf8);
            Console.WriteLine("{\"event\":\"step_update\",\"step_update\":{\"text_delta\":\"確認中\"}}");
            Console.WriteLine("{\"event\":\"result\",\"result\":{\"status\":\"SUCCESS\",\"response\":\"完了しました\"}}"); return true;
        }
        var answerIndex = Array.IndexOf(args, "--output-last-message");
        if (answerIndex >= 0)
        {
            Assert(args.Contains("exec") && args.Contains("--output-schema") && args.Contains("--skip-git-repo-check"), "Reviewer flags");
            Assert(args[Array.IndexOf(args,"--sandbox")+1] == "read-only" && args[Array.IndexOf(args,"--ask-for-approval")+1] == "never" && args[^1] == "-", "Read-only review with stdin");
            File.WriteAllText("received-review.txt", await Console.In.ReadToEndAsync(), Utf8);
            using var schema = JsonDocument.Parse(File.ReadAllText(args[Array.IndexOf(args,"--output-schema")+1]));
            Assert(schema.RootElement.GetProperty("required").EnumerateArray().Any(x => x.GetString() == "resolved"), "Resolution schema provided to reviewer");
            File.WriteAllText(args[answerIndex+1], "{\"complete\":true,\"findings\":[{\"id\":\"\",\"severity\":\"P3\",\"title\":\"表示の調整\",\"path\":\"src/app.cs\",\"evidence\":\"日本語の根拠\"}],\"resolved\":[]}", Utf8); return true;
        }
        if (args[0] != "--process-fixture") return false;
        switch (args[1])
        {
            case "utf8": var input = await Console.In.ReadToEndAsync(); Console.Write(input); Console.Error.Write(input); break;
            case "hang": Mark(args[2]); await Task.Delay(Timeout.InfiniteTimeSpan); break;
            case "sleep": await Task.Delay(TimeSpan.FromSeconds(60)); break;
            case "exit42": Environment.ExitCode = 42; break;
            case "output": Console.Write(new string('x', ProcessRunner.OutputLimit + 10000)); await Task.Delay(TimeSpan.FromSeconds(60)); break;
            case "environment": Console.Write(Environment.GetEnvironmentVariable("DEVDX_TEST_API_KEY") == null ? "removed" : "present"); break;
            case "orphan":
                var info = new ProcessStartInfo(Exe) { UseShellExecute = false };
                foreach (var arg in new[]{"--process-fixture", "hold-pipes", args[2]}) info.ArgumentList.Add(arg);
                using (var child = Process.Start(info)!) { await WaitFile(args[2]); } break;
            case "hold-pipes": Mark(args[2]); Console.WriteLine("inherited pipe remains open"); await Task.Delay(TimeSpan.FromSeconds(30)); break;
            default: throw new InvalidOperationException("Unknown fixture mode");
        }
        return true;
    }

    public static async Task Run(string root)
    {
        var work = Path.Combine(root, "provider-regressions"); Directory.CreateDirectory(work);
        Assert(File.Exists(Exe), "Native smoke apphost exists");
        var cfg = new JobConfig("fixture", "", "0.1.1", "fixture", Exe, Exe, Exe, ["--process-fixture", "exit42"], 2, 1);
        var agents = new CliAgents(cfg); await agents.Probe(work, CancellationToken.None);
        Assert(File.ReadAllLines(Path.Combine(work,"probe-called.txt")).Length == 2, "Both login probes");
        File.Delete(Path.Combine(work,"probe-called.txt"));
        await Failure(() => new CliAgents(cfg with { TestExe = Path.Combine(work,"missing.exe") }).Probe(work,CancellationToken.None), "EXECUTABLE_REQUIRED");
        Assert(!File.Exists(Path.Combine(work,"probe-called.txt")), "Invalid test exe rejected before provider calls");
        var reviewOnly = new CliAgents(cfg with { Agy = Path.Combine(work,"missing-developer.exe"), TestExe = Path.Combine(work,"missing-test.exe") });
        await reviewOnly.Probe(work,CancellationToken.None,requireDeveloper:false,requireTest:false);
        Assert(File.ReadAllLines(Path.Combine(work,"probe-called.txt")).SequenceEqual(new[]{"reviewer"}), "Review recovery probes only its remaining provider");
        File.Delete(Path.Combine(work,"probe-called.txt"));
        await Failure(() => reviewOnly.Probe(work,CancellationToken.None), "EXECUTABLE_REQUIRED");
        Assert(!File.Exists(Path.Combine(work,"probe-called.txt")), "A subsequent development phase still requires all executables");
        await agents.Probe(work,CancellationToken.None,requireDeveloper:false,requireReviewer:false,requireTest:false);
        Assert(!File.Exists(Path.Combine(work,"probe-called.txt")), "Decision-only recovery makes no provider calls");
        foreach (var provider in new[]{"developer","reviewer"})
        {
            var quotaFlag=Path.Combine(work,"fixture-"+provider+"-quota");
            File.WriteAllText(quotaFlag,"fixture");
            try { await Failure(() => agents.Probe(work,CancellationToken.None), "PAUSED_QUOTA"); }
            finally { File.Delete(quotaFlag); }
        }
        var authFlag=Path.Combine(work,"fixture-developer-auth");
        File.WriteAllText(authFlag,"fixture");
        try
        {
            await Failure(() => agents.Probe(work,CancellationToken.None), "PAUSED_AUTH");
            await agents.Probe(work,CancellationToken.None,requireDeveloper:false,requireTest:false);
        }
        finally { File.Delete(authFlag); File.Delete(Path.Combine(work,"probe-called.txt")); }
        var prompt = string.Concat(Enumerable.Repeat("日本語・長い指示🙂 ",4500));
        Assert(prompt.Length > 32767, "Prompt exceeds Windows argv limit");
        await agents.Develop(work,prompt,CancellationToken.None);
        Assert(File.ReadAllText(Path.Combine(work,"received-developer.txt"),Utf8) == prompt, "Long UTF-8 developer prompt intact");
        await Failure(() => new CliAgents(cfg with { AgyModel = "early-error" }).Develop(work,prompt,CancellationToken.None), "PAUSED_QUOTA");
        var review = await agents.Review(work,"日本語のレビュー指示🙂",Path.Combine(work,"review-evidence"),CancellationToken.None);
        Assert(review.Complete && review.Findings[0].Title == "表示の調整" && review.Findings[0].Id == "" && review.Resolved!.Length == 0, "UTF-8 review answer and lifecycle contract");
        Assert(File.ReadAllText(Path.Combine(work,"received-review.txt"),Utf8) == "日本語のレビュー指示🙂", "UTF-8 reviewer stdin");
        Assert(!(await agents.Test(work,CancellationToken.None)).Passed, "Nonzero test exit cannot pass");
        var unicode = "日本語\nemoji 🙂\nquotes \" \\ 終了";
        var echo = await ProcessRunner.Run(Exe,["--process-fixture","utf8"],work,1,CancellationToken.None,unicode);
        Assert(echo.Output == unicode && echo.Error == unicode, "UTF-8 stdout and stderr");
        var oldKey = Environment.GetEnvironmentVariable("DEVDX_TEST_API_KEY");
        try
        {
            Environment.SetEnvironmentVariable("DEVDX_TEST_API_KEY","fixture-only");
            Assert((await ProcessRunner.Run(Exe,["--process-fixture","environment"],work,1,CancellationToken.None)).Output == "removed", "API key stripped");
        }
        finally { Environment.SetEnvironmentVariable("DEVDX_TEST_API_KEY",oldKey); }
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            try { await ProcessRunner.Run(Path.Combine(work,"must-not-launch.exe"),[],work,1,cts.Token); throw new Exception("Expected cancellation"); }
            catch (OperationCanceledException) { }
        }
        var marker = Path.Combine(work,"cancel.pid");
        using (var cts = new CancellationTokenSource())
        {
            var running = ProcessRunner.Run(Exe,["--process-fixture","hang",marker],work,TimeSpan.FromSeconds(20),cts.Token);
            try
            {
                await WaitFile(marker); var pid = int.Parse(File.ReadAllText(marker)); cts.Cancel();
                try { await running.WaitAsync(TimeSpan.FromSeconds(12)); throw new Exception("Expected cancellation"); } catch (OperationCanceledException) { }
                try { using var p = Process.GetProcessById(pid); Assert(p.HasExited,"Cancelled process terminated"); } catch (ArgumentException) { }
            }
            finally { cts.Cancel(); KillFixture(marker); }
        }
        await Failure(() => ProcessRunner.Run(Exe,["--process-fixture","sleep"],work,TimeSpan.FromMilliseconds(250),CancellationToken.None),"PROCESS_TIMEOUT");
        await Failure(() => ProcessRunner.Run(Exe,["--process-fixture","output"],work,1,CancellationToken.None),"OUTPUT_LIMIT");
        var orphan = Path.Combine(work,"orphan.pid");
        try { await Failure(() => ProcessRunner.Run(Exe,["--process-fixture","orphan",orphan],work,1,CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(12)),"PROCESS_OUTPUT_NOT_CLOSED"); }
        finally { KillFixture(orphan); }
        if (OperatingSystem.IsWindows()) await Failure(() => ProcessRunner.Run(Exe,[new string('x',33000)],work,1,CancellationToken.None),"ARGUMENTS_TOO_LONG");
        await CheckParsers();
        Console.WriteLine("PASS: native CLI fixtures, long UTF-8 prompts, strict review/developer JSON, preflight, early quota, cancellation, timeout, output cap, inherited-pipe timeout, test exit status");
    }
    static async Task CheckParsers()
    {
        foreach (var json in new[]
        {
            "null", "[]", "{}", "{\"complete\":true,\"findings\":null,\"resolved\":[]}",
            "{\"complete\":true,\"findings\":[]}",
            "{\"complete\":\"true\",\"findings\":[],\"resolved\":[]}", "{\"complete\":true,\"findings\":[],\"resolved\":[],\"error\":\"incomplete\"}",
            "{\"complete\":false,\"complete\":true,\"findings\":[],\"resolved\":[]}",
            "{\"complete\":true,\"findings\":[{\"id\":\"\",\"severity\":\"P1\",\"title\":\"bug\",\"path\":\"x\",\"evidence\":\"x\"}],\"findings\":[],\"resolved\":[]}",
            "{\"complete\":true,\"findings\":[{\"id\":\"\",\"severity\":\"P3\",\"title\":\"x\",\"path\":\"x\",\"evidence\":\"x\",\"ignored\":true}],\"resolved\":[]}",
            "{\"complete\":true,\"findings\":[{\"id\":\"\",\"severity\":\"P3\",\"title\":null,\"path\":\"x\",\"evidence\":\"x\"}],\"resolved\":[]}",
            "{\"complete\":true,\"findings\":[{\"severity\":\"P3\",\"title\":\"x\",\"path\":\"x\",\"evidence\":\"x\"}],\"resolved\":[]}",
            "{\"complete\":true,\"findings\":[],\"resolved\":null}",
            "{\"complete\":true,\"findings\":[],\"resolved\":[{\"id\":\"\",\"evidence\":\"verified\"}]}",
            "{\"complete\":true,\"findings\":[],\"resolved\":[{\"id\":\"F000001\",\"evidence\":\" \"}]}",
            "{\"complete\":true,\"findings\":[],\"resolved\":[{\"id\":\"F000001\",\"evidence\":\"fixed\",\"extra\":true}]}",
            "{\"complete\":true,\"findings\":[],\"resolved\":[{\"id\":\"F000001\",\"evidence\":\"fixed\"},{\"id\":\"F000001\",\"evidence\":\"again\"}]}"
        }) await Failure(() => { CliAgents.Parse(json); return Task.CompletedTask; }, "INVALID_REVIEW_OUTPUT");
        var longTitle = new { complete = true, findings = new[] { new { id = "", severity = "P3", title = new string('x',CliAgents.MaxTitle+1), path = "x", evidence = "x" } }, resolved = Array.Empty<object>() };
        await Failure(() => { CliAgents.Parse(JsonSerializer.Serialize(longTitle)); return Task.CompletedTask; }, "INVALID_REVIEW_OUTPUT");
        var many = new { complete = true, findings = Enumerable.Repeat(new { id = "", severity = "P3", title = "x", path = "x", evidence = "x" },CliAgents.MaxFindings+1).ToArray(), resolved = Array.Empty<object>() };
        await Failure(() => { CliAgents.Parse(JsonSerializer.Serialize(many)); return Task.CompletedTask; }, "INVALID_REVIEW_OUTPUT");
        Assert(!CliAgents.Parse("{\"complete\":false,\"findings\":[],\"resolved\":[]}").Complete,"Incomplete review stays incomplete");
        var known = CliAgents.Parse("{\"complete\":true,\"findings\":[{\"id\":\"F000001\",\"severity\":\"P2\",\"title\":\"still broken\",\"path\":\"src/app.cs\",\"evidence\":\"reproduced\"}],\"resolved\":[{\"id\":\"F000002\",\"evidence\":\"independently verified\"}]}");
        Assert(known.Findings[0].Id == "F000001" && known.Resolved![0].Id == "F000002", "Known IDs and explicit resolution are parsed");
        await Failure(() => { CliAgents.Parse("{\"complete\":false,\"findings\":[],\"resolved\":[{\"id\":\"F000001\",\"evidence\":\"claimed fixed\"}]}"); return Task.CompletedTask; }, "INCOMPLETE_REVIEW_RESOLUTION");
        foreach (var badId in new[] { "F000001\n", "f000001", "1", "F0000001", " F000001" })
        {
            var invalid = new { complete = true, findings = new[] { new { id = badId, severity = "P2", title = "bug", path = "x", evidence = "x" } }, resolved = Array.Empty<object>() };
            await Failure(() => { CliAgents.Parse(JsonSerializer.Serialize(invalid)); return Task.CompletedTask; }, "INVALID_REVIEW_OUTPUT");
        }
        const string success = "{\"event\":\"result\",\"result\":{\"status\":\"SUCCESS\",\"response\":\"done\"}}";
        CliAgents.ValidateDeveloperOutput(success);
        foreach (var json in new[]
        {
            "", "{}", "null", "[]", "{\"event\":\"step_update\"}", success+"\n"+success,
            "{\"event\":\"result\",\"result\":{\"status\":\"SUCCESS\"}}",
            "{\"event\":\"result\",\"result\":{\"status\":\"ERROR\",\"status\":\"SUCCESS\",\"response\":\"x\"}}",
            "{\"event\":\"result\",\"result\":{\"status\":\"SUCCESS\",\"response\":null}}",
            "{\"event\":\"result\",\"result\":{\"status\":\"SUCCESS\",\"response\":\"x\",\"error\":\"bad\"}}"
        }) await Failure(() => { CliAgents.ValidateDeveloperOutput(json); return Task.CompletedTask; }, "INVALID_DEVELOPER_OUTPUT");
        await Failure(() => { CliAgents.ValidateDeveloperOutput("{\"event\":\"result\",\"result\":{\"status\":\"ERROR\",\"error\":\"authentication required\"}}"); return Task.CompletedTask; }, "PAUSED_AUTH");
        foreach (var code in new[] { "insufficient_quota", "quota_exceeded", "RESOURCE_EXHAUSTED" })
        {
            var diagnostic = JsonSerializer.Serialize(new { @event = "result", result = new { status = "ERROR", error = code } });
            await Failure(() => { CliAgents.ValidateDeveloperOutput(diagnostic); return Task.CompletedTask; }, "PAUSED_QUOTA");
        }
        foreach (var code in new[] { "login_required", "not_logged_in" })
        {
            var diagnostic = JsonSerializer.Serialize(new { @event = "result", result = new { status = "ERROR", error = code } });
            await Failure(() => { CliAgents.ValidateDeveloperOutput(diagnostic); return Task.CompletedTask; }, "PAUSED_AUTH");
        }
        await Failure(() => { CliAgents.ValidateDeveloperOutput("{\"event\":\"result\",\"result\":{\"status\":\"WAITING\"}}"); return Task.CompletedTask; }, "PROVIDER_INCOMPLETE");
    }
}
