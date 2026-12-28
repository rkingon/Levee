using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using Levee.AspNetCore;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// Sign-in composed by Levee, over HTTP, against Postgres: Identity's users and OpenIddict's clients on the identity role,
/// the token's claims made the app's principal by the generated mapping, and the app's role reaching none of it.
/// </summary>
public sealed partial class IdentityHostTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Web = "https://web.test/signin-oidc";

    private readonly string _keys = Directory.CreateTempSubdirectory("levee-identity-").FullName;

    public void Dispose()
    {
        Directory.Delete(_keys, recursive: true);
        // Each test's database leaves its idle pools behind, and a class of them outgrows the server's connections.
        NpgsqlConnection.ClearAllPools();
    }

    private sealed record Database(string Name, string Owner);

    /// <param name="upgradedFrom">A release whose installation (Upgrades/&lt;release&gt;) the owner upgrades and grants again first.</param>
    /// <param name="identityFrom">The release's last migration of sign-in's store, which it's migrated to and granted at first.</param>
    /// <param name="identityHeld">What that release's store held, written by the owner before this release's migrations.</param>
    private async Task<Database> DatabaseAsync(string? upgradedFrom = null, string? identityFrom = null, string? identityHeld = null)
    {
        var name = $"identity_{Guid.CreateVersion7():N}";
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        if (upgradedFrom is null)
        {
            await postgres.DatabaseAsync(name);
        }
        else
        {
            var installed = Path.Combine(AppContext.BaseDirectory, "Upgrades", upgradedFrom);
            await postgres.ExecuteAsync($"create database {name}");
            foreach (var sql in new[]
            {
                "do $$ begin execute format('revoke temporary on database %I from public', current_database()); end $$;",
                await File.ReadAllTextAsync(Path.Combine(installed, "schema.sql"), Ct),
                Sample.Adapters.SampleDbContext.Sql + PostgresFixture.SampleHeld,
                await File.ReadAllTextAsync(Path.Combine(installed, "grants.sql"), Ct),
                PostgresFixture.SchemaUpgrade,
                PostgresFixture.Modules,
                PostgresFixture.Grants,
            })
            {
                await PostgresFixture.ExecuteOnAsync(owner, sql);
            }
        }
        await postgres.ExecuteAsync("""
            do $$ begin
              if not exists (select from pg_roles where rolname = 'identity') then
                create role identity login password 'identity' nosuperuser nobypassrls nocreaterole nocreatedb;
              end if;
            end $$;
            """);
        await using var source = NpgsqlDataSource.Create(owner);
        if (identityFrom is not null)
        {
            await using (var users = LeveeIdentitySetup.Users(source))
            {
                await users.GetService<IMigrator>().MigrateAsync(identityFrom, cancellationToken: Ct);
            }
            await PostgresFixture.ExecuteOnAsync(owner, LeveeIdentitySetup.Grants("identity") + "\n" + (identityHeld ?? ""));
        }
        await LeveeIdentitySetup.MigrateAsync(source, Ct);
        await using (var grants = source.CreateCommand(LeveeIdentitySetup.Grants("identity")))
        {
            await grants.ExecuteNonQueryAsync(Ct);
        }
        await LeveeIdentitySetup.ScopedClientAsync(source, "acme-live", "acme-live-secret", "acme:live", ["signed-in", "integration"], Ct);
        await LeveeIdentitySetup.PlatformClientAsync(source, "backoffice", "backoffice-secret", ["signed-in", "staff-admin"], Ct);
        await LeveeIdentitySetup.WebClientAsync(source, "web", "web-secret", new Uri(Web), new Uri("https://web.test/signout-callback-oidc"), Ct);
        // A web registered for guests it starts server-to-server.
        await LeveeIdentitySetup.WebClientAsync(source, "funnel", "funnel-secret", new Uri(Web), new Uri("https://web.test/signout-callback-oidc"), guests: true, Ct);
        // The app's own web, which signs people in from its own pages, server to server, and starts guests.
        await LeveeIdentitySetup.WebClientAsync(source, "first", "first-secret", new Uri(Web), new Uri("https://web.test/signout-callback-oidc"), guests: true,
            firstParty: true, Ct);
        // A second web of the app's own, first-party too: neither reaches the other's challenges.
        await LeveeIdentitySetup.WebClientAsync(source, "first-two", "first-two-secret", new Uri(Web), new Uri("https://web.test/signout-callback-oidc"),
            guests: false, firstParty: true, Ct);
        // The app's own native app, signing in from its own screens, each step attested.
        await LeveeIdentitySetup.NativeClientAsync(source, "first-app", "First app", new Uri("com.example.first:/signed-in"), guests: false, firstParty: true, Ct);
        // A second web on the same provider (an Admin beside the Console), its own client.
        await LeveeIdentitySetup.WebClientAsync(source, "admin", "admin-secret", new Uri(Web), new Uri("https://admin.test/signout-callback-oidc"), Ct);
        // A rerun leaves one of each, its secret the latest.
        await LeveeIdentitySetup.ScopedClientAsync(source, "acme-live", "acme-live-secret", "acme:live", ["signed-in", "integration"], Ct);
        // The leads its Host declares, as the owner writes them: the Host doesn't start where they differ.
        await PostgresFixture.ExecuteOnAsync(owner, LeveeSchema.CredentialLeads(Sample.Adapters.SampleCredentials.Leads));
        return new(name, owner);
    }

    private string Certificate(string purpose, X509KeyUsageFlags usage, int days = 1, int minutesValid = 5, DateTimeOffset? expires = null, DateTimeOffset? from = null)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN=Levee test {purpose}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(usage, critical: true));
        using var made = request.CreateSelfSigned(from ?? DateTimeOffset.UtcNow.AddMinutes(-minutesValid), expires ?? DateTimeOffset.UtcNow.AddDays(days));
        var path = Path.Combine(_keys, $"{purpose}-{Guid.NewGuid():N}.pfx");
        File.WriteAllBytes(path, made.Export(X509ContentType.Pkcs12, "test"));
        return path;
    }

    /// <summary>A Host as an app composes it outside Development: its role, the identity role, certificates of its own.</summary>
    private async Task<WebApplication> HostAsync(Database db, Action<SignInMethods>? methods = null, Action<LeveeIdentityOptions>? identity = null,
        Action<IServiceCollection>? services = null, Action<WebApplication>? map = null, Action<MembershipRoles>? roles = null,
        string environment = "Production", string? application = null, IReadOnlyDictionary<string, string?>? settings = null, bool staff = false,
        Action<LeveeOptions>? levee = null, string? pathBase = null, Action<IServiceCollection>? context = null, bool apiKeys = true,
        Action<WebApplication>? front = null, Action<RouteGroupBuilder>? ops = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = environment,
            ApplicationName = application ?? typeof(IdentityHostTests).Assembly.GetName().Name,
        });
        builder.WebHost.UseTestServer();
        // Development validates every registration as it builds, and this Host registers the probes of every test.
        builder.Host.UseDefaultServiceProvider(o => (o.ValidateOnBuild, o.ValidateScopes) = (false, false));
        var server = new NpgsqlConnectionStringBuilder(postgres.Owner);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Postgres:Host"] = server.Host,
            ["Postgres:Port"] = server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Postgres:Database"] = db.Name,
            ["Postgres:RootCertificate"] = postgres.RootCertificate,
            ["Postgres:Logins:app:Username"] = "app",
            ["Postgres:Logins:app:Password"] = "app",
            ["Postgres:Logins:identity:Username"] = "identity",
            ["Postgres:Logins:identity:Password"] = "identity",
            ["Identity:Signing:Path"] = Certificate("signing", X509KeyUsageFlags.DigitalSignature),
            ["Identity:Signing:Password"] = "test",
            ["Identity:Encryption:Path"] = Certificate("encryption", X509KeyUsageFlags.KeyEncipherment),
            ["Identity:Encryption:Password"] = "test",
            ["Sample:BannedWords"] = "none",
        });
        if (settings is not null)
        {
            builder.Configuration.AddInMemoryCollection(settings);
        }
        builder.Services.AddSingleton(_ => LeveeDataSource.Create(builder.Configuration, builder.Environment, "app"));
        builder.Services.AddLeveeOperations(builder.Configuration, o =>
        {
            o.CredentialLeads(Sample.Adapters.SampleCredentials.Leads);
            levee?.Invoke(o);
            o.Membership(roles ?? (m => m.Role("owner", "member.read", "keys", "integration", "anywhere", "signed-in", "anyone").Role("inviter", "member.read", "member.admin")));
            if (staff)
            {
                o.Staff();
            }
        });
        // The Sample's context, whose roots the catalog's versioned operations name, so the Host starts.
        (context ?? (s =>
        {
            s.AddDbContext<Sample.Adapters.SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
            s.AddLeveePostgres<Sample.Adapters.SampleDbContext>();
        }))(builder.Services);
        builder.Services.AddSingleton<IAccessPolicy, IdentityAccess>();
        var authentication = builder.Services.AddLeveeIdentity(builder.Configuration, builder.Environment, o =>
        {
            (methods ?? (m => m.Passwords()))(o.SignIn);
            identity?.Invoke(o);
        });
        if (apiKeys)
        {
            authentication.AddLeveeApiKeys();
        }
        services?.Invoke(builder.Services);
        var app = builder.Build();
        front?.Invoke(app);
        if (pathBase is not null)
        {
            // Routed after the base is taken off, as a Host mounted under one routes.
            app.UsePathBase(pathBase);
            app.UseRouting();
        }
        // The test server's requests come from nowhere; a browser's come from an address, which sign-in's quotas count.
        app.Use((http, next) =>
        {
            http.Connection.RemoteIpAddress ??= IPAddress.Loopback;
            return next(http);
        });
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapLeveeIdentity();
        var operations = app.MapLeveeOperations(http => LeveeSignIn.Principal(http.User));
        ops?.Invoke(operations);
        map?.Invoke(app);
        try
        {
            await app.StartAsync(Ct);
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
        return app;
    }

    private static HttpClient Client(WebApplication app)
    {
        var jar = new Cookies(app.GetTestServer().CreateHandler());
        var http = new HttpClient(jar) { BaseAddress = new Uri("https://localhost/") };
        Jars.AddOrUpdate(http, jar);
        return http;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<HttpClient, Cookies> Jars = new();

    /// <summary><paramref name="send"/>, its answer lost on the way back: the browser keeps none of the cookies it wrote or cleared.</summary>
    private static async Task<HttpResponseMessage> LostAsync(HttpClient http, Func<Task<HttpResponseMessage>> send)
    {
        Assert.True(Jars.TryGetValue(http, out var jar));
        jar.Losing = true;
        try
        {
            return await send();
        }
        finally
        {
            jar.Losing = false;
        }
    }

    /// <summary>A browser's cookie jar, which the test server's handler doesn't keep.</summary>
    private sealed class Cookies(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        private readonly CookieContainer _jar = new();

        /// <summary>Whether the answers coming back now are lost: their cookies never reach the jar.</summary>
        public bool Losing { get; set; }

        public void Put(Uri site, string cookie) => _jar.SetCookies(site, cookie);

        /// <summary>The cookies the browser sends <paramref name="site"/> now, as a request it's about to send carries them.</summary>
        public string Header(Uri site) => _jar.GetCookieHeader(site);

        /// <summary>Every cookie the browser holds for <paramref name="site"/> lapsed.</summary>
        public void Drop(Uri site)
        {
            foreach (Cookie cookie in _jar.GetCookies(site))
            {
                cookie.Expired = true;
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (_jar.GetCookieHeader(request.RequestUri!) is { Length: > 0 } cookies)
            {
                request.Headers.Add("Cookie", cookies);
            }
            var response = await base.SendAsync(request, cancellationToken);
            foreach (var set in !Losing && response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [])
            {
                _jar.SetCookies(request.RequestUri!, set);
            }
            return response;
        }
    }

    private static async Task<JsonElement> TokenAsync(HttpClient http, params (string Key, string Value)[] form)
    {
        using var response = await http.PostAsync("connect/token", new FormUrlEncodedContent(form.Select(f => KeyValuePair.Create(f.Key, f.Value))), Ct);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return body;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(HttpClient http, string operation, object input, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"ops/{operation}") { Content = JsonContent.Create(input) };
        if (token is not null)
        {
            request.Headers.Authorization = new("Bearer", token);
        }
        using var response = await http.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text));
    }

    [Fact]
    public async Task A_client_registered_for_a_scope_key_is_that_scopes_client_in_its_key_alone()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);

        var issued = await TokenAsync(http, ("grant_type", "client_credentials"), ("client_id", "acme-live"), ("client_secret", "acme-live-secret"));
        var token = issued.GetProperty("access_token").GetString();
        var wrong = await TokenAsync(http, ("grant_type", "client_credentials"), ("client_id", "acme-live"), ("client_secret", "guess"));
        var platform = (await TokenAsync(http, ("grant_type", "client_credentials"), ("client_id", "backoffice"), ("client_secret", "backoffice-secret")))
            .GetProperty("access_token").GetString();

        var who = await SendAsync(http, "identity.whoami", new { }, token);
        Assert.Equal(HttpStatusCode.OK, who.Status);
        Assert.Equal("Integration:acme-live:acme:live", $"{who.Body.GetProperty("kind")}:{who.Body.GetProperty("subject")}:{who.Body.GetProperty("scope")}");
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.tenant_read", new { scope = "acme:live" }, token)).Status);
        // Its mode is part of its key: a live credential never reaches test, nor another tenant.
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(http, "identity.tenant_read", new { scope = "acme:test" }, token)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(http, "identity.tenant_read", new { scope = "globex:live" }, token)).Status);
        Assert.Equal("invalid_client", wrong.GetProperty("error").GetString());
        Assert.Equal("Backoffice", (await SendAsync(http, "identity.whoami", new { }, platform)).Body.GetProperty("kind").GetString());
        // No token is no one, refused what only someone signed in may ask; a token that doesn't verify is refused as a credential, 401.
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(http, "identity.whoami", new { }, null)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(http, "identity.whoami", new { }, token![..^4] + "AAAA")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(http, "identity.ping", new { }, token![..^4] + "AAAA")).Status);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex Antiforgery();

    private static async Task<string> UserAsync(WebApplication app, string email, string password)
    {
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var user = new IdentityUser { UserName = email };
        Assert.True((await users.CreateAsync(user, password)).Succeeded);
        return user.Id;
    }

    /// <summary>A browser's sign-in, as a web's OpenID Connect handler drives it: authorize, Identity's page, the code, the tokens.</summary>
    private static async Task<JsonElement> SignInAsync(HttpClient http, string email, string password)
    {
        var verifier = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var challenge = Convert.ToBase64String(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var authorize = $"connect/authorize?client_id=web&response_type=code&scope=openid%20offline_access&redirect_uri={Uri.EscapeDataString(Web)}"
            + $"&code_challenge={challenge}&code_challenge_method=S256&state=s";

        using var first = await http.GetAsync(authorize, Ct);
        Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        var login = new Uri(new Uri("https://localhost/"), first.Headers.Location!);
        Assert.Equal("/Identity/Account/Login", login.AbsolutePath);
        var page = await http.GetStringAsync(login, Ct);
        using var signedIn = await http.PostAsync(login.AbsolutePath + "?handler=Password", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Name"] = email,
            ["Password"] = password,
            ["ReturnUrl"] = System.Web.HttpUtility.ParseQueryString(login.Query)["ReturnUrl"]!,
            ["__RequestVerificationToken"] = Antiforgery().Match(page).Groups[1].Value,
        }), Ct);
        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        using var coded = await http.GetAsync(System.Web.HttpUtility.ParseQueryString(login.Query)["ReturnUrl"]!.TrimStart('/'), Ct);
        Assert.Equal(HttpStatusCode.Redirect, coded.StatusCode);
        var code = System.Web.HttpUtility.ParseQueryString(coded.Headers.Location!.Query)["code"]!;
        return await TokenAsync(http, ("grant_type", "authorization_code"), ("code", code), ("redirect_uri", Web), ("client_id", "web"),
            ("client_secret", "web-secret"), ("code_verifier", verifier));
    }

    private static Task<JsonElement> RefreshAsync(HttpClient http, JsonElement tokens) =>
        TokenAsync(http, ("grant_type", "refresh_token"), ("refresh_token", tokens.GetProperty("refresh_token").GetString()!), ("client_id", "web"),
            ("client_secret", "web-secret"));

    [Fact]
    public async Task A_person_signs_in_on_identitys_page_and_calls_as_the_member_the_token_makes()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var id = await UserAsync(app, "ada@example.test", "Correct-horse-1");

        var tokens = await SignInAsync(http, "ada@example.test", "Correct-horse-1");
        var who = await SendAsync(http, "identity.whoami", new { }, tokens.GetProperty("access_token").GetString());
        Assert.Equal($"Person:{id}", $"{who.Body.GetProperty("kind")}:{who.Body.GetProperty("subject")}");

        // A refresh holds while the sign-in does; a changed security stamp (a password changed, signed out everywhere) ends it.
        var refreshed = await RefreshAsync(http, tokens);
        Assert.True(refreshed.TryGetProperty("access_token", out _), refreshed.ToString());
        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            await users.UpdateSecurityStampAsync((await users.FindByIdAsync(id))!);
        }
        Assert.Equal("invalid_grant", (await RefreshAsync(http, refreshed)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_locked_out_person_refreshes_no_token_and_every_wrong_password_counts()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var id = await UserAsync(app, "bo@example.test", "Correct-horse-2");
        var tokens = await SignInAsync(http, "bo@example.test", "Correct-horse-2");

        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<IdentityUser>>();
        // Identity's own page asks for no lockout; every wrong password counts all the same, and five lock the account.
        for (var i = 0; i < 5; i++)
        {
            await signIn.PasswordSignInAsync("bo@example.test", "wrong", isPersistent: false, lockoutOnFailure: false);
        }

        Assert.True(await users.IsLockedOutAsync((await users.FindByIdAsync(id))!));
        Assert.Equal("invalid_grant", (await RefreshAsync(http, tokens)).GetProperty("error").GetString());
    }

    private const string Authorize = "connect/authorize?client_id=web&response_type=code&scope=openid&redirect_uri=https%3A%2F%2Fweb.test%2Fsignin-oidc"
        + "&code_challenge=E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM&code_challenge_method=S256&state=s";

    [Fact]
    public async Task Authorizing_asks_for_a_sign_in_as_the_client_asks_and_keeps_what_it_posted()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        await UserAsync(app, "cy@example.test", "Correct-horse-3");
        await SignInAsync(http, "cy@example.test", "Correct-horse-3");

        // Signed in: a code at once, unless the client asks for a sign-in afresh.
        using var known = await http.GetAsync(Authorize, Ct);
        using var again = await http.GetAsync(Authorize + "&prompt=login", Ct);
        Assert.StartsWith(Web, known.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal("/Identity/Account/Login", new Uri(new Uri("https://localhost/"), again.Headers.Location!).AbsolutePath);

        // No one signed in: an error to the client when it asked that no one be asked; a form's parameters kept across the sign-in.
        using var stranger = Client(app);
        using var silent = await stranger.GetAsync(Authorize + "&prompt=none", Ct);
        Assert.Equal("login_required", System.Web.HttpUtility.ParseQueryString(silent.Headers.Location!.Query)["error"]);
        using var posted = await stranger.PostAsync("connect/authorize", new FormUrlEncodedContent(
            System.Web.HttpUtility.ParseQueryString(Authorize.Split('?')[1]).AllKeys.ToDictionary(k => k!, k => System.Web.HttpUtility.ParseQueryString(Authorize.Split('?')[1])[k]!)), Ct);
        var back = System.Web.HttpUtility.ParseQueryString(new Uri(new Uri("https://localhost/"), posted.Headers.Location!).Query)["ReturnUrl"]!;
        Assert.Contains("client_id=web", back, StringComparison.Ordinal);
        Assert.Contains("code_challenge=E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", back, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_apps_role_reaches_none_of_sign_ins_tables()
    {
        var db = await DatabaseAsync();
        foreach (var role in new[] { "app", "jobs" })
        {
            await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = db.Name, Username = role, Password = role }.ConnectionString);
            await connection.OpenAsync(Ct);
            await using var read = new NpgsqlCommand("select count(*) from identity.\"AspNetUsers\"", connection);
            var denied = await Assert.ThrowsAsync<PostgresException>(() => read.ExecuteScalarAsync(Ct));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
        }
        await using var identity = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = db.Name, Username = "identity", Password = "identity" }.ConnectionString);
        await identity.OpenAsync(Ct);
        await using (var users = new NpgsqlCommand("select count(*) from identity.\"AspNetUsers\"", identity))
        {
            Assert.Equal(0L, await users.ExecuteScalarAsync(Ct));
        }
        foreach (var unreached in new[] { "select count(*) from levee_audit", $"select count(*) from identity.{IdentitySchemaHistory}" })
        {
            await using var command = new NpgsqlCommand(unreached, identity);
            var denied = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteScalarAsync(Ct));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
        }
        // The grants refuse to make the app's role the store's.
        var refused = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(LeveeIdentitySetup.Grants("app")));
        Assert.Contains("app is the app's runtime role", refused.MessageText, StringComparison.Ordinal);
    }

    private const string IdentitySchemaHistory = "levee_identity_users_migrations";
}
