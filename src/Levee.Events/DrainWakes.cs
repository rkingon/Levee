using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Levee.Oxbow;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Oxbow;

namespace Levee.Events;

/// <summary>What the writer, the listener and the run agree on of a drain woken as what it may take commits.</summary>
internal static class DrainWake
{
    public const string Channel = "levee_drain_wake";

    /// <summary>The metadata a woken run's job carries: its args stay the schedule's, so its unique key and an older worker read it as one.</summary>
    public const string Marked = "levee:wake";

    // Oxbow's, where a job names none.
    public const string DefaultQueue = "default";

    private static readonly IReadOnlyList<JobState> LiveStates =
        [JobState.Available, JobState.Pending, JobState.Running, JobState.Scheduled, JobState.Retryable];

    public static bool Wakes(DrainOptions options) => options.WakeOnCommit && options.Filter.TakesCommitted;

    /// <summary>The wake's payload: its schema too, so two installations sharing a database never wake each other's drains.</summary>
    public static string Payload(DrainRegistration drain) => $"{drain.Options.Schema}.{drain.Name}";

    public static string PeriodicName(string drain) => $"levee-events:{drain}";

    /// <summary>How the drain's job is enqueued, by its schedule or a wake: one live at a time, whichever enqueued it.</summary>
    public static InsertOptions Schedule(DrainOptions options, bool woken) => new()
    {
        Queue = options.Queue,
        Unique = new UniqueOptions { ByArgs = true, ByState = LiveStates },
        Metadata = woken ? new JsonObject { [Marked] = true } : null,
    };

    public static bool Woken(JsonElement metadata) =>
        metadata.ValueKind == JsonValueKind.Object && metadata.TryGetProperty(Marked, out var woken) && woken.ValueKind == JsonValueKind.True;

    /// <summary>The drains this process listens for: those woken on commit whose queue it works, unless Oxbow only polls here.</summary>
    public static IReadOnlyList<DrainRegistration> Listened(IServiceProvider services)
    {
        var oxbow = services.GetRequiredService<IOptions<OxbowOptions>>().Value;
        if (services.GetService<LeveeOxbowRoles>()?.Works != true || oxbow.PollOnly)
        {
            return [];
        }
        return [.. services.GetServices<DrainRegistration>().Where(d => Wakes(d.Options) && oxbow.Queues.ContainsKey(d.Options.Queue ?? DefaultQueue))];
    }
}

/// <summary>
/// The writer's side, in every process composing a drain woken on commit: each audited write whose COMMIT wasn't refused
/// marks every such drain whose filter may take it, and a sender per drain turns its mark into one NOTIFY on the drain's
/// own data source, the app's database, where its queue's listeners are. A mark is a flag, so a burst costs one NOTIFY
/// in flight and one behind it, and nothing queues.
/// </summary>
internal sealed partial class DrainWakes : BackgroundService, IAuditCommitted
{
    private readonly OperationCatalog _catalog;
    private readonly ILogger<DrainWakes> _log;
    private readonly IReadOnlyDictionary<string, Sender> _senders;

    public DrainWakes(IEnumerable<DrainRegistration> registrations, OperationCatalog catalog, DrainSources sources, ILogger<DrainWakes> log)
    {
        _catalog = catalog;
        _log = log;
        _senders = registrations.Where(r => DrainWake.Wakes(r.Options))
            .ToDictionary(r => r.Name, r => new Sender(r, new Lazy<NpgsqlDataSource>(() => sources[r.Name])), StringComparer.Ordinal);
    }

    private sealed class Sender(DrainRegistration registration, Lazy<NpgsqlDataSource> source)
    {
        public DrainRegistration Registration { get; } = registration;

        public Lazy<NpgsqlDataSource> Source { get; } = source;

        public Channel<bool> Signal { get; } = System.Threading.Channels.Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
        });

        public int Marked;

        public long Sent;

        public void Mark()
        {
            if (Interlocked.Exchange(ref Marked, 1) == 0)
            {
                Signal.Writer.TryWrite(true);
            }
        }
    }

    public void Committed(AuditEntry entry)
    {
        if (_catalog.Find(entry.Operation) is not { } operation)
        {
            return;
        }
        foreach (var sender in _senders.Values)
        {
            if (sender.Registration.Options.Filter.MayTakeCommitted(operation, entry.Events, entry.SubjectKind))
            {
                sender.Mark();
            }
        }
    }

    /// <summary>A run that may have left what's committed unread wakes its drain again.</summary>
    public void Wake(string drain)
    {
        if (_senders.TryGetValue(drain, out var sender))
        {
            sender.Mark();
        }
    }

    /// <summary>How many wakes this process has sent for <paramref name="drain"/>.</summary>
    internal long Sent(string drain) => _senders.TryGetValue(drain, out var sender) ? Interlocked.Read(ref sender.Sent) : 0;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(_senders.Values.Select(s => SendAsync(s, stoppingToken)));

    private async Task SendAsync(Sender sender, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await sender.Signal.Reader.ReadAsync(ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            // Taken before it's sent: a commit marking it meanwhile is sent after, never cleared by this one.
            if (Interlocked.Exchange(ref sender.Marked, 0) == 0)
            {
                continue;
            }
            try
            {
                await using var notify = sender.Source.Value.CreateCommand("select pg_notify($1, $2)");
                notify.Parameters.AddWithValue(DrainWake.Channel);
                notify.Parameters.AddWithValue(DrainWake.Payload(sender.Registration));
                await notify.ExecuteNonQueryAsync(ct);
                Interlocked.Increment(ref sender.Sent);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                LogSendFailed(_log, e, sender.Registration.Name);
                sender.Mark();
                await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The drain {Drain}'s wake couldn't be sent; it's sent again, and its schedule delivers meanwhile")]
    private static partial void LogSendFailed(ILogger logger, Exception exception, string drain);
}

/// <summary>
/// The queue's side, in a process that works the queue of a drain woken on commit and listens (not <c>PollOnly</c>): one
/// LISTEN connection of the jobs role's, and on each wake the drain's job enqueued as its schedule enqueues it, so Oxbow's
/// uniqueness, queue pause, timeout and retries hold a woken run as any. A wake that meets the drain's job running waits
/// for it to end, then enqueues the run that reads what it missed. After each (re)connect every drain it listens for is
/// woken once, since what committed while nothing listened is unknown.
/// </summary>
internal sealed partial class DrainWakeListener(IServiceProvider services, ILogger<DrainWakeListener> log) : BackgroundService
{
    private sealed class Waking(DrainRegistration registration)
    {
        public DrainRegistration Registration { get; } = registration;

        /// <summary>How many wakes have arrived, and how many of them a job enqueued or met already reads after.</summary>
        public long Arrived;

        public long Covered;

        public int Active;
    }

    private IReadOnlyDictionary<string, Waking> _drains = new Dictionary<string, Waking>();
    private readonly ConcurrentDictionary<Task, byte> _resolving = new();
    private CancellationToken _stopping;

    private int _connects;

    /// <summary>How many times the listener has begun listening, for a test to wait on.</summary>
    internal int Connects => Volatile.Read(ref _connects);

    /// <summary>Awaited before each resolution of a drain's wakes; a test's holds one to order it against a run.</summary>
    internal Func<string, CancellationToken, Task>? Resolving { get; set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var listened = DrainWake.Listened(services);
        if (listened.Count == 0)
        {
            return;
        }
        _stopping = stoppingToken;
        _drains = listened.ToDictionary(DrainWake.Payload, d => new Waking(d), StringComparer.Ordinal);
        var jobs = services.GetRequiredKeyedService<NpgsqlDataSource>(LeveeOxbow.JobsDataSource);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = await jobs.OpenConnectionAsync(stoppingToken);
                connection.Notification += (_, e) => Wake(e.Payload);
                await using (var listen = new NpgsqlCommand($"listen {DrainWake.Channel}", connection))
                {
                    await listen.ExecuteNonQueryAsync(stoppingToken);
                }
                Interlocked.Increment(ref _connects);
                foreach (var payload in _drains.Keys)
                {
                    Wake(payload);
                }
                // Bounded waits, so a stop is heard, and the connection kept alive by the listener itself, as Levee's signal
                // listener does: Npgsql keeps one alive only within a single wait.
                var keepAlive = new NpgsqlConnectionStringBuilder(connection.ConnectionString).KeepAlive is > 0 and var seconds
                    ? TimeSpan.FromSeconds(seconds)
                    : (TimeSpan?)null;
                var kept = Stopwatch.GetTimestamp();
                while (!stoppingToken.IsCancellationRequested)
                {
                    await connection.WaitAsync(TimeSpan.FromSeconds(1), stoppingToken);
                    if (keepAlive is { } every && Stopwatch.GetElapsedTime(kept) >= every)
                    {
                        await using (var probe = new NpgsqlCommand("select 1", connection))
                        {
                            await probe.ExecuteNonQueryAsync(stoppingToken);
                        }
                        kept = Stopwatch.GetTimestamp();
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e) when (e is NpgsqlException or InvalidOperationException or IOException or TimeoutException)
            {
                LogDropped(log, e);
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private void Wake(string payload)
    {
        if (!_drains.TryGetValue(payload, out var waking))
        {
            return;
        }
        Interlocked.Increment(ref waking.Arrived);
        if (!Start(waking))
        {
            Telemetry.WakeCoalesced(waking.Registration.Name, log);
        }
    }

    private bool Start(Waking waking)
    {
        if (Interlocked.CompareExchange(ref waking.Active, 1, 0) != 0)
        {
            return false;
        }
        Task resolving;
        using (ExecutionContext.SuppressFlow())
        {
            resolving = Task.Run(() => ResolveAllAsync(waking));
        }
        _resolving.TryAdd(resolving, 0);
        _ = resolving.ContinueWith(t => _resolving.TryRemove(t, out _), TaskScheduler.Default);
        return true;
    }

    /// <summary>
    /// One resolver per drain at a time, until every wake that arrived is covered. Both sides fence (the arrival's increment, the
    /// resolver's exchange as it lets go), so a wake arriving as it ends is seen by one of them.
    /// </summary>
    private async Task ResolveAllAsync(Waking waking)
    {
        while (true)
        {
            while (Interlocked.Read(ref waking.Arrived) != waking.Covered)
            {
                try
                {
                    if (Resolving is { } resolving)
                    {
                        await resolving(waking.Registration.Name, _stopping);
                    }
                    waking.Covered = await ResolveAsync(waking.Registration, () => Interlocked.Read(ref waking.Arrived), _stopping);
                }
                catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception e)
                {
                    LogEnqueueFailed(log, e, waking.Registration.Name);
                    await Task.Delay(TimeSpan.FromSeconds(1), _stopping).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    if (_stopping.IsCancellationRequested)
                    {
                        return;
                    }
                }
            }
            Interlocked.Exchange(ref waking.Active, 0);
            if (Interlocked.Read(ref waking.Arrived) == waking.Covered || Interlocked.CompareExchange(ref waking.Active, 1, 0) != 0)
            {
                return;
            }
        }
    }

    /// <summary>
    /// The drain's job enqueued for the wakes arrived so far, as its schedule enqueues it, unless its periodic job is paused:
    /// decided in the insert's own transaction, whose queue NOTIFY commits with it. A live job that hasn't started reads what
    /// committed; one running may have read before it, so the wake waits for it to end, then enqueues again unless a job
    /// enqueued since will. Returns how many of <paramref name="arrived"/>'s wakes the job it enqueued or met reads after.
    /// </summary>
    private async Task<long> ResolveAsync(DrainRegistration drain, Func<long> arrived, CancellationToken ct)
    {
        var jobs = services.GetRequiredKeyedService<NpgsqlDataSource>(LeveeOxbow.JobsDataSource);
        var client = services.GetRequiredService<IOxbowNpgsqlClient>();
        var oxbow = services.GetRequiredService<IOptions<OxbowOptions>>().Value;
        var job = $"{oxbow.Schema}.{oxbow.TablePrefix}job";
        var began = Stopwatch.GetTimestamp();
        // The running job waited for, when it was met, and the wakes arrived by then: those a job enqueued after it reads after.
        (long Id, DateTime At, long Arrived)? waited = null;
        while (true)
        {
            InsertResult met;
            DateTime at;
            long asked;
            await using (var connection = await jobs.OpenConnectionAsync(ct))
            {
                await using var transaction = await connection.BeginTransactionAsync(ct);
                // Every listener's resolver of the drain takes its turn, so of two that waited for the same run, the second
                // sees the first's job: in a statement of its own, since a statement's snapshot is taken before it waits, and
                // what's read after it is timed by its statement, never by the transaction's start before the wait.
                await using (var turn = new NpgsqlCommand("select pg_advisory_xact_lock(hashtextextended($1, 0))", connection, transaction))
                {
                    turn.Parameters.AddWithValue($"{DrainWake.Channel}:{DrainWake.Payload(drain)}");
                    await turn.ExecuteNonQueryAsync(ct);
                }
                asked = arrived();
                await using (var state = new NpgsqlCommand($"""
                    select statement_timestamp(),
                      coalesce((select paused_at is not null from {oxbow.Schema}.{oxbow.TablePrefix}periodic_job where name = $1 for share), false),
                      (select s.state::text from {job} s where $2::bigint is not null and s.id > $2 and s.created_at > $3
                        and s.unique_key = (select unique_key from {job} where id = $2) and s.state::text not in ('cancelled', 'discarded')
                        order by s.id desc limit 1)
                    """, connection, transaction))
                {
                    state.Parameters.AddWithValue(DrainWake.PeriodicName(drain.Name));
                    state.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Bigint, Value = (object?)waited?.Id ?? DBNull.Value });
                    state.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.TimestampTz, Value = (object?)waited?.At ?? DBNull.Value });
                    await using var reader = await state.ExecuteReaderAsync(ct);
                    await reader.ReadAsync(ct);
                    at = reader.GetFieldValue<DateTime>(0);
                    if (reader.GetBoolean(1))
                    {
                        return asked;
                    }
                    // A job enqueued after the one waited for covers what arrived by then, unless it never ran; one that hasn't started yet, all of it.
                    if (!reader.IsDBNull(2))
                    {
                        Telemetry.WakeCoalesced(drain.Name, log);
                        return reader.GetString(2) is "available" or "pending" or "scheduled" or "retryable" ? asked : waited!.Value.Arrived;
                    }
                }
                met = await client.InsertAsync(connection, transaction, new DrainEvents(drain.Name), DrainWake.Schedule(drain.Options, woken: true), ct);
                // Meeting the job locks its row until this commits, and a fetch meanwhile skips it, its own wake spent: Oxbow's
                // queue wake again, on its channel, delivered as the lock goes.
                if (met.UniqueSkippedAsDuplicate && met.Job.State == JobState.Available)
                {
                    await using var again = new NpgsqlCommand("select pg_notify($1, $2)", connection, transaction);
                    again.Parameters.AddWithValue($"{oxbow.Schema}.{oxbow.TablePrefix}insert");
                    again.Parameters.AddWithValue(JsonSerializer.Serialize(new { queue = met.Job.Queue }));
                    await again.ExecuteNonQueryAsync(ct);
                }
                await transaction.CommitAsync(ct);
            }
            if (!met.UniqueSkippedAsDuplicate)
            {
                return asked;
            }
            if (met.Job.State != JobState.Running)
            {
                Telemetry.WakeCoalesced(drain.Name, log);
                return asked;
            }
            waited = (met.Job.Id, at, asked);
            while ((await client.GetAsync(met.Job.Id, ct))?.State == JobState.Running)
            {
                await Task.Delay(Stopwatch.GetElapsedTime(began) < drain.Options.RunFor ? TimeSpan.FromMilliseconds(100) : TimeSpan.FromSeconds(1), ct);
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await Task.WhenAll(_resolving.Keys).WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The drains' wake connection dropped; reconnecting, and every drain it listens for is woken once")]
    private static partial void LogDropped(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The drain {Drain}'s woken run couldn't be enqueued; it's tried again, and its schedule delivers meanwhile")]
    private static partial void LogEnqueueFailed(ILogger logger, Exception exception, string drain);
}

/// <summary>
/// The jobs role's pool, where a process listens for drains' wakes: Oxbow's LISTEN and the wakes' each hold one of its
/// connections for as long as the Host runs, so a pool of two leaves none to fetch, complete or enqueue with.
/// </summary>
internal sealed class DrainWakeAtStart : ILeveeStartCheck
{
    internal const int Least = 3;

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var listened = DrainWake.Listened(services);
        if (listened.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }
        NpgsqlDataSource jobs;
        try
        {
            jobs = services.GetRequiredKeyedService<NpgsqlDataSource>(LeveeOxbow.JobsDataSource);
        }
        // What it lacks is JobsRoleAtStart's to name.
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }
        return Task.FromResult<IReadOnlyList<string>>(new NpgsqlConnectionStringBuilder(jobs.ConnectionString) is { Pooling: true, MaxPoolSize: < Least } settings
            ? [DrainChecks.WakePool.Format(listened[0].Name, settings.MaxPoolSize, Least, Least + 1)]
            : []);
    }
}
