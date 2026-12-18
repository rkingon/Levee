using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// A job's end through Levee's functions, in the unit of work open in this DI scope: the context's own transaction, so what's
/// written commits or rolls back with it.
/// </summary>
internal sealed class PostgresJobEnds<TContext>(TContext db) : IJobEnds
    where TContext : DbContext
{
    private string Schema => db.LeveeSchemaName();

    public Task OwnAsync(CancellationToken ct) => MarkAsync(LeveeSchema.OwnJobEnds, ct);

    public async Task<bool> InstalledAsync(CancellationToken ct) =>
        await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
            $"select coalesce(has_function_privilege(to_regprocedure('{Schema}.levee_job_end_sweep(regclass)'), 'execute'), false) as \"Value\"")).SingleAsync(ct);

    public Task HoldAsync(JobLink job, DateTimeOffset attempted, CancellationToken ct) =>
        Held(() => PerformAsync("levee_job_end_hold({0}::regclass, {1}, {2})", [job.Table, job.Id, attempted.ToUniversalTime()], ct));

    public Task SucceededAsync(JobLink job, DateTimeOffset attempted, CancellationToken ct) =>
        Held(() => PerformAsync("levee_job_end_succeed({0}::regclass, {1}, {2})", [job.Table, job.Id, attempted.ToUniversalTime()], ct));

    public async Task<JobEndRow?> FindAsync(JobLink job, CancellationToken ct)
    {
        var found = await db.Database.SqlQuery<string?>(FormattableStringFactory.Create(
            $"select {Schema}.levee_job_end_find({{0}}::regclass, {{1}})::text as \"Value\"", job.Table, job.Id)).SingleAsync(ct);
        return found is null ? null : Row(job.Table, found);
    }

    public Task<bool> ReachedAsync(JobLink job, DateTimeOffset? attempted, CancellationToken ct) =>
        Held(() => db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
            $"select {Schema}.levee_job_end_reached({{0}}::regclass, {{1}}, {{2}}) as \"Value\"", job.Table, job.Id, Nullable(attempted?.ToUniversalTime())))
            .SingleAsync(ct));

    public async Task<JobEndRow> DecideAsync(JobLink job, DateTimeOffset? attempted, JobDiscarded discarded, string discard, string input, bool @sealed,
        JobEndCaller caller, CancellationToken ct) =>
        Row(job.Table, await Held(async () =>
        {
            await EndedAsync(job, attempted, ct);
            return await db.Database.SqlQuery<string>(FormattableStringFactory.Create(
                $"select {Schema}.levee_job_end_decide({{0}}::regclass, {{1}}, {{2}}, {{3}}, {{4}}, {{5}}, {{6}}, {{7}}, {{8}}, {{9}}, {{10}}, {{11}}, {{12}})::text as \"Value\"",
                job.Table, job.Id, Nullable(attempted?.ToUniversalTime()), Ends[discarded.End], discarded.ErrorCode, discarded.ErrorKind.ToString(), discarded.Attempts,
                discarded.MayHaveReached, discard, input, @sealed, Text(caller.Scope), Text(caller.Credential?.ToString()))).SingleAsync(ct);
        }));

    public async Task<bool> TakeAsync(JobLink job, CancellationToken ct)
    {
        await db.Database.SqlQuery<string>(FormattableStringFactory.Create(
            "select set_config('levee.job_end', {0}::text || '@' || {1}::regclass::oid::text, true) as \"Value\"", job.Id, job.Table)).SingleAsync(ct);
        return await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
            $"select {Schema}.levee_job_end_take({{0}}::regclass, {{1}}) as \"Value\"", job.Table, job.Id)).SingleAsync(ct);
    }

    public Task DeliveredAsync(JobLink job, CancellationToken ct) =>
        PerformAsync("levee_job_end_delivered({0}::regclass, {1})", [job.Table, job.Id], ct);

    public Task RefusedAsync(JobLink job, DateTimeOffset? attempted, string code, JobDiscarded discarded, JobEndCaller caller, WorkScope target,
        CancellationToken ct) =>
        Held(async () =>
        {
            await EndedAsync(job, attempted, ct);
            return await PerformAsync("levee_job_end_refuse({0}::regclass, {1}, {2}, {3}, {4}, {5}, {6}, {7}, {8}, {9}, {10}, {11}, {12}, {13})",
                [job.Table, job.Id, Nullable(attempted?.ToUniversalTime()), code, target.Key ?? "", target.Platform, caller.Subject, caller.System, Text(caller.Scope),
                    Text(caller.Credential?.ToString()), Ends[discarded.End], discarded.ErrorCode, discarded.ErrorKind.ToString(), discarded.Attempts], ct);
        });

    public async Task<IReadOnlyList<JobEndRow>> StrandedAsync(string jobs, CancellationToken ct) =>
        [.. (await db.Database.SqlQuery<string>(FormattableStringFactory.Create(
            $"select s::text as \"Value\" from {Schema}.levee_job_end_stranded({{0}}::regclass) s", jobs)).ToListAsync(ct)).Select(r => Row(jobs, r))];

    public Task SweepAsync(string jobs, CancellationToken ct) => PerformAsync("levee_job_end_sweep({0}::regclass)", [jobs], ct);

    /// <summary>The execution an end Oxbow decided is for, where it names one, for its functions to hold it to.</summary>
    private async Task EndedAsync(JobLink job, DateTimeOffset? attempted, CancellationToken ct)
    {
        if (attempted is null && job.Ended is { } ended)
        {
            await db.Database.SqlQuery<string>(FormattableStringFactory.Create("select set_config('levee.job_end_ended', {0}, true) as \"Value\"",
                ended.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture))).SingleAsync(ct);
        }
    }

    private Task<string> MarkAsync(string mark, CancellationToken ct) =>
        db.Database.SqlQuery<string>(FormattableStringFactory.Create("select set_config('levee.job_end', {0}, true) as \"Value\"", mark)).SingleAsync(ct);

    // A void function read as a row, since SqlQuery reads one.
    private Task<int> PerformAsync(string call, object[] arguments, CancellationToken ct) =>
        db.Database.SqlQuery<int>(FormattableStringFactory.Create($"select 1 as \"Value\" from (select {Schema}.{call}) performed", arguments)).SingleAsync(ct);

    /// <summary>An attempt the guard no longer holds: its transaction failed, and the run ends as a superseded one does.</summary>
    private static async Task<T> Held<T>(Func<Task<T>> run)
    {
        try
        {
            return await run();
        }
        catch (Exception e) when (Superseded(e) is { } superseded)
        {
            throw new AttemptSuperseded(superseded);
        }
    }

    private static PostgresException? Superseded(Exception? e) => e switch
    {
        null => null,
        PostgresException { SqlState: "LVJ01" } held => held,
        _ => Superseded(e.InnerException),
    };

    private static object Nullable(DateTimeOffset? value) => value is { } at ? at : new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.TimestampTz };

    private static object Text(string? value) => value is null ? new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text } : value;

    private static readonly Dictionary<JobEnd, string> Ends = new()
    {
        [JobEnd.AttemptsSpent] = "attempts_spent",
        [JobEnd.Refused] = "refused",
        [JobEnd.DeadlinePassed] = "deadline_passed",
        [JobEnd.Abandoned] = "abandoned",
    };

    private static JobEndRow Row(string table, string json)
    {
        using var document = JsonDocument.Parse(json);
        var row = document.RootElement;
        string? Text(string name) => row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        bool Flag(string name) => row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
        int? Number(string name) => row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : null;
        var discarded = Text("ended") is { } ended
            ? new JobDiscarded(Ends.FirstOrDefault(e => e.Value == ended, new(JobEnd.Abandoned, ended)).Key, Text("error_code") ?? LeveeErrors.Internal,
                Enum.TryParse<ErrorKind>(Text("error_kind"), out var kind) ? kind : ErrorKind.Internal, Number("attempts") ?? 0, Flag("may_have_reached"))
            : null;
        var scope = Text("scope") ?? "";
        var platform = Flag("platform");
        var target = new WorkScope(platform || scope == "" ? null : scope, ReadOnly: false) { Unscoped = !platform && scope == "", Holder = Text("holder"), EveryHolder = Flag("every_holder") };
        var caller = new JobEndCaller(Text("subject") ?? "", Flag("system"), Text("caller_scope"),
            Enum.TryParse<CredentialKind>(Text("credential"), out var credential) ? credential : null, Member: Flag("member"),
            Access: row.TryGetProperty("access", out var access) && access.ValueKind == JsonValueKind.Array ? [.. access.EnumerateArray().Select(a => a.GetString() ?? "")] : null,
            Guest: Flag("guest"),
            Bound: row.TryGetProperty("bound", out var bound) && bound.ValueKind == JsonValueKind.Object ? bound.Deserialize<DeliveryBound>() : null,
            Holder: Text("caller_holder"));
        return new JobEndRow(new JobLink(table, row.GetProperty("job_id").GetInt64()), Text("state")!, discarded, Text("discard"), Text("discard_input"),
            Flag("sealed"), caller, target);
    }
}

internal static class JobEndChecksAtStart
{
    public static readonly StartupCheck NotInstalled = new("Jobs",
        "{0} a discard, and {1}: each job's end is recorded there before its discard is sent, so the app doesn't start. "
        + "Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants "
        + "(LeveeSchema.Grants, dotnet levee db grants <your_app_role> --jobs-role <your_jobs_role>); the Host starts once both have run.");

    /// <summary>What the runtime role, in its own transaction, finds of the job ends' functions: null when they're there and granted.</summary>
    public static async Task<string?> MissingAsync(DbContext db, IReadOnlyList<string> discarding, CancellationToken ct, IReadOnlyList<string>? processes = null)
    {
        if (discarding.Count == 0 && (processes ?? []).Count == 0)
        {
            return null;
        }
        var schema = db.LeveeSchemaName();
        var functions = LeveeSchema.JobEndFunctions(schema);
        var found = await db.Database.SqlQuery<string>(FormattableStringFactory.Create($$"""
            select case
              when to_regclass('{{schema}}.{{LeveeSchema.JobEndTable}}') is null or exists (select 1 from unnest({0}::text[]) f where to_regprocedure(f) is null)
                then 'missing'
              when exists (select 1 from unnest({1}::text[]) f where to_regprocedure(f) is null)
                then 'unreached'
              when not exists (select 1 from pg_attribute where attrelid = to_regclass('{{schema}}.{{LeveeSchema.JobEndTable}}') and attname = 'bound' and not attisdropped)
                then 'unbound'
              when exists (select 1 from unnest({0}::text[] || {1}::text[]) f where not has_function_privilege(to_regprocedure(f), 'execute'))
                then 'ungranted'
              else 'ok' end as "Value"
            """, new object[] { functions, LeveeSchema.JobReachFunctions(schema) })).SingleAsync(ct);
        var named = JobEndsUsed.Named(discarding, processes);
        return found switch
        {
            "missing" => JobEndChecksAtStart.NotInstalled.Format(named, $"{schema}'s Levee schema has no {LeveeSchema.JobEndTable} or its functions (an installation from before 0.0.1-alpha.6.6)"),
            "unreached" => JobEndChecksAtStart.NotInstalled.Format(named, $"{schema}'s Levee schema is from before 0.9.0, which marks a job whose run may have reached a vendor with an unbilled send"),
            // Its decide would keep no delivery's binding, so a discard settled later would run unheld.
            "unbound" => JobEndChecksAtStart.NotInstalled.Format(named, $"{schema}'s Levee schema is from before 0.11.0, which keeps the binding of the vendor's delivery that enqueued a job"),
            "ungranted" => JobEndChecksAtStart.NotInstalled.Format(named, $"the runtime role isn't granted {schema}.{LeveeSchema.JobEndTable}'s functions"),
            _ => null,
        };
    }
}
