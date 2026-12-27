namespace DeskFerry.Core;

/// <summary>Values that the app and the server must agree on.</summary>
public static class ProductInfo
{
    public const string Name = "DeskFerry";
    public const int ProtocolVersion = 4;

    public static string Version =>
        typeof(ProductInfo).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public static string Title => $"{Name} {Version}";
}
