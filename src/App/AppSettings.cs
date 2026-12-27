using System.IO;
using System.Text.Json;

namespace DeskFerry.App;

/// <summary>Settings of this Windows user, kept as JSON in the app's folder.</summary>
public sealed class AppSettings
{
    private sealed record Content(string? ServerCode);

    private readonly string _file;

    public AppSettings(string folder)
    {
        Folder = folder;
        Directory.CreateDirectory(folder);
        _file = Path.Combine(folder, "settings.json");
        try
        {
            if (File.Exists(_file))
                ServerCode = JsonSerializer.Deserialize<Content>(File.ReadAllText(_file))?.ServerCode;
        }
        catch (JsonException)
        {
            // Damaged: the app asks for the server code again.
        }
    }

    public string Folder { get; }
    public string? ServerCode { get; private set; }

    public void SaveServerCode(string code)
    {
        File.WriteAllText(_file, JsonSerializer.Serialize(new Content(code)));
        ServerCode = code;
    }
}
