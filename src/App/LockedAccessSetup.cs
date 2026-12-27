using System.IO;
using System.Security.Cryptography;
using DeskFerry.Core;
using DeskFerry.Core.Client;
using DeskFerry.Core.Security;
using DeskFerry.Windows;

namespace DeskFerry.App;

/// <summary>Installs the service for access while this PC is locked. Needs an administrator.</summary>
public static class LockedAccessSetup
{
    private static readonly TimeSpan OnlineTime = TimeSpan.FromSeconds(20);

    /// <param name="program">The program file to install.</param>
    /// <returns>The ID for this access. It is another one than that of the app.</returns>
    /// <exception cref="InvalidOperationException">With a text for the user. Nothing runs then.</exception>
    public static async Task<string> InstallAsync(string program, string serverCode, string password, bool allowCtrlAltDel)
    {
        if (!ServerAddress.TryParse(serverCode, out var server))
            throw new InvalidOperationException("Set the server code in DeskFerry first.");
        if (AccessPassword.Problem(password) is { } problem)
            throw new InvalidOperationException(problem);

        await Task.Run(() => LockedAccess.CopyProgram(program));
        var settings = new AppSettings(LockedAccess.DataFolder);
        settings.Change(s => s with { ServerCode = server.ToString(), PcName = $"{Environment.MachineName} (locked)" });
        var id = await FindIdAsync(server, KeyStore.LoadOrCreate(LockedAccess.DataFolder, DataProtectionScope.LocalMachine));
        await new OwnAccess(settings, new SecretStore(DataProtectionScope.LocalMachine)).TurnOnAsync(password, id);
        LockedAccess.AllowCtrlAltDel(allowCtrlAltDel);
        await Task.Run(() => LockedAccess.CreateAndStart(id.ToString()));
        return id.ToString();
    }

    /// <summary>The server gives the ID, and the saved password belongs to it. So it is needed first.</summary>
    private static async Task<DeviceId> FindIdAsync(ServerAddress server, DeviceKey key)
    {
        var found = new TaskCompletionSource<DeviceId>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = new CancellationTokenSource();
        var running = new ServerClient(server, key, e =>
        {
            if (e is LinkChanged { Id: { } id })
                found.TrySetResult(id);
            return Task.CompletedTask;
        }).RunAsync(stop.Token);
        try
        {
            return await found.Task.WaitAsync(OnlineTime);
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException("The server did not answer. Check that DeskFerry is online and try again.");
        }
        finally
        {
            await stop.CancelAsync();
            await running;
        }
    }
}
