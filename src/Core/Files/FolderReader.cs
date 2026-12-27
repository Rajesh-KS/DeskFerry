using DeskFerry.Core.Session;

namespace DeskFerry.Core.Files;

/// <summary>Lists folders of this PC for the controller. It only reads names, sizes and dates.</summary>
public static class FolderReader
{
    private const int MaxEntries = 20_000;

    public static (FolderStatus Status, FolderEntry[] Entries) Read(string path, Func<string, bool>? isLocal = null)
    {
        if (path.Length == 0)
            return (FolderStatus.Ok, Start());
        if (!(isLocal ?? FileNames.IsLocalPath)(path))
            return (FolderStatus.Denied, []);
        try
        {
            var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
            return (FolderStatus.Ok, [.. new DirectoryInfo(path).EnumerateFileSystemInfos("*", options)
                .Take(MaxEntries)
                .Select(i => new FolderEntry(i.Name, i is DirectoryInfo, i is FileInfo f ? f.Length : 0, Seconds(i.LastWriteTimeUtc)))
                .OrderByDescending(e => e.IsFolder).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)]);
        }
        catch (UnauthorizedAccessException)
        {
            return (FolderStatus.Denied, []);
        }
        catch (IOException)
        {
            return (FolderStatus.NotFound, []);
        }
    }

    /// <summary>The usual folders and the drives, with their whole path as the name.</summary>
    private static FolderEntry[] Start()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] usual =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Path.Combine(home, "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        ];
        var drives = DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType != DriveType.Network).Select(d => d.Name);
        return [.. usual.Where(Directory.Exists).Concat(drives).Distinct().Select(p => new FolderEntry(p, true, 0, 0))];
    }

    private static long Seconds(DateTime utc) => Math.Max(0, new DateTimeOffset(utc, TimeSpan.Zero).ToUnixTimeSeconds());
}
