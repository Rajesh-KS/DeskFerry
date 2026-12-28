using System.Net.Http;
using DeskFerry.Core;
using DeskFerry.Core.Client;
using DeskFerry.Core.Direct;
using DeskFerry.Core.Lan;
using DeskFerry.Core.Session;

namespace DeskFerry.App;

/// <summary>What the app needs from this PC. Tests use pretended ones.</summary>
/// <param name="ReceiveFolder">Where files from other PCs are saved.</param>
public sealed record AppDevices(
    string PcName, string ReceiveFolder, Func<IScreenSource> OpenScreen, IPictureCodec Images, IVideoCodec Video, IInput Input, IClipboard Clipboard,
    ISoundDevices Sound, Func<ServerAddress, IDirectNetwork> OpenNetwork,
    ISecretStore Secrets, IStartup Startup)
{
    /// <summary>To find PCs in the same network and to be found there. Without it only the internet server is used.</summary>
    public LanFinder? Network { get; init; }

    /// <summary>To put an internet server into the account of the user.</summary>
    public CloudSetup Cloud { get; init; } = new(new HttpClient { Timeout = TimeSpan.FromSeconds(30) });

    /// <summary>For the service: it never asks anybody, so only the access password opens it.</summary>
    public bool NeedsAccessPassword { get; init; }

    /// <summary>The most that this PC ever allows.</summary>
    public Permissions Limit { get; init; } = Permissions.All;
}

/// <summary>Encrypts what only this Windows user on this PC may read.</summary>
public interface ISecretStore
{
    string Protect(string secret);

    /// <summary>Null if it is from another user or PC, or damaged.</summary>
    string? Unprotect(string text);
}

public interface IStartup
{
    /// <summary>DeskFerry starts in the background when this user signs in to Windows.</summary>
    bool IsOn { get; set; }
}
