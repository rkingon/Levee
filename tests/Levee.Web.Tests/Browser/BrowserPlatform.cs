using System.Globalization;
using System.IO.Pipelines;
using System.Net;
using System.Text;
using System.Text.Json;
using WebSample.Contracts;

namespace Levee.Web.Tests.Browser;

/// <summary>
/// The sample's platform for a page a browser holds open: its notes kept as the web changes them, its list answered as
/// slowly as a test says, and each stream it opens held open, written to as a test changes the notes elsewhere.
/// </summary>
internal sealed class BrowserPlatform : HttpMessageHandler
{
    private readonly Lock _gate = new();
    private readonly List<NoteView> _notes = [new(Guid.Parse("5f0c3f4e-58b4-4e2c-9e8a-2f6f9c1b8a10"), "Ship it", DateTimeOffset.Parse("2026-11-29T09:00:00Z", CultureInfo.InvariantCulture))];
    private readonly List<Pipe> _streams = [];

    private readonly TaskCompletionSource _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _watching = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource? _held;
    private int _listed;

    public Guid First => _notes[0].Id;

    /// <summary>Done once a page's stream is open, so what changes after reaches it.</summary>
    public Task Opened => _opened.Task.WaitAsync(TimeSpan.FromSeconds(10));

    /// <summary>Done once a page's stream has asked to open, held or not.</summary>
    public Task Watching => _watching.Task.WaitAsync(TimeSpan.FromSeconds(10));

    /// <summary>How many times the list was read: the page's, and each stream's as it follows.</summary>
    public int Listed => Volatile.Read(ref _listed);

    /// <summary>Whom each read of the list was for, as the web forwarded its caller ("" for no one), in order.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<string> ListedFor { get; } = [];

    /// <summary>Whom each stream opened was for.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<string> WatchedFor { get; } = [];

    /// <summary>Each stream's opening held until <see cref="ReleaseStreams"/>: what changes meanwhile, no stream hears.</summary>
    public void HoldStreams() => _held = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void ReleaseStreams() => _held?.TrySetResult();

    /// <summary>How long the list takes to answer.</summary>
    public TimeSpan ListDelay { get; set; }

    /// <summary>How long a pin takes to commit.</summary>
    public TimeSpan PinDelay { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        switch (request.RequestUri!.AbsolutePath)
        {
            case "/ops/notes.watch/events":
                WatchedFor.Enqueue(request.Headers.Authorization?.Parameter ?? "");
                _watching.TrySetResult();
                if (_held is { } held)
                {
                    await held.Task.WaitAsync(cancellationToken);
                }
                var pipe = new Pipe();
                lock (_gate)
                {
                    _streams.Add(pipe);
                }
                // The page shows what's there already, so the subscription follows at once.
                await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes("event: following\ndata:\n\n"), cancellationToken);
                _opened.TrySetResult();
                return new(HttpStatusCode.OK) { Content = new StreamContent(pipe.Reader.AsStream()) { Headers = { ContentType = new("text/event-stream") } } };
            case "/ops/notes.list":
                ListedFor.Enqueue(request.Headers.Authorization?.Parameter ?? "");
                Interlocked.Increment(ref _listed);
                await Task.Delay(ListDelay, cancellationToken);
                lock (_gate)
                {
                    return Json(JsonSerializer.Serialize(_notes, LeveeJson.Options));
                }
            case "/ops/notes.pin":
                await Task.Delay(PinDelay, cancellationToken);
                var pin = JsonSerializer.Deserialize<PinNote>(await request.Content!.ReadAsStringAsync(cancellationToken), LeveeJson.Options)!;
                lock (_gate)
                {
                    var at = _notes.FindIndex(n => n.Id == pin.Id);
                    _notes[at] = _notes[at] with { Pinned = pin.Pinned };
                }
                return Json("{}");
            default:
                return new(HttpStatusCode.NotFound);
        }
    }

    /// <summary>The notes changed by someone else, and every open stream told.</summary>
    public async Task ChangeElsewhereAsync(Action<List<NoteView>> change)
    {
        Pipe[] streams;
        byte[] changed;
        lock (_gate)
        {
            change(_notes);
            streams = [.. _streams];
            changed = Encoding.UTF8.GetBytes($"data: {JsonSerializer.Serialize(_notes[^1], LeveeJson.Options)}\n\n");
        }
        foreach (var stream in streams)
        {
            await stream.Writer.WriteAsync(changed);
        }
    }

    /// <summary>Every stream ended as its handler ended it, which the platform says before it closes.</summary>
    public async Task CompleteAsync()
    {
        Pipe[] streams;
        lock (_gate)
        {
            streams = [.. _streams];
            _streams.Clear();
        }
        foreach (var stream in streams)
        {
            await stream.Writer.WriteAsync(Encoding.UTF8.GetBytes("event: completed\ndata:\n\n"));
            await stream.Writer.CompleteAsync();
        }
    }

    /// <summary>Every stream ended, as the platform going away ends them.</summary>
    public void Close()
    {
        lock (_gate)
        {
            foreach (var stream in _streams)
            {
                stream.Writer.Complete();
            }
            _streams.Clear();
        }
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
