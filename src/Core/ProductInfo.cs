namespace DeskFerry.Core;

/// <summary>Values that the app and the server must agree on.</summary>
public static class ProductInfo
{
    public const string Name = "DeskFerry";
    public const int ProtocolVersion = 5;

    /// <summary>
    /// Here the user makes the token with which DeskFerry puts a server into his own account. What it may do is filled in
    /// already: change Workers, and see which account it is. DeskFerry has no server for everybody.
    /// </summary>
    public const string ServerSetupPage = "https://dash.cloudflare.com/profile/api-tokens?permissionGroupKeys=%5B%7B%22key%22%3A%22workers_scripts%22%2C%22type%22%3A%22edit%22%7D%2C%7B%22key%22%3A%22account_settings%22%2C%22type%22%3A%22read%22%7D%5D&accountId=%2A&zoneId=all&name=DeskFerry";
    public const string ServerGuide = "https://github.com/Rajesh-KS/DeskFerry/blob/main/docs/server-setup.md";

    public static string Version =>
        typeof(ProductInfo).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public static string Title => $"{Name} {Version}";
}
