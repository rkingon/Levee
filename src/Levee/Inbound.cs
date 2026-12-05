using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Levee;

/// <summary>
/// A vendor's deliveries to the platform (an inbound text, a payment's event), declared once in a Projection: how one is
/// verified, which event it is, and what it sends through the pipeline. Levee keeps each verified delivery before the vendor
/// is answered, then processes it as the connection it came for, through <see cref="DeliverAsync"/>, at least once.
/// </summary>
/// <typeparam name="TRecord">The vendor's payload, read tolerantly: a member the vendor adds still reaches the hook.</typeparam>
[Brief("A vendor's webhook (a signed callback: an inbound text, a payment's event)",
    Shape = "An IInboundSource<TRecord> in a Projection (EventId from what the signature covers, Verify over the raw envelope with the connection's material, DeliverAsync sending through its InboundSender: DecideAsync for a read that decides what follows, WriteAsync(step, write) for each write), registered where the app composes with AddLeveeInbound<TSource, TRecord>(name, o => o.Connect = ...) and mapped with MapLeveeWebhook<TSource>(\"/webhooks/<vendor>/{connection}\"). The delivery is kept before the vendor is answered 2xx, and processed after as the connection's principal, bound to where it was accepted. Never a signature checked in the operation, nor the operations sent from the request.",
    Index = "an `IInboundSource<TRecord>`, registered with `AddLeveeInbound` and mapped with `MapLeveeWebhook`",
    Doc = "docs/inbound.md")]
public interface IInboundSource<in TRecord>
    where TRecord : class
{
    /// <summary>
    /// The vendor's id for the event, read from what its signature covers (a signed header, a member of the raw body), never
    /// the bound record: a delivery whose payload doesn't bind still has one. Null when there's none, which keeps the
    /// delivery unprocessed, unless the source identifies deliveries by their body (<see cref="InboundOptions.IdentifyByBody"/>).
    /// </summary>
    string? EventId(InboundEnvelope envelope);

    /// <summary>
    /// Whether the vendor signed <paramref name="envelope"/> with the connection's <paramref name="material"/>: constant time,
    /// its timestamp's skew bounded where the vendor signs one (<see cref="InboundSignatures"/>). Where accounts share material,
    /// also whether the account the envelope names is the connection's.
    /// </summary>
    bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now);

    /// <summary>
    /// What the delivery does in the platform, sent through <paramref name="send"/> as its connection: run again until it
    /// succeeds, refuses, or its attempts are spent, so each write is a named step answered what it committed. A refusal ends
    /// the delivery, kept and replayable; a failure that may pass (<see cref="Error.Transient"/>) tries it again later.
    /// </summary>
    Task<Result<Unit>> DeliverAsync(TRecord record, InboundDelivery delivery, InboundSender send, CancellationToken ct);
}

/// <summary>A delivery as the vendor sent it: its raw body, its headers, how and where it was sent.</summary>
public sealed class InboundEnvelope(ReadOnlyMemory<byte> body, string method, Uri url, Func<string, string?> header)
{
    /// <summary>The body's bytes, exactly as received: what a signature is verified over.</summary>
    public ReadOnlyMemory<byte> Body { get; } = body;

    public string Method { get; } = method;

    /// <summary>The address it was sent to, as the vendor named it (some sign it).</summary>
    public Uri Url { get; } = url;

    /// <summary>A header's value, its several values joined by commas; null when it wasn't sent.</summary>
    public string? Header(string name) => header(name);
}

/// <summary>What a connection's deliveries are verified with: its signing secrets, more than one while one is rotated out.</summary>
public sealed class InboundMaterial
{
    public InboundMaterial(params IReadOnlyList<byte[]> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Count == 0 || keys.Any(k => k is not { Length: > 0 }))
        {
            throw new ArgumentException("A connection's material is one key or more, none empty.", nameof(keys));
        }
        Keys = keys;
    }

    public IReadOnlyList<byte[]> Keys { get; }

    public override string ToString() => $"[{Keys.Count} key{(Keys.Count == 1 ? "" : "s")}]";
}

/// <summary>
/// Where a connection's deliveries are processed, decided as each is accepted and required again as it's processed: a
/// connection reassigned or moved since isn't processed as whoever holds it now.
/// </summary>
public sealed record InboundBinding
{
    private InboundBinding(string @namespace, string? scope, string? parent)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(@namespace);
        Namespace = @namespace;
        Scope = scope;
        Parent = parent;
    }

    /// <summary>
    /// The connection's deliveries for as long as one owner holds it: the same through a rotated secret, new once it's
    /// reassigned, so an event id its last owner's vendor account used is another delivery under the new one.
    /// </summary>
    public string Namespace { get; }

    /// <summary>The scope its writes run in; null when they run in partitions of <see cref="Parent"/>, or at the platform's level.</summary>
    public string? Scope { get; }

    /// <summary>The parent its writes run under (an organization's connection, its texts routed to a project); null otherwise.</summary>
    public string? Parent { get; }

    /// <summary>Bound to no tenant: <see cref="Platform"/>'s.</summary>
    internal bool AtPlatform => Scope is null && Parent is null;

    /// <summary>Processed in <paramref name="scope"/>, as the caller its principal is.</summary>
    public static InboundBinding InScope(string @namespace, string scope)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        return new(@namespace, scope, null);
    }

    /// <summary>Processed in partitions of <paramref name="parent"/>, as a caller held to it (<see cref="IParentScopedPrincipal"/>).</summary>
    public static InboundBinding UnderParent(string @namespace, string parent)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parent);
        return new(@namespace, null, parent);
    }

    /// <summary>
    /// A vendor account the platform itself holds (its CMS, its own payments account): processed as the system
    /// (<see cref="SystemPrincipal"/>), in no tenant's scope and at no parent's level, so it sends only operations that are
    /// <c>Platform</c> or <c>Unscoped</c>.
    /// </summary>
    public static InboundBinding Platform(string @namespace) => new(@namespace, null, null);
}

/// <summary>
/// A connection as the app keeps it, from one lookup: who its deliveries run as, where, and what verifies them. Made where
/// the app composes (<see cref="InboundOptions.Connect"/>), which alone makes a principal.
/// </summary>
public sealed record InboundConnection(Principal Caller, InboundBinding Binding, InboundMaterial Material);

/// <summary>The delivery being processed: which, from where, and which attempt this is, from 1.</summary>
public sealed record InboundDelivery(Guid Id, string Source, string Connection, string EventId, int Attempt, DateTimeOffset ReceivedAt);

/// <summary>A source's settings, where the app composes.</summary>
public sealed class InboundOptions
{
    /// <summary>
    /// The connection a delivery names in its route, read once from where the app keeps it: null when there's none (the
    /// vendor is answered 401, or the delivery isn't processed); a throw when it can't be read now (503, or tried again).
    /// </summary>
    public Func<IServiceProvider, string, CancellationToken, ValueTask<InboundConnection?>>? Connect { get; set; }

    /// <summary>How many times a delivery is processed before it's kept as failed: a failure that may pass spends one.</summary>
    public int MaxAttempts { get; set; } = 10;

    /// <summary>How long a delivery's key is kept after it was last received, so the vendor's retries are its duplicates: the app's choice, at least the vendor's retry window.</summary>
    public TimeSpan Retain { get; set; } = TimeSpan.FromDays(3);

    /// <summary>How long a delivery that didn't process keeps its payload, to be replayed.</summary>
    public TimeSpan ReplayFor { get; set; } = TimeSpan.FromDays(7);

    /// <summary>The largest body taken: over it, 413 as it's read.</summary>
    public int MaxBytes { get; set; } = 256 * 1024;

    /// <summary>The queue its processing runs on; some process works it.</summary>
    public string Queue { get; set; } = "default";

    /// <summary>
    /// Deliveries are told apart by their body's hash, for a vendor that names no event: two identical events are one
    /// delivery, and the same event encoded twice is two.
    /// </summary>
    public bool IdentifyByBody { get; set; }

    /// <summary>How the vendor names members on the wire, where its record's <c>[JsonPropertyName]</c> doesn't say; camelCase when unset.</summary>
    public System.Text.Json.Serialization.JsonKnownNamingPolicy Naming { get; set; } = System.Text.Json.Serialization.JsonKnownNamingPolicy.CamelCase;
}

[Brief("A vendor's deliveries kept before they're answered, then processed as the connection, each write once",
    Shape = "AddLeveeInbound<TSource, TRecord>(name, o => { o.Connect = (services, connection, ct) => ...; }) in Composition: Connect reads the connection where the app keeps it and makes its InboundConnection (the principal, InboundBinding.InScope or UnderParent with a namespace that changes when the connection is reassigned, or InboundBinding.Platform with a SystemPrincipal for a vendor account the platform itself holds, and its InboundMaterial), once per delivery accepted and again as it's processed.",
    Index = "`AddLeveeInbound<TSource, TRecord>(name, o => o.Connect = ...)` where the app composes",
    Doc = "docs/inbound.md")]
public static class LeveeInboundServiceCollectionExtensions
{
    /// <summary>
    /// A vendor's source, <paramref name="name"/>, processed by Levee's jobs, whose args protector (<c>AddArgsEncryption</c>,
    /// over a key ring every node shares) seals what a delivery keeps: <c>MapLeveeWebhook&lt;TSource&gt;</c> accepts its deliveries.
    /// </summary>
    public static IServiceCollection AddLeveeInbound<TSource, TRecord>(this IServiceCollection services, string name, Action<InboundOptions> configure)
        where TSource : class, IInboundSource<TRecord>
        where TRecord : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new InboundOptions();
        configure(options);
        if (options.Connect is null)
        {
            throw new ArgumentException(InboundChecks.NoConnect.Format(name), nameof(configure));
        }
        if (options.MaxAttempts < 1 || options.MaxBytes < 1 || options.Retain <= TimeSpan.Zero || options.ReplayFor <= TimeSpan.Zero
            || string.IsNullOrWhiteSpace(options.Queue))
        {
            throw new ArgumentException(InboundChecks.OutOfBounds.Format(name), nameof(configure));
        }
        if (services.Any(s => s.ServiceType == typeof(InboundSource) && s.ImplementationInstance is InboundSource { Name: var taken }
                && (taken == name || ((InboundSource)s.ImplementationInstance).Type == typeof(TSource))))
        {
            throw new ArgumentException(InboundChecks.Twice.Format(name, typeof(TSource).Name), nameof(name));
        }
        services.TryAddScoped<TSource>();
        services.AddSingleton(InboundSource.Of<TSource, TRecord>(name, options));
        services.TryAddSingleton<InboundAcceptor>();
        StartChecks.Add(services, InboundAtStart.Instance);
        return services;
    }
}

/// <summary>Building blocks for a source's <see cref="IInboundSource{TRecord}.Verify"/>, each constant time.</summary>
public static class InboundSignatures
{
    /// <summary>Whether two signatures are equal, compared in constant time.</summary>
    public static bool Equal(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual) => CryptographicOperations.FixedTimeEquals(expected, actual);

    /// <summary>Whether two signatures written as text are equal, compared in constant time over their UTF-8 bytes.</summary>
    public static bool Equal(string expected, string? actual) =>
        actual is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(actual));

    /// <summary>HMAC-SHA256 of <paramref name="parts"/>, in order, under <paramref name="key"/>.</summary>
    public static byte[] HmacSha256(byte[] key, params ReadOnlySpan<ReadOnlyMemory<byte>> parts)
    {
        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key);
        foreach (var part in parts)
        {
            hmac.AppendData(part.Span);
        }
        return hmac.GetHashAndReset();
    }

    /// <summary>
    /// Whether a timestamp the vendor signed, in seconds since the epoch, is within <paramref name="tolerance"/> of
    /// <paramref name="now"/>: a replay of an old delivery isn't taken.
    /// </summary>
    public static bool Fresh(string? seconds, DateTimeOffset now, TimeSpan tolerance) =>
        long.TryParse(seconds, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var sent)
        && Math.Abs(now.ToUnixTimeSeconds() - sent) <= tolerance.TotalSeconds;

    /// <summary>
    /// Standard Webhooks (standardwebhooks.com, Svix's scheme): <c>webhook-id</c>, <c>webhook-timestamp</c> and
    /// <c>webhook-signature</c>, each signature <c>v1,</c> and the base64 HMAC-SHA256 of <c>id.timestamp.body</c>; any of
    /// several signatures, under any of the connection's keys, verifies it, so a secret rotates with both valid. The keys
    /// are the secrets' bytes (a <c>whsec_</c> secret base64-decoded).
    /// </summary>
    public static bool StandardWebhooks(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now, TimeSpan? tolerance = null)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(material);
        var id = envelope.Header("webhook-id");
        var timestamp = envelope.Header("webhook-timestamp");
        var signatures = envelope.Header("webhook-signature");
        if (string.IsNullOrEmpty(id) || signatures is null || !Fresh(timestamp, now, tolerance ?? TimeSpan.FromMinutes(5)))
        {
            return false;
        }
        var signed = Encoding.UTF8.GetBytes($"{id}.{timestamp}.");
        var offered = signatures.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(s => s.StartsWith("v1,", StringComparison.Ordinal))
            .Select(s => s[3..])
            .ToList();
        var verified = false;
        foreach (var key in material.Keys)
        {
            var expected = Convert.ToBase64String(HmacSha256(key, signed, envelope.Body));
            foreach (var signature in offered)
            {
                // Every pair compared, so how long it takes says nothing of which matched.
                verified |= Equal(expected, signature);
            }
        }
        return verified;
    }

    /// <summary>The Standard Webhooks event id: <c>webhook-id</c>, which its signature covers.</summary>
    public static string? StandardWebhooksId(InboundEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return envelope.Header("webhook-id");
    }
}

/// <summary>A delivery's sends: as its connection, bound to where it was accepted, each write a step answered what it committed.</summary>
public sealed class InboundSender
{
    private readonly Dispatcher _dispatcher;
    private readonly Principal _caller;
    private readonly ProcessRun _run;
    private readonly Func<string, CancellationToken, Task<string?>> _decided;
    private readonly Func<string, string, CancellationToken, Task<string>> _decide;

    internal InboundSender(Dispatcher dispatcher, Principal caller, ProcessRun run, Func<string, CancellationToken, Task<string?>> decided,
        Func<string, string, CancellationToken, Task<string>> decide)
    {
        _dispatcher = dispatcher;
        _caller = caller;
        _run = run;
        _decided = decided;
        _decide = decide;
    }

    /// <summary>
    /// A read, sent now: what it reads may differ on every attempt, so nothing a later write depends on is read this way
    /// (<see cref="DecideAsync{TResult}"/> is).
    /// </summary>
    public Task<Result<TResult>> ReadAsync<TResult>(IOperation<TResult> read, CancellationToken ct)
    {
        Reads(read);
        return _dispatcher.SendAsync(read, _caller, ct);
    }

    /// <summary>
    /// A read whose answer decides what the delivery does next (which project a text is routed to): sent once, recorded under
    /// <paramref name="step"/> when <paramref name="decides"/> says it decided, and that answer read back on every later
    /// attempt. One that didn't decide (no project yet) is <see cref="LeveeErrors.InboundUndecided"/>, recording nothing, so the
    /// delivery is tried again later.
    /// </summary>
    public async Task<Result<TResult>> DecideAsync<TResult>(string step, IOperation<TResult> read, Func<TResult, bool>? decides, CancellationToken ct)
        where TResult : notnull
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(step);
        Reads(read);
        if (OperationCatalog.Unreadable(typeof(TResult)) is { } unreadable)
        {
            throw new InvalidOperationException(InboundChecks.DecisionUnreadable.Format(step, typeof(TResult).Name, unreadable));
        }
        if (await _decided(step, ct) is { } recorded)
        {
            return Read<TResult>(step, recorded);
        }
        var answered = await _dispatcher.SendAsync(read, _caller, ct);
        if (!answered.IsSuccess)
        {
            return answered;
        }
        if (decides is not null && !decides(answered.Value))
        {
            return Error.Unavailable(LeveeErrors.InboundUndecided, $"Step {step} didn't decide yet.");
        }
        // The first recorded is every attempt's, a concurrent one's included.
        var wire = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(answered.Value, LeveeJson.Options));
        return Read<TResult>(step, await _decide(step, _run.Seal!.Seal(wire), ct));
    }

    /// <summary>
    /// A write, as step <paramref name="step"/>: kept under the delivery, the step and what it is, so a later attempt, or the
    /// delivery processed again, is answered what it committed instead of writing twice.
    /// </summary>
    public Task<Result<TResult>> WriteAsync<TResult>(string step, IOperation<TResult> write, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(step);
        ArgumentNullException.ThrowIfNull(write);
        if (_dispatcher.Catalog.Find(write.GetType()) is { ReadOnly: true } read)
        {
            throw new InvalidOperationException(InboundChecks.WriteIsRead.Format(step, read.Name));
        }
        return SendInStepAsync(step, write, ct);
    }

    private async Task<Result<TResult>> SendInStepAsync<TResult>(string step, IOperation<TResult> write, CancellationToken ct)
    {
        // Set in this method's own context: the send, and only it, is the step's.
        ProcessStep.Current = new ProcessStep(_run, step);
        return await _dispatcher.SendAsync(write, _caller, ct);
    }

    private void Reads(IOperation read)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (_dispatcher.Catalog.Find(read.GetType()) is { ReadOnly: false } write)
        {
            throw new InvalidOperationException(InboundChecks.ReadWrites.Format(write.Name));
        }
    }

    private Result<TResult> Read<TResult>(string step, string recorded)
        where TResult : notnull =>
        JsonSerializer.Deserialize<TResult>(Convert.FromBase64String(_run.Seal!.Open(recorded)), LeveeJson.Answers)
            ?? throw new InvalidOperationException(InboundChecks.DecisionUnreadable.Format(step, typeof(TResult).Name, "it read back as null"));
}

/// <summary>
/// A vendor's deliveries as Levee's inbox keeps them, read and replayed from an operation's handler, in its own transaction
/// and scope: a tenant sees and replays only its own; the platform every scope's.
/// </summary>
[Brief("A vendor's deliveries that didn't process, looked at and processed again",
    Shape = "IInboundDeliveries in a handler: ListAsync(source, since, take, ct) for what was received and how each ended (never its payload), ReplayAsync(delivery, ct) from a write's handler to process one that failed, was refused or rejected again, with a new budget of attempts and what its writes committed kept. A tenant's operation reaches its own; a parent's delivery is replayed by a platform operation.",
    Index = "`IInboundDeliveries.ListAsync` and `ReplayAsync` in a handler",
    Doc = "docs/inbound.md#Looked at, and replayed")]
public interface IInboundDeliveries
{
    /// <summary>The deliveries of <paramref name="source"/> last received since <paramref name="since"/>, oldest first, at most <paramref name="take"/>.</summary>
    Task<IReadOnlyList<InboundDeliveryView>> ListAsync(string source, DateTimeOffset since, int take, CancellationToken ct);

    /// <summary>
    /// Processes a delivery that failed, was refused or was rejected again, from the handler of an operation that writes: a
    /// new budget of attempts, and what its writes committed and what it decided kept, so it resumes where it was.
    /// </summary>
    Task<InboundReplay> ReplayAsync(Guid delivery, CancellationToken ct);
}

/// <summary>
/// A delivery, as the inbox keeps it, without its payload: <see cref="Replayable"/> when <see cref="IInboundDeliveries.ReplayAsync"/>
/// would process it again (it didn't process, and its payload is still kept).
/// </summary>
public sealed record InboundDeliveryView(Guid Id, string Source, string Connection, string EventId, InboundState State, string? Code, int Attempts,
    DateTimeOffset ReceivedAt, DateTimeOffset LastReceivedAt, DateTimeOffset? SettledAt, bool Replayable);

/// <summary>Where a delivery is.</summary>
public enum InboundState
{
    /// <summary>Kept, and processing.</summary>
    Pending,

    /// <summary>Its hook succeeded.</summary>
    Processed,

    /// <summary>Its attempts were spent on failures that may pass.</summary>
    Failed,

    /// <summary>Its hook refused it, or its connection no longer binds as it did.</summary>
    Refused,

    /// <summary>Its payload didn't read as its source's record, or named no event.</summary>
    Rejected,
}

/// <summary>What a replay did.</summary>
public enum InboundReplay
{
    /// <summary>Given a job again: it processes from where it was.</summary>
    Replayed,

    /// <summary>No delivery of that id this operation may reach.</summary>
    NotFound,

    /// <summary>Still processing: nothing to replay.</summary>
    Unfinished,

    /// <summary>Processed already.</summary>
    Processed,

    /// <summary>Its payload is gone, past the source's <see cref="InboundOptions.ReplayFor"/>.</summary>
    Expired,
}
