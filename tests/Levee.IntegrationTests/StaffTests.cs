using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// The platform's staff: granted and revoked in its write, matched by Levee's staff unit to the first person who signs in
/// with an address's grant and to each one with a verified email at a domain's, held to the grant as it is now. As the
/// runtime role, never the owner.
/// </summary>
public sealed class StaffTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly SystemPrincipal Admin = new("platform-admin");

    private async Task<(string App, string Owner)> DatabaseAsync()
    {
        var name = $"staff_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        return (app, new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString);
    }

    private static IHost Build(string app, bool declared = true)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(app));
        builder.Services.AddLeveeOperations(builder.Configuration, o =>
        {
            if (declared)
            {
                o.Staff();
            }
        });
        builder.Services.AddDbContext<Sample.Adapters.SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<Sample.Adapters.SampleDbContext>();
        builder.Services.AddSingleton<IAccessPolicy, StaffAccess>();
        return builder.Build();
    }

    private static async Task<StaffSeen> GrantAsync(Dispatcher dispatcher, string? address = null, string? domain = null)
    {
        var granted = address is not null
            ? await dispatcher.SendAsync(new GrantStaff(address), Admin, Ct)
            : await dispatcher.SendAsync(new GrantStaffDomain(domain!), Admin, Ct);
        Assert.True(granted.IsSuccess, granted.Error?.Message);
        return granted.Value;
    }

    private static async Task OwnerAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task An_address_grant_matches_the_first_to_sign_in_with_it_a_domain_grant_each_and_a_revoked_grant_no_one()
    {
        var (app, _) = await DatabaseAsync();
        using var host = Build(app);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var staff = new StaffUnit(dispatcher);
        var (ada, bo, cy, di) = (Unique("ada"), Unique("bo"), Unique("cy"), Unique("di"));

        var byAddress = await GrantAsync(dispatcher, address: " Ada@Corp.test ");
        var again = await GrantAsync(dispatcher, address: "ada@corp.test");
        var byDomain = await GrantAsync(dispatcher, domain: "@Team.Corp.test");
        var first = await staff.MatchAsync(ada, ["ADA@CORP.TEST"], Ct);
        var second = await staff.MatchAsync(bo, ["ADA@CORP.TEST"], Ct);
        var later = await staff.MatchAsync(ada, [], Ct);
        var (cys, dis) = (await staff.MatchAsync(cy, ["CY@TEAM.CORP.TEST"], Ct), await staff.MatchAsync(di, ["+15550100", "DI@TEAM.CORP.TEST"], Ct));
        var listed = (await dispatcher.SendAsync(new ListStaff(), Admin, Ct)).Value;

        Assert.Equal((byAddress.Id, StaffTarget.Address, "ADA@CORP.TEST"), (again.Id, byAddress.Target, byAddress.To));
        Assert.Empty(byAddress.Subjects);
        Assert.Equal((StaffTarget.Domain, "TEAM.CORP.TEST"), (byDomain.Target, byDomain.To));
        Assert.Equal((byAddress.Id, (Guid?)null, byAddress.Id), (first, second, later));
        Assert.Equal((byDomain.Id, byDomain.Id), (cys, dis));
        Assert.Equal([ada], listed.Single(g => g.Id == byAddress.Id).Subjects);
        Assert.Equal(new[] { cy, di }.Order(StringComparer.Ordinal), listed.Single(g => g.Id == byDomain.Id).Subjects.Order(StringComparer.Ordinal));
        Assert.True(await staff.LiveAsync(byDomain.Id, cy, Ct));
        Assert.False(await staff.LiveAsync(byDomain.Id, bo, Ct));

        Assert.True((await dispatcher.SendAsync(new RevokeStaff(byDomain.Id), Admin, Ct)).Value);
        Assert.False((await dispatcher.SendAsync(new RevokeStaff(byDomain.Id), Admin, Ct)).Value);
        Assert.False(await staff.LiveAsync(byDomain.Id, cy, Ct));
        Assert.Null(await staff.MatchAsync(cy, ["CY@TEAM.CORP.TEST"], Ct));
        // Granted again, it's a grant of its own: what the revoked one issued stays revoked.
        var regranted = await GrantAsync(dispatcher, domain: "team.corp.test");
        Assert.Equal(regranted.Id, await staff.MatchAsync(cy, ["CY@TEAM.CORP.TEST"], Ct));
        Assert.False(await staff.LiveAsync(byDomain.Id, cy, Ct));
    }

    [Fact]
    public async Task A_person_staff_by_a_domain_takes_an_address_grant_made_since_so_no_one_else_can()
    {
        var (app, _) = await DatabaseAsync();
        using var host = Build(app);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var staff = new StaffUnit(dispatcher);
        var (ada, bo) = (Unique("ada"), Unique("bo"));
        var byDomain = await GrantAsync(dispatcher, domain: "corp.test");
        var before = await staff.MatchAsync(ada, ["ADA@CORP.TEST"], Ct);

        var byAddress = await GrantAsync(dispatcher, address: "ada@corp.test");
        var again = await staff.MatchAsync(ada, ["ADA@CORP.TEST"], Ct);
        Assert.True((await dispatcher.SendAsync(new RevokeStaff(byDomain.Id), Admin, Ct)).Value);
        var bos = await staff.MatchAsync(bo, ["ADA@CORP.TEST"], Ct);
        var adas = await staff.MatchAsync(ada, [], Ct);

        Assert.Equal((byDomain.Id, byDomain.Id), (before, again));
        Assert.Null(bos);
        Assert.Equal(byAddress.Id, adas);
        Assert.Equal([ada], (await dispatcher.SendAsync(new ListStaff(), Admin, Ct)).Value.Single(g => g.Id == byAddress.Id).Subjects);
    }

    [Fact]
    public async Task Two_first_sign_ins_with_one_address_at_once_take_its_grant_once()
    {
        var (app, _) = await DatabaseAsync();
        using var host = Build(app);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var staff = new StaffUnit(dispatcher);
        var grant = await GrantAsync(dispatcher, address: "shared@corp.test");

        var matched = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => staff.MatchAsync(Unique($"p{i}"), ["SHARED@CORP.TEST"], Ct)));

        Assert.Equal(grant.Id, Assert.Single(matched, m => m is not null));
    }

    [Fact]
    public async Task One_persons_sign_ins_at_once_all_find_the_grant_one_of_them_took()
    {
        var (app, _) = await DatabaseAsync();
        using var host = Build(app);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var staff = new StaffUnit(dispatcher);
        var grant = await GrantAsync(dispatcher, address: "twice@corp.test");
        var subject = Unique("twice");

        var matched = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => staff.MatchAsync(subject, ["TWICE@CORP.TEST"], Ct)));

        Assert.All(matched, m => Assert.Equal(grant.Id, m));
    }

    [Fact]
    public async Task A_domains_grant_is_matched_by_a_mailboxs_host_never_by_an_at_inside_its_quoted_local_part()
    {
        var (app, _) = await DatabaseAsync();
        using var host = Build(app);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var staff = new StaffUnit(dispatcher);
        var grant = await GrantAsync(dispatcher, domain: "inside.corp.test");
        var quoted = Addresses.Canonical("\"x@inside.corp.test@y\"@attacker.test");

        Assert.NotNull(quoted);
        Assert.Null(await staff.MatchAsync(Unique("mallory"), [quoted!], Ct));
        Assert.Equal(grant.Id, await staff.MatchAsync(Unique("zoe"), [Addresses.Canonical("\"a@b\"@inside.corp.test")!], Ct));
    }

    [Fact]
    public async Task Only_the_platforms_write_grants_and_only_levees_staff_unit_matches()
    {
        var (app, _) = await DatabaseAsync();
        using var host = Build(app);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        await GrantAsync(dispatcher, address: "eve@corp.test");

        // A run-time check of Levee's: refused as internal, its message in the log.
        var inTenant = await dispatcher.SendAsync(new GrantStaffInTenant("acme", "eve@corp.test"), new Member("ada", "acme"), Ct);
        var outside = await dispatcher.SendAsync(new GrantStaffOutside("mallory@corp.test"), Admin, Ct);
        var notADomain = await dispatcher.SendAsync(new GrantStaffDomain("corp"), Admin, Ct);
        await using var connection = new NpgsqlConnection(app);
        await connection.OpenAsync(Ct);
        var direct = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var command = new NpgsqlCommand("select levee_staff_match('mallory', array['EVE@CORP.TEST'])", connection);
            await command.ExecuteScalarAsync(Ct);
        });
        var table = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var command = new NpgsqlCommand("select count(*) from levee_staff", connection);
            await command.ExecuteScalarAsync(Ct);
        });

        Assert.Equal(LeveeErrors.Internal, inTenant.Error?.Code);
        Assert.Equal(StaffChecks.OutsidePlatform.Format("staff.grant_outside", "grant staff", "without declaring a write",
            "grant and revoke staff in the platform's write (Platform = true, Effects = Effects.Write)"), outside.Value);
        Assert.DoesNotContain((await dispatcher.SendAsync(new ListStaff(), Admin, Ct)).Value, g => g.To == "mallory@corp.test");
        Assert.Equal(LeveeErrors.InvalidInput, notADomain.Error?.Code);
        Assert.Equal(("42501", "42501"), (direct.SqlState, table.SqlState));
    }

    [Fact]
    public async Task Staffs_admission_answers_as_a_match_would_and_matches_no_one_and_only_levees_staff_unit_asks_it()
    {
        var (app, _) = await DatabaseAsync();
        using var host = Build(app);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var staff = new StaffUnit(dispatcher);
        var byAddress = await GrantAsync(dispatcher, address: "Ada@Corp.test");
        var byPhone = await GrantAsync(dispatcher, address: "+1 (555) 010-0100");
        var byDomain = await GrantAsync(dispatcher, domain: "inside.corp.test");
        var revoked = await GrantAsync(dispatcher, domain: "gone.corp.test");
        Assert.True((await dispatcher.SendAsync(new RevokeStaff(revoked.Id), Admin, Ct)).Value);
        string[] Canonical(string address) => [Addresses.Canonical(address)!];

        var admitted = new[]
        {
            await staff.AdmitsAsync(Canonical(" ADA@corp.TEST "), Ct),
            await staff.AdmitsAsync(Canonical("+15550100100"), Ct),
            await staff.AdmitsAsync(Canonical("Zoe@Inside.Corp.Test"), Ct),
            await staff.AdmitsAsync(Canonical("\"a@b\"@inside.corp.test"), Ct),
        };
        var refused = new[]
        {
            await staff.AdmitsAsync(Canonical("\"x@inside.corp.test@y\"@attacker.test"), Ct),
            await staff.AdmitsAsync(Canonical("eve@gone.corp.test"), Ct),
            await staff.AdmitsAsync(Canonical("eve@sub.inside.corp.test"), Ct),
            await staff.AdmitsAsync([], Ct),
        };
        var listed = (await dispatcher.SendAsync(new ListStaff(), Admin, Ct)).Value;
        await staff.MatchAsync(Unique("ada"), Canonical("ada@corp.test"), Ct);
        var taken = await staff.AdmitsAsync(Canonical("ada@corp.test"), Ct);
        await using var connection = new NpgsqlConnection(app);
        await connection.OpenAsync(Ct);
        var direct = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var command = new NpgsqlCommand("select levee_staff_admits(array['ADA@CORP.TEST'])", connection);
            await command.ExecuteScalarAsync(Ct);
        });

        Assert.All(admitted, Assert.True);
        Assert.All(refused, Assert.False);
        Assert.All(listed.Where(g => g.Id == byAddress.Id || g.Id == byPhone.Id || g.Id == byDomain.Id), g => Assert.Empty(g.Subjects));
        Assert.False(taken);
        Assert.Equal("42501", direct.SqlState);
    }

    /// <summary>
    /// 0.24.1's identity schema (4) adds only <c>levee_staff_admits</c>: a 0.24.0 installation (3) refuses a Host's start until the
    /// owner runs the modules and the grants, and then the runtime role matches and admits through Levee's staff unit.
    /// </summary>
    [Fact]
    public async Task An_identity_installation_of_version_3_refuses_the_start_until_its_modules_and_grants_run_then_matches_and_admits()
    {
        var (app, owner) = await DatabaseAsync();
        StaffSeen grant;
        using (var granting = Build(app))
        {
            grant = await GrantAsync(granting.Services.GetRequiredService<Dispatcher>(), domain: "upgraded.corp.test");
        }
        await OwnerAsync(owner, $"""
            drop function levee_staff_admits(text[]);
            delete from levee_module_function where module = '{IdentityModuleSchema.Name}' and function = 'public.levee_staff_admits(text[])';
            update levee_module set version = 3 where name = '{IdentityModuleSchema.Name}';
            """);
        using (var older = Build(app))
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => older.StartAsync(Ct));
            Assert.Contains(PostgresChecks.ModuleOlder.Format(IdentityModuleSchema.Name, "public", 3, IdentityModuleSchema.Version), refused.Message, StringComparison.Ordinal);
        }

        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + LeveeSchema.Grants("app"));
        using var host = Build(app);
        await host.StartAsync(Ct);
        var staff = new StaffUnit(host.Services.GetRequiredService<Dispatcher>());

        Assert.True(await staff.AdmitsAsync(["ADA@UPGRADED.CORP.TEST"], Ct));
        Assert.Equal(grant.Id, await staff.MatchAsync(Unique("ada"), ["ADA@UPGRADED.CORP.TEST"], Ct));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_kept_read_reaching_the_staff_list_through_another_is_never_kept_past_a_sign_in()
    {
        var (app, _) = await DatabaseAsync();
        using var host = Build(app);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        await GrantAsync(dispatcher, address: "fay@corp.test");
        var fay = Unique("fay");

        var before = await dispatcher.SendAsync(new KeptStaff("acme"), new Member("ada", "acme"), Ct);
        // Matched as she signs in, outside any operation, so no generation moves: only an answer never kept sees her.
        await new StaffUnit(dispatcher).MatchAsync(fay, ["FAY@CORP.TEST"], Ct);
        var after = await dispatcher.SendAsync(new KeptStaff("acme"), new Member("ada", "acme"), Ct);

        Assert.True(before.IsSuccess, before.Error?.Message);
        Assert.Empty(before.Value);
        Assert.Equal([fay], after.Value);
    }

    [Fact]
    public async Task Staff_undeclared_are_refused_at_their_first_grant_and_a_Host_composing_them_needs_the_module_granted()
    {
        var (app, owner) = await DatabaseAsync();
        using (var undeclared = Build(app, declared: false))
        {
            await undeclared.StartAsync(Ct);
            var refused = await undeclared.Services.GetRequiredService<Dispatcher>().SendAsync(new GrantStaff("eve@corp.test"), Admin, Ct);
            Assert.Equal(LeveeErrors.Internal, refused.Error?.Code);
            await undeclared.StopAsync(Ct);
        }
        await OwnerAsync(owner, "revoke execute on function levee_staff_live(uuid, text) from app");
        using (var ungranted = Build(app))
        {
            var unstarted = await Assert.ThrowsAsync<InvalidOperationException>(() => ungranted.StartAsync(Ct));
            Assert.Contains("isn't granted public.levee_staff_live(uuid, text) of Levee's module identity", unstarted.Message, StringComparison.Ordinal);
        }
        await OwnerAsync(owner, "drop function levee_staff_live(uuid, text)");
        using var dropped = Build(app);
        Assert.Contains("of Levee's module identity", (await Assert.ThrowsAsync<InvalidOperationException>(() => dropped.StartAsync(Ct))).Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// An approval's spend holds its staff member's grant to the approved call's commit: a revocation sent while the call runs
    /// commits after its write, and one in flight as the call spends commits first, leaving no grant to spend under.
    /// </summary>
    [Fact]
    public async Task A_revocation_commits_before_an_approvals_spend_or_after_the_call_it_approved_never_between()
    {
        var (app, owner) = await DatabaseAsync();
        using var host = Build(app);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var staff = new StaffUnit(dispatcher);
        var (ada, bo) = (Unique("ada"), Unique("bo"));
        var adas = await GrantAsync(dispatcher, address: "ada@corp.test");
        var bos = await GrantAsync(dispatcher, address: "bo@corp.test");
        await staff.MatchAsync(ada, ["ADA@CORP.TEST"], Ct);
        await staff.MatchAsync(bo, ["BO@CORP.TEST"], Ct);
        await OwnerAsync(owner, $$"""
            insert into levee_staff_approval (id, subject, operation, scope, hash, input, approved_at)
              values ('{{Guid.CreateVersion7()}}', '{{ada}}', 'ops.forget', 'platform', 'h', '{}', now()),
                     ('{{Guid.CreateVersion7()}}', '{{bo}}', 'ops.forget', 'platform', 'h', '{}', now())
            """);
        await using var call = new NpgsqlConnection(app);
        await call.OpenAsync(Ct);

        // Spent first: the revocation waits for the call's commit.
        bool spentFirst;
        Task<Result<bool>> revokingAfter;
        await using (var spending = await call.BeginTransactionAsync(Ct))
        {
            spentFirst = await SpendAsync(call, spending, ada);
            revokingAfter = dispatcher.SendAsync(new RevokeStaff(adas.Id), Admin, Ct);
            await WaitingAsync(owner, "levee_staff_revoke");
            await spending.CommitAsync(Ct);
        }
        var revokedAfter = await revokingAfter;

        // Revoked first, not yet committed: the spend waits for it, then finds no grant.
        await using var platform = new NpgsqlConnection(app);
        await platform.OpenAsync(Ct);
        await using var revoking = await platform.BeginTransactionAsync(Ct);
        await using (var revoke = new NpgsqlCommand(
            $"select set_config('levee.platform', 'on', true), set_config('levee.subject', 'platform-admin', true), levee_staff_revoke('{bos.Id}')", platform, revoking))
        {
            await revoke.ExecuteNonQueryAsync(Ct);
        }
        bool spentAfterRevoke;
        await using (var spending = await call.BeginTransactionAsync(Ct))
        {
            var spend = SpendAsync(call, spending, bo);
            await WaitingAsync(owner, "levee_staff_approval_spend");
            await revoking.CommitAsync(Ct);
            spentAfterRevoke = await spend;
            await spending.CommitAsync(Ct);
        }

        Assert.True(spentFirst);
        Assert.True(revokedAfter.Value);
        Assert.False(spentAfterRevoke);
    }

    private static async Task<bool> SpendAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string subject)
    {
        await using var spend = new NpgsqlCommand(
            "select set_config('levee.subject', $1, true), levee_staff_approval_spend($1, null::text, null::text, null::uuid, 'ops.forget', 'platform', 'h', '{}'::jsonb)",
            connection, transaction) { Parameters = { new() { Value = subject } } };
        await using var read = await spend.ExecuteReaderAsync(Ct);
        await read.ReadAsync(Ct);
        return read.GetBoolean(1);
    }

    /// <summary>Until a statement calling <paramref name="function"/> waits on a lock another transaction holds.</summary>
    private static async Task WaitingAsync(string owner, string function)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (true)
        {
            await using var waiting = new NpgsqlCommand(
                $"select exists (select from pg_stat_activity where wait_event_type = 'Lock' and query like '%{function}%' and pid <> pg_backend_pid())", connection);
            if ((bool)(await waiting.ExecuteScalarAsync(Ct))!)
            {
                return;
            }
            Assert.True(DateTime.UtcNow < deadline, $"No call of {function} waited on the other transaction's lock.");
            await Task.Delay(50, Ct);
        }
    }

    private static string Unique(string name) => $"{name}-{Guid.NewGuid():N}";
}

[Refuses("access.denied")]
internal sealed class StaffAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult(request.Principal switch
        {
            SystemPrincipal { Subject: "platform-admin" } => null,
            Member => null,
            _ => Error.Forbidden("access.denied", "No."),
        });
}
