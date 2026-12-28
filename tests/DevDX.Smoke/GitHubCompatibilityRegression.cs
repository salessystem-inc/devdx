using DevDX.Core;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

/// <summary>Adding an optional connector must not invalidate already persisted local jobs.</summary>
public static class GitHubCompatibilityRegression
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("GitHub compatibility regression: " + message);
    }

    public static void Run()
    {
        // Captured v0.2.1 JobConfig field names, ordering, defaults and null behavior. Checkpoint
        // ConfigHash hashes these exact bytes, so appending a null connector field breaks resume.
        const string legacy = "{\"Name\":\"legacy local job\",\"Source\":\"source\",\"Version\":\"0.2.1\",\"Prompt\":\"repair\",\"Agy\":\"fake\",\"Codex\":\"fake\",\"TestExe\":\"fake\",\"TestArgs\":[],\"MaxLoops\":10,\"TimeoutMinutes\":1,\"AgyModel\":\"\",\"CodexModel\":\"\",\"PackageTemplate\":\"standard\",\"RequiredFiles\":null,\"StagnationLimit\":3}";
        var restored = JsonSerializer.Deserialize<JobConfig>(legacy)!;
        JobStore.Validate(restored);
        var roundTrip = JsonSerializer.Serialize(restored);
        Check(roundTrip == legacy, "local-only v0.2.1 configuration retains exact serialized checkpoint identity");
        var originalHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(legacy)));
        var roundTripHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(roundTrip)));
        Check(roundTripHash == originalHash, "legacy ConfigHash is still valid after optional GitHub settings are added");

        // Constructor defaults in imported older jobs must still be used when fields predate
        // v0.2.0; this is not permission to enable a remote connector for an existing project.
        const string initial = "{\"Name\":\"old job\",\"Source\":\"source\",\"Version\":\"0.1.1\",\"Prompt\":\"repair\",\"Agy\":\"fake\",\"Codex\":\"fake\",\"TestExe\":\"fake\",\"TestArgs\":[],\"MaxLoops\":10,\"TimeoutMinutes\":1}";
        var oldest = JsonSerializer.Deserialize<JobConfig>(initial)!;
        JobStore.Validate(oldest);
        Check(oldest.PackageTemplate == "standard" && oldest.StagnationLimit == 3,
            "old jobs retain local package and stagnation defaults");
        Console.WriteLine("PASS: GitHub opt-in preserves legacy local configuration bytes and checkpoint hash compatibility");
    }
}
