using DeskFerry.Windows;

namespace DeskFerry.App;

/// <summary>Start with Windows, for the settings.</summary>
public sealed class Startup : IStartup
{
    private readonly WindowsStartup _windows = new();

    public Startup() => _windows.Follow();

    public bool IsOn { get => _windows.IsOn; set => _windows.IsOn = value; }
}
