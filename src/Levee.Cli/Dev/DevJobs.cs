using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Oxbow;

namespace Levee.Cli;

/// <summary>A job as the collector serves it: what the queue says of it, never its input or its metadata whole.</summary>
/// <param name="Operation">The operation an unsealed job of Levee's runs; null for a sealed one, whose input is encrypted.</param>
/// <param name="Process">The process an unsealed process job of Levee's runs, by its type's full name.</param>
/// <param name="Stuck">Running and quiet (no attempt started, no heartbeat) past <see cref="DevJobs.StuckAfter"/>: a suspect, not proof its run is gone.</param>
/// <param name="RescueRequestedAt">When a rescue of its running attempt was asked for, while the request stands: Oxbow's leader applies it on its next pass.</param>
/// <param name="LinkedCallId">The call that enqueued it, which several jobs can share; each attempt is a call of its own, linked to it.</param>
/// <param name="Attempts">Each failed attempt, oldest first: only on one job's answer.</param>
internal sealed record DevJob(int V, long Id, string Kind, string? Operation, string? Process, string Queue, DevJobState State, bool Stuck,
    int Attempt, int MaxAttempts, DateTimeOffset CreatedAt, DateTimeOffset ScheduledAt, DateTimeOffset? AttemptedAt, DateTimeOffset? LastSeenAt,
    DateTimeOffset? RescueRequestedAt, DateTimeOffset? FinalizedAt, string? LinkedCallId, IReadOnlyList<DevJobAttempt>? Attempts = null);

/// <param name="Exception">The type of what it threw, never its message.</param>
/// <param name="Code">One of Levee's own codes, where Levee ended it with one; an app's code is its call's, in its trace.</param>
internal sealed record DevJobAttempt(int Attempt, DateTimeOffset At, JobFailures.Ended End, string? Exception, string? Code, string? Trace);

/// <param name="Truncated">The scan for stuck jobs stopped at its cap before it read every running one.</param>
internal sealed record DevJobList(int V, IReadOnlyList<DevJob> Jobs, int StuckAfterSeconds, bool Truncated);

/// <summary>A job's state as a person debugging the Worker asks after it: Oxbow's eight, in the six that differ to them.</summary>
internal enum DevJobState
{
    /// <summary>Waiting to run: available, scheduled, or held behind its sequence or batch.</summary>
    Pending,
    Running,

    /// <summary>An attempt failed, and another is coming (Oxbow's retryable).</summary>
    Failed,

    /// <summary>Out of attempts, or ended for good by its operation (Oxbow's discarded).</summary>
    Dead,
    Completed,
    Cancelled,
}

/// <summary>What the collector reads of Oxbow's rows, and how it says it.</summary>
internal static partial class DevJobs
{
    /// <summary>
    /// How long a running job goes without a sign (its attempt starting, a heartbeat) before it's shown as stuck: twice
    /// Oxbow's default job timeout. Oxbow keeps no record of which process holds a run, so quiet is all there is to go on.
    /// </summary>
    public static readonly TimeSpan StuckAfter = TimeSpan.FromMinutes(2);

    public static readonly IReadOnlyDictionary<string, DevJobState?> States = new Dictionary<string, DevJobState?>(StringComparer.Ordinal)
    {
        ["pending"] = DevJobState.Pending,
        ["running"] = DevJobState.Running,
        ["stuck"] = null,
        ["failed"] = DevJobState.Failed,
        ["dead"] = DevJobState.Dead,
        ["completed"] = DevJobState.Completed,
        ["cancelled"] = DevJobState.Cancelled,
    };

    public static DevJobState Of(JobState state) => state switch
    {
        JobState.Available or JobState.Scheduled or JobState.Pending => DevJobState.Pending,
        JobState.Running => DevJobState.Running,
        JobState.Retryable => DevJobState.Failed,
        JobState.Discarded => DevJobState.Dead,
        JobState.Completed => DevJobState.Completed,
        JobState.Cancelled => DevJobState.Cancelled,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
    };

    public static IReadOnlyList<JobState> Of(DevJobState state) => state switch
    {
        DevJobState.Pending => [JobState.Available, JobState.Scheduled, JobState.Pending],
        DevJobState.Running => [JobState.Running],
        DevJobState.Failed => [JobState.Retryable],
        DevJobState.Dead => [JobState.Discarded],
        DevJobState.Completed => [JobState.Completed],
        DevJobState.Cancelled => [JobState.Cancelled],
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
    };

    /// <summary>When the run last showed it's alive: a heartbeat can be an earlier attempt's, so the later of the two.</summary>
    public static DateTimeOffset? LastSeen(JobRow row) =>
        row.HeartbeatAt is { } beat && (row.AttemptedAt is not { } attempted || beat > attempted) ? beat : row.AttemptedAt;

    public static bool Stuck(JobRow row, DateTimeOffset now) => row.State == JobState.Running && LastSeen(row) is { } seen && now - seen > StuckAfter;

    public static DevJob Shown(JobRow row, DateTimeOffset now, bool attempts = false) =>
        new(DevShapes.Version, row.Id, row.Kind, Named(row, "levee_operation", "operation", OperationName()), Named(row, "levee_process", "process", ProcessName()),
            row.Queue, Of(row.State), Stuck(row, now), row.Attempt, row.MaxAttempts, row.CreatedAt, row.ScheduledAt, row.AttemptedAt, LastSeen(row),
            row.RescueRequestedAt, row.FinalizedAt, LinkedCall(row.Metadata),
            attempts ? [.. row.Errors.OrderBy(e => e.Attempt).ThenBy(e => e.At).Select(Attempt)] : null);

    /// <summary>
    /// <paramref name="job"/>, each attempt Levee ended as a bug named by the type its operation threw, as the attempt's own
    /// record in <paramref name="traces"/> says, where the process that caught it read it: never from the error's text,
    /// which a process writes, nor from another call (a send it made that failed otherwise). The record is the one its worker
    /// made for that attempt of that job in <paramref name="queue"/>: a trace id can be absent, or shared by attempts, and a
    /// job's id is one queue's while the ring holds every run's, so neither alone joins anything. Where the ring holds two
    /// records for it, neither is taken. An attempt with none keeps what its row says.
    /// </summary>
    public static DevJob Thrown(DevJob job, string queue, DevRing<DevTrace> traces) => job.Attempts is not { } attempts ? job : job with
    {
        Attempts = [.. attempts.Select(a => a is { Code: LeveeErrors.Internal }
            && traces.Newest(2, t => t is { Kind: DevCallKind.Job } && t.Job == new DevJobRun(queue, job.Id, a.Attempt)) is [{ Outcome.Thrown: { } thrown }]
                ? a with { Exception = thrown } : a)],
    };

    private static DevJobAttempt Attempt(AttemptError error)
    {
        var read = JobFailures.Read(error.Error);
        return new(error.Attempt, error.At, read.End, read.Exception, read.Code, read.Trace);
    }

    /// <summary>The enqueuer's call id, only as dev-trace writes one: anything else in its place is no call.</summary>
    public static string? LinkedCall(JsonElement metadata) =>
        metadata.ValueKind == JsonValueKind.Object && metadata.TryGetProperty(OxbowSql.Call, out var call) && call.ValueKind == JsonValueKind.String
        && call.GetString() is { } id && CallId().IsMatch(id) ? id : null;

    /// <summary>
    /// What an unsealed job of Levee's names, by the one field the guard reads (any casing, once), held to the shape Levee
    /// writes there; a sealed job's is encrypted, and another kind's isn't Levee's to read.
    /// </summary>
    private static string? Named(JobRow row, string kind, string field, Regex shape)
    {
        if (row.Kind != kind || row.Args.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        var named = row.Args.EnumerateObject().Where(p => string.Equals(p.Name, field, StringComparison.OrdinalIgnoreCase)).ToList();
        if (named is not [{ Value.ValueKind: JsonValueKind.String } one])
        {
            return null;
        }
        // A process is stored by its input type's full name and assembly; its full name is what a person knows it by.
        var value = one.Value.GetString()!;
        var name = field == "process" && value.IndexOf(", ", StringComparison.Ordinal) is var at and > 0 ? value[..at] : value;
        return shape.IsMatch(name) ? name : null;
    }

    [GeneratedRegex("^[0-9a-f]{32}$", RegexOptions.CultureInvariant)]
    private static partial Regex CallId();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_.]{0,199}$", RegexOptions.CultureInvariant)]
    private static partial Regex OperationName();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_.+`]{0,299}$", RegexOptions.CultureInvariant)]
    private static partial Regex ProcessName();

    /// <summary>The states <c>?state=</c> names, comma-separated, or null for every one; an unknown one is refused.</summary>
    public static IReadOnlySet<string>? Asked(string? state)
    {
        if (string.IsNullOrWhiteSpace(state))
        {
            return null;
        }
        var asked = state.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
        return asked.FirstOrDefault(s => !States.ContainsKey(s)) is { } unknown
            ? throw new DevQueueRefused(StatusCodes.Status400BadRequest, $"There's no job state {unknown}: ?state= takes {string.Join(", ", States.Keys)}, comma-separated.")
            : asked;
    }

    /// <summary>The page Oxbow is asked for at a time while stuck jobs are looked for, and how many running ones are read at most.</summary>
    internal const int StuckPage = 500;

    internal const int StuckScan = 20_000;

    /// <summary>
    /// The newest <paramref name="last"/> jobs in the states asked: those Oxbow filters by state from one page, and stuck ones
    /// (running, quiet past <see cref="StuckAfter"/>) read from every running page, newest first, until enough are found, none
    /// are left, or <see cref="StuckScan"/> have been read.
    /// </summary>
    public static async Task<DevJobList> ListAsync(IOxbowClient client, IReadOnlySet<string>? asked, int last, DateTimeOffset now, CancellationToken ct)
    {
        var states = asked?.Select(s => States[s]).OfType<DevJobState>().SelectMany(Of).Distinct().ToList();
        var found = new List<JobRow>();
        if (asked is null || states!.Count > 0)
        {
            found.AddRange((await client.ListAsync(new JobListQuery { States = states, Descending = true, Limit = last }, ct)).Jobs);
        }
        var truncated = false;
        if (asked is not null && asked.Contains("stuck") && !asked.Contains("running"))
        {
            string? cursor = null;
            var read = 0;
            var stuck = new List<JobRow>();
            do
            {
                var page = await client.ListAsync(new JobListQuery { States = [JobState.Running], Descending = true, Limit = StuckPage, Cursor = cursor }, ct);
                read += page.Jobs.Count;
                stuck.AddRange(page.Jobs.Where(j => Stuck(j, now)));
                cursor = page.NextCursor;
            }
            while (cursor is not null && stuck.Count < last && read < StuckScan);
            truncated = cursor is not null && stuck.Count < last;
            found.AddRange(stuck);
        }
        return new(DevShapes.Version, [.. found.DistinctBy(j => j.Id).OrderByDescending(j => j.Id).Take(last).Select(j => Shown(j, now))],
            (int)StuckAfter.TotalSeconds, truncated);
    }

    /// <summary>Why a rescue wasn't requested: the job isn't running, the attempt asked after is no longer the one running, or it was heard from lately.</summary>
    public static string RunningRefusal(long id, DateTimeOffset asked, JobRow row)
    {
        var job = id.ToString(CultureInfo.InvariantCulture);
        return row.State != JobState.Running
            ? $"Job {job} is {Of(row.State).ToString().ToLowerInvariant()} now, no longer running the attempt asked after, so nothing was done. Fix: dotnet levee dev jobs {job} reads it again; retry it from there if it's to run again."
            : row.AttemptedAt != asked
            ? $"Job {job} started a new attempt since the one asked after, so no rescue was requested for it. Fix: dotnet levee dev jobs {job} reads it again; retry it once it's stuck."
            : $"Job {job} is running and was heard from (its attempt starting or a heartbeat) within {StuckAfter.TotalMinutes.ToString(CultureInfo.InvariantCulture)} minutes, "
              + "so it isn't stuck and no rescue was requested. Fix: retry it once dotnet levee dev jobs --stuck lists it; a Worker stopped while a run honors its token hands that run back as it stops.";
    }
}

/// <summary>Why the collector can't answer from the queue: its status and what to do.</summary>
internal sealed class DevQueueRefused(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>An open queue: Oxbow's client, and which queue it reads (<see cref="JobQueue.Of"/>), so a trace's job is taken for one of its own alone.</summary>
internal sealed record DevOpenQueue(IOxbowClient Client, string Name);

/// <summary>The queue a jobs route reads: Oxbow's client, as the jobs role, on the checkout's database.</summary>
internal interface IDevQueue
{
    /// <summary>Oxbow's client and the queue it reads, or <see cref="DevQueueRefused"/> saying why there's none.</summary>
    Task<DevOpenQueue> OpenAsync(CancellationToken ct);

    /// <summary>What a failed connection says: the next request checks where the queue is again.</summary>
    void Forget();
}

/// <summary>
/// The checkout's queue, found as dev left it: the jobs role a live launch provisioned, on the container dev made for this
/// checkout (its labels checked, its port read from docker as it is now, never from what a launch says), the role held
/// to the worker's grants and nothing more before a row is read.
/// </summary>
internal sealed class DevQueues(string root, DevRun run, DevDatabase.IDocker docker, Func<string, NpgsqlDataSource>? sources = null) : IDevQueue, IAsyncDisposable
{
    // A port docker reported stays believed this long, so a UI's polling doesn't ask docker on every request.
    private static readonly TimeSpan PortKept = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _gate = new(1, 1);

    // Every provider built stays until the collector stops: a request still reading through a replaced one keeps its data source.
    private readonly List<ServiceProvider> _built = [];
    private (string Role, int Port, DevOpenQueue Queue)? _open;
    private (int Port, DateTimeOffset At)? _port;

    /// <summary>The providers kept, each a client handed out.</summary>
    internal int Kept => _built.Count;

    public async Task<DevOpenQueue> OpenAsync(CancellationToken ct)
    {
        var roles = run.JobsRoles();
        if (roles.Count == 0)
        {
            throw new DevQueueRefused(StatusCodes.Status404NotFound,
                "No dotnet levee dev running for this checkout made a database with jobs, so there's no queue to read. "
                + "Fix: run dotnet levee dev with the Host that runs jobs, given dev's database (no --no-database, no server of its own).");
        }
        if (roles is not [var role])
        {
            throw new DevQueueRefused(StatusCodes.Status409Conflict,
                $"The dotnet levee dev runs of this checkout name different jobs roles ({string.Join(", ", roles)}), so which works the queue isn't dev's to guess. "
                + "Fix: give the Hosts one Postgres:Logins:jobs:Username and run dotnet levee dev again.");
        }
        await _gate.WaitAsync(ct);
        try
        {
            var names = Names();
            var port = await PortAsync(names, ct);
            if (_open is { } open && open.Role == role && open.Port == port)
            {
                return open.Queue;
            }
            var connection = DevDatabase.Connection(names, port, role);
            var source = (sources ?? NpgsqlDataSource.Create)(connection);
            try
            {
                await VerifyAsync(source, role, ct);
            }
            catch
            {
                // Refused or unreached, it was never handed out: a UI polling a refused queue would otherwise pile up pools.
                await source.DisposeAsync();
                throw;
            }
            var services = new ServiceCollection().AddLogging().AddSingleton(source);
            services.AddOxbow(o =>
            {
                o.Schema = "public";
                o.TablePrefix = "oxbow_";
            });
            var provider = services.BuildServiceProvider();
            _built.Add(provider);
            var queue = new DevOpenQueue(provider.GetRequiredService<IOxbowClient>(), JobQueue.Of(connection));
            _open = (role, port, queue);
            return queue;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Forget()
    {
        _open = null;
        _port = null;
    }

    private DevDatabase.Names Names()
    {
        try
        {
            return DevDatabase.For(root);
        }
        catch (CliException e)
        {
            throw new DevQueueRefused(StatusCodes.Status404NotFound, e.Message);
        }
    }

    private async Task<int> PortAsync(DevDatabase.Names names, CancellationToken ct)
    {
        if (_port is { } kept && DateTimeOffset.UtcNow - kept.At < PortKept)
        {
            return kept.Port;
        }
        int? port;
        try
        {
            port = await DevDatabase.RunningPortAsync(docker, names, ct);
        }
        catch (CliException e)
        {
            throw new DevQueueRefused(StatusCodes.Status404NotFound, e.Message);
        }
        if (port is not { } running)
        {
            throw new DevQueueRefused(StatusCodes.Status503ServiceUnavailable,
                $"The checkout's Postgres ({names.Container}) isn't running, so the queue can't be read. Fix: dotnet levee dev starts it.");
        }
        _port = (running, DateTimeOffset.UtcNow);
        return running;
    }

    /// <summary>
    /// The role is the queue's worker, as Levee's grants make one, and no more: the policy that lets it see every job names
    /// it, it holds Oxbow's grants, and it neither bypasses row-level security nor owns the queue, so a launch that names
    /// the app's role or the owner is refused before a row is read.
    /// </summary>
    internal static async Task VerifyAsync(NpgsqlDataSource source, string role, CancellationToken ct)
    {
        await using var command = source.CreateCommand("""
            select r.rolsuper or r.rolbypassrls,
              pg_has_role(current_user, c.relowner, 'MEMBER'),
              exists (select 1 from pg_policy p where p.polrelid = c.oid and p.polname = 'levee_oxbow_worker' and r.oid = any (p.polroles)),
              has_table_privilege('public.oxbow_job', 'select') and has_table_privilege('public.oxbow_job', 'update')
            from pg_roles r, pg_class c
            where r.rolname = current_user and c.oid = to_regclass('public.oxbow_job')
            """);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            throw new DevQueueRefused(StatusCodes.Status404NotFound,
                "The checkout's database has no public.oxbow_job, so there's no queue to read. Fix: dotnet levee dev installs Oxbow's tables for an app that runs jobs.");
        }
        var (bypasses, owns, works, granted) = (reader.GetBoolean(0), reader.GetBoolean(1), reader.GetBoolean(2), reader.GetBoolean(3));
        if (bypasses || owns || !works || !granted)
        {
            throw new DevQueueRefused(StatusCodes.Status409Conflict,
                $"{role} isn't the queue's jobs role as Levee's grants make one ({(bypasses ? "it bypasses row-level security" : owns ? "it owns the queue" : !works ? "no levee_oxbow_worker policy names it" : "it lacks Oxbow's grants")}), "
                + "and dev reads the queue as that role alone. Fix: name the jobs role as Postgres:Logins:jobs:Username, a role of its own, and run dotnet levee dev again.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var provider in _built)
        {
            if (provider.GetService<NpgsqlDataSource>() is { } source)
            {
                await source.DisposeAsync();
            }
            await provider.DisposeAsync();
        }
        _gate.Dispose();
    }
}

/// <summary>The queue's routes: what's waiting, running, stuck, failed and dead, one job's attempts, and a retry.</summary>
internal static class DevJobsRoutes
{
    public static void Map(IEndpointRouteBuilder routes, DevCollector collector)
    {
        routes.MapGet("/jobs", (string? state, int? last, CancellationToken ct) => AnswerAsync(collector, async queue =>
        {
            var asked = DevJobs.Asked(state);
            return Results.Json(await DevJobs.ListAsync(queue.Client, asked, Math.Clamp(last ?? 50, 1, 1000), DateTimeOffset.UtcNow, ct), DevJson.Served);
        }, ct));
        routes.MapGet("/jobs/{id:long}", (long id, CancellationToken ct) => AnswerAsync(collector, async queue =>
            await queue.Client.GetAsync(id, ct) is { } row ? Results.Json(Shown(collector, queue, row), DevJson.Served) : Missing(id), ct));
        // Not bearer-only: the UI retries from a browser, held to the collector's origin and its session's antiforgery header.
        routes.MapPost("/jobs/{id:long}/retry", (long id, string? attemptedAt, CancellationToken ct) => AnswerAsync(collector, async queue =>
        {
            // An attempt named is a rescue of that attempt and nothing else: retried, a job that finished since would run again.
            if (Seen(attemptedAt) is { } asked)
            {
                return Rescued(collector, queue, id, asked, await queue.Client.RequestRescueAsync(id, asked, DevJobs.StuckAfter, ct));
            }
            JobRow? row;
            try
            {
                row = await queue.Client.RetryAsync(id, ct);
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return Refused(StatusCodes.Status409Conflict,
                    $"Job {id.ToString(CultureInfo.InvariantCulture)} wasn't retried: a live job holds the unique key it would take back. Fix: let that one finish, or cancel it, first.");
            }
            // Oxbow's retry leaves a running job alone; a stuck one is its rescuer's, asked for the attempt running now.
            return row is { State: JobState.Running, AttemptedAt: { } running }
                ? Rescued(collector, queue, id, running, await queue.Client.RequestRescueAsync(id, running, DevJobs.StuckAfter, ct))
                : row is null ? Missing(id)
                : Results.Json(Shown(collector, queue, row), DevJson.Served);
        }, ct));
    }

    /// <summary>What Oxbow answered a rescue decides it: the job can have started again, moved on, or gone since it was read.</summary>
    private static IResult Rescued(DevCollector collector, DevOpenQueue queue, long id, DateTimeOffset asked, JobRow? row) =>
        row is null ? Missing(id)
        : row is { State: JobState.Running, RescueRequestedAt: not null } && row.AttemptedAt == asked
            ? Results.Json(Shown(collector, queue, row), DevJson.Served, statusCode: StatusCodes.Status202Accepted)
        : Refused(StatusCodes.Status409Conflict, DevJobs.RunningRefusal(id, asked, row));

    private static DevJob Shown(DevCollector collector, DevOpenQueue queue, JobRow row) =>
        DevJobs.Thrown(DevJobs.Shown(row, DateTimeOffset.UtcNow, attempts: true), queue.Name, collector.Traces);

    private static async Task<IResult> AnswerAsync(DevCollector collector, Func<DevOpenQueue, Task<IResult>> answer, CancellationToken ct)
    {
        try
        {
            return await answer(await collector.Queue.OpenAsync(ct));
        }
        catch (DevQueueRefused refused)
        {
            return Refused(refused.Status, refused.Message);
        }
        catch (NpgsqlException e) when (!ct.IsCancellationRequested)
        {
            collector.Queue.Forget();
            return Refused(StatusCodes.Status503ServiceUnavailable,
                $"The checkout's queue isn't reached as the jobs role ({e.GetType().Name}{(e is PostgresException p ? $" {p.SqlState}" : "")}). Fix: dotnet levee dev starts its Postgres; run it again if it stopped.");
        }
    }

    /// <summary><c>?attemptedAt=</c>, the running attempt a rescue is asked for, as a job's <c>attemptedAt</c> is served.</summary>
    private static DateTimeOffset? Seen(string? attemptedAt) =>
        attemptedAt is null ? null
        : DateTimeOffset.TryParse(attemptedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) ? at
        : throw new DevQueueRefused(StatusCodes.Status400BadRequest,
            $"?attemptedAt={attemptedAt} isn't a time. Fix: the job's attemptedAt as GET /jobs/{{id}} serves it, URL-encoded and to the microsecond.");

    private static IResult Missing(long id) => Refused(StatusCodes.Status404NotFound, $"There's no job {id.ToString(CultureInfo.InvariantCulture)} in the checkout's queue.");

    private static IResult Refused(int status, string message) => Results.Json(new { message }, DevJson.Served, statusCode: status);
}
