using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DeskFerry.Core.Client;

public enum CloudProblem
{
    Other,

    /// <summary>Cloudflare does not accept the token, or it is not allowed to do enough.</summary>
    Token,
    SeveralAccounts,

    /// <summary>The account has a server whose password this PC does not know.</summary>
    ServerExists,
}

public sealed class CloudSetupException(CloudProblem problem, string message) : Exception(message)
{
    public CloudProblem Problem => problem;

    /// <summary>The number that Cloudflare gave the error, or 0.</summary>
    internal int Code { get; init; }
    internal bool IsConflict { get; init; }
}

/// <param name="Answers">False if it could not be reached yet. A new address can take some minutes.</param>
public sealed record CloudServer(ServerAddress Address, bool Answers);

/// <summary>
/// Puts the internet server (the folder "cloud") into the user's own account at Cloudflare. He makes a token for that
/// on their site, see <see cref="ProductInfo.ServerSetupPage"/>. It is used for this only and never saved.
/// </summary>
public sealed partial class CloudSetup(HttpClient http, TimeSpan? pause = null, string domain = "workers.dev")
{
    private const string Api = "https://api.cloudflare.com/client/v4/";
    private const string LettersAndDigits = "abcdefghijkmnpqrstuvwxyz23456789"; // without those that look alike
    private const int NoSubdomain = 10007;

    private readonly TimeSpan _pause = pause ?? TimeSpan.FromSeconds(5);

    /// <summary>The token in what the user pasted. Cloudflare also shows it inside of an example command.</summary>
    public static string? FindToken(string text) => TokenPattern().Match(text) is { Success: true } match ? match.Value : null;

    /// <param name="known">The server that this PC uses. If it is the one of this account, it keeps its password.</param>
    /// <param name="newPassword">Locks out everybody who has the old one.</param>
    /// <param name="say">Gets a short text about what happens now.</param>
    public async Task<CloudServer> RunAsync(string token, ServerAddress? known, bool newPassword, Action<string> say, CancellationToken cancel = default)
    {
        using var config = Resource("wrangler.jsonc", text => JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }));
        var name = config.RootElement.GetProperty("name").GetString()!;

        say("Looking at your account…");
        var workers = $"accounts/{await FindAccountAsync(token, cancel)}/workers/";
        var old = (await CallAsync(token, HttpMethod.Get, workers + "scripts", null, cancel)).EnumerateArray().FirstOrDefault(s => Text(s, "id") == name);
        var exists = old.ValueKind == JsonValueKind.Object;

        var (subdomain, isNew) = await FindSubdomainAsync(token, workers, cancel);
        if (!ServerAddress.TryParse($"https://{name}.{subdomain}.{domain}/", out var address))
            throw new CloudSetupException(CloudProblem.Other, $"Cloudflare gave the strange name \"{subdomain}\".");

        var key = known?.Web == address.Web && ServerAddress.KeyProblem(known?.Key ?? "") is null ? known!.Key : null;
        if (exists && key is null && !newPassword)
            throw new CloudSetupException(CloudProblem.ServerExists, "This account has a DeskFerry server already.");
        if (key is null || newPassword)
            key = RandomNumberGenerator.GetString(LettersAndDigits, 24);
        address = address with { Key = key };

        say("Putting the server into your account…");
        using (var content = Upload(config.RootElement, key, exists ? Text(old, "migration_tag") : null))
            await CallAsync(token, HttpMethod.Put, $"{workers}scripts/{name}", content, cancel);
        await CallAsync(token, HttpMethod.Post, $"{workers}scripts/{name}/subdomain", Json(new JsonObject { ["enabled"] = true, ["previews_enabled"] = false }), cancel);

        say("Waiting for the server to answer. This can take a few minutes…");
        if (isNew)
            await Task.Delay(_pause * 3, cancel); // asked too early, Windows remembers for a while that the name is unknown
        return new CloudServer(address, await AnswersAsync(address, cancel));
    }

    private async Task<string> FindAccountAsync(string token, CancellationToken cancel)
    {
        JsonElement accounts;
        try
        {
            accounts = await CallAsync(token, HttpMethod.Get, "accounts", null, cancel);
        }
        catch (CloudSetupException e) when (e.Problem == CloudProblem.Token)
        {
            throw new CloudSetupException(CloudProblem.Token, "Cloudflare does not accept this token. Copy it again, or make a new one.");
        }

        return accounts.GetArrayLength() switch
        {
            0 => throw new CloudSetupException(CloudProblem.Token, "This token does not lead to an account. Make a new one on the page that the button opens."),
            1 => Text(accounts[0], "id")!,
            _ => throw new CloudSetupException(CloudProblem.SeveralAccounts, "This token is for several accounts. Make a new one and choose only one account in it."),
        };
    }

    /// <summary>The name of the account in the addresses of its servers. Everybody who uses the server can see it.</summary>
    private async Task<(string Name, bool IsNew)> FindSubdomainAsync(string token, string workers, CancellationToken cancel)
    {
        try
        {
            if (Text(await CallAsync(token, HttpMethod.Get, workers + "subdomain", null, cancel), "subdomain") is { Length: > 0 } used)
                return (used, false);
        }
        catch (CloudSetupException e) when (e.Code == NoSubdomain)
        {
        }

        for (var attempt = 1; ; attempt++)
        {
            var name = "ferry-" + RandomNumberGenerator.GetString(LettersAndDigits, 8);
            try
            {
                await CallAsync(token, HttpMethod.Put, workers + "subdomain", Json(new JsonObject { ["subdomain"] = name }), cancel);
                return (name, true);
            }
            catch (CloudSetupException e) when (e.IsConflict && attempt < 5)
            {
                // Somebody else has this name.
            }
        }
    }

    /// <summary>The same as "wrangler deploy", the tool of Cloudflare, sends for the folder "cloud".</summary>
    private static MultipartFormDataContent Upload(JsonElement config, string key, string? migrationTag)
    {
        var bindings = new JsonArray();
        foreach (var value in config.GetProperty("vars").EnumerateObject())
            bindings.Add(new JsonObject { ["name"] = value.Name, ["type"] = "plain_text", ["text"] = value.Value.GetString() });
        bindings.Add(new JsonObject { ["name"] = "SERVER_KEY", ["type"] = "secret_text", ["text"] = key });
        foreach (var o in config.GetProperty("durable_objects").GetProperty("bindings").EnumerateArray())
            bindings.Add(new JsonObject { ["name"] = Text(o, "name"), ["type"] = "durable_object_namespace", ["class_name"] = Text(o, "class_name") });

        var metadata = new JsonObject
        {
            ["main_module"] = "index.js",
            ["compatibility_date"] = Text(config, "compatibility_date"),
            ["bindings"] = bindings,
            ["observability"] = JsonNode.Parse(config.GetProperty("observability").GetRawText()),
        };

        // Only the steps that this account does not have yet.
        var all = config.GetProperty("migrations").EnumerateArray().ToList();
        var steps = all.Skip(all.FindIndex(m => Text(m, "tag") == migrationTag) + 1).ToList();
        if (steps.Count > 0)
        {
            var migrations = new JsonObject { ["new_tag"] = Text(steps[^1], "tag") };
            if (migrationTag is not null)
                migrations["old_tag"] = migrationTag;
            migrations["steps"] = new JsonArray([.. steps.Select(step =>
            {
                var copy = JsonNode.Parse(step.GetRawText())!.AsObject();
                copy.Remove("tag");
                return (JsonNode)copy;
            })]);
            metadata["migrations"] = migrations;
        }

        // Names in quotes and a boundary without them, like browsers do it.
        var boundary = "----DeskFerry" + Guid.NewGuid().ToString("N");
        var form = new MultipartFormDataContent(boundary);
        form.Headers.ContentType = MediaTypeHeaderValue.Parse($"multipart/form-data; boundary={boundary}");
        form.Add(new StringContent(metadata.ToJsonString()) { Headers = { ContentType = null } }, "\"metadata\"");
        var script = new ByteArrayContent(Encoding.UTF8.GetBytes(Resource("server.js", text => text)));
        script.Headers.ContentType = new MediaTypeHeaderValue("application/javascript+module");
        script.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = "\"index.js\"", FileName = "\"index.js\"" };
        form.Add(script);
        return form;
    }

    /// <summary>True when the server is there and knows its (new) password.</summary>
    private async Task<bool> AnswersAsync(ServerAddress address, CancellationToken cancel)
    {
        var page = new UriBuilder(address.Web!) { Scheme = "https", Port = -1 }.Uri;
        for (var attempt = 0; attempt < 30; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, page);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", address.KeyProof);
                using var response = await http.SendAsync(request, cancel);
                if (response.IsSuccessStatusCode && (await response.Content.ReadAsStringAsync(cancel)).Contains($"protocol {ProductInfo.ProtocolVersion}\nReady."))
                    return true;
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !cancel.IsCancellationRequested)
            {
                // Not there yet.
            }

            await Task.Delay(_pause, cancel);
        }

        return false;
    }

    private async Task<JsonElement> CallAsync(string token, HttpMethod method, string path, HttpContent? content, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(method, Api + path) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using var response = await http.SendAsync(request, cancel);
            if ((int)response.StatusCode >= 500)
                throw new CloudSetupException(CloudProblem.Other, $"Cloudflare has a problem (error {(int)response.StatusCode}). Try again in a minute.");
            using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
            if (response.IsSuccessStatusCode && answer.RootElement.TryGetProperty("result", out var result))
                return result.Clone();

            var error = answer.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0 ? errors[0] : default;
            var code = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("code", out var number) && number.TryGetInt32(out var n) ? n : 0;
            throw Refusal(response.StatusCode, code, error.ValueKind == JsonValueKind.Object ? Text(error, "message") : null);
        }
        catch (JsonException)
        {
            throw new CloudSetupException(CloudProblem.Other, "Cloudflare did not answer as expected. Try again in a minute.");
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !cancel.IsCancellationRequested)
        {
            throw new CloudSetupException(CloudProblem.Other, "Could not reach Cloudflare. Check the internet connection and try again.");
        }
    }

    private static string? Text(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static StringContent Json(JsonObject json) => new(json.ToJsonString(), Encoding.UTF8, "application/json");

    private static T Resource<T>(string name, Func<string, T> read)
    {
        using var reader = new StreamReader(typeof(CloudSetup).Assembly.GetManifestResourceStream(name)!);
        return read(reader.ReadToEnd());
    }

    private static CloudSetupException Refusal(HttpStatusCode status, int code, string? message)
    {
        var isToken = code is 6003 or 9109 or 10000 || status == HttpStatusCode.Unauthorized;
        return new CloudSetupException(isToken ? CloudProblem.Token : CloudProblem.Other,
            isToken ? "This token is not allowed to set up a server. Make a new one on the page that the button opens."
                : $"Cloudflare says: {message ?? $"error {(int)status}"}")
        {
            Code = code, IsConflict = status == HttpStatusCode.Conflict,
        };
    }

    [GeneratedRegex("(?<![A-Za-z0-9_-])[A-Za-z0-9_-]{40,}(?![A-Za-z0-9_-])")]
    private static partial Regex TokenPattern();
}
