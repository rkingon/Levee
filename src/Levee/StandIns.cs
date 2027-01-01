using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Levee;

/// <summary>
/// What a stand-in reads and a control writes where providers are answered as in Development: each provider's chosen
/// scenario, each test person's stand-in state, each provider's generation, and in the sandbox every captured delivery. One
/// home per environment: the sandbox's database (Levee.Sandbox), shared by every replica and job Host and kept across
/// restarts; the collector under <c>dotnet levee dev</c>, which each Host pulls over its own credential. Internal: only
/// Levee's own code reaches it, a control of the sandbox's through an operation the app's access policy authorized.
/// </summary>
internal interface IStandInStore
{
    /// <summary>The scenario chosen for <paramref name="provider"/>, or null for its default stand-in.</summary>
    ValueTask<string?> ScenarioAsync(string provider, CancellationToken ct);

    /// <summary>A control's choice: in the operation that made it, where there is one, so it holds once that commits.</summary>
    ValueTask ChooseAsync(string provider, string? scenario, CancellationToken ct);

    /// <summary>A person's stand-in state and the provider's generation it was read under.</summary>
    ValueTask<StandInState> StateAsync(string provider, string person, CancellationToken ct);

    /// <summary>
    /// What a stand-in keeps of a person, on its own at once (a read operation may keep it), and only while the provider's
    /// generation is still <paramref name="generation"/>: false, nothing written, where a reset came between.
    /// </summary>
    ValueTask<bool> KeepAsync(string provider, string person, string state, string generation, CancellationToken ct);

    /// <summary>
    /// A control's reset: <paramref name="person"/>'s state cleared (every person's, where null) and the provider's generation
    /// moved, so no kept answer of before is found again. In the operation that made it, where there is one.
    /// </summary>
    ValueTask ResetAsync(string provider, string? person, CancellationToken ct);

    /// <summary>The provider's generation as it is now, never cached: what a kept answer's key is read under.</summary>
    ValueTask<string> GenerationAsync(string provider, CancellationToken ct);

    /// <summary>
    /// A delivery captured, once by its id however many attempts make it, on its own at once, whatever the operation then
    /// does: the answer its first capture kept, the one every attempt answers.
    /// </summary>
    ValueTask<byte[]?> CaptureAsync(CapturedDelivery delivery, CancellationToken ct);

    /// <summary>The newest captured deliveries, a code-bearing one's content withheld.</summary>
    ValueTask<IReadOnlyList<DevSend>> CapturedAsync(int last, CancellationToken ct);

    /// <summary>The newest code-bearing deliveries to <paramref name="to"/>, whole: what a code's reveal shows, for its recipient alone.</summary>
    ValueTask<IReadOnlyList<DevSend>> CodesAsync(string to, int last, CancellationToken ct);
}

/// <summary>A person's stand-in state, null where none is kept, and the provider's generation it was read under.</summary>
internal sealed record StandInState(string? State, string Generation);

/// <summary>A delivery as the sandbox keeps it: its send, whether its provider refused it (Off), and the answer its action reads.</summary>
internal sealed record CapturedDelivery(DevSend Send, bool Refused, byte[]? Answer);

/// <summary>
/// That the app composes Levee.Sandbox: a Host in the environment named <see cref="StandIns.SandboxEnvironment"/> is then the
/// sandbox, and <paramref name="Store"/> makes its store. Registered by the module alone.
/// </summary>
internal sealed record SandboxDeclared(Func<IServiceProvider, IStandInStore> Store);

internal static class StandIns
{
    /// <summary>The sandbox's environment name, fixed as Development's is.</summary>
    public const string SandboxEnvironment = "Sandbox";

    /// <summary>How many captured deliveries a listing returns at most.</summary>
    public const int Listed = 200;

    /// <summary>Whether <paramref name="to"/> is one of <paramref name="send"/>'s recipients, as the collector's <c>/codes</c> matches one: trimmed, case aside.</summary>
    public static bool To(DevSend send, string to) => send.To.Contains(to.Trim(), StringComparer.OrdinalIgnoreCase);
}

/// <summary>A Development Host's store with no collector (a test's, a Host run alone): this process's alone.</summary>
internal sealed class MemoryStandInStore : IStandInStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, string> _scenarios = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Provider, string Person), string> _states = [];
    private readonly Dictionary<string, long> _generations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CapturedDelivery> _captured = new(StringComparer.Ordinal);
    private readonly List<string> _order = [];

    public ValueTask<string?> ScenarioAsync(string provider, CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult(_scenarios.GetValueOrDefault(provider));
        }
    }

    public ValueTask ChooseAsync(string provider, string? scenario, CancellationToken ct)
    {
        lock (_gate)
        {
            if (scenario is null)
            {
                _scenarios.Remove(provider);
            }
            else
            {
                _scenarios[provider] = scenario;
            }
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask<StandInState> StateAsync(string provider, string person, CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult(new StandInState(_states.GetValueOrDefault((provider, person)), Generation(provider)));
        }
    }

    public ValueTask<bool> KeepAsync(string provider, string person, string state, string generation, CancellationToken ct)
    {
        lock (_gate)
        {
            if (Generation(provider) != generation)
            {
                return ValueTask.FromResult(false);
            }
            _states[(provider, person)] = state;
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask ResetAsync(string provider, string? person, CancellationToken ct)
    {
        lock (_gate)
        {
            foreach (var key in _states.Keys.Where(k => k.Provider == provider && (person is null || k.Person == person)).ToList())
            {
                _states.Remove(key);
            }
            _generations[provider] = _generations.GetValueOrDefault(provider) + 1;
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask<string> GenerationAsync(string provider, CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult(Generation(provider));
        }
    }

    public ValueTask<byte[]?> CaptureAsync(CapturedDelivery delivery, CancellationToken ct)
    {
        lock (_gate)
        {
            if (!_captured.TryGetValue(delivery.Send.Id, out var first))
            {
                _captured[delivery.Send.Id] = first = delivery;
                _order.Add(delivery.Send.Id);
            }
            return ValueTask.FromResult(first.Answer);
        }
    }

    public ValueTask<IReadOnlyList<DevSend>> CapturedAsync(int last, CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult<IReadOnlyList<DevSend>>([.. Enumerable.Reverse(_order).Take(last).Select(id => _captured[id].Send.Listed())]);
        }
    }

    public ValueTask<IReadOnlyList<DevSend>> CodesAsync(string to, int last, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(to);
        lock (_gate)
        {
            return ValueTask.FromResult<IReadOnlyList<DevSend>>([.. _captured.Values.Where(c => !c.Refused && c.Send.CodeBearing && StandIns.To(c.Send, to))
                .Select(c => c.Send).OrderByDescending(s => s.At).Take(last)]);
        }
    }

    private string Generation(string provider) => _generations.GetValueOrDefault(provider).ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// A Development Host's store under <c>dotnet levee dev</c>: the collector's, pulled over the Host's own credential, so a
/// Host that listens for nothing (a worker) and one <c>dotnet watch</c> restarted see what's current with no fan-out. A
/// scenario is cached a second; a person's state with the generation it was read under, dropped once a newer one is seen;
/// the generation itself never. A collector that fails fails the call: a Host handed one never answers from state of its own.
/// Its deliveries go to the collector as every Development Host's do, through its sink.
/// </summary>
internal sealed class CollectorStandInStore : IStandInStore, IDisposable
{
    internal static readonly TimeSpan Cached = TimeSpan.FromSeconds(1);

    private readonly HttpClient _http;
    private readonly DevSink? _sink;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (string? Scenario, DateTimeOffset Until)> _scenarios = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Provider, string Person), (StandInState State, DateTimeOffset Until)> _states = [];
    private readonly Dictionary<string, string> _seen = new(StringComparer.Ordinal);

    public CollectorStandInStore(DevHandoff handoff, DevSink? sink, TimeProvider time, HttpMessageHandler? transport = null)
    {
        // As the sink's: never through a proxy nor after a redirect, either of which would carry the token off this machine.
        _http = new HttpClient(transport ?? new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(1) })
        {
            BaseAddress = handoff.Collector,
            Timeout = TimeSpan.FromSeconds(2),
            MaxResponseContentBufferSize = DevShapes.StandInBytes,
        };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", handoff.Token);
        _sink = sink;
        _time = time;
    }

    public async ValueTask<string?> ScenarioAsync(string provider, CancellationToken ct)
    {
        lock (_gate)
        {
            if (_scenarios.TryGetValue(provider, out var cached) && cached.Until > _time.GetUtcNow())
            {
                return cached.Scenario;
            }
        }
        var read = await GetAsync<DevStandIn>(DevShapes.StandIn(provider), ct);
        lock (_gate)
        {
            _scenarios[provider] = (read.Scenario, _time.GetUtcNow() + Cached);
            Saw(provider, read.Generation);
        }
        return read.Scenario;
    }

    public ValueTask ChooseAsync(string provider, string? scenario, CancellationToken ct) =>
        PostAsync(DevShapes.StandInScenario(provider), new DevStandInChoice(scenario), () => _scenarios.Remove(provider), ct);

    public async ValueTask<StandInState> StateAsync(string provider, string person, CancellationToken ct)
    {
        lock (_gate)
        {
            if (_states.TryGetValue((provider, person), out var cached) && cached.Until > _time.GetUtcNow() && Current(provider, cached.State.Generation))
            {
                return cached.State;
            }
        }
        var read = await GetAsync<DevStandInPerson>(DevShapes.StandInPerson(provider, person), ct);
        var state = new StandInState(read.State, read.Generation);
        lock (_gate)
        {
            Saw(provider, read.Generation);
            _states[(provider, person)] = (state, _time.GetUtcNow() + Cached);
        }
        return state;
    }

    public async ValueTask<bool> KeepAsync(string provider, string person, string state, string generation, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Post, DevShapes.StandInPerson(provider, person), new DevStandInKeep(state, generation), ct);
        var kept = await Read<DevStandInKept>(response, ct);
        lock (_gate)
        {
            _states.Remove((provider, person));
            Saw(provider, kept.Generation);
        }
        return kept.Kept;
    }

    public ValueTask ResetAsync(string provider, string? person, CancellationToken ct) =>
        PostAsync(DevShapes.StandInReset(provider), new DevStandInReset(person), () =>
        {
            foreach (var key in _states.Keys.Where(k => k.Provider == provider).ToList())
            {
                _states.Remove(key);
            }
        }, ct);

    public async ValueTask<string> GenerationAsync(string provider, CancellationToken ct)
    {
        var read = await GetAsync<DevStandIn>(DevShapes.StandIn(provider), ct);
        lock (_gate)
        {
            Saw(provider, read.Generation);
        }
        return read.Generation;
    }

    public ValueTask<byte[]?> CaptureAsync(CapturedDelivery delivery, CancellationToken ct)
    {
        _sink?.Offer(delivery.Send);
        return ValueTask.FromResult(delivery.Answer);
    }

    // Under dev the collector keeps what was captured, read by its own routes (dotnet levee dev inbox), never a Host's.
    public ValueTask<IReadOnlyList<DevSend>> CapturedAsync(int last, CancellationToken ct) =>
        throw new NotSupportedException("Under dotnet levee dev, the collector keeps the captured deliveries: dotnet levee dev inbox reads them.");

    public ValueTask<IReadOnlyList<DevSend>> CodesAsync(string to, int last, CancellationToken ct) =>
        throw new NotSupportedException("Under dotnet levee dev, the collector keeps the captured deliveries: dotnet levee dev inbox --code reads them.");

    public void Dispose() => _http.Dispose();

    /// <summary>A generation seen: every state cached under an older one of the provider's is dropped.</summary>
    private void Saw(string provider, string generation)
    {
        if (_seen.TryGetValue(provider, out var seen) && seen == generation)
        {
            return;
        }
        _seen[provider] = generation;
        foreach (var (key, cached) in _states.Where(s => s.Key.Provider == provider && s.Value.State.Generation != generation).ToList())
        {
            _states.Remove(key);
        }
    }

    private bool Current(string provider, string generation) => !_seen.TryGetValue(provider, out var seen) || seen == generation;

    private async Task<T> GetAsync<T>(string path, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, path, null, ct);
        return await Read<T>(response, ct);
    }

    private async ValueTask PostAsync<T>(string path, T body, Action forget, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Post, path, body, ct);
        lock (_gate)
        {
            forget();
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path.TrimStart('/'))
        {
            Content = body is null ? null : JsonContent.Create(body, body.GetType(), options: DevJson.Wire),
        };
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, ct);
        }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new HttpRequestException("dotnet levee dev's collector didn't answer for the stand-ins' state in time.", e);
        }
        if (!response.IsSuccessStatusCode)
        {
            var status = response.StatusCode;
            response.Dispose();
            throw new HttpRequestException($"dotnet levee dev's collector answered {(int)status} for the stand-ins' state.", null, status);
        }
        return response;
    }

    private static async Task<T> Read<T>(HttpResponseMessage response, CancellationToken ct) =>
        await response.Content.ReadFromJsonAsync<T>(DevJson.Wire, ct)
        ?? throw new HttpRequestException("dotnet levee dev's collector answered nothing for the stand-ins' state.");
}
