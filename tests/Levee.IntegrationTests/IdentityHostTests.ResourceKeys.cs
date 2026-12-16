using System.Net;
using Levee.EntityFrameworkCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A key issued for one of a scope's holders (a source, an agent), over HTTP, against Postgres as the app's role: its caller is that
/// holder, kept to its own rows and keys, issued only by its manager or itself, and a key of the scope's own is what it was.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static async Task<IssuedProbeKey> IssueForAsync(WebApplication app, Principal issuer, string scope, string holder, params string[] access)
    {
        var issued = await app.Services.GetRequiredService<Dispatcher>().SendAsync(new IssueHolderKey(Guid.CreateVersion7(), scope, holder, access), issuer, Ct);
        Assert.True(issued.IsSuccess, issued.IsSuccess ? null : issued.Error.Message);
        return issued.Value;
    }

    private static async Task<string> NotesAsync(HttpClient http, string key)
    {
        var read = await SendAsync(http, "identity.held_notes", new { scope = "acme:live" }, key);
        Assert.Equal(HttpStatusCode.OK, read.Status);
        return read.Body.GetString()!;
    }

    [Fact]
    public async Task A_key_issued_for_a_holder_calls_as_that_holder_and_reaches_its_own_rows_alone()
    {
        var db = await DatabaseAsync();
        await PostgresFixture.ExecuteOnAsync(db.Owner, EfHeldNotes.Sql);
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var one = await IssueForAsync(app, ada, "acme:live", "agent:1", "integration", "signed-in");
        var two = await IssueForAsync(app, ada, "acme:live", "agent:2", "integration");
        var source = await IssueForAsync(app, ada, "acme:live", "source/abc", "integration");
        var scopes = (await IssueAsync(app, ada, "acme:live", "integration", "signed-in")).Value;

        // The caller is the scope's client, named by the key's public id as any key is, holding the holder it was issued for.
        var who = await SendAsync(http, "identity.whoami", new { }, one.Key);
        Assert.Equal($"Integration:{one.Prefix}:acme:live:agent:1",
            $"{who.Body.GetProperty("kind")}:{who.Body.GetProperty("subject")}:{who.Body.GetProperty("scope")}:{who.Body.GetProperty("holder")}");
        var its = await SendAsync(http, "identity.whoami", new { }, scopes.Key);
        Assert.Equal($"Integration:{scopes.Prefix}:acme:live:", $"{its.Body.GetProperty("kind")}:{its.Body.GetProperty("subject")}:{its.Body.GetProperty("scope")}:{its.Body.GetProperty("holder")}");

        // Each writes as its holder, which Levee carries, never one its input names: the source's own name is its, a sibling's refused.
        Assert.Equal("agent:1", (await SendAsync(http, "identity.held_note", new { scope = "acme:live", body = "a1" }, one.Key)).Body.GetString());
        Assert.Equal("agent:2", (await SendAsync(http, "identity.held_note", new { scope = "acme:live", body = "a2" }, two.Key)).Body.GetString());
        Assert.Equal("source/abc", (await SendAsync(http, "identity.held_note", new { scope = "acme:live", body = "s1" }, source.Key)).Body.GetString());
        Assert.Equal("none", (await SendAsync(http, "identity.held_note", new { scope = "acme:live", body = "p" }, scopes.Key)).Body.GetString());
        var posing = await SendAsync(http, "identity.held_note", new { scope = "acme:live", body = "s2", source = "source/xyz" }, source.Key);
        Assert.Equal((HttpStatusCode.Forbidden, LeveeErrors.ScopeViolation), (posing.Status, Code(posing.Body)));

        Assert.Equal("a1,p", await NotesAsync(http, one.Key));
        Assert.Equal("a2,p", await NotesAsync(http, two.Key));
        Assert.Equal("p,s1", await NotesAsync(http, source.Key));
        Assert.Equal("p", await NotesAsync(http, scopes.Key));
        // A second key for the same holder is the same holder: another subject, the same rows.
        var again = await IssueForAsync(app, ada, "acme:live", "agent:1", "integration");
        Assert.Equal("a1,p", await NotesAsync(http, again.Key));

        // Another tenant, another mode, every holder's rows: none is its holder's place; a word it wasn't issued, its credential's refusal.
        var elsewhere = await SendAsync(http, "identity.tenant_read", new { scope = "globex:live" }, one.Key);
        var otherMode = await SendAsync(http, "identity.tenant_read", new { scope = "acme:test" }, one.Key);
        var every = await SendAsync(http, "identity.keys_list_every", new { scope = "acme:live" }, one.Key);
        var unissued = await SendAsync(http, "identity.any_read", new { scope = "acme:live" }, one.Key);
        Assert.Equal(LeveeErrors.HolderElsewhere, Code(elsewhere.Body));
        Assert.Equal(LeveeErrors.HolderElsewhere, Code(otherMode.Body));
        Assert.Equal(LeveeErrors.HolderElsewhere, Code(every.Body));
        Assert.Equal(LeveeErrors.AccessNotGranted, Code(unissued.Body));
        Assert.Equal("agent:1", await OwnerScalarAsync(db, $"select holder from levee_api_key where id = '{one.Id}'"));
        Assert.Equal(DBNull.Value, await OwnerScalarAsync(db, $"select holder from levee_api_key where id = '{scopes.Id}'"));
    }

    [Fact]
    public async Task A_holders_key_manages_its_own_keys_alone_and_is_issued_by_its_manager_or_itself()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var one = await IssueForAsync(app, ada, "acme:live", "agent:1", "integration", "keys", "signed-in");
        var two = await IssueForAsync(app, ada, "acme:live", "agent:2", "integration", "signed-in");
        var scopes = (await IssueAsync(app, ada, "acme:live", "integration", "keys")).Value;

        // Issued for itself, within its own words, from a write that reaches its own holder alone.
        var own = await SendAsync(http, "identity.keys_issue_own", new { id = Guid.CreateVersion7(), scope = "acme:live", holder = "agent:1", access = new[] { "integration", "signed-in" } }, one.Key);
        Assert.Equal(HttpStatusCode.OK, own.Status);
        Assert.Equal("agent:1", (await SendAsync(http, "identity.whoami", new { }, own.Body.GetProperty("key").GetString()!)).Body.GetProperty("holder").GetString());
        // Never a sibling's, a key of the scope's own, a client, a word it doesn't hold, or from a write reaching every holder.
        foreach (var (operation, input, code) in new (string, object, string)[]
        {
            ("identity.keys_issue_own", new { id = Guid.CreateVersion7(), scope = "acme:live", holder = "agent:2", access = new[] { "integration" } }, LeveeErrors.HolderElsewhere),
            ("identity.keys_issue", new { id = Guid.CreateVersion7(), scope = "acme:live", access = new[] { "integration" } }, LeveeErrors.HolderElsewhere),
            ("identity.clients_issue", new { id = Guid.CreateVersion7(), scope = "acme:live", access = new[] { "integration" } }, LeveeErrors.HolderElsewhere),
            ("identity.keys_issue_own", new { id = Guid.CreateVersion7(), scope = "acme:live", holder = "agent:1", access = new[] { "anywhere" } }, LeveeErrors.AccessBeyondIssuer),
            ("identity.keys_issue_for", new { id = Guid.CreateVersion7(), scope = "acme:live", holder = "agent:1", access = new[] { "integration" } }, LeveeErrors.HolderElsewhere),
        })
        {
            var refused = await SendAsync(http, operation, input, one.Key);
            Assert.True(refused.Status == HttpStatusCode.Forbidden && Code(refused.Body) == code, $"{operation}: {refused.Status} {refused.Body}");
        }
        // A member issues a holder's key from the write that manages every holder's, never from one reaching none of them.
        var unheld = await dispatcher.SendAsync(new IssueOwnHolderKey(Guid.CreateVersion7(), "acme:live", "agent:1", ["integration"]), ada, Ct);
        Assert.Equal(LeveeErrors.HolderElsewhere, unheld.Error?.Code);
        var client = await dispatcher.SendAsync(new IssueProbeClient(Guid.CreateVersion7(), "acme:live", ["integration"]), ada, Ct);
        Assert.True(client.IsSuccess);
        // A client holds no holder, so a held call manages none: it lists none and revokes none.
        Assert.Empty((await SendAsync(http, "identity.clients_list", new { scope = "acme:live" }, one.Key)).Body.EnumerateArray());
        Assert.False((await SendAsync(http, "identity.clients_revoke", new { id = client.Value.Id, scope = "acme:live" }, one.Key)).Body.GetBoolean());
        Assert.Single((await dispatcher.SendAsync(new ListProbeClients("acme:live"), ada, Ct)).Value);

        // Its own keys alone: never a sibling's, nor the scope's own, nor what a member's write reaching none of them lists.
        var listed = await SendAsync(http, "identity.keys_list", new { scope = "acme:live" }, one.Key);
        Assert.Equal(new[] { one.Prefix, own.Body.GetProperty("prefix").GetString()! }.Order(), listed.Body.EnumerateArray().Select(k => k.GetProperty("prefix").GetString()!).Order());
        var members = (await dispatcher.SendAsync(new ListProbeKeys("acme:live"), ada, Ct)).Value;
        Assert.Equal([scopes.Prefix], members.Select(k => k.Prefix));
        var everyone = (await dispatcher.SendAsync(new ListEveryKey("acme:live"), ada, Ct)).Value;
        Assert.Equal(4, everyone.Count);
        Assert.Equal("agent:2", everyone.Single(k => k.Prefix == two.Prefix).Holder);
        Assert.False((await SendAsync(http, "identity.keys_revoke", new { id = two.Id, scope = "acme:live" }, one.Key)).Body.GetBoolean());
        Assert.False((await SendAsync(http, "identity.keys_revoke", new { id = scopes.Id, scope = "acme:live" }, one.Key)).Body.GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.whoami", new { }, two.Key)).Status);
        // A member's write reaching none of them revokes none either; its own key, its holder.
        Assert.False((await dispatcher.SendAsync(new RevokeProbeKey(two.Id, "acme:live"), ada, Ct)).Value);
        Assert.True((await SendAsync(http, "identity.keys_revoke", new { id = one.Id, scope = "acme:live" }, one.Key)).Body.GetBoolean());
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(http, "identity.whoami", new { }, one.Key)).Status);
    }

    /// <summary>
    /// What an instance of 0.16.0 still running against this release's install calls: its issue and resolve, for keys of a scope's own,
    /// which work as they did, a held key no one's to it; and the functions themselves holding a held transaction to its own holder.
    /// </summary>
    [Fact]
    public async Task An_older_Hosts_functions_keep_a_scopes_keys_and_never_resolve_a_holders()
    {
        var db = await DatabaseAsync();
        await using var app = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(db.Owner) { Username = "app", Password = "app" }.ConnectionString);
        await app.OpenAsync(Ct);

        async Task<object?> AsAsync(string scope, string holder, string sql)
        {
            await using var tx = await app.BeginTransactionAsync(Ct);
            await using (var set = new NpgsqlCommand(
                "select set_config('levee.scope', $1, true), set_config('levee.holder', $2, true), set_config('levee.platform', 'off', true), set_config('levee.subject', 'ada', true)",
                app, tx)
            { Parameters = { new() { Value = scope }, new() { Value = holder } } })
            {
                await set.ExecuteNonQueryAsync(Ct);
            }
            await using var command = new NpgsqlCommand(sql, app, tx);
            var answer = await command.ExecuteScalarAsync(Ct);
            await tx.CommitAsync(Ct);
            return answer;
        }

        async Task<long> ResolvedAsync(string function, string prefix)
        {
            await using var tx = await app.BeginTransactionAsync(Ct);
            await using (var set = new NpgsqlCommand(
                $"select set_config('levee.platform', 'on', true), set_config('levee.system', 'on', true), set_config('levee.subject', '{ApiKeyText.Resolver}', true)", app, tx))
            {
                await set.ExecuteNonQueryAsync(Ct);
            }
            await using var command = new NpgsqlCommand($"select count(*) from {function}('samplek_', '{prefix}')", app, tx);
            return (long)(await command.ExecuteScalarAsync(Ct))!;
        }

        const string Old = "aaaaaaaaaaaaaaaa";
        const string Held = "bbbbbbbbbbbbbbbb";
        await AsAsync("acme:live", "", $"select 1 from levee_api_key_issue(gen_random_uuid(), 'samplek_', '{Old}', sha256('x'::bytea), array['integration'], null)");
        await AsAsync("acme:live", "agent:1", $"select 1 from levee_api_key_issue(gen_random_uuid(), 'samplek_', '{Held}', sha256('y'::bytea), array['integration'], null, 'agent:1')");
        Assert.Equal(1L, await ResolvedAsync("levee_api_key_resolve", Old));
        Assert.Equal(0L, await ResolvedAsync("levee_api_key_resolve", Held));
        Assert.Equal(1L, await ResolvedAsync("levee_api_key_caller", Held));
        Assert.Equal(Old, await AsAsync("acme:live", "", "select string_agg(prefix, ',') from levee_api_key_list()"));
        Assert.Equal(Held, await AsAsync("acme:live", "agent:1", "select string_agg(prefix, ',') from levee_api_key_list()"));

        // Called around IApiKeys, a held transaction still issues for its own holder alone, by either signature.
        foreach (var sql in new[]
        {
            $"select 1 from levee_api_key_issue(gen_random_uuid(), 'samplek_', 'cccccccccccccccc', sha256('z'::bytea), array['integration'], null)",
            $"select 1 from levee_api_key_issue(gen_random_uuid(), 'samplek_', 'dddddddddddddddd', sha256('z'::bytea), array['integration'], null, 'agent:2')",
        })
        {
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => AsAsync("acme:live", "agent:1", sql))).SqlState);
        }
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => AsAsync("acme:live", "",
            "select 1 from levee_api_key_issue(gen_random_uuid(), 'samplek_', 'eeeeeeeeeeeeeeee', sha256('z'::bytea), array['integration'], null, 'agent:2')"))).SqlState);
        var old = await OwnerScalarAsync(db, $"select id from levee_api_key where prefix = '{Old}'");
        Assert.Equal(false, await AsAsync("acme:live", "agent:1", $"select levee_api_key_revoke('{old}')"));
        Assert.Equal(true, await AsAsync("acme:live", "", $"select levee_api_key_revoke('{old}')"));
    }
}
