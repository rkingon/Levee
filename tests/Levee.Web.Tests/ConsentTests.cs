using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Levee.Client;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using WebSample.Contracts;

namespace Levee.Web.Tests;

/// <summary>
/// A user's consent, the web's side: begun by a form's POST, the browser bound to the attempt by a cookie sent only to the
/// callback's path, and the callback refused before anything is sent unless it's this browser's, then back to a local address.
/// </summary>
public sealed partial class ConsentTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Callback = "/things/callback";

    private readonly List<(string Operation, string Body)> _sent = [];
    private Func<string, HttpResponseMessage> _finish = _ => FakePlatform.Json("{}");
    private WebApplication? _web;
    private string _pathBase = "";

    public async ValueTask DisposeAsync()
    {
        if (_web is not null)
        {
            await _web.DisposeAsync();
        }
    }

    private async Task<HttpClient> WebAsync(string? pathBase = null)
    {
        _pathBase = pathBase ?? "";
        var platform = new FakePlatform(request =>
        {
            var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            var operation = request.RequestUri!.AbsolutePath.Split('/')[^1];
            lock (_sent)
            {
                _sent.Add((operation, body));
            }
            return operation == "things.connect"
                ? FakePlatform.Json(JsonSerializer.Serialize(new OAuthConsentRequest(new Uri("https://auth.vendor.test/authorize?response_type=code&state=s-1"), "s-1",
                    new Uri($"https://web.test{_pathBase}{Callback}"), "acme", DateTimeOffset.UtcNow.AddMinutes(10)), LeveeJson.Options))
                : _finish(body);
        });
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = "Levee.Web.Tests.Consent" });
        builder.WebHost.UseTestServer();
        builder.Services.AddAntiforgery();
        builder.Services.AddLeveeClient(LeveeCatalog.Catalog, http => http.BaseAddress = new Uri("http://platform")).ConfigurePrimaryHttpMessageHandler(() => platform);
        _web = builder.Build();
        if (pathBase is not null)
        {
            _web.UsePathBase(pathBase);
            _web.UseRouting();
        }
        _web.MapGet("/form", (HttpContext http, IAntiforgery antiforgery) => Results.Text(antiforgery.GetAndStoreTokens(http).RequestToken!));
        _web.MapPost("/{tenant}/things/connect", (string tenant, string? returnUrl) => LeveeConsent.Begin(new ConnectThing(tenant), returnUrl));
        _web.MapGet("/{tenant}/things/connect", (string tenant) => LeveeConsent.Begin(new ConnectThing(tenant)));
        _web.MapLeveeConsent(Callback, callback => new ConsentThing(callback));
        _web.MapLeveeConsent("/others/callback", callback => new ConsentThing(callback));
        await _web.StartAsync(Ct);
        return _web.GetTestClient();
    }

    /// <summary>The form's POST, its antiforgery token and cookie as the browser sends them: the response, and the consent cookie it set.</summary>
    private async Task<(HttpResponseMessage Begun, string? Cookie)> BeginAsync(HttpClient web, string? returnUrl = "/acme/things", bool token = true)
    {
        using var form = await web.GetAsync($"{_pathBase}/form", Ct);
        var antiforgery = form.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        var fields = new Dictionary<string, string>();
        if (token)
        {
            fields["__RequestVerificationToken"] = await form.Content.ReadAsStringAsync(Ct);
        }
        if (returnUrl is not null)
        {
            fields["returnUrl"] = returnUrl;
        }
        var query = returnUrl is null ? "" : $"?returnUrl={Uri.EscapeDataString(returnUrl)}";
        var request = new HttpRequestMessage(HttpMethod.Post, $"{_pathBase}/acme/things/connect{query}") { Content = new FormUrlEncodedContent(fields) };
        request.Headers.Add("Cookie", antiforgery);
        var begun = await web.SendAsync(request, Ct);
        var cookie = begun.Headers.TryGetValues("Set-Cookie", out var set) ? set.FirstOrDefault(c => c.StartsWith(".Levee.Consent=", StringComparison.Ordinal)) : null;
        return (begun, cookie);
    }

    private Task<HttpResponseMessage> CallbackAsync(HttpClient web, string? cookie, string query, string path = Callback)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"{_pathBase}{path}?{query}");
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie.Split(';')[0]);
        }
        return web.SendAsync(request, Ct);
    }

    private List<string> Sent()
    {
        lock (_sent)
        {
            return [.. _sent.Select(s => s.Operation)];
        }
    }

    [Fact]
    public async Task A_begun_consent_sends_the_browser_to_the_vendor_bound_by_a_cookie_only_its_callback_is_sent()
    {
        var web = await WebAsync();

        var (begun, cookie) = await BeginAsync(web);

        Assert.Equal(HttpStatusCode.Redirect, begun.StatusCode);
        Assert.Equal("https://auth.vendor.test/authorize?response_type=code&state=s-1", begun.Headers.Location!.AbsoluteUri);
        Assert.NotNull(cookie);
        Assert.Contains($"path={Callback}", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("s-1", cookie, StringComparison.Ordinal);
        Assert.Equal(["things.connect"], Sent());
    }

    [Fact]
    public async Task A_begin_by_a_get_or_without_the_forms_token_sends_nothing()
    {
        var web = await WebAsync();

        using var got = await web.GetAsync("/acme/things/connect", Ct);
        var (unforged, cookie) = await BeginAsync(web, token: false);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, got.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unforged.StatusCode);
        Assert.Null(cookie);
        Assert.Empty(Sent());
    }

    [Fact]
    public async Task The_callback_this_browser_began_is_finished_once_and_the_browser_sent_back()
    {
        var web = await WebAsync();
        var (_, cookie) = await BeginAsync(web);

        using var finished = await CallbackAsync(web, cookie, "code=c-1&state=s-1");

        Assert.Equal(HttpStatusCode.Redirect, finished.StatusCode);
        Assert.Equal("/acme/things", finished.Headers.Location!.OriginalString);
        Assert.Contains(finished.Headers.GetValues("Set-Cookie"), c => c.StartsWith(".Levee.Consent=;", StringComparison.Ordinal));
        Assert.Equal(["things.connect", "things.consent"], Sent());
        var callback = JsonDocument.Parse(_sent[^1].Body).RootElement.GetProperty("callback");
        Assert.Equal(("acme", "s-1", "c-1"), (callback.GetProperty("scope").GetString(), callback.GetProperty("state").GetString(), callback.GetProperty("code").GetString()));
    }

    [Theory]
    [InlineData("code=c-1&state=s-2")]
    [InlineData("code=c-1")]
    [InlineData("code=c-1&code=c-2&state=s-1")]
    [InlineData("code=c-1&error=access_denied&state=s-1")]
    [InlineData("state=s-1")]
    public async Task A_callback_this_browser_didnt_begin_or_malformed_sends_nothing_and_keeps_the_cookie(string query)
    {
        var web = await WebAsync();
        var (_, cookie) = await BeginAsync(web);

        using var refused = await CallbackAsync(web, cookie, query);
        using var noCookie = await CallbackAsync(web, null, "code=c-1&state=s-1");

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (refused.StatusCode, noCookie.StatusCode));
        Assert.False(refused.Headers.Contains("Set-Cookie"));
        Assert.Equal(["things.connect"], Sent());
    }

    [Fact]
    public async Task A_callback_on_another_providers_path_is_refused()
    {
        var web = await WebAsync();
        var (_, cookie) = await BeginAsync(web);

        using var elsewhere = await CallbackAsync(web, cookie, "code=c-1&state=s-1", "/others/callback");

        Assert.Equal(HttpStatusCode.BadRequest, elsewhere.StatusCode);
        Assert.Equal(["things.connect"], Sent());
    }

    [Fact]
    public async Task A_vendors_refusal_sends_the_browser_back_with_nothing_sent()
    {
        var web = await WebAsync();
        var (_, cookie) = await BeginAsync(web);

        using var declined = await CallbackAsync(web, cookie, "error=access_denied&state=s-1");

        Assert.Equal(HttpStatusCode.Redirect, declined.StatusCode);
        Assert.Equal("/acme/things", declined.Headers.Location!.OriginalString);
        Assert.Equal(["things.connect"], Sent());
    }

    [Theory]
    [InlineData("//evil.test/")]
    [InlineData("/\\evil.test/")]
    [InlineData("/\tevil.test/")]
    [InlineData("https://evil.test/")]
    [InlineData("~/things")]
    public async Task A_return_address_the_browser_reads_as_anothers_goes_home(string returnUrl)
    {
        var web = await WebAsync();
        var (_, cookie) = await BeginAsync(web, returnUrl);

        using var finished = await CallbackAsync(web, cookie, "code=c-1&state=s-1");

        Assert.Equal(HttpStatusCode.Redirect, finished.StatusCode);
        Assert.Equal("/", finished.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_finish_the_key_ring_held_up_keeps_the_cookie_for_the_same_link_and_any_other_refusal_ends_it()
    {
        var web = await WebAsync();
        var (_, cookie) = await BeginAsync(web);
        _finish = _ => FakePlatform.Refused(Error.Unavailable(LeveeErrors.ProviderCredentialUnavailable, "The ring didn't answer."));

        using var held = await CallbackAsync(web, cookie, "code=c-1&state=s-1");
        _finish = _ => FakePlatform.Refused(Error.NotFound(LeveeErrors.ProviderConsentUnknown, "No such attempt."));
        using var unknown = await CallbackAsync(web, cookie, "code=c-1&state=s-1");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, held.StatusCode);
        Assert.False(held.Headers.Contains("Set-Cookie"));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Contains(unknown.Headers.GetValues("Set-Cookie"), c => c.StartsWith(".Levee.Consent=;", StringComparison.Ordinal));
        Assert.Matches(new Regex("Begin again"), await unknown.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_web_mounted_below_the_root_binds_its_callbacks_whole_path()
    {
        var web = await WebAsync("/app");
        var (_, cookie) = await BeginAsync(web);

        using var finished = await CallbackAsync(web, cookie, "code=c-1&state=s-1");

        Assert.Contains($"path=/app{Callback}", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.Redirect, finished.StatusCode);
        Assert.Equal(["things.connect", "things.consent"], Sent());
    }
}
