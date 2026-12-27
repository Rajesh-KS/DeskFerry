namespace DeskFerry.Core;

/// <summary>Values that the app and the server must agree on.</summary>
public static class ProductInfo
{
    public const string Name = "DeskFerry";
    public const int ProtocolVersion = 5;

    /// <summary>
    /// The server for PCs in different networks, see the folder "cloud". Empty until it is on the internet; then
    /// the app connects only PCs in the same network, unless the user names a server.
    /// </summary>
    public const string InternetServer = "";

    public static string Version =>
        typeof(ProductInfo).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public static string Title => $"{Name} {Version}";
}
