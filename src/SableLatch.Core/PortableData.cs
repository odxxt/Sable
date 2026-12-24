namespace SableLatch.Core;

public static class PortableData
{
    public static string DefaultDirectory(string root) => Directory.Exists(Path.Combine(root, "SableLatch-data"))
        ? Path.Combine(root, "SableLatch-data") : Path.Combine(root, "Sable-data");

    // A readable recovery key beside the files it opens gives both to anyone who copies the folder.
    public static bool IsInside(string path, params string[] folders)
    {
        path = Path.GetFullPath(path);
        return folders.Where(f => !string.IsNullOrWhiteSpace(f)).Any(f =>
            path.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(f)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
    }
}
