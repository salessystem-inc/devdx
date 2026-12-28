namespace DevDX.Core;

public sealed record WorkspaceSnapshot(
    string Root,
    SortedDictionary<string, string> Manifest,
    SortedDictionary<string, int> Permissions,
    string[] Entries,
    SortedDictionary<string, int> DirectoryPermissions);

/// <summary>Captures an extracted source payload before an external test or reviewer operates on it.</summary>
public static class WorkspaceIntegrity
{
    static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    static FileAttributes Plain(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Workspace links/reparse points are not supported");
        return attributes;
    }

    static string PlainPath(string root, string relative, bool directory)
    {
        if (relative.Length == 0 || relative.Contains('\\') || relative.Contains(':') || relative.StartsWith('/') || relative.EndsWith('/'))
            throw new InvalidDataException("Unsafe workspace path");
        var path = root;
        if ((Plain(root) & FileAttributes.Directory) == 0) throw new InvalidDataException("Workspace root is not a directory");
        var parts = relative.Split('/');
        for (var index = 0; index < parts.Length; index++)
        {
            var part = parts[index];
            if (part.Length == 0 || part is "." or "..") throw new InvalidDataException("Unsafe workspace path");
            path = Path.Combine(path, part);
            var attributes = Plain(path);
            var expectedDirectory = index < parts.Length - 1 || directory;
            if (((attributes & FileAttributes.Directory) != 0) != expectedDirectory)
                throw new InvalidDataException("Workspace file/directory identity changed");
        }
        return path;
    }

    static int Permission(string root, string relative, bool directory = false)
    {
        var path = relative.Length == 0 && directory ? root : PlainPath(root, relative, directory);
        if (directory && (Plain(path) & FileAttributes.Directory) == 0)
            throw new InvalidDataException("Workspace directory identity changed");
        return OperatingSystem.IsWindows()
            ? (int)(File.GetAttributes(path) & FileAttributes.ReadOnly)
            : (int)File.GetUnixFileMode(path) & 0xFFF;
    }

    // Unlike SourceArchive.Manifest, this inventory does not filter newly added cache/build files.
    // A read-only reviewer must leave even those names alone. Tests may add such outputs explicitly.
    static string[] Inventory(string root, CancellationToken token)
    {
        var entries = new SortedSet<string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if ((Plain(root) & FileAttributes.Directory) == 0) throw new InvalidDataException("Workspace root is not a directory");
        void Walk(string directory)
        {
            token.ThrowIfCancellationRequested();
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                token.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
                if (!names.Add(relative)) throw new InvalidDataException("Workspace path collision");
                if (names.Count > 100000) throw new InvalidDataException("Workspace entry limit exceeded");
                var isDirectory = (Plain(path) & FileAttributes.Directory) != 0;
                entries.Add(relative + (isDirectory ? "/" : ""));
                if (isDirectory) Walk(path);
            }
        }
        Walk(root);
        return entries.ToArray();
    }

    public static WorkspaceSnapshot Capture(string root, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        root = Path.GetFullPath(root);
        var manifest = SourceArchive.Manifest(root, token);
        var entries = Inventory(root, token);
        // The call belongs immediately after verified payload extraction. Refuse to silently
        // omit a pre-existing file which a general source-import policy would filter away.
        if (!entries.Where(path => !path.EndsWith('/')).SequenceEqual(manifest.Keys))
            throw new InvalidDataException("Capture requires a clean source payload without excluded files");
        var permissions = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var path in manifest.Keys)
        {
            token.ThrowIfCancellationRequested();
            permissions.Add(path, Permission(root, path));
        }
        var directoryPermissions = new SortedDictionary<string, int>(StringComparer.Ordinal)
        {
            [""] = Permission(root, "", directory: true)
        };
        foreach (var path in entries.Where(path => path.EndsWith('/')))
        {
            token.ThrowIfCancellationRequested();
            directoryPermissions.Add(path[..^1], Permission(root, path[..^1], directory: true));
        }
        token.ThrowIfCancellationRequested();
        return new(root, manifest, permissions, entries, directoryPermissions);
    }

    public static bool Unchanged(string root, WorkspaceSnapshot snapshot, bool allowAddedFiles, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(snapshot);
        root = Path.GetFullPath(root);
        if (!root.Equals(snapshot.Root, PathComparison) || !snapshot.Manifest.Keys.SequenceEqual(snapshot.Permissions.Keys) ||
            !snapshot.DirectoryPermissions.Keys.SequenceEqual(new[] { "" }.Concat(snapshot.Entries.Where(path => path.EndsWith('/')).Select(path => path[..^1])).Order(StringComparer.Ordinal))) return false;
        try
        {
            if ((Plain(root) & FileAttributes.Directory) == 0) return false;
            if (!allowAddedFiles && !Inventory(root, token).SequenceEqual(snapshot.Entries)) return false;
            // Check the root and original directories, including their permissions and empty ones.
            // Added test output is not walked.
            foreach (var entry in snapshot.DirectoryPermissions)
            {
                token.ThrowIfCancellationRequested();
                if (Permission(root, entry.Key, directory: true) != entry.Value) return false;
            }
            foreach (var entry in snapshot.Permissions)
            {
                token.ThrowIfCancellationRequested();
                if (Permission(root, entry.Key) != entry.Value) return false;
            }
            return SourceArchive.ContainsUnchanged(root, snapshot.Manifest, token);
        }
        catch (IOException) { return false; }
        catch (InvalidDataException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
