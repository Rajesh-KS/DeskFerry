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
    private static readonly TimeSpan OnlineTime = TimeSpan.FromSeconds(8);

    /// <param name="program">The program file to install.</param>
    /// <param name="server">The code of the internet server that the app uses, or empty.</param>
    /// <returns>The ID for this access. It is another one than that of the app.</returns>
    /// <exception cref="InvalidOperationException">With a text for the user. Nothing runs then.</exception>
    public static async Task<string> InstallAsync(string program, string server, string password, bool allowCtrlAltDel)
    {
        if (AccessPassword.Problem(password) is { } problem)
            throw new InvalidOperationException(problem);

        await Task.Run(() => LockedAccess.CopyProgram(program));
        var settings = new AppSettings(LockedAccess.DataFolder);
        var key = KeyStore.LoadOrCreate(LockedAccess.DataFolder, DataProtectionScope.LocalMachine);
        var address = ServerAddress.TryParse(server, out var given) ? given : null;
        var choice = await FreeChoiceAsync(address, key, settings.Now.IdChoice);
        var secrets = new SecretStore(DataProtectionScope.LocalMachine);
        settings.Change(s => s with
        {
            InternetServer = address?.ToString(),
            InternetServerKey = address?.Key is { } secret ? secrets.Protect(secret) : null,
            IdChoice = choice,
            PcName = $"{Environment.MachineName} (locked)",
        });
        var id = DeviceId.For(key.PublicKey, choice);
        await new OwnAccess(settings, secrets).TurnOnAsync(password, id);
        LockedAccess.AllowCtrlAltDel(allowCtrlAltDel);
        await Task.Run(() => LockedAccess.CreateAndStart(id.ToString()));
        return id.ToString();
    }

    /// <summary>
    /// The saved password belongs to the ID, so the ID must not change later because another PC already has it.
    /// Without an answer of the server the first one is used; that is nearly always right.
    /// </summary>
    private static async Task<int> FreeChoiceAsync(ServerAddress? server, DeviceKey key, int choice)
    {
        for (var tries = 0; server is not null && tries < DeviceId.Choices; tries++)
        {
            var answer = new TaskCompletionSource<LinkChanged>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var stop = new CancellationTokenSource();
            var running = new ServerClient(server, key, DeviceId.For(key.PublicKey, choice), e =>
            {
                if (e is LinkChanged { State: LinkState.Online or LinkState.Stopped } link)
                    answer.TrySetResult(link);
                return Task.CompletedTask;
            }, new ClientOptions { Once = true, ConnectTime = OnlineTime }).RunAsync(stop.Token);
            var isTaken = (await answer.Task).Problem == LinkProblem.IdTaken;
            await stop.CancelAsync();
            await running;
            if (!isTaken)
                break;
            choice = (choice + 1) % DeviceId.Choices;
        }

        return choice;
    }
}
