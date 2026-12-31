using System.Text.Json;
using Levee.Assistant;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A client a member consented to at an organization, through the pipeline as the app's own role: every project under the
/// organization and its sub-scopes, and the organization's level, each call held in its own unit of work to the member's
/// membership of the organization then, the project's parent then, their roles there and the words consented; and the work it
/// queues, held the same as it runs. Each test in a database of its own, since a schema has one hierarchy.
/// </summary>
public sealed class ParentConnectionTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Acme = "acme";
    private const string Globex = "globex";
    private const string Rocket = "rocket";
    private const string Comet = "comet";
    private const string Zephyr = "zephyr";

    private static readonly string[] Everything = ["org.read", "org.admin", "project.read", "project.write", "member.read"];

    private sealed record Database(string Owner, string App, string Jobs);

    /// <summary>
    /// Acme over Rocket and Comet; Globex over Zephyr and over a project named acme, as the organization is. Ada owns acme alone;
    /// bo bills acme and develops rocket; dee owns globex.
    /// </summary>
    private async Task<Database> DatabaseAsync()
    {
        var name = $"parent_connection_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerAsync(owner, $"""
            {OxbowSql.Sql}
            {LeveeSchema.ProcessJobTable()}
            create table projects (id text primary key, organization_id text not null);
            {LeveeSchema.ParentIsolation("projects", "organization_id")}
            {LeveeSchema.ScopeParents("projects", "id", "organization_id")}
            create table org_notes (id uuid primary key, organization_id text not null, text text not null);
            {LeveeSchema.ParentIsolation("org_notes", "organization_id")}
            create table project_notes (id uuid primary key, project text not null, text text not null);
            {LeveeSchema.PartitionIsolation("project_notes", "project")}
            {PostgresFixture.Grants}
            select set_config('levee.platform', 'on', true);
            insert into projects values ('{Rocket}', '{Acme}'), ('{Comet}', '{Acme}'), ('{Zephyr}', '{Globex}'), ('{Acme}', '{Globex}');
            insert into org_notes values (gen_random_uuid(), '{Acme}', 'one'), (gen_random_uuid(), '{Globex}', 'two');
            insert into project_notes values (gen_random_uuid(), '{Rocket}', 'r'), (gen_random_uuid(), '{Comet}', 'c'), (gen_random_uuid(), '{Zephyr}', 'z'),
              (gen_random_uuid(), '{Acme}', 'a');
            insert into levee_parent_membership (parent, subject, declared_roles) values ('{Acme}', 'ada', array['owner']), ('{Acme}', 'bo', array['billing']),
              ('{Globex}', 'dee', array['owner']);
            insert into levee_membership (partition, subject, declared_roles) values ('{Rocket}', 'bo', array['developer']);
            """);
        return new(owner, app, new NpgsqlConnectionStringBuilder(postgres.Jobs) { Database = name }.ConnectionString);
    }

    private static async Task OwnerAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(Ct);
        await transaction.CommitAsync(Ct);
    }

    private static async Task<object?> OwnerScalarAsync(Database db, string sql)
    {
        await using var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var across = new NpgsqlCommand("select set_config('levee.platform', 'on', true)", connection, transaction))
        {
            await across.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        return await command.ExecuteScalarAsync(Ct);
    }

    private static Task MoveAsync(Database db, string project, string organization) =>
        OwnerAsync(db.Owner, $"select set_config('levee.platform', 'on', true); update projects set organization_id = '{organization}' where id = '{project}';");

    private static Task LeaveAsync(Database db, string organization, string subject) =>
        OwnerAsync(db.Owner, $"delete from levee_parent_membership where parent = '{organization}' and subject = '{subject}'");

    private static Task JoinProjectAsync(Database db, string project, string subject, string role) =>
        OwnerAsync(db.Owner, $"insert into levee_membership (partition, subject, declared_roles) values ('{project}', '{subject}', array['{role}'])");

    private static Task<object?> NotesAsync(Database db, string project) => OwnerScalarAsync(db, $"select count(*) from project_notes where project = '{project}'");

    /// <param name="started">A Host whose workers run: on the Sample's context, whose roots the catalog's versioned operations name.</param>
    private static IHost Build(Database db, bool started = false)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(db.App));
        builder.Services.AddLeveeOperations(builder.Configuration, o =>
        {
            o.Membership(m => m
                .Role("owner", "org.read", "org.admin", "project.read", "project.write", "project.billing", "member.read")
                .Role("billing", "org.read", "project.billing")
                .Role("developer", "project.read", "project.write")
                .Role("reader", "org.read", "project.read"));
            if (!started)
            {
                o.CredentialLeads(Sample.Adapters.SampleCredentials.Leads);
            }
        });
        if (started)
        {
            builder.Services.AddDbContext<Sample.Adapters.SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
            builder.Services.AddLeveePostgres<Sample.Adapters.SampleDbContext>();
        }
        else
        {
            builder.Services.AddDbContext<OrgDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
            builder.Services.AddLeveePostgres<OrgDb>();
        }
        builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(db.Jobs), o =>
        {
            if (started)
            {
                o.Queues["default"] = new QueueOptions { MaxWorkers = 2 };
            }
        }).AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, ConnectionAccess>();
        builder.Services.AddScoped<IJobPrincipals, ConnectionRestorer>();
        builder.Services.AddScoped<IVerifiedAddresses, ProbeAddresses>();
        builder.Services.AddLeveeAssistant();
        return builder.Build();
    }

    private static OrgConnector Connected(string subject, params string[] words) => new(subject, Acme, "https://client.example/app", (words.Length == 0 ? Everything : words).ToHashSet());

    [Fact]
    public async Task An_organizations_connection_reaches_its_projects_their_subscopes_and_its_level_held_to_its_words()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var ada = Connected("ada");

        var rocket = await dispatcher.SendAsync(new ReadProjectNotes(Rocket), ada, Ct);
        var comet = await dispatcher.SendAsync(new AddProjectNote(Comet), ada, Ct);
        var live = await dispatcher.SendAsync(new ReadProjectNotes(WorkScope.Partitioned(Rocket, "live")), ada, Ct);
        var org = await dispatcher.SendAsync(new ReadOrgNotes(Acme), ada, Ct);
        var granted = await dispatcher.SendAsync(new GrantOrgMember(Acme, "eve", "reader"), ada, Ct);
        var invited = await dispatcher.SendAsync(new InviteToOrg(Acme, "fay@example.test", "reader"), ada, Ct);
        // A project made after the consent is under it as soon as it's mapped there.
        await OwnerAsync(db.Owner, $"select set_config('levee.platform', 'on', true); insert into projects values ('nova', '{Acme}');");
        var made = await dispatcher.SendAsync(new ReadProjectNotes("nova"), ada, Ct);

        Assert.Equal(new OrgSeen(1, "owner", "owner"), rocket.Value);
        Assert.True(comet.IsSuccess, comet.Error?.Message);
        Assert.True(live.IsSuccess, live.Error?.Message);
        Assert.Equal(1L, org.Value!.Notes);
        Assert.True(granted.IsSuccess, granted.Error?.Message);
        Assert.True(invited.IsSuccess, invited.Error?.Message);
        Assert.True(made.IsSuccess, made.Error?.Message);
        Assert.Equal(2L, await NotesAsync(db, Comet));
        // The audit names the member, the client, and where: the project, or the organization's own column.
        Assert.Equal($"ada|https://client.example/app|{Comet}|", await OwnerScalarAsync(db,
            "select subject || '|' || coalesce(client, '') || '|' || coalesce(scope, '') || '|' || coalesce(parent, '') from levee_audit where operation = 'org_probe.project_note_add'"));
        Assert.Equal($"ada|https://client.example/app||{Acme}", await OwnerScalarAsync(db,
            "select subject || '|' || coalesce(client, '') || '|' || coalesce(scope, '') || '|' || coalesce(parent, '') from levee_audit where operation = 'org_probe.org_grant'"));
    }

    [Fact]
    public async Task An_organizations_connection_reaches_nothing_beyond_the_organization_its_words_or_its_roles()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var ada = Connected("ada");
        var reading = Connected("ada", "project.read", "org.read", "org.admin");

        var otherProject = await dispatcher.SendAsync(new ReadProjectNotes(Zephyr), ada, Ct);
        var otherOrg = await dispatcher.SendAsync(new ReadOrgNotes(Globex), ada, Ct);
        var unconsented = await dispatcher.SendAsync(new AddProjectNote(Rocket), reading, Ct);
        // A role granting a word the connection wasn't consented is beyond it, whatever the member's own role grants.
        var beyond = await dispatcher.SendAsync(new GrantOrgMember(Acme, "gus", "developer"), reading, Ct);
        var lastOwner = await dispatcher.SendAsync(new RevokeOrgMember(Acme, "ada"), ada, Ct);
        var joins = await dispatcher.SendAsync(new FoundProject("brand-new"), Connected("ada", "project.found"), Ct);
        var everyone = await dispatcher.SendAsync(new MyPlaces(), ada, Ct);
        var platform = await dispatcher.SendAsync(new CreateOrg("initech", "ada"), ada, Ct);

        Assert.Equal(LeveeErrors.NotAMember, otherProject.Error?.Code);
        Assert.Equal(LeveeErrors.ParentElsewhere, otherOrg.Error?.Code);
        Assert.Equal(LeveeErrors.AccessNotGranted, unconsented.Error?.Code);
        Assert.Equal(LeveeErrors.AccessBeyondIssuer, beyond.Error?.Code);
        Assert.Equal(LeveeErrors.LastOwner, lastOwner.Error?.Code);
        Assert.Equal(LeveeErrors.ScopeViolation, joins.Error?.Code);
        Assert.Equal(LeveeErrors.ScopeViolation, everyone.Error?.Code);
        Assert.Equal(LeveeErrors.NotAMember, platform.Error?.Code);
    }

    [Fact]
    public async Task A_membership_of_the_project_never_stands_in_for_the_organizations()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var bo = Connected("bo", "project.read", "project.billing");
        var ada = Connected("ada");

        var billed = await dispatcher.SendAsync(new ReadProjectBilling(Rocket), bo, Ct);
        await LeaveAsync(db, Acme, "bo");
        var gone = await dispatcher.SendAsync(new ReadProjectBilling(Rocket), bo, Ct);
        var goneRead = await dispatcher.SendAsync(new ReadProjectNotes(Rocket), bo, Ct);
        var ownRead = await dispatcher.SendAsync(new ReadProjectNotes(Rocket), new Person("bo"), Ct);
        // The project named as the organization is, under another: a membership of it is no reach of the organization's consent.
        await JoinProjectAsync(db, Acme, "ada", "reader");
        var likeNamed = await dispatcher.SendAsync(new ReadProjectNotes(Acme), ada, Ct);
        var likeNamedOwn = await dispatcher.SendAsync(new ReadProjectNotes(Acme), new Person("ada"), Ct);
        // A project moved away, even one the member belongs to themselves.
        await JoinProjectAsync(db, Comet, "ada", "developer");
        await MoveAsync(db, Comet, Globex);
        var moved = await dispatcher.SendAsync(new AddProjectNote(Comet), ada, Ct);
        var movedOwn = await dispatcher.SendAsync(new AddProjectNote(Comet), new Person("ada"), Ct);

        Assert.True(billed.IsSuccess, billed.Error?.Message);
        Assert.Equal(LeveeErrors.NotAMember, gone.Error?.Code);
        Assert.Equal(LeveeErrors.NotAMember, goneRead.Error?.Code);
        Assert.True(ownRead.IsSuccess, ownRead.Error?.Message);
        Assert.Equal(LeveeErrors.ParentElsewhere, likeNamed.Error?.Code);
        Assert.True(likeNamedOwn.IsSuccess, likeNamedOwn.Error?.Message);
        Assert.Equal(LeveeErrors.ParentElsewhere, moved.Error?.Code);
        Assert.True(movedOwn.IsSuccess, movedOwn.Error?.Message);
    }

    [Fact]
    public async Task Each_call_is_held_to_the_members_role_at_the_organization_as_it_is_then()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var ada = Connected("ada");

        var before = await dispatcher.SendAsync(new AddProjectNote(Rocket), ada, Ct);
        await OwnerAsync(db.Owner, $"insert into levee_parent_membership (parent, subject, declared_roles) values ('{Acme}', 'cy', array['owner']); "
            + $"update levee_parent_membership set declared_roles = array['reader'] where parent = '{Acme}' and subject = 'ada'");
        var writes = await dispatcher.SendAsync(new AddProjectNote(Rocket), ada, Ct);
        var grants = await dispatcher.SendAsync(new GrantOrgMember(Acme, "eve", "reader"), ada, Ct);
        var reads = await dispatcher.SendAsync(new ReadProjectNotes(Rocket), ada, Ct);

        Assert.True(before.IsSuccess, before.Error?.Message);
        Assert.Equal(LeveeErrors.RoleRefused, writes.Error?.Code);
        Assert.Equal(LeveeErrors.RoleRefused, grants.Error?.Code);
        Assert.True(reads.IsSuccess, reads.Error?.Message);
    }

    [Fact]
    public async Task An_organizations_connection_is_listed_at_the_organization_and_at_its_projects_alone()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var ada = Connected("ada");
        var all = dispatcher.Catalog.All.Where(d => d.Name.StartsWith("org_probe.", StringComparison.Ordinal)).ToList();

        var own = await dispatcher.ListedAsync(ada, all, Ct);
        var project = await dispatcher.ListedAsync(ada, all, Ct, ListingPlace.InScope(Rocket));
        var subscope = await dispatcher.ListedAsync(ada, all, Ct, ListingPlace.InScope(WorkScope.Partitioned(Rocket, "live")));
        var elsewhere = await dispatcher.ListedAsync(ada, all, Ct, ListingPlace.InScope(Zephyr));
        var otherOrg = await dispatcher.ListedAsync(ada, all, Ct, ListingPlace.AtParent(Globex));
        var likeNamed = await dispatcher.ListedAsync(ada, all, Ct, ListingPlace.InScope(Acme));

        var names = own.Value!.Select(d => d.Name).ToList();
        Assert.Contains("org_probe.org_notes", names);
        Assert.Contains("org_probe.org_grant", names);
        Assert.Contains("org_probe.project_notes", names);
        // What it could never run, whatever the input: a join, every scope's, no one's, words it wasn't consented.
        Assert.DoesNotContain("org_probe.found_project", names);
        Assert.DoesNotContain("org_probe.org_join", names);
        Assert.DoesNotContain("org_probe.org_create", names);
        Assert.DoesNotContain("org_probe.mine", names);
        Assert.DoesNotContain("org_probe.project_billing", names);
        Assert.True(project.IsSuccess, project.Error?.Message);
        Assert.True(subscope.IsSuccess, subscope.Error?.Message);
        Assert.Equal(LeveeErrors.NotAMember, elsewhere.Error?.Code);
        Assert.Equal(LeveeErrors.ParentElsewhere, otherOrg.Error?.Code);
        Assert.Equal(LeveeErrors.NotAMember, likeNamed.Error?.Code);
    }

    [Fact]
    public async Task Sign_ins_naming_of_an_organization_reads_that_organization_alone_and_nothing_else()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var naming = Testing.SignInCallers.ParentNaming<NameOrganization>(Acme);

        var named = await dispatcher.SendAsync(new NameOrganization(Acme), naming, Ct);
        var another = await dispatcher.SendAsync(new NameOrganization(Globex), naming, Ct);
        var otherRead = await dispatcher.SendAsync(new ReadOrgNotes(Acme), naming, Ct);
        var project = await dispatcher.SendAsync(new ReadProjectNotes(Rocket), naming, Ct);
        var write = await dispatcher.SendAsync(new GrantOrgMember(Acme, "eve", "reader"), naming, Ct);

        Assert.True(named.IsSuccess, named.Error?.Message);
        Assert.Equal([LeveeErrors.ParentElsewhere, LeveeErrors.AccessNotGranted, LeveeErrors.AccessNotGranted, LeveeErrors.ParentElsewhere],
            new[] { another.Error, otherRead.Error, project.Error, write.Error }.Select(e => e?.Code));
    }

    [Fact]
    public async Task An_organization_only_members_assistant_at_the_organization_is_held_to_their_role_there_as_it_is_then()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        await using var scope = host.Services.CreateAsyncScope();
        var assistant = scope.ServiceProvider.GetRequiredService<LeveeAssistant>();
        var tools = await assistant.ToolsAsync(new Person("ada"), AssistantPlace.Organization(Acme), Ct);
        Assert.True(tools.IsSuccess, tools.Error?.Message);
        var grant = Assert.Single(tools.Value, t => t.Name == "org_probe_org_grant");
        async Task<object?> GrantAsync(string subject) =>
            await grant.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object?> { ["subject"] = subject, ["role"] = "reader" }), Ct);

        var granted = await GrantAsync("eve");
        await OwnerAsync(db.Owner, $"insert into levee_parent_membership (parent, subject, declared_roles) values ('{Acme}', 'cy', array['owner']); "
            + $"update levee_parent_membership set declared_roles = array['reader'] where parent = '{Acme}' and subject = 'ada'");
        var refused = await GrantAsync("fay");

        Assert.Equal(JsonValueKind.Object, Assert.IsType<JsonElement>(granted).ValueKind);
        Assert.Equal(LeveeErrors.RoleRefused, Assert.IsType<JsonElement>(refused).GetProperty("code").GetString());
        Assert.Equal(1L, await OwnerScalarAsync(db, $"select count(*) from levee_parent_membership where parent = '{Acme}' and subject = 'eve'"));
        Assert.Equal(0L, await OwnerScalarAsync(db, $"select count(*) from levee_parent_membership where parent = '{Acme}' and subject = 'fay'"));
    }

    [Fact]
    public async Task Work_an_organizations_connection_queues_runs_under_the_organization_as_it_is_then()
    {
        var db = await DatabaseAsync();
        using var host = Build(db, started: true);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var ada = Connected("ada");
        var bo = Connected("bo", "project.write");
        await JoinProjectAsync(db, Comet, "ada", "developer");

        var kept = await dispatcher.SendAsync(new AddConnectionNoteLater(Rocket), ada, Ct);
        var moving = await dispatcher.SendAsync(new AddConnectionNoteLater(Comet), ada, Ct);
        var leaving = await dispatcher.SendAsync(new AddConnectionNoteLater(Rocket), bo, Ct);
        Assert.True(kept.IsSuccess && moving.IsSuccess && leaving.IsSuccess, kept.Error?.Message ?? moving.Error?.Message ?? leaving.Error?.Message);
        // A kind of its own, which no worker of a release before runs: stamped with the organization and the client.
        Assert.Equal($"{OxbowSql.ParentKind}|{Acme}|https://client.example/app", await OwnerScalarAsync(db,
            $"select kind || '|' || (metadata -> '{OxbowSql.EnqueuedBy}' ->> 'parent') || '|' || (public.levee_oxbow_field(args, 'client') #>> '{{}}') from oxbow_job where id = {kept.Value}"));
        await MoveAsync(db, Comet, Globex);
        await LeaveAsync(db, Acme, "bo");

        await host.StartAsync(Ct);
        try
        {
            Assert.Equal("completed", await SettledAsync(db, kept.Value));
            Assert.Equal("cancelled", await SettledAsync(db, moving.Value));
            Assert.Equal("cancelled", await SettledAsync(db, leaving.Value));
        }
        finally
        {
            await host.StopAsync(Ct);
        }
        // Rocket's one note, plus the one ada's connection queued; comet's alone, the move refusing the other; bo's never added.
        Assert.Equal(2L, await NotesAsync(db, Rocket));
        Assert.Equal(1L, await NotesAsync(db, Comet));
        Assert.Equal($"ada|https://client.example/app|{Rocket}", await OwnerScalarAsync(db,
            "select subject || '|' || coalesce(client, '') || '|' || scope from levee_audit where operation = 'org_probe.connection_note'"));
    }

    [Fact]
    public async Task Queued_work_restored_as_another_consent_or_a_caller_held_to_a_parent_never_runs()
    {
        var db = await DatabaseAsync();
        using var host = Build(db, started: true);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var queued = await dispatcher.SendAsync(new AddConnectionNoteLater(Rocket), Connected("ada"), Ct);
        Assert.True(queued.IsSuccess, queued.Error?.Message);
        ConnectionRestorer.Instead = job => new OtherOrgConnector(job.Subject, Globex, "https://client.example/app", Everything.ToHashSet());
        try
        {
            await host.StartAsync(Ct);
            Assert.Equal("cancelled", await SettledAsync(db, queued.Value));
            await host.StopAsync(Ct);
        }
        finally
        {
            ConnectionRestorer.Instead = null;
        }
        Assert.Equal(1L, await NotesAsync(db, Rocket));
    }

    [Fact]
    public async Task The_queue_admits_an_organizations_kind_only_from_a_transaction_under_that_organization()
    {
        var db = await DatabaseAsync();
        await using var app = new NpgsqlConnection(db.App);
        await app.OpenAsync(Ct);
        async Task<bool?> AdmitsAsync(string kind, string? parent, string? stamped, string? enveloped)
        {
            await using var transaction = await app.BeginTransactionAsync(Ct);
            await using (var settings = new NpgsqlCommand("select set_config('levee.subject', 'ada', true), set_config('levee.system', 'off', true), set_config('levee.caller_parent', $1, true)", app, transaction))
            {
                settings.Parameters.Add(new() { Value = parent ?? "" });
                await settings.ExecuteNonQueryAsync(Ct);
            }
            await using var command = new NpgsqlCommand($"""
                select public.levee_oxbow_admits(pg_current_xact_id(), 'available', null, null, null, null, $1,
                  jsonb_build_object('Operation', 'org_probe.project_note_add', 'Subject', 'ada', 'System', false, 'Parent', $2::text, 'Client', 'c', 'Access', jsonb_build_array('project.write')),
                  jsonb_build_object('{OxbowSql.EnqueuedBy}', jsonb_strip_nulls(jsonb_build_object('subject', 'ada', 'system', false, 'scope', null, 'unscoped', false, 'parent', $3::text))))
                """, app, transaction);
            command.Parameters.Add(new() { Value = kind });
            command.Parameters.Add(new() { Value = (object?)enveloped ?? DBNull.Value });
            command.Parameters.Add(new() { Value = (object?)stamped ?? DBNull.Value });
            var admitted = await command.ExecuteScalarAsync(Ct) as bool?;
            await transaction.RollbackAsync(Ct);
            return admitted;
        }

        Assert.True(await AdmitsAsync(OxbowSql.ParentKind, Acme, Acme, Acme));
        Assert.False(await AdmitsAsync(OxbowSql.ParentKind, null, Acme, Acme));
        Assert.False(await AdmitsAsync(OxbowSql.ParentKind, Acme, Globex, Globex));
        Assert.False(await AdmitsAsync(OxbowSql.ParentKind, Acme, Acme, Globex));
        Assert.False(await AdmitsAsync(OxbowSql.ParentKind, Acme, null, null));
        // Under an organization's consent, never another kind: the parent would be dropped.
        Assert.False(await AdmitsAsync("levee_operation", Acme, null, null));
        Assert.False(await AdmitsAsync("levee_operation_sealed", Acme, Acme, null));
    }

    /// <summary>
    /// A 0.32.1 installation, upgraded as a deploy upgrades it (the schema, Oxbow's, the modules, the grants): its calls held as this
    /// release holds them, its queue taking an organization's work and its worker running it, held the same.
    /// </summary>
    [Fact]
    public async Task An_installation_of_0_32_upgraded_holds_an_organizations_connection_and_its_queued_work()
    {
        var name = $"parent_connection_up_{Guid.CreateVersion7():N}";
        await postgres.ExecuteAsync($"create database {name}");
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.32.1");
        await OwnerAsync(owner, await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct));
        await OwnerAsync(owner, Sample.Adapters.SampleDbContext.Sql + PostgresFixture.SampleHeld);
        await OwnerAsync(owner, await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        await OwnerAsync(owner, $"""
            create table projects (id text primary key, organization_id text not null);
            create table org_notes (id uuid primary key, organization_id text not null, text text not null);
            create table project_notes (id uuid primary key, project text not null, text text not null);
            """);
        var db = new Database(owner, new NpgsqlConnectionStringBuilder(postgres.App) { Database = name }.ConnectionString,
            new NpgsqlConnectionStringBuilder(postgres.Jobs) { Database = name }.ConnectionString);
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, OxbowSql.Create("public"));
        await OwnerAsync(owner, PostgresFixture.Modules);
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, $"""
            {LeveeSchema.ProcessJobTable()}
            {LeveeSchema.ParentIsolation("projects", "organization_id")}
            {LeveeSchema.ScopeParents("projects", "id", "organization_id")}
            {LeveeSchema.ParentIsolation("org_notes", "organization_id")}
            {LeveeSchema.PartitionIsolation("project_notes", "project")}
            {PostgresFixture.Modules}
            {PostgresFixture.Grants}
            select set_config('levee.platform', 'on', true);
            insert into projects values ('{Rocket}', '{Acme}'), ('{Zephyr}', '{Globex}');
            insert into levee_parent_membership (parent, subject, declared_roles) values ('{Acme}', 'ada', array['owner']);
            insert into levee_membership (partition, subject, declared_roles) values ('{Zephyr}', 'ada', array['developer']);
            """);
        using var host = Build(db, started: true);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var ada = Connected("ada");

        var writes = await dispatcher.SendAsync(new AddConnectionNote(Rocket), ada, Ct);
        var elsewhere = await dispatcher.SendAsync(new AddConnectionNote(Zephyr), ada, Ct);
        var queued = await dispatcher.SendAsync(new AddConnectionNoteLater(Rocket), ada, Ct);
        Assert.True(queued.IsSuccess, queued.Error?.Message);
        await host.StartAsync(Ct);
        try
        {
            Assert.Equal("completed", await SettledAsync(db, queued.Value));
        }
        finally
        {
            await host.StopAsync(Ct);
        }

        Assert.True(writes.IsSuccess, writes.Error?.Message);
        Assert.Equal(LeveeErrors.ParentElsewhere, elsewhere.Error?.Code);
        Assert.Equal(2L, await NotesAsync(db, Rocket));
    }

    private static async Task<string> SettledAsync(Database db, long job)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < until)
        {
            if ((await OwnerScalarAsync(db, $"select state::text from oxbow_job where id = {job} and state in ('completed', 'cancelled', 'discarded')")) is string state)
            {
                return state;
            }
            await Task.Delay(100, Ct);
        }
        return (string)(await OwnerScalarAsync(db, $"select state::text from oxbow_job where id = {job}"))!;
    }
}
