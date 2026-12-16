using System.Buffers;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Levee;

/// <summary>
/// Where a Host under <c>dotnet levee dev</c> sends what it did (<see cref="DevTrace"/>, <see cref="DevSend"/>) to the
/// launcher's collector. Resolved with <c>GetService</c>: null when it's off, which is every Host but one dev runs in
/// Development, so a capture asks for it once and builds nothing when there's none. <c>Offer</c> never blocks or throws,
/// and may drop: nothing a Host does may depend on a record arriving (a declared delivery is captured in Development whether
/// or not there's a sink to record it, never because its record was taken).
/// </summary>
internal abstract class DevSink
{
    private int _released;

    // Every live sink holds capture on: SQL listened for, calls looked for. The last one released lets it go.
    protected DevSink() => DevCapture.Hold();

    /// <summary>This sink is done: once the last is, nothing in the process listens or looks for a call to record into.</summary>
    protected void Release()
    {
        if (Interlocked.Exchange(ref _released, 1) == 0)
        {
            DevCapture.Let();
        }
    }

    public abstract void Offer(DevTrace trace);

    public abstract void Offer(DevSend send);
}

/// <summary>
/// The dev sink's registration: nothing for an app to write. A Host's unit of work registers it (<c>AddLeveePostgres</c>),
/// and it's there only when dev handed the Host its collector; a Host handed one outside Development refuses to start.
/// </summary>
internal static class DevSinks
{
    public static readonly StartupCheck OutsideDevelopment = new("Security",
        "The Host is handed dotnet levee dev's collector ({0}) in {1}, outside Development: it would send what each call did, who made it "
        + "and its SQL to whatever listens there. Fix: unset " + DevShapes.CollectorVariable + " and " + DevShapes.TokenVariable
        + " in this environment; only dotnet levee dev sets them, for a Host it runs in Development.");

    public static readonly StartupCheck Unusable = new("Security",
        "The Host is handed dotnet levee dev's collector as {0}, {1}. Fix: run the Host with dotnet levee dev, which sets "
        + DevShapes.CollectorVariable + " (http://127.0.0.1:<port>/) and " + DevShapes.TokenVariable + " together, or unset both.");

    // variable reads the process's environment; environment names the Host's, null where it has no host environment.
    public static IServiceCollection Register(IServiceCollection services, Func<string, string?> variable, Func<IServiceProvider, string?> environment)
    {
        var collector = variable(DevShapes.CollectorVariable);
        var token = variable(DevShapes.TokenVariable);
        if (string.IsNullOrEmpty(collector) && string.IsNullOrEmpty(token))
        {
            return services;
        }
        var handed = new Handed(collector, token, environment);
        StartChecks.Add(services, handed);
        // A Host built but never started (a test's) runs no start check, nor does a Tool: the sink holds the same gate itself.
        services.TryAddSingleton<DevSink>(provider =>
            handed.Problem(provider) is null && !LeveeRoleAttribute.IsTool(System.Reflection.Assembly.GetEntryAssembly())
                ? new HttpDevSink(new Uri(collector!), token!)
                : null!);
        // Behind the same gate: what a Host's dev-only route (a webhook's replay) checks a request from the collector with.
        services.TryAddSingleton<DevHandoff>(provider =>
            handed.Problem(provider) is null && !LeveeRoleAttribute.IsTool(System.Reflection.Assembly.GetEntryAssembly())
                ? new DevHandoff(new Uri(collector!), token!)
                : null!);
        return services;
    }

    private sealed class Handed(string? collector, string? token, Func<IServiceProvider, string?> environment) : ILeveeStartCheck
    {
        public bool Gates => true;

        public string? Problem(IServiceProvider services)
        {
            var shown = string.IsNullOrEmpty(collector) ? "(unset)" : collector;
            var name = environment(services);
            if (!string.Equals(name, "Development", StringComparison.OrdinalIgnoreCase))
            {
                return DevSinks.OutsideDevelopment.Format(shown, name ?? "a process with no host environment");
            }
            return string.IsNullOrEmpty(collector) ? DevSinks.Unusable.Format(shown, $"without {DevShapes.CollectorVariable}")
                : string.IsNullOrEmpty(token) ? DevSinks.Unusable.Format(shown, $"without {DevShapes.TokenVariable}")
                : !DevShapes.Loopback(collector) ? DevSinks.Unusable.Format(shown, "which isn't http on a loopback address, with nothing past its port")
                : null;
        }

        public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<string>>(Problem(services) is { } problem ? [problem] : []);
    }
}

/// <summary>The collector dev handed the Host, and the Host's own credential for it: resolved with <c>GetService</c>, null wherever the sink is.</summary>
internal sealed record DevHandoff(Uri Collector, string Token)
{
    public override string ToString() => $"DevHandoff {{ Collector = {Collector} }}";
}

/// <summary>
/// The sink that posts to the collector: a bounded queue of serialized records, drained in batches by one loop. Nothing
/// waits on the collector: a record over its cap or with no room is dropped, a failed post drops its batch and waits
/// before the next.
/// </summary>
internal sealed class HttpDevSink : DevSink, IAsyncDisposable
{
    internal const int Capacity = 1000;

    internal const int BatchRecords = 64;

    internal const int BatchBytes = 1024 * 1024;

    private readonly record struct Queued(bool Trace, byte[] Json);

    private readonly Channel<Queued> _queue = Channel.CreateBounded<Queued>(new BoundedChannelOptions(Capacity)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true,
    });

    private readonly HttpClient _http;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _pump;

    public HttpDevSink(Uri collector, string token)
    {
        // Never through a proxy nor after a redirect: either would carry the token, and what was captured, off this machine.
        _http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(1) })
        {
            BaseAddress = collector,
            Timeout = TimeSpan.FromSeconds(2),
        };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        _pump = Task.Run(() => PumpAsync(_stop.Token));
    }

    public override void Offer(DevTrace trace) =>
        Enqueue(true, trace, DevShapes.TraceBytes, () => trace.Steps.Sum(s => (long)(s.Detail?.Length ?? 0)) + trace.Sql.Sum(s => (long)(s.Text?.Length ?? 0)));

    public override void Offer(DevSend send) =>
        Enqueue(false, send, DevShapes.SendBytes, () => (long)(send.Subject?.Length ?? 0) + (send.Text?.Length ?? 0) + (send.Html?.Length ?? 0));

    // On the caller's path: what goes wrong here is the record's, dropped, never the call's. Each character is a byte at
    // least, so a record whose text alone is past its cap is dropped before it's encoded (the writer's escaping buffers
    // grow with the text, not the cap).
    private void Enqueue<T>(bool trace, T record, int cap, Func<long> characters)
    {
        try
        {
            if (record is null || characters() >= cap)
            {
                return;
            }
            var buffer = new Capped(cap);
            using (var writer = new Utf8JsonWriter(buffer))
            {
                JsonSerializer.Serialize(writer, record, DevJson.Wire);
            }
            _queue.Writer.TryWrite(new Queued(trace, buffer.ToArray()));
        }
        catch (Exception e) when (e is Capped.Over or JsonException or NotSupportedException or ArgumentException or InvalidOperationException or NullReferenceException)
        {
        }
    }

    /// <summary>
    /// A buffer that refuses what's written past its cap, so a record too big to keep is found out at a bounded cost. The
    /// writer asks for room for a value's worst-case escaping (six bytes a character), so room is given up to a few caps;
    /// only what's written is held to one.
    /// </summary>
    private sealed class Capped(int cap) : IBufferWriter<byte>
    {
        internal sealed class Over : Exception;

        private const int Room = 8;

        private byte[] _buffer = new byte[Math.Min(cap, 4096)];
        private int _written;

        public void Advance(int count)
        {
            _written += count;
            if (_written > cap)
            {
                throw new Over();
            }
        }

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            Ensure(sizeHint);
            return _buffer.AsMemory(_written);
        }

        public Span<byte> GetSpan(int sizeHint = 0)
        {
            Ensure(sizeHint);
            return _buffer.AsSpan(_written);
        }

        public byte[] ToArray() => _buffer.AsSpan(0, _written).ToArray();

        private void Ensure(int sizeHint)
        {
            var needed = (long)_written + Math.Max(sizeHint, 1);
            if (needed > (long)cap * Room)
            {
                throw new Over();
            }
            if (needed > _buffer.Length)
            {
                Array.Resize(ref _buffer, (int)Math.Max(needed, Math.Min((long)_buffer.Length * 2, (long)cap * Room)));
            }
        }
    }

    private async Task PumpAsync(CancellationToken ct)
    {
        var traces = new List<byte[]>(BatchRecords);
        var sends = new List<byte[]>(BatchRecords);
        var wait = TimeSpan.FromSeconds(1);
        try
        {
            while (await _queue.Reader.WaitToReadAsync(ct))
            {
                var bytes = 0;
                while (traces.Count + sends.Count < BatchRecords && bytes < BatchBytes - DevShapes.SendBytes && _queue.Reader.TryRead(out var record))
                {
                    (record.Trace ? traces : sends).Add(record.Json);
                    bytes += record.Json.Length + 1;
                }
                var posted = await PostAsync(DevShapes.TracesIngest, traces, ct) & await PostAsync(DevShapes.SendsIngest, sends, ct);
                traces.Clear();
                sends.Clear();
                if (posted)
                {
                    wait = TimeSpan.FromSeconds(1);
                    continue;
                }
                await Task.Delay(wait, ct);
                wait = TimeSpan.FromSeconds(Math.Min(wait.TotalSeconds * 2, 5));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    private async Task<bool> PostAsync(string path, List<byte[]> records, CancellationToken ct)
    {
        if (records.Count == 0)
        {
            return true;
        }
        var array = new byte[records.Sum(r => r.Length + 1) + 1];
        var at = 0;
        array[at++] = (byte)'[';
        for (var i = 0; i < records.Count; i++)
        {
            records[i].CopyTo(array, at);
            at += records[i].Length;
            array[at++] = i == records.Count - 1 ? (byte)']' : (byte)',';
        }
        try
        {
            using var content = new ByteArrayContent(array);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using var response = await _http.PostAsync(path, content, ct);
            return response.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Release();
        _queue.Writer.TryComplete();
        await _stop.CancelAsync();
        try
        {
            await _pump;
        }
        catch (OperationCanceledException)
        {
        }
        _http.Dispose();
        _stop.Dispose();
    }
}
