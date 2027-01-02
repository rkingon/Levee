using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.Inbound;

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

    /// <summary>Its root's row's holder as it was accepted (0.17.0); null for none, as every delivery from before.</summary>
    public string? Holder { get; init; }

    /// <summary>The binding it was accepted under: what its processing is held to, whatever its connection binds now.</summary>
    public InboundBinding Binding => InboundBinding.Kept(Namespace, Scope, Parent, Partition, Holder);

    // A platform's delivery binds only the system: a same-named caller of another kind isn't who it was accepted as. One
    // accepted before a partition's root bound the partition whole binds it still, held as it was to the partition's own key.
    public bool Binds(Principal caller, InboundBinding binding) =>
        caller.Subject == Subject && binding.Namespace == Namespace && binding.Parent == Parent && binding.Holder == Holder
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
    /// Whether a delivery may be kept under <paramref name="binding"/>: its partition held from its ending until the unit commits,
    /// false where it was ended. Asked first in the unit, before its root's row is held.
    /// </summary>
    Task<bool> LiveAsync(InboundBinding binding, CancellationToken ct);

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
    /// a cursor whose row is gone or rebound, or a child no longer listed under its listed root, <paramref name="dead"/>, and one
    /// of <paramref name="standing"/> whose binding its root's grant no longer holds, are swept unless they changed since.
    /// </summary>
    Task<IReadOnlyList<(string Namespace, string Child)>> PollDueAsync(string jobs, string source, string queue, IReadOnlyList<PollTarget> targets,
        IReadOnlyList<PollCursor> dead, IReadOnlyList<(PollCursor Cursor, RootGrant? Grant)> standing, TimeSpan stale, CancellationToken ct);

    /// <summary>The source's cursors, each its row's version, as this transaction's snapshot has them.</summary>
    Task<IReadOnlyList<PollCursor>> PollCursorsAsync(string source, CancellationToken ct);

    /// <summary>
    /// The connection's or child's lease, bound to <paramref name="grant"/> as it stands (its cursor read from nothing where it was
    /// bound to another), unless another poll holds it or it's backing off: null then.
    /// </summary>
    Task<PollClaim?> PollClaimAsync(string source, string @namespace, string child, string connection, TimeSpan lease, RootGrant? grant, CancellationToken ct);

    /// <summary>
    /// The page a claim read, each event kept as a webhook's is, and the cursor advanced to <paramref name="next"/>, the next poll
    /// due after <paramref name="wait"/> (null: at the next fan-out): only while the claim is still this one's and live and the
    /// cursor what its poll started from, bound to what <paramref name="grant"/> stands under now; false, keeping nothing, otherwise.
    /// </summary>
    Task<(bool Held, int Accepted, int Duplicates, IReadOnlyList<string> Reopened)> PollAcceptAsync(string jobs, string source, InboundBinding binding, string child,
        PollClaim claim, string? next, TimeSpan? wait, IReadOnlyList<(Guid Id, string KeyKind, string Key, string Payload)> events, string connection, string subject,
        string queue, int maxAttempts, RootGrant? grant, CancellationToken ct);

    /// <summary>A refused poll backing its connection or child off, fenced as an accept is; false when the claim or its binding isn't this one's.</summary>
    Task<bool> PollRefusedAsync(string source, string @namespace, string child, PollClaim claim, TimeSpan every, RootGrant? grant, CancellationToken ct);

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

/// <summary>
/// A polled connection's or child's cursor as a fan-out read it: its namespace, its child, its row's version, what its sweep
/// requires unchanged, and its root's key.
/// </summary>
internal sealed record PollCursor(string Namespace, string Child, string Version, string Connection);

/// <summary>
/// A connection's lease, as its claim took it: the token every write of the poll's is fenced by, the cursor it read from, and
/// under a grant the generation each provider's consent stood at as it was claimed (null for a root with no grant).
/// </summary>
internal sealed record PollClaim(Guid Token, string? Cursor)
{
    public IReadOnlyDictionary<string, long>? Consents { get; init; }
}

/// <summary>
/// A root's OAuth grant as a poll binds to it: the row as the grant store names it, and the grant on it now, null where it
/// has none. Null itself for a root whose type keeps no grant.
/// </summary>
internal sealed record RootGrant(string Row, Guid? Grant)
{
    /// <summary>The grant as the store keys it, or empty where the row has none.</summary>
    public string Ledger => Grant is { } grant ? $"{Row}/{grant:D}" : "";
}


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

/// <summary>
/// A delivery taken from the vendor: its connection read once, its signature verified with that connection's material, its
/// source's filter asked whether it's kept, its event named from what the signature covers, then kept, sealed, with its
/// processing job, in a transaction of Levee's own.
/// </summary>
internal sealed partial class InboundAcceptor(IServiceScopeFactory scopes, Dispatcher dispatcher, IEnumerable<InboundSource> sources, TimeProvider time,
    IServiceProvider root, ILogger<InboundAcceptor> log) : IWebhookAcceptor
{
    private static readonly SystemPrincipal Inbox = new("levee.inbound");

    private readonly Dictionary<Type, InboundSource> _sources = sources.ToDictionary(s => s.Type);

    public InboundSource Find(Type source) =>
        _sources.TryGetValue(source, out var found) ? found : throw new InvalidOperationException(InboxChecks.NotRegistered.Format(source.Name));

    public async Task<InboundAnswer> AcceptAsync(InboundSource source, string connection, InboundEnvelope envelope, CancellationToken ct, string? rootName = null)
    {
        var answer = await AnswerAsync(source, connection, rootName, envelope, ct);
        Telemetry.Delivery(source.Name, answer.ToString().ToLowerInvariant(), log);
        return answer;
    }

    private async Task<InboundAnswer> AnswerAsync(InboundSource source, string connection, string? rootName, InboundEnvelope envelope, CancellationToken ct)
    {
        var queue = root.GetService<IInboundQueue>() is { Seal: { } seal } held ? (held.Table, seal) : throw new InvalidOperationException(InboxChecks.Unsealed.Format(source.Name));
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
        if (source.Filters && !await KeepsAsync(source, connection, found, envelope, ct))
        {
            return InboundAnswer.Declined;
        }
        var (kind, key) = InboxEntry.Key(source.EventId(services.ServiceProvider, envelope), envelope.Body.Span, source.Options.IdentifyByBody);
        try
        {
            // Inside the try: a ring that can't seal now is the inbox unavailable, answered 503 like a store that's down.
            var payload = InboxEntry.Payload(queue.seal, envelope.Body.Span);
            var (live, duplicate, reopened) = await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), Inbox, "a vendor's delivery", async (unit, token) =>
            {
                var inbox = unit.GetRequiredService<IInbox>();
                if (!await inbox.LiveAsync(found.Binding, token))
                {
                    return (false, false, false);
                }
                await inbox.OwnAsync(token);
                var (_, duplicate, reopened) = await inbox.AcceptAsync(queue.Table, Guid.CreateVersion7(), source.Name, found.Binding, kind, key, connection,
                    found.Caller.Subject, payload, source.Options.Queue, source.Options.MaxAttempts, token);
                return (true, duplicate, reopened);
            }, ct);
            // Its partition ended: answered as kept, so the vendor stops sending it, with nothing kept.
            if (!live)
            {
                return InboundAnswer.Declined;
            }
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
            throw new InvalidOperationException(InboxChecks.ParentUnheld.Format(source.Name, caller.GetType().Name, parent));
        }
        if (binding.AtPlatform && caller is not SystemPrincipal)
        {
            throw new InvalidOperationException(InboxChecks.PlatformNotSystem.Format(source.Name, caller.GetType().Name));
        }
        // Both ways: a held caller on an unheld binding would run held while its receipt reads as the scope's.
        if (Dispatcher.HeldBy(caller) is var holding && (holding != binding.Holder || (holding is not null && (caller as IScopedPrincipal)?.ScopeKey != binding.Scope)))
        {
            throw new InvalidOperationException(InboxChecks.HolderUnbound.Format(source.Name, caller.GetType().Name, holding ?? "none",
                binding.Holder is { } holder ? $"{holder} in {binding.Scope}" : "no holder"));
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
internal sealed class InboundAtStart : ILeveeStartCheck
{
    public static readonly InboundAtStart Instance = new();

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var names = services.GetServices<InboundSource>().Select(s => s.Name).ToList();
        var problems = new List<string>();
        if (names.Count > 0 && services.GetService<IInboundQueue>() is not { Seal: not null })
        {
            problems.Add(InboxChecks.UnsealedAtStart.Format(string.Join(", ", names)));
        }
        if (services.GetServices<InboundSource>().Where(s => s.Options.Roots.Count > 0)
                .Select(s => $"{s.Name} ({string.Join(", ", s.Options.Roots.Select(r => r.Type.Name))})").ToList() is { Count: > 0 } rooted)
        {
            // The roots are read through the operation's own context, which only Levee's Postgres store registers.
            if (services.GetService<IServiceProviderIsService>()?.IsService(typeof(DbContext)) != true)
            {
                problems.Add(InboxChecks.RootUnstoredAtStart.Format(string.Join(", ", rooted)));
            }
        }
        // Resolved as each holder's long step starts: unbound, every holder would fail, each supervised start after the last.
        var known = services.GetService<IServiceProviderIsService>();
        foreach (var held in services.GetServices<InboundSource>().Where(s => s.Options.Socket is { } socket && known?.IsService(socket.Port) == false))
        {
            problems.Add(InboxChecks.HeldPortUnbound.Format(held.Name, held.Options.Socket!.Port.Name));
        }
        return Task.FromResult<IReadOnlyList<string>>(problems);
    }
}
