using DeskFerry.Core;
using DeskFerry.Core.Security;

namespace DeskFerry.App;

/// <summary>Whether this PC can be opened with an access password while nobody is there. Off until its owner turns it on.</summary>
public sealed class OwnAccess(AppSettings settings, ISecretStore secrets)
{
    /// <summary>Null while it is off, or before the ID of this PC is known.</summary>
    public PasswordGuard? Guard { get; private set; }

    public bool IsOn => settings.Now.Access is not null;

    /// <summary>The ID of this PC is known. False if the saved password does not belong to it any more; then access is off.</summary>
    public bool Follow(DeviceId me)
    {
        if (settings.Now.Access is not { } access)
            return true;
        if (access.Id == me.ToString() && secrets.Unprotect(access.Secret) is { } stretched)
        {
            if (Guard?.Password != stretched)
                Guard = new PasswordGuard(TimeProvider.System, stretched);
            return true;
        }

        TurnOff();
        return false;
    }

    public async Task TurnOnAsync(string password, DeviceId me)
    {
        var stretched = await Task.Run(() => AccessPassword.Stretch(password, me));
        settings.Change(s => s with { Access = new SavedAccess(me.ToString(), secrets.Protect(stretched)) });
        Guard = new PasswordGuard(TimeProvider.System, stretched);
    }

    public void TurnOff()
    {
        Guard = null;
        settings.Change(s => s with { Access = null });
    }
}
