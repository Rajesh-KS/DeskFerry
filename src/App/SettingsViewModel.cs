using System.IO;
using System.Runtime.CompilerServices;
using DeskFerry.Core;
using DeskFerry.Core.Protocol;
using DeskFerry.Core.Security;

namespace DeskFerry.App;

/// <summary>The page "Settings", and what the page "Security" says about the access password.</summary>
public sealed class SettingsViewModel : Observable
{
    private readonly AppSettings _settings;
    private readonly AppDevices _devices;
    private readonly OwnAccess _access;
    private readonly Func<DeviceId> _me;
    private readonly Func<Task> _restart;

    /// <param name="me">The ID of this PC.</param>
    /// <param name="restart">After a change of how this PC can be reached.</param>
    public SettingsViewModel(AppSettings settings, AppDevices devices, OwnAccess access, Func<DeviceId> me, Func<Task> restart)
    {
        _restart = restart;
        _settings = settings;
        _devices = devices;
        _access = access;
        _me = me;
        PcName = UsedName;
        SaveNameCommand = new Command(SaveName);
        TurnOnCommand = new Command(TurnOnAsync, () => !IsWorking);
        TurnOffCommand = new Command(TurnOff, () => IsAccessOn);
        SuggestCommand = new Command(Suggest);
    }

    public Command SaveNameCommand { get; }
    public Command TurnOnCommand { get; }
    public Command TurnOffCommand { get; }
    public Command SuggestCommand { get; }

    /// <summary>What went wrong while saving, or empty.</summary>
    public string Error { get => field; private set => Set(ref field, value); } = "";

    // This PC

    public string PcName { get => field; set => Set(ref field, value); }
    public string UsedName => _settings.Now.PcName ?? _devices.PcName;
    public string ReceiveFolder => _settings.Now.ReceiveFolder ?? _devices.ReceiveFolder;

    public void SetReceiveFolder(string folder)
    {
        Save(s => s with { ReceiveFolder = folder });
        Changed(nameof(ReceiveFolder));
    }

    public bool StartsWithWindows
    {
        get => _devices.Startup.IsOn;
        set
        {
            try
            {
                _devices.Startup.IsOn = value;
                Error = "";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                Error = $"Windows did not allow it: {e.Message}";
            }

            Changed(nameof(StartsWithWindows));
        }
    }

    /// <summary>Closing the window leaves DeskFerry running next to the clock.</summary>
    public bool KeepsRunning { get => _settings.Now.KeepsRunning; set => Save(s => s with { KeepsRunning = value }); }

    public bool ConnectsDirectly { get => !_settings.Now.AlwaysUsesServer; set => Save(s => s with { AlwaysUsesServer = !value }); }

    /// <summary>PCs in the same network find this one by its ID, without the internet.</summary>
    public bool IsFoundInNetwork
    {
        get => !_settings.Now.HidesInNetwork;
        set
        {
            Save(s => s with { HidesInNetwork = !value });
            _ = _restart();
        }
    }

    // Access password

    public bool IsAccessOn => _access.IsOn;
    public string AccessText => IsAccessOn ? "Unattended access is on" : "Unattended access is off";
    public string TurnOnText => IsWorking ? "Saving…" : IsAccessOn ? "Change password" : "Turn on";
    public string NewPassword { get => field; set => Set(ref field, value); } = "";
    public string Repeated { get => field; set => Set(ref field, value); } = "";
    public string AccessError { get => field; private set => Set(ref field, value); } = "";

    /// <summary>A made-up password, shown so that the user can write it down.</summary>
    public string Suggested { get => field; private set => Set(ref field, value); } = "";

    public bool IsWorking
    {
        get => field;
        private set
        {
            Set(ref field, value);
            Changed(nameof(TurnOnText));
            TurnOnCommand.Refresh();
        }
    }

    /// <summary>It was turned on or off, here or because the ID changed.</summary>
    public void ShowAccess()
    {
        Changed(nameof(IsAccessOn));
        Changed(nameof(AccessText));
        Changed(nameof(TurnOnText));
        TurnOffCommand.Refresh();
    }

    public async Task TurnOnAsync()
    {
        if (AccessPassword.Problem(NewPassword) is { } problem)
        {
            AccessError = problem;
            return;
        }

        if (NewPassword != Repeated)
        {
            AccessError = "The two passwords are not the same.";
            return;
        }

        AccessError = "";
        IsWorking = true;
        try
        {
            await _access.TurnOnAsync(NewPassword, _me());
            (NewPassword, Repeated, Suggested) = ("", "", "");
            if (!KeepsRunning)
                KeepsRunning = true; // or this PC could not be reached after closing the window
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AccessError = $"Could not save: {e.Message}";
        }

        IsWorking = false;
        ShowAccess();
    }

    private Task TurnOff()
    {
        try
        {
            _access.TurnOff();
            AccessError = "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AccessError = $"Could not save: {e.Message}";
        }

        ShowAccess();
        return Task.CompletedTask;
    }

    private Task Suggest()
    {
        Suggested = NewPassword = Repeated = AccessPassword.Create();
        AccessError = "";
        return Task.CompletedTask;
    }

    private Task SaveName()
    {
        var name = PcName.Trim();
        Save(s => s with { PcName = name.Length == 0 || name == _devices.PcName ? null : name[..Math.Min(name.Length, Connect.MaxName)] }, nameof(UsedName));
        PcName = UsedName;
        return Task.CompletedTask;
    }

    private void Save(Func<SettingsContent, SettingsContent> change, [CallerMemberName] string name = "")
    {
        try
        {
            _settings.Change(change);
            Error = "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Error = $"Could not save: {e.Message}";
        }

        Changed(name);
    }
}
