using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Levee.AspNetCore;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Time.Testing;

namespace Levee.Tests;

/// <summary>
/// <c>dotnet levee dev inbound</c>'s Host side: the replay's mark, made and checked with the run's token, and the schemes a
/// replay is signed with, each one its vendor's verifier accepts.
/// </summary>
public sealed class DevReplayTests
{
    private const string Token = "run-token";
    private static readonly byte[] Body = Encoding.UTF8.GetBytes("""{"type":"message.received","id":"evt_1"}""");
    private static readonly byte[] Key = Encoding.UTF8.GetBytes("whsec-dev-key");
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

    private static InboundEnvelope Envelope() => new(Body, "POST", new Uri("http://127.0.0.1:5100/webhooks/acme/c1"), _ => null);

    private static InboundEnvelope Signed(string scheme) =>
        DevWebhookSigners.With(Envelope(), DevWebhookSigners.All.Single(s => s.Name == scheme).Sign(Envelope(), Key, Now));

    [Fact]
    public void A_standard_webhooks_replay_is_one_its_verifier_accepts()
    {
        Assert.True(InboundSignatures.StandardWebhooks(Signed("Standard Webhooks"), new InboundMaterial(Key), Now));
        Assert.False(InboundSignatures.StandardWebhooks(Signed("Standard Webhooks"), new InboundMaterial(Encoding.UTF8.GetBytes("another")), Now));
    }

    [Fact]
    public void Each_scheme_signs_as_its_vendor_documents()
    {
        static string Hex(params byte[][] parts) => Convert.ToHexStringLower(HMACSHA256.HashData(Key, parts.SelectMany(p => p).ToArray()));
        var seconds = Now.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal($"t={seconds},v1={Hex(Encoding.UTF8.GetBytes($"{seconds}."), Body)}", Signed("Stripe").Header("Stripe-Signature"));
        Assert.Equal($"sha256={Hex(Body)}", Signed("GitHub").Header("X-Hub-Signature-256"));
        Assert.Equal($"v0={Hex(Encoding.UTF8.GetBytes($"v0:{seconds}:"), Body)}", Signed("Slack").Header("X-Slack-Signature"));
        Assert.Equal(seconds, Signed("Slack").Header("X-Slack-Request-Timestamp"));
        Assert.Equal(Convert.ToBase64String(HMACSHA256.HashData(Key, Body)), Signed("Shopify").Header("X-Shopify-Hmac-Sha256"));
    }

    [Fact]
    public void A_mark_holds_its_Host_path_body_mode_and_fixture_headers()
    {
        string[] fixture = ["Stripe-Signature", "t=1,v1=ab"];
        var mark = DevReplay.Mark(Token, Now, "n1", "127.0.0.1:5100", "/webhooks/acme/c1", fixture: true, Body, [KeyValuePair.Create(fixture[0], fixture[1])]);
        var parsed = DevReplay.Parse(mark)!.Value;
        string Mac(string token = Token, string authority = "127.0.0.1:5100", string path = "/webhooks/acme/c1", string mode = "fixture", byte[]? body = null, string value = "t=1,v1=ab") =>
            DevReplay.Mac(token, parsed.Seconds, parsed.Nonce, authority, path, mode, body ?? Body, [KeyValuePair.Create("stripe-signature", value)]);

        Assert.Equal(("n1", true), (parsed.Nonce, parsed.Fixture));
        Assert.Equal(parsed.Mac, Mac());
        Assert.NotEqual(parsed.Mac, Mac(token: "another"));
        Assert.NotEqual(parsed.Mac, Mac(authority: "127.0.0.1:5101"));
        Assert.NotEqual(parsed.Mac, Mac(path: "/webhooks/acme/c2"));
        Assert.NotEqual(parsed.Mac, Mac(mode: "signed"));
        Assert.NotEqual(parsed.Mac, Mac(body: Encoding.UTF8.GetBytes("{}")));
        Assert.NotEqual(parsed.Mac, Mac(value: "t=1,v1=cd"));
        Assert.Null(DevReplay.Parse("v2.1.n.signed.mac"));
        Assert.Null(DevReplay.Parse("Bearer run-token"));
    }

    [Fact]
    public async Task A_request_without_a_mark_passes_as_a_vendors()
    {
        var context = Request("/webhooks/acme/c1", webhook: true);
        var passed = false;

        await DevWebhookReplay.HandleAsync(context, _ => { passed = true; return Task.CompletedTask; }, Token, new FakeTimeProvider(Now));

        Assert.True(passed);
        Assert.False(context.Items.ContainsKey(typeof(DevReplayed)));
    }

    [Theory]
    [InlineData("another-token", "127.0.0.1:5100")]
    [InlineData(Token, "127.0.0.1:5101")]
    public async Task A_mark_not_the_runs_for_this_Host_is_refused_and_nothing_runs(string token, string authority)
    {
        var context = Request("/webhooks/acme/c1", webhook: true, mark: DevReplay.Mark(token, Now, DevReplay.Nonce(), authority, "/webhooks/acme/c1", false, Body, []));
        var passed = false;

        await DevWebhookReplay.HandleAsync(context, _ => { passed = true; return Task.CompletedTask; }, Token, new FakeTimeProvider(Now));

        Assert.False(passed);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
    }

    [Fact]
    public async Task A_stale_or_reused_mark_is_refused()
    {
        var stale = Request("/webhooks/acme/c1", webhook: true, mark: DevReplay.Mark(Token, Now.AddMinutes(-5), DevReplay.Nonce(), "127.0.0.1:5100", "/webhooks/acme/c1", false, Body, []));
        var nonce = DevReplay.Nonce();
        var mark = DevReplay.Mark(Token, Now, nonce, "127.0.0.1:5100", "/webhooks/acme/c1", false, Body, []);
        var first = Request("/webhooks/acme/c1", webhook: true, mark: mark);
        var again = Request("/webhooks/acme/c1", webhook: true, mark: mark);

        await DevWebhookReplay.HandleAsync(stale, _ => Task.CompletedTask, Token, new FakeTimeProvider(Now));
        await DevWebhookReplay.HandleAsync(first, _ => Task.CompletedTask, Token, new FakeTimeProvider(Now));
        await DevWebhookReplay.HandleAsync(again, _ => Task.CompletedTask, Token, new FakeTimeProvider(Now));

        Assert.Equal(StatusCodes.Status401Unauthorized, stale.Response.StatusCode);
        Assert.IsType<DevReplayed>(first.Items[typeof(DevReplayed)]);
        Assert.Equal(StatusCodes.Status401Unauthorized, again.Response.StatusCode);
    }

    [Fact]
    public async Task A_replay_routed_to_an_endpoint_that_isnt_a_webhooks_never_runs_it()
    {
        var context = Request("/ops/charge", webhook: false, mark: DevReplay.Mark(Token, Now, DevReplay.Nonce(), "127.0.0.1:5100", "/ops/charge", false, Body, []));
        var ran = false;

        await DevWebhookReplay.HandleAsync(context, _ => { ran = true; return Task.CompletedTask; }, Token, new FakeTimeProvider(Now));

        Assert.False(ran);
        Assert.Equal(StatusCodes.Status404NotFound, context.Response.StatusCode);
    }

    [Fact]
    public async Task A_hello_is_answered_with_what_only_the_runs_token_makes()
    {
        var context = Hello("/");

        await DevWebhookReplay.HandleAsync(context, _ => Task.CompletedTask, Token, new FakeTimeProvider(Now));

        context.Response.Body.Position = 0;
        var proof = JsonDocument.Parse(context.Response.Body).RootElement.GetProperty("proof").GetString();
        Assert.Equal(DevReplay.Hello(Token, "ch4llenge", "127.0.0.1:5100"), proof);
    }

    [Fact]
    public async Task A_hello_routed_to_the_operations_own_is_theirs_to_answer()
    {
        var context = Hello("/ops");
        context.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(new HttpMethodMetadata([DevReplay.HelloMethod])), "hello"));
        var ran = false;

        await DevWebhookReplay.HandleAsync(context, _ => { ran = true; return Task.CompletedTask; }, Token, new FakeTimeProvider(Now));

        Assert.True(ran);
        Assert.Equal(0, context.Response.Body.Length);
    }

    [Fact]
    public async Task A_request_of_the_apps_own_method_is_no_hello()
    {
        var context = Hello("/");
        context.Request.Method = "GET";
        var ran = false;

        await DevWebhookReplay.HandleAsync(context, _ => { ran = true; return Task.CompletedTask; }, Token, new FakeTimeProvider(Now));

        Assert.True(ran);
    }

    private static DefaultHttpContext Hello(string path)
    {
        var context = new DefaultHttpContext { Request = { Method = DevReplay.HelloMethod, Path = path, QueryString = new QueryString("?c=ch4llenge"), Host = new HostString("127.0.0.1:5100") } };
        context.Response.Body = new MemoryStream();
        return context;
    }

    private static DefaultHttpContext Request(string path, bool webhook, string? mark = null)
    {
        var context = new DefaultHttpContext
        {
            Request = { Method = "POST", Path = path, Host = new HostString("127.0.0.1:5100"), Body = new MemoryStream(Body), ContentLength = Body.Length },
        };
        context.Response.Body = new MemoryStream();
        if (mark is not null)
        {
            context.Request.Headers[DevReplay.Header] = mark;
        }
        context.SetEndpoint(new Endpoint(_ => Task.CompletedTask,
            webhook ? new EndpointMetadataCollection(new WebhookRoute(typeof(object), null)) : EndpointMetadataCollection.Empty, path));
        return context;
    }
}
