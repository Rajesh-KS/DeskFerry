using System.IO;
using System.Security;
using Microsoft.Win32;

namespace DeskFerry.Windows;

/// <summary>The list of programs that Windows starts for this user. No administrator is needed.</summary>
/// <param name="name">Another name only for tests.</param>
public sealed class WindowsStartup(string name = "DeskFerry")
{
    public const string InBackground = "--background";
    private const string List = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static string Line => $"\"{Environment.ProcessPath}\" {InBackground}";

    public bool IsOn
    {
        get
        {
            using var list = Registry.CurrentUser.OpenSubKey(List);
            return list?.GetValue(name) is string;
        }
        set
        {
            using var list = Registry.CurrentUser.CreateSubKey(List);
            if (value)
                list.SetValue(name, Line);
            else
                list.DeleteValue(name, throwOnMissingValue: false);
        }
    }

    /// <summary>The program was moved to another folder: Windows should start it from there.</summary>
    public void Follow()
    {
        try
        {
            if (IsOn)
                IsOn = true;
        }
        catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException)
        {
            // It still starts from the old place, if that exists.
        }
    }
}
