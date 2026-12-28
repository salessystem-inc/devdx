using DevDX.Core;

static class WorkspaceIntegrityRegression
{
    static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        catch (IOException) { return; }
        throw new Exception("Expected workspace capture rejection");
    }
    static void Cancel(Action action)
    {
        try { action(); }
        catch (OperationCanceledException) { return; }
        throw new Exception("Expected workspace integrity cancellation");
    }
    static void Write(string root, string path, string value)
    {
        var target = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, value);
    }

    public static void Run(string parent)
    {
        var root = Path.Combine(parent, "workspace-integrity-regression");
        var work = Path.Combine(root, "work");
        Write(work, "app.txt", "original source");
        Write(work, "src/run.sh", "#!/bin/sh\nexit 0\n");
        Directory.CreateDirectory(Path.Combine(work, "empty"));
        var script = Path.Combine(work, "src/run.sh");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(script, (UnixFileMode)0x1A4);
        var snapshot = WorkspaceIntegrity.Capture(work);
        Check(snapshot.Manifest.Count == 2 && snapshot.Permissions.Count == 2, "All payload files captured with permissions");
        Check(snapshot.DirectoryPermissions.Count == 3 && snapshot.DirectoryPermissions.ContainsKey(""), "Root and original directories captured with permissions");
        Check(WorkspaceIntegrity.Unchanged(work, snapshot, false), "Unchanged review workspace accepted");
        Check(WorkspaceIntegrity.Unchanged(work, snapshot, true), "Unchanged test workspace accepted");

        Write(work, "build/test-result.txt", "generated test output");
        Write(work, "node_modules/dependency/file.js", "generated dependency cache");
        Check(WorkspaceIntegrity.Unchanged(work, snapshot, true), "Tests may add output and caches");
        Check(!WorkspaceIntegrity.Unchanged(work, snapshot, false), "Review must not add output or filtered cache files");
        Directory.Delete(Path.Combine(work, "build"), true);
        Check(!WorkspaceIntegrity.Unchanged(work, snapshot, false), "Ignored source-import names still count as reviewer changes");
        Reject(() => WorkspaceIntegrity.Capture(work));
        Directory.Delete(Path.Combine(work, "node_modules"), true);
        Directory.CreateDirectory(Path.Combine(work, "new-empty"));
        Check(!WorkspaceIntegrity.Unchanged(work, snapshot, false), "Read-only review cannot add empty directories");
        Check(WorkspaceIntegrity.Unchanged(work, snapshot, true), "Tests may add empty output directories");
        Directory.Delete(Path.Combine(work, "new-empty"));
        Directory.Delete(Path.Combine(work, "empty"));
        Check(!WorkspaceIntegrity.Unchanged(work, snapshot, true), "Existing directory removal detected");
        Directory.CreateDirectory(Path.Combine(work, "empty"));

        Write(work, "app.txt", "changed source");
        Check(!WorkspaceIntegrity.Unchanged(work, snapshot, true) && !WorkspaceIntegrity.Unchanged(work, snapshot, false), "Source-byte changes rejected");
        Write(work, "app.txt", "original source");
        File.Delete(Path.Combine(work, "app.txt"));
        Check(!WorkspaceIntegrity.Unchanged(work, snapshot, true), "Missing source rejected");
        Directory.CreateDirectory(Path.Combine(work, "app.txt"));
        Check(!WorkspaceIntegrity.Unchanged(work, snapshot, true), "File replaced with directory rejected");
        Directory.Delete(Path.Combine(work, "app.txt"));
        Write(work, "app.txt", "original source");

        if (OperatingSystem.IsWindows())
        {
            var original = File.GetAttributes(script);
            try
            {
                File.SetAttributes(script, original | FileAttributes.ReadOnly);
                Check(!WorkspaceIntegrity.Unchanged(work, snapshot, true), "Test read-only attribute mutation rejected");
                Check(!WorkspaceIntegrity.Unchanged(work, snapshot, false), "Review read-only attribute mutation rejected");
            }
            finally { File.SetAttributes(script, original); }
            foreach (var directory in new[] { work, Path.Combine(work, "src"), Path.Combine(work, "empty") })
            {
                var attributes = File.GetAttributes(directory);
                try
                {
                    File.SetAttributes(directory, attributes ^ FileAttributes.ReadOnly);
                    Check(!WorkspaceIntegrity.Unchanged(work, snapshot, true), "Test directory/root read-only attribute mutation rejected");
                    Check(!WorkspaceIntegrity.Unchanged(work, snapshot, false), "Review directory/root read-only attribute mutation rejected");
                }
                finally { File.SetAttributes(directory, attributes); }
            }
        }
        else
        {
            foreach (var directory in new[] { work, Path.Combine(work, "src"), Path.Combine(work, "empty") })
            {
                var mode = File.GetUnixFileMode(directory);
                try
                {
                    File.SetUnixFileMode(directory, mode ^ UnixFileMode.GroupWrite);
                    Check(!WorkspaceIntegrity.Unchanged(work, snapshot, true), "Test directory/root Unix permission mutation rejected");
                    Check(!WorkspaceIntegrity.Unchanged(work, snapshot, false), "Review directory/root Unix permission mutation rejected");
                }
                finally { File.SetUnixFileMode(directory, mode); }
            }
            foreach (var path in new[] { script, work, Path.Combine(work, "src"), Path.Combine(work, "empty") })
            {
                var originalMode = File.GetUnixFileMode(path);
                foreach (var specialMode in new[] { UnixFileMode.SetUser, UnixFileMode.SetGroup, UnixFileMode.StickyBit })
                {
                    try
                    {
                        File.SetUnixFileMode(path, originalMode ^ specialMode);
                        Check(!WorkspaceIntegrity.Unchanged(work, snapshot, true), "Test setuid/setgid/sticky permission mutation rejected");
                        Check(!WorkspaceIntegrity.Unchanged(work, snapshot, false), "Review setuid/setgid/sticky permission mutation rejected");
                    }
                    finally { File.SetUnixFileMode(path, originalMode); }
                }
            }
            File.SetUnixFileMode(script, (UnixFileMode)0x1ED);
            Check(!WorkspaceIntegrity.Unchanged(work, snapshot, true), "Test executable-bit mutation rejected");
            Check(!WorkspaceIntegrity.Unchanged(work, snapshot, false), "Review executable-bit mutation rejected");
            File.SetUnixFileMode(script, (UnixFileMode)0x180);
            Check(!WorkspaceIntegrity.Unchanged(work, snapshot, true), "Non-execute Unix permission changes rejected");
            File.SetUnixFileMode(script, (UnixFileMode)0x1A4);

            var outside = Path.Combine(root, "outside.sh");
            File.Copy(script, outside);
            File.Delete(script); File.CreateSymbolicLink(script, outside);
            Check(!WorkspaceIntegrity.Unchanged(work, snapshot, true), "Source symlink replacement rejected even with identical content");
            Check(!WorkspaceIntegrity.Unchanged(work, snapshot, false), "Reviewer source symlink replacement rejected");
            Reject(() => WorkspaceIntegrity.Capture(work));
            File.Delete(script); File.Copy(outside, script); File.SetUnixFileMode(script, (UnixFileMode)0x1A4);

            var movedSource = Path.Combine(root, "moved-src");
            Directory.Move(Path.Combine(work, "src"), movedSource);
            Directory.CreateSymbolicLink(Path.Combine(work, "src"), movedSource);
            Check(!WorkspaceIntegrity.Unchanged(work, snapshot, true), "Source parent symlink replacement rejected");
            Directory.Delete(Path.Combine(work, "src")); Directory.Move(movedSource, Path.Combine(work, "src"));

            var movedWork = Path.Combine(root, "moved-work");
            Directory.Move(work, movedWork); Directory.CreateSymbolicLink(work, movedWork);
            Check(!WorkspaceIntegrity.Unchanged(work, snapshot, true), "Workspace root symlink replacement rejected");
            Directory.Delete(work); Directory.Move(movedWork, work);
        }
        Check(WorkspaceIntegrity.Unchanged(work, snapshot, false), "Restored original content and permissions accepted");
        var other = Path.Combine(root, "other-work"); SourceArchive.Copy(work, other);
        Check(!WorkspaceIntegrity.Unchanged(other, snapshot, true), "A snapshot cannot be applied to a different workspace path");
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Cancel(() => WorkspaceIntegrity.Capture(work, cancellation.Token));
        Cancel(() => WorkspaceIntegrity.Unchanged(work, snapshot, true, cancellation.Token));
        Console.WriteLine("PASS: workspace source/content/file/directory/root permission integrity, Unix execute and Windows read-only attributes, test-output allowance, exact read-only review inventory, symlink/path replacements and cancellation");
    }
}
