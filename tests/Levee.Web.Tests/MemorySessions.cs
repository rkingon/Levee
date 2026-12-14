using System.Collections.Concurrent;
using Levee.Web;

namespace Levee.Web.Tests;

/// <summary>A session store in one process, its writes compared and swapped under a lock: a web whose provider isn't Levee.Identity registers its own.</summary>
internal sealed class MemorySessions(TimeProvider time) : IWebSessionStore
{
    private readonly ConcurrentDictionary<string, WebSessionRecord> _records = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    /// <summary>Run before each read: a test throws here, as a store that can't answer would.</summary>
    public Action? BeforeRead { get; set; }

    /// <summary>Awaited before a read of the key it's given: a test holds a request here, before it reads that record.</summary>
    public Func<string, Task>? OnRead { get; set; }

    public async Task<WebSessionRecord?> ReadAsync(string key, CancellationToken ct)
    {
        BeforeRead?.Invoke();
        if (OnRead is { } reading)
        {
            await reading(key);
        }
        return _records.TryGetValue(key, out var record) && record.Expires > time.GetUtcNow() ? record : null;
    }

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
        var kept = Write(key, expected, record);
        if (kept)
        {
            AfterWrite?.Invoke();
        }
        return kept;
    }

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
