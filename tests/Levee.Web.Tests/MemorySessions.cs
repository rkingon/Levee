using System.Collections.Concurrent;
using Levee.Web;

namespace Levee.Web.Tests;

/// <summary>A session store in one process, its writes compared and swapped under a lock: a web whose provider isn't Levee.Identity registers its own.</summary>
internal sealed class MemorySessions(TimeProvider time) : IWebSessionStore
{
    private readonly ConcurrentDictionary<string, WebSessionRecord> _records = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    public int Writes { get; private set; }

    public Task<WebSessionRecord?> ReadAsync(string key, CancellationToken ct) =>
        Task.FromResult(_records.TryGetValue(key, out var record) && record.Expires > time.GetUtcNow() ? record : null);

    public Task<bool> WriteAsync(string key, string? expected, WebSessionRecord record, CancellationToken ct)
    {
        lock (_gate)
        {
            var kept = _records.TryGetValue(key, out var current) && current.Expires > time.GetUtcNow() ? current : null;
            if (kept?.Version != expected)
            {
                return Task.FromResult(false);
            }
            _records[key] = record;
            Writes++;
            return Task.FromResult(true);
        }
    }
}
