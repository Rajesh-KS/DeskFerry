using System.Collections.ObjectModel;
using System.IO;
using DeskFerry.Core;

namespace DeskFerry.App;

/// <summary>The page "My devices".</summary>
public sealed class DevicesViewModel : Observable
{
    private readonly AppSettings _settings;
    private readonly Func<DeviceId, Task<string>> _check;
    private readonly Func<SavedDevice, Task> _connect;

    /// <param name="check">Returns the text for the status, for example "Online".</param>
    public DevicesViewModel(AppSettings settings, Func<DeviceId, Task<string>> check, Func<SavedDevice, Task> connect)
    {
        _settings = settings;
        _check = check;
        _connect = connect;
        AddCommand = new Command(AddAsync);
        Show();
    }

    public ObservableCollection<DeviceItem> Items { get; } = [];
    public bool IsEmpty => Items.Count == 0;
    public string NewId { get => field; set => Set(ref field, value); } = "";
    public string NewName { get => field; set => Set(ref field, value); } = "";
    public bool NewIsMine { get => field; set => Set(ref field, value); }
    public string Error { get => field; private set => Set(ref field, value); } = "";
    public Command AddCommand { get; }

    public SavedDevice? Find(string id) => _settings.Now.Devices.FirstOrDefault(d => d.Id == id);

    /// <summary>Adds it, or changes the one with the same ID.</summary>
    public bool Save(SavedDevice device)
    {
        try
        {
            _settings.Change(s => s with
            {
                Devices = [.. s.Devices.Where(d => d.Id != device.Id), device],
            });
            Error = "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Error = $"Could not save: {e.Message}";
            return false;
        }

        Show();
        return true;
    }

    /// <summary>Asks for all of them, one after the other.</summary>
    public async Task CheckAsync()
    {
        foreach (var item in Items.ToArray())
            if (DeviceId.TryParse(item.Id, out var id))
                item.Status = await _check(id);
    }

    private async Task AddAsync()
    {
        if (!DeviceId.TryParse(NewId, out var id))
        {
            Error = "The ID has nine digits.";
            return;
        }

        var name = NewName.Trim();
        var old = Find(id.ToString());
        if (!Save(new SavedDevice(id.ToString(), name.Length > 0 ? name : "PC", NewIsMine, NewIsMine ? old?.Secret : null)))
            return;
        (NewId, NewName, NewIsMine) = ("", "", false);
        await CheckAsync();
    }

    private void Remove(SavedDevice device)
    {
        try
        {
            _settings.Change(s => s with { Devices = [.. s.Devices.Where(d => d.Id != device.Id)] });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Error = $"Could not save: {e.Message}";
        }

        Show();
    }

    private void Show()
    {
        var status = Items.ToDictionary(i => i.Id, i => i.Status);
        Items.Clear();
        foreach (var device in _settings.Now.Devices.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase))
            Items.Add(new DeviceItem(device, () => _connect(device), () => Remove(device), () => Save(device with { Secret = null }))
            {
                Status = status.GetValueOrDefault(device.Id, ""),
            });
        Changed(nameof(IsEmpty));
    }
}

/// <summary>One row.</summary>
public sealed class DeviceItem(SavedDevice device, Func<Task> connect, Action remove, Func<bool> forget) : Observable
{
    public string Id => device.Id;
    public string Name => device.Name;
    public string Kind => !device.IsMine ? "Asks before connecting" : device.Secret is null ? "Opens with its access password" : "Password is saved";
    public bool HasSavedPassword => device.Secret is not null;
    public string Status { get => field; set => Set(ref field, value); } = "";

    public Command ConnectCommand { get; } = new(connect);

    public Command RemoveCommand { get; } = new(() =>
    {
        remove();
        return Task.CompletedTask;
    });

    public Command ForgetCommand { get; } = new(() =>
    {
        forget();
        return Task.CompletedTask;
    });
}
