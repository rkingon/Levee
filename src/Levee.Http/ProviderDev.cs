using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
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
}

/// <summary>A provider whose wire a test fakes (<c>AddLeveeVendorWire</c>): nothing of Development's meets its sends.</summary>
internal sealed record FakedWire(string Provider);

/// <summary>The variables a test hands in place of the process's (<see cref="DevProviders"/>).</summary>
internal sealed record DevProviderVariables(Func<string, string?> Read);

/// <summary>
/// One provider's way by configuration, outside Development and Production: <c>Levee:Providers:&lt;name&gt;:Uses</c>
/// (<c>StandIn</c>, <c>Real</c>, <c>Off</c> or <c>Drop</c>; unset, <c>Real</c>) and the <c>Scenario</c> its stand-in answers by.
/// </summary>
internal sealed record ConfiguredProvider(string Name, string? Uses, string? Scenario)
{
    /// <summary>Its way, or null where <see cref="Uses"/> names none, which refuses the start.</summary>
    public DevWay? Way => Uses switch
    {
        null => DevWay.Vendor,
        _ when string.Equals(Uses, "StandIn", StringComparison.OrdinalIgnoreCase) => DevWay.StandIn,
        _ when string.Equals(Uses, "Real", StringComparison.OrdinalIgnoreCase) => DevWay.Vendor,
        _ when string.Equals(Uses, "Off", StringComparison.OrdinalIgnoreCase) => DevWay.Off,
        _ when string.Equals(Uses, "Drop", StringComparison.OrdinalIgnoreCase) => DevWay.Drop,
        _ => null,
    };
}

/// <summary>Every provider's way by configuration (<c>Levee:Providers</c>), by name as configuration reads keys: case aside.</summary>
internal sealed class ConfiguredProviders(IReadOnlyDictionary<string, ConfiguredProvider> all)
{
    public const string Section = "Levee:Providers";

    public static readonly ConfiguredProviders None = new(new Dictionary<string, ConfiguredProvider>());

    public IReadOnlyDictionary<string, ConfiguredProvider> All => all;

    public ConfiguredProvider? Of(string name) => all.GetValueOrDefault(name);

    public static ConfiguredProviders Read(IConfiguration? configuration) =>
        configuration is null ? None
        : new(configuration.GetSection(Section).GetChildren().ToDictionary(c => c.Key,
            c => new ConfiguredProvider(c.Key, Text(c["Uses"]), Text(c["Scenario"])), StringComparer.OrdinalIgnoreCase));

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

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
/// Where a Host answers providers in their vendors' place: Development, by each provider's declaration and the run's
/// choices; an environment that's neither Development nor Production (a staging), by each provider's configuration
/// (<c>Levee:Providers:&lt;name&gt;:Uses</c>); anywhere else (Production, a container with no host environment), nowhere.
/// </summary>
internal enum StandInPlace
{
    None,
    Development,
    Configured,
}

/// <summary>
/// What a provider's sends reach in Development, by the run's choice (<see cref="DevProviders"/>) or the provider's
/// declaration (<see cref="ProviderAttribute.Dev"/>), and outside Development and Production by its configuration
/// (<see cref="ConfiguredProviders"/>): answered at the transport's edge, after every hold of Levee's, so the pipeline above
/// it runs as it does for the vendor. In Production, and for a provider a test fakes, nothing of it meets a send.
/// </summary>
internal sealed partial class ProviderDev
{
    private readonly IServiceProvider _services;
    private readonly Dictionary<string, ProviderRegistration> _providers;
    private readonly HashSet<string> _faked;
    private readonly List<StandInRegistration> _standIns;
    private readonly ILogger _log;
    private readonly Lazy<IReadOnlyList<IProviderDevWire>> _answerers;

    public ProviderDev(IServiceProvider services)
    {
        _services = services;
        var variables = services.GetService<DevProviderVariables>()?.Read ?? Environment.GetEnvironmentVariable;
        Place = PlaceOf(services);
        // The run's choices are Development's alone; anywhere else a Host handed them refuses to start, never reading them.
        if (Place == StandInPlace.Development)
        {
            (Run, Problem) = DevProviders.Parse(variables(DevProviders.Variable));
            Recordings = variables(DevProviders.RecordingsVariable) is { Length: > 0 } recordings ? recordings : null;
        }
        Configured = Place == StandInPlace.Configured ? ConfiguredProviders.Read(services.GetService<IConfiguration>()) : ConfiguredProviders.None;
        _providers = services.GetServices<ProviderRegistration>().GroupBy(p => p.Name).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        _faked = [.. services.GetServices<FakedWire>().Select(f => f.Provider)];
        _standIns = [.. services.GetServices<StandInRegistration>()];
        _log = services.GetService<ILoggerFactory>()?.CreateLogger("Levee.Http") ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        _answerers = new(() => [.. services.GetServices<IProviderDevWire>()]);
    }

    /// <summary>Whether the container's host environment is Development: none (a bare collection, a unit test's) isn't.</summary>
    public static bool IsDevelopment(IServiceProvider services) =>
        services.GetService<IHostEnvironment>()?.EnvironmentName is { } name && string.Equals(name, Environments.Development, StringComparison.OrdinalIgnoreCase);

    /// <summary>Where the container's Host stands: by its environment, Development, Production (none) or any other (configured).</summary>
    public static StandInPlace PlaceOf(IServiceProvider services) =>
        services.GetService<IHostEnvironment>()?.EnvironmentName is not { } name ? StandInPlace.None
        : string.Equals(name, Environments.Development, StringComparison.OrdinalIgnoreCase) ? StandInPlace.Development
        : string.Equals(name, Environments.Production, StringComparison.OrdinalIgnoreCase) ? StandInPlace.None
        : StandInPlace.Configured;

    public StandInPlace Place { get; }

    public bool Active => Place != StandInPlace.None;

    /// <summary>Each provider's way by configuration, read only outside Development and Production.</summary>
    public ConfiguredProviders Configured { get; }

    /// <summary>The run's choices, or null where the variable can't be read (<see cref="Problem"/>), which refuses the start.</summary>
    public DevProviders? Run { get; }

    public string? Problem { get; }

    public string? Recordings { get; }

    /// <summary>
    /// The way <paramref name="provider"/> is answered: outside Development, its configuration's; in Development, the run's
    /// choice, else its declaration, else (declared nothing) the stand-in where it has one.
    /// </summary>
    public DevWay Way(ProviderRegistration provider)
    {
        if (Place == StandInPlace.Configured)
        {
            return Configured.Of(provider.Name)?.Way ?? DevWay.Vendor;
        }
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

    /// <summary>
    /// Whether Development meets <paramref name="provider"/>'s sends at the edge. A token endpoint's never: its provider,
    /// answered itself, has no token, and its transport refuses what would reach it.
    /// </summary>
    public bool Answers(ProviderRegistration provider) =>
        Active && !_faked.Contains(provider.Name) && provider.Owner is null && Way(provider) != DevWay.Vendor;

    /// <summary>The scenario <paramref name="provider"/>'s stand-in answers by: the run's in Development, its configuration's elsewhere; null, its default.</summary>
    public string? Scenario(ProviderRegistration provider) =>
        Place == StandInPlace.Configured ? Configured.Of(provider.Name)?.Scenario : Run?.Scenarios.GetValueOrDefault(provider.Name);

    /// <summary>
    /// Where an answer to <paramref name="provider"/> comes from, as a kept answer is keyed by it: the vendor; a test's wire,
    /// which fakes it; or what Development answers in its place, by its way and its scenario. One never answers for another.
    /// </summary>
    public string Source(ProviderRegistration provider) =>
        _faked.Contains(provider.Name) ? "faked"
        : Answers(provider) ? $"dev:{Way(provider)}:{Scenario(provider) ?? ""}"
        : "vendor";

    /// <summary>
    /// Whether Development answers <paramref name="provider"/> itself, sending nothing to the vendor: a token endpoint where
    /// its provider is, which then has none.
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
        return Way(provider) is DevWay.StandIn or DevWay.Off or DevWay.Drop;
    }

    /// <summary>Asked once per call before anything is claimed, recorded or sent: what answers a delivery may refuse it here.</summary>
    public void Hold(ProviderRegistration provider, ProviderAction action, object? body, bool sdk)
    {
        if (!Answers(provider) || Way(provider) is not (DevWay.StandIn or DevWay.Drop))
        {
            return;
        }
        // An SDK reads its answer itself: an empty 200 is no answer it can be held to read as sent.
        if (sdk && Way(provider) == DevWay.Drop)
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
                call.StoodIn("what was recorded");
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
            call.DevDisposition = DevDisposition.Refused;
            call.StoodIn("Off, as the vendor down");
            return Answered(HttpStatusCode.ServiceUnavailable, null, null, null, request);
        }
        foreach (var answerer in _answerers.Value)
        {
            if (await answerer.AnswerAsync(new DevWireCall(call, request), ct) is { } delivered)
            {
                call.DevDisposition = DevDisposition.Captured;
                call.StoodIn("its delivery's capture");
                return delivered;
            }
        }
        if (way == DevWay.Drop)
        {
            call.DevDisposition = DevDisposition.Captured;
            call.StoodIn("Drop");
            // Outside Development its line carries nothing of the send, as a captured delivery's doesn't.
            if (Place == StandInPlace.Configured)
            {
                ProviderDevLog.DroppedByConfiguration(_log, call.Provider.Name, call.Action.Name);
            }
            else if (_log.IsEnabled(LogLevel.Information))
            {
                var (path, sent) = (Shown(call), DroppedBody(call));
                ProviderDevLog.Dropped(_log, call.Provider.Name, call.Action.Name, call.Request.Method.Method, path, sent);
            }
            var dropped = Answered(HttpStatusCode.OK, null, null, null, request);
            call.Dropped = dropped;
            return dropped;
        }
        var scenario = Scenario(call.Provider);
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
                call.StoodIn("what was recorded");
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
        call.StoodIn(scenario is null ? "its stand-in" : $"its stand-in's scenario '{scenario}'");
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
    internal static string DroppedBody(ProviderCall call)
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

    [LoggerMessage(EventId = 2603, Level = LogLevel.Information, Message = "{Provider} {Action} dropped, never sent (Levee:Providers:{Provider}:Uses = Drop)")]
    public static partial void DroppedByConfiguration(ILogger log, string provider, string action);

    [LoggerMessage(EventId = 2604, Level = LogLevel.Information,
        Message = "{Provider} {Action} captured, never sent, as Levee answers {Provider} itself here (Levee:Providers:{Provider}:Uses)")]
    public static partial void CapturedByConfiguration(ILogger log, string provider, string action);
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

    public static readonly StartupCheck UsesUnknown = new("Vendor calls",
        "Levee:Providers:{0}:Uses is '{1}', which isn't a way a provider is answered. "
        + "Fix: set it to StandIn (its stand-in), Off (every attempt answered as the vendor down), Drop (every action answered as sent, nothing sent) or Real (its vendor, as when it's unset).");

    public static readonly StartupCheck ProviderUnconfigurable = new("Vendor calls",
        "The configuration names Levee:Providers:{0}, and the Host registers no provider named {0} ({1}). "
        + "Fix: name the provider as its declaration does, [Provider(\"<name>\")], or remove the section.");

    public static readonly StartupCheck ProviderNamedTwice = new("Vendor calls",
        "Levee:Providers:{0} names {1}, whose names differ only by case, and configuration reads its keys case aside. "
        + "Fix: name the providers apart, [Provider(\"<name>\")], so each has a section of its own.");

    public static readonly StartupCheck ConfiguredDropAnswers = new("Vendor calls",
        "Levee:Providers:{0}:Uses is Drop, and {1}.{2} answers {3}: a dropped send is answered as sent, with nothing for the action's read to take. "
        + "Fix: set Uses to StandIn, Off or Real; Drop is for a provider none of whose actions answers anything (a beacon, a pixel).");

    public static readonly StartupCheck ScenarioWithoutStandIn = new("Vendor calls",
        "Levee:Providers:{0}:Scenario is '{1}', and {0} isn't answered by its stand-in (Uses is {2}): a scenario is a stand-in's. "
        + "Fix: set Levee:Providers:{0}:Uses to StandIn, or remove its Scenario.");

    public static readonly StartupCheck ConfiguredScenarioUnknown = new("Vendor calls",
        "Levee:Providers:{0}:Scenario is '{1}', and {2} declares {3}. "
        + "Fix: name one of those, or declare it beside the provider: [StandIn(typeof({2}), Scenario = \"{1}\")].");

    public static readonly StartupCheck ConfiguredStandInMissing = new("Vendor calls",
        "Levee:Providers:{0}:Uses is StandIn, and {1} has no stand-in. "
        + "Fix: declare one beside it, [StandIn(typeof({1}))] internal sealed class {1}StandIn : I{1}StandIn, a member per action; or set Uses to Real, Off or Drop.");

    public static readonly StartupCheck StoodInInProduction = new("Vendor calls",
        "The Host runs in Production, and its configuration sets a provider's way:{0}\nIn Production every provider reaches its vendor. "
        + "Fix: remove each from Production's configuration; a provider is answered by Levee itself only in an environment that's neither Development nor Production (a staging).");

    public static readonly StartupCheck CredentialStoodIn = new("Vendor calls",
        "{0} is answered by Levee itself here (Levee:Providers:{0}:Uses is {1}), and {2} configured for it ({3}): a credential has no place where nothing is sent to its vendor. "
        + "Fix: unset {4} in this environment's configuration; or, where {0} is meant to reach its vendor, set Levee:Providers:{0}:Uses to Real.");

    public static readonly StartupCheck OpaqueClientStoodIn = new("Vendor calls",
        "{0} is answered by Levee itself here (Levee:Providers:{0}:Uses is {1}), and its client-credentials client is made by a projection of {2} Levee can't read ({3}), "
        + "so whether a client is configured for it can't be told. Fix: name the client's members, AddLeveeClientCredentials<{2}, YourKey>(s => s.TokenUrl, k => k.ClientId, k => k.Secret), "
        + "its id and secret on a key record of the provider's ([Settings(\"<Section>\", KeyOf = typeof(<YourProvider>))]), which Levee reads itself.");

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
/// The providers' ways checked as the Host starts: in Production, none answered by Levee; in Development, the run's choices
/// readable and its own, a declared stand-in there; elsewhere no run's choices; outside Development and Production, each
/// configured provider's way, scenario and stand-in, and no credential of one Levee answers itself, then one line naming
/// what Levee answers.
/// </summary>
internal sealed partial class ProviderDevAtStart : ILeveeStartCheck
{
    public static readonly ProviderDevAtStart Instance = new();

    public bool Gates => true;

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        // Alone, as the settings' check names them: what's checked after rests on the ways.
        if (Ways(services) is { Count: > 0 } refused)
        {
            return Task.FromResult(refused);
        }
        var dev = services.GetRequiredService<ProviderDev>();
        var problems = new List<string>();
        var variables = services.GetService<DevProviderVariables>()?.Read ?? Environment.GetEnvironmentVariable;
        var handed = new[] { DevProviders.Variable, DevProviders.RecordingsVariable }.Where(v => !string.IsNullOrEmpty(variables(v))).ToList();
        if (dev.Place != StandInPlace.Development && handed.Count > 0)
        {
            problems.Add(ProviderDevChecks.OutsideDevelopment.Format(string.Join(" and ", handed),
                services.GetService<IHostEnvironment>()?.EnvironmentName ?? "a process with no host environment"));
        }
        if (!dev.Active)
        {
            if (problems.Count == 0 && IsProduction(services))
            {
                var log = Log(services);
                LogAnsweringNone(log);
            }
            return Task.FromResult<IReadOnlyList<string>>(problems);
        }
        if (dev.Problem is { } unreadable)
        {
            problems.Add(ProviderDevChecks.Unreadable.Format(variables(DevProviders.Variable), unreadable));
            return Task.FromResult<IReadOnlyList<string>>(problems);
        }
        var providers = services.GetServices<ProviderRegistration>().Where(p => p.Owner is null).ToList();
        var standIns = services.GetServices<StandInRegistration>().ToList();
        foreach (var provider in providers)
        {
            var own = standIns.Where(s => s.Client == provider.Client).ToList();
            if (dev.Place == StandInPlace.Development)
            {
                if (dev.Run!.Scenarios.TryGetValue(provider.Name, out var scenario) && !own.Any(s => s.Scenario == scenario))
                {
                    problems.Add(ProviderDevChecks.UnknownScenario.Format(provider.Name, scenario, provider.Client.Name, Known(own)));
                }
                if (dev.Way(provider) == DevWay.StandIn && provider.NeedsStandIn && !own.Any(s => s.Scenario is null) && !dev.Run.Scenarios.ContainsKey(provider.Name))
                {
                    problems.Add(ProviderDevChecks.StandInMissing.Format(provider.Name, provider.Client.Name));
                }
            }
            else if (dev.InProcess(provider) && dev.Configured.Of(provider.Name) is { Uses: { } uses })
            {
                problems.AddRange(StoodInCredentials.Problems(services, provider, uses));
            }
            if (dev.InProcess(provider) && services.GetService<IServiceProviderIsKeyedService>()?.IsKeyedService(typeof(ProviderGrants), provider.ClientName) == true)
            {
                problems.Add(ProviderDevChecks.GrantStoodIn.Format(provider.Name, "(every action)", $"DevUses.{dev.Way(provider)}"));
            }
        }
        if (dev.Place == StandInPlace.Configured && problems.Count == 0)
        {
            var log = Log(services);
            var answered = providers.Where(dev.InProcess).OrderBy(p => p.Name, StringComparer.Ordinal)
                .Select(p => $"{p.Name} ({dev.Way(p)}{(dev.Scenario(p) is { } scenario ? $", scenario '{scenario}'" : "")})").ToList();
            if (answered.Count > 0)
            {
                var named = string.Join(", ", answered);
                LogAnswering(log, named);
            }
            else
            {
                LogAnsweringNone(log);
            }
        }
        return Task.FromResult<IReadOnlyList<string>>(problems);
    }

    /// <summary>
    /// What refuses the providers' ways by configuration, before any setting is checked, since which keys are needed rests on
    /// them: in Production, any way configured, alone; outside Development, each configured provider's name, way, scenario
    /// and stand-in.
    /// </summary>
    public static IReadOnlyList<string> Ways(IServiceProvider services)
    {
        if (IsProduction(services))
        {
            var set = ConfiguredProviders.Read(services.GetService<IConfiguration>()).All.Values.OrderBy(c => c.Name, StringComparer.Ordinal)
                .SelectMany(c => new[]
                {
                    c.Way == DevWay.Vendor ? null : $"Levee:Providers:{c.Name}:Uses = {c.Uses}",
                    c.Scenario is { } scenario ? $"Levee:Providers:{c.Name}:Scenario = {scenario}" : null,
                })
                .OfType<string>().ToList();
            return set.Count > 0 ? [ProviderDevChecks.StoodInInProduction.Format(string.Concat(set.Select(line => "\n  " + line)))] : [];
        }
        return services.GetService<ProviderDev>() is { Place: StandInPlace.Configured } dev
            ? [.. Configured(dev, [.. services.GetServices<ProviderRegistration>().Where(p => p.Owner is null)], services.GetServices<StandInRegistration>().ToList())]
            : [];
    }

    private static bool IsProduction(IServiceProvider services) =>
        services.GetService<IHostEnvironment>()?.EnvironmentName is { } name && string.Equals(name, Environments.Production, StringComparison.OrdinalIgnoreCase);

    private static ILogger Log(IServiceProvider services) =>
        services.GetService<ILoggerFactory>()?.CreateLogger("Levee.Http") ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    /// <summary>An action of <paramref name="client"/>'s that answers something (a <c>Result&lt;T&gt;</c> of anything but <c>Unit</c>), as LEVEE206 reads a declared Drop.</summary>
    private static (string Action, string Answer)? Answering(Type client)
    {
        const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
            | System.Reflection.BindingFlags.DeclaredOnly;
        foreach (var method in client.GetMethods(all).Where(m => m.IsDefined(typeof(ProviderActionAttribute), inherit: false)))
        {
            if (method.ReturnType is { IsGenericType: true } task && (task.GetGenericTypeDefinition() == typeof(Task<>) || task.GetGenericTypeDefinition() == typeof(ValueTask<>))
                && task.GetGenericArguments()[0] is { IsGenericType: true } result && result.GetGenericTypeDefinition() == typeof(Result<>)
                && result.GetGenericArguments()[0] is var answer && answer != typeof(Unit))
            {
                return (method.Name, answer.Name);
            }
        }
        return null;
    }

    private static string Known(List<StandInRegistration> own) =>
        own.Where(s => s.Scenario is not null).Select(s => $"'{s.Scenario}'").ToList() is { Count: > 0 } known ? string.Join(", ", known) : "none";

    /// <summary>Outside Development and Production: each configured provider registered, and its way and scenario one it has.</summary>
    private static IEnumerable<string> Configured(ProviderDev dev, List<ProviderRegistration> providers, List<StandInRegistration> standIns)
    {
        foreach (var configured in dev.Configured.All.Values.OrderBy(c => c.Name, StringComparer.Ordinal))
        {
            var named = providers.Where(p => string.Equals(p.Name, configured.Name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (named.Count > 1)
            {
                yield return ProviderDevChecks.ProviderNamedTwice.Format(configured.Name, string.Join(" and ", named.Select(p => p.Name).Order(StringComparer.Ordinal)));
                continue;
            }
            if (named is not [var provider])
            {
                yield return ProviderDevChecks.ProviderUnconfigurable.Format(configured.Name,
                    providers.Count == 0 ? "it registers none" : string.Join(", ", providers.Select(p => p.Name).Order(StringComparer.Ordinal)));
                continue;
            }
            if (configured.Way is not { } way)
            {
                yield return ProviderDevChecks.UsesUnknown.Format(configured.Name, configured.Uses);
                continue;
            }
            if (way == DevWay.Drop && Answering(provider.Client) is { } answering)
            {
                yield return ProviderDevChecks.ConfiguredDropAnswers.Format(configured.Name, provider.Client.Name, answering.Action, answering.Answer);
            }
            var own = standIns.Where(s => s.Client == provider.Client).ToList();
            if (configured.Scenario is { } scenario)
            {
                if (way != DevWay.StandIn)
                {
                    yield return ProviderDevChecks.ScenarioWithoutStandIn.Format(configured.Name, scenario, configured.Uses ?? "unset, Real");
                }
                else if (!own.Any(s => s.Scenario == scenario))
                {
                    yield return ProviderDevChecks.ConfiguredScenarioUnknown.Format(configured.Name, scenario, provider.Client.Name, Known(own));
                }
            }
            else if (way == DevWay.StandIn && !provider.AllDelivered && !own.Any(s => s.Scenario is null))
            {
                yield return ProviderDevChecks.ConfiguredStandInMissing.Format(configured.Name, provider.Client.Name);
            }
        }
    }

    [LoggerMessage(EventId = 2605, Level = LogLevel.Information,
        Message = "Levee answers these providers itself here (Levee:Providers): {Answered}; every other provider reaches its vendor")]
    private static partial void LogAnswering(ILogger log, string answered);

    [LoggerMessage(EventId = 2606, Level = LogLevel.Information, Message = "Levee answers no provider itself here (Levee:Providers): every provider reaches its vendor")]
    private static partial void LogAnsweringNone(ILogger log);
}
