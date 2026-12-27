using System.Globalization;

namespace DeskFerry.Core.Files;

/// <summary>Names and paths from the other PC are never trusted.</summary>
public static class FileNames
{
    private const int MaxLength = 150;

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    /// <summary>A plain file name that Windows can store and that shows what it is.</summary>
    public static string Clean(string name)
    {
        name = name[(name.LastIndexOfAny(['/', '\\']) + 1)..];
        name = string.Concat(name
            .Where(c => char.GetUnicodeCategory(c) != UnicodeCategory.Format) // for example "right to left"
            .Select(c => c < 32 || "<>:\"|?*".Contains(c) ? '_' : c));
        name = name.Trim().TrimEnd('.', ' ');
        if (name.Length > MaxLength)
        {
            var ending = Path.GetExtension(name);
            ending = ending.Length <= 20 ? ending : "";
            name = name[..(MaxLength - ending.Length)] + ending;
        }

        if (name.Length == 0)
            return "file";
        return Reserved.Contains(name.Split('.')[0].TrimEnd()) ? "_" + name : name;
    }

    /// <summary>
    /// Only paths like <c>C:\Folder</c>. Network paths are refused, because opening one sends the
    /// Windows login of this user to that server.
    /// </summary>
    public static bool IsLocalPath(string path) =>
        path.Length is >= 3 and <= 1000
        && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\'
        && path.IndexOfAny([':', '/', '<', '>', '"', '|', '?', '*'], 2) < 0
        && !path.Any(char.IsControl)
        && !path.Split('\\').Any(part => part is "." or "..");
}
