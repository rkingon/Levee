using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace Levee.Http;

/// <summary>
/// One server-sent event of a vendor's streamed answer, handed to its action's read: its name and its data, read only into one
/// of the vendor's records, never as text, so the record is what the vendor is held to.
/// </summary>
public sealed class ProviderEvent
{
    private readonly ProviderCall _call;
    private readonly byte[] _data;

    internal ProviderEvent(ProviderCall call, string name, byte[] data)
    {
        _call = call;
        Name = name;
        _data = data;
    }

    /// <summary>The event's <c>event</c> field, or <c>message</c> where it names none, as the spec reads it.</summary>
    public string Name { get; }

    /// <summary>
    /// Its data as <typeparamref name="T"/>, one of the vendor's records, read as strictly as a whole answer's body is: data
    /// that isn't one is <see cref="LeveeErrors.ProviderUnexpectedResponse"/>.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031", Justification = "Whatever reading a vendor's data throws is its answer refused, never text to repeat.")]
    public EventRead<T> Read<T>()
        where T : notnull
    {
        VendorRecords.Hold(typeof(T));
        T? value;
        try
        {
            value = JsonSerializer.Deserialize<T>(_data, _call.Provider.Wire);
        }
        // As a whole answer's: what reading it threw may quote it, so only the record and the failure's type are told.
        catch (Exception e)
        {
            _call.Unread(typeof(T), e);
            return Unexpected($"a {Name} event that isn't {typeof(T).Name}");
        }
        return value is null ? Unexpected($"a {Name} event that's null, not {typeof(T).Name}") : EventRead<T>.Item(value);
    }

    /// <summary>Its data as a Levee subscription's item.</summary>
    internal EventRead<T> Item<T>(ContractNulls nulls)
    {
        var read = PlatformWire.Read<T>(_call, _data, nulls, why => Unexpected($"an item, and {why}"));
        return read.IsSuccess ? EventRead<T>.Item(read.Value) : read.Error;
    }

    /// <summary>
    /// Its data as the failure a Levee subscription ended with, which names its own status: one Levee answers itself on a call
    /// (the platform's fault, its rate limit) is answered so here, as worth another try as it is there.
    /// </summary>
    internal Error Problem()
    {
        if (PlatformWire.Problem(_data) is not { } problem)
        {
            return Unexpected("an error that isn't a problem");
        }
        var said = PlatformWire.Said(_call, problem, problem.Status, null, Unexpected);
        return said.SaidBy is null ? said : _call.Refused(problem.Status, null) ?? said;
    }

    /// <summary>Whether its data is exactly <paramref name="sentinel"/> (a vendor's <c>[DONE]</c>): compared, never read as text.</summary>
    public bool DataIs(string sentinel)
    {
        ArgumentNullException.ThrowIfNull(sentinel);
        return _data.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(sentinel));
    }

    /// <summary>The event is passed over (a vendor's ping, metadata the action doesn't map): the stream reads on.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822", Justification = "Said of the event the read is handed: e.Skip().")]
    public EventRead Skip() => new(EventWord.Skip);

    /// <summary>The event is the answer's last word (a vendor's <c>[DONE]</c>): the stream ends there, whatever follows it.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822", Justification = "Said of the event the read is handed: e.End().")]
    public EventRead End() => new(EventWord.End);

    /// <summary>An event the action doesn't read: <see cref="LeveeErrors.ProviderUnexpectedResponse"/>, ending the stream.</summary>
    public Error Unexpected(string? why = null) => _call.UnexpectedEvent(why ?? $"a {Name} event it doesn't read");

    /// <summary>
    /// The vendor broke its answer off, saying so in an event (an <c>error</c> event of an overloaded model):
    /// <see cref="LeveeErrors.ProviderUnavailable"/>, transient, ending the stream as a connection that broke off does.
    /// </summary>
    public Error BrokeOff(string? why = null) => _call.BrokeOff(why);
}

/// <summary>
/// A vendor's answer read as it arrives: its server-sent events, each read by its action as it comes, enumerated once. Its
/// first bytes were read within the call's attempt, so a failure before them was retried; after them nothing is sent again,
/// and a failure is thrown from the enumeration as <see cref="OperationFailedException"/> with Levee's code: the vendor broke
/// off or went quiet past <see cref="ProviderOptions.StreamIdleTimeout"/> (<see cref="LeveeErrors.ProviderUnavailable"/>),
/// the answer ran past <see cref="ProviderOptions.MaxStreamBytes"/> or sent an event its read refused (its read's error). The
/// reader's cancellation is thrown. Its call ends once: at its last event, on a failure, or as it's let go of (an enumeration
/// stopped early, the stream disposed, or nothing read for its idle timeout).
/// </summary>
[Brief("A vendor's answer read as it arrives (a model's tokens)",
    Shape = "The action sends StreamAsync<TEvent>(request, ct), or reads events by name with reply.Events(e => ...); the port answers Task<Result<IAsyncEnumerable<T>>>.",
    Index = "`StreamAsync<TEvent>(request, ct)`",
    Doc = "docs/providers.md#A streamed answer")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711", Justification = "A stream is what it is: a vendor's answer as it arrives, not a System.IO.Stream.")]
public sealed class ProviderStream<TEvent> : IAsyncEnumerable<TEvent>, IAsyncDisposable, IHoldsAnswer, IMapsRefusals
{
    // Flags of _state: a read is in flight, and the stream was stopped; either may be set while the other is.
    private const int Reading = 1;
    private const int Stopped = 2;

    private readonly ProviderCall _call;
    private readonly OpenAnswer _answer;
    private readonly Func<ProviderEvent, EventRead<TEvent>> _read;
    private readonly bool _endsWithEvent;
    private readonly TimeSpan _idleAfter;
    private readonly CancellationTokenSource _stop = new();
    private Func<Error, Error>? _refusals;
    private ITimer? _watch;
    private Action<AnswerEnd>? _ending;
    private AnswerEnd? _content;
    private Error? _reason;
    private long _last;
    private long _events;
    private int _state;
    private int _enumerated;
    private int _told;
    private int _disposed;

    internal ProviderStream(ProviderCall call, OpenAnswer answer, Func<ProviderEvent, EventRead<TEvent>> read, bool endsWithEvent)
    {
        _call = call;
        _answer = answer;
        _read = read;
        _endsWithEvent = endsWithEvent;
        _idleAfter = call.Provider.Options.StreamIdleTimeout;
        answer.Holder = this;
    }

    /// <summary>When bytes last reached the reader, on the call's clock: what a test waits for before it moves that clock past the idle timeout.</summary>
    internal long Heard => Volatile.Read(ref _last);

    // Mapped twice, the second has what the first answered, as a failure before the stream opened would.
    void IMapsRefusals.Map(Func<Error, Error> refusals) => _refusals = _refusals is { } first ? e => refusals(first(e)) : refusals;

    public IAsyncEnumerator<TEvent> GetAsyncEnumerator(CancellationToken cancellationToken = default) =>
        Interlocked.Exchange(ref _enumerated, 1) == 0
            ? Events(cancellationToken).GetAsyncEnumerator(cancellationToken)
            : throw new InvalidOperationException($"{_call.Provider.Name} {_call.Action.Name}'s stream is read once, as it arrives.");

    /// <summary>Lets go of the answer: its call ends as its content ended, or let go of, if nothing ended it before.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        if (_watch is { } watch)
        {
            await watch.DisposeAsync();
        }
        Tell(Volatile.Read(ref _content) ?? new AnswerEnd());
        Halt();
    }

    /// <summary>
    /// The call's end, handed over as the send hands the answer on: what the content tells of its own end (its last byte, a
    /// read's failure, its disposal) is only kept, since a stream whose last byte arrived may still refuse its last event.
    /// </summary>
    Action<AnswerEnd> IHoldsAnswer.HandedOn(Action<AnswerEnd> ending)
    {
        _ending = ending;
        _call.Streamed = () => (Interlocked.Read(ref _events), _answer.Read);
        Volatile.Write(ref _last, _call.Clock.GetTimestamp());
        // From the hand-off, so an answer nobody reads is let go of too.
        _watch = _call.Clock.CreateTimer(_ => Expire(), null, _idleAfter, Timeout.InfiniteTimeSpan);
        return end => Interlocked.CompareExchange(ref _content, end, null);
    }

    private async IAsyncEnumerable<TEvent> Events([EnumeratorCancellation] CancellationToken ct)
    {
        var sending = _call.Sending;
        using var reading = CancellationTokenSource.CreateLinkedTokenSource(ct, sending, _stop.Token);
        try
        {
            // Let go of before its first read: what ended it is what its reader is told.
            if (Volatile.Read(ref _reason) is { } stopped)
            {
                throw new OperationFailedException(stopped);
            }
            await using var events = EventFraming.ReadAsync(new Watched(this, _answer.Body, reading.Token), reading.Token).GetAsyncEnumerator(reading.Token);
            while (true)
            {
                try
                {
                    if (!await events.MoveNextAsync())
                    {
                        break;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested || sending.IsCancellationRequested)
                {
                    Tell(new AnswerEnd(Cancelled: true));
                    throw;
                }
                catch (Exception) when (Volatile.Read(ref _reason) is { } reason)
                {
                    throw new OperationFailedException(reason);
                }
                catch (Exception e) when (_call.Failure(e) is { } failure)
                {
                    Tell(new AnswerEnd(e));
                    throw new OperationFailedException(failure);
                }
                catch (Exception e)
                {
                    Tell(new AnswerEnd(e));
                    throw;
                }
                // An event already framed from bytes read earlier is handed on only while the stream still reads.
                if (reading.IsCancellationRequested)
                {
                    if (ct.IsCancellationRequested || sending.IsCancellationRequested)
                    {
                        Tell(new AnswerEnd(Cancelled: true));
                        throw new OperationCanceledException(reading.Token);
                    }
                    throw new OperationFailedException(Volatile.Read(ref _reason) ?? _call.Failure(new OperationCanceledException(reading.Token))!);
                }
                Interlocked.Increment(ref _events);
                EventRead<TEvent> read;
                try
                {
                    read = _read(new ProviderEvent(_call, events.Current.Name, events.Current.Data));
                }
                catch (Exception e)
                {
                    // The read's bug: its call ends faulted, and the bug goes on.
                    Tell(new AnswerEnd(e));
                    throw;
                }
                switch (read.Word)
                {
                    case EventWord.Skip:
                        continue;
                    case EventWord.End:
                        Tell(new AnswerEnd());
                        yield break;
                    case EventWord.None when read.Read.IsSuccess:
                        yield return read.Read.Value;
                        continue;
                    case EventWord.None:
                        Tell(new AnswerEnd(new StreamRefusedException(read.Read.Error)));
                        throw new OperationFailedException(_refusals?.Invoke(read.Read.Error) ?? read.Read.Error);
                    default:
                        throw new System.Diagnostics.UnreachableException();
                }
            }
            if (_endsWithEvent)
            {
                var cut = _call.CutOff();
                Tell(new AnswerEnd(new StreamRefusedException(cut)));
                throw new OperationFailedException(cut);
            }
            Tell(new AnswerEnd());
        }
        finally
        {
            await DisposeAsync();
        }
    }

    /// <summary>The call's end, told once, whichever comes first.</summary>
    private void Tell(AnswerEnd end)
    {
        if (Volatile.Read(ref _ending) is { } ending && Interlocked.Exchange(ref _told, 1) == 0)
        {
            ending(end);
        }
    }

    /// <summary>
    /// The idle timeout's check: where bytes reached the reader since it was set, set again for what's left of it, so a check
    /// that was already queued as one arrived never ends a live stream.
    /// </summary>
    private void Expire()
    {
        var quiet = _call.Clock.GetElapsedTime(Volatile.Read(ref _last));
        if (quiet < _idleAfter)
        {
            try
            {
                _watch?.Change(_idleAfter - quiet, Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException)
            {
                // Let go of as it was set again.
            }
            return;
        }
        var reason = _call.WentIdle(_idleAfter);
        if (Interlocked.CompareExchange(ref _reason, reason, null) is not null)
        {
            return;
        }
        Tell(new AnswerEnd(new StreamRefusedException(reason)));
        Halt();
    }

    /// <summary>A read in flight woken, which lets go of the answer as it returns; the answer let go of now where none is.</summary>
    private void Halt()
    {
        var was = Interlocked.Or(ref _state, Stopped);
        try
        {
            _stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Nothing left to wake.
        }
        if ((was & Reading) == 0)
        {
            _answer.Dispose();
        }
    }

    /// <summary>The answer's body as its parser reads it, under the reader's and the call's cancellation; each read that brings bytes holds off its idle timeout.</summary>
    private sealed class Watched(ProviderStream<TEvent> stream, Stream body, CancellationToken reading) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            // Before the bytes its attempt read are handed back, which needn't wait on anything.
            reading.ThrowIfCancellationRequested();
            if (Interlocked.CompareExchange(ref stream._state, Reading, 0) != 0)
            {
                throw new OperationCanceledException(reading);
            }
            int read;
            try
            {
                read = await body.ReadAsync(buffer, reading);
            }
            finally
            {
                // Stopped while it read: the answer is let go of here, with no read left on it.
                if ((Interlocked.And(ref stream._state, ~Reading) & Stopped) != 0)
                {
                    stream._answer.Dispose();
                }
            }
            if ((Volatile.Read(ref stream._state) & Stopped) != 0)
            {
                throw new OperationCanceledException(reading);
            }
            if (read > 0)
            {
                Volatile.Write(ref stream._last, stream._call.Clock.GetTimestamp());
            }
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>A stream its action's read refused (an event it doesn't read, the vendor breaking off, nothing read for its idle timeout), ending its call with that error.</summary>
internal sealed class StreamRefusedException(Error error) : Exception($"{error.Code}: {error.Message}")
{
    public Error Error { get; } = error;
}

/// <summary>
/// Server-sent events framed from a body as the WHATWG spec reads them: lines ended by CR, LF or CRLF however the reads
/// split them, a leading BOM dropped, comments and fields it doesn't name skipped, <c>data</c> lines joined by LF, and an
/// event dispatched at a blank line only where it has data, its name reset at every blank line. An event the body ends in
/// the middle of is dropped. <c>retry</c> and <c>id</c> are read past: nothing of Levee's reconnects a stream.
/// </summary>
internal sealed class EventFraming
{
    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

    private readonly ArrayBufferWriter<byte> _line = new();
    private readonly ArrayBufferWriter<byte> _data = new();
    private readonly Queue<(string Name, byte[] Data)> _framed = new();
    private bool _hasData;
    private string? _name;
    private bool _afterCr;
    private bool _started;

    public static async IAsyncEnumerable<(string Name, byte[] Data)> ReadAsync(Stream body, [EnumeratorCancellation] CancellationToken ct)
    {
        var framing = new EventFraming();
        var chunk = new byte[16 * 1024];
        while (await body.ReadAsync(chunk, ct) is var read and > 0)
        {
            framing.Feed(chunk.AsSpan(0, read));
            while (framing._framed.TryDequeue(out var framed))
            {
                yield return framed;
            }
        }
    }

    private void Feed(ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes)
        {
            if (_afterCr)
            {
                _afterCr = false;
                if (b == (byte)'\n')
                {
                    continue;
                }
            }
            if (b is (byte)'\r' or (byte)'\n')
            {
                _afterCr = b == (byte)'\r';
                Line(_line.WrittenSpan);
                _line.ResetWrittenCount();
                continue;
            }
            _line.Write([b]);
        }
    }

    private void Line(ReadOnlySpan<byte> line)
    {
        if (!_started)
        {
            _started = true;
            if (line.StartsWith(Bom))
            {
                line = line[Bom.Length..];
            }
        }
        if (line.IsEmpty)
        {
            if (_hasData)
            {
                // Each data line was joined by the LF after it: the last one's isn't the event's.
                _framed.Enqueue((string.IsNullOrEmpty(_name) ? "message" : _name, _data.WrittenSpan[..^1].ToArray()));
            }
            _data.ResetWrittenCount();
            _hasData = false;
            _name = null;
            return;
        }
        if (line[0] == (byte)':')
        {
            return;
        }
        var colon = line.IndexOf((byte)':');
        var field = colon < 0 ? line : line[..colon];
        var value = colon < 0 ? [] : line[(colon + 1)..];
        if (!value.IsEmpty && value[0] == (byte)' ')
        {
            value = value[1..];
        }
        if (field.SequenceEqual("data"u8))
        {
            _data.Write(value);
            _data.Write("\n"u8);
            _hasData = true;
        }
        else if (field.SequenceEqual("event"u8))
        {
            _name = Encoding.UTF8.GetString(value);
        }
    }
}
