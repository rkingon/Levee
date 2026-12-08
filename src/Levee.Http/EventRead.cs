using System.Diagnostics.CodeAnalysis;

namespace Levee.Http;

/// <summary>
/// What a streamed answer's read makes of one event: its data read as an item (<see cref="ProviderEvent.Read{T}"/>), the
/// event passed over (<see cref="ProviderEvent.Skip"/>), the answer's last word (<see cref="ProviderEvent.End"/>), or a
/// failure, any <see cref="Error"/> (<see cref="ProviderEvent.BrokeOff"/>, <see cref="ProviderEvent.Unexpected"/>).
/// </summary>
[SuppressMessage("Design", "CA1000", Justification = "Made by conversion from what an event's read answers, as Result<T> is.")]
public readonly struct EventRead<TEvent>
{
    private EventRead(Result<TEvent> read) => Read = read;

    private EventRead(EventWord word) => Word = word;

    internal EventWord Word { get; }

    // Where no word was said, the read's result: default(EventRead<T>) is default(Result<T>), a failure, never an item.
    internal Result<TEvent> Read { get; }

    /// <summary>An item made otherwise than by reading the event's data (its name, what <see cref="Bind{TOut}"/> makes of one).</summary>
    public static EventRead<TEvent> Item(TEvent item) => new(Result<TEvent>.Success(item));

    /// <summary>The item mapped; the event passed over, the last word or a failure, as it was.</summary>
    public EventRead<TOut> Map<TOut>(Func<TEvent, TOut> map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return Word == EventWord.None ? new EventRead<TOut>(Read.Map(map)) : new EventRead<TOut>(Word);
    }

    /// <summary>
    /// What the item says the event is (another item, a failure the vendor sent as data, the event passed over or its last
    /// word); the event passed over, the last word or a failure, as it was.
    /// </summary>
    public EventRead<TOut> Bind<TOut>(Func<TEvent, EventRead<TOut>> next)
    {
        ArgumentNullException.ThrowIfNull(next);
        return Word != EventWord.None ? new EventRead<TOut>(Word) : Read.IsSuccess ? next(Read.Value) : Read.Error;
    }

    [SuppressMessage("Usage", "CA2225", Justification = "A failure is answered as the Error it is: no named alternate to learn.")]
    public static implicit operator EventRead<TEvent>(Error error) => new(Result<TEvent>.Failure(error));

    [SuppressMessage("Usage", "CA2225", Justification = "e.Skip() and e.End() are the named alternates.")]
    public static implicit operator EventRead<TEvent>(EventRead word) => word.Word == EventWord.None ? default : new(word.Word);
}

/// <summary>
/// An event's read that answers no item, said of the event (<see cref="ProviderEvent.Skip"/>,
/// <see cref="ProviderEvent.End"/>): taken as any <see cref="EventRead{TEvent}"/>.
/// </summary>
public readonly struct EventRead
{
    internal EventRead(EventWord word) => Word = word;

    // default(EventRead) says nothing: it's taken as an uninitialized read, a failure.
    internal EventWord Word { get; }
}

internal enum EventWord
{
    None,
    Skip,
    End,
}
