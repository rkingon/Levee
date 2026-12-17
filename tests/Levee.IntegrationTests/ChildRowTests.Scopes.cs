using System.Globalization;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Sample.Contracts;
using Sample.Domain;

namespace Levee.IntegrationTests;

public sealed partial class ChildRowTests
{
    /// <summary>
    /// A crew's hand polled per child by a key that isn't its own to its crew: one of the same owner would name another crew's
    /// connection, so it's refused at start; by its own key, it isn't.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_part_polled_by_a_key_other_than_its_own_roots_fails_the_hosts_start(bool own)
    {
        const string Crews = "polled_crews";
        const string Hands = "polled_hands";
        if (await postgres.CountAsync("select count(*) from pg_class where relname = $1", Crews) == 0)
        {
            await postgres.ExecuteAsync($"""
                create table {Crews} (id uuid primary key, tenant text not null);
                {LeveeSchema.Isolation(Crews, "tenant")}
                create table {Hands} (id uuid primary key, crew_id uuid not null references {Crews} (id) on delete cascade, tenant text not null);
                {LeveeSchema.Isolation(Hands, "tenant")}
                {LeveeSchema.ChildOf(Hands, "crew_id", Crews, "id", "tenant")}
                """);
        }
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<PolledCrewsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<PolledCrewsDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddLeveeInbound<CrewHooks, CrewEvent>("crews", o =>
        {
            o.PollFrom<Crew>();
            if (own)
            {
                o.PolledPer<Crew, Hand>(h => h.CrewId, h => h.Tenant);
            }
            else
            {
                o.PolledPer<Crew, Hand>(h => h.Id, h => h.Tenant);
            }
            o.PolledBy<CrewHooks>(TimeSpan.FromHours(1));
        });
        using var host = builder.Build();

        var problems = new List<string>();
        foreach (var check in host.Services.GetServices<ILeveeStartCheck>())
        {
            problems.AddRange(await check.ProblemsAsync(host.Services, Ct));
        }

        const string Refused = "The inbound source crews polls Hand per child of Crew by Id, but Hand is a part of Crew's aggregate";
        if (own)
        {
            Assert.DoesNotContain(problems, p => p.Contains("is a part of", StringComparison.Ordinal));
        }
        else
        {
            Assert.Contains(problems, p => p.StartsWith(Refused, StringComparison.Ordinal) && p.Contains("o.PolledPer<Crew, Hand>(c => c.CrewId", StringComparison.Ordinal));
        }
    }

    public static TheoryData<string, string> Unheld() => new()
    {
        { nameof(UnkeyedCrewsDb), "unkeyed_hands, where Crew's Hands are kept, has no validated key to unkeyed_crews, over columns that can't be null, of Crew's id and its scope (tenant)" },
        { nameof(SharedCrewsDb), "shared_hands, where Crew's Hands are kept, isn't held by the policies shared_crews is" },
        { nameof(NullableCrewsDb), "nullable_hands, where Crew's Hands are kept, has no validated key to nullable_crews, over columns that can't be null" },
        { nameof(UnvalidatedCrewsDb), "unvalidated_hands, where Crew's Hands are kept, has no validated key to unvalidated_crews, over columns that can't be null" },
    };

    [Theory]
    [MemberData(nameof(Unheld))]
    public async Task A_child_table_not_held_to_its_roots_scope_fails_the_hosts_start(string context, string refused)
    {
        var prefix = context.Replace("CrewsDb", "", StringComparison.Ordinal).ToLowerInvariant();
        var (crews, hands) = ($"{prefix}_crews", $"{prefix}_hands");
        if (await postgres.CountAsync("select count(*) from pg_class where relname = $1", crews) == 0)
        {
            var held = context switch
            {
                nameof(UnkeyedCrewsDb) => LeveeSchema.Isolation(hands, "tenant"),
                nameof(SharedCrewsDb) => LeveeSchema.Shared(hands) + LeveeSchema.ChildOf(hands, "crew_id", crews, "id", "tenant"),
                // A key Postgres never checked against the rows already there.
                nameof(UnvalidatedCrewsDb) => LeveeSchema.Isolation(hands, "tenant")
                    + $"alter table {crews} add unique (id, tenant); alter table {hands} add foreign key (crew_id, tenant) references {crews} (id, tenant) not valid;",
                _ => LeveeSchema.Isolation(hands, "tenant") + LeveeSchema.ChildOf(hands, "crew_id", crews, "id", "tenant"),
            };
            await postgres.ExecuteAsync($"""
                create table {crews} (id uuid primary key, tenant text not null);
                {LeveeSchema.Isolation(crews, "tenant")}
                create table {hands} (id uuid primary key, crew_id uuid not null references {crews} (id) on delete cascade,
                  tenant text {(context == nameof(NullableCrewsDb) ? "" : "not null")});
                {held}
                """);
        }
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        void Use<TContext>()
            where TContext : DbContext
        {
            builder.Services.AddDbContext<TContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
            builder.Services.AddLeveePostgres<TContext>();
        }
        switch (context)
        {
            case nameof(UnkeyedCrewsDb):
                Use<UnkeyedCrewsDb>();
                break;
            case nameof(SharedCrewsDb):
                Use<SharedCrewsDb>();
                break;
            case nameof(NullableCrewsDb):
                Use<NullableCrewsDb>();
                break;
            default:
                Use<UnvalidatedCrewsDb>();
                break;
        }
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();

        var failure = await Record.ExceptionAsync(() => host.StartAsync(Ct));

        Assert.IsType<InvalidOperationException>(failure);
        Assert.Contains(refused, failure.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: ", failure.Message, StringComparison.Ordinal);
    }
    /// <summary>
    /// The shape end to end, two firms: each reads and writes its own staff alone, through the pipeline, and a write of a staffer
    /// under the other firm is refused by the database as well as hidden by it.
    /// </summary>
    [Fact]
    public async Task Two_firms_that_are_their_scopes_each_read_and_write_their_own_staff_alone()
    {
        await A_child_of_a_root_that_is_its_scope_is_held_by_its_key_to_it("firm_id", null);
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<FirmsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<FirmsDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Logging.AddProvider(_logs);
        using var host = builder.Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, globex) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var (ada, grace) = (new Member($"ada@{acme}", acme.ToString()), new Member($"grace@{globex}", globex.ToString()));
        Assert.True((await dispatcher.SendAsync(new OpenFirm(acme, "Acme"), ada, Ct)).IsSuccess, Logged);
        Assert.True((await dispatcher.SendAsync(new OpenFirm(globex, "Globex"), grace, Ct)).IsSuccess, Logged);

        await dispatcher.SendAsync(new HireStaffer(acme, acme, "one@acme.example"), ada, Ct);
        await dispatcher.SendAsync(new HireStaffer(acme, acme, "two@acme.example"), ada, Ct);
        await dispatcher.SendAsync(new HireStaffer(globex, globex, "one@globex.example"), grace, Ct);
        var across = await dispatcher.SendAsync(new HireStaffer(globex, acme, "spy@globex.example"), grace, Ct);
        var acmes = await dispatcher.SendAsync(new FirmStaff(acme), ada, Ct);
        var globexes = await dispatcher.SendAsync(new FirmStaff(globex), grace, Ct);

        Assert.Equal("probe.no_firm", across.Error?.Code);
        Assert.Equal(["one@acme.example", "two@acme.example"], acmes.Value);
        Assert.Equal(["one@globex.example"], globexes.Value);
        // Past the pipeline, the app's role in Globex's scope can't put a staffer under Acme, nor see Acme's.
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var tx = await app.BeginTransactionAsync(Ct);
        await using (var scoped = new NpgsqlCommand($"select set_config('levee.scope', '{globex}', true)", app, tx))
        {
            await scoped.ExecuteNonQueryAsync(Ct);
        }
        await using (var seen = new NpgsqlCommand($"select count(*) from firm_staff where firm_id = '{acme}'", app, tx))
        {
            Assert.Equal(0L, await seen.ExecuteScalarAsync(Ct));
        }
        await using var planted = new NpgsqlCommand($"insert into firm_staff (id, firm_id, email) values (gen_random_uuid(), '{acme}', 'planted@globex.example')", app, tx);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => planted.ExecuteNonQueryAsync(Ct))).SqlState);
    }

    /// <summary>
    /// A root that is its scope, its child keyed to it by an equality of the app's own on the id: the id is the scope's own
    /// pair, so the key could hold a child under another tenant's firm, and the start refuses it.
    /// </summary>
    [Fact]
    public async Task A_child_keyed_to_a_root_that_is_its_scope_by_an_equality_of_the_apps_own_is_refused()
    {
        if (await postgres.CountAsync("select count(*) from pg_class where relname = $1", "compared_firms") == 0)
        {
            await postgres.ExecuteAsync($"""
                create function compared_uuid_eq(uuid, uuid) returns boolean language sql immutable as $$ select $1 = $2 $$;
                create function compared_uuid_lt(uuid, uuid) returns boolean language sql immutable as $$ select $1 < $2 $$;
                create function compared_uuid_le(uuid, uuid) returns boolean language sql immutable as $$ select $1 <= $2 $$;
                create function compared_uuid_gt(uuid, uuid) returns boolean language sql immutable as $$ select $1 > $2 $$;
                create function compared_uuid_ge(uuid, uuid) returns boolean language sql immutable as $$ select $1 >= $2 $$;
                create operator public.=^= (leftarg = uuid, rightarg = uuid, function = compared_uuid_eq);
                create operator public.<^< (leftarg = uuid, rightarg = uuid, function = compared_uuid_lt);
                create operator public.<=^ (leftarg = uuid, rightarg = uuid, function = compared_uuid_le);
                create operator public.>^> (leftarg = uuid, rightarg = uuid, function = compared_uuid_gt);
                create operator public.>=^ (leftarg = uuid, rightarg = uuid, function = compared_uuid_ge);
                create operator class compared_uuid_ops for type uuid using btree as
                  operator 1 <^<, operator 2 <=^, operator 3 =^=, operator 4 >=^, operator 5 >^>, function 1 uuid_cmp(uuid, uuid);
                create table compared_firms (id uuid not null, name text not null);
                create unique index compared_firms_id on compared_firms (id compared_uuid_ops);
                {LeveeSchema.Isolation("compared_firms", "id")}
                create table compared_firm_staff (id uuid primary key, firm_id uuid not null references compared_firms (id) on delete cascade, email text not null);
                {LeveeSchema.Isolation("compared_firm_staff", "firm_id")}
                """);
        }
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<ComparedFirmsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<ComparedFirmsDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();

        var failure = await Record.ExceptionAsync(() => host.StartAsync(Ct));

        Assert.Contains("compared_firm_staff, where Firm's Staff are kept, is keyed to compared_firms by an equality of the app's own on the scope (=^=(uuid,uuid))",
            failure?.Message ?? "", StringComparison.Ordinal);
    }

    /// <summary>
    /// A root that is its scope (a firm, whose id is the tenant's): its child is isolated on its own key to the root, which is
    /// the root's scope column, so no copy of the scope is kept and the key holds the child to it.
    /// </summary>
    [Theory]
    [InlineData("firm_id", null)]
    [InlineData("id", "own_firm_staff, where Firm's Staff are kept, isn't held by the policies own_firms is")]
    public async Task A_child_of_a_root_that_is_its_scope_is_held_by_its_key_to_it(string childScope, string? refused)
    {
        var (firms, staff) = refused is null ? ("firms", "firm_staff") : ("own_firms", "own_firm_staff");
        if (await postgres.CountAsync("select count(*) from pg_class where relname = $1", firms) == 0)
        {
            await postgres.ExecuteAsync($"""
                create table {firms} (id uuid primary key, name text not null);
                {LeveeSchema.Isolation(firms, "id")}
                create table {staff} (id uuid primary key, firm_id uuid not null references {firms} (id) on delete cascade, email text not null);
                {LeveeSchema.Isolation(staff, childScope)}
                """);
        }
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        if (refused is null)
        {
            builder.Services.AddDbContext<FirmsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
            builder.Services.AddLeveePostgres<FirmsDb>();
        }
        else
        {
            builder.Services.AddDbContext<OwnFirmsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
            builder.Services.AddLeveePostgres<OwnFirmsDb>();
        }
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();

        var failure = await Record.ExceptionAsync(() => host.StartAsync(Ct));

        if (refused is null)
        {
            Assert.Null(failure);
            await host.StopAsync(Ct);
        }
        else
        {
            Assert.Contains(refused, failure?.Message ?? "", StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Root and child read once a statement, the child's key column named as Levee's function and the alias Postgres prints for
    /// its subquery: mapped to the root's column, the child's policies are the root's.
    /// </summary>
    [Fact]
    public async Task A_child_read_once_a_statement_is_held_by_its_roots_policies_whatever_its_key_column_is_named()
    {
        if (await postgres.CountAsync("select count(*) from pg_class where relname = 'namesake_firms'") == 0)
        {
            await postgres.ExecuteAsync($"""
                create table namesake_firms (id uuid primary key, name text not null);
                {LeveeSchema.Isolation("namesake_firms", "id")}
                create table namesake_firm_staff (id uuid primary key, levee_platform uuid not null references namesake_firms (id) on delete cascade, email text not null);
                {LeveeSchema.Isolation("namesake_firm_staff", "levee_platform")}
                """);
        }
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<NamesakeFirmsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<NamesakeFirmsDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();

        await host.StartAsync(Ct);
        await host.StopAsync(Ct);
    }

    public static TheoryData<string, string, bool> Compared()
    {
        var data = new TheoryData<string, string, bool>();
        // A key column named as a keyword Postgres quotes (nullif), as the type a cast names (text), and other than the root's.
        foreach (var column in new[] { "nullif", "text", "firm_id" })
        {
            data.Add(column, "today's", true);
            data.Add(column, "as 0.17.2 wrote it", true);
            data.Add(column, "the app's", true);
            data.Add(column, "the app's, another", false);
            data.Add(column, "in two forms", false);
        }
        // The app's own: a lookup's column beside the key's, an alias Postgres stores escaped, and a check of its own.
        data.Add("firm_id", "a lookup", true);
        data.Add("firm_id", "a lookup, by another of its columns", false);
        data.Add("firm_id", "the app's, another check", false);
        return data;
    }

    /// <summary>
    /// A child's policies compared with its root's by what they do, its key's column read as the root's it's keyed to, whatever
    /// either is named: each form of Levee's and the app's own policy alike held, one that does something else refused, and a
    /// pair in two forms refused, a root's and its child's written by one installer.
    /// </summary>
    [Theory]
    [MemberData(nameof(Compared))]
    public async Task A_childs_policies_are_compared_with_its_roots_by_what_they_do_whatever_its_key_column_is_named(string column, string policies, bool held)
    {
        var (firms, staff, key) = ($"{column}_firms", $"{column}_firm_staff", $"\"{column}\"");
        var (rootOwn, childOwn) = policies switch
        {
            "as 0.17.2 wrote it" => (Bare.Alter("levee_scope", firms, Bare.Owns("id", Bare.Scope)), Bare.Alter("levee_scope", staff, Bare.Owns(key, Bare.Scope))),
            "the app's" => ($"create policy app_named on {firms} as restrictive for select using (id is not null);",
                $"create policy app_named on {staff} as restrictive for select using ({key} is not null);"),
            "the app's, another" => ($"create policy app_named on {firms} as restrictive for select using (id is not null);",
                $"create policy app_named on {staff} as restrictive for select using ({key} is null);"),
            "in two forms" => ("", Bare.Alter("levee_scope", staff, Bare.Owns(key, Bare.Scope))),
            "a lookup" => (Lookup(firms, "id", "a"), Lookup(staff, key, "a")),
            "a lookup, by another of its columns" => (Lookup(firms, "id", "a"), Lookup(staff, key, "b")),
            "the app's, another check" => ($"create policy app_named on {firms} as restrictive using (id is not null) with check (id is not null);",
                $"create policy app_named on {staff} as restrictive using ({key} is not null) with check ({key} is null);"),
            _ => ("", ""),
        };
        static string Lookup(string table, string key, string column) =>
            $"""create policy app_named on {table} as restrictive for select using (exists (select 1 as "one two" from firm_lookups l where l.{column} = {key}));""";
        await postgres.ExecuteAsync($"""
            create table if not exists firm_lookups (a uuid, b uuid);
            drop table if exists {staff}, {firms};
            create table {firms} (id uuid primary key, name text not null);
            {LeveeSchema.Isolation(firms, "id")}
            {rootOwn}
            create table {staff} (id uuid primary key, {key} uuid not null references {firms} (id) on delete cascade, email text not null);
            {LeveeSchema.Isolation(staff, column)}
            {childOwn}
            """);
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        _ = column switch
        {
            "nullif" => builder.Services.AddDbContext<NullifFirmsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>())).AddLeveePostgres<NullifFirmsDb>(),
            "text" => builder.Services.AddDbContext<TextFirmsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>())).AddLeveePostgres<TextFirmsDb>(),
            _ => builder.Services.AddDbContext<KeyedFirmsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>())).AddLeveePostgres<KeyedFirmsDb>(),
        };
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();

        var failure = await Record.ExceptionAsync(() => host.StartAsync(Ct));

        if (held)
        {
            Assert.Null(failure);
            await host.StopAsync(Ct);
        }
        else
        {
            Assert.Contains($"{staff}, where Firm's Staff are kept, isn't held by the policies {firms} is", failure?.Message ?? "", StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A child's copy of its root's scope in a type of another width and collation: Levee's policy reads each as its text under
    /// "C", so the two are held alike, as they were while policies were compared as Postgres prints them.
    /// </summary>
    [Theory]
    [InlineData("varchar(32) collate \"C\"", "varchar(64) collate \"POSIX\"")]
    [InlineData("text collate \"C\"", "text collate \"POSIX\"")]
    public async Task A_childs_scope_of_another_width_is_held_by_its_roots_policies(string root, string child)
    {
        await postgres.ExecuteAsync($"""
            drop table if exists width_hands, width_crews;
            create table width_crews (id uuid primary key, tenant {root} not null);
            {LeveeSchema.Isolation("width_crews", "tenant")}
            create table width_hands (id uuid primary key, crew_id uuid not null, tenant {child} not null);
            {LeveeSchema.Isolation("width_hands", "tenant")}
            {LeveeSchema.ChildOf("width_hands", "crew_id", "width_crews", "id", "tenant")}
            """);
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<WidthCrewsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<WidthCrewsDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();

        await host.StartAsync(Ct);
        await host.StopAsync(Ct);
    }

    /// <summary>
    /// An abacus's scope an integer, its beads' a bigint: Levee's policy reads each as its text, held alike. A policy of the
    /// app's comparing each with a number reads each through its own type's operator, which Postgres stores apart however
    /// alike the two print: refused, naming the policy and the types to move. One that differs otherwise is refused as any
    /// other, nothing put down to the types.
    /// </summary>
    [Theory]
    [InlineData("none")]
    [InlineData("positive")]
    [InlineData("another")]
    public async Task A_childs_scope_of_another_integer_is_held_by_Levees_policies_and_not_by_one_reading_its_type(string app)
    {
        var (abacusPolicy, beadPolicy) = app switch
        {
            "positive" => ("tenant > 0", "tenant > 0"),
            "another" => ("tenant > 0", "tenant < 0"),
            _ => ("", ""),
        };
        await postgres.ExecuteAsync($"""
            drop table if exists abacus_beads, abacuses;
            create table abacuses (id uuid primary key, tenant integer not null);
            {LeveeSchema.Isolation("abacuses", "tenant")}
            create table abacus_beads (id uuid primary key, abacus_id uuid not null, tenant bigint not null);
            {LeveeSchema.Isolation("abacus_beads", "tenant")}
            {LeveeSchema.ChildOf("abacus_beads", "abacus_id", "abacuses", "id", "tenant")}
            {(app == "none" ? "" : $"create policy app_positive on abacuses as restrictive for select using ({abacusPolicy});\n"
                + $"create policy app_positive on abacus_beads as restrictive for select using ({beadPolicy});")}
            """);
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<AbacusesDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<AbacusesDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();

        var failure = await Record.ExceptionAsync(() => host.StartAsync(Ct));

        switch (app)
        {
            case "positive":
                Assert.Contains("abacus_beads, where Abacus's Beads are kept, has the policies abacuses has, but app_positive reads columns of other types "
                    + "(its tenant is bigint where the root's tenant is integer)", failure?.Message ?? "", StringComparison.Ordinal);
                Assert.Contains("alter table abacus_beads alter column \"tenant\" type integer", failure?.Message ?? "", StringComparison.Ordinal);
                break;
            case "another":
                Assert.Contains("abacus_beads, where Abacus's Beads are kept, isn't held by the policies abacuses is", failure?.Message ?? "", StringComparison.Ordinal);
                break;
            default:
                Assert.Null(failure);
                await host.StopAsync(Ct);
                break;
        }
    }

    /// <summary>
    /// A policy of the app's that asks its scope's type whether it's an integer, true on the abacus and false on its beads (a
    /// bigint): the same in print, but not what the two do, so refused whatever the key's column is named (a keyword among
    /// them), as Postgres stores it and not as it prints it.
    /// </summary>
    [Theory]
    [InlineData("abacus_id")]
    [InlineData("nullif")]
    public async Task A_childs_policy_the_same_only_in_print_is_refused_naming_the_types_to_move(string key)
    {
        var (abacuses, beads) = key == "nullif" ? ("nullif_abacuses", "nullif_abacus_beads") : ("abacuses", "abacus_beads");
        const string Typed = "create policy app_typed on {0} as restrictive for select using (pg_typeof(tenant)::text = 'integer');";
        await postgres.ExecuteAsync($"""
            drop table if exists {beads}, {abacuses};
            create table {abacuses} (id uuid primary key, tenant integer not null);
            {LeveeSchema.Isolation(abacuses, "tenant")}
            create table {beads} (id uuid primary key, "{key}" uuid not null, tenant bigint not null);
            {LeveeSchema.Isolation(beads, "tenant")}
            {LeveeSchema.ChildOf(beads, key, abacuses, "id", "tenant")}
            {string.Format(CultureInfo.InvariantCulture, Typed, abacuses)}
            {string.Format(CultureInfo.InvariantCulture, Typed, beads)}
            """);
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        _ = key == "nullif"
            ? builder.Services.AddDbContext<NullifAbacusesDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>())).AddLeveePostgres<NullifAbacusesDb>()
            : builder.Services.AddDbContext<AbacusesDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>())).AddLeveePostgres<AbacusesDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();

        var failure = await Record.ExceptionAsync(() => host.StartAsync(Ct));

        Assert.Contains($"{beads}, where Abacus's Beads are kept, has the policies {abacuses} has, but app_typed reads columns of other types (its tenant "
            + "is bigint where the root's tenant is integer)", failure?.Message ?? "", StringComparison.Ordinal);
    }

    /// <summary>
    /// A child keyed to its root by one column twice, to the root's id, its scope, and to a copy of it: held, as 0.17.1 held
    /// it, its column read as the first it's keyed to.
    /// </summary>
    [Fact]
    public async Task A_child_keyed_by_one_column_twice_is_held_by_its_roots_policies()
    {
        await postgres.ExecuteAsync($"""
            drop table if exists mirror_firm_staff, mirror_firms;
            create table mirror_firms (id uuid primary key, mirror uuid generated always as (id) stored, name text not null, unique (id, mirror));
            {LeveeSchema.Isolation("mirror_firms", "id")}
            create table mirror_firm_staff (id uuid primary key, firm_id uuid not null, email text not null,
              foreign key (firm_id, firm_id) references mirror_firms (id, mirror) on delete cascade);
            {LeveeSchema.Isolation("mirror_firm_staff", "firm_id")}
            """);
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<MirrorFirmsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<MirrorFirmsDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();

        await host.StartAsync(Ct);
        await host.StopAsync(Ct);
    }

    /// <summary>
    /// A root and its child both shared across scopes, with no key between them: their policies the same, held. A policy of
    /// the app's on each that reads a system column (each table's own oid), the same only in print, or another of the child's
    /// columns, refused: what each reads is its own table's.
    /// </summary>
    [Theory]
    [InlineData("", true)]
    [InlineData("tableoid is not null", false)]
    [InlineData("crew_id is not null", false)]
    public async Task A_child_shared_as_its_root_is_with_no_key_is_compared_by_what_its_policies_read(string own, bool held)
    {
        await postgres.ExecuteAsync($"""
            drop table if exists unkeyed_shared_hands, unkeyed_shared_crews;
            create table unkeyed_shared_crews (id uuid primary key, tenant text not null);
            {LeveeSchema.Shared("unkeyed_shared_crews")}
            create table unkeyed_shared_hands (id uuid primary key, crew_id uuid not null, tenant text not null);
            {LeveeSchema.Shared("unkeyed_shared_hands")}
            {(own == "" ? "" : "create policy app_table on unkeyed_shared_crews as restrictive for select using (tableoid is not null);"
                + $"create policy app_table on unkeyed_shared_hands as restrictive for select using ({own});")}
            """);
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<UnkeyedSharedCrewsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<UnkeyedSharedCrewsDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();

        var failure = await Record.ExceptionAsync(() => host.StartAsync(Ct));

        if (!held)
        {
            Assert.Contains("unkeyed_shared_hands, where Crew's Hands are kept, isn't held by the policies unkeyed_shared_crews is", failure?.Message ?? "",
                StringComparison.Ordinal);
        }
        else
        {
            Assert.Null(failure);
            await host.StopAsync(Ct);
        }
    }
}

public sealed class Crew : IAggregateRoot
{
    public Guid Id { get; private set; }

    public string Tenant { get; private set; } = "";

    public List<Hand> Hands { get; private set; } = [];
}

public sealed class Hand
{
    public Guid Id { get; private set; }

    public Guid CrewId { get; private set; }

    public string Tenant { get; private set; } = "";
}

internal abstract class CrewsDb(DbContextOptions options, string crews, string hands) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Crew>(e =>
        {
            e.ToTable(crews);
            e.Property(c => c.Id).HasColumnName("id");
            e.Property(c => c.Tenant).HasColumnName("tenant");
            e.HasMany(c => c.Hands).WithOne().HasForeignKey(h => h.CrewId).IsRequired();
        });
        modelBuilder.Entity<Hand>(e =>
        {
            e.ToTable(hands);
            e.Property(h => h.Id).HasColumnName("id");
            e.Property(h => h.CrewId).HasColumnName("crew_id");
            e.Property(h => h.Tenant).HasColumnName("tenant");
        });
    }
}

/// <summary>Its hands isolated as its crews are, but with no key over a crew's id and scope.</summary>
internal sealed class UnkeyedCrewsDb(DbContextOptions<UnkeyedCrewsDb> options) : CrewsDb(options, "unkeyed_crews", "unkeyed_hands");

/// <summary>Its hands keyed to a crew's scope, but shared across scopes where its crews are isolated.</summary>
internal sealed class SharedCrewsDb(DbContextOptions<SharedCrewsDb> options) : CrewsDb(options, "shared_crews", "shared_hands");

/// <summary>Its hands keyed to a crew's scope over a scope column that may be null, which exempts a row from the key.</summary>
internal sealed class NullableCrewsDb(DbContextOptions<NullableCrewsDb> options) : CrewsDb(options, "nullable_crews", "nullable_hands");

/// <summary>Its hands keyed to a crew's scope by a key never validated.</summary>
internal sealed class UnvalidatedCrewsDb(DbContextOptions<UnvalidatedCrewsDb> options) : CrewsDb(options, "unvalidated_crews", "unvalidated_hands");

/// <summary>Its hands' copy of a crew's scope wider than the crew's own.</summary>
internal sealed class WidthCrewsDb(DbContextOptions<WidthCrewsDb> options) : CrewsDb(options, "width_crews", "width_hands");

/// <summary>Its crews and hands both shared across scopes, with no key between them.</summary>
internal sealed class UnkeyedSharedCrewsDb(DbContextOptions<UnkeyedSharedCrewsDb> options) : CrewsDb(options, "unkeyed_shared_crews", "unkeyed_shared_hands");

/// <summary>Its hands held to its crews, as Levee's own policies and key hold a child.</summary>
internal sealed class PolledCrewsDb(DbContextOptions<PolledCrewsDb> options) : CrewsDb(options, "polled_crews", "polled_hands");

public sealed record CrewEvent(string Text);

/// <summary>A crew's hands, each polled on its own.</summary>
internal sealed class CrewHooks : IInboundHook<CrewEvent>, IInboundPoll<CrewEvent>
{
    public Task<Result<InboundPage<CrewEvent>>> PollAsync(InboundPoll poll, CancellationToken ct) =>
        Task.FromResult(Result<InboundPage<CrewEvent>>.Success(new InboundPage<CrewEvent>([], poll.Cursor)));

    public Task<Result<Unit>> DeliverAsync(CrewEvent record, InboundDelivery delivery, InboundSender send, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

public sealed class Abacus : IAggregateRoot
{
    public Guid Id { get; private set; }

    public int Tenant { get; private set; }

    public List<Bead> Beads { get; private set; } = [];
}

public sealed class Bead
{
    public Guid Id { get; private set; }

    public Guid AbacusId { get; private set; }

    public long Tenant { get; private set; }
}

/// <summary>Its abacuses scoped by an integer, their beads' copy of it a bigint.</summary>
internal abstract class AbacusesBase(DbContextOptions options, string abacuses, string beads, string abacusColumn) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Abacus>(e =>
        {
            e.ToTable(abacuses);
            e.Property(l => l.Id).HasColumnName("id");
            e.Property(l => l.Tenant).HasColumnName("tenant");
            e.HasMany(l => l.Beads).WithOne().HasForeignKey(l => l.AbacusId).IsRequired();
        });
        modelBuilder.Entity<Bead>(e =>
        {
            e.ToTable(beads);
            e.Property(l => l.Id).HasColumnName("id");
            e.Property(l => l.AbacusId).HasColumnName(abacusColumn);
            e.Property(l => l.Tenant).HasColumnName("tenant");
        });
    }
}

internal sealed class AbacusesDb(DbContextOptions<AbacusesDb> options) : AbacusesBase(options, "abacuses", "abacus_beads", "abacus_id");

/// <summary>Its beads keyed to their abacus by a column named as a keyword Postgres quotes, which 0.17.1 found no key over.</summary>
internal sealed class NullifAbacusesDb(DbContextOptions<NullifAbacusesDb> options) : AbacusesBase(options, "nullif_abacuses", "nullif_abacus_beads", "nullif");

/// <summary>Its staff keyed to the firm by their one column twice, to the firm's id and to its copy of it.</summary>
internal sealed class MirrorFirmsDb(DbContextOptions<MirrorFirmsDb> options) : FirmsBase(options, "mirror_firms", "mirror_firm_staff");

public sealed class Firm : IAggregateRoot
{
    public Guid Id { get; private set; }

    public string Name { get; private set; } = "";

    public List<Staffer> Staff { get; private set; } = [];

    public static Firm Open(Guid id, string name) => new() { Id = id, Name = name };

    public void Hire(Guid id, string email) => Staff.Add(new Staffer(id, Id, email));
}

public sealed class Staffer(Guid id, Guid firmId, string email)
{
    public Guid Id { get; private set; } = id;

    public Guid FirmId { get; private set; } = firmId;

    public string Email { get; private set; } = email;
}

/// <summary>A firm is its tenant: its id is the scope every operation on it runs in.</summary>
[Operation("probe.firm_open", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record OpenFirm(Guid Firm, string Name) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Firm.ToString();
}

/// <summary>Hires into <paramref name="Firm"/>, sent in <paramref name="Scope"/>: another's, where row-level security hides the firm.</summary>
[Operation("probe.firm_hire", "member", Effects = Effects.Write, Idempotency = Idempotency.None, Errors = ["probe.no_firm"])]
public sealed record HireStaffer(Guid Scope, Guid Firm, string Email) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope.ToString();
}

[Operation("probe.firm_staff", "member", Errors = ["probe.no_firm"])]
public sealed record FirmStaff(Guid Firm) : IOperation<IReadOnlyList<string>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Firm.ToString();
}

public interface IFirms : IRepository<Firm>
{
    void Add(Firm firm);

    Task<Firm?> FindAsync(Guid id, CancellationToken ct);
}

[Adapter]
internal sealed class EfFirms(FirmsDb db) : IFirms
{
    public void Add(Firm firm) => db.Add(firm);

    public Task<Firm?> FindAsync(Guid id, CancellationToken ct) => db.Set<Firm>().SingleOrDefaultAsync(f => f.Id == id, ct);
}

internal sealed class OpenFirmHandler(IFirms firms) : IOperationHandler<OpenFirm, Unit>
{
    public Task<Result<Unit>> HandleAsync(OpenFirm operation, OperationContext context, CancellationToken ct)
    {
        firms.Add(Firm.Open(operation.Firm, operation.Name));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

internal sealed class HireStafferHandler(IFirms firms) : IOperationHandler<HireStaffer, Unit>
{
    public async Task<Result<Unit>> HandleAsync(HireStaffer operation, OperationContext context, CancellationToken ct)
    {
        if (await firms.FindAsync(operation.Firm, ct) is not { } firm)
        {
            return Error.NotFound("probe.no_firm", "No such firm here.");
        }
        firm.Hire(context.NewId(), operation.Email);
        return Unit.Value;
    }
}

internal sealed class FirmStaffHandler(IFirms firms) : IOperationHandler<FirmStaff, IReadOnlyList<string>>
{
    public async Task<Result<IReadOnlyList<string>>> HandleAsync(FirmStaff operation, OperationContext context, CancellationToken ct) =>
        await firms.FindAsync(operation.Firm, ct) is { } firm
            ? Result<IReadOnlyList<string>>.Success([.. firm.Staff.Select(s => s.Email).Order(StringComparer.Ordinal)])
            : Error.NotFound("probe.no_firm", "No such firm here.");
}

internal abstract class FirmsBase(DbContextOptions options, string firms, string staff, string firmColumn = "firm_id") : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Firm>(e =>
        {
            e.ToTable(firms);
            e.Property(f => f.Id).HasColumnName("id");
            e.Property(f => f.Name).HasColumnName("name");
            e.HasMany(f => f.Staff).WithOne().HasForeignKey(s => s.FirmId).IsRequired();
        });
        modelBuilder.Entity<Staffer>(e =>
        {
            e.ToTable(staff);
            e.Property(s => s.Id).HasColumnName("id");
            e.Property(s => s.FirmId).HasColumnName(firmColumn);
            e.Property(s => s.Email).HasColumnName("email");
        });
    }
}

/// <summary>Its staff isolated on their key to the firm, the firm's own scope.</summary>
internal sealed class FirmsDb(DbContextOptions<FirmsDb> options) : FirmsBase(options, "firms", "firm_staff");

/// <summary>Its staff keyed to the firm by an equality of the app's own on the firm's id, which is its scope.</summary>
internal sealed class ComparedFirmsDb(DbContextOptions<ComparedFirmsDb> options) : FirmsBase(options, "compared_firms", "compared_firm_staff");

/// <summary>Its staff keyed to the firm by a column named as Levee's function a policy calls, and the alias Postgres prints for it read once a statement.</summary>
internal sealed class NamesakeFirmsDb(DbContextOptions<NamesakeFirmsDb> options) : FirmsBase(options, "namesake_firms", "namesake_firm_staff", "levee_platform");

/// <summary>Its staff keyed to the firm by a column named as a keyword Postgres quotes in a policy it prints.</summary>
internal sealed class NullifFirmsDb(DbContextOptions<NullifFirmsDb> options) : FirmsBase(options, "nullif_firms", "nullif_firm_staff", "nullif");

/// <summary>Its staff keyed to the firm by a column named as the type a policy casts its key to.</summary>
internal sealed class TextFirmsDb(DbContextOptions<TextFirmsDb> options) : FirmsBase(options, "text_firms", "text_firm_staff", "text");

/// <summary>Its staff keyed to the firm by a column named other than the firm's, each table's policies made for the case at hand.</summary>
internal sealed class KeyedFirmsDb(DbContextOptions<KeyedFirmsDb> options) : FirmsBase(options, "firm_id_firms", "firm_id_firm_staff");

/// <summary>Its staff isolated on their own ids, which name no firm.</summary>
internal sealed class OwnFirmsDb(DbContextOptions<OwnFirmsDb> options) : FirmsBase(options, "own_firms", "own_firm_staff");
