using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Levee.ApiAccess;
using Levee.AspNetCore;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// API access, over HTTP, against Postgres as the least-privilege roles: keys issued in a scope's write and resolved by the
/// Host's scheme, a credential held to its access words and scope key by Levee whatever the policy grants, introspection for
/// resource servers, and a device signed in by the person who approves it.
/// </summary>
public sealed partial class IdentityHostTests
{
    private async Task<string> OwnerOfAsync(Database db, string partition)
    {
        var subject = $"owner-{Guid.CreateVersion7():N}";
        await using var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await LeveeOwner.GrantMembershipAsync(transaction, partition, subject, ["owner"], Ct);
        await transaction.CommitAsync(Ct);
        return subject;
    }

    private static Task<Result<IssuedProbeKey>> IssueAsync(WebApplication app, Principal issuer, string scope, params string[] access) =>
        app.Services.GetRequiredService<Dispatcher>().SendAsync(new IssueProbeKey(Guid.CreateVersion7(), scope, access), issuer, Ct);

    private static async Task<object?> OwnerScalarAsync(Database db, string sql)
    {
        await using var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    private static string Code(JsonElement problem) => problem.GetProperty("code").GetString()!;

    [Fact]
    public async Task A_key_is_its_scopes_client_held_to_its_access_and_scope_key_until_revoked()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var ada = new Person(await OwnerOfAsync(db, "acme"));

        var issued = (await IssueAsync(app, ada, "acme:live", "signed-in", "integration")).Value;
        var anywhere = (await IssueAsync(app, ada, "acme:live", "anywhere")).Value;

        var who = await SendAsync(http, "identity.whoami", new { }, issued.Key);
        Assert.Equal($"Integration:{issued.Prefix}:acme:live", $"{who.Body.GetProperty("kind")}:{who.Body.GetProperty("subject")}:{who.Body.GetProperty("scope")}");
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.tenant_read", new { scope = "acme:live" }, issued.Key)).Status);
        // What it wasn't issued, the policy granting it or not; a scope key not its own, the policy granting it anywhere.
        var ungranted = await SendAsync(http, "identity.any_read", new { scope = "acme:live" }, issued.Key);
        var elsewhere = await SendAsync(http, "identity.any_read", new { scope = "acme:test" }, anywhere.Key);
        Assert.Equal((HttpStatusCode.Forbidden, LeveeErrors.AccessNotGranted), (ungranted.Status, Code(ungranted.Body)));
        Assert.Equal((HttpStatusCode.Forbidden, LeveeErrors.ScopeViolation), (elsewhere.Status, Code(elsewhere.Body)));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.any_read", new { scope = "acme:live" }, anywhere.Key)).Status);

        var listed = await app.Services.GetRequiredService<Dispatcher>().SendAsync(new ListProbeKeys("acme:live"), ada, Ct);
        Assert.Contains(listed.Value, k => k.Prefix == issued.Prefix && k.LastUsedAt is not null && k.Access.SequenceEqual(["integration", "signed-in"]));
        Assert.True((await app.Services.GetRequiredService<Dispatcher>().SendAsync(new RevokeProbeKey(issued.Id, "acme:live"), ada, Ct)).Value);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(http, "identity.whoami", new { }, issued.Key)).Status);
        // Kept as its secret's SHA-256 alone; a repeat of the write that issued it conflicts rather than issuing another.
        Assert.Equal(true, await OwnerScalarAsync(db, $"select hash = sha256(convert_to('{issued.Key.Split('_', 3)[2]}', 'UTF8')) from levee_api_key where id = '{issued.Id}'"));
        var repeat = await app.Services.GetRequiredService<Dispatcher>().SendAsync(new IssueProbeKey(issued.Id, "acme:live", ["integration"]), ada, Ct);
        Assert.Equal(LeveeErrors.Conflict, repeat.Error?.Code);
    }

    [Fact]
    public async Task A_key_is_issued_only_what_its_issuer_holds_and_only_what_some_operation_declares()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var issuer = (await IssueAsync(app, ada, "acme:live", "keys", "integration")).Value;

        // The owner's role here doesn't grant "member.admin", so no key it issues does.
        Assert.Equal(LeveeErrors.AccessBeyondIssuer, (await IssueAsync(app, ada, "acme:live", "member.admin")).Error?.Code);
        Assert.Equal(LeveeErrors.AccessUnknown, (await IssueAsync(app, ada, "acme:live", "no-such-access")).Error?.Code);
        // A wire's array carrying a null its type says it can't is refused as it's read.
        var blank = await SendAsync(http, "identity.keys_issue", new { id = Guid.CreateVersion7(), scope = "acme:live", access = new[] { null, "integration" } }, issuer.Key);
        Assert.Equal(LeveeErrors.InvalidInput, Code(blank.Body));
        // A key that may issue keys issues only what it holds itself.
        var beyond = await SendAsync(http, "identity.keys_issue", new { id = Guid.CreateVersion7(), scope = "acme:live", access = new[] { "anywhere" } }, issuer.Key);
        var within = await SendAsync(http, "identity.keys_issue", new { id = Guid.CreateVersion7(), scope = "acme:live", access = new[] { "integration" } }, issuer.Key);
        Assert.Equal((HttpStatusCode.Forbidden, LeveeErrors.AccessBeyondIssuer), (beyond.Status, Code(beyond.Body)));
        Assert.Equal(HttpStatusCode.OK, within.Status);
        Assert.StartsWith("samplek_", within.Body.GetProperty("key").GetString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// A key is the tenant's credential, issued what its issuer held then: an edit of the role that granted it changes what's
    /// issued next, never what was issued.
    /// </summary>
    [Fact]
    public async Task A_key_keeps_the_words_it_was_issued_when_its_issuers_tenant_role_is_edited_and_the_next_is_held_to_the_edit()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, roles: m => m
            .Role("owner", "member.read", "keys", "integration", "anywhere", "signed-in", "anyone")
            .Role("inviter", "member.read", "member.admin")
            .Assignable("keys", "integration"));
        using var http = Client(app);
        var (role, kai) = (Guid.CreateVersion7(), new Person($"kai-{Guid.CreateVersion7():N}"));
        await OwnerScalarAsync(db, $"""
            insert into levee_tenant_role (id, partition, name, access) values ('{role}', 'acme', 'Integrator', array['integration', 'keys']);
            insert into levee_membership (partition, subject, declared_roles, tenant_roles) values ('acme', '{kai.Subject}', array[]::text[], array['{role}']::uuid[]);
            """);

        var issued = await IssueAsync(app, kai, "acme:live", "integration");
        await OwnerScalarAsync(db, $"update levee_tenant_role set access = array['keys'] where id = '{role}'");
        var used = await SendAsync(http, "identity.tenant_read", new { scope = "acme:live" }, issued.Value.Key);
        var next = await IssueAsync(app, kai, "acme:live", "integration");

        Assert.True(issued.IsSuccess, issued.Error?.Message);
        Assert.Equal(HttpStatusCode.OK, used.Status);
        Assert.Equal(LeveeErrors.AccessBeyondIssuer, next.Error?.Code);
    }

    [Fact]
    public async Task A_key_that_doesnt_hold_is_refused_alike_and_its_use_is_recorded_once_an_hour()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var good = (await IssueAsync(app, ada, "acme:live", "anyone")).Value;
        var expired = (await IssueAsync(app, ada, "acme:live", "integration")).Value;
        var revoked = (await IssueAsync(app, ada, "acme:live", "integration")).Value;
        await OwnerScalarAsync(db, $"update levee_api_key set expires_at = now() - interval '1 second' where id = '{expired.Id}'");
        await app.Services.GetRequiredService<Dispatcher>().SendAsync(new RevokeProbeKey(revoked.Id, "acme:live"), ada, Ct);

        // Anyone may ping; a credential presented that doesn't hold is still no one's, 401, whichever way it doesn't.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.ping", new { }, null)).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.ping", new { }, good.Key)).Status);
        foreach (var refused in new[] { expired.Key, revoked.Key, good.Key[..^3] + "abc", $"samplek_{new string('a', 16)}_{good.Key.Split('_', 3)[2]}" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(http, "identity.ping", new { }, refused)).Status);
        }

        var first = (DateTime)(await OwnerScalarAsync(db, $"select last_used_at from levee_api_key where id = '{good.Id}'"))!;
        await SendAsync(http, "identity.ping", new { }, good.Key);
        Assert.Equal(first, (DateTime)(await OwnerScalarAsync(db, $"select last_used_at from levee_api_key where id = '{good.Id}'"))!);
        await OwnerScalarAsync(db, $"update levee_api_key set last_used_at = now() - interval '2 hours' where id = '{good.Id}'");
        await SendAsync(http, "identity.ping", new { }, good.Key);
        Assert.True((DateTime)(await OwnerScalarAsync(db, $"select last_used_at from levee_api_key where id = '{good.Id}'"))! > first.AddMinutes(-1));

        // The app's role reaches the table through Levee's functions alone, and resolves no key outside Levee's key unit.
        await using var appRole = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(db.Owner) { Username = "app", Password = "app" }.ConnectionString);
        await appRole.OpenAsync(Ct);
        await using (var read = new NpgsqlCommand("select count(*) from levee_api_key", appRole))
        {
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => read.ExecuteScalarAsync(Ct))).SqlState);
        }
        await using (var resolve = new NpgsqlCommand($"select count(*) from levee_api_key_resolve('samplek_', '{good.Prefix}')", appRole))
        {
            Assert.Equal(0L, await resolve.ExecuteScalarAsync(Ct));
        }
    }

    [Fact]
    public async Task A_Host_with_no_sign_in_of_Levees_takes_keys_alone()
    {
        var db = await DatabaseAsync();
        await using var identityHost = await HostAsync(db);
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var issued = (await IssueAsync(identityHost, ada, "acme:live", "signed-in", "integration")).Value;

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        var server = new NpgsqlConnectionStringBuilder(postgres.Owner);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Postgres:Host"] = server.Host,
            ["Postgres:Port"] = server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Postgres:Database"] = db.Name,
            ["Postgres:RootCertificate"] = postgres.RootCertificate,
            ["Postgres:Logins:app:Username"] = "app",
            ["Postgres:Logins:app:Password"] = "app",
            ["Sample:BannedWords"] = "none",
        });
        builder.Services.AddSingleton(_ => LeveeDataSource.Create(builder.Configuration, builder.Environment, "app"));
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.CredentialLeads(Sample.Adapters.SampleCredentials.Leads));
        builder.Services.AddDbContext<Sample.Adapters.SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<Sample.Adapters.SampleDbContext>();
        builder.Services.AddSingleton<IAccessPolicy, IdentityAccess>();
        builder.Services.AddAuthentication(LeveeApiKeys.Scheme).AddLeveeApiKeys();
        await using var app = builder.Build();
        app.UseAuthentication();
        app.MapLeveeOperations(http => LeveeSignIn.Principal(http.User));
        await app.StartAsync(Ct);
        using var http = new HttpClient(app.GetTestServer().CreateHandler()) { BaseAddress = new Uri("https://localhost/") };

        Assert.Null(app.Services.GetService<Microsoft.AspNetCore.Identity.UserManager<Microsoft.AspNetCore.Identity.IdentityUser>>());
        Assert.Equal("Integration", (await SendAsync(http, "identity.whoami", new { }, issued.Key)).Body.GetProperty("kind").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(http, "identity.ping", new { }, issued.Key[..^3] + "abc")).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.ping", new { }, null)).Status);
    }

    [Fact]
    public async Task A_registered_clients_token_is_held_to_the_access_it_was_registered_for()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var platform = (await TokenAsync(http, ("grant_type", "client_credentials"), ("client_id", "backoffice"), ("client_secret", "backoffice-secret")))
            .GetProperty("access_token").GetString();

        Assert.Equal("Backoffice", (await SendAsync(http, "identity.whoami", new { }, platform)).Body.GetProperty("kind").GetString());
        var ungranted = await SendAsync(http, "identity.any_read", new { scope = "acme:live" }, platform);
        Assert.Equal((HttpStatusCode.Forbidden, LeveeErrors.AccessNotGranted), (ungranted.Status, Code(ungranted.Body)));
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> IntrospectAsync(HttpClient http, string client, string secret, string token)
    {
        using var response = await http.PostAsync("connect/introspect", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = client, ["client_secret"] = secret, ["token"] = token,
        }), Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text));
    }

    private static void Inactive((HttpStatusCode Status, JsonElement Body) answer) =>
        Assert.Equal([("active", "False")], answer.Body.EnumerateObject().Select(p => (p.Name, p.Value.ToString())));

    [Fact]
    public async Task A_resource_server_introspects_any_access_token_told_levees_claims_alone()
    {
        var db = await DatabaseAsync();
        var resource = $"rs-{Guid.CreateVersion7():N}";
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.ResourceServerAsync(source, resource, "rs-secret", Ct);
        }
        await using var app = await HostAsync(db);
        using var http = Client(app);
        await UserAsync(app, "di@example.test", "Correct-horse-4");
        var person = await SignInAsync(http, "di@example.test", "Correct-horse-4");
        var token = (await TokenAsync(http, ("grant_type", "client_credentials"), ("client_id", "acme-live"), ("client_secret", "acme-live-secret")))
            .GetProperty("access_token").GetString()!;

        var active = await IntrospectAsync(http, resource, "rs-secret", token);
        Assert.True(active.Body.GetProperty("active").GetBoolean(), active.Body.ToString());
        Assert.Equal(("acme-live", "client", "acme:live"), (active.Body.GetProperty("sub").GetString(), active.Body.GetProperty("levee_caller").GetString(),
            active.Body.GetProperty("levee_scope").GetString()));
        Assert.Equal(["integration", "signed-in"], active.Body.GetProperty("levee_access").EnumerateArray().Select(a => a.GetString()).Order(StringComparer.Ordinal));
        var personal = await IntrospectAsync(http, resource, "rs-secret", person.GetProperty("access_token").GetString()!);
        Assert.Equal("person", personal.Body.GetProperty("levee_caller").GetString());
        Assert.DoesNotContain(personal.Body.EnumerateObject(), p => p.Name.Contains("SecurityStamp", StringComparison.Ordinal));

        // A refresh token (one rolled over too), a token that doesn't verify, or a revoked one: active: false, and nothing else;
        // and introspecting a refresh token redeems nothing, so its session goes on.
        var rolled = await RefreshAsync(http, person);
        foreach (var inactive in new[] { person.GetProperty("refresh_token").GetString()!, rolled.GetProperty("refresh_token").GetString()!, "not-a-token", token[..^4] + "AAAA" })
        {
            Inactive(await IntrospectAsync(http, resource, "rs-secret", inactive));
        }
        Assert.True((await RefreshAsync(http, rolled)).TryGetProperty("access_token", out _));
        using (var revoke = await http.PostAsync("connect/revoke", new FormUrlEncodedContent(new Dictionary<string, string>
               {
                   ["client_id"] = "acme-live", ["client_secret"] = "acme-live-secret", ["token"] = token, ["token_type_hint"] = "access_token",
               }), Ct))
        {
            Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        }
        Inactive(await IntrospectAsync(http, resource, "rs-secret", token));
        // The Host's own validation is local: a revoked access token lasts out its lifetime there.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.whoami", new { }, token)).Status);

        // Only a resource server, by its own secret.
        Assert.Equal("unauthorized_client", (await IntrospectAsync(http, "web", "web-secret", token)).Body.GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await IntrospectAsync(http, resource, "wrong", token)).Status);
    }

    [Fact]
    public async Task A_resource_server_introspects_at_a_bounded_rate_counted_once_its_authenticated()
    {
        var db = await DatabaseAsync();
        var resource = $"rs-{Guid.CreateVersion7():N}";
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.ResourceServerAsync(source, resource, "rs-secret", Ct);
        }
        await using var app = await HostAsync(db);
        using var http = Client(app);

        for (var i = 0; i < 150; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await IntrospectAsync(http, resource, "wrong", "not-a-token")).Status);
        }
        Assert.Equal(HttpStatusCode.OK, (await IntrospectAsync(http, resource, "rs-secret", "not-a-token")).Status);
        // A burst of 100, then 50 a second: ten at a time outrun it, and it's answered 429 well before a few thousand.
        var limited = false;
        for (var round = 0; round < 300 && !limited; round++)
        {
            var statuses = await Task.WhenAll(Enumerable.Range(0, 10).Select(async _ => (await IntrospectAsync(http, resource, "rs-secret", "not-a-token")).Status));
            limited = statuses.Contains(HttpStatusCode.TooManyRequests);
        }
        Assert.True(limited);
    }

    private static async Task<JsonElement> DeviceAsync(HttpClient http, string client)
    {
        using var response = await http.PostAsync("connect/device", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = client, ["scope"] = "offline_access",
        }), Ct);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private static Task<JsonElement> PollAsync(HttpClient http, string client, JsonElement device) =>
        TokenAsync(http, ("grant_type", "urn:ietf:params:oauth:grant-type:device_code"), ("client_id", client),
            ("device_code", device.GetProperty("device_code").GetString()!));

    private static async Task<HttpResponseMessage> AnswerAsync(HttpClient http, string userCode, bool allow)
    {
        var page = await http.GetStringAsync($"Identity/Account/Device?user_code={Uri.EscapeDataString(userCode)}", Ct);
        Assert.Contains("Acme CLI", page, StringComparison.Ordinal);
        return await http.PostAsync("Identity/Account/Device", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["user_code"] = userCode, ["approve"] = allow ? "yes" : "no", ["__RequestVerificationToken"] = Antiforgery().Match(page).Groups[1].Value,
        }), Ct);
    }

    [Fact]
    public async Task A_device_is_signed_in_as_the_person_who_approves_it_until_its_refresh_token_is_revoked()
    {
        var db = await DatabaseAsync();
        var cli = $"cli-{Guid.CreateVersion7():N}";
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.DeviceClientAsync(source, cli, "Acme CLI", Ct);
        }
        await using var app = await HostAsync(db);
        using var device = Client(app);
        using var browser = Client(app);
        var id = await UserAsync(app, "eve@example.test", "Correct-horse-5");

        var asked = await DeviceAsync(device, cli);
        var userCode = asked.GetProperty("user_code").GetString()!;
        var resource = $"rs-{Guid.CreateVersion7():N}";
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.ResourceServerAsync(source, resource, "rs-secret", Ct);
        }
        // A device code isn't a token a resource server is shown, pending or not.
        Inactive(await IntrospectAsync(device, resource, "rs-secret", asked.GetProperty("device_code").GetString()!));
        Assert.EndsWith("/Identity/Account/Device", asked.GetProperty("verification_uri").GetString(), StringComparison.Ordinal);
        Assert.Equal("authorization_pending", (await PollAsync(device, cli, asked)).GetProperty("error").GetString());
        // No one signed in is sent to sign in, however the app signs people in, and back.
        using (var unsigned = await browser.GetAsync($"Identity/Account/Device?user_code={userCode}", Ct))
        {
            Assert.Equal("/Identity/Account/Login", new Uri(new Uri("https://localhost/"), unsigned.Headers.Location!).AbsolutePath);
        }
        await SignInAsync(browser, "eve@example.test", "Correct-horse-5");
        Assert.Contains("waiting for approval", await browser.GetStringAsync("Identity/Account/Device?user_code=000000000", Ct), StringComparison.Ordinal);

        using (var approved = await AnswerAsync(browser, userCode, allow: true))
        {
            Assert.Equal(HttpStatusCode.Redirect, approved.StatusCode);
        }
        var tokens = await PollAsync(device, cli, asked);
        var who = await SendAsync(device, "identity.whoami", new { }, tokens.GetProperty("access_token").GetString());
        Assert.Equal($"Person:{id}", $"{who.Body.GetProperty("kind")}:{who.Body.GetProperty("subject")}");

        // Its refresh token keeps it signed in until revoked, then at once no longer.
        var refreshed = await TokenAsync(device, ("grant_type", "refresh_token"), ("client_id", cli), ("refresh_token", tokens.GetProperty("refresh_token").GetString()!));
        Assert.True(refreshed.TryGetProperty("access_token", out _), refreshed.ToString());
        var latest = refreshed.GetProperty("refresh_token").GetString()!;
        using (var revoke = await device.PostAsync("connect/revoke", new FormUrlEncodedContent(new Dictionary<string, string>
               {
                   ["client_id"] = cli, ["token"] = latest, ["token_type_hint"] = "refresh_token",
               }), Ct))
        {
            Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        }
        Assert.Equal("invalid_grant", (await TokenAsync(device, ("grant_type", "refresh_token"), ("client_id", cli), ("refresh_token", latest)))
            .GetProperty("error").GetString());

        // A code answers once.
        Assert.Contains("waiting for approval", await browser.GetStringAsync($"Identity/Account/Device?user_code={userCode}", Ct), StringComparison.Ordinal);

        // A denied device gets nothing.
        var denied = await DeviceAsync(device, cli);
        using (await AnswerAsync(browser, denied.GetProperty("user_code").GetString()!, allow: false))
        {
        }
        Assert.Equal("access_denied", (await PollAsync(device, cli, denied)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Keys_asked_for_outside_a_scopes_write_or_from_a_kept_read_are_refused_with_what_to_do()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();

        var fromRead = await dispatcher.SendAsync(new IssueKeyFromRead("acme:live"), ada, Ct);
        var fromOutside = await dispatcher.SendAsync(new IssueKeyOutside("acme:live"), ada, Ct);
        var unscoped = await dispatcher.SendAsync(new IssueKeyUnscoped(), ada, Ct);
        var cached = await dispatcher.SendAsync(new ListKeysCached("acme:live"), ada, Ct);
        using var scope = app.Services.CreateScope();
        var outside = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scope.ServiceProvider.GetRequiredService<IApiKeys>().IssueAsync(Guid.CreateVersion7(), ["keys"], null, Ct));

        Assert.Equal(ApiKeyChecks.OutsideScope.Format("identity.keys_issue_from_read", "issue an API key", "without declaring a write",
            "issue and revoke keys in a scope's write (IScopedOperation or CallerScoped, Effects.Write)"), fromRead.Value);
        Assert.Equal(ApiKeyChecks.OutsideScope.Format("identity.keys_issue_outside", "issue an API key", "without declaring a write",
            "issue and revoke keys in a scope's write (IScopedOperation or CallerScoped, Effects.Write)"), fromOutside.Value);
        Assert.Equal(ApiKeyChecks.OutsideScope.Format("identity.keys_issue_unscoped", "issue an API key", "in no scope",
            "issue and revoke keys in a scope's write (IScopedOperation or CallerScoped, Effects.Write)"), unscoped.Value);
        Assert.Equal(ApiKeyChecks.ListCached.Format("identity.keys_list_cached"), cached.Value);
        Assert.Equal(ApiKeyChecks.OutsideHandler.Format("issue an API key"), outside.Message);
        // Nothing was issued by any of them.
        Assert.Equal(0L, await OwnerScalarAsync(db, "select count(*) from levee_api_key"));
    }

    [Fact]
    public async Task A_guessed_device_code_past_its_tries_is_never_looked_up_and_each_person_has_their_own()
    {
        var db = await DatabaseAsync();
        // Each user code OpenIddict sets out to read, before anything of its own could refuse it.
        var lookups = 0;
        await using var app = await HostAsync(db, services: services => services.AddOpenIddict().AddServer(o =>
            o.AddEventHandler<OpenIddict.Server.OpenIddictServerEvents.ValidateTokenContext>(handler => handler.UseInlineHandler(context =>
            {
                if (context.EndpointType == OpenIddict.Server.OpenIddictServerEndpointType.EndUserVerification)
                {
                    Interlocked.Increment(ref lookups);
                }
                return ValueTask.CompletedTask;
            }).SetOrder(int.MinValue))));
        using var guesser = Client(app);
        using var neighbour = Client(app);
        await UserAsync(app, "hal@example.test", "Correct-horse-10");
        await UserAsync(app, "ida@example.test", "Correct-horse-11");
        await SignInAsync(guesser, "hal@example.test", "Correct-horse-10");
        await SignInAsync(neighbour, "ida@example.test", "Correct-horse-11");

        var pages = new List<string>();
        for (var i = 0; i < 12; i++)
        {
            pages.Add(await guesser.GetStringAsync($"Identity/Account/Device?user_code=00000{i:0000}", Ct));
        }
        var looked = lookups;
        var page = await guesser.GetStringAsync("Identity/Account/Device", Ct);
        using var posted = await guesser.PostAsync("Identity/Account/Device", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["user_code"] = "000009999", ["approve"] = "yes", ["__RequestVerificationToken"] = Antiforgery().Match(page).Groups[1].Value,
        }), Ct);
        var postedLooked = lookups;
        var theirs = await neighbour.GetStringAsync("Identity/Account/Device?user_code=000001234", Ct);

        Assert.Equal(10, looked);
        Assert.Contains("Too many tries", pages[^1], StringComparison.Ordinal);
        Assert.Equal(10, postedLooked);
        Assert.Contains("waiting for approval", theirs, StringComparison.Ordinal);
        Assert.Equal(11, lookups);
    }

    [Fact]
    public async Task A_device_signs_a_person_in_through_levee_clients_device_side()
    {
        var db = await DatabaseAsync();
        var cli = $"cli-{Guid.CreateVersion7():N}";
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.DeviceClientAsync(source, cli, "Acme CLI", Ct);
        }
        await using var app = await HostAsync(db);
        using var browser = Client(app);
        var id = await UserAsync(app, "jo@example.test", "Correct-horse-12");
        await SignInAsync(browser, "jo@example.test", "Correct-horse-12");
        using var device = new Levee.Client.LeveeDeviceSignIn(new Uri("https://localhost/"), cli, app.GetTestServer().CreateHandler());

        var code = (await device.StartAsync(Ct)).Value;
        var waiting = device.WaitAsync(code, Ct);
        using (var approved = await AnswerAsync(browser, code.UserCode, allow: true))
        {
            Assert.Equal(HttpStatusCode.Redirect, approved.StatusCode);
        }
        var tokens = (await waiting).Value;
        var refreshed = await device.RefreshAsync(tokens.RefreshToken!, Ct);

        Assert.EndsWith("/Identity/Account/Device", code.VerificationUri.ToString(), StringComparison.Ordinal);
        var who = await SendAsync(Client(app), "identity.whoami", new { }, refreshed.Value.AccessToken);
        Assert.Equal($"Person:{id}", $"{who.Body.GetProperty("kind")}:{who.Body.GetProperty("subject")}");
    }
}
