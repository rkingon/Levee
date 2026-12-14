namespace Levee.Cli;

/// <summary>The last <see cref="Capacity"/> records the collector was sent, the oldest dropped as a new one comes.</summary>
internal sealed class DevRing<T>(int capacity)
    where T : class
{
    private readonly LinkedList<T> _records = new();

    public int Capacity { get; } = capacity > 0 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity));

    public void Add(T record)
    {
        lock (_records)
        {
            _records.AddFirst(record);
            if (_records.Count > Capacity)
            {
                _records.RemoveLast();
            }
        }
    }

    /// <summary>Kept unless one <paramref name="kept"/> matches is already: one record, however often it's sent.</summary>
    public void AddNew(T record, Func<T, bool> kept)
    {
        lock (_records)
        {
            if (_records.Any(kept))
            {
                return;
            }
            _records.AddFirst(record);
            if (_records.Count > Capacity)
            {
                _records.RemoveLast();
            }
        }
    }

    /// <summary>Newest first, those <paramref name="where"/> keeps, at most <paramref name="last"/>.</summary>
    public IReadOnlyList<T> Newest(int last, Func<T, bool>? where = null)
    {
        lock (_records)
        {
            return [.. _records.Where(where ?? (_ => true)).Take(last)];
        }
    }

    public T? Find(Func<T, bool> match)
    {
        lock (_records)
        {
            return _records.FirstOrDefault(match);
        }
    }
}
