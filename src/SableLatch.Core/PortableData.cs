namespace SableLatch.Core;

public static class PortableData
{
    public static string DefaultDirectory(string root) => Directory.Exists(Path.Combine(root, "SableLatch-data"))
        ? Path.Combine(root, "SableLatch-data") : Path.Combine(root, "Sable-data");

    // A readable recovery key beside the files it opens gives both to anyone who copies the folder.
    public static bool IsInside(string path, params string[] folders)
    {
        path = Path.GetFullPath(path);
        foreach (var folder in folders.Where(f => !string.IsNullOrWhiteSpace(f)))
        {
            var root = Path.GetFullPath(folder);
            if (!Path.EndsInDirectorySeparator(root)) root += Path.DirectorySeparatorChar;
            if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static string ResolveFolder(string folder)
    {
        var current = new DirectoryInfo(folder);
        for (var depth = 0; depth < 32; depth++)
        {
            var suffix = "";
            var resolved = false;
            for (var part = current; part is not null; part = part.Parent)
            {
                if (part.Exists && part.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                    part.ResolveLinkTarget(true) is { } target)
                {
                    current = new DirectoryInfo(Path.Combine(target.FullName, suffix));
                    resolved = true;
                    break;
                }
                suffix = Path.Combine(part.Name, suffix);
            }
            if (!resolved) return current.FullName;
        }
        throw new IOException("Could not resolve protected folder.");
    }

    public static void SaveRecoveryKey(string path, string recovery, params string[] folders)
    {
        path = Path.GetFullPath(path);
        if (IsInside(path, folders) || IsInside(path, folders.Where(f => !string.IsNullOrWhiteSpace(f)).Select(ResolveFolder).ToArray()) ||
            !string.Equals(Path.GetExtension(path), ".txt", StringComparison.OrdinalIgnoreCase) ||
            path.AsSpan(Path.GetPathRoot(path)!.Length).Contains(':'))
            throw new IOException("Choose a new .txt file outside the app, vault and backup folders.");
        for (var parent = Directory.GetParent(path); parent is not null; parent = parent.Parent)
            if (parent.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Choose a folder without links or junctions.");
        // Never follow a pre-existing file link or overwrite another recovery key.
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using var writer = new StreamWriter(file, new System.Text.UTF8Encoding(false), leaveOpen: true);
            writer.WriteLine("Sable recovery key");
            writer.WriteLine("Keep this file private, outside your vault. Anyone with this key can recover the vault.");
            writer.WriteLine();
            writer.WriteLine(recovery);
            writer.Flush();
            file.Flush(true);
        }
        catch
        {
            file.Dispose();
            try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }
}
