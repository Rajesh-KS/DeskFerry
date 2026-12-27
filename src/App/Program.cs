using DeskFerry.Windows;

namespace DeskFerry.App;

/// <summary>One program with several jobs. Without arguments it is the normal app.</summary>
internal static class Program
{
    public const string SetupArgument = "--setup-locked-access";

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains(LockedAccess.ServiceArgument))
            return LockedAccessService.Run();

        var app = new App
        {
            Job = args.Contains(LockedAccess.HostArgument) ? Job.LockedHost : args.Contains(SetupArgument) ? Job.Setup : Job.Normal,
        };
        app.InitializeComponent();
        return app.Run();
    }
}

public enum Job { Normal, Setup, LockedHost }
