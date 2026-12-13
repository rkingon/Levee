using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Web;
using Levee.Identity;
using Levee.Testing;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// External logins the app supplies as it runs: a scheme resolved by name through the app's read wherever sign-in needs it,
/// on any replica and after a restart; the pages listing those added at start and the source's listed, no other; a name one
/// issuer's for good.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>
    /// An OpenID Connect provider on the network the Hosts' handlers reach (discovery, keys, tokens): it approves whoever the
    /// test says signs in there. <see cref="TokenIssuer"/> is the issuer its discovery and tokens name, its authority unless changed;
    /// <see cref="MetadataIssuer"/>, where set, the one its discovery names in its place.
    /// </summary>
    private sealed class FakeProvider(string authority)
    {
        private readonly RSA _rsa = RSA.Create(2048);
        private readonly ConcurrentDictionary<string, (string Subject, string Nonce, string Client, string? Email, bool Verified)> _codes = new();

        public string Authority { get; } = authority;

        public string? TokenIssuer { get; set; }

        public string? MetadataIssuer { get; set; }

        /// <summary>Every client secret a token request carried, in its body or its Basic credential.</summary>
        public ConcurrentQueue<string> Secrets { get; } = new();

        /// <summary>Where its discovery says its token endpoint is, when not under its authority.</summary>
        public string? TokenAt { get; set; }

        /// <summary>A token request's answer in place of a token: its status, and its body given what was posted.</summary>
        public (HttpStatusCode Status, Func<string, string> Body)? TokenAnswer { get; set; }

        private string TokenEndpoint => TokenAt ?? Authority + "token";

        /// <summary>
        /// The person signs in at the provider as <paramref name="subject"/>, its answer naming <paramref name="email"/> where
        /// one is given: where it sends the browser back.
        /// </summary>
        public string Approve(HttpResponseMessage challenged, string subject, string? email = null, bool verified = true)
        {
            var authorize = challenged.Headers.Location!;
            Assert.StartsWith(Authority + "authorize", authorize.AbsoluteUri, StringComparison.Ordinal);
            var query = HttpUtility.ParseQueryString(authorize.Query);
            var code = Guid.NewGuid().ToString("N");
            _codes[code] = (subject, query["nonce"]!, query["client_id"]!, email, verified);
            return $"{query["redirect_uri"]}?code={code}&state={Uri.EscapeDataString(query["state"]!)}";
        }

        public async Task<HttpResponseMessage?> AnswerAsync(HttpRequestMessage request)
        {
            var url = request.RequestUri!.AbsoluteUri;
            var issuer = TokenIssuer ?? Authority;
            if (url == Authority + ".well-known/openid-configuration")
            {
                return Json(new Dictionary<string, object>
                {
                    ["issuer"] = MetadataIssuer ?? issuer,
                    ["authorization_endpoint"] = Authority + "authorize",
                    ["token_endpoint"] = TokenEndpoint,
                    ["jwks_uri"] = Authority + "jwks",
                    ["response_types_supported"] = new[] { "code" },
                    ["subject_types_supported"] = new[] { "public" },
                    ["id_token_signing_alg_values_supported"] = new[] { "RS256" },
                });
            }
            if (url == Authority + "jwks")
            {
                var key = _rsa.ExportParameters(false);
                return Json(new { keys = new[] { new { kty = "RSA", use = "sig", kid = "k1", alg = "RS256", n = Base64UrlEncoder.Encode(key.Modulus), e = Base64UrlEncoder.Encode(key.Exponent) } } });
            }
            if (url == TokenEndpoint)
            {
                var posted = await request.Content!.ReadAsStringAsync(Ct);
                var form = HttpUtility.ParseQueryString(posted);
                if (form["client_secret"] is { } secret)
                {
                    Secrets.Enqueue(secret);
                }
                if (request.Headers.Authorization is { } basic)
                {
                    Secrets.Enqueue(basic.ToString());
                }
                if (TokenAnswer is var (status, body))
                {
                    return new HttpResponseMessage(status) { Content = new StringContent(body(posted), System.Text.Encoding.UTF8, "application/json") };
                }
                if (!_codes.TryRemove(form["code"]!, out var granted))
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error = "invalid_grant" }) };
                }
                var access = Guid.NewGuid().ToString("N");
                var now = DateTime.UtcNow;
                var claims = new Dictionary<string, object>
                {
                    ["sub"] = granted.Subject,
                    ["nonce"] = granted.Nonce,
                    ["name"] = "Kim",
                    ["at_hash"] = Base64UrlEncoder.Encode(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(access))[..16]),
                };
                if (granted.Email is { } email)
                {
                    (claims["email"], claims["email_verified"]) = (email, granted.Verified);
                }
                var idToken = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
                {
                    Issuer = issuer,
                    Audience = granted.Client,
                    IssuedAt = now,
                    NotBefore = now,
                    Expires = now.AddMinutes(5),
                    Claims = claims,
                    SigningCredentials = new SigningCredentials(new RsaSecurityKey(_rsa) { KeyId = "k1" }, SecurityAlgorithms.RsaSha256),
                });
                return Json(new { access_token = access, token_type = "Bearer", expires_in = 300, id_token = idToken });
            }
            return null;
        }

        private static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
    }

    /// <summary>
    /// The providers' network, reached as a supplied scheme's backchannel reaches it: each destination vetted by the address the
    /// test's resolver answers for it, as the guarded transport's connection is; each provider answering what's under its own authority.
    /// </summary>
    private sealed class ProviderNet(EndpointGuard guard, bool localhost, params FakeProvider[] providers) : HttpMessageHandler
    {
        /// <summary>Every address that reached the network, past the guard.</summary>
        public static readonly ConcurrentQueue<string> Reached = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            try
            {
                await guard.VetAsync(request.RequestUri!.IdnHost, localhost, cancellationToken);
            }
            catch (DestinationRefusedException refused)
            {
                throw new HttpRequestException(HttpRequestError.ConnectionError, "Refused as it connected (a test's network).", refused);
            }
            Reached.Enqueue(request.RequestUri.AbsoluteUri);
            foreach (var provider in providers)
            {
                if (await provider.AnswerAsync(request) is { } answered)
                {
                    return answered;
                }
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    /// <summary>A browser's cookie jar, shared by its clients of several Hosts at the same address: replicas behind one name.</summary>
    private sealed class SharedJar(HttpMessageHandler inner, CookieContainer jar) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (jar.GetCookieHeader(request.RequestUri!) is { Length: > 0 } cookies)
            {
                request.Headers.Add("Cookie", cookies);
            }
            var response = await base.SendAsync(request, cancellationToken);
            foreach (var set in response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [])
            {
                jar.SetCookies(request.RequestUri!, set);
            }
            return response;
        }
    }

    private static HttpClient Replica(WebApplication app, CookieContainer jar) =>
        new(new SharedJar(app.GetTestServer().CreateHandler(), jar)) { BaseAddress = new Uri("https://localhost/") };

    private static FakeProvider Provider() => new($"https://idp-{Guid.NewGuid():N}.test/");

    private static string SchemeName() => "sso-" + Guid.NewGuid().ToString("N")[..12];

    private static void Supply(string name, FakeProvider provider, string client = "levee-app", bool listed = false, bool confidential = false)
    {
        SuppliedSchemes.Answers[name] = new SuppliedProvider(name, $"Single sign-on {name}", provider.Authority, client, confidential);
        if (listed)
        {
            SuppliedSchemes.Listed[name] = true;
        }
    }

    private static ExternalScheme Scheme(SuppliedProvider provider) =>
        new(provider.Name, provider.DisplayName, new Uri(provider.Issuer), provider.ClientId) { Confidential = provider.Confidential };

    private static void Supplied(SignInMethods m) => Codes(m.ExternalLogins(name => new ReadSuppliedScheme(name), (SuppliedProvider p) => Scheme(p), () => new ListedSuppliedSchemes()));

    private static Action<IServiceCollection> Reaching(DirectoryInfo keys, params FakeProvider[] providers) => Reaching(keys, _ => { }, providers);

    /// <summary>The providers' network, each provider's host a public address, and what else <paramref name="resolves"/> says.</summary>
    private static Action<IServiceCollection> Reaching(DirectoryInfo keys, Action<EndpointResolver> resolves, params FakeProvider[] providers) => services =>
    {
        services.AddDataProtection().PersistKeysToFileSystem(keys);
        var resolver = services.AddLeveeEndpointResolver();
        foreach (var provider in providers)
        {
            resolver.Resolves(new Uri(provider.Authority).IdnHost, "93.184.216.34");
        }
        resolves(resolver);
        services.AddSingleton(s => new SuppliedSchemeWire(localhost => new ProviderNet(s.GetRequiredService<EndpointGuard>(), localhost, providers)));
    };

    private static DirectoryInfo Keys() => Directory.CreateTempSubdirectory("levee-keys-");

    /// <summary>Off to the provider: the challenge's answer, a redirect to its authorization endpoint when the scheme resolves.</summary>
    private static Task<HttpResponseMessage> ChallengeAsync(HttpClient http, string name, string returnUrl = "/") =>
        PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", name), ("ReturnUrl", returnUrl));

    /// <summary>Back from the provider to the Host's callback, then on to the page it sends the browser to.</summary>
    private static async Task<HttpResponseMessage> CalledBackAsync(HttpClient http, string back)
    {
        using var callback = await http.GetAsync(back, Ct);
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        return await http.GetAsync(callback.Headers.Location!.ToString().TrimStart('/'), Ct);
    }

    private static async Task WaitingOnAdvisoryLockAsync(Database db)
    {
        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        for (var tries = 0; tries < 200; tries++)
        {
            await using var command = new NpgsqlCommand("select exists (select 1 from pg_locks where locktype = 'advisory' and not granted)", owner);
            if (await command.ExecuteScalarAsync(Ct) is true)
            {
                return;
            }
            await Task.Delay(50, Ct);
        }
        Assert.Fail("Nothing came to wait on the account's lock.");
    }

    /// <summary>A page's text as the browser shows it, its entities read.</summary>
    private static async Task<string> TextAsync(HttpResponseMessage page) => WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync(Ct));

    private static async Task<string?> BoundAsync(Database db, string name)
    {
        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("select issuer from identity.levee_external_schemes where name = @name", owner);
        command.Parameters.AddWithValue("name", name);
        return await command.ExecuteScalarAsync(Ct) as string;
    }

    private static async Task<string?> HolderOfAsync(WebApplication app, string scheme, string key)
    {
        using var scope = app.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>().FindByLoginAsync(scheme, key))?.Id;
    }

    /// <summary>A person new here signs up with the supplied scheme, on one browser: the account it made.</summary>
    private async Task<string> SignedUpAsync(WebApplication app, FakeProvider provider, string name, string subject, string? email = null, bool verified = true)
    {
        using var http = Client(app);
        using var challenged = await ChallengeAsync(http, name);
        using var asked = await CalledBackAsync(http, provider.Approve(challenged, subject, email, verified));
        using var made = await PostAsync(http, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(await asked.Content.ReadAsStringAsync(Ct))));
        Assert.Equal("/", made.Headers.Location?.ToString());
        return (await HolderOfAsync(app, name, subject))!;
    }

    [Fact]
    public async Task A_supplied_scheme_challenged_on_one_replica_is_called_back_on_another_that_never_saw_it()
    {
        var db = await DatabaseAsync();
        var (provider, name, keys, subject) = (Provider(), SchemeName(), Keys(), Guid.NewGuid().ToString("N"));
        Supply(name, provider);
        await using var first = await HostAsync(db, Supplied, services: Reaching(keys, provider));
        await using var second = await HostAsync(db, Supplied, services: Reaching(keys, provider));
        var jar = new CookieContainer();
        using var a = Replica(first, jar);
        using var b = Replica(second, jar);

        using var challenged = await ChallengeAsync(a, name);
        var back = provider.Approve(challenged, subject);
        using var asked = await CalledBackAsync(b, back);
        var page = await asked.Content.ReadAsStringAsync(Ct);
        using var made = await PostAsync(b, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(page)));
        var account = await HolderOfAsync(first, name, subject);
        using var again = Client(second);
        using var challengedAgain = await ChallengeAsync(again, name);
        using var callback = await again.GetAsync(provider.Approve(challengedAgain, subject), Ct);
        using var signedIn = await again.GetAsync(callback.Headers.Location!.ToString().TrimStart('/'), Ct);

        Assert.Equal($"https://localhost/signin-external/{name}", HttpUtility.ParseQueryString(challenged.Headers.Location!.Query)["redirect_uri"]);
        Assert.Contains($"No account here uses this Single sign-on {name} login yet.", page, StringComparison.Ordinal);
        Assert.Equal("/", made.Headers.Location?.ToString());
        Assert.NotNull(account);
        Assert.Equal(provider.Authority, await BoundAsync(db, name));
        Assert.Equal("/", signedIn.Headers.Location?.ToString());
        Assert.Equal($"sso:{name}", SuppliedSchemes.Scopes[name]);
    }

    [Fact]
    public async Task The_pages_list_those_added_at_start_and_the_sources_listed_and_reach_an_unlisted_one_by_its_name()
    {
        var db = await DatabaseAsync();
        var (provider, listed, unlisted, keys) = (Provider(), SchemeName(), SchemeName(), Keys());
        Supply(listed, provider, listed: true);
        Supply(unlisted, provider);
        SuppliedSchemes.Listed[SchemeName()] = true;
        await using var app = await HostAsync(db, Supplied, services: s =>
        {
            TestProviderAdded(s);
            Reaching(keys, provider)(s);
        });
        using var http = Client(app);
        var address = Address();

        var login = await http.GetStringAsync("Identity/Account/Login", Ct);
        using var reached = await ChallengeAsync(http, unlisted);
        using var unknown = await ChallengeAsync(http, SchemeName());
        using var shouted = await ChallengeAsync(http, unlisted.ToUpperInvariant());
        using var sent = await SendCodeAsync(http, address);
        using var signedIn = await VerifyAsync(http, address);
        var logins = await http.GetStringAsync("Identity/Account/Logins", Ct);
        var added = Assert.Throws<InvalidOperationException>(() => app.Services.GetRequiredService<IAuthenticationSchemeProvider>()
            .AddScheme(new AuthenticationScheme("late", "Late", typeof(OpenIdConnectHandler))));

        Assert.Contains("Continue with Test", login, StringComparison.Ordinal);
        Assert.Contains($"Continue with Single sign-on {listed}", login, StringComparison.Ordinal);
        Assert.DoesNotContain(unlisted, login, StringComparison.Ordinal);
        Assert.StartsWith(provider.Authority + "authorize", reached.Headers.Location!.AbsoluteUri, StringComparison.Ordinal);
        Assert.StartsWith("/Identity/Account/Login", unknown.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.StartsWith("/Identity/Account/Login", shouted.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Contains($"Add Single sign-on {listed}", logins, StringComparison.Ordinal);
        Assert.DoesNotContain(unlisted, logins, StringComparison.Ordinal);
        Assert.Contains("was added to (or taken from) the Host's schemes as it runs", added.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_source_starts_with_no_scheme_added_and_the_start_sends_it_no_read()
    {
        var db = await DatabaseAsync();
        var reads = SuppliedSchemes.Reads.Values.Sum();

        await using var app = await HostAsync(db, Supplied);
        var unoffered = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, m => Supplied(m.EmailVouchedBy("sso-unknown", _ => null))));
        var written = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, m => Codes(m.ExternalLogins(name => new WriteSuppliedScheme(name), (SuppliedProvider p) => Scheme(p)))));

        Assert.Equal(reads, SuppliedSchemes.Reads.Values.Sum());
        Assert.Contains("sso-unknown", unoffered.Message, StringComparison.Ordinal);
        Assert.Contains("WriteSuppliedScheme, named by o.SignIn.ExternalLogins, isn't declared as sign-in sends it", written.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_name_answered_by_another_issuer_resolves_nothing_and_its_logins_stay_the_firsts()
    {
        var db = await DatabaseAsync();
        var (provider, other, name, keys, subject) = (Provider(), Provider(), SchemeName(), Keys(), Guid.NewGuid().ToString("N"));
        Supply(name, provider);
        await using var app = await HostAsync(db, Supplied, services: Reaching(keys, provider, other));
        var account = await SignedUpAsync(app, provider, name, subject);
        using var inFlight = Client(app);
        using var sent = await ChallengeAsync(inFlight, name);

        Supply(name, other);
        using var http = Client(app);
        using var rebound = await ChallengeAsync(http, name);
        using var late = await inFlight.GetAsync(provider.Approve(sent, subject), Ct);

        Assert.StartsWith("/Identity/Account/Login", rebound.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.StartsWith("/Identity/Account/Login", late.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal(provider.Authority, await BoundAsync(db, name));
        Assert.Equal(account, await HolderOfAsync(app, name, subject));
    }

    [Fact]
    public async Task A_token_naming_another_issuer_than_the_schemes_signs_no_one_in()
    {
        var db = await DatabaseAsync();
        var (provider, name, keys, subject) = (Provider(), SchemeName(), Keys(), Guid.NewGuid().ToString("N"));
        Supply(name, provider);
        await using var app = await HostAsync(db, Supplied, services: Reaching(keys, provider));
        provider.TokenIssuer = "https://elsewhere.test/";
        using var http = Client(app);

        using var challenged = await ChallengeAsync(http, name);
        using var failed = await CalledBackAsync(http, provider.Approve(challenged, subject));

        Assert.Contains("didn't finish", await TextAsync(failed), StringComparison.Ordinal);
        Assert.Null(await HolderOfAsync(app, name, subject));
        Assert.Null(await BoundAsync(db, name));
    }

    [Fact]
    public async Task A_provider_withdrawn_after_its_callback_attaches_nothing_and_signs_no_one_in()
    {
        var db = await DatabaseAsync();
        var (provider, name, keys) = (Provider(), SchemeName(), Keys());
        Supply(name, provider);
        await using var app = await HostAsync(db, Supplied, services: Reaching(keys, provider));
        var (atCallback, atNew, atConfirm) = (Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"));
        var account = await SignedUpAsync(app, provider, name, atCallback);
        using var returning = Client(app);
        using var returned = await ChallengeAsync(returning, name);
        using var callback = await returning.GetAsync(provider.Approve(returned, atCallback), Ct);
        using var newcomer = Client(app);
        using var newChallenge = await ChallengeAsync(newcomer, name);
        using var asked = await CalledBackAsync(newcomer, provider.Approve(newChallenge, atNew));
        var nonce = Nonce(await asked.Content.ReadAsStringAsync(Ct));
        var address = Address();
        using (var first = Client(app))
        {
            using var sent = await SendCodeAsync(first, address);
            using var signedUp = await VerifyAsync(first, address);
        }
        using var linking = Client(app);
        using var linkChallenge = await ChallengeAsync(linking, name);
        using var linkAsked = await CalledBackAsync(linking, provider.Approve(linkChallenge, atConfirm));
        using var link = await PostAsync(linking, "Identity/Account/ExternalLogin", "Link", ("Nonce", Nonce(await linkAsked.Content.ReadAsStringAsync(Ct))));
        using var resent = await SendCodeAsync(linking, address);
        using var linked = await VerifyAsync(linking, address);
        using var confirm = await linking.GetAsync(linked.Headers.Location!.ToString().TrimStart('/'), Ct);
        var confirmNonce = Nonce(await confirm.Content.ReadAsStringAsync(Ct));

        SuppliedSchemes.Answers[name] = null;
        using var page = await returning.GetAsync(callback.Headers.Location!.ToString().TrimStart('/'), Ct);
        using var made = await PostAsync(newcomer, "Identity/Account/ExternalLogin", "New", ("Nonce", nonce));
        using var confirmed = await PostAsync(linking, "Identity/Account/ExternalLogin", "Confirm", ("Nonce", confirmNonce), ("ReturnUrl", "/"));

        Assert.Contains("isn't offered here now", await TextAsync(page), StringComparison.Ordinal);
        Assert.Contains("isn't offered here now", await TextAsync(made), StringComparison.Ordinal);
        Assert.Contains("isn't offered here now", await TextAsync(confirmed), StringComparison.Ordinal);
        Assert.Equal(account, await HolderOfAsync(app, name, atCallback));
        Assert.Null(await HolderOfAsync(app, name, atNew));
        Assert.Null(await HolderOfAsync(app, name, atConfirm));
    }

    [Fact]
    public async Task A_supplied_login_counts_as_a_way_in_only_while_its_provider_is_offered()
    {
        var db = await DatabaseAsync();
        var (provider, name, keys, subject, key) = (Provider(), SchemeName(), Keys(), Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"));
        Supply(name, provider);
        await using var app = await HostAsync(db, m => m.ExternalLogins(n => new ReadSuppliedScheme(n), (SuppliedProvider p) => Scheme(p)), services: s =>
        {
            TestProviderAdded(s);
            Reaching(keys, provider)(s);
        });
        using var http = ExternalClient(app, key, "Ada");
        using var asked = await ExternalAsync(http);
        using var made = await PostAsync(http, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(await asked.Content.ReadAsStringAsync(Ct))));
        using var add = await PostAsync(http, "Identity/Account/Logins", "Add", ("Provider", name));
        using var added = await CalledBackAsync(http, provider.Approve(add, subject));
        var account = (await HolderOfAsync(app, key))!;
        Assert.Equal(account, await HolderOfAsync(app, name, subject));

        // The account's lock held elsewhere while the provider is withdrawn: the removal waiting on it counts the withdrawn login as nothing.
        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var transaction = await owner.BeginTransactionAsync(Ct);
        await using (var lockIt = new NpgsqlCommand($"select pg_advisory_xact_lock(hashtextextended('levee_ways_in:' || '{account}', 0))", owner, transaction))
        {
            await lockIt.ExecuteNonQueryAsync(Ct);
        }
        var removing = PostAsync(http, "Identity/Account/Logins", "Remove", ("Provider", "Test"), ("Key", key));
        await WaitingOnAdvisoryLockAsync(db);
        SuppliedSchemes.Answers[name] = null;
        await transaction.CommitAsync(Ct);
        using var kept = await removing;
        Supply(name, provider);
        using var removed = await PostAsync(http, "Identity/Account/Logins", "Remove", ("Provider", "Test"), ("Key", key));

        Assert.Contains("the only way you have to sign in", await kept.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, removed.StatusCode);
        Assert.Null(await HolderOfAsync(app, key));
        Assert.Equal(account, await HolderOfAsync(app, name, subject));
    }

    [Fact]
    public async Task A_name_bound_to_a_supplied_issuer_is_never_a_scheme_added_at_starts_and_a_static_ones_logins_never_the_sources()
    {
        var db = await DatabaseAsync();
        var (provider, keys, subject, key) = (Provider(), Keys(), Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"));
        var legacy = "test";
        await using (var before = await HostAsync(db, m => Codes(m.ExternalLogins()), services: s =>
            s.AddAuthentication().AddScheme<AuthenticationSchemeOptions, TestProvider>(legacy, "Legacy", _ => { })))
        {
            using var http = ExternalClient(before, key, "Ada");
            using var challenged = await PostAsync(http, "Identity/Account/ExternalLogin", null, ("Provider", legacy), ("ReturnUrl", "/"));
            using var asked = await http.GetAsync(challenged.Headers.Location!.ToString().TrimStart('/'), Ct);
            using var made = await PostAsync(http, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(await asked.Content.ReadAsStringAsync(Ct))));
        }
        var name = SchemeName();
        Supply(legacy, provider);
        Supply(name, provider);
        await using var after = await HostAsync(db, Supplied, services: Reaching(keys, provider));
        await SignedUpAsync(after, provider, name, subject);
        using var claiming = Client(after);
        using var claimed = await ChallengeAsync(claiming, legacy);
        await using var later = await HostAsync(db, m => Codes(m.ExternalLogins()), services: s =>
            s.AddAuthentication().AddScheme<AuthenticationSchemeOptions, TestProvider>(name, "Late", _ => { }));
        using var impostor = ExternalClient(later, subject, "Kim");
        using var lateChallenge = await PostAsync(impostor, "Identity/Account/ExternalLogin", null, ("Provider", name), ("ReturnUrl", "/"));
        var login = await impostor.GetStringAsync("Identity/Account/Login", Ct);

        Assert.StartsWith("/Identity/Account/Login", claimed.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Null(await BoundAsync(db, legacy));
        Assert.StartsWith("/Identity/Account/Login", lateChallenge.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Continue with Late", login, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_names_issuer_is_kept_for_good_the_identity_role_adds_one_and_never_moves_or_frees_it()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Supplied);
        await using var identity = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(db.Owner) { Username = "identity", Password = "identity" }.ConnectionString);
        await identity.OpenAsync(Ct);
        async Task<string?> RunAsync(string sql)
        {
            try
            {
                await using var command = new NpgsqlCommand(sql, identity);
                await command.ExecuteNonQueryAsync(Ct);
                return null;
            }
            catch (PostgresException e)
            {
                return e.MessageText;
            }
        }

        var inserted = await RunAsync("insert into identity.levee_external_schemes (name, issuer, bound_at) values ('kept', 'https://a.test/', now())");
        var moved = await RunAsync("update identity.levee_external_schemes set issuer = 'https://b.test/' where name = 'kept'");
        var freed = await RunAsync("delete from identity.levee_external_schemes where name = 'kept'");

        Assert.Null(inserted);
        Assert.Contains("for good", moved, StringComparison.Ordinal);
        Assert.Contains("for good", freed, StringComparison.Ordinal);
        Assert.Equal("https://a.test/", await BoundAsync(db, "kept"));
    }

    [Fact]
    public async Task A_changed_client_id_is_the_next_challenges_and_a_callback_under_a_base_names_it()
    {
        var db = await DatabaseAsync();
        var (provider, name, keys) = (Provider(), SchemeName(), Keys());
        Supply(name, provider, client: "first");
        await using var app = await HostAsync(db, Supplied, services: Reaching(keys, provider), pathBase: "/auth");
        using var http = Client(app);

        using var first = await PostAsync(http, "auth/Identity/Account/ExternalLogin", null, ("Provider", name), ("ReturnUrl", "/"));
        Supply(name, provider, client: "second");
        using var second = await PostAsync(http, "auth/Identity/Account/ExternalLogin", null, ("Provider", name), ("ReturnUrl", "/"));
        using var stale = await http.GetAsync($"auth/signin-external/{SchemeName()}?code=x&state=y", Ct);

        Assert.Equal("first", HttpUtility.ParseQueryString(first.Headers.Location!.Query)["client_id"]);
        Assert.Equal("second", HttpUtility.ParseQueryString(second.Headers.Location!.Query)["client_id"]);
        Assert.Equal($"https://localhost/auth/signin-external/{name}", HttpUtility.ParseQueryString(second.Headers.Location!.Query)["redirect_uri"]);
        Assert.Equal("/auth/Identity/Account/Login", stale.Headers.Location?.ToString());
    }

    [Fact]
    public async Task A_supplied_providers_proof_is_never_a_start_schemes_of_the_same_name()
    {
        var db = await DatabaseAsync();
        var (provider, name, keys, subject) = (Provider(), SchemeName(), Keys(), Guid.NewGuid().ToString("N"));
        Supply(name, provider);
        await using var supplying = await HostAsync(db, Supplied, services: Reaching(keys, provider));
        await using var composing = await HostAsync(db, m => Codes(m.ExternalLogins()), services: s =>
        {
            Reaching(keys, provider)(s);
            s.AddAuthentication().AddScheme<AuthenticationSchemeOptions, TestProvider>(name, "Composed", _ => { });
        });
        var jar = new CookieContainer();
        using var a = Replica(supplying, jar);
        using var b = Replica(composing, jar);

        using var challenged = await ChallengeAsync(a, name);
        using var callback = await a.GetAsync(provider.Approve(challenged, subject), Ct);
        using var page = await b.GetAsync(callback.Headers.Location!.ToString().TrimStart('/'), Ct);

        Assert.Contains("isn't offered here now", await TextAsync(page), StringComparison.Ordinal);
        Assert.DoesNotContain("No account here uses", await TextAsync(page), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sign_in_that_fails_at_its_provider_finishes_no_other_flow_of_the_browser()
    {
        var db = await DatabaseAsync();
        var (good, bad, goodName, badName, keys) = (Provider(), Provider(), SchemeName(), SchemeName(), Keys());
        Supply(goodName, good);
        Supply(badName, bad);
        bad.TokenIssuer = "https://elsewhere.test/";
        await using var app = await HostAsync(db, Supplied, services: Reaching(keys, good, bad));
        using var http = Client(app);
        var subject = Guid.NewGuid().ToString("N");

        // One tab comes back from its provider and stops short of the page; another's provider then answers wrong.
        using var first = await ChallengeAsync(http, goodName);
        using var firstBack = await http.GetAsync(good.Approve(first, subject), Ct);
        using var second = await ChallengeAsync(http, badName);
        using var failed = await CalledBackAsync(http, bad.Approve(second, subject));
        using var abandoned = await http.GetAsync(firstBack.Headers.Location!.ToString().TrimStart('/'), Ct);

        Assert.Contains("didn't finish", await TextAsync(failed), StringComparison.Ordinal);
        Assert.Contains("didn't finish", await TextAsync(abandoned), StringComparison.Ordinal);
        Assert.Null(await HolderOfAsync(app, goodName, subject));
    }

    [Fact]
    public async Task A_secret_the_Host_configures_for_every_handler_is_sent_to_no_supplied_provider()
    {
        var db = await DatabaseAsync();
        var (provider, name, keys, subject) = (Provider(), SchemeName(), Keys(), Guid.NewGuid().ToString("N"));
        Supply(name, provider);
        await using var app = await HostAsync(db, Supplied, services: s =>
        {
            Reaching(keys, provider)(s);
            s.ConfigureAll<OpenIdConnectOptions>(o => o.ClientSecret = "the-hosts-own");
        });

        var account = await SignedUpAsync(app, provider, name, subject);

        Assert.NotNull(account);
        Assert.Empty(provider.Secrets);
    }

    [Fact]
    public async Task A_name_the_apps_factory_cant_make_a_read_of_goes_back_to_Login()
    {
        var db = await DatabaseAsync();
        var (name, logs) = (SchemeName(), new Logs());
        await using var app = await HostAsync(db, m => Codes(m.ExternalLogins(n => new ReadSuppliedScheme(Guid.Parse(n).ToString("D")), (SuppliedProvider p) => Scheme(p))),
            services: s => s.AddSingleton<ILoggerProvider>(logs));
        using var http = Client(app);

        using var challenged = await ChallengeAsync(http, name);

        Assert.Equal(HttpStatusCode.Redirect, challenged.StatusCode);
        Assert.StartsWith("/Identity/Account/Login", challenged.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Contains(logs.Entries, e => e.Message.StartsWith($"The external scheme {name} wasn't resolved: making", StringComparison.Ordinal) && e.Exception is FormatException);
    }

    [Fact]
    public async Task A_start_scheme_taken_out_of_the_registry_is_no_way_in()
    {
        var db = await DatabaseAsync();
        var key = Guid.NewGuid().ToString("N");
        await using var app = await HostAsync(db, m => m.ExternalLogins(), services: s =>
        {
            TestProviderAdded(s);
            s.AddAuthentication().AddScheme<AuthenticationSchemeOptions, TestProvider>("other", "Other", _ => { });
        });
        using var http = ExternalClient(app, key, "Ada");
        using var asked = await ExternalAsync(http);
        using var made = await PostAsync(http, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(await asked.Content.ReadAsStringAsync(Ct))));
        using var add = await PostAsync(http, "Identity/Account/Logins", "Add", ("Provider", "other"));
        using var added = await http.GetAsync(add.Headers.Location!.ToString().TrimStart('/'), Ct);
        var account = (await HolderOfAsync(app, key))!;
        Assert.Equal(account, await HolderOfAsync(app, "other", key));

        app.Services.GetRequiredService<IAuthenticationSchemeProvider>().RemoveScheme("other");
        using var kept = await PostAsync(http, "Identity/Account/Logins", "Remove", ("Provider", "Test"), ("Key", key));

        Assert.Contains("the only way you have to sign in", await kept.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Contains("Other <span>(not offered here now, so it doesn't sign you in)</span>",
            string.Join(' ', (await kept.Content.ReadAsStringAsync(Ct)).Split((char[])[' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)), StringComparison.Ordinal);
        Assert.Equal(account, await HolderOfAsync(app, key));
    }
}

/// <summary>The providers the tests' app supplies, as its own table would hold them: by name, null where one was withdrawn.</summary>
public static class SuppliedSchemes
{
    public static readonly ConcurrentDictionary<string, SuppliedProvider?> Answers = new();

    public static readonly ConcurrentDictionary<string, bool> Listed = new();

    public static readonly ConcurrentDictionary<string, int> Reads = new();

    public static readonly ConcurrentDictionary<string, string?> Scopes = new();
}

/// <summary>A tenant's provider as the app's table keeps it, by its row's own name.</summary>
public sealed record SuppliedProvider(string Name, string DisplayName, string Issuer, string ClientId, bool Confidential = false);

/// <summary>A provider read in the scope its name is a tenant's, as a module's table is.</summary>
[Operation("identity.supplied_scheme", "sign-in", Internal = true)]
public sealed record ReadSuppliedScheme(string Name) : IOperation<SuppliedProvider?>, IScopedOperation
{
    string IScopedOperation.ScopeKey => "sso:" + Name;
}

internal sealed class ReadSuppliedSchemeHandler : IOperationHandler<ReadSuppliedScheme, SuppliedProvider?>
{
    public Task<Result<SuppliedProvider?>> HandleAsync(ReadSuppliedScheme operation, OperationContext context, CancellationToken ct)
    {
        SuppliedSchemes.Reads.AddOrUpdate(operation.Name, 1, (_, n) => n + 1);
        SuppliedSchemes.Scopes[operation.Name] = context.Scope.Key;
        return Task.FromResult<Result<SuppliedProvider?>>(SuppliedSchemes.Answers.GetValueOrDefault(operation.Name));
    }
}

[Operation("identity.supplied_schemes_listed", "sign-in", Internal = true, Unscoped = true)]
public sealed record ListedSuppliedSchemes : IOperation<IReadOnlyList<string>>;

internal sealed class ListedSuppliedSchemesHandler : IOperationHandler<ListedSuppliedSchemes, IReadOnlyList<string>>
{
    public Task<Result<IReadOnlyList<string>>> HandleAsync(ListedSuppliedSchemes operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<IReadOnlyList<string>>>(SuppliedSchemes.Listed.Keys.ToList());
}

/// <summary>A source that writes: refused as the Host starts.</summary>
[Operation("identity.supplied_scheme_written", "sign-in", Internal = true, Unscoped = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record WriteSuppliedScheme(string Name) : IOperation<SuppliedProvider?>;

internal sealed class WriteSuppliedSchemeHandler : IOperationHandler<WriteSuppliedScheme, SuppliedProvider?>
{
    public Task<Result<SuppliedProvider?>> HandleAsync(WriteSuppliedScheme operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<SuppliedProvider?>>((SuppliedProvider?)null);
}
