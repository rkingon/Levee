using Levee.EntityFrameworkCore;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Oxbow;

[assembly: Levee.LeveeModule(typeof(Levee.Fixtures.Tally.TallyModule), "tally", 2)]

// The operations the tally contributes, handled here, as a module of Levee's own declares them: its package has no generator.
[assembly: Levee.LeveeHandles(typeof(Levee.Fixtures.Tally.CountTallyIn))]
[assembly: Levee.LeveeHandles(typeof(Levee.Fixtures.Tally.ForgetTally))]

namespace Levee.Fixtures.Tally;

/// <summary>
/// The tally: notes a partition keeps under Levee's own isolation, tallied by a trigger into a table no role is granted,
/// read through a function the runtime role executes (its partition's tally) and, from version 2, one a drain's role does
/// (every partition's). Its options greet whoever asks. In every process that composes it: an admission refusing the closed
/// tenant's operations, a recorder of how each ended, a service that marks the process started, and a recount the queue works,
/// on a period (and as it starts) where the process works a queue.
/// </summary>
public sealed class TallyModule : LeveeModule, ISchemaModule, IJobsModule
{
    private readonly int? _version;

    public TallyModule()
    {
    }

    /// <summary>The module as an earlier release of its package declared it.</summary>
    internal TallyModule(int version) => _version = version;

    internal override int SchemaVersion => _version ?? base.SchemaVersion;

    ModuleSchema ISchemaModule.Schema => new TallySchema(SchemaVersion);

    internal override void Register(IServiceCollection services, IConfiguration? configuration, LeveeOptions options)
    {
        var tally = options.Module<TallyOptions>();
        services.AddSingleton(new TallyGreeting(tally.Greet));
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IModuleCheck, TallyCheck>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAdmission, TallyAdmission>());
        services.TryAddSingleton<TallyRecord>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IOperationOutcome, TallyOutcomes>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, TallyStarted>());
        services.AddScoped<IOperationHandler<CountTallyIn, long>, CountTallyInHandler>();
        services.AddScoped<IOperationHandler<ForgetTally, Unit>, ForgetTallyHandler>();
    }

    void IJobsModule.Jobs(IOxbowBuilder oxbow)
    {
        oxbow.AddWorker<TallyRecount, TallyRecountWorker>();
        oxbow.Services.PostConfigure<OxbowOptions>(o =>
        {
            if (o.Queues.Count > 0)
            {
                o.AddPeriodicJob("levee_tally_recount", PeriodicSchedule.Every(TimeSpan.FromMinutes(5)), () => new TallyRecount(),
                    new InsertOptions { Queue = o.Queues.Keys.Order(StringComparer.Ordinal).First() }, runOnStart: true);
            }
        });
    }
}

/// <summary>What the tally's options made: a greeting.</summary>
public sealed class TallyGreeting(Func<string, string> greet)
{
    public string Greet(string name) => greet(name);
}

/// <summary>How the tally greets, configured in code where the app composes.</summary>
public sealed class TallyOptions : LeveeModuleOptions
{
    public TallyOptions()
        : base("tally")
    {
    }

    internal Func<string, string> Greet { get; private set; } = name => $"Hello, {name}.";

    /// <summary>Greets as <paramref name="greet"/> says.</summary>
    public TallyOptions Greeting(Func<string, string> greet)
    {
        ArgumentNullException.ThrowIfNull(greet);
        Greet = greet;
        return this;
    }
}

internal sealed class TallySchema(int version) : ModuleSchema
{
    public const string Notes = "levee_tally_note";

    public const string Tally = "levee_tally_tally";

    public override string Install(string schema) => $$"""
        create table if not exists {{schema}}.{{Notes}} (
          id uuid primary key,
          partition text not null,
          body text not null
        );
        create table if not exists {{schema}}.{{Tally}} (
          partition text primary key,
          notes bigint not null default 0
        );
        revoke all on table {{schema}}.{{Tally}} from public;
        {{Isolated($"{schema}.{Notes}", LeveeSchema.PartitionIsolation($"{schema}.{Notes}", "partition", schema))}}
        create or replace function {{schema}}.levee_tally_tallied() returns trigger language plpgsql security definer
          set search_path = {{schema}}, pg_temp
          as $$ begin
            insert into {{schema}}.{{Tally}} (partition, notes) values (new.partition, 1)
              on conflict (partition) do update set notes = {{Tally}}.notes + 1;
            return null;
          end $$;
        revoke all on function {{schema}}.levee_tally_tallied() from public;
        drop trigger if exists levee_tally_tallied on {{schema}}.{{Notes}};
        create trigger levee_tally_tallied after insert on {{schema}}.{{Notes}} for each row execute function {{schema}}.levee_tally_tallied();
        create or replace function {{schema}}.levee_tally_count() returns bigint language sql stable security definer
          set search_path = {{schema}}, pg_temp
          as $$ select coalesce((select t.notes from {{schema}}.{{Tally}} t
                  where t.partition = split_part({{schema}}.levee_scope(), ':', 1)), 0) $$;
        revoke all on function {{schema}}.levee_tally_count() from public;
        {{(version < 2 ? "" : $$"""
        create or replace function {{schema}}.levee_tally_drained() returns bigint language sql stable security definer
          set search_path = {{schema}}, pg_temp
          as $$ select coalesce(sum(t.notes), 0)::bigint from {{schema}}.{{Tally}} t $$;
        revoke all on function {{schema}}.levee_tally_drained() from public;
        """)}}
        """;

    public override IReadOnlyList<ModuleFunction> Functions(string schema) =>
    [
        new(ModuleRole.Runtime, $"{schema}.levee_tally_count()"),
        .. version < 2 ? Array.Empty<ModuleFunction>() : [new(ModuleRole.Drain, $"{schema}.levee_tally_drained()")],
    ];
}

/// <summary>
/// What the tally holds its part of the database to: its tally kept by its trigger (at start), and its tally reached by no
/// role but through its function (with the isolation check).
/// </summary>
internal sealed class TallyCheck : IModuleCheck
{
    public async Task<IReadOnlyList<string>> IsolationAsync(DbContext db, CancellationToken ct) =>
        await db.Database.SqlQuery<bool>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
                $"select coalesce(has_table_privilege(to_regclass('{db.LeveeSchemaName()}.{TallySchema.Tally}'), 'select'), false) as \"Value\"")).SingleAsync(ct)
            ? [$"The app's role reads {TallySchema.Tally}, which the tally's function alone reads. Fix: revoke select on {TallySchema.Tally} from it."]
            : [];

    public async Task<IReadOnlyList<string>> AtStartAsync(DbContext db, CancellationToken ct) =>
        await db.Database.SqlQuery<bool>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
                $"select exists (select from pg_catalog.pg_trigger where tgname = 'levee_tally_tallied' and tgrelid = to_regclass('{db.LeveeSchemaName()}.{TallySchema.Notes}')) as \"Value\"")).SingleAsync(ct)
            ? []
            : ["The tally's notes aren't tallied. Fix: run LeveeSchema.Modules(LeveeComposition.Modules) as the owner."];
}

/// <summary>What the tally saw of the process: its start, each operation's outcome, each recount.</summary>
public sealed class TallyRecord
{
    public bool Started { get; internal set; }

    public System.Collections.Concurrent.ConcurrentQueue<string> Outcomes { get; } = new();

    public System.Collections.Concurrent.ConcurrentQueue<TallyRecounted> Recounts { get; } = new();
}

/// <summary>A recount: the partition it counted (none for the platform's), the notes it found there, and the role it read them as.</summary>
public sealed record TallyRecounted(string? Partition, long Notes, string Role);

/// <summary>The closed tenant keeps nothing: its operations are refused before their handler.</summary>
internal sealed class TallyAdmission : IAdmission
{
    public const string Closed = "closed";

    public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult(context.Scope.Key == Closed ? Error.Validation(LeveeErrors.InvalidInput, "The tally is closed for this tenant.") : null);
}

internal sealed class TallyOutcomes(TallyRecord record) : IOperationOutcome
{
    public Task RecordAsync(OperationOutcome outcome, CancellationToken ct)
    {
        record.Outcomes.Enqueue(outcome.Operation.Name);
        return Task.CompletedTask;
    }
}

internal sealed class TallyStarted(TallyRecord record) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        record.Started = true;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>A partition's recount, or the platform's (no partition), whose tally reads none.</summary>
[JobKind("levee_tally_recount")]
internal sealed record TallyRecount(string? Partition = null) : IJobArgs;

/// <summary>
/// Oxbow works the queue as the jobs role; the recount reads the tally as the app's role, in a unit of Levee's own in the
/// partition it names, since only the runtime role executes the tally's function.
/// </summary>
internal sealed class TallyRecountWorker(Dispatcher dispatcher, TallyRecord record) : IWorker<TallyRecount>
{
    private static readonly SystemPrincipal Recounter = new("levee.tally");

    public async Task WorkAsync(Job<TallyRecount> job, CancellationToken cancellationToken) =>
        record.Recounts.Enqueue(await dispatcher.InUnitAsync(new WorkScope(job.Args.Partition, ReadOnly: true), Recounter, "the tally's recount",
            async (services, ct) =>
            {
                var (connection, transaction) = services.GetRequiredService<IAmbientTransaction>().Current!.Value;
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = $"select current_user::text, {services.GetRequiredService<DbContext>().LeveeSchemaName()}.levee_tally_count()";
                await using var reader = await command.ExecuteReaderAsync(ct);
                await reader.ReadAsync(ct);
                return new TallyRecounted(job.Args.Partition, reader.GetInt64(1), reader.GetString(0));
            }, cancellationToken));
}

/// <summary>A tenant's tally, read in its scope through the function the tally grants the runtime role.</summary>
internal sealed class CountTallyInHandler(IAmbientTransaction ambient, DbContext db) : IOperationHandler<CountTallyIn, long>
{
    public async Task<Result<long>> HandleAsync(CountTallyIn operation, OperationContext context, CancellationToken ct) =>
        (long)(await Tallied.ScalarAsync(ambient, $"select {db.LeveeSchemaName()}.levee_tally_count()", [], ct))!;
}

/// <summary>Forgets one of the tenant's lines, as its isolation lets the scope's write reach it alone.</summary>
internal sealed class ForgetTallyHandler(IAmbientTransaction ambient, DbContext db) : IOperationHandler<ForgetTally, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ForgetTally operation, OperationContext context, CancellationToken ct) =>
        (bool)(await Tallied.ScalarAsync(ambient, $"with gone as (delete from {db.LeveeSchemaName()}.{TallySchema.Notes} where id = @id returning 1) select exists (select from gone)",
            [new Npgsql.NpgsqlParameter("id", operation.Id)], ct))!
            ? Unit.Value
            : Error.NotFound(TallyErrors.Unknown, "No line of the tenant's has that id.");
}

internal static class Tallied
{
    public static async Task<object?> ScalarAsync(IAmbientTransaction ambient, string sql, Npgsql.NpgsqlParameter[] parameters, CancellationToken ct)
    {
        var (connection, transaction) = ambient.Current!.Value;
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.Parameters.AddRange(parameters);
        return await command.ExecuteScalarAsync(ct);
    }
}
