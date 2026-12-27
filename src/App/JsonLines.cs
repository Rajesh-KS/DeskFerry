using System.IO;
using System.Text.Json;

namespace DeskFerry.App;

/// <summary>A list that grows, one JSON line for each entry. The file never leaves the PC.</summary>
public sealed class JsonLines<T> where T : class
{
    private const int Keep = 1000;
    private readonly string _file;
    private readonly List<T> _all = [];

    public JsonLines(string file)
    {
        _file = file;
        if (!File.Exists(_file))
            return;
        foreach (var line in File.ReadLines(_file))
        {
            try
            {
                if (JsonSerializer.Deserialize<T>(line) is { } entry)
                    _all.Add(entry);
            }
            catch (JsonException)
            {
                // a damaged line: the others are still good
            }
        }
    }

    /// <summary>Newest first.</summary>
    public IReadOnlyList<T> All => [.. _all.AsEnumerable().Reverse().Take(Keep)];

    public void Add(T entry)
    {
        _all.Add(entry);
        try
        {
            File.AppendAllText(_file, JsonSerializer.Serialize(entry) + "\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Not worth an error message. The entry is on the list until the app closes.
        }
    }
}
