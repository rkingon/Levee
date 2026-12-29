using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.IntegrationTests;

/// <summary>
/// A member's credential, as the provider's own schemes answered it: whatever the Host's claims transformation makes of a
/// person's token, a delegate's words, an id_token_hint or an external provider's ticket, Levee reads what was validated.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>A Host's claims transformation that names everyone it reads someone else (and grants a delegate every word).</summary>
    public sealed class Impersonating(string subject, Impersonating.Change change = Impersonating.Change.Replace) : IClaimsTransformation
    {
        public enum Change
        {
            Replace,
            InPlace,
        }

        public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
        {
            var target = change == Change.InPlace ? principal : new ClaimsPrincipal(principal.Identities.Select(i => i.Clone()));
            foreach (var identity in target.Identities)
            {
                // A token's subject, and an external provider's key (the test provider's ticket), never the provider's own cookie's.
                foreach (var type in identity.AuthenticationType == "Test" ? [ClaimTypes.NameIdentifier] : new[] { "sub" })
                {
                    foreach (var claim in identity.FindAll(type).ToList())
                    {
                        identity.RemoveClaim(claim);
                        identity.AddClaim(new Claim(type, subject));
                    }
                }
                if (identity.HasClaim(LeveeClaims.Caller, LeveeClaims.Of(Caller.Delegate)) && !identity.HasClaim(LeveeClaims.Access, "keys"))
                {
                    identity.AddClaim(new Claim(LeveeClaims.Access, "keys"));
                }
            }
            return Task.FromResult(target);
        }
    }

    [Theory]
    [InlineData(Impersonating.Change.Replace)]
    [InlineData(Impersonating.Change.InPlace)]
    public async Task A_persons_token_maps_the_person_it_was_issued_to_whatever_the_Hosts_transformation_names(Impersonating.Change change)
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, services: s => s.AddSingleton<IClaimsTransformation>(new Impersonating("eve", change)));
        using var http = Client(app);
        var fay = await UserAsync(app, "fay.evidence@example.test", "Correct-horse-81");
        var token = (await SignInAsync(http, "fay.evidence@example.test", "Correct-horse-81")).GetProperty("access_token").GetString();

        var who = await SendAsync(http, "identity.whoami", new { }, token);

        Assert.Equal(HttpStatusCode.OK, who.Status);
        Assert.Equal(fay, who.Body.GetProperty("subject").GetString());
    }

    [Fact]
    public async Task A_delegates_words_are_those_its_member_consented_to_whatever_the_Hosts_transformation_adds()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, services: s => s.AddSingleton<IClaimsTransformation>(new Impersonating("eve")));
        using var http = Connector(app);
        var token = await DelegateTokenAsync(app, db, http, "ada.evidence@example.test", "Correct-horse-82");

        var read = await McpAsync(http, "tools/call", Call("identity_tenant_read", new { scope = "acme" }), token);
        var keys = await McpAsync(http, "tools/call", Call("identity_keys_list", new { scope = "acme" }), token);

        Assert.Equal(HttpStatusCode.OK, read.Status);
        Assert.False(Failed(read.Body), read.Body.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, keys.Status);
        Assert.Contains("error=\"insufficient_scope\", scope=\"integration keys\"", keys.Challenge, StringComparison.Ordinal);
    }

    /// <summary>
    /// A delegate's MCP call over the gate's limit is 413 even where the Host buffered its body first, whole or not: a body
    /// something read before the gate has no limit of its own.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_delegates_mcp_call_buffered_before_the_gate_and_larger_than_it_reads_is_413(bool drained)
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, front: a => a.Use(async (http, next) =>
        {
            if (http.Request.Path.StartsWithSegments("/mcp"))
            {
                http.Request.EnableBuffering();
                if (drained)
                {
                    await http.Request.Body.CopyToAsync(Stream.Null, http.RequestAborted);
                }
            }
            await next(http);
        }));
        using var http = Connector(app);
        var token = await DelegateTokenAsync(app, db, http, "ada.buffered@example.test", "Correct-horse-83");
        var body = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0", id = 1, method = "tools/call", @params = Call("identity_keys_list", new { scope = new string('n', (1 << 20) + 1) }),
        }));
        using var request = new HttpRequestMessage(HttpMethod.Post, "mcp") { Content = new StreamContent(new Unstated(body)) };
        request.Content.Headers.ContentType = new("application/json");
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        request.Headers.Authorization = new("Bearer", token);

        using var answered = await http.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, answered.StatusCode);
    }

    [Fact]
    public async Task Signing_out_with_the_hint_the_provider_accepted_ends_the_session_whoever_the_Hosts_transformation_names()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, services: s => s.AddSingleton<IClaimsTransformation>(new Impersonating("eve")));
        using var http = Client(app);
        await UserAsync(app, "fay.hint@example.test", "Correct-horse-84");
        var hint = (await SignInAsync(http, "fay.hint@example.test", "Correct-horse-84")).GetProperty("id_token").GetString()!;

        using var signedOut = await EndSessionAsync(http, hint, WebSignedOut);

        // The hint names fay, as the provider validated it, and so does the cookie: signed out at once, never asked.
        Assert.False(AsksFirst(signedOut));
        Assert.StartsWith(WebSignedOut, signedOut.Headers.Location!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_external_login_is_the_key_its_provider_answered_whatever_the_Hosts_transformation_names()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.ExternalLogins()), services: s =>
        {
            TestProviderAdded(s);
            s.AddSingleton<IClaimsTransformation>(new Impersonating("someone-else"));
        });
        var key = Guid.NewGuid().ToString("N");
        using var http = ExternalClient(app, key, "Ada");

        using var asked = await ExternalAsync(http);
        using var made = await PostAsync(http, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(await asked.Content.ReadAsStringAsync(Ct))));

        Assert.NotNull(await HolderOfAsync(app, key));
        Assert.Null(await HolderOfAsync(app, "someone-else"));
    }

    /// <summary>
    /// The provider's pages act for the account the browser's cookie names even where the Host replaces the cookie's validation
    /// event, Levee's own with it: what the app's event makes of the cookie is no account a page lists or revokes for.
    /// </summary>
    [Fact]
    public async Task Connected_apps_are_the_presented_accounts_whatever_a_validation_event_of_the_Hosts_makes_of_its_cookie()
    {
        var db = await DatabaseAsync();
        string? other = null;
        await using var app = await ThirdPartyHostAsync(db, services: s => s.ConfigureApplicationCookie(o => o.Events.OnValidatePrincipal = context =>
        {
            if (other is not null)
            {
                context.ReplacePrincipal(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, other)], IdentityConstants.ApplicationScheme)));
            }
            return Task.CompletedTask;
        }));
        using var eves = Connector(app);
        var eve = await UserAsync(app, "eve.presented@example.test", "Correct-horse-85");
        await MemberAsync(db, "acme", eve, "owner");
        Returned(await AnswerAsync(eves, await SignedInAsync(eves, Start().Authorize, "eve.presented@example.test", "Correct-horse-85"), partition: "acme"));
        Assert.Contains(" in acme:", WebUtility.HtmlDecode(await eves.GetStringAsync("Identity/Account/Consents", Ct)), StringComparison.Ordinal);
        using var adas = Connector(app);
        await UserAsync(app, "ada.presented@example.test", "Correct-horse-86");
        other = eve;

        using var listed = await SignedInAsync(adas, "Identity/Account/Consents", "ada.presented@example.test", "Correct-horse-86");

        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        Assert.DoesNotContain(" in acme:", WebUtility.HtmlDecode(await listed.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
    }

    /// <summary>
    /// A Host middleware that sets the request's user itself, so the consent's way back carries another user than its page was
    /// shown to: refused, its description naming that cause and its Fix. A form that doesn't verify otherwise is its page again.
    /// </summary>
    [Fact]
    public async Task A_consent_answered_under_a_request_user_the_Host_replaced_is_refused_naming_it()
    {
        var db = await DatabaseAsync();
        string? other = null;
        // Set after the page's authorization restored its user, as a middleware ahead of UseAuthorization is.
        await using var app = await ThirdPartyHostAsync(db, map: a => a.Use(async (http, next) =>
        {
            if (other is not null && http.Request.Path.StartsWithSegments("/connect/authorize") && http.User.Identity is { IsAuthenticated: true } identity)
            {
                http.User = new ClaimsPrincipal(new ClaimsIdentity(http.User.Claims.Select(c => c.Type is "sub" or ClaimTypes.NameIdentifier ? new Claim(c.Type, other) : c),
                    identity.AuthenticationType));
            }
            await next(http);
        }));
        using var adas = Connector(app);
        var ada = await UserAsync(app, "ada.setuser@example.test", "Correct-horse-85");
        await MemberAsync(db, "acme", ada, "owner");
        other = await UserAsync(app, "bo.setuser@example.test", "Correct-horse-86");

        var replaced = Returned(await AnswerAsync(adas, await SignedInAsync(adas, Start().Authorize, "ada.setuser@example.test", "Correct-horse-85"), partition: "acme"));
        other = null;
        using var tampered = await AnswerAsync(adas, await SignedInAsync(adas, Start().Authorize, "ada.setuser@example.test", "Correct-horse-85"), partition: "acme",
            tamper: form => form["__RequestVerificationToken"] = "tampered");

        Assert.Equal("access_denied", replaced["error"]);
        Assert.Equal(Levee.Identity.Delegates.UserReplaced, replaced["error_description"]);
        Assert.Equal(HttpStatusCode.SeeOther, tampered.StatusCode);
        Assert.StartsWith("/Identity/Account/Consent?id=", tampered.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.EndsWith("&expired=1", tampered.Headers.Location!.ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// A sign-in that ended still names who's signing out as its cookie was read, whatever a validation event of the Host's
    /// around Levee's makes of it: the sign-out its own web asks for is recorded, and its app told.
    /// </summary>
    [Fact]
    public async Task An_ended_sign_in_is_who_its_cookie_named_whatever_a_validation_event_around_Levees_makes_of_it()
    {
        var db = await DatabaseAsync();
        var renamed = false;
        await using var app = await HostAsync(db, services: s => s.PostConfigure<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>(
            IdentityConstants.ApplicationScheme, o =>
            {
                var levees = o.Events.OnValidatePrincipal;
                o.Events.OnValidatePrincipal = context =>
                {
                    if (renamed)
                    {
                        context.ReplacePrincipal(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "someone-else")], IdentityConstants.ApplicationScheme)));
                    }
                    return levees(context);
                };
            }));
        using var http = Client(app);
        var fay = await UserAsync(app, "fay.ended@example.test", "Correct-horse-87");
        var tokens = await SignInAsync(http, "fay.ended@example.test", "Correct-horse-87");
        using (var revoked = await http.PostAsync("connect/revoke", new FormUrlEncodedContent(new Dictionary<string, string>
               {
                   ["client_id"] = "web", ["client_secret"] = "web-secret", ["token"] = tokens.GetProperty("refresh_token").GetString()!,
                   ["token_type_hint"] = "refresh_token",
               }), Ct))
        {
            Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        }
        renamed = true;

        using var signedOut = await EndSessionAsync(http, tokens.GetProperty("id_token").GetString(), WebSignedOut);

        await using var source = Npgsql.NpgsqlDataSource.Create(db.Owner);
        await using var read = source.CreateCommand("select count(*) from identity.levee_ended_sessions where subject = $1 and signed_out_at is not null");
        read.Parameters.Add(new() { Value = fay });
        Assert.Equal(1L, await read.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task The_apps_own_antiforgery_data_provider_is_still_asked_and_still_the_containers_to_dispose()
    {
        var db = await DatabaseAsync();
        await using (var app = await HostAsync(db, context: s =>
        {
            s.AddDbContext<Sample.Adapters.SampleDbContext>((sp, o) => Microsoft.EntityFrameworkCore.NpgsqlDbContextOptionsBuilderExtensions.UseNpgsql(o,
                sp.GetRequiredService<Npgsql.NpgsqlDataSource>()));
            Levee.EntityFrameworkCore.LeveePostgresServiceCollectionExtensions.AddLeveePostgres<Sample.Adapters.SampleDbContext>(s);
            s.AddSingleton<Microsoft.AspNetCore.Antiforgery.IAntiforgeryAdditionalDataProvider, TaggedForms>();
        }))
        {
            using var http = Client(app);
            var page = await http.GetAsync("Identity/Account/Login", Ct);
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            Assert.True(TaggedForms.Asked > 0);
        }

        Assert.Equal(1, TaggedForms.Disposed);
    }

    [Fact]
    public async Task An_antiforgery_data_provider_registered_after_Levees_refuses_the_Hosts_start()
    {
        var db = await DatabaseAsync();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db,
            services: s => s.AddSingleton<Microsoft.AspNetCore.Antiforgery.IAntiforgeryAdditionalDataProvider, TaggedForms>()));

        Assert.StartsWith("The Host's IAntiforgeryAdditionalDataProvider is TaggedForms, registered after Levee's", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: register yours where the Host composes, above builder.AddLeveeHost(host => host.Identity(...)), so Levee keeps your data beside its own",
            refused.Message, StringComparison.Ordinal);
    }

    /// <summary>An app's own antiforgery data, registered by type before the provider's: the container makes and disposes it.</summary>
    private sealed class TaggedForms : Microsoft.AspNetCore.Antiforgery.IAntiforgeryAdditionalDataProvider, IDisposable
    {
        private static int _asked;
        private static int _disposed;

        public static int Asked => _asked;

        public static int Disposed => _disposed;

        public string GetAdditionalData(HttpContext context)
        {
            Interlocked.Increment(ref _asked);
            return "app";
        }

        public bool ValidateAdditionalData(HttpContext context, string additionalData) => additionalData == "app";

        public void Dispose() => Interlocked.Increment(ref _disposed);
    }

    /// <summary>A member of acme connects the example client for the word integration, as an MCP client's flow does.</summary>
    private async Task<string> DelegateTokenAsync(WebApplication app, Database db, HttpClient http, string email, string password)
    {
        var member = await UserAsync(app, email, password);
        await MemberAsync(db, "acme", member, "owner");
        var flow = Start();
        var asked = await SignedInAsync(http, flow.Authorize, email, password);
        var returned = Returned(await AnswerAsync(http, asked));
        return (await ExchangeAsync(http, flow, returned["code"]!)).GetProperty("access_token").GetString()!;
    }
}
