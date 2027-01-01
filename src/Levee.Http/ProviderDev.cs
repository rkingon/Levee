using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Levee.Http;

/// <summary>
/// What answers a declared delivery in Development in place of its vendor (dev-inbox's capture): asked at the transport's
/// edge, after every hold Levee keeps on a send, so its once marker, billed record, retries and logs run as the vendor's.
/// </summary>
internal interface IProviderDevWire
{
    /// <summary>
    /// Once per call, before any once claim, billed record or send, where Development answers the provider: throws (a
    /// check's message) to refuse what it can't answer, so nothing reaches the network. <paramref name="body"/> is what the
    /// action handed its request; null for an SDK's request and a taken one.
    /// </summary>
    void Hold(ProviderRegistration provider, ProviderAction action, object? body, bool sdk);

    /// <summary>Per attempt: the answer, as the wire would carry it, or null where it isn't this one's to answer.</summary>
    ValueTask<HttpResponseMessage?> AnswerAsync(DevWireCall call, CancellationToken ct);

    /// <summary>Per attempt its provider refuses (<see cref="DevUses.Off"/>): what's kept of a send that wasn't made.</summary>
    ValueTask RefusedAsync(DevWireCall call, CancellationToken ct) => ValueTask.CompletedTask;
}

/// <summary>One attempt at the edge, as an <see cref="IProviderDevWire"/> sees it.</summary>
internal sealed class DevWireCall(ProviderCall call, HttpRequestMessage request)
{
    public ProviderCall Call => call;

    /// <summary>The attempt as it would leave: its credential's headers on it, so nothing of it is kept but what's chosen.</summary>
    public HttpRequestMessage Request => request;

    public object? Body => call.Request.Typed;

    public Type? BodyType => call.Request.TypedType;

    /// <summary><paramref name="value"/>, one of the vendor's records, as the vendor's answer on the provider's wire: the action's own read takes it.</summary>
    public HttpResponseMessage Answer<T>(T value, HttpStatusCode status = HttpStatusCode.OK)
        where T : notnull => ProviderDev.Answered(status, JsonSerializer.SerializeToUtf8Bytes(value, call.Provider.Wire), "application/json", null, request);

    /// <summary><paramref name="status"/> with no body (<c>Unit</c> reads nothing).</summary>
    public HttpResponseMessage Answer(HttpStatusCode status = HttpStatusCode.NoContent) => ProviderDev.Answered(status, null, null, null, request);

    /// <summary>A record already written on the provider's wire, as its answer.</summary>
    public HttpResponseMessage Written(byte[] json) => ProviderDev.Answered(HttpStatusCode.OK, json, "application/json", null, request);
}

/// <summary>A provider whose wire a test fakes (<c>AddLeveeVendorWire</c>): nothing of Development's meets its sends.</summary>
internal sealed record FakedWire(string Provider);

/// <summary>The variables a test hands in place of the process's (<see cref="DevProviders"/>).</summary>
internal sealed record DevProviderVariables(Func<string, string?> Read);

/// <summary>
/// What Development does with a provider's sends at the transport's edge: answers them itself (its stand-in, as the vendor
/// down, or as sent), sends them through and saves each answer (a run's <c>--record</c>, which no provider declares), or
/// leaves them to the vendor its settings name (<see cref="DevUses.Sandbox"/>, <see cref="DevUses.Local"/>,
/// <see cref="DevUses.Real"/>, or a test's provider that declares nothing).
/// </summary>
internal enum DevWay
{
    Vendor,
    StandIn,
    Off,
    Drop,
    Recorded,
}

/// <summary>
/// Where a Host answers providers as in Development: Development itself, or the sandbox, the environment named
/// <c>Sandbox</c> where the app composes Levee.Sandbox, which is never Development (no dev page, dev sign-in or run's
/// choice there) and captures every delivery. Anywhere else, nowhere.
/// </summary>
internal enum StandInPlace
{
    None,
    Development,
    Sandbox,
}

/// <summary>The store the stand-ins read through where a Host stands: the sandbox's database, the collector dev handed it, or its own.</summary>
internal static class StandInStores
{
    public static IStandInStore Make(IServiceProvider services) => ProviderDev.PlaceOf(services) switch
    {
        StandInPlace.Sandbox => services.GetRequiredService<SandboxDeclared>().Store(services),
        StandInPlace.Development => services.GetService<DevHandoff>() is { } handoff
            ? new CollectorStandInStore(handoff, services.GetService<DevSink>(), services.GetService<TimeProvider>() ?? TimeProvider.System)
            : new MemoryStandInStore(),
        _ => null!,
    };
}

/// <summary>
/// What a provider's sends reach in Development and the sandbox: the run's choice (<see cref="DevProviders"/>, in Development
/// alone) or the provider's declaration (<see cref="ProviderAttribute.Dev"/>), answered at the transport's edge, after every
/// hold of Levee's, so the pipeline above it runs as it does for the vendor. Anywhere else, and for a provider a test fakes,
/// nothing of it meets a send.
/// </summary>
internal sealed partial class ProviderDev
{
    private readonly IServiceProvider _services;
    private readonly Dictionary<string, ProviderRegistration> _providers;
    private readonly HashSet<string> _faked;
    private readonly List<StandInRegistration> _standIns;
    private readonly Dictionary<Type, DeliveredActions> _delivered;
    private readonly ILogger _log;
    private readonly Lazy<IReadOnlyList<IProviderDevWire>> _answerers;
    private readonly Lazy<IStandInStore?> _store;

    public ProviderDev(IServiceProvider services)
    {
        _services = services;
        var variables = services.GetService<DevProviderVariables>()?.Read ?? Environment.GetEnvironmentVariable;
        Place = PlaceOf(services);
        // The run's choices are Development's alone: the sandbox refuses them at start, and never reads them.
        if (Place == StandInPlace.Development)
        {
            (Run, Problem) = DevProviders.Parse(variables(DevProviders.Variable));
            Recordings = variables(DevProviders.RecordingsVariable) is { Length: > 0 } recordings ? recordings : null;
        }
        _providers = services.GetServices<ProviderRegistration>().GroupBy(p => p.Name).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        _faked = [.. services.GetServices<FakedWire>().Select(f => f.Provider)];
        _standIns = [.. services.GetServices<StandInRegistration>()];
        _delivered = services.GetServices<DeliveredActions>().GroupBy(d => d.Client).ToDictionary(g => g.Key, g => g.First());
        _log = services.GetService<ILoggerFactory>()?.CreateLogger("Levee.Http") ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        _answerers = new(() => [.. services.GetServices<IProviderDevWire>()]);
        _store = new(services.GetService<IStandInStore>);
    }

    /// <summary>Whether the container's host environment is Development: none (a bare collection, a unit test's) isn't.</summary>
    public static bool IsDevelopment(IServiceProvider services) =>
        services.GetService<IHostEnvironment>()?.EnvironmentName is { } name && string.Equals(name, Environments.Development, StringComparison.OrdinalIgnoreCase);

    /// <summary>Where the container's Host stands: the sandbox only where its environment is named so and the app composes Levee.Sandbox.</summary>
    public static StandInPlace PlaceOf(IServiceProvider services) =>
        IsDevelopment(services) ? StandInPlace.Development
        : services.GetService<IHostEnvironment>()?.EnvironmentName is { } name && string.Equals(name, StandIns.SandboxEnvironment, StringComparison.OrdinalIgnoreCase)
            && services.GetService<SandboxDeclared>() is not null ? StandInPlace.Sandbox
        : StandInPlace.None;

    public StandInPlace Place { get; }

    public bool Active => Place != StandInPlace.None;

    public bool Sandbox => Place == StandInPlace.Sandbox;

    /// <summary>The store the stand-ins read through here, or null where none is (anywhere but Development and the sandbox).</summary>
    public IStandInStore? Store => Active ? _store.Value : null;

    /// <summary>The run's choices, or null where the variable can't be read (<see cref="Problem"/>), which refuses the start, and outside Development.</summary>
    public DevProviders? Run { get; }

    public string? Problem { get; }

    public string? Recordings { get; }

    /// <summary>The way <paramref name="provider"/> is answered: the run's choice, else its declaration, else (declared nothing) the stand-in where it has one.</summary>
    public DevWay Way(ProviderRegistration provider)
    {
        if (Run?.Ways.TryGetValue(provider.Name, out var chosen) == true)
        {
            return chosen switch
            {
                "real" => DevWay.Vendor,
                "off" => DevWay.Off,
                "record" => DevWay.Recorded,
                _ => throw new System.Diagnostics.UnreachableException($"{DevProviders.Variable} chose '{chosen}', which its parser refuses."),
            };
        }
        if (Run?.Scenarios.ContainsKey(provider.Name) == true)
        {
            return DevWay.StandIn;
        }
        return provider.Dev switch
        {
            DevUses.StandIn => DevWay.StandIn,
            DevUses.Sandbox or DevUses.Local or DevUses.Real => DevWay.Vendor,
            DevUses.Off => DevWay.Off,
            DevUses.Drop => DevWay.Drop,
            // Declared nothing: an app's build refuses that (LEVEE205), and its Host composed no stand-in, so it's refused rather
            // than sent live. A test's provider, or Levee's own, is sent as it always was unless it has a stand-in.
            (DevUses)0 => _standIns.Any(s => s.Client == provider.Client) || provider.Ships ? DevWay.StandIn : DevWay.Vendor,
            _ => throw new System.Diagnostics.UnreachableException($"{provider.Name} declares (DevUses){(int)provider.Dev}, which its registration refuses."),
        };
    }

    /// <summary>Whether <paramref name="action"/> is a delivery (<see cref="DeliversAttribute"/>) of <paramref name="provider"/>'s.</summary>
    public bool Delivers(ProviderRegistration provider, string action) =>
        _delivered.TryGetValue(provider.Client, out var delivered) && delivered.ByAction.ContainsKey(action);

    /// <summary>
    /// Whether Development meets <paramref name="provider"/>'s sends at the edge. A token endpoint's never: its provider,
    /// answered itself, has no token, and its transport refuses what would reach it.
    /// </summary>
    public bool Answers(ProviderRegistration provider) =>
        Active && !_faked.Contains(provider.Name) && provider.Owner is null && Way(provider) != DevWay.Vendor;

    /// <summary>As <see cref="Answers(ProviderRegistration)"/>, for one action: in the sandbox, every delivery is met, whatever its provider's way.</summary>
    public bool Answers(ProviderRegistration provider, ProviderAction action) =>
        Answers(provider) || (Sandbox && !_faked.Contains(provider.Name) && provider.Owner is null && Delivers(provider, action.Name));

    /// <summary>
    /// Where an answer to <paramref name="provider"/> comes from, as a kept answer is keyed by it: the vendor; a test's wire,
    /// which fakes it; or what Development answers in its place, by its way, its scenario and, for a stand-in, the generation
    /// its store is at now, read afresh, so no answer kept before a reset is found again. One never answers for another.
    /// </summary>
    public async ValueTask<string> SourceAsync(ProviderRegistration provider, CancellationToken ct)
    {
        if (_faked.Contains(provider.Name))
        {
            return "faked";
        }
        if (!Answers(provider))
        {
            return "vendor";
        }
        var way = Way(provider);
        var source = $"dev:{way}:{Run?.Scenarios.GetValueOrDefault(provider.Name) ?? ""}";
        return way == DevWay.StandIn && Store is { } store ? $"{source}:g{await store.GenerationAsync(provider.Name, ct)}" : source;
    }

    /// <summary>
    /// Whether Development answers every send of <paramref name="provider"/> itself, sending nothing to the vendor, so it has
    /// no transport and no credential: a token endpoint where its provider is, which then has none; in the sandbox, a provider
    /// whose every action is a delivery.
    /// </summary>
    public bool InProcess(ProviderRegistration provider)
    {
        if (!Active || _faked.Contains(provider.Name))
        {
            return false;
        }
        if (provider.Owner is { } owner)
        {
            return _providers.TryGetValue(owner, out var owning) && InProcess(owning);
        }
        return Way(provider) is DevWay.StandIn or DevWay.Off or DevWay.Drop || (Sandbox && provider.AllDelivered);
    }

    /// <summary>As <see cref="InProcess(ProviderRegistration)"/>, for one action: in the sandbox, a delivery of any provider's, which has no credential had for it.</summary>
    public bool InProcess(ProviderRegistration provider, ProviderAction action) =>
        InProcess(provider) || (Sandbox && !_faked.Contains(provider.Name) && provider.Owner is null && Delivers(provider, action.Name));

    /// <summary>
    /// Whether the sandbox stands in for or captures any of <paramref name="provider"/>'s sends, so no credential of its may be
    /// configured there: its stand-in, off or dropped, or any delivery it declares.
    /// </summary>
    public bool Captures(ProviderRegistration provider) =>
        Sandbox && !_faked.Contains(provider.Name) && provider.Owner is null
        && (Way(provider) is DevWay.StandIn or DevWay.Off or DevWay.Drop || _delivered.ContainsKey(provider.Client));

    /// <summary>
    /// Refuses a send the sandbox may not make: the vendor itself (<see cref="DevUses.Real"/>), which the start refuses too, held
    /// here for a Host built and never started. Asked before anything of the call is had, claimed, recorded or sent.
    /// </summary>
    public void HoldReal(ProviderRegistration provider, string action)
    {
        var owning = provider.Owner is { } owner && _providers.TryGetValue(owner, out var found) ? found : provider;
        if (Sandbox && !_faked.Contains(owning.Name) && owning.Dev == DevUses.Real)
        {
            throw new InvalidOperationException(ProviderDevChecks.RealInSandbox.Format(owning.Name, action));
        }
    }

    /// <summary>Asked once per call before anything is claimed, recorded or sent: what answers a delivery may refuse it here.</summary>
    public void Hold(ProviderRegistration provider, ProviderAction action, object? body, bool sdk)
    {
        HoldReal(provider, action.Name);
        if (!Answers(provider, action))
        {
            return;
        }
        var way = Way(provider);
        // In the sandbox a delivery is prepared whatever the way, an Off one's too, which it captures as refused.
        if (way is not (DevWay.StandIn or DevWay.Drop) && !(Sandbox && Delivers(provider, action.Name)))
        {
            return;
        }
        // An SDK reads its answer itself: an empty 200 is no answer it can be held to read as sent.
        if (sdk && way == DevWay.Drop)
        {
            throw new InvalidOperationException(ProviderDevChecks.DropSdk.Format(provider.Name, action.Name));
        }
        foreach (var answerer in _answerers.Value)
        {
            answerer.Hold(provider, action, body, sdk);
        }
    }

    /// <summary>
    /// One attempt as Development meets it at the edge, begun before the edge's last admission: a recorded provider's
    /// fixture looked up and its reservation held (across every process recording into the checkout) before anything is
    /// handed over, so the admitted send starts the transport at once or not at all.
    /// </summary>
    public async Task<DevAttempt> BeginAsync(ProviderCall call, HttpRequestMessage request, CancellationToken ct)
    {
        if (Way(call.Provider) == DevWay.Recorded && RecordingFile(call) is { } file)
        {
            var reservation = await ReserveAsync(file, ct);
            try
            {
                return new DevAttempt(this, call, request, file, reservation, await ReplayAsync(file, request, ct));
            }
            catch
            {
                await reservation.DisposeAsync();
                throw;
            }
        }
        return new DevAttempt(this, call, request, null, null, null);
    }

    /// <summary>
    /// The attempt answered as Development answers its provider, inside the edge's admitted send: <paramref name="wire"/> is
    /// the transport, reached only for a recorded provider's request nothing was saved for.
    /// </summary>
    internal async Task<HttpResponseMessage> AnswerAsync(DevAttempt attempt, Func<CancellationToken, Task<HttpResponseMessage>> wire, CancellationToken ct)
    {
        var (call, request) = (attempt.Call, attempt.Request);
        var way = Way(call.Provider);
        if (way == DevWay.Recorded)
        {
            if (attempt.Replayed is { } replayed)
            {
                call.DevDisposition = DevDisposition.Captured;
                call.Replayed();
                return replayed;
            }
            call.DevDisposition = DevDisposition.PassedThrough;
            if (attempt.File is null)
            {
                ProviderDevLog.Unrecorded(_log, call.Provider.Name, call.Action.Name, $"{DevProviders.RecordingsVariable} isn't set: run it under dotnet levee dev --record {call.Provider.Name}");
            }
            return await wire(ct);
        }
        if (way == DevWay.Off)
        {
            foreach (var answerer in _answerers.Value)
            {
                await answerer.RefusedAsync(new DevWireCall(call, request), ct);
            }
            call.DevDisposition = DevDisposition.Refused;
            return Answered(HttpStatusCode.ServiceUnavailable, null, null, null, request);
        }
        foreach (var answerer in _answerers.Value)
        {
            if (await answerer.AnswerAsync(new DevWireCall(call, request), ct) is { } delivered)
            {
                call.DevDisposition = DevDisposition.Captured;
                return delivered;
            }
        }
        // A provider sent to its vendor is met here only for a delivery, which its capture answers: nothing else of it is made up.
        if (way == DevWay.Vendor)
        {
            call.DevDisposition = DevDisposition.Refused;
            throw new InvalidOperationException(ProviderDevChecks.NoAnswer.Format(call.Provider.Name, call.Action.Name, "the sandbox's capture"));
        }
        if (way == DevWay.Drop)
        {
            call.DevDisposition = DevDisposition.Captured;

            if (_log.IsEnabled(LogLevel.Information))
            {
                var (path, sent) = (Shown(call), DroppedBody(call));
                ProviderDevLog.Dropped(_log, call.Provider.Name, call.Action.Name, call.Request.Method.Method, path, sent);
            }
            var dropped = Answered(HttpStatusCode.OK, null, null, null, request);
            call.Dropped = dropped;
            return dropped;
        }
        var scenario = Run?.Scenarios.GetValueOrDefault(call.Provider.Name);
        var standIn = _standIns.FirstOrDefault(s => s.Client == call.Provider.Client && s.Scenario == scenario);
        StandInAnswer? answer = null;
        if (standIn is not null)
        {
            var instance = _services.GetRequiredService(standIn.StandIn);
            answer = standIn.Answer(instance, call.Action.Name, new StandInRequest(call, scenario));
        }
        if (answer is null || answer.Failure is { Kind: VendorFailureKind.Recorded })
        {
            if (RecordingFile(call) is { } file && await ReplayAsync(file, request, ct) is { } recorded)
            {
                call.DevDisposition = DevDisposition.Captured;
                call.Replayed();
                return recorded;
            }
            call.DevDisposition = DevDisposition.Refused;
            throw new InvalidOperationException(standIn is null
                ? ProviderDevChecks.NoStandIn.Format(call.Provider.Name, call.Provider.Client.Name, scenario is null ? "" : $" for the scenario '{scenario}'")
                : answer is null
                    ? ProviderDevChecks.NoAnswer.Format(call.Provider.Name, call.Action.Name, standIn.StandIn.Name)
                    : ProviderDevChecks.NothingRecorded.Format(call.Provider.Name, call.Action.Name));
        }
        call.DevDisposition = DevDisposition.Captured;
        if (answer.Failure is { Kind: VendorFailureKind.Timeout })
        {
            // Never answered: the attempt's own timeout ends it, as the vendor's silence would.
            await Task.Delay(Timeout.Infinite, ct);
        }
        return Materialized(call, answer, request);
    }

    /// <summary>
    /// A recorded provider's answer from the transport, kept for the stand-in to replay: a status Levee answers by its
    /// headers alone (429, 408, 5xx) kept without its body, which is never read; any other read whole within the provider's
    /// cap and handed on as those bytes. Kept only where the action reads a record Levee knows, as that record with its
    /// secrets replaced; a save that fails is logged and the vendor's answer stands, never a second send.
    /// </summary>
    internal async Task<HttpResponseMessage> KeepAsync(DevAttempt attempt, HttpResponseMessage response, CancellationToken ct)
    {
        var call = attempt.Call;
        if (attempt.File is not { } file || attempt.Replayed is not null)
        {
            return response;
        }
        if (call.Answer.Streamed)
        {
            ProviderDevLog.Unrecorded(_log, call.Provider.Name, call.Action.Name, "its answer is streamed, which isn't recorded");
            return response;
        }
        // A wait named as a date kept as the delay it is now, so a replay waits as the vendor asked.
        var retryAfter = call.RetryAfter(response.Headers.RetryAfter);
        if (ProviderCall.AnswersItself(response.StatusCode))
        {
            await SavedAsync(call, file, new Recording((int)response.StatusCode, null, retryAfter?.TotalSeconds, ""), ct);
            return response;
        }
        // Read once, as the edge's own hold reads it: past the cap what was read is gone from the wire, so it fails here as it would there.
        var body = await call.Answer.ReadAsync(response.Content, ct) ?? throw new AnswerTooLargeException(call.Answer.WholeCap);
        var kept = Answered(response.StatusCode, body, null, retryAfter, attempt.Request);
        // Every Content-Type as sent, raw: one parsed of several would let a read held to one media type take it.
        if (response.Content.Headers.NonValidated.TryGetValues("Content-Type", out var types))
        {
            foreach (var type in types)
            {
                kept.Content.Headers.TryAddWithoutValidation("Content-Type", type);
            }
        }
        foreach (var (name, values) in response.Headers.Where(h => !h.Key.Equals("Retry-After", StringComparison.OrdinalIgnoreCase)))
        {
            kept.Headers.TryAddWithoutValidation(name, values);
        }
        response.Dispose();
        if (Kept(call, body) is { } saved)
        {
            await SavedAsync(call, file, new Recording((int)kept.StatusCode, kept.Content.Headers.ContentType?.MediaType, retryAfter?.TotalSeconds, Convert.ToBase64String(saved)), ct);
        }
        return kept;
    }

    private async Task SavedAsync(ProviderCall call, string file, Recording recording, CancellationToken ct)
    {
        try
        {
            await SaveAsync(file, recording, ct);
        }
        // Whatever keeping it fails by, the vendor's answer stands: a recording is never the call's failure.
        catch (Exception e) when (!(e is OperationCanceledException && ct.IsCancellationRequested))
        {
            ProviderDevLog.Unrecorded(_log, call.Provider.Name, call.Action.Name, $"saving it failed ({e.GetType().Name})");
        }
    }

    /// <summary>
    /// What's saved of an answer: nothing for one whose record isn't known (an action's own read, an SDK's), so what it
    /// holds can't be told; else, where the action's read takes it (<see cref="VendorRecords.Read"/>), the bytes the vendor
    /// sent held to the record's contract: what it doesn't name left out, its marked secrets and personal values replaced, and
    /// every member whose name says it may hold a credential too, kept only where that read still takes what's written.
    /// Whatever isn't kept, the vendor's answer stands for the action to read as sent.
    /// </summary>
    private byte[]? Kept(ProviderCall call, byte[] body)
    {
        if (call.Reads is not { } type)
        {
            ProviderDevLog.Unrecorded(_log, call.Provider.Name, call.Action.Name, "its action reads its answer itself, so what the answer holds can't be told");
            return null;
        }
        // Unit reads nothing, whatever was sent; any other record reads its body, an empty one included.
        if (type == typeof(Unit))
        {
            return [];
        }
        if (Opaque(type, []) is { } opaque)
        {
            ProviderDevLog.Unrecorded(_log, call.Provider.Name, call.Action.Name, $"{type.Name} carries {opaque}, whose members can't be told");
            return null;
        }
        if (VendorRecords.Read(body, type, call.Provider.Wire, out _) is null)
        {
            ProviderDevLog.Unrecorded(_log, call.Provider.Name, call.Action.Name, $"its body isn't {type.Name}");
            return null;
        }
        byte[] saved;
        // From the bytes as the vendor sent them, held to the record's contract: no getter of the record's runs again.
        try
        {
            var masked = LeveeJson.Mask(JsonNode.Parse(body), type, call.Provider.Wire, personal: true, pruned: true);
            if (masked.Unaccounted)
            {
                ProviderDevLog.Unrecorded(_log, call.Provider.Name, call.Action.Name, $"what {type.Name}'s values are marked can't all be told from it");
                return null;
            }
            Scrub(masked.Node);
            saved = Encoding.UTF8.GetBytes(masked.Node?.ToJsonString() ?? "null");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            ProviderDevLog.Unrecorded(_log, call.Provider.Name, call.Action.Name, $"keeping it failed ({e.GetType().Name})");
            return null;
        }
        if (VendorRecords.Read(saved, type, call.Provider.Wire, out _) is null)
        {
            ProviderDevLog.Unrecorded(_log, call.Provider.Name, call.Action.Name, $"with its secrets replaced it's no longer {type.Name}, which its replay would be read as");
            return null;
        }
        return saved;
    }

    /// <summary>
    /// What in <paramref name="type"/>'s members holds JSON the record doesn't model (a <c>JsonElement</c>, a node, an object,
    /// extension data), where a secret could be under any name; null where every member is a record's or a value's.
    /// </summary>
    private static string? Opaque(Type type, HashSet<Type> seen)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) || type == typeof(Guid) || type == typeof(DateTime)
            || type == typeof(DateTimeOffset) || type == typeof(DateOnly) || type == typeof(TimeOnly) || type == typeof(TimeSpan) || type == typeof(Uri) || !seen.Add(type))
        {
            return null;
        }
        if (type == typeof(object) || type == typeof(JsonElement) || type == typeof(JsonDocument) || typeof(JsonNode).IsAssignableFrom(type))
        {
            return type.Name;
        }
        if (type.IsArray)
        {
            return Opaque(type.GetElementType()!, seen);
        }
        if (type.IsGenericType && type.GetGenericArguments() is { Length: > 0 } arguments && typeof(System.Collections.IEnumerable).IsAssignableFrom(type))
        {
            return arguments.Select(a => Opaque(a, seen)).FirstOrDefault(o => o is not null);
        }
        // What the wire writes: public properties, and any member [JsonInclude] brings in, a field or a non-public property.
        const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        foreach (var member in type.GetMembers(all).Where(m => m is System.Reflection.PropertyInfo or System.Reflection.FieldInfo))
        {
            var included = member is System.Reflection.PropertyInfo { GetMethod.IsPublic: true } || member.IsDefined(typeof(System.Text.Json.Serialization.JsonIncludeAttribute), inherit: true);
            // Ignored only when always ignored: a condition (WhenWritingNull) still writes it with a value.
            var ignored = member.GetCustomAttributes(typeof(System.Text.Json.Serialization.JsonIgnoreAttribute), inherit: true)
                .OfType<System.Text.Json.Serialization.JsonIgnoreAttribute>().Any(i => i.Condition == System.Text.Json.Serialization.JsonIgnoreCondition.Always);
            if (!included || ignored)
            {
                continue;
            }
            if (member.IsDefined(typeof(System.Text.Json.Serialization.JsonExtensionDataAttribute), inherit: true))
            {
                return $"extension data ({member.Name})";
            }
            var memberType = member is System.Reflection.PropertyInfo property ? property.PropertyType : ((System.Reflection.FieldInfo)member).FieldType;
            if (Opaque(memberType, seen) is { } found)
            {
                return found;
            }
        }
        return null;
    }

    /// <summary>What a dropped send would have sent, as a log may show it: the record the action handed, its secrets replaced; never raw bytes.</summary>
    private static string DroppedBody(ProviderCall call)
    {
        if (call.Request.Body is not { } body)
        {
            return "no body";
        }
        // Another platform's shapes were written from its catalog, and one from an earlier Levee says nothing of what's secret or personal in them.
        if (call.Provider.Platform)
        {
            return "a body, not shown";
        }
        // Its marks read from the declared contract hold only where the record is that type, and every value in it its own
        // declared type: an override of a getter's a derived type marks would otherwise be written as the base's unmarked one.
        if (call.Request.TypedType is { } type && call.Request.Typed?.GetType() == type && LeveeJson.Closed(type, call.Provider.Wire))
        {
            // From the bytes as written, held to the record's contract: no getter of the record's runs again.
            try
            {
                var masked = LeveeJson.Mask(JsonNode.Parse(body.Bytes), type, call.Provider.Wire, personal: true, pruned: false);
                if (!masked.Unaccounted)
                {
                    Scrub(masked.Node);
                    return masked.Node?.ToJsonString() ?? "null";
                }
            }
            catch (JsonException)
            {
            }
        }
        return "a body, not shown";
    }

    /// <summary>
    /// The fixture's reservation, held across processes (two Hosts recording into one checkout), so one request is sent once
    /// and the other replays what it saved.
    /// </summary>
    private static async Task<IAsyncDisposable> ReserveAsync(string file, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        while (true)
        {
            try
            {
                return new FileStream(file + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException)
            {
                await Task.Delay(50, ct);
            }
        }
    }

    private static HttpResponseMessage Materialized(ProviderCall call, StandInAnswer answer, HttpRequestMessage request)
    {
        if (answer.Failure is { } failure)
        {
            return failure.Kind == VendorFailureKind.BadAnswer
                ? Answered(HttpStatusCode.OK, "{"u8.ToArray(), "application/json", null, request)
                : Answered(failure.Status, failure.Record is null ? null : JsonSerializer.SerializeToUtf8Bytes(failure.Record, failure.RecordType!, call.Provider.Wire),
                    failure.Record is null ? null : "application/json", failure.RetryAfter, request);
        }
        if (answer.Typed && answer.RecordType == typeof(Unit) && !call.Provider.Platform)
        {
            return Answered(answer.Status, null, null, null, request);
        }
        if (answer.RecordType is { } type)
        {
            return Answered(answer.Status, JsonSerializer.SerializeToUtf8Bytes(answer.Record, type, call.Provider.Wire), "application/json", null, request);
        }
        return Answered(answer.Status, answer.Bytes, answer.ContentType, null, request);
    }

    internal static HttpResponseMessage Answered(HttpStatusCode status, byte[]? body, string? contentType, TimeSpan? retryAfter, HttpRequestMessage request)
    {
        var response = new HttpResponseMessage(status) { RequestMessage = request, Content = new ByteArrayContent(body ?? []) };
        if (contentType is not null)
        {
            response.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        }
        if (retryAfter is { } wait)
        {
            response.Headers.RetryAfter = new RetryConditionHeaderValue(wait);
        }
        return response;
    }

    private static async Task<HttpResponseMessage?> ReplayAsync(string file, HttpRequestMessage request, CancellationToken ct)
    {
        if (!File.Exists(file))
        {
            return null;
        }
        await using var read = File.OpenRead(file);
        var saved = await JsonSerializer.DeserializeAsync<Recording>(read, RecordingJson, ct);
        return saved is null ? null : Answered((HttpStatusCode)saved.Status, Convert.FromBase64String(saved.Body), saved.ContentType,
            saved.RetryAfter is { } seconds ? TimeSpan.FromSeconds(seconds) : null, request);
    }

    private static async Task SaveAsync(string file, Recording recording, CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(file)!;
        Directory.CreateDirectory(directory);
        var root = Path.GetDirectoryName(Path.GetDirectoryName(directory)!)!;
        var ignore = Path.Combine(root, ".gitignore");
        if (!File.Exists(ignore))
        {
            await File.WriteAllTextAsync(ignore, "*\n", ct);
        }
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllBytesAsync(temporary, JsonSerializer.SerializeToUtf8Bytes(recording, RecordingJson), ct);
        File.Move(temporary, file, overwrite: true);
    }

    /// <summary>Where a request's answer is saved: under the provider and the action, by its <see cref="RequestDigest"/>.</summary>
    private string? RecordingFile(ProviderCall call) =>
        Recordings is null ? null : Path.Combine(Recordings, Safe(call.Provider.Name), Safe(call.Action.Name), Convert.ToHexStringLower(RequestDigest(call)) + ".json");

    /// <summary>
    /// What names a recorded request, hashed so none of it is kept, read from the request as it was frozen to be sent (never
    /// the action's record again, whose getters ran once): its method, its address as resolved, the headers its action sets,
    /// its connection, the key it's sent and its body as written, but its credential where that was placed and the values its
    /// body's record marks <c>[Secret]</c> (an assertion that rotates), so a new one finds the old. An <see cref="Acts.Once"/>
    /// marker's scope too, so two tenants' sends under one send id are two recordings.
    /// </summary>
    private static byte[] RequestDigest(ProviderCall call)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        // Each part length-prefixed, so no two requests' parts run together into one.
        void Part(ReadOnlySpan<byte> bytes)
        {
            Span<byte> length = stackalloc byte[sizeof(int)];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(length, bytes.Length);
            hash.AppendData(length);
            hash.AppendData(bytes);
        }
        void Text(string? text) => Part(text is null ? [0xFF] : Encoding.UTF8.GetBytes(text));
        Text(call.Provider.Name);
        Text(call.Action.Name);
        Text(call.Request.Method.Method);
        Text(Address(call.Request));
        Text(call.Request.Connection);
        Text(call.Request.Key?.Value ?? call.Request.Handed);
        Text(call.Action.Acts == Acts.Once ? AmbientOperation.Current?.Scope.Key : null);
        // By name, as HTTP compares them, each name's values in the order sent: what a vendor may answer by (its language, its version).
        var headers = call.Request.Headers.Select((h, at) => (Name: h.Key.ToLowerInvariant(), h.Value, At: at)).OrderBy(h => h.Name, StringComparer.Ordinal).ThenBy(h => h.At).ToList();
        Text(headers.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (var (name, value, _) in headers)
        {
            Text(name);
            Text(value);
        }
        if (call.Request.Body is not { } body)
        {
            Text(null);
            return hash.GetHashAndReset();
        }
        Text(body.ContentType ?? body.MediaType);
        Part(Unsecret(body, call.Request.TypedType, call.Provider.Wire));
        return hash.GetHashAndReset();
    }

    /// <summary>
    /// The HTTP request's target, resolved under the provider's base, as it leaves (no fragment, which never does): a path
    /// credential as its slot, as written, and a query credential, the pair its placement appended last, left out. Nothing of
    /// a header's credential is in it to leave out. A tenant's endpoint as resolved, which only this hash holds: what's shown
    /// of it (its origin alone) would make two endpoints one.
    /// </summary>
    internal static string Address(ProviderSnapshot request)
    {
        var address = (request.Endpoint is null ? request.Shown : request.Target).GetComponents(UriComponents.HttpRequestUrl, UriFormat.UriEscaped);
        if (request.Credential is { Place: CredentialPlace.Query } inQuery)
        {
            var placed = $"{Uri.EscapeDataString(inQuery.Single.Name)}={Uri.EscapeDataString(inQuery.Single.Value)}";
            var at = address.LastIndexOf(placed, StringComparison.Ordinal);
            if (at > 0 && address[at - 1] is '?' or '&' && at + placed.Length == address.Length)
            {
                return address[..(at - 1)];
            }
        }
        return address;
    }

    /// <summary>
    /// <paramref name="body"/>'s bytes as written, but each value its record (<paramref name="type"/>) marks <c>[Secret]</c>
    /// blanked where the wire wrote it, found by the record's contract on the wire's names: a JSON body's member at any depth,
    /// a form's field. A body that isn't one of those, or that names no record, as written. Never a guess by a member's name,
    /// which would make two requests one.
    /// </summary>
    private static byte[] Unsecret(ProviderBody body, Type? type, JsonSerializerOptions wire)
    {
        if (type is null)
        {
            return body.Bytes;
        }
        try
        {
            if (body.MediaType.Equals("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
            {
                // The record's contract says which of the form's names are secret: asked of its names alone, each blanked wherever it's sent.
                var fields = Encoding.UTF8.GetString(body.Bytes).Split('&', StringSplitOptions.RemoveEmptyEntries)
                    .Select(pair => (Pair: pair, Name: Uri.UnescapeDataString(pair.Split('=', 2)[0].Replace('+', ' ')))).ToList();
                var names = new JsonObject();
                foreach (var name in fields.Select(f => f.Name).Distinct(StringComparer.Ordinal))
                {
                    names[name] = "";
                }
                if (!LeveeJson.Mask(names, type, wire, personal: false, pruned: false).Marked)
                {
                    return body.Bytes;
                }
                var secret = names.Where(n => n.Value?.GetValue<string>().Length > 0).Select(n => n.Key).ToHashSet(StringComparer.Ordinal);
                return Encoding.UTF8.GetBytes(string.Join('&', fields.Select(f => secret.Contains(f.Name) ? $"{f.Pair.Split('=', 2)[0]}=" : f.Pair)));
            }
            var masked = LeveeJson.Mask(JsonNode.Parse(body.Bytes), type, wire, personal: false, pruned: false);
            return masked.Marked ? Encoding.UTF8.GetBytes(masked.Node?.ToJsonString() ?? "null") : body.Bytes;
        }
        catch (JsonException)
        {
            return body.Bytes;
        }
    }

    private static string Safe(string name) => string.Concat(name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' ? c : '_'));

    /// <summary>
    /// The address as a log may show it: under the provider's base, a credential's path slot as written, a credential's query
    /// part left out. Another platform's has no query, which is a subscription's input: a body, wherever it's sent.
    /// </summary>
    internal static string Shown(ProviderCall call)
    {
        var shown = call.Request.Base.MakeRelativeUri(call.Request.Shown).OriginalString;
        var at = shown.IndexOf('?', StringComparison.Ordinal);
        if (at >= 0 && call.Provider.Platform)
        {
            return shown[..at];
        }
        if (at < 0 || call.Request.Credential is not { } credential)
        {
            return shown;
        }
        var kept = shown[(at + 1)..].Split('&').Where(pair => !credential.Parts.Any(p => p.Name == Uri.UnescapeDataString(pair.Split('=', 2)[0])));
        return $"{shown[..at]}?{string.Join('&', kept)}".TrimEnd('?');
    }

    /// <summary>A JSON body with every member whose name says it may hold a credential replaced; anything not JSON, nothing.</summary>
    internal static byte[]? Redacted(byte[] json)
    {
        if (json.Length == 0)
        {
            return [];
        }
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
        Scrub(node);
        return Encoding.UTF8.GetBytes(node?.ToJsonString() ?? "null");
    }

    private static void Scrub(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject members:
                foreach (var name in members.Select(m => m.Key).ToList())
                {
                    if (CredentialLike().IsMatch(name))
                    {
                        members[name] = "(redacted)";
                    }
                    else
                    {
                        Scrub(members[name]);
                    }
                }
                break;
            case JsonArray items:
                foreach (var item in items)
                {
                    Scrub(item);
                }
                break;
        }
    }

    [GeneratedRegex("token|secret|password|passwd|key|authori[sz]ation|cookie|session|credential|assertion|signature|private", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CredentialLike();

    private static readonly JsonSerializerOptions RecordingJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private sealed record Recording(int Status, string? ContentType, double? RetryAfter, string Body);
}

/// <summary>
/// One attempt as Development meets it at the edge (<see cref="ProviderDev.BeginAsync"/>): answered inside the admitted send,
/// a recorded answer kept after it, and a recording's reservation let go as the edge's attempt ends.
/// </summary>
internal sealed class DevAttempt(ProviderDev dev, ProviderCall call, HttpRequestMessage request, string? file, IAsyncDisposable? reservation, HttpResponseMessage? replayed)
    : IAsyncDisposable
{
    public ProviderCall Call => call;

    public HttpRequestMessage Request => request;

    /// <summary>Where a recorded provider's answer to it is saved; null for any other.</summary>
    public string? File => file;

    /// <summary>What was saved for it already, answered in place of the vendor's.</summary>
    public HttpResponseMessage? Replayed => replayed;

    /// <summary>Whether the attempt is sent through to the vendor: a recorded provider's request nothing was saved for.</summary>
    public bool PassesThrough => dev.Way(call.Provider) == DevWay.Recorded && replayed is null;

    public Task<HttpResponseMessage> SendAsync(Func<CancellationToken, Task<HttpResponseMessage>> wire, CancellationToken ct) => dev.AnswerAsync(this, wire, ct);

    public Task<HttpResponseMessage> KeepAsync(HttpResponseMessage response, CancellationToken ct) => dev.KeepAsync(this, response, ct);

    public ValueTask DisposeAsync() => reservation?.DisposeAsync() ?? ValueTask.CompletedTask;
}

internal static partial class ProviderDevLog
{
    [LoggerMessage(EventId = 2601, Level = LogLevel.Information,
        Message = "{Provider} {Action} dropped in Development (Dev = DevUses.Drop): it would have sent {Method} {Path} with {Body}")]
    public static partial void Dropped(ILogger log, string provider, string action, string method, string path, string body);

    [LoggerMessage(EventId = 2602, Level = LogLevel.Warning, Message = "{Provider} {Action}'s answer wasn't recorded: {Why}")]
    public static partial void Unrecorded(ILogger log, string provider, string action, string why);
}

internal static class ProviderDevChecks
{
    public static readonly RunTimeCheck NoStandIn = new("Vendor calls",
        "{0} is answered by a stand-in in Development, and {1} has none{2}, nor anything recorded for this request. "
        + "Fix: declare one beside it, [StandIn(typeof({1}))] internal sealed class {1}StandIn : I{1}StandIn, a member per action; "
        + "or say what it uses instead, [Provider(\"{0}\", Dev = DevUses.Sandbox)] (Local, Off, Drop, or Real with Because = \"<why>\").");

    public static readonly RunTimeCheck NothingRecorded = new("Vendor calls",
        "{0} {1}'s stand-in answers what was recorded (Vendor.Recorded()), and nothing is recorded for this request. "
        + "Fix: record it once, with a development credential: dotnet levee dev --record {0}, then send it; or answer it in the stand-in, a value or a Vendor failure.");

    public static readonly RunTimeCheck StandInTwice = new("Vendor calls",
        "{0} has two classes for {1}: {2} and another. Fix: keep one; a second answer is a scenario of its own, [StandIn(typeof({0}), Scenario = \"<your-scenario>\")].");

    public static readonly RunTimeCheck NoAnswer = new("Vendor calls",
        "{0} {1} has no answer in {2}: either it's a delivery, answered by its capture, and none answered it, or it's another Levee platform's operation the stand-in doesn't answer. "
        + "Fix: map the delivery where its provider is registered, or answer the action in the stand-in.");

    public static readonly RunTimeCheck DropSdk = new("Vendor calls",
        "{0} {1} is sent through its vendor's SDK, and {0} is dropped in Development (Dev = DevUses.Drop): the SDK reads its answer itself, and no answer Levee makes up is one it's held to read as sent. "
        + "Fix: answer it with a stand-in, the SDK's answer as its vendor writes it (StandInAnswer.Body), or choose DevUses.Off or DevUses.Local.");

    public static readonly RunTimeCheck GrantStoodIn = new("Vendor calls",
        "{0} {1} is sent under a connection's OAuth grant, and Development answers {0} itself ({2}): the grant's token would be refreshed at the vendor first, "
        + "spending a real refresh token for a send that never leaves. Fix: say what it uses instead, [Provider(\"{0}\", Dev = DevUses.Sandbox)], "
        + "or DevUses.Real with Because = \"<why>\"; a test fakes its wire, services.AddLeveeVendorWire(\"{0}\").");

    public static readonly RunTimeCheck RealInSandbox = new("Vendor calls",
        "{0} {1} would reach the vendor itself (Dev = DevUses.Real), and the Host runs in the sandbox, where every provider is answered as in Development and nothing reaches a real vendor. "
        + "Fix: stand it in, [StandIn(typeof(<YourProvider>))], or point it at the vendor's test environment or an emulator, [Provider(\"{0}\", Dev = DevUses.Sandbox)] (or Local), "
        + "its settings in appsettings.Sandbox.json naming it.");

    public static readonly StartupCheck RealVendorInSandbox = new("Vendor calls",
        "{0} reaches the vendor itself (Dev = DevUses.Real), and the Host runs in the sandbox, where every provider is answered as in Development and nothing reaches a real vendor. "
        + "Fix: stand it in, [StandIn(typeof({1}))], or point it at the vendor's test environment or an emulator, [Provider(\"{0}\", Dev = DevUses.Sandbox)] (or Local), "
        + "its settings in appsettings.Sandbox.json naming it.");

    public static readonly StartupCheck CredentialInSandbox = new("Vendor calls",
        "{0} is stood in or captured in the sandbox, and {1} configured for it ({2}): a real credential has no place where nothing is sent to its vendor. "
        + "Fix: unset {3} in the sandbox's configuration (appsettings.Sandbox.json, its environment, its secret store); the registration stays, and Levee doesn't ask for the value there.");

    public static readonly StartupCheck OpaqueClientInSandbox = new("Vendor calls",
        "{0} is stood in or captured in the sandbox, and its client-credentials client is made by a projection of {1} Levee can't read ({2}), so whether a real client is configured for it can't be told. "
        + "Fix: name the client's members, AddLeveeClientCredentials<{1}, <YourKey>>(s => s.<TokenUrl>, k => k.ClientId, k => k.Secret), "
        + "the id and secret on a key record of {0}'s ([Settings(\"<Section>\", KeyOf = typeof(<YourProvider>))]), which Levee reads itself.");

    public static readonly StartupCheck SandboxHanded = new("Vendor calls",
        "The Host is handed {0} in the sandbox: a run's choices are Development's, made by dotnet levee dev for a Host it runs there. "
        + "Fix: unset " + DevProviders.Variable + " and " + DevProviders.RecordingsVariable + " in the sandbox's environment; a provider's way there is its declaration's (Dev =).");

    public static readonly StartupCheck OutsideDevelopment = new("Vendor calls",
        "The Host is handed {0} in {1}, outside Development: a provider would be answered by a stand-in, or not sent at all, where its vendor is meant. "
        + "Fix: unset " + DevProviders.Variable + " and " + DevProviders.RecordingsVariable + " in this environment; only dotnet levee dev sets them, for a Host it runs in Development.");

    public static readonly StartupCheck Unreadable = new("Vendor calls",
        "The Host is handed " + DevProviders.Variable + " as '{0}': {1}. Fix: unset it, and choose per run with dotnet levee dev --real|--off|--record <provider> and --scenario <provider>=<name>, which write it.");

    public static readonly StartupCheck UnknownScenario = new("Vendor calls",
        "The run chooses the scenario '{1}' for {0}, and {2} declares {3}. Fix: dotnet levee dev --scenario {0}=<one of those>, or declare it: [StandIn(typeof({2}), Scenario = \"{1}\")].");

    public static readonly StartupCheck StandInMissing = new("Vendor calls",
        "{0} is answered by a stand-in in Development (Dev = DevUses.StandIn), and {1} has none. "
        + "Fix: declare one beside it, [StandIn(typeof({1}))] internal sealed class {1}StandIn : I{1}StandIn, a member per action; or choose another way, Dev = DevUses.Sandbox (Local, Off, Drop, or Real with Because).");
}

/// <summary>
/// Development's and the sandbox's providers checked as the Host starts: the run's choices readable, its own and Development's
/// alone, a declared stand-in there, in the sandbox no real vendor and no credential of a provider it stands in for.
/// </summary>
internal sealed class ProviderDevAtStart : ILeveeStartCheck
{
    public static readonly ProviderDevAtStart Instance = new();

    public bool Gates => true;

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var dev = services.GetRequiredService<ProviderDev>();
        var problems = new List<string>();
        var variables = services.GetService<DevProviderVariables>()?.Read ?? Environment.GetEnvironmentVariable;
        // Each by its presence alone, read or not: the sandbox never parses them.
        var handed = new[] { DevProviders.Variable, DevProviders.RecordingsVariable }.Where(v => !string.IsNullOrEmpty(variables(v))).ToList();
        if (dev.Place != StandInPlace.Development && handed.Count > 0)
        {
            problems.Add(dev.Sandbox
                ? ProviderDevChecks.SandboxHanded.Format(string.Join(" and ", handed))
                : ProviderDevChecks.OutsideDevelopment.Format(string.Join(" and ", handed), services.GetService<IHostEnvironment>()?.EnvironmentName ?? "a process with no host environment"));
        }
        if (!dev.Active)
        {
            return Task.FromResult<IReadOnlyList<string>>(problems);
        }
        if (dev.Problem is { } unreadable)
        {
            problems.Add(ProviderDevChecks.Unreadable.Format(variables(DevProviders.Variable), unreadable));
            return Task.FromResult<IReadOnlyList<string>>(problems);
        }
        var standIns = services.GetServices<StandInRegistration>().ToList();
        var granted = services.GetService<IServiceProviderIsKeyedService>();
        foreach (var provider in services.GetServices<ProviderRegistration>().Where(p => p.Owner is null))
        {
            var own = standIns.Where(s => s.Client == provider.Client).ToList();
            var scenario = dev.Run?.Scenarios.GetValueOrDefault(provider.Name);
            if (scenario is not null && !own.Any(s => s.Scenario == scenario))
            {
                var known = own.Where(s => s.Scenario is not null).Select(s => $"'{s.Scenario}'").ToList();
                problems.Add(ProviderDevChecks.UnknownScenario.Format(provider.Name, scenario, provider.Client.Name, known.Count == 0 ? "none" : string.Join(", ", known)));
            }
            if (granted?.IsKeyedService(typeof(ProviderGrants), provider.ClientName) == true && (dev.InProcess(provider) || dev.Captures(provider)))
            {
                problems.Add(ProviderDevChecks.GrantStoodIn.Format(provider.Name, "(every action)", $"DevUses.{dev.Way(provider)}"));
            }
            if (dev.Way(provider) == DevWay.StandIn && provider.NeedsStandIn && !own.Any(s => s.Scenario is null) && scenario is null)
            {
                problems.Add(ProviderDevChecks.StandInMissing.Format(provider.Name, provider.Client.Name));
            }
            if (dev.Sandbox && provider.Dev == DevUses.Real && !services.GetServices<FakedWire>().Any(f => f.Provider == provider.Name))
            {
                problems.Add(ProviderDevChecks.RealVendorInSandbox.Format(provider.Name, provider.Client.Name));
            }
            if (dev.Captures(provider))
            {
                problems.AddRange(SandboxCredentials.Problems(services, provider));
            }
        }
        return Task.FromResult<IReadOnlyList<string>>(problems);
    }
}
