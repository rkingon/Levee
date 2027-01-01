using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.Http;

/// <summary>
/// The declared deliveries' answerer under dev's wire (<see cref="IProviderDevWire"/>): each send of an action marked
/// <see cref="DeliversAttribute"/> answered with its mapping's answer and offered to the dev sink as a <see cref="DevSend"/>,
/// never handed to the network. Below the provider's pipeline, so its timeouts, retries, once marker (a 2xx at the wire
/// lands it), billed records and logs run as they would against the vendor. A provider let through never reaches it.
/// </summary>
internal sealed partial class DevDeliveries(IEnumerable<DeliveredActions> declared, IEnumerable<DeliveryMapping> mappings, IServiceProvider services,
    TimeProvider time, ILogger<DevDeliveries> log) : IProviderDevWire
{
    internal const int Remembered = 1000;

    // The logical call's capture, made in Hold and read by each of its attempts at the edge: each call's its own, however
    // many share a body.
    private static readonly AsyncLocal<Prepared?> Preparing = new();

    private readonly Dictionary<Type, DeliveredActions> _declared = declared.GroupBy(d => d.Client).ToDictionary(g => g.Key, g => g.First());
    private readonly Dictionary<(Type, string), DeliveryMapping> _mappings = mappings.ToDictionary(m => (m.Client, m.Method));
    private readonly Lazy<DevSink?> _sink = new(services.GetService<DevSink>);
    private readonly Lazy<ProviderDev?> _dev = new(services.GetService<ProviderDev>);
    private readonly Lazy<CodeBearingOperations> _codes = new(() => new CodeBearingOperations(services.GetServices<CodeBearingOperation>()));
    private readonly Captures _captured = new(Remembered);
    private readonly ConcurrentDictionary<string, bool> _unrecorded = new(StringComparer.Ordinal);

    /// <summary>What one send's capture showed and answered, made from its body before anything of the call is claimed or recorded.</summary>
    private sealed record Prepared(string Provider, string Action, DeliveredAction Declared, DevDelivery Delivery, object? Answer);

    public void Hold(ProviderRegistration provider, ProviderAction action, object? body, bool sdk)
    {
        if (Declared(provider, action) is not { } delivered)
        {
            return;
        }
        try
        {
            Preparing.Value = Prepare(provider, action, delivered, body, sdk);
        }
        catch (InvalidOperationException)
        {
            DevProviderSteps.Refused(provider, action);
            throw;
        }
    }

    public async ValueTask<HttpResponseMessage?> AnswerAsync(DevWireCall wire, CancellationToken ct)
    {
        var call = wire.Call;
        if (Declared(call.Provider, call.Action) is not { } delivered)
        {
            return null;
        }
        var prepared = PreparedFor(wire, delivered);
        if (_dev.Value is { Sandbox: true, Store: { } store })
        {
            var written = prepared.Answer is null ? null : JsonSerializer.SerializeToUtf8Bytes(prepared.Answer, call.Provider.Wire);
            var kept = await CaptureAsync(store, call, prepared, refused: false, written, ct);
            return kept is null ? wire.Answer() : wire.Written(kept);
        }
        var (identity, keyed) = Identity(call);
        var (id, answer, first) = _captured.Take(identity, keyed, prepared.Answer);
        var response = answer is null ? wire.Answer() : wire.Answer(answer);
        if (first)
        {
            Offer(call, prepared, id);
        }
        return response;
    }

    public async ValueTask RefusedAsync(DevWireCall wire, CancellationToken ct)
    {
        var call = wire.Call;
        if (_dev.Value is { Sandbox: true, Store: { } store } && Declared(call.Provider, call.Action) is { } delivered)
        {
            await CaptureAsync(store, call, PreparedFor(wire, delivered), refused: true, null, ct);
        }
    }

    // Hold prepares every call: one unprepared here is made the same way, still before anything leaves.
    private Prepared PreparedFor(DevWireCall wire, DeliveredAction delivered) =>
        Preparing.Value is { } made && made.Provider == wire.Call.Provider.Name && made.Action == wire.Call.Action.Name
            ? made
            : Prepare(wire.Call.Provider, wire.Call.Action, delivered, wire.Body, sdk: false);

    /// <summary>
    /// The sandbox's capture, on every attempt, under an id every attempt of the send shares: kept once, the first answer
    /// kept answering each, and answered only once kept. A store that fails fails the attempt as the wire's failure would, so
    /// it's sent again, and nothing is answered that wasn't kept.
    /// </summary>
    private async Task<byte[]?> CaptureAsync(IStandInStore store, ProviderCall call, Prepared prepared, bool refused, byte[]? answer, CancellationToken ct)
    {
        var (identity, _) = Identity(call);
        try
        {
            return await store.CaptureAsync(new CapturedDelivery(Send(call, prepared, Captures.Keyed(identity)), refused, answer), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw new HttpRequestException($"{call.Provider.Name} {call.Action.Name} couldn't be captured in the sandbox's store ({e.GetType().Name}).", e);
        }
    }

    private DeliveredAction? Declared(ProviderRegistration provider, ProviderAction action) =>
        _declared.TryGetValue(provider.Client, out var actions) && actions.ByAction.TryGetValue(action.Name, out var delivered) ? delivered : null;

    private Prepared Prepare(ProviderRegistration provider, ProviderAction action, DeliveredAction delivered, object? body, bool sdk)
    {
        if (!_mappings.TryGetValue((provider.Client, delivered.Method), out var mapping))
        {
            throw new InvalidOperationException(DeliveryChecks.Unmapped.Format(provider.Name, action.Name, provider.Client.Name, delivered.Method));
        }
        if (sdk)
        {
            throw new InvalidOperationException(DeliveryChecks.SdkUnsupported.Format(provider.Name, action.Name));
        }
        if (body is null || !mapping.Body.IsInstanceOfType(body))
        {
            throw new InvalidOperationException(DeliveryChecks.BodyUnmatched.Format(provider.Name, action.Name, mapping.Body.Name,
                body is null ? "no body" : $"a {body.GetType().Name}", provider.Client.Name, delivered.Method));
        }
        DevDelivery delivery;
        object? answer;
        try
        {
            delivery = mapping.Deliver(body);
            answer = mapping.Answer?.Invoke(body);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new InvalidOperationException(DeliveryChecks.MappingFailed.Format(provider.Name, action.Name, e.GetType().Name), e);
        }
        if (delivery is null || (!delivery.To.Any(t => !string.IsNullOrWhiteSpace(t)) && !provider.Endpoint))
        {
            throw new InvalidOperationException(DeliveryChecks.NoRecipient.Format(provider.Name, action.Name, "no"));
        }
        return new Prepared(provider.Name, action.Name, delivered, delivery, answer);
    }

    /// <summary>
    /// What makes two attempts one delivery: a keyed action's vendor key, the same for every run of one send and different
    /// in each scope, as the vendor would hold it, and for a tenant's endpoint the row it's on, each endpoint its own vendor
    /// (one event's id is every subscribed endpoint's key); any other action's call, whose retries are of one send.
    /// </summary>
    private static (string Identity, bool Keyed) Identity(ProviderCall call) =>
        call.Action.Acts == Acts.ByKey && call.Request.Key is { Value: var key }
            ? ($"{call.Provider.Name}\n{call.Action.Name}\nkey\n{key}{(call.Request.Endpoint?.Slot is { } row ? "\nendpoint\n" + string.Join("\n", row.Purposes) : "")}", true)
            : ($"{call.Provider.Name}\n{call.Action.Name}\ncall\n{call.Id}", false);

    private void Offer(ProviderCall call, Prepared prepared, string id)
    {
        if (_sink.Value is not { } sink)
        {
            if (_unrecorded.TryAdd($"{call.Provider.Name} {call.Action.Name}", true))
            {
                LogUnrecorded(log, call.Provider.Name, call.Action.Name);
            }
            return;
        }
        sink.Offer(Send(call, prepared, id));
    }

    private DevSend Send(ProviderCall call, Prepared prepared, string id)
    {
        var delivery = prepared.Delivery;
        List<string> to = [.. delivery.To];
        // A tenant's endpoint is who it's delivered to: its origin, never the path or query its row seals.
        if (call.Request.Endpoint is { Origin: var origin })
        {
            to.Add(origin);
        }
        var codeBearing = delivery.CodeBearing || Bears(AmbientOperation.Current);
        return new DevSend(id, DevCapture.Current?.CallId ?? DevShapes.NewId(), Channel(prepared.Declared.Channel), call.Provider.Name, call.Action.Name,
            [.. to.Where(t => !string.IsNullOrWhiteSpace(t)).Take(DevShapes.Recipients)], delivery.Subject, delivery.Text, delivery.Html, time.GetUtcNow(), codeBearing);
    }

    /// <summary>
    /// Whether <paramref name="call"/> runs for an operation that sends a code: its own, or any it's part of, however many sends
    /// up, so a code the sending operation hands to an operation of its own to deliver is still one.
    /// </summary>
    private bool Bears(ICallContext? call)
    {
        for (var running = call; running is not null; running = (running as OperationContext)?.PartOf)
        {
            if (_codes.Value.Bears(running.Descriptor.InputType))
            {
                return true;
            }
        }
        return false;
    }

    private static DevChannel Channel(DeliveryChannel channel) => channel switch
    {
        DeliveryChannel.Email => DevChannel.Email,
        DeliveryChannel.Sms => DevChannel.Sms,
        DeliveryChannel.Push => DevChannel.Push,
        DeliveryChannel.Webhook => DevChannel.Webhook,
        _ => DevChannel.Other,
    };

    [LoggerMessage(LogLevel.Warning, "{Provider} {Action} was captured, as Development captures every declared delivery, and recorded nowhere: run the Host under "
        + "dotnet levee dev to read its deliveries with dotnet levee dev inbox.")]
    private static partial void LogUnrecorded(ILogger logger, string provider, string action);

    /// <summary>
    /// The deliveries captured lately, by what makes two attempts one: the first's id and answer, kept for a repeat's. A keyed
    /// one's id is its identity's own, so a repeat on another Host, or after this one forgot it, is the same send to the collector.
    /// </summary>
    internal sealed class Captures(int capacity)
    {
        private readonly Dictionary<string, LinkedListNode<(string Identity, string Id, object? Answer)>> _byIdentity = new(StringComparer.Ordinal);
        private readonly LinkedList<(string Identity, string Id, object? Answer)> _order = new();
        private readonly Lock _lock = new();

        public (string Id, object? Answer, bool First) Take(string identity, bool keyed, object? answer)
        {
            lock (_lock)
            {
                if (_byIdentity.TryGetValue(identity, out var kept))
                {
                    _order.Remove(kept);
                    _order.AddFirst(kept);
                    return (kept.Value.Id, kept.Value.Answer, false);
                }
                var node = _order.AddFirst((identity, keyed ? Keyed(identity) : DevShapes.NewId(), answer));
                _byIdentity[identity] = node;
                if (_order.Count > capacity)
                {
                    _byIdentity.Remove(_order.Last!.Value.Identity);
                    _order.RemoveLast();
                }
                return (node.Value.Id, answer, true);
            }
        }

        public static string Keyed(string identity) =>
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(identity)).AsSpan(0, 16));
    }
}

/// <summary>
/// The provider steps of the call that's dev-traced, if one is: each wire send's, as dev's wire disposed of it, and one
/// refused where the call failed before any send (a deadline passed, a key not made, a once marker held, a capture refused).
/// Off, each costs a read of <see cref="DevCapture.On"/>.
/// </summary>
internal static class DevProviderSteps
{
    private static readonly AsyncLocal<Sends?> Call = new();

    private sealed class Sends
    {
        public bool Recorded;
    }

    /// <summary>A logical call begins: its sends are recorded under it; the time it began, or 0 when nothing is traced.</summary>
    public static long Begin()
    {
        if (!DevCapture.On)
        {
            return 0;
        }
        Call.Value = new Sends();
        return Stopwatch.GetTimestamp();
    }

    public static long Mark() => DevCapture.On ? Stopwatch.GetTimestamp() : 0;

    /// <summary>One send that reached dev's wire, or the vendor's where nothing of dev's met it.</summary>
    public static void Sent(ProviderCall call, long since)
    {
        if (!DevCapture.On || DevCapture.Current is not { } capture)
        {
            return;
        }
        if (Call.Value is { } sends)
        {
            sends.Recorded = true;
        }
        // None: no dev wire met the send, so the vendor's transport answered it.
        capture.Provider(since, new DevProviderCall(call.Provider.Name, call.Action.Name, call.DevDisposition ?? DevDisposition.PassedThrough, call.WireStatus)
        {
            Replayed = call.DevReplayed ? true : null,
        });
    }

    /// <summary>A refusal before the call claimed or sent anything.</summary>
    public static void Refused(ProviderRegistration provider, ProviderAction action)
    {
        if (!DevCapture.On || DevCapture.Current is not { } capture)
        {
            return;
        }
        if (Call.Value is { } sends)
        {
            sends.Recorded = true;
        }
        capture.Provider(Stopwatch.GetTimestamp(), new DevProviderCall(provider.Name, action.Name, DevDisposition.Refused, null));
    }

    /// <summary>The logical call's end, its result handed back: a failure no send was recorded for is a refused step.</summary>
    public static Result<T> Ended<T>(ProviderRegistration provider, ProviderAction action, long since, Result<T> result)
    {
        if (DevCapture.On && !result.IsSuccess && Call.Value is { Recorded: false } && DevCapture.Current is { } capture)
        {
            capture.Provider(since, new DevProviderCall(provider.Name, action.Name, DevDisposition.Refused, null));
        }
        return result;
    }
}
