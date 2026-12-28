using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using DeskFerry.Core.Client;
using Xunit;

namespace DeskFerry.Core.Tests;

/// <summary>Answers like the account of somebody at Cloudflare, and like the server that is put into it.</summary>
internal sealed class FakeCloudflare : HttpMessageHandler
{
    public const string Token = "cfut_0123456789012345678901234567890123456789abcdef01";

    public List<string> Accounts { get; init; } = ["acc1"];
    public string? Subdomain { get; set; }
    public string? MigrationTag { get; set; }
    public HashSet<string> TakenNames { get; } = [];
    public int NamesToRefuse { get; set; }
    public bool Answers { get; init; } = true;

    /// <summary>Path and answer that replace the usual one.</summary>
    public (string Path, HttpStatusCode Status, string Body)? Failure { get; set; }

    public List<string> Requests { get; } = [];
    public JsonNode? Metadata { get; private set; }
    public string? Script { get; private set; }
    public string? UploadType { get; private set; }
    public bool IsPublic { get; private set; }

    /// <param name="domain">The app connects to the server afterwards, so its tests need a name that leads nowhere.</param>
    public CloudSetup Setup(string domain = "workers.dev") => new(new HttpClient(this), TimeSpan.FromMilliseconds(1), domain);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        var uri = request.RequestUri!;
        if (uri.Host != "api.cloudflare.com")
            return AnswerAsServer(request);

        var path = uri.AbsolutePath.Replace("/client/v4/", "");
        Requests.Add($"{request.Method} {path}");
        if (request.Headers.Authorization?.ToString() != $"Bearer {Token}")
            return No(HttpStatusCode.BadRequest, 6003, "Invalid request headers");
        if (Failure is { } failure && path == failure.Path)
            return Text(failure.Status, failure.Body);

        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancel);
        switch ($"{request.Method} {path}")
        {
            case "GET accounts":
                return Ok(new JsonArray([.. Accounts.Select(a => (JsonNode)new JsonObject { ["id"] = a, ["name"] = "Somebody" })]));
            case "GET accounts/acc1/workers/scripts":
                return Ok(MigrationTag is null ? new JsonArray() : new JsonArray(new JsonObject { ["id"] = "deskferry", ["migration_tag"] = MigrationTag }));
            case "GET accounts/acc1/workers/subdomain":
                return Subdomain is null ? No(HttpStatusCode.NotFound, 10007, "You do not have a workers.dev subdomain") : Ok(new JsonObject { ["subdomain"] = Subdomain });
            case "PUT accounts/acc1/workers/subdomain":
                var name = (string)JsonNode.Parse(body)!["subdomain"]!;
                if (!TakenNames.Add(name) || NamesToRefuse-- > 0)
                    return No(HttpStatusCode.Conflict, 10032, "Subdomain is unavailable");
                Subdomain = name;
                return Ok(new JsonObject { ["subdomain"] = name });
            case "PUT accounts/acc1/workers/scripts/deskferry":
                UploadType = request.Content!.Headers.ContentType!.ToString();
                var parts = body.Split("--" + UploadType.Split("boundary=")[1]);
                Metadata = JsonNode.Parse(parts[1][parts[1].IndexOf('{')..]);
                Script = parts[2][(parts[2].IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..];
                Assert.Contains("name=\"metadata\"", parts[1]);
                Assert.Contains("name=\"index.js\"; filename=\"index.js\"", parts[2]);
                Assert.Contains("application/javascript+module", parts[2]);
                return Ok(new JsonObject { ["id"] = "deskferry" });
            case "POST accounts/acc1/workers/scripts/deskferry/subdomain":
                IsPublic = (bool)JsonNode.Parse(body)!["enabled"]!;
                return Ok(new JsonObject { ["enabled"] = IsPublic });
            default:
                return No(HttpStatusCode.NotFound, 7003, $"Could not route to {path}");
        }
    }

    private string? ServerKey => (string?)Metadata?["bindings"]!.AsArray().Single(b => (string)b!["name"]! == "SERVER_KEY")!["text"];

    private HttpResponseMessage AnswerAsServer(HttpRequestMessage request)
    {
        Assert.DoesNotContain(Token, request.ToString()); // it is for Cloudflare only
        Requests.Add($"{request.Method} {request.RequestUri}");
        if (!Answers || !IsPublic || !request.RequestUri!.Host.StartsWith($"deskferry.{Subdomain}.workers."))
            throw new HttpRequestException("No such host is known.");
        var proof = (ServerAddress.TryParse(request.RequestUri.ToString(), out var address) ? address with { Key = ServerKey } : null)?.KeyProof;
        return request.Headers.Authorization?.ToString() == $"Bearer {proof}"
            ? Text(HttpStatusCode.OK, $"DeskFerry server, protocol {ProductInfo.ProtocolVersion}\nReady.\n")
            : Text(HttpStatusCode.Unauthorized, "Wrong server password");
    }

    private static HttpResponseMessage Ok(JsonNode result) =>
        Text(HttpStatusCode.OK, new JsonObject { ["success"] = true, ["errors"] = new JsonArray(), ["messages"] = new JsonArray(), ["result"] = result }.ToJsonString());

    public static string Error(int code, string message) =>
        new JsonObject { ["success"] = false, ["errors"] = new JsonArray(new JsonObject { ["code"] = code, ["message"] = message }), ["result"] = null }.ToJsonString();

    private static HttpResponseMessage No(HttpStatusCode status, int code, string message) => Text(status, Error(code, message));

    private static HttpResponseMessage Text(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, Encoding.UTF8) };
}
