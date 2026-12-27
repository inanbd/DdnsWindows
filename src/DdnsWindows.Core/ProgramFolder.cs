namespace DdnsWindows.Core;

/// <summary>Decides whether the service can run from a folder, and copies the program somewhere better if not.</summary>
public static class ProgramFolder
{
    /// <summary>Folders that hold all kinds of files, so everything in them must not be copied along with the program.</summary>
    private static readonly string[] MixedFolders = ["Desktop", "Documents", "Downloads"];

    public static bool IsInside(string path, string? parent) =>
        !string.IsNullOrEmpty(parent)
        && Path.GetFullPath(path).StartsWith(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>True for a user's own folder, and for Downloads and the like. The program should have a folder to itself.</summary>
    public static bool IsMixed(string folder, string? userFolders)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return MixedFolders.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
            || (!string.IsNullOrEmpty(userFolders) && string.Equals(
                Path.GetDirectoryName(path), Path.TrimEndingDirectorySeparator(Path.GetFullPath(userFolders)), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Copies files and subfolders, replacing older copies. Links are left out, because they can point anywhere.</summary>
    public static void Copy(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos().Where(e => e.LinkTarget is null))
        {
            var destination = Path.Combine(target, entry.Name);
            if (entry is FileInfo file)
            {
                file.CopyTo(destination, overwrite: true);
            }
            else
            {
                Copy(entry.FullName, destination);
            }
        }
    }
}
