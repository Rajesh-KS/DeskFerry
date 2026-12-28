using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace DeskFerry.Core.Tests;

/// <summary>What everybody who downloads DeskFerry gets with it.</summary>
public class RepositoryTests
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", ".."));

    private static readonly string[] Skipped = ["bin", "obj", "node_modules", ".git", ".wrangler", "publish", "superpowers"];

    private static string ThisFile([CallerFilePath] string path = "") => path;

    private static IEnumerable<string> TextFiles(string folder) =>
        Directory.EnumerateFiles(folder)
            .Where(f => Path.GetExtension(f) is ".cs" or ".xaml" or ".csproj" or ".props" or ".md" or ".ts" or ".json" or ".jsonc" or ".yml" or ".example")
            .Concat(Directory.EnumerateDirectories(folder).Where(d => !Skipped.Contains(Path.GetFileName(d))).SelectMany(TextFiles));

    /// <summary>Everybody brings his own server. So nobody's address or account may get in by accident.</summary>
    [Fact]
    public void It_contains_no_server_and_no_account_of_anybody()
    {
        var files = TextFiles(Root).ToList();
        Assert.Contains(files, f => Path.GetFileName(f) == "wrangler.jsonc");

        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            foreach (Match address in Regex.Matches(text, @"[A-Za-z0-9-]+(?=\.workers\.dev)"))
                Assert.True(address.Value is "example" or "NAME", $"{file} contains the server {address.Value}");
            Assert.False(Regex.IsMatch(text, @"account_id""?\s*[:=]"), $"{file} names an account of Cloudflare");
        }
    }

    [Theory]
    [InlineData("README.md")]
    [InlineData("docs/server-setup.md")]
    public void The_guides_lead_to_the_same_setup_page_as_the_app(string guide)
    {
        Assert.Contains(ProductInfo.ServerSetupPage, File.ReadAllText(Path.Combine(Root, guide)));
    }

    [Fact]
    public void The_links_of_the_app_lead_to_things_that_exist()
    {
        const string main = "https://github.com/Rajesh-KS/DeskFerry/";
        var folder = Regex.Match(ProductInfo.ServerSetupPage, $@"^https://deploy\.workers\.cloudflare\.com/\?url={Regex.Escape(main)}tree/main/(.+)$");
        Assert.True(File.Exists(Path.Combine(Root, folder.Groups[1].Value, "wrangler.jsonc")));
        Assert.StartsWith(main + "blob/main/", ProductInfo.ServerGuide);
        Assert.True(File.Exists(Path.Combine(Root, ProductInfo.ServerGuide[(main + "blob/main/").Length..])));
    }
}
