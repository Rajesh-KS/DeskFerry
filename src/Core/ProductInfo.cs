namespace DeskFerry.Core;

/// <summary>Values that the app and the server must agree on.</summary>
public static class ProductInfo
{
    public const string Name = "DeskFerry";
    public const int ProtocolVersion = 5;

    /// <summary>Puts a server into the user's own account at Cloudflare. DeskFerry has none for everybody.</summary>
    public const string ServerSetupPage = "https://deploy.workers.cloudflare.com/?url=https://github.com/Rajesh-KS/DeskFerry/tree/main/cloud";
    public const string ServerGuide = "https://github.com/Rajesh-KS/DeskFerry/blob/main/docs/server-setup.md";

    public static string Version =>
        typeof(ProductInfo).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public static string Title => $"{Name} {Version}";
}
