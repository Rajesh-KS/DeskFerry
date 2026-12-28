using System.Net;
using DeskFerry.Core.Client;
using Xunit;

namespace DeskFerry.Core.Tests;

public class CloudSetupTests
{
    private static Task<CloudServer> Run(FakeCloudflare cloudflare, ServerAddress? known = null, bool newPassword = false, string token = FakeCloudflare.Token) =>
        cloudflare.Setup().RunAsync(token, known, newPassword, _ => { });

    private static async Task<CloudSetupException> Fails(FakeCloudflare cloudflare, string token = FakeCloudflare.Token) =>
        await Assert.ThrowsAsync<CloudSetupException>(() => Run(cloudflare, token: token));

    /// <summary>What wrangler 4.177, the tool of Cloudflare, sends for the folder "cloud" and a new account.</summary>
    [Fact]
    public async Task A_new_account_gets_the_same_server_as_with_the_tool_of_Cloudflare()
    {
        var cloudflare = new FakeCloudflare();
        var server = await Run(cloudflare);

        Assert.True(server.Answers);
        Assert.Matches("^ferry-[a-z0-9]{8}$", cloudflare.Subdomain!);
        Assert.Equal($"deskferry.{cloudflare.Subdomain}.workers.dev", server.Address.Host);
        Assert.True(cloudflare.IsPublic);
        Assert.Null(ServerAddress.KeyProblem(server.Address.Key!));

        var sent = cloudflare.Metadata!.ToJsonString();
        Assert.Equal(
            """{"main_module":"index.js","compatibility_date":"2026-10-01","bindings":[{"name":"NEW_IDS_PER_HOUR","type":"plain_text","text":"10"},{"name":"CONNECTIONS_PER_ADDRESS","type":"plain_text","text":"20"},{"name":"NEW_IDS_PER_DAY","type":"plain_text","text":"5000"},{"name":"SERVER_KEY","type":"secret_text","text":"KEY"},{"name":"FERRY","type":"durable_object_namespace","class_name":"Ferry"}],"observability":{"enabled":false},"migrations":{"new_tag":"v1","steps":[{"new_sqlite_classes":["Ferry"]}]}}""",
            sent.Replace(server.Address.Key!, "KEY"));
        Assert.Contains("class extends DurableObject", cloudflare.Script);
        Assert.DoesNotContain("\"", cloudflare.UploadType);
        Assert.NotEqual(server.Address.Key, (await Run(new FakeCloudflare())).Address.Key);
    }

    [Fact]
    public async Task An_account_with_an_address_keeps_it()
    {
        var cloudflare = new FakeCloudflare { Subdomain = "example" };
        Assert.Equal("deskferry.example.workers.dev", (await Run(cloudflare)).Address.Host);
        Assert.DoesNotContain("PUT accounts/acc1/workers/subdomain", cloudflare.Requests);
    }

    [Fact]
    public async Task A_taken_name_is_replaced_by_another_one()
    {
        var cloudflare = new FakeCloudflare { NamesToRefuse = 2 };
        await Run(cloudflare);
        Assert.Equal(3, cloudflare.TakenNames.Count);
    }

    /// <summary>A new password locks out everybody with the old code, so it must not come by surprise.</summary>
    [Fact]
    public async Task A_server_that_is_there_already_changes_its_password_only_on_request()
    {
        var cloudflare = new FakeCloudflare { Subdomain = "example", MigrationTag = "v1" };
        Assert.Equal(CloudProblem.ServerExists, (await Fails(cloudflare)).Problem);
        Assert.Null(cloudflare.Metadata);

        Assert.True(ServerAddress.TryParse("https://deskferry.example.workers.dev/#my-server-password", out var known));
        Assert.Equal("my-server-password", (await Run(cloudflare, known)).Address.Key);
        Assert.Null(cloudflare.Metadata!["migrations"]); // it has them
        Assert.NotEqual("my-server-password", (await Run(cloudflare, known, newPassword: true)).Address.Key);
        Assert.NotEqual("my-server-password", (await Run(cloudflare, null, newPassword: true)).Address.Key);

        Assert.True(ServerAddress.TryParse("https://ferry.example.workers.dev/#my-server-password", out var other));
        await Assert.ThrowsAsync<CloudSetupException>(() => Run(cloudflare, other));
    }

    [Fact]
    public async Task Problems_say_what_to_do()
    {
        Assert.Equal(CloudProblem.Token, (await Fails(new FakeCloudflare(), "cfut_wrong")).Problem);
        Assert.Equal(CloudProblem.Token, (await Fails(new FakeCloudflare { Accounts = [] })).Problem);
        Assert.Equal(CloudProblem.SeveralAccounts, (await Fails(new FakeCloudflare { Accounts = ["acc1", "acc2"] })).Problem);

        const string upload = "accounts/acc1/workers/scripts/deskferry";
        var unverified = await Fails(new FakeCloudflare { Failure = (upload, HttpStatusCode.Forbidden, FakeCloudflare.Error(10034, "Verify your email address")) });
        Assert.Equal(CloudProblem.Other, unverified.Problem);
        Assert.Contains("Verify your email address", unverified.Message);

        var noPermission = await Fails(new FakeCloudflare { Failure = ("accounts/acc1/workers/scripts", HttpStatusCode.Forbidden, FakeCloudflare.Error(10000, "Authentication error")) });
        Assert.Equal(CloudProblem.Token, noPermission.Problem);

        var page = await Fails(new FakeCloudflare { Failure = ("accounts", HttpStatusCode.BadGateway, "<html>") });
        Assert.Equal(CloudProblem.Other, page.Problem);
        Assert.Contains("502", page.Message);
    }

    [Fact]
    public async Task A_new_server_that_does_not_answer_yet_is_not_lost()
    {
        var server = await Run(new FakeCloudflare { Answers = false });
        Assert.False(server.Answers);
        Assert.NotNull(server.Address.Key);
    }

    [Theory]
    [InlineData(" " + FakeCloudflare.Token + "\r\n", FakeCloudflare.Token)]
    [InlineData("curl \"https://api.cloudflare.com/client/v4/user/tokens/verify\" -H \"Authorization: Bearer " + FakeCloudflare.Token + "\"", FakeCloudflare.Token)]
    [InlineData("", null)]
    [InlineData("https://deskferry.example.workers.dev/#my-server-password", null)]
    public void The_token_is_found_in_what_people_paste(string text, string? token) => Assert.Equal(token, CloudSetup.FindToken(text));
}
