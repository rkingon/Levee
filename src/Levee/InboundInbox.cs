using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee;

/// <summary>A source as registered: its name, its type, its options, and how its record is read and its hook called.</summary>
internal sealed class InboundSource(string name, Type type, Type record, InboundOptions options,
    Func<IServiceProvider, InboundEnvelope, InboundMaterial, DateTimeOffset, bool>? verify,
    Func<IServiceProvider, InboundEnvelope, string?>? eventId,
    Func<IServiceProvider, ReadOnlyMemory<byte>, InboundDelivery, InboundSender, CancellationToken, (Task<Result<Unit>>? Delivering, string? Unreadable)> deliver,
    Func<IServiceProvider, InboundPoll, CancellationToken, Task<Result<PolledPage>>>? poll)
{
    public string Name { get; } = name;

    public Type Type { get; } = type;

    public Type Record { get; } = record;

    public InboundOptions Options { get; } = options;

    /// <summary>Whether a webhook reaches it: a source that verifies, whose connection is the app's or a root with a key.</summary>
    public bool Webhook => verify is not null && (Options.Connect is not null || Options.Roots.Any(r => !r.Keyless));

    /// <summary>
    /// The root a webhook's route resolves its connection in: the one <paramref name="name"/> names, or, unnamed, the source's one
    /// root with a key; null for a source from settings, or a name it doesn't give a root with a key.
    /// </summary>
    public InboundRoot? WebhookRoot(string? name) => name is null
        ? Options.Roots.Where(r => !r.Keyless).ToList() is [var only] ? only : null
        : Options.Roots.FirstOrDefault(r => r.Name == name && !r.Keyless);

    /// <summary>The root a poll job names: by its name, or, unnamed, the source's only root; null when there's no such root.</summary>
    public InboundRoot? PolledRoot(string? name) => name is null ? Options.Root : Options.Roots.FirstOrDefault(r => r.Name == name);

    public bool Verify(IServiceProvider services, InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) => verify!(services, envelope, material, now);

    public string? EventId(IServiceProvider services, InboundEnvelope envelope) => eventId!(services, envelope);

    /// <summary>One poll of a connection, its records written as a webhook's body would be.</summary>
    public Task<Result<PolledPage>> PollAsync(IServiceProvider services, InboundPoll polled, CancellationToken ct) => poll!(services, polled, ct);

    private static readonly SystemPrincipal Reader = new("levee.inbound");

    /// <summary>
    /// The connection the route named: the app's own <see cref="InboundOptions.Connect"/>, or the row of <paramref name="root"/>
    /// Levee reads, in a read-only transaction of its own as the platform, one snapshot throughout; its keys opened only when
    /// <paramref name="accepting"/>, and required only when <paramref name="keyed"/> (a webhook's). Null when there's none; a
    /// throw when it can't be read now.
    /// </summary>
    public async Task<Connected?> ConnectAsync(IServiceProvider services, Dispatcher dispatcher, string connection, InboundRoot? root, bool accepting, bool keyed,
        CancellationToken ct)
    {
        if (Options.Connect is { } connect)
        {
            return await connect(services, connection, ct) is { } found ? new Connected(found.Caller, found.Binding, found.Material, Owned: false) : null;
        }
        // Its key, as the seal and the namespace are bound to it: any other spelling of the route is no connection.
        if (root is null || !Guid.TryParseExact(connection, "D", out var key))
        {
            return null;
        }
        return await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: true) { Snapshot = true }, Reader, "a vendor's connection", async (unit, token) =>
            await Roots(unit, root).ReadAsync(Name, root, key, accepting, keyed, locking: false, token) is { } read ? read with { Root = root, Key = key } : null, ct);
    }

    /// <summary>
    /// The connection a kept delivery was accepted for, read as it's processed: from settings, or the row of the root its kept
    /// namespace begins with, so a Guid two roots' tables hold is never read from the other. A namespace no root here begins
    /// with (a Host whose configuration hasn't the root yet) is unrooted, so its attempt is left for one that has.
    /// </summary>
    public async Task<(Connected? Connected, bool Unrooted)> ConnectKeptAsync(IServiceProvider services, Dispatcher dispatcher, string connection, string kept, bool keyed,
        CancellationToken ct)
    {
        if (Options.Connect is not null)
        {
            return (await ConnectAsync(services, dispatcher, connection, null, accepting: false, keyed, ct), false);
        }
        if (!Guid.TryParseExact(connection, "D", out var key))
        {
            return (null, false);
        }
        return await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: true) { Snapshot = true }, Reader, "a vendor's connection", async (unit, token) =>
        {
            foreach (var root in Options.Roots)
            {
                if (kept.StartsWith($"{await Roots(unit, root).RowAsync(Name, root, token)}/{key:D}@", StringComparison.Ordinal))
                {
                    return (await Roots(unit, root).ReadAsync(Name, root, key, accepting: false, keyed, locking: false, token) is { } read ? read with { Root = root, Key = key } : null,
                        false);
                }
            }
            return ((Connected?)null, true);
        }, ct);
    }

    private IInboundRoots Roots(IServiceProvider unit, InboundRoot root) =>
        unit.GetService<IInboundRoots>() ?? throw new InvalidOperationException(InboundChecks.RootUnstored.Format(Name, root.Type.Name));

    /// <summary>
    /// The hook, its record read from <paramref name="body"/>; or, when the body doesn't read as the record, why, in words that
    /// carry none of its values: a delivery's payload is sealed, and what's said of it is logged and kept in the clear.
    /// </summary>
    public (Task<Result<Unit>>? Delivering, string? Unreadable) Deliver(IServiceProvider services, ReadOnlyMemory<byte> body, InboundDelivery delivery, InboundSender send,
        CancellationToken ct) => deliver(services, body, delivery, send, ct);

    public static InboundSource Of<TSource, TRecord>(string name, InboundOptions options)
        where TSource : class, IInboundHook<TRecord>
        where TRecord : class
    {
        var json = new System.Text.Json.JsonSerializerOptions(LeveeJson.Answers)
        {
            PropertyNamingPolicy = Naming(options.Naming),
        };
        var verifies = typeof(IInboundSource<TRecord>).IsAssignableFrom(typeof(TSource));
        return new(name, typeof(TSource), typeof(TRecord), options,
            verifies ? (services, envelope, material, now) => ((IInboundSource<TRecord>)services.GetRequiredService<TSource>()).Verify(envelope, material, now) : null,
            verifies ? (services, envelope) => ((IInboundSource<TRecord>)services.GetRequiredService<TSource>()).EventId(envelope) : null,
            (services, body, delivery, send, ct) =>
            {
                TRecord? record;
                try
                {
                    record = System.Text.Json.JsonSerializer.Deserialize<TRecord>(body.Span, json);
                }
                catch (System.Text.Json.JsonException e)
                {
                    return (null, Unreadable(body.Span, e, json, typeof(TRecord)));
                }
                return record is null ? (null, "it's JSON null") : (services.GetRequiredService<TSource>().DeliverAsync(record, delivery, send, ct), null);
            },
            options.Poll is { Type: var poller } ? async (services, polled, ct) =>
            {
                var page = await ((IInboundPoll<TRecord>)services.GetRequiredService(poller)).PollAsync(polled, ct);
                // Written as the webhook's body is read back, so the hook reads a polled record as it reads a delivered one.
                return page.IsSuccess
                    ? Result<PolledPage>.Success(new PolledPage([.. page.Value.Events.Select(e => (e.EventId, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(e.Record, json)))], page.Value.Cursor))
                    : page.Error;
            } : null);
    }

    // Said from the record's contract and the body's shape, never the serializer's message, which a converter may fill with
    // what it couldn't read; the body's own names (a map's keys) aren't repeated either.
    private static string Unreadable(ReadOnlySpan<byte> body, System.Text.Json.JsonException e, System.Text.Json.JsonSerializerOptions json, Type record)
    {
        System.Text.Json.JsonDocument document;
        try
        {
            document = System.Text.Json.JsonDocument.Parse(body.ToArray());
        }
        catch (System.Text.Json.JsonException)
        {
            return "it isn't JSON";
        }
        using (document)
        {
            if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object)
            {
                return "it isn't a JSON object";
            }
            var contract = json.GetTypeInfo(record).Properties;
            var present = document.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet(json.PropertyNameCaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            var missing = contract.Where(p => (p.IsRequired || (json.RespectRequiredConstructorParameters && p.AssociatedParameter is { HasDefaultValue: false })) && !present.Contains(p.Name))
                .Select(p => p.Name).ToList();
            if (missing.Count > 0)
            {
                return $"it lacks {string.Join(", ", missing)}";
            }
            return contract.FirstOrDefault(p => e.Path == $"$.{p.Name}") is { } member
                ? $"its {member.Name} didn't read as {member.PropertyType.Name}"
                : $"a value didn't read (line {(e.LineNumber ?? 0) + 1}, byte {(e.BytePositionInLine ?? 0) + 1})";
        }
    }

    private static System.Text.Json.JsonNamingPolicy? Naming(System.Text.Json.Serialization.JsonKnownNamingPolicy naming) => naming switch
    {
        System.Text.Json.Serialization.JsonKnownNamingPolicy.SnakeCaseLower => System.Text.Json.JsonNamingPolicy.SnakeCaseLower,
        System.Text.Json.Serialization.JsonKnownNamingPolicy.SnakeCaseUpper => System.Text.Json.JsonNamingPolicy.SnakeCaseUpper,
        System.Text.Json.Serialization.JsonKnownNamingPolicy.KebabCaseLower => System.Text.Json.JsonNamingPolicy.KebabCaseLower,
        System.Text.Json.Serialization.JsonKnownNamingPolicy.KebabCaseUpper => System.Text.Json.JsonNamingPolicy.KebabCaseUpper,
        _ => System.Text.Json.JsonNamingPolicy.CamelCase,
    };
}

/// <summary>
/// Where a delivery's processing is queued and how what it keeps is sealed: Levee's jobs', which seal with the key ring every
/// node shares. Null <see cref="Seal"/> where jobs don't seal, which a Host with a source refuses as it starts.
/// </summary>
internal interface IInboundQueue
{
    /// <summary>The job table, schema-qualified, the owner named for Levee's functions.</summary>
    string Table { get; }

    ResultSeal? Seal { get; }
}

/// <summary>A delivery as the inbox keeps it, and the way it came in: <c>webhook</c>, <c>poll</c> or <c>socket</c>.</summary>
internal sealed record InboundReceipt(Guid Id, string Source, string Namespace, string KeyKind, string EventKey, string Connection, string Subject,
    string? Scope, string? Parent, string? Partition, string? Payload, string State, int Attempts, int MaxAttempts, DateTimeOffset ReceivedAt, string Via)
{
    /// <summary>Where a platform's delivery was handed, as <see cref="InboundBinding.HandedTo"/>: what each attempt starts from.</summary>
    public string? HandedTo { get; init; }

    /// <summary>A webhook's connection still needs a key to be its connection; a poll's or a socket's needs only its root and <c>where</c>.</summary>
    public bool Keyed => Via == "webhook";

    /// <summary>The binding it was accepted under: what its processing is held to, whatever its connection binds now.</summary>
    public InboundBinding Binding => InboundBinding.Kept(Namespace, Scope, Parent, Partition);

    // A platform's delivery binds only the system: a same-named caller of another kind isn't who it was accepted as. One
    // accepted before a partition's root bound the partition whole binds it still, held as it was to the partition's own key.
    public bool Binds(Principal caller, InboundBinding binding) =>
        caller.Subject == Subject && binding.Namespace == Namespace && binding.Parent == Parent
        && (binding.Scope == Scope && binding.Partition == Partition || binding.Partition is { } partition && Partition is null && Scope == partition)
        && (!binding.AtPlatform || caller is SystemPrincipal);
}

/// <summary>
/// Levee's inbox (<c>levee_inbound</c>), reached only through its functions, in the unit of work open in the current DI scope:
/// one of Levee's own, marked so first (<see cref="OwnAsync"/>), or a delivery's write (its hold).
/// </summary>
internal interface IInbox
{
    /// <summary>Marks this transaction Levee's own bookkeeping of deliveries: never in a unit that runs a handler.</summary>
    Task OwnAsync(CancellationToken ct);

    /// <summary>
    /// Keeps the delivery and makes its job; a duplicate keeps nothing new and names the delivery it repeats, unless the one it
    /// repeats was rejected as unreadable, which it takes the place of (reopened).
    /// </summary>
    Task<(Guid Id, bool Duplicate, bool Reopened)> AcceptAsync(string jobs, Guid id, string source, InboundBinding binding, string keyKind, string key, string connection,
        string subject, string payload, string queue, int maxAttempts, CancellationToken ct);

    /// <summary>Holds a delivery's write to its job's attempt and the binding it was accepted under, or throws <see cref="AttemptSuperseded"/>.</summary>
    Task HoldAsync(Guid receipt, JobLink job, DateTimeOffset attempted, CancellationToken ct);

    /// <summary>The delivery <paramref name="job"/> processes, its attempt counted once; null when it names none.</summary>
    Task<InboundReceipt?> LoadAsync(JobLink job, DateTimeOffset attempted, CancellationToken ct);

    Task<string> DecideAsync(Guid receipt, string step, string result, CancellationToken ct);

    Task<string?> DecisionAsync(Guid receipt, string step, CancellationToken ct);

    /// <summary>
    /// Hands a platform's delivery to <paramref name="partition"/> by its job's running attempt, unless it's handed already:
    /// what's recorded (empty once it wrote at the platform's level), or throws <see cref="AttemptSuperseded"/>.
    /// </summary>
    Task<string?> HandAsync(Guid receipt, JobLink job, DateTimeOffset attempted, string partition, CancellationToken ct);

    /// <summary>How the delivery ended, by the attempt still running, or throws <see cref="AttemptSuperseded"/>.</summary>
    Task SettleAsync(JobLink job, DateTimeOffset attempted, string state, string? code, string? reason, CancellationToken ct);

    /// <summary>The pending deliveries of <paramref name="source"/> whose job is gone or final: what no run of it will process.</summary>
    Task<IReadOnlyList<Guid>> StrandedAsync(string jobs, string source, CancellationToken ct);

    Task<string> RequeueAsync(Guid receipt, string jobs, string queue, CancellationToken ct);

    Task SweepAsync(string source, TimeSpan retain, TimeSpan replay, CancellationToken ct);

    /// <summary>
    /// The targets (a connection's namespace and child, empty for the connection whole) due a poll, of those its roots and their
    /// children name now, each given a poll job unless one is still to run, or running and started within <paramref name="stale"/>:
    /// a cursor nothing named as they were listed (gone, left out by <c>where</c>, reassigned, aged out), <paramref name="dead"/>,
    /// is swept unless it changed since.
    /// </summary>
    Task<IReadOnlyList<(string Namespace, string Child)>> PollDueAsync(string jobs, string source, string queue, IReadOnlyList<PollTarget> targets,
        IReadOnlyList<PollCursor> dead, TimeSpan stale, CancellationToken ct);

    /// <summary>The source's cursors, each its row's version, as this transaction's snapshot has them.</summary>
    Task<IReadOnlyList<PollCursor>> PollCursorsAsync(string source, CancellationToken ct);

    /// <summary>The connection's or child's lease, unless another poll holds it or it's backing off: null then.</summary>
    Task<PollClaim?> PollClaimAsync(string source, string @namespace, string child, string connection, TimeSpan lease, CancellationToken ct);

    /// <summary>
    /// The page a claim read, each event kept as a webhook's is, and the cursor advanced to <paramref name="next"/>, the next poll
    /// due after <paramref name="wait"/> (null: at the next fan-out): only while the claim is still this one's and live and the
    /// cursor what its poll started from; false, keeping nothing, otherwise.
    /// </summary>
    Task<(bool Held, int Accepted, int Duplicates, IReadOnlyList<string> Reopened)> PollAcceptAsync(string jobs, string source, InboundBinding binding, string child,
        PollClaim claim, string? next, TimeSpan? wait, IReadOnlyList<(Guid Id, string KeyKind, string Key, string Payload)> events, string connection, string subject,
        string queue, int maxAttempts, CancellationToken ct);

    /// <summary>A refused poll backing its connection or child off, fenced as an accept is; false when the claim isn't this one's.</summary>
    Task<bool> PollRefusedAsync(string source, string @namespace, string child, PollClaim claim, TimeSpan every, CancellationToken ct);

    /// <summary>A poll that ended with no page, its claim released so the next tick takes the connection or child.</summary>
    Task PollReleaseAsync(string source, string @namespace, string child, PollClaim claim, CancellationToken ct);

    /// <summary>
    /// A connection's socket claimed for its next holder when no one holds it, or when the claim held is <paramref name="over"/>;
    /// null otherwise. Called in the transaction that holds the connection's root. No lease is live past <paramref name="term"/>
    /// from the take.
    /// </summary>
    Task<SocketClaim?> SocketTakeAsync(string source, string @namespace, string connection, Guid? over, TimeSpan lease, TimeSpan term, CancellationToken ct);

    /// <summary>The claim kept live another <paramref name="lease"/>; null once it isn't the one held, or lapsed.</summary>
    Task<DateTimeOffset?> SocketRenewAsync(string source, string @namespace, Guid claim, TimeSpan lease, CancellationToken ct);

    /// <summary>
    /// An envelope kept as a webhook's delivery is, while <paramref name="claim"/> is the one held and live and, when it carries
    /// <paramref name="next"/>, the cursor kept is <paramref name="from"/>; not held, keeping nothing, otherwise.
    /// </summary>
    Task<(bool Held, bool Duplicate, bool Reopened)> SocketAcceptAsync(string jobs, string source, InboundBinding binding, Guid claim, string? from, string? next, Guid id,
        string key, string payload, string connection, string subject, string queue, int maxAttempts, CancellationToken ct);

    Task SocketReleaseAsync(string source, string @namespace, Guid claim, CancellationToken ct);

    Task<IReadOnlyList<SocketHolder>> SocketHoldersAsync(string source, CancellationToken ct);

    /// <summary>
    /// <paramref name="claim"/> held for share to the end of this transaction, the connection's own, while it's the one held and
    /// live; throws <see cref="AttemptSuperseded"/> otherwise.
    /// </summary>
    Task SocketFenceAsync(string source, string @namespace, Guid claim, CancellationToken ct);

    /// <summary>
    /// The namespaces of the source's connections given a holder, of those its roots name now; each of <paramref name="dead"/>, as
    /// the roots' own listing saw it, swept while it's unchanged and dead still. A holder is due with no claim, a lapsed one, or
    /// one whose term ends within <paramref name="lead"/>; a running holder counts for <paramref name="stale"/> after it began.
    /// </summary>
    Task<IReadOnlyList<string>> SocketDueAsync(string jobs, string source, string queue, IReadOnlyList<(string Namespace, string Connection)> connections,
        IReadOnlyList<SocketHolder> dead, TimeSpan lead, TimeSpan stale, CancellationToken ct);
}

/// <summary>A polled connection's or child's cursor as a fan-out read it: its namespace, its child, and its row's version, what its sweep requires unchanged.</summary>
internal sealed record PollCursor(string Namespace, string Child, string Version);

/// <summary>A connection's lease, as its claim took it: the token every write of the poll's is fenced by, and the cursor it read from.</summary>
internal sealed record PollClaim(Guid Token, string? Cursor);

/// <summary>A poll's page, each record written as a webhook's body is, and the cursor the next poll starts from.</summary>
internal sealed record PolledPage(IReadOnlyList<(string EventId, byte[] Body)> Events, string? Cursor);

/// <summary>
/// What names a delivery in the inbox and how it's kept, for a webhook's and a poll's alike: the same
/// <c>(source, namespace, key_kind, event_key)</c>, so what both bring is one delivery, and the same sealed body.
/// </summary>
internal static class InboxEntry
{
    public static (string Kind, string Key) Key(string? eventId, ReadOnlySpan<byte> body, bool byBody) =>
        eventId is not null && !byBody ? ("vendor", eventId) : ("body_hash", Convert.ToHexStringLower(SHA256.HashData(body)));

    public static string Payload(ResultSeal seal, ReadOnlySpan<byte> body) => seal.Seal(Convert.ToBase64String(body));
}

/// <summary>What the vendor is answered.</summary>
internal enum InboundAnswer
{
    Accepted,
    Duplicate,
    Unknown,
    Unverified,
    Unavailable,
}

/// <summary>
/// A delivery taken from the vendor: its connection read once, its signature verified with that connection's material, its
/// event named from what the signature covers, then kept, sealed, with its processing job, in a transaction of Levee's own.
/// </summary>
internal sealed partial class InboundAcceptor(IServiceScopeFactory scopes, Dispatcher dispatcher, IEnumerable<InboundSource> sources, TimeProvider time,
    IServiceProvider root, ILogger<InboundAcceptor> log)
{
    private static readonly SystemPrincipal Inbox = new("levee.inbound");

    private readonly Dictionary<Type, InboundSource> _sources = sources.ToDictionary(s => s.Type);

    public InboundSource Find(Type source) =>
        _sources.TryGetValue(source, out var found) ? found : throw new InvalidOperationException(InboundChecks.NotRegistered.Format(source.Name));

    public async Task<InboundAnswer> AcceptAsync(InboundSource source, string connection, InboundEnvelope envelope, CancellationToken ct, string? rootName = null)
    {
        var answer = await AnswerAsync(source, connection, rootName, envelope, ct);
        Telemetry.Delivery(source.Name, answer.ToString().ToLowerInvariant(), log);
        return answer;
    }

    private async Task<InboundAnswer> AnswerAsync(InboundSource source, string connection, string? rootName, InboundEnvelope envelope, CancellationToken ct)
    {
        var queue = root.GetService<IInboundQueue>() is { Seal: { } seal } held ? (held.Table, seal) : throw new InvalidOperationException(InboundChecks.Unsealed.Format(source.Name));
        await using var services = OwnedScope.Of(scopes, log, source.Name);
        Connected? found;
        try
        {
            found = await source.ConnectAsync(services.ServiceProvider, dispatcher, connection, source.WebhookRoot(rootName), accepting: true, keyed: true, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogConnectFailed(log, e, source.Name);
            return InboundAnswer.Unavailable;
        }
        if (found is not { Material: { } material })
        {
            return InboundAnswer.Unknown;
        }
        Fits(source, found.Caller, found.Binding);
        bool verified;
        try
        {
            verified = source.Verify(services.ServiceProvider, envelope, material, time.GetUtcNow());
        }
        finally
        {
            // Opened for this delivery alone: nothing the source kept of them outlives its verifying.
            if (found.Owned)
            {
                foreach (var opened in material.Keys)
                {
                    CryptographicOperations.ZeroMemory(opened);
                }
            }
        }
        if (!verified)
        {
            return InboundAnswer.Unverified;
        }
        var (kind, key) = InboxEntry.Key(source.EventId(services.ServiceProvider, envelope), envelope.Body.Span, source.Options.IdentifyByBody);
        try
        {
            // Inside the try: a ring that can't seal now is the inbox unavailable, answered 503 like a store that's down.
            var payload = InboxEntry.Payload(queue.seal, envelope.Body.Span);
            var (_, duplicate, reopened) = await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), Inbox, "a vendor's delivery", async (unit, token) =>
            {
                var inbox = unit.GetRequiredService<IInbox>();
                await inbox.OwnAsync(token);
                return await inbox.AcceptAsync(queue.Table, Guid.CreateVersion7(), source.Name, found.Binding, kind, key, connection, found.Caller.Subject, payload,
                    source.Options.Queue, source.Options.MaxAttempts, token);
            }, ct);
            if (reopened)
            {
                InboundLogs.Reopened(log, source.Name, key);
            }
            return duplicate ? InboundAnswer.Duplicate : InboundAnswer.Accepted;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogAcceptFailed(log, e, source.Name);
            return InboundAnswer.Unavailable;
        }
    }

    /// <summary>A binding its principal can't run under: the app's bug, thrown before anything is kept.</summary>
    internal static void Fits(InboundSource source, Principal caller, InboundBinding binding)
    {
        if (binding.Parent is { } parent && (caller is not IParentScopedPrincipal held || held.ParentKey != parent))
        {
            throw new InvalidOperationException(InboundChecks.ParentUnheld.Format(source.Name, caller.GetType().Name, parent));
        }
        if (binding.AtPlatform && caller is not SystemPrincipal)
        {
            throw new InvalidOperationException(InboundChecks.PlatformNotSystem.Format(source.Name, caller.GetType().Name));
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}'s connection couldn't be read; the vendor is answered 503")]
    private static partial void LogConnectFailed(ILogger logger, Exception exception, string source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}'s delivery couldn't be kept; the vendor is answered 503")]
    private static partial void LogAcceptFailed(ILogger logger, Exception exception, string source);
}

/// <summary>What's said of a delivery whose record didn't read, and of a later copy that took its place.</summary>
internal static partial class InboundLogs
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}'s delivery {EventId} didn't read as {Record}: {Reason}. It's kept rejected, and a later copy of it "
        + "(the vendor's retry, a poll's) is processed in its place. Fix: a member the vendor may leave out takes a default in the record "
        + "(string? Phone = null); one the vendor names otherwise is read as it names it, o.Naming on the source's AddLeveeInbound or "
        + "[JsonPropertyName] on the member")]
    public static partial void Unreadable(ILogger logger, string source, string eventId, string record, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}'s delivery {EventId}, rejected as unreadable, came again: the copy takes its place and is processed")]
    public static partial void Reopened(ILogger logger, string source, string eventId);
}

/// <summary>A Host with a source needs Levee's jobs, sealing, to keep and process what it accepts.</summary>
internal sealed class InboundAtStart : IStartCheck
{
    public static readonly InboundAtStart Instance = new();

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var names = services.GetServices<InboundSource>().Select(s => s.Name).ToList();
        var problems = new List<string>();
        if (names.Count > 0 && services.GetService<IInboundQueue>() is not { Seal: not null })
        {
            problems.Add(InboundChecks.UnsealedAtStart.Format(string.Join(", ", names)));
        }
        if (services.GetServices<InboundSource>().Where(s => s.Options.Roots.Count > 0)
                .Select(s => $"{s.Name} ({string.Join(", ", s.Options.Roots.Select(r => r.Type.Name))})").ToList() is { Count: > 0 } rooted)
        {
            using var scope = services.CreateScope();
            if (scope.ServiceProvider.GetService<IInboundRoots>() is null)
            {
                problems.Add(InboundChecks.RootUnstoredAtStart.Format(string.Join(", ", rooted)));
            }
        }
        // Resolved as each holder's long step starts: unbound, every holder would fail, each supervised start after the last.
        var known = services.GetService<IServiceProviderIsService>();
        foreach (var held in services.GetServices<InboundSource>().Where(s => s.Options.Socket is { } socket && known?.IsService(socket.Port) == false))
        {
            problems.Add(InboundChecks.HeldPortUnbound.Format(held.Name, held.Options.Socket!.Port.Name));
        }
        return Task.FromResult<IReadOnlyList<string>>(problems);
    }
}

internal static class InboundChecks
{
    private const string Area = "Inbound";

    public static readonly RunTimeCheck NoConnect = new(Area,
        "The inbound source {0} has no Connect: nothing reads the connection a delivery names. "
        + "Fix: o.ConnectFrom<<YourRoot>, <YourWebhookKey>>([r => r.<YourKeySlot>], k => k.<YourSecret>), for a webhook key the connection's root keeps sealed; "
        + "or o.Connect = (services, connection, ct) => ..., for one the app's settings hold; "
        + "or o.PollFrom<<YourRoot>>(where: r => r.<YourEnabled>) with o.PolledBy<<YourPoll>>(<YourInterval>), for a vendor with no webhook.");

    public static readonly RunTimeCheck ConnectTwice = new(Area,
        "The inbound source {0} names its connection twice (Connect beside a root, or one root type twice): a delivery would be read as two connections. "
        + "Fix: ConnectFrom alone, for a webhook key the connection's root keeps sealed, with PolledBy beside it to poll it too; "
        + "PollFrom alone, for a vendor with no webhook; Connect alone, for one the app's settings hold; each root type once.");

    public static readonly RunTimeCheck RootUnnamed = new(Area,
        "The inbound source {0} connects from several roots ({1}), and {2} isn't named: a poll, a hook and a webhook's route say which root a connection is by its name. "
        + "Fix: name each root, o.ConnectFrom<<YourRoot>, <YourWebhookKey>>(\"<your-root>\", [r => r.<YourKeySlot>], k => k.<YourSecret>) or o.PollFrom<<YourRoot>>(\"<your-root>\", where: r => r.<YourEnabled>).");

    public static readonly RunTimeCheck RootNamedTwice = new(Area,
        "The inbound source {0} names two of its roots alike, or one blank ({1}): a poll, a hook and a webhook's route would read one as the other. "
        + "Fix: give each root a name of its own, o.PollFrom<<YourRoot>>(\"<your-root>\", where: r => r.<YourEnabled>).");

    public static readonly RunTimeCheck ChildNotAProperty = new(Area,
        "The inbound source {0}'s PolledPer names {1}, which isn't one of {2}'s own properties: Levee reads a child's root key, name and age from its row's columns. "
        + "Fix: name each property itself, o.PolledPer<<YourRoot>, {2}>(c => c.<YourRootKey>, c => c.<YourVendorName>).");

    public static readonly RunTimeCheck ChildOfNoRoot = new(Area,
        "The inbound source {0} polls {1} per child of {2}, which isn't one of its roots: a child is polled as its root's connection. "
        + "Fix: connect from {2} beside PolledPer, o.PollFrom<{2}>(\"<your-root>\", where: r => r.<YourEnabled>), or name the root it's under, o.PolledPer<<YourRoot>, {1}>(c => c.<YourRootKey>, c => c.<YourVendorName>).");

    public static readonly RunTimeCheck ChildTwice = new(Area,
        "The inbound source {0} names {1}'s children twice: each root is polled per one kind of child. "
        + "Fix: one o.PolledPer<{1}, <YourChild>>(c => c.<YourRootKey>, c => c.<YourVendorName>, where: c => c.<YourEnabled>) per root.");

    public static readonly RunTimeCheck ChildUnpolled = new(Area,
        "The inbound source {0} names {1} as children to poll, but no poll: nothing would read them. "
        + "Fix: o.PolledBy<<YourPoll>>(<YourInterval>) beside PolledPer, <YourPoll> an IInboundPoll<TRecord> of the source's record.");

    public static readonly RunTimeCheck AgedUnchilded = new(Area,
        "The inbound source {0} is polled by age (InboundCadence.ByAge), but {1} isn't polled per child with an age: nothing says how old its connection is. "
        + "Fix: o.PolledPer<{1}, <YourItem>>(i => i.<YourRootKey>, i => i.<YourVendorId>, where: i => !i.<YourSettled>, age: i => i.<YourSentAt>); "
        + "or poll it every so often, o.PolledBy<<YourPoll>>(<YourInterval>).");

    public static readonly RunTimeCheck HeldFromSeveral = new(Area,
        "The inbound source {0} is held open (HeldBy), but connects from several roots ({1}): its socket's adapter opens one root's credential. "
        + "Fix: hold it from one root, o.HoldFrom<<YourRoot>>(where: r => r.<YourEnabled>), and register a source of its own for another.");

    public static readonly RunTimeCheck WebhookUnverified = new(Area,
        "The inbound source {0} takes webhooks, but {1} is an IInboundHook<{2}>, not an IInboundSource<{2}>: nothing would verify or name a delivery. "
        + "Fix: implement IInboundSource<{2}> in {1} (EventId, Verify and DeliverAsync); or, for a vendor with no webhook, o.PollFrom<<YourRoot>>(where: r => r.<YourEnabled>) "
        + "with o.PolledBy<<YourPoll>>(<YourInterval>) in place of Connect or ConnectFrom.");

    public static readonly RunTimeCheck PolledByNothing = new(Area,
        "The inbound source {0} polls or holds from {1}, but names no poll and no socket: nothing would read its connections. "
        + "Fix: o.PolledBy<<YourPoll>>(<YourInterval>) beside PollFrom, <YourPoll> an IInboundPoll<TRecord> of the source's record; "
        + "or o.HeldBy<<YourSocketPort>>(<YourTerm>, \"<your-socket-queue>\") beside HoldFrom, for a vendor that pushes over a socket.");

    public static readonly RunTimeCheck HeldUnderParent = new(Area,
        "The inbound source {0} holds its connections open from {1}, whose table is isolated under a parent: its holder's credential is read as the connection, "
        + "and a parent's level reads only in a transaction that can't hold the holder's claim. Fix: hold it from a scope's, a partition's or the platform's root, "
        + "o.HoldFrom<<YourRoot>>(where: r => r.<YourEnabled>), its table isolated by EnableScopeIsolation, EnableScopePartitionIsolation or ShareAcrossScopes.");

    public static readonly RunTimeCheck HeldQueueShared = new(Area,
        "The inbound sources {0} and {1} share a queue between one's socket holders and the other's deliveries: each holder takes a worker for its term, "
        + "so the deliveries and their supervisor would wait behind it. Fix: give the holders a queue of their own, o.HeldBy<<YourSocketPort>>(<YourTerm>, \"<your-socket-queue>\"), "
        + "apart from every source's Queue.");

    public static readonly RunTimeCheck HeldFromSettings = new(Area,
        "The inbound source {0} is held open (HeldBy), but connects with Connect: a connection the app's settings hold has no row Levee claims, binds and fences its holder by. "
        + "Fix: connect from the connection's root, o.HoldFrom<<YourRoot>>(where: r => r.<YourEnabled>) beside HeldBy.");

    public static readonly RunTimeCheck HeldByBody = new(Area,
        "The inbound source {0} is held open, but tells deliveries apart by their body's hash (IdentifyByBody): a socket's envelope is named by the vendor's id for it, "
        + "so the one it sends again after a holder ends is the same delivery. Fix: drop IdentifyByBody, and name each envelope by the vendor's id in socket.AcceptAsync.");

    public static readonly RunTimeCheck HeldByUnmarked = new(Area,
        "The inbound source {0} is held by {1}, which isn't an interface marked [Port(RunsLong = true)] (and not Many): its adapter holds the vendor's socket for "
        + "minutes outside any transaction, as a long step, bound by the generated composition. "
        + "Fix: [Port(RunsLong = true)] public interface <YourSocketPort> : IInboundSocket; in Application, implemented by its adapter, and o.HeldBy<<YourSocketPort>>(<YourTerm>, \"<your-socket-queue>\").");

    public static readonly RunTimeCheck HeldOutOfBounds = new(Area,
        "The inbound source {0}'s held socket is out of bounds: its term from a minute to a day, and its holders on a queue named and apart from the source's Queue ({1}), "
        + "since each holder takes a worker for its term. Fix: o.HeldBy<{2}>(TimeSpan.FromHours(1), \"<your-socket-queue>\"), that queue worked with a worker for "
        + "each connection a node may hold.");

    public static readonly RunTimeCheck PollFromSettings = new(Area,
        "The inbound source {0} is polled, but connects with Connect: a connection the app's settings hold has no row Levee enumerates, binds and keeps a cursor for. "
        + "Fix: connect from the connection's root, o.ConnectFrom<<YourRoot>, <YourWebhookKey>>(...) beside PolledBy, or o.PollFrom<<YourRoot>>(where: ...) for a vendor with no webhook.");

    public static readonly RunTimeCheck PollByBody = new(Area,
        "The inbound source {0} is polled, but tells deliveries apart by their body's hash (IdentifyByBody): a polled event re-encoded wouldn't be the webhook's delivery it is. "
        + "Fix: name each event by the vendor's id, in EventId and in each InboundPolled, and drop IdentifyByBody; or poll a source that names its events.");

    public static readonly RunTimeCheck PollOfAnother = new(Area,
        "The inbound source {0} is polled by {1}, which isn't an IInboundPoll<{2}>: what it reads wouldn't be the source's record. "
        + "Fix: implement IInboundPoll<{2}> in {1}, its PollAsync answering an InboundPage<{2}>.");

    public static readonly RunTimeCheck PollWrites = new(Area,
        "{0} was sent from a vendor's poll, but it writes: a poll reads the vendor, and what it finds is kept and then processed. "
        + "Fix: send a read from PollAsync with poll.ReadAsync(...), and the write from the source's DeliverAsync with WriteAsync(step, ...).");

    public static readonly RunTimeCheck NotAWebhook = new(Area,
        "{0} is mapped as a webhook, but its source takes none: it polls a vendor with no webhook (PollFrom), or verifies nothing. "
        + "Fix: drop MapLeveeWebhook<{0}>, since its connections are polled; or connect it from its root's webhook key, o.ConnectFrom<<YourRoot>, <YourWebhookKey>>(...).");

    public static readonly RunTimeCheck RootKeyNotASlot = new(Area,
        "The inbound source {0}'s ConnectFrom names {1} as a webhook key, which isn't one of {3}'s own Sealed<{2}> properties, each once: Levee opens "
        + "the keys from the row's own columns, never a value computed from them. Fix: name each property itself, [r => r.<YourKeySlot>, r => r.<YourOtherKeySlot>].");

    public static readonly RunTimeCheck RootSecretNotAMember = new(Area,
        "The inbound source {0}'s ConnectFrom reads its key as {1}, which isn't one of {2}'s members: the key is read from the opened record by "
        + "name, never computed. Fix: name the member itself, k => k.<YourSecret>, one of {2}'s positional parameters.");

    public static readonly RunTimeCheck RootSecretNotSecret = new(Area,
        "The inbound source {0}'s ConnectFrom reads its key from {1}.{2}, which isn't [Secret]: what verifies a vendor's deliveries is never "
        + "printed, answered or audited. Fix: mark it, [property: Secret] string {2}, in {1}, the webhook key's own [Credential] record.");

    public static readonly RunTimeCheck RootAccountNotAProperty = new(Area,
        "The inbound source {0}'s ConnectFrom reads the vendor's account as {1}, which isn't one of {2}'s own properties: it's read from the "
        + "row's column, as the database holds it. Fix: name the property itself, account: r => r.<YourVendorAccount>.");

    public static readonly RunTimeCheck RootUnstored = new(Area,
        "The inbound source {0} connects from {1}, but no store of Levee's reads it here. Fix: AddLeveePostgres<<YourDbContext>>() in every Host "
        + "that accepts or processes its deliveries, its context mapping {1}.");

    public static readonly RunTimeCheck KeptUnrooted = new(Area,
        "The inbound source {0} kept a delivery for a root none of its roots here ({1}) is: this Host's configuration hasn't it yet, or it was removed. "
        + "It's tried again, its attempts counting, so a Host that has the root processes it. Fix: run every Host with the source's same roots; "
        + "a delivery whose attempts this spends is replayed once they do.");

    public static readonly RunTimeCheck KeyUnreachable = new(Area,
        "The inbound source {0}'s connection {1} couldn't open its webhook key: the key ring couldn't reach its key (its store, or what protects it, "
        + "didn't answer). The vendor is answered 503, so it tries again. Fix: keep the ring's key store and its protection (the KMS key, Key Vault) "
        + "reachable from every node that accepts deliveries.");

    public static readonly StartupCheck RootUnstoredAtStart = new(Area,
        "The inbound sources {0} connect from an aggregate root, but no store of Levee's reads it here, so none of their deliveries would be "
        + "accepted. Fix: AddLeveePostgres<<YourDbContext>>() in every Host that accepts or processes their deliveries, its context mapping each root.");

    public static readonly StartupCheck HeldPortUnbound = new(Area,
        "The inbound source {0} is held open by {1}, but no adapter of it is bound here, so no holder could run. Fix: reference the Adapter project whose "
        + "[Adapter(TakesCredentials = true)] class implements {1} where this Host composes, so its generated registration binds it.");

    public static readonly RunTimeCheck OutOfBounds = new(Area,
        "The inbound source {0}'s options are out of bounds: MaxAttempts and MaxBytes are 1 or more, Retain and ReplayFor longer than zero, Queue named, and a poll every second or longer. "
        + "Fix: set each within them, or leave it at its default.");

    public static readonly RunTimeCheck Twice = new(Area,
        "The inbound source {0} ({1}) is registered twice, by name or by type: a delivery would be kept under one and processed by the other. "
        + "Fix: register each source once, under a name of its own.");

    public static readonly RunTimeCheck NotRegistered = new(Area,
        "{0} is mapped as a webhook but isn't registered. Fix: AddLeveeInbound<{0}, TRecord>(name, o => o.Connect = ...) where the app composes.");

    public static readonly RunTimeCheck Unsealed = new(Area,
        "The inbound source {0} has nothing to seal a delivery with: Levee's jobs aren't composed here, or have no args protector. "
        + "Fix: reference the Oxbow.DataProtection package where the app composes, at the version of Oxbow Levee.Oxbow takes, and call AddLeveeOxbow(...).AddLeveeJobs().AddArgsEncryption(...), "
        + "over a key ring every node shares, in every Host that accepts or processes deliveries.");

    public static readonly RunTimeCheck ParentUnheld = new(Area,
        "The inbound source {0}'s connection is bound under the parent {2}, but its caller, a {1}, isn't held to that parent: its writes would run where nothing holds them. "
        + "Fix: make the connection's caller an IParentScopedPrincipal whose ParentKey is the binding's parent.");

    public static readonly RunTimeCheck PlatformNotSystem = new(Area,
        "The inbound source {0}'s connection is bound to the platform, but its caller, a {1}, isn't the system: a vendor account the platform holds acts for no tenant or member. "
        + "Fix: make the connection's caller a SystemPrincipal named for the vendor's account (new SystemPrincipal(\"<vendor account>\")), where the app composes.");

    public static readonly RunTimeCheck HandedFromTenant = new(Area,
        "A vendor's delivery bound to a tenant's scope, a partition or a parent was handed to {0}: only a delivery bound to the platform is handed a partition, since any other's binding already holds where it writes. "
        + "Fix: send its operations where its binding holds them, each naming its scope in its input; hand a delivery off only from a connection bound to the platform.");

    public static readonly RunTimeCheck HandedMidSend = new(Area,
        "A vendor's delivery's hook handed it to a partition while it sent {0}: what a send opens (a stream) would go on where it was opened, on either side of the handoff. "
        + "Fix: await each send and the handoff in turn: await send.HandToAsync(<yourPartition>, ct), then the sends that write there.");

    public static readonly RunTimeCheck ReadWrites = new(Area,
        "{0} was sent as a delivery's read, but it writes: a write sent so would run again on every attempt. Fix: send it with WriteAsync(step, ...), as a named step.");

    public static readonly RunTimeCheck WriteIsRead = new(Area,
        "Step {0} sends {1} as a write, but it only reads. Fix: ReadAsync for a read, or DecideAsync(step, ...) for one whose answer decides what follows.");

    public static readonly RunTimeCheck DecisionUnreadable = new(Area,
        "Step {0}'s decision {1} isn't one a delivery can record and read back: {2}. Fix: decide on a record of the contract language.");

    public static readonly RunTimeCheck SentAsAnother = new(Area,
        "{0}, run for a vendor's delivery, sent {1} as a {2}, not as the delivery's caller: it would run outside the delivery's binding and attempt, and again if the delivery does. "
        + "Fix: send it as the delivery's caller, from the hook with InboundSender.WriteAsync(step, ...) or ReadAsync(...), from a poll with InboundPoll.ReadAsync(...), "
        + "from a handler, a stream, or a job or process the delivery enqueued or started with its context.Principal; or keep the write in its handler's own transaction.");

    public static readonly RunTimeCheck OutsideHandler = new(Area,
        "A vendor's deliveries were {0} outside an operation's handler (an access policy, an admission, a task left running), where no transaction or scope holds what's reached. "
        + "Fix: take IInboundDeliveries in the handler of the operation that reads or replays them.");

    public static readonly RunTimeCheck ReplayFromRead = new(Area,
        "{0} replays a vendor's delivery, but declares only reads: a replay queues the delivery's processing again. "
        + "Fix: declare the operation a write (Effects = Effects.Write, Idempotency = Idempotency.Idempotent), and replay from its handler.");

    public static readonly StartupCheck UnsealedAtStart = new(Area,
        "The inbound sources {0} keep what they accept sealed, and Levee's jobs here have no args protector: nothing would seal a delivery or what its processing keeps, so the app doesn't start. "
        + "Fix: reference the Oxbow.DataProtection package where the app composes, at the version of Oxbow Levee.Oxbow takes, and call AddLeveeOxbow(...).AddLeveeJobs().AddArgsEncryption(...), "
        + "over a key ring every node shares, in every Host that accepts or processes deliveries.");
}

/// <summary>
/// A delivery's binding as a job or a process it enqueued or started keeps it, so the run is held where the delivery was:
/// never handed, since a delivery handed to a partition enqueues nothing.
/// </summary>
internal sealed record DeliveryBound(string Namespace, string? Scope, string? Parent, string? Partition, string? HandedTo)
{
    public static DeliveryBound? Of(Principal principal) => Dispatcher.DeliveryBinding(principal) is { } binding
        ? new(binding.Namespace, binding.Scope, binding.Parent, binding.Partition, binding.HandedTo)
        : null;

    public void Hold(Principal principal) =>
        Dispatcher.BindToDelivery(principal, InboundBinding.Kept(Namespace, Scope, Parent, Partition) with { HandedTo = HandedTo });
}

public sealed partial class Dispatcher
{
    // A delivery's caller, held to the binding its delivery was accepted under, by whatever path it reaches the dispatcher.
    private static readonly ConditionalWeakTable<Principal, InboundBinding> Bound = [];

    /// <summary>
    /// Holds every operation <paramref name="principal"/> sends, reads included, to <paramref name="binding"/>: its scope, a
    /// scope of its partition, a partition of its parent (the unit of work pins which), or, bound to the platform, no tenant's scope (a <c>Platform</c>
    /// or <c>Unscoped</c> operation) or, once handed, a scope of the partition it was handed to, before its handler reads anything.
    /// </summary>
    internal static void BindToDelivery(Principal principal, InboundBinding binding) => Bound.AddOrUpdate(principal, binding);

    /// <summary>The binding <paramref name="principal"/>'s delivery holds it to; null when it sends for none.</summary>
    internal static InboundBinding? DeliveryBinding(Principal principal) => Bound.TryGetValue(principal, out var binding) ? binding : null;

    /// <summary>
    /// What a delivery handed to a partition may not enqueue: a handoff is its attempt's alone, and a job runs later, outside
    /// that attempt.
    /// </summary>
    internal static Error? HandedOff(string operation, Principal principal) =>
        IsHanded(principal)
            ? Error.Forbidden(LeveeErrors.ScopeViolation, $"{operation} is enqueued by a vendor's delivery handed to a partition, which nothing holds there as the job runs.")
            : null;

    /// <summary>Whether <paramref name="principal"/> sends for a platform's delivery its hook handed to a partition.</summary>
    internal static bool IsHanded(Principal principal) => Bound.TryGetValue(principal, out var binding) && binding.Handed;

    /// <summary>
    /// A delivery's hook, its handlers and the streams they open send only as the delivery's caller: one sent as anyone else
    /// (a record a Composition class sends as the system) would run with none of the delivery's holds (its binding, its
    /// attempt, its step's key). A bug, thrown before its handler runs.
    /// </summary>
    private static void HoldToDelivery(OperationDescriptor descriptor, Observation observed, Principal principal)
    {
        if (observed.Caller is ({ } caller, var name) && Bound.TryGetValue(caller, out _) && !ReferenceEquals(caller, principal))
        {
            throw new InvalidOperationException(InboundChecks.SentAsAnother.Format(name, descriptor.Name, principal.GetType().Name));
        }
    }

    private static Result<WorkScope> HoldToBinding(Result<WorkScope> scoped, OperationDescriptor descriptor, Principal principal)
    {
        if (!scoped.IsSuccess || !Bound.TryGetValue(principal, out var binding))
        {
            return scoped;
        }
        var scope = scoped.Value;
        var fits = binding.AtPlatform
            ? binding.Handed
                ? scope.Partition == binding.HandedTo && !scope.Unscoped && scope.Parent is null
                // Handed on an earlier attempt: it reads at the platform's level to route again, and writes only once handed.
                : (scope.Platform || scope.Unscoped) && (descriptor.ReadOnly || binding.HandedTo is null)
            : binding.Scope is { } key
                ? scope.Key == key && !scope.Unscoped && scope.Parent is null
                : binding.Partition is { } partition
                ? scope.Partition == partition && !scope.Unscoped && scope.Parent is null
                : principal is IParentScopedPrincipal held && held.ParentKey == binding.Parent
                  && !scope.Unscoped && (scope.Parent == binding.Parent || (scope.Parent is null && scope.Key is not null));
        return fits
            ? scoped
            : Error.Forbidden(LeveeErrors.ScopeViolation,
                $"{descriptor.Name} would run {(scope.Key is { } where ? $"in {where}" : scope.Parent is { } parent ? $"at {parent}'s level" : scope.Unscoped ? "in no one's scope" : "across every scope")}, "
                + (binding.HandedTo is not null ? "outside the partition its vendor's delivery was handed to." : "outside where its vendor's delivery was accepted."));
    }
}
