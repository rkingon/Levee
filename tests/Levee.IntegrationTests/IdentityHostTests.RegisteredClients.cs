using System.Net;
using System.Text.Json;
using Levee.ApiAccess;
using Levee.EntityFrameworkCore;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// Clients a scope registers (<see cref="IRegisteredClients"/>), over HTTP, against Postgres as the least-privilege roles: issued
/// in the scope's write, pending until their first token, the provider's copy made then; their tokens read against the row as
/// they're used, so a revoke stops them at once; and the app's admission asked for each token in the client's own scope.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static async Task<IssuedProbeClient> RegisterAsync(WebApplication app, Principal issuer, string scope, params string[] access)
    {
        var issued = await app.Services.GetRequiredService<Dispatcher>().SendAsync(new IssueProbeClient(Guid.CreateVersion7(), scope, access), issuer, Ct);
        Assert.True(issued.IsSuccess, issued.Error?.Message);
        return issued.Value;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> ClientTokenAsync(HttpClient http, string client, string secret, string grant = "client_credentials",
        string endpoint = "connect/token")
    {
        using var response = await http.PostAsync(endpoint, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = grant, ["client_id"] = client, ["client_secret"] = secret, ["token"] = "not-a-token",
        }), Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text));
    }

    private static string ErrorOf(JsonElement body) => body.GetProperty("error").GetString()!;

    private static async Task<ProbeClient> ListedAsync(WebApplication app, Principal issuer, string scope, string client) =>
        (await app.Services.GetRequiredService<Dispatcher>().SendAsync(new ListProbeClients(scope), issuer, Ct)).Value.Single(c => c.ClientId == client);

    private static async Task<string?> CopyAsync(Database db, string client) =>
        await OwnerScalarAsync(db, $"select \"Properties\" || ' ' || \"Permissions\" from identity.\"OpenIddictApplications\" where \"ClientId\" = '{client}'") as string;

    [Fact]
    public async Task A_registered_client_is_pending_until_its_first_token_then_its_scopes_caller_held_to_its_access_and_scope_key()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var issued = await RegisterAsync(app, ada, "acme:live", "signed-in", "integration");
        var test = await RegisterAsync(app, ada, "acme:test", "anywhere");

        Assert.StartsWith("sample_", issued.ClientId, StringComparison.Ordinal);
        Assert.Equal(ProbeClientState.Pending, (await ListedAsync(app, ada, "acme:live", issued.ClientId)).State);
        // A wrong secret is refused before anything is handed to the provider.
        Assert.Equal((HttpStatusCode.Unauthorized, "invalid_client"), Pair(await ClientTokenAsync(http, issued.ClientId, issued.Secret[..^2] + "zz")));
        Assert.Null(await CopyAsync(db, issued.ClientId));
        Assert.Equal(ProbeClientState.Pending, (await ListedAsync(app, ada, "acme:live", issued.ClientId)).State);

        var first = await ClientTokenAsync(http, issued.ClientId, issued.Secret);
        Assert.Equal(HttpStatusCode.OK, first.Status);
        var token = first.Body.GetProperty("access_token").GetString();
        var activated = await ListedAsync(app, ada, "acme:live", issued.ClientId);
        Assert.Equal(ProbeClientState.Active, activated.State);
        // The provider's copy is marked with its row, and is permitted the token endpoint by client credentials alone.
        var copy = await CopyAsync(db, issued.ClientId);
        Assert.Contains(issued.Id.ToString(), copy, StringComparison.Ordinal);
        Assert.DoesNotContain("revocation", copy, StringComparison.Ordinal);

        var who = await SendAsync(http, "identity.whoami", new { }, token);
        Assert.Equal($"Integration:{issued.ClientId}:acme:live", $"{who.Body.GetProperty("kind")}:{who.Body.GetProperty("subject")}:{who.Body.GetProperty("scope")}");
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.tenant_read", new { scope = "acme:live" }, token)).Status);
        var ungranted = await SendAsync(http, "identity.any_read", new { scope = "acme:live" }, token);
        Assert.Equal((HttpStatusCode.Forbidden, LeveeErrors.AccessNotGranted), (ungranted.Status, Code(ungranted.Body)));
        // Bound to its scope key whole: a test-mode client reaches its own mode alone, the policy granting it anywhere.
        var testToken = (await ClientTokenAsync(http, test.ClientId, test.Secret)).Body.GetProperty("access_token").GetString();
        var live = await SendAsync(http, "identity.any_read", new { scope = "acme:live" }, testToken);
        Assert.Equal((HttpStatusCode.Forbidden, LeveeErrors.ScopeViolation), (live.Status, Code(live.Body)));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.any_read", new { scope = "acme:test" }, testToken)).Status);

        // Another token keeps when it was first activated; the row keeps the secret's SHA-256 alone; a repeat of the write conflicts.
        Assert.Equal(HttpStatusCode.OK, (await ClientTokenAsync(http, issued.ClientId, issued.Secret)).Status);
        Assert.Equal(activated.ActivatedAt, (await ListedAsync(app, ada, "acme:live", issued.ClientId)).ActivatedAt);
        Assert.Equal(true, await OwnerScalarAsync(db, $"select hash = sha256(convert_to('{issued.Secret}', 'UTF8')) from levee_registered_client where id = '{issued.Id}'"));
        var repeat = await app.Services.GetRequiredService<Dispatcher>().SendAsync(new IssueProbeClient(issued.Id, "acme:live", ["integration"]), ada, Ct);
        Assert.Equal(LeveeErrors.Conflict, repeat.Error?.Code);
    }

    private static (HttpStatusCode, string) Pair((HttpStatusCode Status, JsonElement Body) answer) => (answer.Status, ErrorOf(answer.Body));

    [Fact]
    public async Task A_revoked_client_gets_no_token_and_every_token_it_holds_stops_at_once_at_the_host_and_introspection()
    {
        var db = await DatabaseAsync();
        var resource = $"rs-{Guid.CreateVersion7():N}";
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.ResourceServerAsync(source, resource, "rs-secret", Ct);
        }
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var issued = await RegisterAsync(app, ada, "acme:live", "signed-in", "integration");
        var never = await RegisterAsync(app, ada, "acme:live", "integration");
        var token = (await ClientTokenAsync(http, issued.ClientId, issued.Secret)).Body.GetProperty("access_token").GetString()!;
        Assert.True((await IntrospectAsync(http, resource, "rs-secret", token)).Body.GetProperty("active").GetBoolean());

        Assert.True((await dispatcher.SendAsync(new RevokeProbeClient(issued.Id, "acme:live"), ada, Ct)).Value);
        Assert.True((await dispatcher.SendAsync(new RevokeProbeClient(never.Id, "acme:live"), ada, Ct)).Value);
        Assert.False((await dispatcher.SendAsync(new RevokeProbeClient(never.Id, "acme:live"), ada, Ct)).Value);

        // The token minted before is refused on its next use, as anyone's call too, never answered as no one's.
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(http, "identity.whoami", new { }, token)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(http, "identity.ping", new { }, token)).Status);
        Inactive(await IntrospectAsync(http, resource, "rs-secret", token));
        // Its copy is still the provider's, and authenticates nowhere; one revoked before its first token never had one.
        Assert.NotNull(await CopyAsync(db, issued.ClientId));
        Assert.Equal((HttpStatusCode.Unauthorized, "invalid_client"), Pair(await ClientTokenAsync(http, issued.ClientId, issued.Secret)));
        Assert.Equal((HttpStatusCode.Unauthorized, "invalid_client"), Pair(await ClientTokenAsync(http, issued.ClientId, issued.Secret, endpoint: "connect/revoke")));
        Assert.Equal((HttpStatusCode.Unauthorized, "invalid_client"), Pair(await ClientTokenAsync(http, never.ClientId, never.Secret)));
        Assert.Null(await CopyAsync(db, never.ClientId));
        Assert.Equal(ProbeClientState.Revoked, (await ListedAsync(app, ada, "acme:live", never.ClientId)).State);
        Assert.Null((await ListedAsync(app, ada, "acme:live", never.ClientId)).ActivatedAt);
        // The Tool's clients' tokens carry no row, and are validated as they were.
        var tool = (await TokenAsync(http, ("grant_type", "client_credentials"), ("client_id", "acme-live"), ("client_secret", "acme-live-secret"))).GetProperty("access_token").GetString();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.whoami", new { }, tool)).Status);
    }

    [Fact]
    public async Task A_client_is_whatever_its_scopes_write_left_and_only_its_own_row_hands_it_to_the_provider()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();

        // A write rolled back leaves no client anywhere.
        var failed = Guid.CreateVersion7();
        Assert.Equal("probe.failed", (await dispatcher.SendAsync(new IssueProbeClientThenFail(failed, "acme:live"), ada, Ct)).Error?.Code);
        Assert.Equal(0L, await OwnerScalarAsync(db, $"select count(*) from levee_registered_client where id = '{failed}'"));

        // Two first requests at once: one copy, both issued a token.
        var raced = await RegisterAsync(app, ada, "acme:live", "integration");
        var both = await Task.WhenAll(ClientTokenAsync(http, raced.ClientId, raced.Secret), ClientTokenAsync(http, raced.ClientId, raced.Secret));
        Assert.All(both, answer => Assert.Equal(HttpStatusCode.OK, answer.Status));
        Assert.Equal(1L, await OwnerScalarAsync(db, $"select count(*) from identity.\"OpenIddictApplications\" where \"ClientId\" = '{raced.ClientId}'"));

        // The Tool never makes a scope's client its own, before its first token or after.
        var taken = await RegisterAsync(app, ada, "acme:live", "integration");
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            foreach (var id in new[] { taken.ClientId, raced.ClientId })
            {
                var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => LeveeIdentitySetup.ScopedClientAsync(source, id, "other", "acme:live", ["anywhere"], Ct));
                Assert.Equal(IdentitySetupChecks.ClientRegistered.Format(id), refused.Message);
            }
        }
        // A copy that isn't this row's (an application made under the same id some other way) is never taken as its own.
        await using (var provider = app.Services.CreateAsyncScope())
        {
            await provider.ServiceProvider.GetRequiredService<OpenIddict.Abstractions.IOpenIddictApplicationManager>().CreateAsync(new OpenIddict.Abstractions.OpenIddictApplicationDescriptor
            {
                ClientId = taken.ClientId, ClientSecret = taken.Secret, ClientType = "confidential",
                Permissions = { "ept:token", "gt:client_credentials" },
            }, Ct);
        }
        Assert.Equal((HttpStatusCode.Unauthorized, "invalid_client"), Pair(await ClientTokenAsync(http, taken.ClientId, taken.Secret)));
        Assert.Equal(ProbeClientState.Pending, (await ListedAsync(app, ada, "acme:live", taken.ClientId)).State);
        // A Tool's client whose id merely looks like a scope's has no row and no mark: it's the Tool's, as it was.
        var lookalike = "sample_" + new string('a', 16);
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.ScopedClientAsync(source, lookalike, "lookalike-secret", "acme:live", ["integration"], Ct);
        }
        Assert.Equal(HttpStatusCode.OK, (await ClientTokenAsync(http, lookalike, "lookalike-secret")).Status);

        // A revoke holding the row as the client's first token is activated: the activation waits for it, and finds nothing.
        var held = await RegisterAsync(app, ada, "acme:live", "integration");
        await using (var revoking = new NpgsqlConnection(db.Owner))
        {
            await revoking.OpenAsync(Ct);
            await using var transaction = await revoking.BeginTransactionAsync(Ct);
            await using (var revoke = new NpgsqlCommand($"update levee_registered_client set revoked_at = now() where id = '{held.Id}'", revoking, transaction))
            {
                await revoke.ExecuteNonQueryAsync(Ct);
            }
            var asking = ClientTokenAsync(http, held.ClientId, held.Secret);
            while (!asking.IsCompleted && (long)(await OwnerScalarAsync(db,
                "select count(*) from pg_stat_activity where datname = current_database() and wait_event_type = 'Lock'"))! == 0)
            {
                await Task.Delay(20, Ct);
            }
            Assert.False(asking.IsCompleted);
            await transaction.CommitAsync(Ct);
            Assert.Equal((HttpStatusCode.Unauthorized, "invalid_client"), Pair(await asking));
        }
        Assert.Null((await ListedAsync(app, ada, "acme:live", held.ClientId)).ActivatedAt);

        // The app's role reaches the table through Levee's functions alone, and reads no client outside Levee's clients unit.
        await using var appRole = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(db.Owner) { Username = "app", Password = "app" }.ConnectionString);
        await appRole.OpenAsync(Ct);
        await using (var read = new NpgsqlCommand("select count(*) from levee_registered_client", appRole))
        {
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => read.ExecuteScalarAsync(Ct))).SqlState);
        }
        await using (var resolve = new NpgsqlCommand($"select count(*) from levee_registered_client_resolve('{raced.ClientId}')", appRole))
        {
            Assert.Equal(0L, await resolve.ExecuteScalarAsync(Ct));
        }
        await using (var activate = new NpgsqlCommand($"select count(*) from levee_registered_client_activate('{taken.ClientId}')", appRole))
        {
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => activate.ExecuteScalarAsync(Ct))).SqlState);
        }
    }

    [Fact]
    public async Task A_client_is_registered_only_what_its_issuer_holds_and_only_in_a_scopes_write()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var send = (string scope, string[] access) => dispatcher.SendAsync(new IssueProbeClient(Guid.CreateVersion7(), scope, access), ada, Ct);

        Assert.Equal(LeveeErrors.AccessBeyondIssuer, (await send("acme:live", ["member.admin"])).Error?.Code);
        Assert.Equal(LeveeErrors.AccessUnknown, (await send("acme:live", ["no-such-access"])).Error?.Code);
        // A key that may register clients registers only what it holds itself.
        var key = (await IssueAsync(app, ada, "acme:live", "keys", "integration")).Value;
        var beyond = await SendAsync(http, "identity.clients_issue", new { id = Guid.CreateVersion7(), scope = "acme:live", access = new[] { "anywhere" } }, key.Key);
        var within = await SendAsync(http, "identity.clients_issue", new { id = Guid.CreateVersion7(), scope = "acme:live", access = new[] { "integration" } }, key.Key);
        Assert.Equal((HttpStatusCode.Forbidden, LeveeErrors.AccessBeyondIssuer), (beyond.Status, Code(beyond.Body)));
        Assert.Equal(HttpStatusCode.OK, within.Status);

        const string Registered = "select count(*) from levee_registered_client";
        var before = await OwnerScalarAsync(db, Registered);
        var fromRead = await dispatcher.SendAsync(new IssueClientFromRead("acme:live"), ada, Ct);
        var fromOutside = await dispatcher.SendAsync(new IssueClientOutside("acme:live"), ada, Ct);
        var unscoped = await dispatcher.SendAsync(new IssueClientUnscoped(), ada, Ct);
        var cached = await dispatcher.SendAsync(new ListClientsCached("acme:live"), ada, Ct);
        await using var scope = app.Services.CreateAsyncScope();
        var outside = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scope.ServiceProvider.GetRequiredService<IRegisteredClients>().IssueAsync(Guid.CreateVersion7(), ["keys"], Ct));

        foreach (var (name, refused) in new[] { ("identity.clients_issue_from_read", fromRead), ("identity.clients_issue_outside", fromOutside) })
        {
            Assert.Equal(RegisteredClientChecks.OutsideScope.Format(name, "register a client", "without declaring a write",
                "register, hand over, change and revoke clients in a scope's write (IScopedOperation or CallerScoped, Effects.Write), or an organization's in its member's write at its level (Level = ScopeLevel.Parent, IParentScopedOperation)"), refused.Value);
        }
        Assert.Equal(RegisteredClientChecks.OutsideScope.Format("identity.clients_issue_unscoped", "register a client", "in no scope",
            "register, hand over, change and revoke clients in a scope's write (IScopedOperation or CallerScoped, Effects.Write), or an organization's in its member's write at its level (Level = ScopeLevel.Parent, IParentScopedOperation)"), unscoped.Value);
        Assert.Equal(RegisteredClientChecks.ListCached.Format("identity.clients_list_cached"), cached.Value);
        Assert.Equal(RegisteredClientChecks.OutsideHandler.Format("register a client"), outside.Message);
        // Nothing was registered by any of them.
        Assert.Equal(before, await OwnerScalarAsync(db, Registered));
    }

    private static async Task StandingAsync(Database db, string partition, bool suspended) =>
        await OwnerScalarAsync(db, $"""
            select set_config('levee.platform', 'on', false);
            insert into standing (partition, suspended) values ('{partition}', {suspended}) on conflict (partition) do update set suspended = excluded.suspended;
            """);

    [Fact]
    public async Task The_apps_admission_decides_each_token_in_the_clients_own_scope_and_a_refused_client_stays_pending()
    {
        var db = await DatabaseAsync();
        await OwnerScalarAsync(db, $"""
            create table standing (partition text primary key, suspended boolean not null);
            {LeveeSchema.PartitionIsolation("standing", "partition")}
            {LeveeSchema.Grants("app")}
            """);
        await using var app = await HostAsync(db, m => m.Passwords().AdmitsClients(a => new AdmitProbeClient(a.ScopeKey, a.Client)));
        using var http = Client(app);
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        await OwnerOfAsync(db, "globex");
        var acme = await RegisterAsync(app, ada, "acme:live", "integration");
        var later = await RegisterAsync(app, ada, "acme:live", "integration");
        var test = await RegisterAsync(app, ada, "acme:test", "integration");
        await StandingAsync(db, "globex", suspended: true);

        // Another partition's standing is no one else's: read as the app's role in the client's own scope.
        Assert.Equal(HttpStatusCode.OK, (await ClientTokenAsync(http, acme.ClientId, acme.Secret)).Status);
        Assert.Contains($"{acme.ClientId}@acme:live", Admitting.Asked);
        Assert.Equal((HttpStatusCode.BadRequest, "unauthorized_client"), Pair(await ClientTokenAsync(http, test.ClientId, test.Secret)));

        await StandingAsync(db, "acme", suspended: true);
        Assert.Equal((HttpStatusCode.BadRequest, "unauthorized_client"), Pair(await ClientTokenAsync(http, acme.ClientId, acme.Secret)));
        Assert.Equal((HttpStatusCode.BadRequest, "unauthorized_client"), Pair(await ClientTokenAsync(http, later.ClientId, later.Secret)));
        Assert.Equal(ProbeClientState.Pending, (await ListedAsync(app, ada, "acme:live", later.ClientId)).State);
        // The Tool's scoped client is asked too; the platform's own isn't.
        Assert.Equal("unauthorized_client", (await TokenAsync(http, ("grant_type", "client_credentials"), ("client_id", "acme-live"), ("client_secret", "acme-live-secret")))
            .GetProperty("error").GetString());
        Assert.True((await TokenAsync(http, ("grant_type", "client_credentials"), ("client_id", "backoffice"), ("client_secret", "backoffice-secret")))
            .TryGetProperty("access_token", out _));

        await StandingAsync(db, "acme", suspended: false);
        Admitting.FailingOnce["acme:live"] = true;
        Assert.Equal((HttpStatusCode.BadRequest, "temporarily_unavailable"), Pair(await ClientTokenAsync(http, later.ClientId, later.Secret)));
        Assert.Equal(HttpStatusCode.OK, (await ClientTokenAsync(http, later.ClientId, later.Secret)).Status);
        Assert.Equal(ProbeClientState.Active, (await ListedAsync(app, ada, "acme:live", later.ClientId)).State);

        // A revoke that commits after the client is read and before it's activated: the activation finds nothing, and no token.
        var racing = await RegisterAsync(app, ada, "acme:live", "integration");
        Admitting.RevokedWhileAdmitting[racing.ClientId] = db.Owner;
        Assert.Equal((HttpStatusCode.Unauthorized, "invalid_client"), Pair(await ClientTokenAsync(http, racing.ClientId, racing.Secret)));
        Assert.Null((await ListedAsync(app, ada, "acme:live", racing.ClientId)).ActivatedAt);
    }

    [Fact]
    public async Task An_admission_not_declared_as_sign_in_asks_it_refuses_to_start()
    {
        var db = await DatabaseAsync();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, m => m.Passwords().AdmitsClients(a => new AdmitByWriting(a.ScopeKey))));

        Assert.Equal(SignInChecks.OperationMisdeclared.Format("AdmitByWriting", "AdmitsClients", "an internal read in the client's scope, an IScopedOperation, never [Cached]"),
            refused.Message);
    }

    [Fact]
    public async Task A_stream_a_registered_client_opened_ends_once_the_client_is_revoked()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        var options = app.Services.GetRequiredService<LeveeOptions>();
        options.SubscriptionKeepAlive = TimeSpan.FromMilliseconds(40);
        options.SubscriptionRecheck = TimeSpan.FromMilliseconds(150);
        using var http = Client(app);
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var issued = await RegisterAsync(app, ada, "acme:live", "integration");
        var token = (await ClientTokenAsync(http, issued.ClientId, issued.Secret)).Body.GetProperty("access_token").GetString();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        using var request = new HttpRequestMessage(HttpMethod.Get, "ops/identity.tenant_watch/events?input=" + Uri.EscapeDataString("{\"scope\":\"acme:live\"}"));
        request.Headers.Authorization = new("Bearer", token);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        var said = new List<string>();
        var revoked = false;
        string? line;
        while ((line = await reader.ReadLineAsync(timeout.Token)) is not null)
        {
            said.Add(line);
            // Revoked once the item is read: revoked on the opening keepalive, a first item slower than the recheck is rightly never sent.
            if (line.StartsWith("data: 1", StringComparison.Ordinal) && !revoked)
            {
                revoked = (await app.Services.GetRequiredService<Dispatcher>().SendAsync(new RevokeProbeClient(issued.Id, "acme:live"), ada, Ct)).Value;
            }
        }

        Assert.Contains(said, l => l.StartsWith("data: 1", StringComparison.Ordinal));
        Assert.Contains(said, l => l.Contains("\"code\":\"unauthenticated\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Where_no_client_store_is_composed_a_registered_copy_is_no_ones_and_its_token_isnt_live_while_a_Tools_client_still_gets_one()
    {
        var db = await DatabaseAsync();
        // API access's store, there until the test takes it away: Identity reads registered clients through Levee's core alone.
        var composed = true;
        await using var app = await HostAsync(db, services: s =>
        {
            s.RemoveAll<IRegisteredClientStore>();
            s.AddScoped<IRegisteredClientStore>(sp => composed ? new PostgresRegisteredClientStore(sp.GetRequiredService<DbContext>()) : null!);
        });
        using var http = Client(app);
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var issued = await RegisterAsync(app, ada, "acme:live", "signed-in", "integration");
        var token = (await ClientTokenAsync(http, issued.ClientId, issued.Secret)).Body.GetProperty("access_token").GetString();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.whoami", new { }, token)).Status);
        await using var source = NpgsqlDataSource.Create(db.Owner);
        await LeveeIdentitySetup.ScopedClientAsync(source, "acme-tool", "acme-tool-secret", "acme:live", ["signed-in", "integration"], Ct);

        composed = false;

        Assert.Equal((HttpStatusCode.Unauthorized, "invalid_client"), Pair(await ClientTokenAsync(http, issued.ClientId, issued.Secret)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(http, "identity.whoami", new { }, token)).Status);
        var tools = await ScopedTokenAsync(http, "acme-tool", "acme-tool-secret", "signed-in integration");
        Assert.Equal(HttpStatusCode.OK, tools.Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.whoami", new { }, tools.Body.GetProperty("access_token").GetString())).Status);
    }
}
