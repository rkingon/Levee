using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Levee.Testing;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// Connections' OAuth grants as the app's own role keeps them: every guarantee of the grant ledger checked on Postgres across
/// two hosts and on the in-memory ledger, the tables reachable through Levee's writers alone, a disconnect in its operation's
/// transaction and everything else beside it, and a Host that doesn't start without what keeps them.
/// </summary>
public sealed partial class OAuthGrantTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _ring = Directory.CreateTempSubdirectory("levee-ring-").FullName;

    public void Dispose() => Directory.Delete(_ring, recursive: true);

    /// <param name="ring">How the host's Data Protection is composed; by default the ring every node shares, under the app's name.</param>
    private IHost Build(Action<IServiceCollection>? ring = null, string? contentRoot = null, string environment = "Production", bool uses = true)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            ContentRootPath = contentRoot ?? Directory.CreateTempSubdirectory("levee-host-").FullName,
        });
        // Production's builder, which doesn't validate every handler the fixtures register; only the environment the checks read differs.
        builder.Services.AddSingleton<IHostEnvironment>(new Microsoft.Extensions.Hosting.Internal.HostingEnvironment
        {
            EnvironmentName = environment, ContentRootPath = builder.Environment.ContentRootPath, ApplicationName = builder.Environment.ApplicationName,
        });
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        (ring ?? (s => s.AddDataProtection().SetApplicationName("levee-oauth-tests").PersistKeysToFileSystem(new DirectoryInfo(_ring))))(builder.Services);
        if (uses)
        {
            builder.Services.AddSingleton(new OAuthGrantUse("acme_files"));
        }
        return builder.Build();
    }

    private static OAuthGrantKey NewKey() =>
        OAuthGrantKey.Of("acme_files", new OAuthConnectionRow("levee", "public", OAuthGrantConformance.Table, Guid.CreateVersion7(), Guid.CreateVersion7()));

    private static WorkScope NewTenant() => new($"t{Guid.CreateVersion7():N}", ReadOnly: false);

    private static Task<OAuthConsentTurn?> TurnOf(Task<OAuthConsentBegun> begun) => OAuthGrantConformance.TurnOf(begun);

    private static OAuthIssued Issued(string name, TimeSpan? lifetime = null) =>
        new(new OAuthToken($"access-{name}"), lifetime ?? TimeSpan.FromHours(1), new OAuthToken($"refresh-{name}"), TimeProvider.System.GetTimestamp());

    private static readonly TimeSpan Skew = TimeSpan.FromMinutes(1);

    /// <summary>The table the conformance keys name, isolated by scope; one a partition only reads; and one keyed by a Guid.</summary>
    private async Task TablesAsync()
    {
        if (await postgres.CountAsync($"select count(*) from pg_class where relname = '{OAuthGrantConformance.Table}'") == 0)
        {
            await postgres.ExecuteAsync($"""
                create table {OAuthGrantConformance.Table} (id uuid primary key, tenant text not null);
                {LeveeSchema.Isolation(OAuthGrantConformance.Table, "tenant")}
                create table oauth_partition_read_only (id uuid primary key, tenant text not null);
                {LeveeSchema.PartitionReadOnly("oauth_partition_read_only", "tenant")}
                create table oauth_declared_guid (id uuid primary key, tenant uuid not null);
                {LeveeSchema.Isolation("oauth_declared_guid", "tenant")}
                """);
        }
    }

    /// <summary>
    /// Tables whose policy only looks like Levee's, for the length of <paramref name="asked"/>: a Host's start refuses one its
    /// role reaches under Levee's name, and Levee's grants reach them.
    /// </summary>
    private async Task LookalikesAsync(Func<Task> asked)
    {
        await postgres.ExecuteAsync("""
            create table oauth_shared_lookalike (id uuid primary key, tenant text not null);
            alter table oauth_shared_lookalike enable row level security;
            alter table oauth_shared_lookalike force row level security;
            create policy levee_scope on oauth_shared_lookalike using (true) with check (true);
            create table oauth_partition_lookalike (id uuid primary key, tenant text not null);
            alter table oauth_partition_lookalike enable row level security;
            alter table oauth_partition_lookalike force row level security;
            create policy levee_scope on oauth_partition_lookalike
              using (levee_platform() or tenant = nullif(split_part(levee_scope(), ':', 2), ''))
              with check (levee_platform() or tenant = nullif(split_part(levee_scope(), ':', 2), ''));
            create table oauth_partition_text_lookalike (id uuid primary key, tenant uuid not null);
            alter table oauth_partition_text_lookalike enable row level security;
            alter table oauth_partition_text_lookalike force row level security;
            create policy levee_scope on oauth_partition_text_lookalike
              using (levee_platform() or tenant::text = nullif(split_part(levee_scope(), ':', 1), ''))
              with check (levee_platform() or tenant::text = nullif(split_part(levee_scope(), ':', 1), ''));
            create table oauth_cast_lookalike (id uuid primary key, tenant text not null);
            alter table oauth_cast_lookalike enable row level security;
            alter table oauth_cast_lookalike force row level security;
            create policy levee_scope on oauth_cast_lookalike
              using (levee_platform() or tenant = nullif(levee_scope(), '')::text)
              with check (levee_platform() or tenant = nullif(levee_scope(), '')::text);
            """);
        try
        {
            await asked();
        }
        finally
        {
            await postgres.ExecuteAsync("drop table oauth_shared_lookalike, oauth_partition_lookalike, oauth_partition_text_lookalike, oauth_cast_lookalike;");
        }
    }

    private static async Task<OAuthVerdict.Send> ConnectAsync(ComposedNode node, OAuthGrants grants, WorkScope tenant, OAuthGrantKey key, string name)
    {
        var turn = await node.InAsync(tenant, call => TurnOf(grants.BeginConsentAsync(key, $"code-{Guid.CreateVersion7():N}", call, Ct)), Ct);
        Assert.Equal(OAuthKept.Kept, await node.InAsync(tenant, call => grants.EndConsentAsync(key, turn!, Issued(name), call), Ct));
        return Assert.IsType<OAuthVerdict.Send>(await DecideAsync(node, grants, tenant, key, new OAuthAsk.Fresh()));
    }

    private static Task<OAuthVerdict> DecideAsync(ComposedNode node, OAuthGrants grants, WorkScope tenant, OAuthGrantKey key, OAuthAsk ask, TimeSpan? lease = null) =>
        node.InAsync(tenant, call => grants.DecideAsync(key, ask, lease ?? TimeSpan.FromSeconds(30), Skew, call, Ct), Ct);

    /// <summary>A grant writer called as the runtime role, in <paramref name="scope"/>: its answer, or the SQLSTATE that refused it.</summary>
    private async Task<(object? Answer, string? Refused)> AsAppAsync(string sql, string scope, string platform = "off")
    {
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var tx = await app.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("select set_config('levee.scope', $1, true), set_config('levee.platform', $2, true)", app, tx)
        {
            Parameters = { new() { Value = scope }, new() { Value = platform } },
        })
        {
            await set.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, app, tx);
        try
        {
            var answer = await command.ExecuteScalarAsync(Ct);
            await tx.CommitAsync(Ct);
            return (answer, null);
        }
        catch (PostgresException e)
        {
            return (null, e.SqlState);
        }
    }

    /// <summary>A send's decision of <paramref name="key"/>'s grant, named by hand: <paramref name="column"/> of its answer.</summary>
    private static string Decide(string scope, OAuthGrantKey key, string column = "verdict::text", string table = OAuthGrantConformance.Table) =>
        $"select d.{column} from levee_oauth_grant_decide('{scope}', 'acme_files', 'public', '{table}', '{key.Row.Key}', '{key.Row.Grant}', 'send', null, null, null, null, "
        + "null, null, null, interval '1 minute', interval '1 minute') d";

    [Fact]
    public async Task Postgres_holds_every_guarantee_across_two_hosts_with_their_own_directories_and_one_ring()
    {
        await TablesAsync();
        using var one = Build();
        using var two = Build();

        await OAuthGrantConformance.CheckAsync(new ComposedNode(one.Services), new ComposedNode(two.Services), Ct);

        // A third, built after: a restart reads what the first two kept.
        using var restarted = Build();
        var (node, grants) = (new ComposedNode(one.Services), one.Services.GetRequiredService<OAuthGrants>());
        var (tenant, key) = (NewTenant(), NewKey());
        await ConnectAsync(node, grants, tenant, key, "restart");
        var sent = await DecideAsync(new ComposedNode(restarted.Services), restarted.Services.GetRequiredService<OAuthGrants>(), tenant, key, new OAuthAsk.Fresh());
        Assert.Equal("access-restart", Assert.IsType<OAuthVerdict.Send>(sent).Access.Value);
    }

    [Fact]
    public async Task The_in_memory_ledger_holds_every_guarantee_it_shares_with_postgres()
    {
        using var host = Build();
        var ledger = new OAuthGrantsInMemory(TimeProvider.System);
        var seal = host.Services.GetRequiredService<IOAuthGrantSeal>();

        await OAuthGrantConformance.CheckAsync(new LedgerNode(ledger, seal), new LedgerNode(ledger, seal), Ct);
    }

    [Fact]
    public async Task Every_answer_the_store_gives_a_send_is_of_one_closed_type_the_code_decodes_whole()
    {
        await TablesAsync();
        // As the runtime role: what every writer it's granted answers. None answers how a send stands as open text.
        var answered = new List<string>();
        foreach (var writer in LeveeSchema.OAuthGrantFunctions("public"))
        {
            var (answer, refused) = await AsAppAsync($"select pg_get_function_result(to_regprocedure('{writer}'))", "");
            Assert.Null(refused);
            answered.Add($"{writer[..writer.IndexOf('(')]} → {answer}");
        }
        Assert.Contains(answered, a => a.Contains("levee_oauth_grant_decide → TABLE(verdict levee_oauth_verdict,", StringComparison.Ordinal));
        Assert.DoesNotContain(answered, a => a.EndsWith("→ text", StringComparison.Ordinal) || a.Contains("found text", StringComparison.Ordinal));

        // Every label the type has is one of the code's, decoded through the ledger's own decoder, each to a variant of its own.
        var (labels, _) = await AsAppAsync("select enum_range(null::levee_oauth_verdict)::text[]", "");
        Assert.Equal(OAuthDecided.Labels, (string[])labels!);
        var decoded = OAuthDecided.Labels.Select(label => PostgresOAuthGrantLedger.Decode(
            new PostgresOAuthGrantLedger.DecidedRow(label, "t", 1, 1, Guid.CreateVersion7(), [1], null, [2]), (_, _) => new NoEnd())).ToList();
        Assert.Equal(OAuthDecided.Labels.Count, decoded.Select(d => d.GetType()).Distinct().Count());
        Assert.Equal(OAuthDecided.Labels, decoded.Select(RecordingLedger.Label));
        Assert.Throws<InvalidOperationException>(() => PostgresOAuthGrantLedger.Decode(new PostgresOAuthGrantLedger.DecidedRow("granted", "t", 1, 1, null, null, null, null), (_, _) => new NoEnd()));
        Assert.Throws<InvalidOperationException>(() => PostgresOAuthGrantLedger.Decode(new PostgresOAuthGrantLedger.DecidedRow("send", "t", 1, 1, null, null, null, null), (_, _) => new NoEnd()));
        var (outcomes, _) = await AsAppAsync("select enum_range(null::levee_oauth_refresh_outcome)::text[]", "");
        Assert.Equal(["refreshed", "unsent", "spent"], (string[])outcomes!);
    }

    private sealed class NoEnd : IOAuthGrantEnd
    {
        public Task<OAuthHanded> HandAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<OAuthDecided> EndAsync(OAuthEnd end, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task The_runtime_role_reaches_neither_table_and_a_writer_holds_to_its_transactions_scope_and_its_rows_isolation()
    {
        await TablesAsync();
        using var host = Build();
        var (tenant, key) = (NewTenant(), NewKey());
        await ConnectAsync(new ComposedNode(host.Services), host.Services.GetRequiredService<OAuthGrants>(), tenant, key, "role");

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await AsAppAsync("select * from levee_oauth_grant", "")).Refused);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await AsAppAsync("select * from levee_oauth_code", "")).Refused);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await AsAppAsync("update levee_oauth_grant set state = 'connected'", "")).Refused);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await AsAppAsync("delete from levee_oauth_code", "")).Refused);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await AsAppAsync("select * from levee_oauth_grant_retired", "")).Refused);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await AsAppAsync("delete from levee_oauth_grant_retired", "")).Refused);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await AsAppAsync("select levee_oauth_grant_gone('x')", "")).Refused);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await AsAppAsync("select levee_oauth_grant_scope('')", "")).Refused);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await AsAppAsync("select levee_oauth_grant_kind('public', 'x')", "")).Refused);
        // Named for the tenant from another tenant's transaction, or from the platform's.
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await AsAppAsync(Decide(tenant.Key!, key), "another")).Refused);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await AsAppAsync(Decide(tenant.Key!, key), tenant.Key!, platform: "on")).Refused);
        // Its own: sent, and a send's answer never carries the refresh token.
        Assert.Equal("send", (await AsAppAsync(Decide(tenant.Key!, key), tenant.Key!)).Answer);
        Assert.Equal(DBNull.Value, (await AsAppAsync(Decide(tenant.Key!, key, "refresh_token"), tenant.Key!)).Answer);
        // From a subscope of the tenant, by hand, for a row its table holds to the tenant's own scope: refused, never a grant of the subscope's.
        var live = WorkScope.Partitioned(tenant.Key!, "live");
        Assert.Equal(LeveeSchema.GrantElsewhereState, (await AsAppAsync(Decide(live, key), live)).Refused);
        // A table whose policy only looks like Levee's isolation keeps no grant, however it's asked: one 0.14.0 wrote, its key
        // cast to the column's type, among them.
        await LookalikesAsync(async () =>
        {
            Assert.Equal(LeveeSchema.GrantUnisolatedState, (await AsAppAsync(Decide(tenant.Key!, NewKey(), table: "oauth_shared_lookalike"), tenant.Key!)).Refused);
            Assert.Equal(LeveeSchema.GrantUnisolatedState, (await AsAppAsync(Decide(live, NewKey(), table: "oauth_partition_lookalike"), live)).Refused);
            Assert.Equal(LeveeSchema.GrantUnisolatedState, (await AsAppAsync(Decide(tenant.Key!, NewKey(), table: "oauth_partition_text_lookalike"), tenant.Key!)).Refused);
            Assert.Equal(LeveeSchema.GrantUnisolatedState, (await AsAppAsync(Decide(tenant.Key!, NewKey(), table: "oauth_cast_lookalike"), tenant.Key!)).Refused);
        });
        Assert.Equal(LeveeSchema.GrantUnisolatedState, (await AsAppAsync(Decide(tenant.Key!, NewKey(), table: "no_such_table"), tenant.Key!)).Refused);
        // A partition's read-only rows are the platform's to write, and a grant is never the platform's: none is kept on one.
        Assert.Equal(LeveeSchema.GrantUnisolatedState, (await AsAppAsync(Decide(tenant.Key!, NewKey(), table: "oauth_partition_read_only"), tenant.Key!)).Refused);
        Assert.Equal(LeveeSchema.GrantUnisolatedState, (await AsAppAsync(Decide(live, NewKey(), table: "oauth_partition_read_only"), live)).Refused);
        // A Guid owner's, compared as its text with the whole scope, keeps one.
        var firm = Guid.CreateVersion7().ToString();
        Assert.Equal(("required", (string?)null), await AsAppAsync(Decide(firm, NewKey(), table: "oauth_declared_guid"), firm));
    }

    /// <summary>
    /// A table whose policy reads Levee's calls once a row, as 0.17.2 wrote it, keeps its grants where it does read once a
    /// statement: a scope's in that scope, a partition's in the partition every subscope shares. Read once but loosened, none.
    /// </summary>
    [Fact]
    public async Task A_table_as_0_17_2_wrote_it_keeps_its_grant_where_its_isolation_says()
    {
        await TablesAsync();
        await postgres.ExecuteAsync($"""
            create table oauth_once_scope (id uuid primary key, tenant text not null);
            {LeveeSchema.Isolation("oauth_once_scope", "tenant")}
            {Bare.Alter("levee_scope", "oauth_once_scope", Bare.Owns("tenant", Bare.Scope))}
            create table oauth_once_partition (id uuid primary key, tenant uuid not null);
            {LeveeSchema.PartitionIsolation("oauth_once_partition", "tenant")}
            {Bare.Alter("levee_scope", "oauth_once_partition", Bare.Owns("tenant", Bare.Partition))}
            create table oauth_once_lookalike (id uuid primary key, tenant text not null);
            {LeveeSchema.Isolation("oauth_once_lookalike", "tenant")}
            {ReadOnce.Alter("levee_scope", "oauth_once_lookalike", $"{ReadOnce.Platform} or tenant = (select levee_scope())")}
            """);
        try
        {
            var firm = Guid.CreateVersion7().ToString();
            var (live, test) = (WorkScope.Partitioned(firm, "live"), WorkScope.Partitioned(firm, "test"));

            // Each subscope its own grant on a scope's table; one grant every subscope shares on a partition's.
            Assert.Equal((live, (string?)null), await AsAppAsync(Decide(live, NewKey(), "home", "oauth_once_scope"), live));
            Assert.Equal((test, (string?)null), await AsAppAsync(Decide(test, NewKey(), "home", "oauth_once_scope"), test));
            Assert.Equal((firm, (string?)null), await AsAppAsync(Decide(live, NewKey(), "home", "oauth_once_partition"), live));
            Assert.Equal((firm, (string?)null), await AsAppAsync(Decide(test, NewKey(), "home", "oauth_once_partition"), test));
            Assert.Equal(LeveeSchema.GrantUnisolatedState, (await AsAppAsync(Decide(firm, NewKey(), table: "oauth_once_lookalike"), firm)).Refused);
        }
        finally
        {
            await postgres.ExecuteAsync("drop table oauth_once_scope, oauth_once_partition, oauth_once_lookalike;");
        }
    }

    public static TheoryData<string, bool, bool> Holders()
    {
        var data = new TheoryData<string, bool, bool>();
        foreach (var partition in new[] { false, true })
        {
            data.Add("today's", partition, true);
            data.Add("as 0.17.2 wrote it", partition, true);
            data.Add("its scope's as 0.17.2 wrote it", partition, true);
            data.Add("its holder's as 0.17.2 wrote it", partition, true);
        }
        data.Add("a uuid's", false, true);
        data.Add("a uuid's, as 0.17.2 wrote it", false, true);
        // Each reading Levee's two holder functions and the holder's column alone, as the one Levee writes does.
        data.Add("case-blind", false, false);
        data.Add("without the project's rows", false, false);
        data.Add("half read once", false, false);
        data.Add("with no check", false, false);
        data.Add("with another check", false, false);
        return data;
    }

    /// <summary>
    /// A table held by holder inside its scope or its partition keeps its grants where that isolation says, its holder's policy
    /// proven whole as Levee's installer writes it, each policy read once a statement or as 0.17.2 wrote it: one that only reads what Levee's
    /// does keeps none.
    /// </summary>
    [Theory]
    [MemberData(nameof(Holders))]
    public async Task A_held_tables_grant_is_kept_only_where_its_holders_policy_is_levees_whole(string holder, bool partition, bool kept)
    {
        await TablesAsync();
        var (column, type) = holder.StartsWith("a uuid's", StringComparison.Ordinal) ? ("\"Holder\"", "uuid") : ("holder", "text");
        var scope = partition ? Bare.Partition : Bare.Scope;
        var (scopeBefore, holderBefore) = (Bare.Alter("levee_scope", "oauth_held", Bare.Owns("tenant", scope)),
            Bare.Alter("levee_holder", "oauth_held", Bare.Holder(column)));
        const string CaseBlind = "public.levee_holders_any() or holder is null or lower(holder) = lower(public.levee_holder())";
        var policies = holder switch
        {
            "as 0.17.2 wrote it" or "a uuid's, as 0.17.2 wrote it" => scopeBefore + holderBefore,
            "its scope's as 0.17.2 wrote it" => scopeBefore,
            "its holder's as 0.17.2 wrote it" => holderBefore,
            "case-blind" => ReadOnce.Alter("levee_holder", "oauth_held", CaseBlind),
            "without the project's rows" => ReadOnce.Alter("levee_holder", "oauth_held", ReadOnce.Holder("holder").Replace(" or holder is null", "", StringComparison.Ordinal)),
            "half read once" => ReadOnce.Alter("levee_holder", "oauth_held", ReadOnce.Holder("holder").Replace("(select nullif(public.levee_holder(), ''))", "nullif(public.levee_holder(), '')", StringComparison.Ordinal)),
            "with no check" => $"drop policy levee_holder on oauth_held; create policy levee_holder on oauth_held as restrictive using ({ReadOnce.Holder("holder")});",
            "with another check" => $"alter policy levee_holder on oauth_held using ({ReadOnce.Holder("holder")}) with check ({CaseBlind});",
            _ => "",
        };
        await postgres.ExecuteAsync($"""
            drop table if exists oauth_held;
            create table oauth_held (id uuid primary key, tenant text not null, {column} {type});
            {(partition ? LeveeSchema.PartitionIsolation("oauth_held", "tenant") : LeveeSchema.Isolation("oauth_held", "tenant"))}
            {LeveeSchema.HolderIsolation("oauth_held", column.Trim('"'))}
            {policies}
            """);
        try
        {
            var firm = Guid.CreateVersion7().ToString();
            var asked = partition ? WorkScope.Partitioned(firm, "live") : firm;

            var decided = await AsAppAsync(Decide(asked, NewKey(), "home", "oauth_held"), asked);

            Assert.Equal(kept ? (firm, null) : (null, LeveeSchema.GrantUnisolatedState), decided);
        }
        finally
        {
            await postgres.ExecuteAsync("drop table oauth_held;");
        }
    }

    [Fact]
    public async Task Tokens_reach_the_table_sealed()
    {
        await TablesAsync();
        using var host = Build();
        var (tenant, key) = (NewTenant(), NewKey());
        await ConnectAsync(new ComposedNode(host.Services), host.Services.GetRequiredService<OAuthGrants>(), tenant, key, "sealed-at-rest");

        Assert.Equal(1, await postgres.CountAsync("""
            select count(*) from levee_oauth_grant where connection = $1 and access_token is not null and refresh_token is not null
              and position(convert_to('access-sealed-at-rest', 'UTF8') in access_token) = 0 and position(convert_to('refresh-sealed-at-rest', 'UTF8') in refresh_token) = 0
            """, key.Connection));
    }

    [Fact]
    public async Task A_disconnect_commits_and_rolls_back_with_its_operation_and_what_was_kept_beside_it_stays()
    {
        await TablesAsync();
        using var host = Build();
        var node = new ComposedNode(host.Services);
        var grants = host.Services.GetRequiredService<OAuthGrants>();
        var (tenant, key) = (NewTenant(), NewKey());
        var read = await ConnectAsync(node, grants, tenant, key, "d0");

        // Claimed beside, then disconnected in the same unit, which rolls back: the claim stays committed, and its end there is refused
        // without waiting on the unit's own lock on the row.
        var claim = await node.InAsync(tenant, async call =>
        {
            var claimed = Assert.IsType<OAuthVerdict.Claimed>(await grants.DecideAsync(key, new OAuthAsk.Held(read.Generation, read.Issuance), TimeSpan.FromMilliseconds(500),
                Skew, call, Ct)).Claim;
            await grants.DisconnectAsync(key, call, Ct);
            Assert.IsType<OAuthVerdict.Required>(await grants.DecideAsync(key, new OAuthAsk.Fresh(), TimeSpan.FromSeconds(30), Skew, call, Ct));
            Assert.IsType<OAuthVerdict.Superseded>(await grants.RefreshedAsync(claimed, Issued("d1"), call).WaitAsync(TimeSpan.FromSeconds(5), Ct));
            Assert.IsType<OAuthVerdict.Superseded>(await grants.DecideAsync(key, new OAuthAsk.Held(read.Generation, null), TimeSpan.FromSeconds(30), Skew, call, Ct));
            Assert.Equal(OAuthHanded.Superseded, await grants.HandsAsync(key, read.Generation, call, Ct));
            Assert.StartsWith("oauth.conformance took a consent for acme_files's OAuth grant for a connection after disconnecting it in the same operation",
                Assert.Throws<InvalidOperationException>(() => TurnOf(grants.BeginConsentAsync(key, $"code-{Guid.CreateVersion7():N}", call, Ct)).GetAwaiter().GetResult()).Message,
                StringComparison.Ordinal);
            return claimed;
        }, Ct, rollBack: true);
        await claim.End.DisposeAsync();
        Assert.IsType<OAuthVerdict.Wait>(await DecideAsync(node, grants, tenant, key, new OAuthAsk.Fresh()));
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        // Its refresh token reached the wire, as far as anyone knows: spent, never handed out again.
        Assert.IsType<OAuthVerdict.Required>(await DecideAsync(node, grants, tenant, key, new OAuthAsk.Fresh()));

        // A code recorded in a unit that rolls back stays recorded.
        var code = $"code-{Guid.CreateVersion7():N}";
        Assert.NotNull(await node.InAsync(tenant, call => TurnOf(grants.BeginConsentAsync(key, code, call, Ct)), Ct, rollBack: true));
        Assert.Null(await node.InAsync(tenant, call => TurnOf(grants.BeginConsentAsync(key, code, call, Ct)), Ct));

        // Committed, a disconnect holds on another host's next send.
        var other = NewKey();
        await ConnectAsync(node, grants, tenant, other, "d2");
        await node.InAsync(tenant, async call => { await grants.DisconnectAsync(other, call, Ct); return 0; }, Ct);
        using var another = Build();
        Assert.IsType<OAuthVerdict.Required>(await DecideAsync(new ComposedNode(another.Services), another.Services.GetRequiredService<OAuthGrants>(), tenant, other,
            new OAuthAsk.Fresh()));
    }

    [Fact]
    public async Task An_access_token_ends_from_its_writes_arrival_however_long_it_waits_on_the_row()
    {
        await TablesAsync();
        using var host = Build();
        var node = new ComposedNode(host.Services);
        var grants = host.Services.GetRequiredService<OAuthGrants>();
        var (tenant, key) = (NewTenant(), NewKey());
        var turn = await node.InAsync(tenant, call => TurnOf(grants.BeginConsentAsync(key, $"code-{Guid.CreateVersion7():N}", call, Ct)), Ct);

        await using var owner = new NpgsqlConnection(postgres.Owner);
        await owner.OpenAsync(Ct);
        await using var holding = await owner.BeginTransactionAsync(Ct);
        await using (var hold = new NpgsqlCommand("select 1 from levee_oauth_grant where connection = $1 for update", owner, holding) { Parameters = { new() { Value = key.Connection } } })
        {
            await hold.ExecuteNonQueryAsync(Ct);
        }
        var ending = node.InAsync(tenant, call => grants.EndConsentAsync(key, turn!, Issued("waited", TimeSpan.FromSeconds(1)), call), Ct);
        await Task.Delay(TimeSpan.FromSeconds(2), Ct);
        await holding.CommitAsync(Ct);
        Assert.Equal(OAuthKept.Kept, await ending);

        // Kept, and ended by the time anything asks: refreshed, never sent.
        var decided = await DecideAsync(node, grants, tenant, key, new OAuthAsk.Fresh());
        await Assert.IsType<OAuthVerdict.Claimed>(decided).Claim.End.DisposeAsync();
    }

    [Fact]
    public async Task An_ordinary_owner_installs_the_writers_and_its_runtime_role_keeps_a_grant_through_them()
    {
        await postgres.ExecuteAsync("""
            create role oauth_owner login password 'oauth' nosuperuser nobypassrls;
            create role oauth_app login password 'oauth' nosuperuser nobypassrls;
            create schema oauth authorization oauth_owner;
            """);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Username = "oauth_owner", Password = "oauth" }.ConnectionString;
        await OwnerSetup.ExecuteAsync(owner, LeveeSchema.Create("oauth") + LeveeSchema.Grants("oauth_app", "oauth")
            + "create table oauth.c (id uuid primary key, tenant text not null);\n" + LeveeSchema.Isolation("oauth.c", "tenant", schema: "oauth"), Ct);
        await using var app = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(postgres.Owner) { Username = "oauth_app", Password = "oauth", SearchPath = "oauth" }.ConnectionString);
        await app.OpenAsync(Ct);

        async Task<object?> AsAppAsync(string sql)
        {
            await using var tx = await app.BeginTransactionAsync(Ct);
            await using (var set = new NpgsqlCommand("select set_config('levee.scope', 'acme', true), set_config('levee.platform', 'off', true)", app, tx))
            {
                await set.ExecuteNonQueryAsync(Ct);
            }
            await using var command = new NpgsqlCommand(sql, app, tx);
            var answer = await command.ExecuteScalarAsync(Ct);
            await tx.CommitAsync(Ct);
            return answer;
        }

        var (row, grant) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var at = $"'acme', 'acme_files', 'oauth', 'c', '{row}', '{grant}'";
        var turn = (long)(await AsAppAsync($"select turn from oauth.levee_oauth_consent_begin({at}, sha256('code'::bytea))"))!;
        Assert.Equal(true, await AsAppAsync($"select oauth.levee_oauth_consent_end({at}, {turn}, '\\x01', interval '1 hour', '\\x02')"));
        Assert.Equal("send", await AsAppAsync($"select verdict::text from oauth.levee_oauth_grant_decide({at}, 'send', null, null, null, null, null, null, null, interval '1 minute', interval '1 minute')"));
        Assert.Equal("claimed", await AsAppAsync($"select verdict::text from oauth.levee_oauth_grant_decide({at}, 'send', {turn}, 1, null, null, null, null, null, interval '1 minute', interval '1 minute')"));
        Assert.Equal(DBNull.Value, await AsAppAsync($"select turn from oauth.levee_oauth_consent_begin({at}, sha256('code'::bytea))"));
    }

    private static async Task<IReadOnlyList<string>> ProblemsAsync(IHost host, ILeveeStartCheck check)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await check.ProblemsAsync(scope.ServiceProvider, Ct);
    }

    [Fact]
    public async Task Before_its_upgrade_a_Host_keeping_grants_doesnt_start_and_after_it_does()
    {
        // Before 0.11.0 (no writers), and 0.11.0's own (no retirement): each refused until the upgrade.
        foreach (var removed in new[] { $"drop function {LeveeSchema.OAuthGrantFunctions("public")[0]}", $"drop table {LeveeSchema.OAuthRetiredTable} cascade" })
        {
            using var host = Build();
            await postgres.ExecuteAsync(removed);
            try
            {
                Assert.Contains(await ProblemsAsync(host, new IsolationAtStart<SampleDbContext>()),
                    p => p.Contains("acme_files authenticates by each connection's OAuth grant, and public's Levee schema lacks levee_oauth_grant", StringComparison.Ordinal));
            }
            finally
            {
                await postgres.ExecuteAsync(PostgresFixture.SchemaUpgrade + PostgresFixture.Grants);
            }
            Assert.DoesNotContain(await ProblemsAsync(host, new IsolationAtStart<SampleDbContext>()), p => p.Contains("OAuth grant", StringComparison.Ordinal));
        }

        // A Host with no provider keeping grants isn't refused for them. Each asked fresh: a Host that passed once isn't asked again.
        using var none = Build(uses: false);
        using var ungranted = Build();
        await postgres.ExecuteAsync($"revoke execute on function {LeveeSchema.OAuthGrantFunctions("public")[0]} from app");
        try
        {
            Assert.DoesNotContain(await ProblemsAsync(none, new IsolationAtStart<SampleDbContext>()), p => p.Contains("OAuth grant", StringComparison.Ordinal));
            Assert.Contains(await ProblemsAsync(ungranted, new IsolationAtStart<SampleDbContext>()),
                p => p.Contains("the runtime role isn't granted their writers", StringComparison.Ordinal));
        }
        finally
        {
            await postgres.ExecuteAsync(PostgresFixture.Grants);
        }
    }

    [Fact]
    public async Task A_runtime_role_that_could_read_a_grant_past_the_writers_doesnt_start_until_its_grants_run_again()
    {
        using var host = Build();
        await postgres.ExecuteAsync("grant select (connection) on levee_oauth_grant to app");
        try
        {
            Assert.Contains(await ProblemsAsync(host, new IsolationAtStart<SampleDbContext>()),
                p => p.Contains("acme_files authenticates by each connection's OAuth grant, and the runtime role holds a privilege on public.levee_oauth_grant itself", StringComparison.Ordinal));
        }
        finally
        {
            await postgres.ExecuteAsync(PostgresFixture.Grants);
        }
        Assert.DoesNotContain(await ProblemsAsync(host, new IsolationAtStart<SampleDbContext>()), p => p.Contains("OAuth grant", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Outside_Development_a_ring_each_node_keeps_for_itself_or_names_by_its_directory_is_refused()
    {
        using var defaults = Build(s => s.AddDataProtection());
        using var unnamed = Build(s => s.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(_ring)));
        using var ephemeral = Build(s => s.AddDataProtection().SetApplicationName("levee-oauth-tests").PersistKeysToFileSystem(new DirectoryInfo(_ring))
            .Services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider()));
        using var none = Build(_ => { });
        using var held = Build();
        using var development = Build(s => s.AddDataProtection(), environment: "Development");

        var refused = await ProblemsAsync(defaults, OAuthKeyRingAtStart.Instance);
        Assert.Contains(refused, p => p.StartsWith("acme_files authenticates by each connection's OAuth grant, sealed under the app's Data Protection key ring, and no repository keeps the ring", StringComparison.Ordinal));
        Assert.Contains(refused, p => p.Contains("no application name is set", StringComparison.Ordinal));
        Assert.Equal(["no application name is set"], [.. (await ProblemsAsync(unnamed, OAuthKeyRingAtStart.Instance)).Select(p => p.Contains("no application name is set", StringComparison.Ordinal) ? "no application name is set" : p)]);
        Assert.Contains(await ProblemsAsync(ephemeral, OAuthKeyRingAtStart.Instance), p => p.Contains("EphemeralDataProtectionProvider, that doesn't use the key ring", StringComparison.Ordinal));
        Assert.Contains(await ProblemsAsync(none, OAuthKeyRingAtStart.Instance), p => p.Contains("and none is registered", StringComparison.Ordinal));
        Assert.Empty(await ProblemsAsync(held, OAuthKeyRingAtStart.Instance));
        Assert.Empty(await ProblemsAsync(development, OAuthKeyRingAtStart.Instance));
    }

    [Fact]
    public async Task A_Host_keeping_grants_in_memory_or_nowhere_doesnt_start()
    {
        using var held = Build();
        using var memory = Build(s =>
        {
            s.AddDataProtection().SetApplicationName("levee-oauth-tests").PersistKeysToFileSystem(new DirectoryInfo(_ring));
            s.AddSingleton<IOAuthGrantLedger>(new OAuthGrantsInMemory(TimeProvider.System));
        });
        var bare = new ServiceCollection();
        bare.AddSingleton(new OAuthGrantUse("acme_files"));
        await using var nowhere = bare.BuildServiceProvider();

        Assert.Empty(await ProblemsAsync(held, OAuthGrantStoreAtStart.Instance));
        Assert.Equal(["acme_files authenticates by each connection's OAuth grant, kept here in a store that a restart loses (one in memory, a test's), and a rotated "
            + "refresh token lost is a grant lost. Fix: compose the app's database with AddLeveePostgres<YourDbContext>(); keep the in-memory store to tests."],
            await ProblemsAsync(memory, OAuthGrantStoreAtStart.Instance));
        Assert.StartsWith("acme_files authenticates by each connection's OAuth grant, and no store of Levee's keeps grants between nodes here.",
            Assert.Single(await OAuthGrantStoreAtStart.Instance.ProblemsAsync(nowhere, Ct)), StringComparison.Ordinal);
        // As the Host starts, not just when asked.
        var start = await Assert.ThrowsAsync<InvalidOperationException>(() => memory.StartAsync(Ct));
        Assert.Contains("kept here in a store that a restart loses", start.Message, StringComparison.Ordinal);
    }
}
