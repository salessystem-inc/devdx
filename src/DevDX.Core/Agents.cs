using System.Diagnostics;
using System.Text.Json;

namespace DevDX.Core;

public interface IAgents
{
    Task Develop(string workspace,string instruction,CancellationToken token);
    Task<Review> Review(string workspace,string instruction,string evidenceDirectory,CancellationToken token);
    Task<(bool Passed,string Evidence)> Test(string workspace,CancellationToken token);
}
public sealed class AgentFailure(string code):Exception(code){public string Code{get;}=code;}
public sealed record ProcResult(int ExitCode,string Output,string Error);
public static class ProcessRunner
{
    public static async Task<ProcResult> Run(string exe,IEnumerable<string> args,string cwd,int minutes,CancellationToken token,string? stdin=null,bool stripApiKeys=true)
    {
        if(!Path.IsPathFullyQualified(exe)||!File.Exists(exe)|| (OperatingSystem.IsWindows()&&!exe.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)))throw new AgentFailure("EXECUTABLE_REQUIRED");
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token);linked.CancelAfter(TimeSpan.FromMinutes(minutes));
        var info=new ProcessStartInfo(exe){WorkingDirectory=cwd,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true,CreateNoWindow=true};
        foreach(var a in args)info.ArgumentList.Add(a);
        if(stripApiKeys)foreach(var k in info.Environment.Keys.Where(k=>k.Contains("API_KEY",StringComparison.OrdinalIgnoreCase)||k.Equals("GH_TOKEN",StringComparison.OrdinalIgnoreCase)||k.Equals("GITHUB_TOKEN",StringComparison.OrdinalIgnoreCase)).ToArray())info.Environment.Remove(k);
        using var p=Process.Start(info)??throw new AgentFailure("PROCESS_START_FAILED");
        async Task<string> Drain(StreamReader r)
        {
            var b=new char[4096];var text=new System.Text.StringBuilder();int n;
            while((n=await r.ReadAsync(b.AsMemory(),linked.Token))!=0){if(text.Length+n<=2_000_000)text.Append(b,0,n);else{linked.Cancel();throw new AgentFailure("OUTPUT_LIMIT");}}
            return text.ToString();
        }
        var stdout=Drain(p.StandardOutput);var stderr=Drain(p.StandardError);
        try
        {
            if(stdin!=null)await p.StandardInput.WriteAsync(stdin.AsMemory(),linked.Token);p.StandardInput.Close();
            await Task.WhenAll(stdout,stderr,p.WaitForExitAsync(linked.Token));return new(p.ExitCode,await stdout,await stderr);
        }
        catch
        {
            try{if(!p.HasExited)p.Kill(entireProcessTree:true);await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));}catch{}
            if(token.IsCancellationRequested)throw new OperationCanceledException(token);
            if(linked.IsCancellationRequested)throw new AgentFailure("TIMEOUT_OR_OUTPUT_LIMIT");
            throw;
        }
    }
}
public sealed class CliAgents(JobConfig c):IAgents
{
    public const string Schema="""
        {"type":"object","additionalProperties":false,"required":["complete","findings"],"properties":{"complete":{"type":"boolean"},"findings":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["severity","title","path","evidence"],"properties":{"severity":{"type":"string","enum":["P0","P1","P2","P3"]},"title":{"type":"string"},"path":{"type":"string"},"evidence":{"type":"string"}}}}}}
        """;
    static void Check(ProcResult p)
    {
        if(p.ExitCode==0)return;var t=(p.Error+" "+p.Output).ToLowerInvariant();
        throw new AgentFailure(t.Contains("quota")||t.Contains("rate limit")||t.Contains("429")?"PAUSED_QUOTA":t.Contains("authentication")||t.Contains("login required")||t.Contains("not logged")?"PAUSED_AUTH":"PROVIDER_FAILED");
    }
    public async Task Probe(string cwd,CancellationToken t)
    {
        var a=await ProcessRunner.Run(c.Agy,["login","--status"],cwd,1,t);if(a.ExitCode!=0)throw new AgentFailure("PAUSED_AUTH");
        var b=await ProcessRunner.Run(c.Codex,["login","status"],cwd,1,t);if(b.ExitCode!=0)throw new AgentFailure("PAUSED_AUTH");
        if(!(b.Output+" "+b.Error).Contains("ChatGPT",StringComparison.OrdinalIgnoreCase))throw new AgentFailure("CODEX_SUBSCRIPTION_LOGIN_REQUIRED");
    }
    public async Task Develop(string workspace,string instruction,CancellationToken token)
    {
        var args=new List<string>{"-p",instruction,"--sandbox","--mode","accept-edits","--output-format","json","--print-timeout",c.TimeoutMinutes+"m"};
        if(!string.IsNullOrWhiteSpace(c.AgyModel))args.AddRange(["--model",c.AgyModel]);
        var p=await ProcessRunner.Run(c.Agy,args,workspace,c.TimeoutMinutes,token);Check(p);
        try{using var j=JsonDocument.Parse(p.Output);if(j.RootElement.GetProperty("status").GetString()!="SUCCESS")throw new AgentFailure("PROVIDER_INCOMPLETE");}
        catch(JsonException){throw new AgentFailure("INVALID_DEVELOPER_OUTPUT");}
    }
    public async Task<Review> Review(string workspace,string instruction,string evidenceDirectory,CancellationToken token)
    {
        Directory.CreateDirectory(evidenceDirectory);var schema=Path.Combine(evidenceDirectory,"schema.json");var answer=Path.Combine(evidenceDirectory,"answer.json");File.WriteAllText(schema,Schema);
        if(File.Exists(answer))throw new IOException("Review answer already exists");
        var args=new List<string>{"--ask-for-approval","never","exec","--sandbox","read-only","--skip-git-repo-check","--output-schema",schema,"--output-last-message",answer};
        if(!string.IsNullOrWhiteSpace(c.CodexModel))args.AddRange(["--model",c.CodexModel]);args.Add("-");
        var p=await ProcessRunner.Run(c.Codex,args,workspace,c.TimeoutMinutes,token,instruction);Check(p);
        if(!File.Exists(answer)||new FileInfo(answer).Length>2_000_000)throw new AgentFailure("INVALID_REVIEW_OUTPUT");
        return Parse(File.ReadAllText(answer));
    }
    public static Review Parse(string json)
    {
        try
        {
            using var j=JsonDocument.Parse(json);var x=j.RootElement;var complete=x.GetProperty("complete").GetBoolean();
            var items=x.GetProperty("findings").EnumerateArray().Select(f=>new Finding(f.GetProperty("severity").GetString()!,f.GetProperty("title").GetString()!,f.GetProperty("path").GetString()!,f.GetProperty("evidence").GetString()!)).ToArray();
            if(items.Length>1000||items.Any(f=>f.Severity is not ("P0" or "P1" or "P2" or "P3")||string.IsNullOrWhiteSpace(f.Title)||string.IsNullOrWhiteSpace(f.Path)||string.IsNullOrWhiteSpace(f.Evidence)))throw new InvalidDataException();
            return new(complete,items);
        }
        catch(Exception e) when(e is JsonException or InvalidOperationException or KeyNotFoundException or InvalidDataException){throw new AgentFailure("INVALID_REVIEW_OUTPUT");}
    }
    public async Task<(bool Passed,string Evidence)> Test(string workspace,CancellationToken token)
    {
        var p=await ProcessRunner.Run(c.TestExe,c.TestArgs,workspace,c.TimeoutMinutes,token);
        // Do not persist raw process streams, which can contain credentials. A failed exit is never a pass.
        return(p.ExitCode==0,"Test exit code: "+p.ExitCode);
    }
}
