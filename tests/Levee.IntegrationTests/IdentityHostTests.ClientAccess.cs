using System.Net;
using System.Security.Claims;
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
/// A registered client's access changed in place (<see cref="IRegisteredClients.ChangeAccessAsync(Guid, IReadOnlyCollection{string}, IReadOnlyCollection{string}, CancellationToken)"/>),
/// over HTTP, against Postgres as the least-privilege roles: an added word arrives with its next token, a removed one stops every
/// token it holds at once; its token carries only words the app's admission admitted against the row it binds; and a Host from
/// before issues an edited client nothing, and honors none of a narrowed one's tokens.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static async Task<Result<bool>> ChangeAsync(WebApplication app, Principal caller, Guid id, string scope, string[] add, string[] remove) =>
        await app.Services.GetRequiredService<Dispatcher>().SendAsync(new ChangeProbeClient(id, scope, add, remove), caller, Ct);

    private static async Task<string> RowAsync(Database db, Guid id) => (string)(await OwnerScalarAsync(db,
        $"select array_to_string(access, ' ') || '|' || access_generation || '|' || (edited_at is not null) from levee_registered_client where id = '{id}'"))!;

    // The scope permissions the provider's copy holds, and whether its endpoint and grant permissions are still there.
    private static async Task<string> ScopePermissionsAsync(Database db, string client) => (string)(await OwnerScalarAsync(db, $"""
        select coalesce(string_agg(p, ' ' order by p) filter (where p like 'scp:%'), '') || '|' || count(*) filter (where p in ('ept:token', 'gt:client_credentials'))
        from identity."OpenIddictApplications" a cross join lateral jsonb_array_elements_text(a."Permissions"::jsonb) p where a."ClientId" = '{client}'
        """))!;

    // Levee's clients unit's settings on the runtime role's own login, as a Host's unit reaches the functions.
    private static async Task<object?> AsAppClientsUnitAsync(Database db, string sql)
    {
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(db.Owner) { Username = "app", Password = "app" }.ConnectionString);
        await connection.OpenAsync(Ct);
        await using (var unit = new NpgsqlCommand(
            "select set_config('levee.platform', 'on', false), set_config('levee.system', 'on', false), set_config('levee.subject', 'levee.clients', false)", connection))
        {
            await unit.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    private static async Task<string?> AccessTokenAsync(HttpClient http, IssuedProbeClient client) =>
        (await ClientTokenAsync(http, client.ClientId, client.Secret)).Body.GetProperty("access_token").GetString();

    [Fact]
    public async Task An_added_word_arrives_with_the_next_token_and_a_removed_one_stops_every_token_at_once()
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
        var issued = await RegisterAsync(app, ada, "acme:live", "integration");
        var before = await AccessTokenAsync(http, issued);

        var added = await ChangeAsync(app, ada, issued.Id, "acme:live", ["signed-in"], []);
        // A token from before goes on with the words it carried, and no more; the next carries the word added.
        var oldRead = await SendAsync(http, "identity.tenant_read", new { scope = "acme:live" }, before);
        var oldWho = await SendAsync(http, "identity.whoami", new { }, before);
        var widened = await AccessTokenAsync(http, issued);
        var widenedWho = await SendAsync(http, "identity.whoami", new { }, widened);
        var afterAdd = await RowAsync(db, issued.Id);
        var copyAfterAdd = await ScopePermissionsAsync(db, issued.ClientId);

        var removed = await ChangeAsync(app, ada, issued.Id, "acme:live", [], ["integration"]);
        var beforeAfterRemoval = await SendAsync(http, "identity.tenant_read", new { scope = "acme:live" }, before);
        var widenedAfterRemoval = await SendAsync(http, "identity.whoami", new { }, widened);
        var introspected = await IntrospectAsync(http, resource, "rs-secret", widened!);
        var narrowedRow = await RowAsync(db, issued.Id);
        var narrowedScope = await ScopedTokenAsync(http, issued.ClientId, issued.Secret, "integration");
        var copyAfterRemoval = await ScopePermissionsAsync(db, issued.ClientId);
        var narrowed = await AccessTokenAsync(http, issued);
        var narrowedWho = await SendAsync(http, "identity.whoami", new { }, narrowed);
        var narrowedRead = await SendAsync(http, "identity.tenant_read", new { scope = "acme:live" }, narrowed);
        var activeNarrowed = await IntrospectAsync(http, resource, "rs-secret", narrowed!);

        // Added back, the word comes with the next token alone: no token from before the removal holds again.
        Assert.True((await ChangeAsync(app, ada, issued.Id, "acme:live", ["integration"], [])).Value);
        var widenedReadded = await SendAsync(http, "identity.whoami", new { }, widened);
        var whole = await AccessTokenAsync(http, issued);

        Assert.True(added.Value);
        Assert.Equal(HttpStatusCode.OK, oldRead.Status);
        Assert.Equal((HttpStatusCode.Forbidden, LeveeErrors.AccessNotGranted), (oldWho.Status, Code(oldWho.Body)));
        Assert.Equal(HttpStatusCode.OK, widenedWho.Status);
        Assert.Equal("integration signed-in|0|true", afterAdd);
        Assert.Equal("scp:integration scp:signed-in|2", copyAfterAdd);
        Assert.True(removed.Value);
        Assert.Equal(HttpStatusCode.Unauthorized, beforeAfterRemoval.Status);
        Assert.Equal(HttpStatusCode.Unauthorized, widenedAfterRemoval.Status);
        Inactive(introspected);
        Assert.Equal("signed-in|1|true", narrowedRow);
        Assert.Equal(HttpStatusCode.BadRequest, narrowedScope.Status);
        Assert.Equal("scp:signed-in|2", copyAfterRemoval);
        Assert.Equal(HttpStatusCode.OK, narrowedWho.Status);
        Assert.Equal((HttpStatusCode.Forbidden, LeveeErrors.AccessNotGranted), (narrowedRead.Status, Code(narrowedRead.Body)));
        Assert.True(activeNarrowed.Body.GetProperty("active").GetBoolean());
        Assert.Equal(HttpStatusCode.Unauthorized, widenedReadded.Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.tenant_read", new { scope = "acme:live" }, whole)).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.whoami", new { }, whole)).Status);
        Assert.Equal("integration signed-in|1|true", await RowAsync(db, issued.Id));
    }

    [Fact]
    public async Task A_change_holds_only_its_added_words_to_its_caller_and_never_leaves_a_client_without_one()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        // Issued by the platform a word the scope's owner doesn't hold.
        var wide = Guid.CreateVersion7();
        Assert.True((await PlatformAsync(app, new NamedClientIssue(wide, "acme:live", null, ["integration", "member.admin"]), Crm("integration", "member.admin"))).IsSuccess);
        var other = await RegisterAsync(app, ada, "acme:live", "integration");
        var revoked = await RegisterAsync(app, ada, "acme:live", "integration");
        Assert.True((await dispatcher.SendAsync(new RevokeProbeClient(revoked.Id, "acme:live"), ada, Ct)).Value);

        var beyond = await ChangeAsync(app, ada, other.Id, "acme:live", ["member.admin"], []);
        var unknown = await ChangeAsync(app, ada, other.Id, "acme:live", ["no-such-access"], []);
        var reserved = await ChangeAsync(app, ada, other.Id, "acme:live", ["levee.directory.read"], []);
        var blank = await ChangeAsync(app, ada, other.Id, "acme:live", [" "], []);
        var nothing = await ChangeAsync(app, ada, other.Id, "acme:live", [], []);
        var both = await ChangeAsync(app, ada, other.Id, "acme:live", ["signed-in"], ["signed-in"]);
        var emptied = await ChangeAsync(app, ada, other.Id, "acme:live", [], ["integration"]);
        // A word the caller lacks, or no operation declares any more, is still removed: the caller narrows what it couldn't issue.
        var narrowedBeyond = await ChangeAsync(app, ada, wide, "acme:live", [], ["member.admin", "retired-word"]);
        // Asking for what it holds already changes nothing, so a Host from before still issues it a token.
        var already = await ChangeAsync(app, ada, other.Id, "acme:live", ["integration"], ["retired-word"]);
        var absent = await ChangeAsync(app, ada, Guid.CreateVersion7(), "acme:live", ["signed-in"], []);
        var otherMode = await ChangeAsync(app, ada, other.Id, "acme:test", ["signed-in"], []);
        var ofRevoked = await ChangeAsync(app, ada, revoked.Id, "acme:live", ["signed-in"], []);
        var fromRead = await dispatcher.SendAsync(new ChangeClientFromRead(other.Id, "acme:live"), ada, Ct);

        Assert.Equal(LeveeErrors.AccessBeyondIssuer, beyond.Error?.Code);
        Assert.Equal(LeveeErrors.AccessUnknown, unknown.Error?.Code);
        Assert.Equal(LeveeErrors.AccessReserved, reserved.Error?.Code);
        Assert.Equal(LeveeErrors.AccessUnknown, blank.Error?.Code);
        Assert.Equal(LeveeErrors.InvalidInput, nothing.Error?.Code);
        Assert.Equal(LeveeErrors.InvalidInput, both.Error?.Code);
        Assert.Equal(LeveeErrors.InvalidInput, emptied.Error?.Code);
        Assert.True(narrowedBeyond.Value);
        Assert.Equal("integration|1|true", await RowAsync(db, wide));
        Assert.True(already.Value);
        Assert.Equal("integration|0|false", await RowAsync(db, other.Id));
        Assert.Equal(1L, await AsAppClientsUnitAsync(db, $"select count(*) from levee_registered_client_take('{other.ClientId}')"));
        Assert.False(absent.Value);
        Assert.False(otherMode.Value);
        Assert.False(ofRevoked.Value);
        Assert.Equal(RegisteredClientChecks.OutsideScope.Format("identity.clients_change_from_read", "change a client's access", "without declaring a write",
            "register, hand over, change and revoke clients in a scope's write (IScopedOperation or CallerScoped, Effects.Write), or an organization's in its member's write at its level (Level = ScopeLevel.Parent, IParentScopedOperation)"), fromRead.Value);
    }

    /// <summary>
    /// A Host from before, reading and activating through the functions it calls, as the runtime role: it issues an edited client no
    /// token, an addition included, and honors none of a client's tokens once a word was removed; one never changed, as before.
    /// </summary>
    [Fact]
    public async Task A_Host_from_before_issues_a_changed_client_nothing_and_honors_no_token_once_a_word_is_removed()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var unchanged = await RegisterAsync(app, ada, "acme:live", "integration");
        var widened = await RegisterAsync(app, ada, "acme:live", "integration");
        var narrowed = await RegisterAsync(app, ada, "acme:live", "integration", "signed-in");
        Assert.True((await ChangeAsync(app, ada, widened.Id, "acme:live", ["signed-in"], [])).Value);
        Assert.True((await ChangeAsync(app, ada, narrowed.Id, "acme:live", [], ["signed-in"])).Value);

        async Task<string> Before(IssuedProbeClient client) => string.Join(',',
            await AsAppClientsUnitAsync(db, $"select revoked from levee_registered_client_find('{client.ClientId}')"),
            await AsAppClientsUnitAsync(db, $"select count(*) from levee_registered_client_resolve('{client.ClientId}')"),
            await AsAppClientsUnitAsync(db, $"select levee_registered_client_live('{client.Id}')"),
            await AsAppClientsUnitAsync(db, $"select count(*) from levee_registered_client_take('{client.ClientId}')"),
            await AsAppClientsUnitAsync(db, $"select count(*) from levee_registered_client_activate('{client.ClientId}')"));

        Assert.Equal("False,1,True,1,1", await Before(unchanged));
        Assert.Equal("True,0,True,0,0", await Before(widened));
        Assert.Equal("True,0,False,0,0", await Before(narrowed));
        // This release's reader holds a token to the generation it was issued at, exactly: one claiming none (a Host from before's) is 0.
        Assert.Equal("True,True,False", string.Join(',',
            await AsAppClientsUnitAsync(db, $"select levee_registered_client_live('{widened.Id}', 0)"),
            await AsAppClientsUnitAsync(db, $"select levee_registered_client_live('{narrowed.Id}', 1)"),
            await AsAppClientsUnitAsync(db, $"select levee_registered_client_live('{narrowed.Id}', 2)")));
        Assert.Equal(false, await AsAppClientsUnitAsync(db, $"select levee_registered_client_live('{narrowed.Id}', 0)"));
    }

    /// <summary>
    /// The functions a change and this release's reader go through, as the runtime role: outside Levee's clients unit nothing is read
    /// or activated; a held write changes no client; two changes at once each keep the other's words.
    /// </summary>
    [Fact]
    public async Task Changes_at_once_keep_each_others_words_and_the_functions_answer_only_whom_they_serve()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var issued = await RegisterAsync(app, ada, "acme:live", "integration");
        var appLogin = new NpgsqlConnectionStringBuilder(db.Owner) { Username = "app", Password = "app" }.ConnectionString;
        const string AsAda = "select set_config('levee.scope', 'acme:live', false), set_config('levee.subject', 'ada', false)";

        await using (var appRole = new NpgsqlConnection(appLogin))
        {
            await appRole.OpenAsync(Ct);
            async Task<object?> Run(string sql)
            {
                await using var command = new NpgsqlCommand(sql, appRole);
                return await command.ExecuteScalarAsync(Ct);
            }
            Assert.Equal(0L, await Run($"select count(*) from levee_registered_client_found('{issued.ClientId}')"));
            Assert.Equal(false, await Run($"select levee_registered_client_live('{issued.Id}', 0)"));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege,
                (await Assert.ThrowsAsync<PostgresException>(() => Run($"select count(*) from levee_registered_client_take('{issued.ClientId}', array['integration'], 0)"))).SqlState);
            await Run(AsAda + ", set_config('levee.holder', 'agent:1', false)");
            Assert.Equal(DBNull.Value, await Run($"select levee_registered_client_change('{issued.Id}', array['signed-in'], array[]::text[])"));
            await Run("select set_config('levee.holder', '', false)");
            Assert.Equal(PostgresErrorCodes.InvalidParameterValue,
                (await Assert.ThrowsAsync<PostgresException>(() => Run($"select levee_registered_client_change('{issued.Id}', array['x'], array['x'])"))).SqlState);
            // The platform's, at a scope key: no parent named, none looked up.
            await Run("select set_config('levee.scope', '', false), set_config('levee.platform', 'on', false), set_config('levee.subject', 'crm', false)");
            Assert.Equal("same", await Run($"select levee_registered_client_admin_change('acme:live', null, '{issued.Id}', array['integration'], array[]::text[])"));
        }

        await using var first = new NpgsqlConnection(appLogin);
        await using var second = new NpgsqlConnection(appLogin);
        await first.OpenAsync(Ct);
        await second.OpenAsync(Ct);
        await using var firstWrite = await first.BeginTransactionAsync(Ct);
        await using var secondWrite = await second.BeginTransactionAsync(Ct);
        foreach (var (connection, transaction) in new[] { (first, firstWrite), (second, secondWrite) })
        {
            await using var settings = new NpgsqlCommand(AsAda.Replace(", false)", ", true)", StringComparison.Ordinal), connection, transaction);
            await settings.ExecuteNonQueryAsync(Ct);
        }
        await using (var adding = new NpgsqlCommand($"select levee_registered_client_change('{issued.Id}', array['signed-in'], array[]::text[])", first, firstWrite))
        {
            Assert.Equal("changed", await adding.ExecuteScalarAsync(Ct));
        }
        await using var racing = new NpgsqlCommand($"select levee_registered_client_change('{issued.Id}', array['anywhere'], array[]::text[])", second, secondWrite);
        var raced = racing.ExecuteScalarAsync(Ct);
        await Task.Delay(TimeSpan.FromMilliseconds(300), Ct);
        var waited = !raced.IsCompleted;
        await firstWrite.CommitAsync(Ct);
        Assert.Equal("changed", await raced);
        await secondWrite.CommitAsync(Ct);

        Assert.True(waited);
        Assert.Equal("anywhere integration signed-in|0|true", await RowAsync(db, issued.Id));
    }

    /// <summary>
    /// A token is held to the generation its claim names: none is 0, as a Host from before issued it; a claim that isn't a generation
    /// holds to nothing.
    /// </summary>
    [Fact]
    public async Task A_tokens_generation_is_read_from_its_claim_and_none_reads_as_the_first()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var kept = await RegisterAsync(app, ada, "acme:live", "integration");
        var narrowed = await RegisterAsync(app, ada, "acme:live", "integration", "signed-in");
        Assert.True((await ChangeAsync(app, ada, narrowed.Id, "acme:live", [], ["signed-in"])).Value);

        async Task<string?> Refused(Guid row, string? generation)
        {
            var identity = new ClaimsIdentity("test");
            identity.AddClaim(new Claim(RegisteredClientUnit.RegisteredProperty, row.ToString()));
            if (generation is not null)
            {
                identity.AddClaim(new Claim(ClientText.GenerationClaim, generation));
            }
            await using var scope = app.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<TokenHolds>().RefusedAsync(HeldToken.Of(new ClaimsPrincipal(identity)), Ct);
        }

        Assert.Null(await Refused(kept.Id, null));
        Assert.Null(await Refused(kept.Id, "0"));
        Assert.NotNull(await Refused(kept.Id, "x"));
        Assert.NotNull(await Refused(kept.Id, "-1"));
        Assert.NotNull(await Refused(kept.Id, "1"));
        Assert.NotNull(await Refused(narrowed.Id, null));
        Assert.Null(await Refused(narrowed.Id, "1"));
    }

    /// <summary>
    /// A change committed between a token request's admission and its activation: the activation finds nothing, and the request asks
    /// the admission again of the row as it is now; refused that, no token and the client stays pending. A request naming some words
    /// is admitted for those and carries them alone. A row changing at every try is asked to try again.
    /// </summary>
    [Fact]
    public async Task A_change_committed_while_a_token_is_admitted_is_admitted_afresh_at_both_bindings()
    {
        var db = await DatabaseAsync();
        await OrganizationsAsync(db, ("rocket", "acme-org"));
        await using var app = await HostAsync(db, methods: m => m.Passwords()
            .AdmitsClients(a => new AdmitClientWords(a.ScopeKey, a.Client, [.. a.Access]))
            .AdmitsParentClients(a => new AdmitOrgClientWords(a.Parent, a.Client, [.. a.Access])));
        using var http = Client(app);
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var ivy = new Person($"ivy-{Guid.CreateVersion7():N}");
        await OrgMemberAsync(db, "acme-org", ivy.Subject, "owner");
        var widened = await RegisterAsync(app, ada, "acme:live", "integration", "signed-in");
        var subset = await RegisterAsync(app, ada, "acme:live", "integration", "signed-in");
        var churning = await RegisterAsync(app, ada, "acme:live", "integration", "signed-in");
        var org = (await dispatcher.SendAsync(new IssueOrgProbeClient(Guid.CreateVersion7(), "acme-org", ["integration", "signed-in"]), ivy, Ct)).Value;
        string Widen(IssuedProbeClient client) =>
            $"update levee_registered_client set access = array['anywhere', 'integration', 'signed-in'], edited_at = now() where client_id = '{client.ClientId}'";
        foreach (var client in new[] { widened, subset, org })
        {
            AdmittingWords.Changing[client.ClientId] = new([(db.Owner, Widen(client))]);
        }
        AdmittingWords.Refusing[widened.ClientId] = "anywhere";
        AdmittingWords.Refusing[org.ClientId] = "anywhere";
        AdmittingWords.Changing[churning.ClientId] = new(Enumerable.Range(1, 3).Select(i =>
            (db.Owner, $"update levee_registered_client set access_generation = access_generation + 1 where client_id = '{churning.ClientId}'")));

        var refused = await ClientTokenAsync(http, widened.ClientId, widened.Secret);
        var refusedOrg = await ClientTokenAsync(http, org.ClientId, org.Secret);
        var narrowedToken = await ScopedTokenAsync(http, subset.ClientId, subset.Secret, "integration");
        var churned = await ClientTokenAsync(http, churning.ClientId, churning.Secret);
        var token = narrowedToken.Body.GetProperty("access_token").GetString();

        Assert.Equal((HttpStatusCode.BadRequest, "unauthorized_client"), Pair(refused));
        Assert.Equal((HttpStatusCode.BadRequest, "unauthorized_client"), Pair(refusedOrg));
        Assert.Equal(["integration signed-in", "anywhere integration signed-in"], AdmittingWords.Asked[widened.ClientId]);
        Assert.Equal(["integration signed-in", "anywhere integration signed-in"], AdmittingWords.Asked[org.ClientId]);
        Assert.Null((await ListedAsync(app, ada, "acme:live", widened.ClientId)).ActivatedAt);
        Assert.Equal([$"{org.ClientId}:Pending"], (await dispatcher.SendAsync(new ListOrgProbeClients("acme-org"), ivy, Ct)).Value);
        Assert.Equal(HttpStatusCode.OK, narrowedToken.Status);
        Assert.Equal(["integration", "integration"], AdmittingWords.Asked[subset.ClientId]);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.tenant_read", new { scope = "acme:live" }, token)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(http, "identity.whoami", new { }, token)).Status);
        Assert.Equal((HttpStatusCode.BadRequest, "temporarily_unavailable"), Pair(churned));
        Assert.Equal(3, AdmittingWords.Asked[churning.ClientId].Count);
        Assert.Null((await ListedAsync(app, ada, "acme:live", churning.ClientId)).ActivatedAt);
    }

    /// <summary>
    /// An organization's client changed by its member at its level, a word the member lacks removed too; and by the platform at the
    /// scope key or the parent it names, a holder naming no client.
    /// </summary>
    [Fact]
    public async Task An_organizations_client_is_changed_at_its_level_and_the_platform_changes_one_where_it_names()
    {
        var db = await DatabaseAsync();
        await OrganizationsAsync(db, ("rocket", "acme-org"));
        await using var app = await HostAsync(db);
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var ivy = new Person($"ivy-{Guid.CreateVersion7():N}");
        var hal = new Person($"hal-{Guid.CreateVersion7():N}");
        await OrgMemberAsync(db, "acme-org", ivy.Subject, "owner");
        await OrgMemberAsync(db, "acme-org", hal.Subject, "inviter");
        var org = (await dispatcher.SendAsync(new IssueOrgProbeClient(Guid.CreateVersion7(), "acme-org", ["integration", "signed-in"]), ivy, Ct)).Value;
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var scoped = await RegisterAsync(app, ada, "acme:live", "integration");
        var crm = Crm("integration", "signed-in");

        var halAdds = await dispatcher.SendAsync(new ChangeOrgProbeClient(org.Id, "acme-org", ["integration"], ["signed-in"]), hal, Ct);
        var halRemoves = await dispatcher.SendAsync(new ChangeOrgProbeClient(org.Id, "acme-org", [], ["signed-in"]), hal, Ct);
        var ivyAdds = await dispatcher.SendAsync(new ChangeOrgProbeClient(org.Id, "acme-org", ["anywhere"], []), ivy, Ct);
        var atParent = await PlatformAsync(app, new NamedClientChange(org.Id, null, "acme-org", ["signed-in"], ["anywhere"]), crm);
        var atScope = await PlatformAsync(app, new NamedClientChange(scoped.Id, "acme:live", null, ["signed-in"], []), crm);
        var wrongTarget = await PlatformAsync(app, new NamedClientChange(scoped.Id, null, "acme-org", ["signed-in"], []), crm);
        var atHolder = await PlatformAsync(app, new NamedClientChange(scoped.Id, "acme:live", null, [], ["signed-in"], Holder: "agent:1"), crm);
        var beyond = await PlatformAsync(app, new NamedClientChange(scoped.Id, "acme:live", null, ["anywhere"], []), crm);

        Assert.Equal(LeveeErrors.AccessBeyondIssuer, halAdds.Error?.Code);
        Assert.True(halRemoves.Value);
        Assert.True(ivyAdds.Value);
        Assert.True(atParent.Value);
        Assert.Equal("integration signed-in|2|true", await RowAsync(db, org.Id));
        Assert.True(atScope.Value);
        Assert.False(wrongTarget.Value);
        Assert.False(atHolder.Value);
        Assert.Equal(LeveeErrors.AccessBeyondIssuer, beyond.Error?.Code);
        Assert.Equal("integration signed-in|0|true", await RowAsync(db, scoped.Id));
    }

    /// <summary>
    /// levee.clients.change_access, staff's: destructive, so a person approves the very call before it runs; through a staff
    /// connection its added words held to the connection's.
    /// </summary>
    [Fact]
    public async Task Staff_change_a_clients_access_once_the_call_is_approved_and_a_connection_adds_only_its_own_words()
    {
        var db = await DatabaseAsync();
        Result<bool> unapproved;
        Guid id;
        await using (var app = await HostAsync(db))
        {
            var ada = new Person(await OwnerOfAsync(db, "acme"));
            id = (await RegisterAsync(app, ada, "acme:live", "integration")).Id;
            unapproved = await PlatformAsync(app, new Levee.Admin.ChangeClientAccess(id, ["signed-in"], [], "acme:live"), new StaffMember("sam", "s1"));
        }
        // The connection's consent held as the call runs, as the approval of a staff connection's call asks.
        var standing = new ConsentStanding();
        await using var approving = await HostAsync(db, services: s =>
        {
            s.AddScoped<IStaffStanding>(_ => standing);
            s.AddScoped<IApprovals, ApproveAll>();
        });
        var words = new HashSet<string>(["levee.credentials.read", "levee.credentials.write", "signed-in"], StringComparer.Ordinal);
        var connection = new StaffConnection("sam", "claude-ai", words);
        StaffDelegation.Keep(connection, new StaffConsent("consent-1", Guid.CreateVersion7(), "https://localhost/mcp", "claude-ai"));
        var catalog = approving.Services.GetRequiredService<OperationCatalog>();

        var added = await PlatformAsync(approving, new Levee.Admin.ChangeClientAccess(id, ["signed-in"], [], "acme:live"), connection);
        var beyond = await PlatformAsync(approving, new Levee.Admin.ChangeClientAccess(id, ["anywhere"], [], "acme:live"), connection);
        var removed = await PlatformAsync(approving, new Levee.Admin.ChangeClientAccess(id, [], ["integration"], "acme:live"), connection);
        var neither = await PlatformAsync(approving, new Levee.Admin.ChangeClientAccess(id, [], ["signed-in"], "acme:live", "acme-org"), connection);

        Assert.Equal(LeveeErrors.ApprovalRequired, unapproved.Error?.Code);
        Assert.True(catalog.All.Single(o => o.Name == "levee.clients.change_access").Destructive);
        Assert.True(added.IsSuccess && added.Value, added.Error?.Message);
        Assert.Equal(LeveeErrors.AccessBeyondIssuer, beyond.Error?.Code);
        Assert.True(removed.IsSuccess && removed.Value, removed.Error?.Message);
        Assert.Equal(LeveeErrors.InvalidInput, neither.Error?.Code);
        Assert.Contains(ApproveAll.Asked, a => a.Operation.Name == "levee.clients.change_access" && a.Principal == connection);
        Assert.Equal("signed-in|1|true", await RowAsync(db, id));
    }

    /// <summary>An adoption rerun after a change keeps the change: it compares the words the row was adopted with.</summary>
    [Fact]
    public async Task An_adoption_rerun_after_a_change_keeps_it_and_one_with_other_words_is_still_refused()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var id = Guid.CreateVersion7();
        const string secret = "an-existing-secret-of-the-other-providers-0123456789";
        Assert.True(await AdoptAsync(db, "acme:live", id, "ledger-sync", secret, ["integration"]));

        var changed = await ChangeAsync(app, ada, id, "acme:live", ["signed-in"], []);
        var rerun = await AdoptAsync(db, "acme:live", id, "ledger-sync", secret, ["integration"]);
        var other = await Assert.ThrowsAsync<InvalidOperationException>(() => AdoptAsync(db, "acme:live", id, "ledger-sync", secret, ["integration", "signed-in"]));

        Assert.True(changed.Value);
        Assert.False(rerun);
        Assert.Equal("integration signed-in|0|true", await RowAsync(db, id));
        Assert.Equal("integration", await OwnerScalarAsync(db, $"select array_to_string(adopted_access, ' ') from levee_registered_client where id = '{id}'"));
        Assert.Equal(PostgresChecks.ClientAdoptedElsewhere.Format("ledger-sync", "a registered client's row other than this one, or this row's id with other values"), other.Message);

        // Adopted by an owner from before (its insert names no adopted words): the change keeps the words it was adopted with.
        var older = Guid.CreateVersion7();
        await OwnerAsync(db, $"""
            insert into levee_registered_client (id, client_id, hash, scope_key, access, issued_by, adopted)
              values ('{older}', 'books-sync', sha256(convert_to('{secret}', 'UTF8')), 'acme:live', array['integration'], 'levee.owner', true)
            """);
        Assert.True((await ChangeAsync(app, ada, older, "acme:live", ["signed-in"], [])).Value);
        Assert.False(await AdoptAsync(db, "acme:live", older, "books-sync", secret, ["integration"]));
        Assert.Equal("integration signed-in|0|true", await RowAsync(db, older));
    }

    /// <summary>
    /// A change committed after the first token request read the client and before its copy is made: the copy, made from that read,
    /// is brought to the row as it is now before the request goes on, never left with the words it had.
    /// </summary>
    [Fact]
    public async Task A_copy_made_from_a_read_a_change_overtook_is_brought_to_the_row_as_it_is()
    {
        var db = await DatabaseAsync();
        var pending = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
        await using var app = await HostAsync(db, services: s =>
        {
            s.RemoveAll<IRegisteredClientStore>();
            s.AddScoped<IRegisteredClientStore>(sp => new ChangedAfterReadStore(new PostgresRegisteredClientStore(sp.GetRequiredService<DbContext>()), async client =>
            {
                if (pending.TryRemove(client, out var sql))
                {
                    await OwnerAsync(db, sql);
                }
            }));
        });
        using var http = Client(app);
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var issued = await RegisterAsync(app, ada, "acme:live", "integration", "signed-in");
        pending[issued.ClientId] = $"update levee_registered_client set access = array['integration'], access_generation = 1, edited_at = now() where id = '{issued.Id}'";

        var first = await ClientTokenAsync(http, issued.ClientId, issued.Secret);

        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal("scp:integration|2", await ScopePermissionsAsync(db, issued.ClientId));
        var token = first.Body.GetProperty("access_token").GetString();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.tenant_read", new { scope = "acme:live" }, token)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(http, "identity.whoami", new { }, token)).Status);
    }

    /// <summary>A stream the client opened ends at its next recheck once a word is removed, and goes on through an addition.</summary>
    [Fact]
    public async Task A_stream_a_client_opened_goes_on_through_an_addition_and_ends_once_a_word_is_removed()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        var options = app.Services.GetRequiredService<LeveeOptions>();
        options.SubscriptionKeepAlive = TimeSpan.FromMilliseconds(40);
        options.SubscriptionRecheck = TimeSpan.FromMilliseconds(150);
        using var http = Client(app);
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var issued = await RegisterAsync(app, ada, "acme:live", "integration", "signed-in");
        var token = await AccessTokenAsync(http, issued);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        using var request = new HttpRequestMessage(HttpMethod.Get, "ops/identity.tenant_watch/events?input=" + Uri.EscapeDataString("{\"scope\":\"acme:live\"}"));
        request.Headers.Authorization = new("Bearer", token);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        var said = new List<string>();
        var (added, keptAfterAdd, removed) = (false, 0, false);
        string? line;
        while ((line = await reader.ReadLineAsync(timeout.Token)) is not null)
        {
            said.Add(line);
            if (line.StartsWith("data: 1", StringComparison.Ordinal) && !added)
            {
                added = (await ChangeAsync(app, ada, issued.Id, "acme:live", ["anywhere"], [])).Value;
            }
            // Several rechecks after the addition held it open, the removal ends it.
            else if (added && !removed && ++keptAfterAdd == 8)
            {
                removed = (await ChangeAsync(app, ada, issued.Id, "acme:live", [], ["signed-in"])).Value;
            }
        }

        Assert.True(added);
        Assert.True(removed);
        Assert.Contains(said, l => l.Contains("\"code\":\"unauthenticated\"", StringComparison.Ordinal));
    }

    /// <summary>
    /// A change still uncommitted as a token request activates the client: the activation waits on the row, finds it changed once
    /// the change commits, and the request asks the admission again of the row as it is then.
    /// </summary>
    [Fact]
    public async Task An_activation_waiting_on_an_uncommitted_change_finds_it_once_committed_and_admits_afresh()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, methods: m => m.Passwords().AdmitsClients(a => new AdmitClientWords(a.ScopeKey, a.Client, [.. a.Access])));
        using var http = Client(app);
        var ada = new Person(await OwnerOfAsync(db, "acme"));
        var issued = await RegisterAsync(app, ada, "acme:live", "integration", "signed-in");
        // Begun as the first admission runs, committed only once the activation has had time to wait on its row.
        var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        var changing = await owner.BeginTransactionAsync(Ct);
        await using (var change = new NpgsqlCommand(
            $"update levee_registered_client set access = array['integration'], access_generation = access_generation + 1, edited_at = now() where id = '{issued.Id}'",
            owner, changing))
        {
            await change.ExecuteNonQueryAsync(Ct);
        }
        var committed = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(800), Ct);
            await changing.CommitAsync(Ct);
            await owner.DisposeAsync();
        }, Ct);

        var answered = await ClientTokenAsync(http, issued.ClientId, issued.Secret);
        await committed;

        Assert.Equal(HttpStatusCode.OK, answered.Status);
        Assert.Equal(["integration signed-in", "integration"], AdmittingWords.Asked[issued.ClientId]);
        var token = answered.Body.GetProperty("access_token").GetString();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.tenant_read", new { scope = "acme:live" }, token)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(http, "identity.whoami", new { }, token)).Status);
    }

    /// <summary>
    /// levee.clients.change_access marks the words it adds as handed out: a staff connection lacking one is challenged for it, as
    /// an issuance's is; the words it removes hand nothing out, so a narrowing is never challenged.
    /// </summary>
    [Fact]
    public async Task A_change_adding_a_word_its_connection_lacks_is_challenged_for_it_and_a_removal_never_is()
    {
        var db = await DatabaseAsync();
        await using var app = await CredentialsHostAsync(db);
        using var http = Connector(app);
        await StaffAsync(app, "kim.ops@example.test", "Correct-horse-99");
        string[] administration = ["levee.credentials.read", "levee.credentials.write"];
        var (flow, _, form) = await StaffPageAsync(http, "kim.ops@example.test", "Correct-horse-99", string.Join(' ', administration));
        var token = await AllowedAsync(http, flow, form, words: administration);
        object Change(string[] add, string[] remove) => Call("levee_clients_change_access", new { id = Guid.NewGuid(), add, remove, scopeKey = "acme" });

        var adding = await McpAsync(http, "tools/call", Change(["integration"], []), token);
        var removing = await McpAsync(http, "tools/call", Change([], ["integration"]), token);

        Assert.Equal(HttpStatusCode.Forbidden, adding.Status);
        Assert.Contains("error=\"insufficient_scope\", scope=\"integration levee.credentials.read levee.credentials.write\"", adding.Challenge, StringComparison.Ordinal);
        Assert.True(string.IsNullOrEmpty(removing.Challenge), removing.Challenge);
    }
}
