using System.IO;
using DeskFerry.Windows;
using Microsoft.Win32;
using Xunit;

namespace DeskFerry.App.Tests;

[Collection("Screen")]
public class BackgroundTests
{
    [Fact]
    public void Starting_with_windows_can_be_turned_on_and_off()
    {
        const string name = "DeskFerry test";
        var startup = new WindowsStartup(name);
        try
        {
            Assert.False(startup.IsOn);
            startup.IsOn = true;
            Assert.True(startup.IsOn);
            using var list = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run")!;
            Assert.Equal($"\"{Environment.ProcessPath}\" --background", list.GetValue(name));
        }
        finally
        {
            startup.IsOn = false;
        }

        Assert.False(startup.IsOn);
    }

    [Fact]
    public void A_saved_secret_can_be_read_only_through_windows()
    {
        var store = new SecretStore();
        var text = store.Protect("stretched password");
        Assert.DoesNotContain("stretched", text);
        Assert.Equal("stretched password", store.Unprotect(text));
        Assert.Null(store.Unprotect("AAAA"));
        Assert.Null(store.Unprotect("not base64!"));
    }

    [Fact]
    public void The_icon_next_to_the_clock_comes_and_goes() => UiThread.Run(async () =>
    {
        using var tray = new TrayIcon("DeskFerry test");
        tray.Text = new string('x', 300); // longer than Windows allows
        await Task.Delay(100);
    });

    [Fact]
    public void The_licenses_are_part_of_the_program()
    {
        using var reader = new StreamReader(typeof(SecurityPage).Assembly.GetManifestResourceStream("THIRD-PARTY-NOTICES.txt")!);
        Assert.Contains("Concentus", reader.ReadToEnd());
    }
}
