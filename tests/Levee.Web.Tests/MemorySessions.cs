using System.Collections.Concurrent;
using Levee.Web;

namespace Levee.Web.Tests;

/// <summary>A session store in one process, its writes compared and swapped under a lock: a web whose provider isn't Levee.Identity registers its own.</summary>
internal sealed class MemorySessions(TimeProvider time) : IWebSessionStore
{
    private readonly ConcurrentDictionary<string, WebSessionRecord> _records = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    /// <summary>
    /// Whether a read or write asked under a token already canceled is refused, as a store over the network refuses it: a test
    /// whose web's clock jumps ahead inside a provider's answer leaves it off, since its deadlines pass in no time.
    /// </summary>
    public bool ObservesCancellation { get; set; }

    private void Observe(CancellationToken ct)
    {
        if (ObservesCancellation)
        {
            ct.ThrowIfCancellationRequested();
        }
    }

    /// <summary>Run before each read: a test throws here, as a store that can't answer would.</summary>
    public Action? BeforeRead { get; set; }

    /// <summary>Awaited before a read of the key it's given: a test holds a request here, before it reads that record.</summary>
    public Func<string, Task>? OnRead { get; set; }

    public Task<IReadOnlyList<string>> RevokingAsync(CancellationToken ct)
    {
        Observe(ct);
        var now = time.GetUtcNow();
        return Task.FromResult<IReadOnlyList<string>>([.. _records.Where(r => r.Value.Revoking && r.Value.Expires > now).Select(r => r.Key)]);
    }

    /// <summary>Whether a read answers each record's state as bytes nothing opens, as a replica whose key ring isn't refreshed yet reads it.</summary>
    public bool Garbled { get; set; }

    /// <summary>As <see cref="Garbled"/>, for the keys it answers true for alone.</summary>
    public Func<string, bool>? GarbledKey { get; set; }

    /// <summary>The key of every record kept now: a test tells the one a step wrote by those before it.</summary>
    public IReadOnlyCollection<string> Keys => [.. _records.Keys];

    public async Task<WebSessionRecord?> ReadAsync(string key, CancellationToken ct)
    {
        BeforeRead?.Invoke();
        if (OnRead is { } reading)
        {
            await reading(key);
        }
        Observe(ct);
        var read = _records.TryGetValue(key, out var record) && record.Expires > time.GetUtcNow()
            ? Garbled || GarbledKey?.Invoke(key) == true ? record with { State = new byte[] { 1, 2, 3 } } : record
            : null;
        if (AfterRead is { } after)
        {
            await after(key);
        }
        return read;
    }

    /// <summary>Awaited once a read has taken what it answers: a test holds a request here, with the record as it was.</summary>
    public Func<string, Task>? AfterRead { get; set; }

    /// <summary>Awaited before each write is compared: a test holds a write here, as a slow store would.</summary>
    public Func<Task>? BeforeWrite { get; set; }

    /// <summary>Run after a write the store kept, before it answers: a test throws here, as a store whose answer was lost would.</summary>
    public Action? AfterWrite { get; set; }

    public async Task<bool> WriteAsync(string key, string? expected, WebSessionRecord record, CancellationToken ct)
    {
        if (BeforeWrite is { } before)
        {
            await before();
        }
        // A write asked under a token already canceled is never sent; one canceled after it's kept (AfterWrite) has landed.
        Observe(ct);
        var kept = Write(key, expected, record);
        if (kept)
        {
            AfterWrite?.Invoke();
        }
        return kept;
    }

    /// <summary>Every record kept now, unexpired: what a test reads the store's state from.</summary>
    public IReadOnlyList<WebSessionRecord> Kept() => [.. _records.Values.Where(r => r.Expires > time.GetUtcNow())];

    private bool Write(string key, string? expected, WebSessionRecord record)
    {
        lock (_gate)
        {
            var kept = _records.TryGetValue(key, out var current) && current.Expires > time.GetUtcNow() ? current : null;
            if (kept?.Version != expected)
            {
                return false;
            }
            _records[key] = record;
            return true;
        }
    }
}
