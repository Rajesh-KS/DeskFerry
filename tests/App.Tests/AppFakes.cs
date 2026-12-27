namespace DeskFerry.App.Tests;

/// <summary>Turned around, so that a test notices plain text in the settings.</summary>
internal sealed class FakeSecrets : ISecretStore
{
    public string Protect(string secret) => "protected:" + string.Concat(secret.Reverse());
    public string? Unprotect(string text) => text.StartsWith("protected:") ? string.Concat(text[10..].Reverse()) : null;
}

internal sealed class FakeStartup : IStartup
{
    public bool IsOn { get; set; }
}
