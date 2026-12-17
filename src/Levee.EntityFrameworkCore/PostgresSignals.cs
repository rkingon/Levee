using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Levee.EntityFrameworkCore;

/// <summary>Signals over Postgres NOTIFY: sent with the operation's transaction, so Postgres delivers them only when it commits.</summary>
internal sealed partial class PostgresSignals<TContext>(TContext db, SignalHub<TContext> hub, CurrentOperation current, CurrentSubscription subscription)
    : IChangeSignals
    where TContext : DbContext
{
    internal const string Channel = "levee_signals";

    public Task RaiseAsync(string kind, string? key, CancellationToken ct) => SendAsync(kind, key, scope: null, ct);

    public Task RaiseAsync(string kind, string? key, string scope, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        return SendAsync(kind, key, scope, ct);
    }

    private async Task SendAsync(string kind, string? key, string? scope, CancellationToken ct)
    {
        Check(kind, key);
        var context = current.Context
            ?? throw new InvalidOperationException(SignalChecks.OutsideOperation.Format(kind));
        // A write's admissions decide in a read-only unit of their own, which holds the write's context.
        if (!context.DeclaresWrite || context.Scope.ReadOnly)
        {
            throw new InvalidOperationException(SignalChecks.FromRead.Format(kind, context.Descriptor.Name));
        }
        if (context.Scope.Parent is not null)
        {
            throw new InvalidOperationException(MembershipChecks.AtParentWrite.Format(context.Descriptor.Name, $"raises the signal {kind}",
                "raise it from the write that changes what it names, in its partition"));
        }
        if (scope is not null && !context.Scope.Platform)
        {
            throw new InvalidOperationException(SignalChecks.IntoAnotherScope.Format(context.Descriptor.Name, kind));
        }
        // A signal with no scope is an unscoped operation's, heard by unscoped watchers (anyone's). A platform operation
        // changes some scope's rows, so it says whose, or its change would reach everyone but that scope.
        if (scope is null && context.Scope.Platform)
        {
            throw new InvalidOperationException(SignalChecks.PlatformWithoutScope.Format(context.Descriptor.Name, kind));
        }
        // Every watcher in the scope hears it, a sibling holder's too: a held call's key could name a row only its holder sees,
        // so it says only that something of the kind changed.
        if (context.Scope.Holder is not null || context.Scope.EveryHolder)
        {
            key = null;
        }
        // The scope is the transaction's own setting, so a signal can't claim a scope its operation wasn't authorized in.
        // Typed: a null key or scope is a parameter Postgres can't infer a type for inside json_build_object's variadic any.
        await db.Database.ExecuteSqlAsync(
            $"select pg_notify({Channel}, json_build_object('kind', {kind}::text, 'key', {key}::text, 'scope', coalesce({scope}::text, nullif(current_setting('levee.scope', true), '')))::text)",
            ct).ConfigureAwait(false);
    }

    public async Task<IAsyncEnumerable<ChangeSignal>> WatchAsync(string kind, CancellationToken ct)
    {
        Check(kind, key: null);
        // The scope is the one the dispatcher authorized the subscription in, never one the caller hands over.
        var context = subscription.Context
            ?? throw new InvalidOperationException(SignalChecks.WatchOutsideSubscription.Format(kind));
        return subscription.Followed(await hub.WatchAsync(kind, context.Scope, ct).ConfigureAwait(false));
    }

    private static void Check(string kind, string? key)
    {
        if (!Kind().IsMatch(kind))
        {
            throw new ArgumentException(SignalChecks.Kind.Format(kind), nameof(kind));
        }
        // NOTIFY's payload is under 8000 bytes; a key names a row, it doesn't carry one.
        if (key?.Length > 200)
        {
            throw new ArgumentException(SignalChecks.KeyTooLong.Format(), nameof(key));
        }
    }

    [GeneratedRegex("^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)*$")]
    private static partial Regex Kind();
}

/// <summary>
/// One LISTEN connection per process, opened with the first watcher and reopened after a drop, fanning each signal out to
/// the watchers of its kind in its scope. A watcher that falls behind loses its oldest signals, not the newest, and is told
/// to read again (a signal with no key) before the next one it reads, so what the lost ones named isn't missed.
/// </summary>
internal sealed partial class SignalHub<TContext>(IServiceScopeFactory scopes, ILogger<SignalHub<TContext>> log) : IAsyncDisposable
    where TContext : DbContext
{
    private readonly ConcurrentDictionary<Channel<ChangeSignal>, (string Kind, WorkScope Scope)> _watchers = new();
    private readonly CancellationTokenSource _stopping = new();
    private readonly Lock _gate = new();
    private Task? _listening;

    /// <summary>Registered at the call, returned once Levee listens: a caller that watches, then reads, misses nothing between.</summary>
    public async Task<IAsyncEnumerable<ChangeSignal>> WatchAsync(string kind, WorkScope scope, CancellationToken ct)
    {
        var lost = new Lost();
        var channel = System.Threading.Channels.Channel.CreateBounded<ChangeSignal>(new BoundedChannelOptions(Capacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        }, _ => Volatile.Write(ref lost.Any, true));
        _watchers[channel] = (kind, scope);
        // A watch never read is still let go when its caller stops.
        var stopped = ct.Register(() => _watchers.TryRemove(channel, out _));
        try
        {
            await Start().WaitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            _watchers.TryRemove(channel, out _);
            await stopped.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        return ReadAsync(channel, lost, kind, scope, stopped, ct);
    }

    internal const int Capacity = 1024;

    /// <summary>Whether a watch has lost a signal since it last read one.</summary>
    private sealed class Lost
    {
        public bool Any;
    }

    private async IAsyncEnumerable<ChangeSignal> ReadAsync(Channel<ChangeSignal> channel, Lost lost, string kind, WorkScope scope,
        CancellationTokenRegistration stopped, [EnumeratorCancellation] CancellationToken ct)
    {
        try
        {
            await foreach (var signal in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                // What was lost was older than what's read now, so a read from here covers it.
                if (Interlocked.Exchange(ref lost.Any, false))
                {
                    yield return new ChangeSignal(kind, null, scope.Key);
                }
                yield return signal;
            }
        }
        finally
        {
            _watchers.TryRemove(channel, out _);
            await stopped.DisposeAsync().ConfigureAwait(false);
        }
    }

    // Resolved while LISTEN is in effect, and replaced the moment the connection drops: a watch that starts then waits for
    // the next one, rather than reading before anything listens.
    private TaskCompletionSource? _ready;

    /// <summary>Starts listening with the first watch; resolves once LISTEN is in effect.</summary>
    private Task Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_stopping.IsCancellationRequested, this);
            if (_ready is null)
            {
                _ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                // The listener outlives whichever call first asked for it (a subscription's handler, say): it runs as no call's,
                // carrying none of that call's context (its span, its operation).
                using (ExecutionContext.SuppressFlow())
                {
                    _listening = Task.Run(() => ListenAsync(_stopping.Token));
                }
            }
            return _ready.Task;
        }
    }

    private async Task ListenAsync(CancellationToken ct)
    {
        var dropped = false;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // The listener's own data source where the app hands one, else the app's own context's connection, opened by
                // hand: LISTEN runs no command through EF, so the guard isn't asked.
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<TContext>();
                NpgsqlDataSource? listener;
                // Its own connection, held as long as it listens: judged and counted against the login's ceiling as an
                // operation's is, before it opens. A refusal is the app's to fix, never a drop to retry, so every watch is
                // answered it: the listener's missing settings too.
                try
                {
                    listener = scope.ServiceProvider.GetKeyedService<NpgsqlDataSource>(SignalListener.DataSource);
                    if (SignalListener.Pooled<TContext>(listener, db, scope.ServiceProvider) is { } pooled)
                    {
                        throw new InvalidOperationException(pooled);
                    }
                    if (listener is null)
                    {
                        scope.ServiceProvider.GetService<TlsChecked>()?.Verify(db, $"{typeof(TContext).Name}, listening for signals");
                        scope.ServiceProvider.GetService<CeilingChecked>()?.Verify(DatabaseTls.Of(db).Source, $"{typeof(TContext).Name}'s, listening for signals");
                    }
                    else
                    {
                        scope.ServiceProvider.GetService<TlsChecked>()?.Verify(new HeldDatabase(listener, listener.ConnectionString), $"{typeof(TContext).Name}'s signal listener");
                        scope.ServiceProvider.GetService<CeilingChecked>()?.Verify(listener, $"{typeof(TContext).Name}'s signal listener");
                    }
                }
                catch (Exception e) when (e is InvalidOperationException or ArgumentException)
                {
                    lock (_gate)
                    {
                        _ready!.TrySetException(e);
                    }
                    // Those already watching, from before a drop, are answered it too, never left waiting on a listener that's gone.
                    foreach (var watching in _watchers.Keys)
                    {
                        watching.Writer.TryComplete(e);
                    }
                    return;
                }
                await using var own = listener is null ? null : await listener.OpenConnectionAsync(ct).ConfigureAwait(false);
                var connection = own ?? (NpgsqlConnection)db.Database.GetDbConnection();
                if (own is null)
                {
                    await connection.OpenAsync(ct).ConfigureAwait(false);
                }
                connection.Notification += (_, e) => Deliver(e.Payload);
                await using (var listen = new NpgsqlCommand($"listen {PostgresSignals<TContext>.Channel}", connection))
                {
                    await listen.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
                // Back after a drop: whatever committed while nothing listened is unknown, so every watch reads again.
                if (dropped)
                {
                    Refresh();
                }
                lock (_gate)
                {
                    _ready!.TrySetResult();
                }
                // Npgsql's unbounded wait can miss a cancellation that lands as it begins (a Host stopped on what was just
                // delivered, or on the refresh above) and then waits for a notification forever, or, with a keepalive, until
                // the next one; a bounded one looks at the token again. Npgsql keeps a connection alive only within one wait,
                // which a bounded wait never lasts long enough for, so the listener keeps it alive itself, at its interval: a
                // notification that arrives during it is read by the same connection, and delivered as any is.
                var keepAlive = KeepAliveOf(connection.ConnectionString);
                var kept = Stopwatch.GetTimestamp();
                while (!ct.IsCancellationRequested)
                {
                    await Wait(connection, Recheck, ct).ConfigureAwait(false);
                    if (keepAlive is { } every && Stopwatch.GetElapsedTime(kept) >= every)
                    {
                        await using (var probe = new NpgsqlCommand(KeepAliveStatement, connection))
                        {
                            await probe.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                        }
                        Interlocked.Increment(ref _keptAlive);
                        kept = Stopwatch.GetTimestamp();
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e) when (e is NpgsqlException or InvalidOperationException or System.IO.IOException)
            {
                lock (_gate)
                {
                    if (_ready!.Task.IsCompleted)
                    {
                        _ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    }
                }
                dropped = true;
                LogDropped(log, e);
                await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
            }
        }
    }

    internal static readonly TimeSpan Recheck = TimeSpan.FromSeconds(1);

    /// <summary>How often the listener keeps its connection alive: the connection string's <c>Keepalive</c>, or never.</summary>
    internal static TimeSpan? KeepAliveOf(string? connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString).KeepAlive is > 0 and var seconds ? TimeSpan.FromSeconds(seconds) : null;

    /// <summary>One wait for a notification, at most as long as it's given; a test's stands in for Npgsql's.</summary>
    internal Func<NpgsqlConnection, TimeSpan, CancellationToken, Task<bool>> Wait { get; set; } = (connection, timeout, ct) => connection.WaitAsync(timeout, ct);

    /// <summary>What the listener sends to keep its connection alive; a test's may take its time.</summary>
    internal string KeepAliveStatement { get; set; } = "select 1";

    private int _keptAlive;

    internal int KeptAlive => Volatile.Read(ref _keptAlive);

    private void Refresh()
    {
        foreach (var (channel, (kind, scope)) in _watchers)
        {
            channel.Writer.TryWrite(new ChangeSignal(kind, null, scope.Key));
        }
    }

    private void Deliver(string payload)
    {
        ChangeSignal? signal;
        try
        {
            signal = JsonSerializer.Deserialize<ChangeSignal>(payload, Wire);
        }
        catch (JsonException e)
        {
            LogUnreadable(log, e, payload);
            return;
        }
        if (signal is null)
        {
            return;
        }
        foreach (var (channel, (kind, scope)) in _watchers)
        {
            if (kind == signal.Kind && (scope.Platform || scope.Key == signal.Scope))
            {
                channel.Writer.TryWrite(signal);
            }
        }
    }

    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync().ConfigureAwait(false);
        // Nothing will listen again: a watch still waiting for LISTEN, or reading, ends with the host rather than waiting on it.
        lock (_gate)
        {
            _ready?.TrySetException(new ObjectDisposedException(GetType().Name));
        }
        foreach (var channel in _watchers.Keys)
        {
            channel.Writer.TryComplete();
        }
        if (_listening is { } listening)
        {
            await listening.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        _stopping.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Levee's signal connection dropped; reconnecting")]
    private static partial void LogDropped(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A signal's payload isn't Levee's: {Payload}")]
    private static partial void LogUnreadable(ILogger logger, Exception exception, string payload);
}
