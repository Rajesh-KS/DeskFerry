using System.IO;
using System.Text.Json;

namespace DeskFerry.App;

/// <summary>A PC on the page "My devices".</summary>
/// <param name="IsMine">It is opened with its access password instead of asking.</param>
/// <param name="Secret">The saved access password, encrypted by <see cref="ISecretStore"/>, or null.</param>
public sealed record SavedDevice(string Id, string Name, bool IsMine, string? Secret);

/// <summary>The access password of this PC.</summary>
/// <param name="Id">The ID that it was made for. With another ID it does not work.</param>
/// <param name="Secret">Encrypted by <see cref="ISecretStore"/>.</param>
public sealed record SavedAccess(string Id, string Secret);

public sealed record SettingsContent
{
    /// <summary>The server for other networks. Everybody brings his own, so there is none at first.</summary>
    public string? InternetServer { get; init; }

    /// <summary>The password of that server, protected by <see cref="ISecretStore"/>.</summary>
    public string? InternetServerKey { get; init; }

    /// <summary>Which of the IDs of its key this PC uses, see <see cref="Core.DeviceId.For"/>.</summary>
    public int IdChoice { get; init; }

    /// <summary>PCs in the same network cannot find this one. They can still use the internet.</summary>
    public bool HidesInNetwork { get; init; }
    public string? PcName { get; init; }
    public string? ReceiveFolder { get; init; }
    public bool AlwaysUsesServer { get; init; }
    public bool KeepsRunning { get; init; }
    public SavedAccess? Access { get; init; }
    public SavedDevice[] Devices { get; init; } = [];
}

/// <summary>Settings of this Windows user, kept as JSON in the app's folder.</summary>
public sealed class AppSettings
{
    private readonly string _file;

    public AppSettings(string folder)
    {
        Folder = folder;
        Directory.CreateDirectory(folder);
        _file = Path.Combine(folder, "settings.json");
        try
        {
            if (File.Exists(_file))
                Now = JsonSerializer.Deserialize<SettingsContent>(File.ReadAllText(_file)) ?? new SettingsContent();
        }
        catch (JsonException)
        {
            // Damaged: the app starts with the usual settings. The damaged file is kept.
            File.Copy(_file, _file + ".damaged", overwrite: true);
        }

        if (Now.Devices is null)
            Now = Now with { Devices = [] };
        if (Now.IdChoice is < 0 or >= Core.DeviceId.Choices)
            Now = Now with { IdChoice = 0 };
    }

    public string Folder { get; }
    public SettingsContent Now { get; private set; } = new();

    /// <exception cref="IOException">Could not be saved. Then nothing changed.</exception>
    /// <exception cref="UnauthorizedAccessException">The same.</exception>
    public void Change(Func<SettingsContent, SettingsContent> change)
    {
        var changed = change(Now);
        var temporary = _file + ".new"; // a crash while writing must not cost the old settings
        File.WriteAllText(temporary, JsonSerializer.Serialize(changed));
        File.Move(temporary, _file, overwrite: true);
        Now = changed;
    }
}
