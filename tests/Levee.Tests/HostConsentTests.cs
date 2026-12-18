using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Levee.AspNetCore;
using Levee.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Levee.Tests;

/// <summary>
/// A Host part's consent as it's mapped, before anything is sent: its form's page minted for the session the begin acts for and
/// no other scheme's caller, Levee's plain page where the app names none, and what refuses to map.
/// </summary>
public sealed partial class HostConsentTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private WebApplication? _host;

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    /// <summary>
    /// The Host: the consent's session is <see cref="Session"/>'s, its form beneath a group whose policy names another scheme,
    /// <see cref="Other"/>, as an app's group or fallback policy may. Each scheme signs in whoever its header names.
    /// </summary>
    private async Task<HttpClient> HostAsync(bool components = true, Action<IEndpointRouteBuilder>? map = null, bool early = false)
    {
        // Development, so a scoped service read from the root provider is refused as an app's Development start refuses it.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Services.AddAntiforgery();
        if (components)
        {
            builder.Services.AddRazorComponents();
        }
        builder.Services.AddAuthentication(Other.Name)
            .AddScheme<AuthenticationSchemeOptions, Session>(Session.Name, null)
            .AddScheme<AuthenticationSchemeOptions, Other>(Other.Name, null);
        builder.Services.AddAuthorization();
        _host = builder.Build();
        _host.UseRouting();
        _host.UseAuthentication();
        _host.UseAuthorization();
        if (early)
        {
            // Middleware of the Host's minting each GET's antiforgery token before the consent's route runs.
            _host.Use(async (http, next) =>
            {
                if (HttpMethods.IsGet(http.Request.Method))
                {
                    http.RequestServices.GetRequiredService<Microsoft.AspNetCore.Antiforgery.IAntiforgery>().GetAndStoreTokens(http);
                }
                await next(http);
            });
        }
        var group = _host.MapGroup("");
        group.RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = Other.Name });
        (map ?? (g => g.MapLeveeConsent<AppConsentForm>("/{tenant}/drive", (string tenant) => (IOperation<OAuthConsentRequest>)null!, "/drive/callback",
            callback => null!, Session.Name, p => new Member(p.FindFirst("sub")!.Value, "acme"))))(group);
        await _host.StartAsync(Ct);
        return _host.GetTestClient();
    }

    private static HttpRequestMessage As(HttpMethod method, string path, string? session, string? other, string? cookie = null, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = content };
        if (session is not null)
        {
            request.Headers.Add(Session.Name, session);
        }
        if (other is not null)
        {
            request.Headers.Add(Other.Name, other);
        }
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }
        return request;
    }

    [GeneratedRegex("action=\"([^\"]*)\"><input type=\"hidden\" name=\"__RequestVerificationToken\" value=\"([^\"]*)\"")]
    private static partial Regex Form();

    [GeneratedRegex("url=([^\"]*)\"")]
    private static partial Regex Step();

    private static string? Cookie(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues("Set-Cookie", out var set) ? set.FirstOrDefault(c => c.Contains(name, StringComparison.Ordinal))?.Split(';')[0] : null;

    /// <summary>The form's page as <paramref name="session"/> and <paramref name="other"/> read it, its same-site step taken: its action, token and antiforgery cookie.</summary>
    private static async Task<(string Action, string Token, string Antiforgery, string Page)> FormAsync(HttpClient host, string? session, string? other)
    {
        using var step = await host.SendAsync(As(HttpMethod.Get, "/acme/drive", session, other), Ct);
        var again = WebUtility.HtmlDecode(Step().Match(await step.Content.ReadAsStringAsync(Ct)).Groups[1].Value);
        using var page = await host.SendAsync(As(HttpMethod.Get, again, session, other, Cookie(step, "ConsentStep")), Ct);
        var body = await page.Content.ReadAsStringAsync(Ct);
        var form = Form().Match(body);
        Assert.True(form.Success, body);
        return (WebUtility.HtmlDecode(form.Groups[1].Value), WebUtility.HtmlDecode(form.Groups[2].Value), Cookie(page, "Antiforgery")!, body);
    }

    private static Task<HttpResponseMessage> BeginAsync(HttpClient host, string action, string token, string antiforgery, string? session, string? other) =>
        host.SendAsync(As(HttpMethod.Post, action, session, other, antiforgery, new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token)])), Ct);

    [Fact]
    public async Task The_form_is_minted_for_the_consents_session_never_the_other_scheme_a_policy_merged_in()
    {
        var host = await HostAsync();

        // Signed in by the other scheme alone: the consent's session's own sign-in, nothing minted.
        using var otherOnly = await host.SendAsync(As(HttpMethod.Get, "/acme/drive", session: null, other: "bea"), Ct);
        // Both, naming two people: the token is the session's person's, so it begins for them and for no one else.
        var (action, token, antiforgery, page) = await FormAsync(host, session: "ada", other: "bea");
        using var asAda = await BeginAsync(host, action, token, antiforgery, session: "ada", other: "bea");
        using var asBea = await BeginAsync(host, action, token, antiforgery, session: "bea", other: "ada");

        Assert.Equal(HttpStatusCode.Redirect, otherOnly.StatusCode);
        Assert.Equal("/session-sign-in", otherOnly.Headers.Location!.OriginalString);
        Assert.Null(Cookie(otherOnly, "Antiforgery"));
        Assert.Contains("<p id=\"layout\">", page, StringComparison.Ordinal);
        Assert.Equal("/acme/drive", action);
        // Admitted, then the begin's operation is no request at all: refused there, after the token held.
        Assert.Equal(HttpStatusCode.InternalServerError, asAda.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, asBea.StatusCode);
        Assert.StartsWith("This form expired.", await asBea.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_begin_with_no_session_is_401_before_its_token_is_read()
    {
        var host = await HostAsync();
        var (action, token, antiforgery, _) = await FormAsync(host, session: "ada", other: "ada");

        using var signedOut = await BeginAsync(host, action, token, antiforgery, session: null, other: "ada");

        Assert.Equal(HttpStatusCode.Unauthorized, signedOut.StatusCode);
        Assert.StartsWith("Sign in to connect it.", await signedOut.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Host_naming_no_page_renders_Levees_plain_form_without_components()
    {
        var host = await HostAsync(components: false, map: g =>
            g.MapLeveeConsent("/{tenant}/drive", (string tenant) => (IOperation<OAuthConsentRequest>)null!, "/drive/callback", callback => null!, Session.Name,
                p => new Member(p.FindFirst("sub")!.Value, "acme")));

        var (action, token, _, page) = await FormAsync(host, session: "ada", other: "ada");

        Assert.Equal("/acme/drive", action);
        Assert.NotEmpty(token);
        Assert.Contains("<button type=\"submit\">Connect</button>", page, StringComparison.Ordinal);
    }

    /// <summary>
    /// Levee's plain page, a browser from another site without its antiforgery cookie, the Host's middleware minting early: neither
    /// the step nor the link a step that didn't hold answers replaces the cookie the browser holds.
    /// </summary>
    [Fact]
    public async Task A_plain_consents_step_and_its_link_replace_no_antiforgery_cookie_whatever_minted_early()
    {
        var host = await HostAsync(components: false, early: true, map: g =>
            g.MapLeveeConsent("/{tenant}/drive", (string tenant) => (IOperation<OAuthConsentRequest>)null!, "/drive/callback", callback => null!, Session.Name,
                p => new Member(p.FindFirst("sub")!.Value, "acme")));

        using var arrived = await host.SendAsync(As(HttpMethod.Get, "/acme/drive", session: "ada", other: "ada"), Ct);
        using var stale = await host.SendAsync(As(HttpMethod.Get, "/acme/drive?levee-consent-step=x", session: "ada", other: "ada"), Ct);

        Assert.Contains("http-equiv=\"refresh\"", await arrived.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Null(Cookie(arrived, "Antiforgery"));
        Assert.Contains(">Continue</a>", await stale.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Null(Cookie(stale, "Antiforgery"));
    }

    [Fact]
    public async Task What_a_consent_needs_and_doesnt_have_is_refused_as_it_maps()
    {
        var noComponents = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(components: false));
        var notABegin = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(map: g =>
            g.MapLeveeConsent("/{tenant}/drive", (string tenant) => (IOperation<Unit>)null!, "/drive/callback", callback => null!, Session.Name, _ => null)));

        Assert.Contains("is the app's page, AppConsentForm, a component, and this Host renders no Razor components. Fix: ", noComponents.Message, StringComparison.Ordinal);
        Assert.Contains("The consent's begin at /{tenant}/drive returns IOperation<Unit>", notABegin.Message, StringComparison.Ordinal);
        Assert.Contains("LeveeIdentitySession.Scheme, LeveeSignIn.Principal", notABegin.Message, StringComparison.Ordinal);
    }

    /// <summary>A scheme signing in whoever the header of its name names, challenged to its own sign-in.</summary>
    private abstract class Named(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(Request.Headers[Scheme.Name].FirstOrDefault() is { } who
                ? AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", who)], Scheme.Name, "sub", null)), Scheme.Name))
                : AuthenticateResult.NoResult());

        protected override Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            Response.Redirect($"/{Scheme.Name.ToLowerInvariant()}-sign-in");
            return Task.CompletedTask;
        }
    }

    private sealed class Session(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder) : Named(options, logger, encoder)
    {
        public const string Name = "Session";
    }

    private sealed class Other(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder) : Named(options, logger, encoder)
    {
        public const string Name = "Other";
    }
}
