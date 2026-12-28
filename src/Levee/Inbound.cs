using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Levee;

/// <summary>
/// A vendor's deliveries to the platform (an inbound text, a payment's event), declared once in a Projection: how one is
/// verified, which event it is, and what it sends through the pipeline. Levee keeps each verified delivery before the vendor
/// is answered, then processes it as the connection it came for, through <see cref="IInboundHook{TRecord}.DeliverAsync"/>, at least once.
/// </summary>
/// <typeparam name="TRecord">The vendor's payload, read tolerantly: a member the vendor adds still reaches the hook.</typeparam>
[Brief("A vendor's webhook (a signed callback: an inbound text, a payment's event)",
    Shape = "An IInboundSource<TRecord> in a Projection (EventId from what the signature covers, Verify, DeliverAsync through InboundSender.DecideAsync or WriteAsync(step, write)), registered with AddLeveeInbound<TSource, TRecord>(name, o => o.ConnectFrom<TRoot, TKey>(...)) where the app composes, mapped in the Host by builder.AddLeveeHost(o => o.Webhook<YourSource>(\"/webhooks/<your-vendor>/{connection}\")). Never a signature checked in the operation, or operations sent from the request.",
    Index = "an `IInboundSource<TRecord>`, registered with `AddLeveeInbound`",
    Doc = "docs/inbound.md#You write")]
public interface IInboundSource<in TRecord> : IInboundHook<TRecord>
    where TRecord : class
{
    /// <summary>
    /// The vendor's id for the event, read from what its signature covers (a signed header, a member of the raw body), never
    /// the bound record: a delivery whose payload doesn't bind still has one. Null when there's none, which keeps the
    /// delivery unprocessed, unless the source identifies deliveries by their body (<see cref="InboundOptions.IdentifyByBody"/>).
    /// </summary>
    string? EventId(InboundEnvelope envelope);

    /// <summary>
    /// Whether the vendor signed <paramref name="envelope"/> with the connection's <paramref name="material"/>: a secret's signature
    /// compared in constant time, every key tried, its timestamp's skew bounded where the vendor signs one
    /// (<see cref="InboundSignatures"/>). Where accounts share material, also whether the account the envelope names is the connection's.
    /// </summary>
    bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now);
}

/// <summary>
/// What a vendor's delivery does in the platform, whichever way it came in: a webhook's source (<see cref="IInboundSource{TRecord}"/>)
/// is one. A vendor with no webhook implements this alone, its connections polled (<c>InboundOptions.PollFrom</c>).
/// </summary>
public interface IInboundHook<in TRecord>
    where TRecord : class
{
    /// <summary>
    /// What the delivery does in the platform, sent through <paramref name="send"/> as its connection: run again until it
    /// succeeds, refuses, or its attempts are spent, so each write is a named step answered what it committed. A refusal ends
    /// the delivery, kept and replayable; a failure that may pass (<see cref="Error.Transient"/>) tries it again later.
    /// </summary>
    Task<Result<Unit>> DeliverAsync(TRecord record, InboundDelivery delivery, InboundSender send, CancellationToken ct);
}

/// <summary>
/// A webhook source's check of a verified delivery before the inbox keeps it, implemented beside <see cref="IInboundSource{TRecord}"/>:
/// a vendor whose webhooks are account-wide sends what isn't the app's too, and a delivery it declines is answered 2xx and
/// keeps nothing, no row, no dedupe marker and no job. Bounded by <see cref="InboundOptions.FilterTimeout"/>; a check that
/// doesn't decide in time, throws, or whose read fails keeps the delivery, as one without a filter would.
/// </summary>
[Brief("A vendor's webhook whose deliveries aren't all the app's (an account-wide webhook), declined before they're kept",
    Shape = "IInboundFilter<TRecord> on the source beside IInboundSource<TRecord>: KeepsAsync(record, arrival, ct) answers false for a delivery that isn't the app's, from the record or one read, arrival.ReadAsync(new <YourLookup>(<YourArguments>), ct). Never a filter in DeliverAsync after the delivery is kept, or a write, a job or a vendor's send from the check.",
    Index = "`IInboundFilter<TRecord>` on the source, `arrival.ReadAsync` its one lookup",
    Doc = "docs/inbound.md#Declined before it's kept")]
public interface IInboundFilter<in TRecord>
    where TRecord : class
{
    /// <summary>
    /// Whether the inbox keeps this delivery, verified and read as <typeparamref name="TRecord"/>: false declines it. What it
    /// reads it reads through <see cref="InboundArrival.ReadAsync{TResult}"/> as the connection; nothing it runs writes,
    /// enqueues or sends to a vendor.
    /// </summary>
    Task<bool> KeepsAsync(TRecord record, InboundArrival arrival, CancellationToken ct);
}

/// <summary>
/// A verified delivery as a source's filter sees it, before anything of it is kept: the connection its route named, bound as it
/// would be processed, its envelope, and its one way to read, as the connection.
/// </summary>
public sealed class InboundArrival
{
    private readonly Dispatcher _dispatcher;
    private readonly Principal _caller;
    private readonly InboundFiltering _filtering;

    internal InboundArrival(Dispatcher dispatcher, Principal caller, InboundFiltering filtering, string connection, InboundBinding binding, InboundEnvelope envelope,
        string? root)
    {
        _dispatcher = dispatcher;
        _caller = caller;
        _filtering = filtering;
        Connection = connection;
        Binding = binding;
        Envelope = envelope;
        Root = root;
    }

    /// <summary>The connection, as the route named it (<c>{connection}</c>).</summary>
    public string Connection { get; }

    /// <summary>Where the connection's deliveries are processed: what a lookup the filter keeps of its own is keyed by.</summary>
    public InboundBinding Binding { get; }

    /// <summary>The partition the connection's root is bound to, as <see cref="InboundDelivery.Partition"/>; null for a connection bound otherwise.</summary>
    public string? Partition => Binding.Partition;

    /// <summary>The name of the root the connection is, as <see cref="InboundDelivery.Root"/>; null for a source's only unnamed root.</summary>
    public string? Root { get; }

    /// <summary>The delivery as the vendor sent it, verified.</summary>
    public InboundEnvelope Envelope { get; }

    /// <summary>
    /// A read, sent as the connection and held to where its deliveries are bound. A write is refused; and one that fails, a
    /// read it sends included, keeps the delivery whatever the filter answers.
    /// </summary>
    public async Task<Result<TResult>> ReadAsync<TResult>(IOperation<TResult> read, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(read);
        // Whatever flow it's called from: an arrival handed to a worker of the app's still only reads.
        using (AmbientOperation.Filters(_filtering))
        {
            return await _dispatcher.SendAsync(read, _caller, ct);
        }
    }
}

/// <summary>
/// A source's filter as it runs, in its flow alone (<see cref="AmbientOperation.Filtering"/>): whether what it sent still runs,
/// and whether any of it failed or was refused, which keeps the delivery whatever the filter answers. Its sends take units of
/// what all the source's filters have running, each filter and each read, up to the bound.
/// </summary>
internal sealed class InboundFiltering(string source, StrongBox<int> units, int bound)
{
    private int _failed;
    private int _sending;

    public string Source { get; } = source;

    public bool Failed => Volatile.Read(ref _failed) == 1;

    public bool Sending => Volatile.Read(ref _sending) > 0;

    public void Fail() => Volatile.Write(ref _failed, 1);

    /// <summary>A send of the filter's, at any depth, taking a unit until it ends; false, failing the filter, past the bound.</summary>
    public bool Began()
    {
        if (!Take(units, bound))
        {
            Fail();
            return false;
        }
        Interlocked.Increment(ref _sending);
        return true;
    }

    public void Ended()
    {
        Interlocked.Decrement(ref _sending);
        Interlocked.Decrement(ref units.Value);
    }

    /// <summary>A unit of <paramref name="units"/>, unless <paramref name="bound"/> are taken.</summary>
    public static bool Take(StrongBox<int> units, int bound)
    {
        if (Interlocked.Increment(ref units.Value) <= bound)
        {
            return true;
        }
        Interlocked.Decrement(ref units.Value);
        return false;
    }

    /// <summary>A refusal of what a filter may not do, failing its lookup before it's thrown: a filter that catches it still keeps.</summary>
    public InvalidOperationException Refuse(string message)
    {
        Fail();
        return new InvalidOperationException(message);
    }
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

    /// <summary>
    /// The vendor's account the connection is, where one key signs several accounts' deliveries (one vendor account's key
    /// across every organization's profile): <see cref="IInboundSource{TRecord}.Verify"/> compares it with the account the
    /// signed envelope names. Null where the connection's keys are its own.
    /// </summary>
    public string? Account { get; init; }

    public override string ToString() => $"[{Keys.Count} key{(Keys.Count == 1 ? "" : "s")}]";
}

/// <summary>
/// Where a connection's deliveries are processed, decided as each is accepted and required again as it's processed: a
/// connection reassigned or moved since isn't processed as whoever holds it now.
/// </summary>
public sealed record InboundBinding
{
    private InboundBinding(string @namespace, string? scope, string? parent, string? partition = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(@namespace);
        Namespace = @namespace;
        Scope = scope;
        Parent = parent;
        Partition = partition;
    }

    /// <summary>
    /// The connection's deliveries for as long as one owner holds it: the same through a rotated secret, new once it's
    /// reassigned, so an event id its last owner's vendor account used is another delivery under the new one.
    /// </summary>
    public string Namespace { get; }

    /// <summary>The scope its writes run in; null when they run in partitions of <see cref="Parent"/>, in a partition's scopes, or at the platform's level.</summary>
    public string? Scope { get; }

    /// <summary>The parent its writes run under (an organization's connection, its texts routed to a project); null otherwise.</summary>
    public string? Parent { get; }

    /// <summary>
    /// The partition its writes run in, any of its subscopes or the partition's own key, the hook naming which; null otherwise.
    /// Levee's alone: a root its table isolates by partition (<c>EnableScopePartitionIsolation</c>) is every subscope's.
    /// </summary>
    internal string? Partition { get; }

    /// <summary>Bound to no tenant: <see cref="Platform"/>'s.</summary>
    internal bool AtPlatform => Scope is null && Parent is null && Partition is null;

    /// <summary>The one partition a platform's delivery was handed to, as the inbox records it (<see cref="InboundSender.HandToAsync"/>); null before.</summary>
    internal string? HandedTo { get; init; }

    /// <summary>This attempt has handed the delivery to <see cref="HandedTo"/>: everything it sends from here runs in that partition.</summary>
    internal bool Handed { get; init; }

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
    /// <c>Platform</c> or <c>Unscoped</c>, until its hook hands it to one partition (<see cref="InboundSender.HandToAsync"/>).
    /// </summary>
    public static InboundBinding Platform(string @namespace) => new(@namespace, null, null);

    /// <summary>Processed in any scope of <paramref name="partition"/>, as the caller its principal is.</summary>
    internal static InboundBinding InPartition(string @namespace, string partition)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(partition);
        return partition.Contains(WorkScope.PartitionSeparator, StringComparison.Ordinal)
            ? throw new ArgumentException($"A partition holds no '{WorkScope.PartitionSeparator}': '{partition}'.", nameof(partition))
            : new(@namespace, null, null, partition);
    }

    /// <summary>
    /// The holder its scope's writes run as (<see cref="IHeldPrincipal"/>): its root's row's, where its table is held by holder; null
    /// otherwise. Levee's alone: only a root's row names one.
    /// </summary>
    internal string? Holder { get; init; }

    /// <summary>A binding as the inbox kept it.</summary>
    internal static InboundBinding Kept(string @namespace, string? scope, string? parent, string? partition, string? holder = null) =>
        new(@namespace, scope, parent, partition) { Holder = holder };
}

/// <summary>
/// A connection as the app keeps it, from one lookup: who its deliveries run as, where, and what verifies them. Made where
/// the app composes (<see cref="InboundOptions.Connect"/>), which alone makes a principal.
/// </summary>
public sealed record InboundConnection(Principal Caller, InboundBinding Binding, InboundMaterial Material);

/// <summary>The delivery being processed: which, from where, and which attempt this is, from 1.</summary>
public sealed record InboundDelivery(Guid Id, string Source, string Connection, string EventId, int Attempt, DateTimeOffset ReceivedAt)
{
    /// <summary>
    /// The partition its connection's root is bound to (a table <c>EnableScopePartitionIsolation</c> isolates): the hook sends
    /// into whichever of its scopes it means, <c>WorkScope.Partitioned(delivery.Partition, "live")</c>, and no other partition.
    /// Null for a connection bound otherwise.
    /// </summary>
    public string? Partition { get; init; }

    /// <summary>The name of the root its connection is, where the source connects from several (<c>root:</c>); null for a source's only root.</summary>
    public string? Root { get; init; }
}

/// <summary>A source's settings, where the app composes.</summary>
[Brief("A vendor account's children each polled from a cursor of its own (its numbers, its mailboxes)",
    Shape = "o.PollFrom<TRoot>(where) and o.PolledPer<TRoot, TChild>(c => c.<YourRootKey>, c => c.<YourVendorName>, where) on the source: each child its own cursor, lease and back-off, InboundPoll.Child naming it. No cursor table or poll job of the app's.",
    Index = "`o.PolledPer<TRoot, TChild>(...)`",
    Doc = "docs/inbound.md#Per child")]
public sealed class InboundOptions
{
    /// <summary>
    /// The connection a delivery names in its route, read once from where the app keeps it: null when there's none (the
    /// vendor is answered 401, or the delivery isn't processed); a throw when it can't be read now (503, or tried again).
    /// </summary>
    public Func<IServiceProvider, string, CancellationToken, ValueTask<InboundConnection?>>? Connect { get; set; }

    /// <summary>
    /// The connection is the app's aggregate root <typeparamref name="TRoot"/>, its key the route's <c>{connection}</c>,
    /// and its webhook key a <see cref="Sealed{TCredential}"/> on it: Levee reads the root in a read-only transaction of its
    /// own, binds its deliveries where the root's table isolates the row (its scope, its parent, or the platform), makes
    /// their caller (<see cref="ConnectionInScope"/>, <see cref="ConnectionUnderParent"/>, or the system for a root shared across scopes), and opens the keys
    /// there, as a delivery is accepted, into the <see cref="InboundMaterial"/> the source verifies with. No code of the
    /// app's opens them.
    /// </summary>
    /// <param name="keys">The root's sealed webhook keys, each a property (<c>r =&gt; r.WebhookKeyA</c>): two while a rotation overlaps, any unset left out.</param>
    /// <param name="secret">The member of <typeparamref name="TKey"/> that's the key, one of its <c>[Secret]</c> parameters (<c>k =&gt; k.Secret</c>).</param>
    /// <param name="text">How that member's text is the key's bytes, as the vendor issued it.</param>
    /// <param name="where">Which roots take deliveries (<c>r =&gt; r.Enabled</c>): one it leaves out is no connection (401).</param>
    /// <param name="account">The root's vendor account, where one key signs several accounts' deliveries: <see cref="InboundMaterial.Account"/>.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0026", Justification = "The overloads differ by a leading string, the root's name, which the unnamed overload's array of keys can't be but for a null, refused by both.")]
    public void ConnectFrom<TRoot, TKey>(Expression<Func<TRoot, Sealed<TKey>?>>[] keys, Expression<Func<TKey, string?>> secret,
        InboundKeyText text = InboundKeyText.Utf8, Expression<Func<TRoot, bool>>? where = null, Expression<Func<TRoot, string?>>? account = null)
        where TRoot : class, IAggregateRoot
        where TKey : class
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(secret);
        _roots.Add(new InboundRoot(typeof(TRoot), typeof(TKey), [.. keys], secret, text, where, account, null));
    }

    /// <summary>
    /// One of several roots the source connects from, named <paramref name="root"/>, as the unnamed <c>ConnectFrom</c> connects
    /// from one: the name is what a poll (<see cref="InboundPoll.Root"/>), a hook (<see cref="InboundDelivery.Root"/>) and
    /// its webhook's route (<c>o.Webhook&lt;TSource&gt;(pattern, root)</c> in <c>AddLeveeHost</c>) say it by, each root's apart.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0026", Justification = "The overloads differ by a leading string, the root's name, which the unnamed overload's array of keys can't be but for a null, refused by both.")]
    public void ConnectFrom<TRoot, TKey>(string root, Expression<Func<TRoot, Sealed<TKey>?>>[] keys, Expression<Func<TKey, string?>> secret,
        InboundKeyText text = InboundKeyText.Utf8, Expression<Func<TRoot, bool>>? where = null, Expression<Func<TRoot, string?>>? account = null)
        where TRoot : class, IAggregateRoot
        where TKey : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(secret);
        _roots.Add(new InboundRoot(typeof(TRoot), typeof(TKey), [.. keys], secret, text, where, account, root));
    }

    /// <summary>
    /// The connection is the app's aggregate root <typeparamref name="TRoot"/>, for a vendor with no webhook: its connections
    /// are polled (<c>PolledBy</c>), each bound and its caller made as <c>ConnectFrom</c> does, with no key.
    /// </summary>
    /// <param name="where">Which roots are polled (<c>r =&gt; r.Enabled</c>): one it leaves out isn't, and its cursor is dropped.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0027", Justification = "Shipped as it is; the named overload's where has no default, so a call with one argument or none binds to this one alone.")]
    public void PollFrom<TRoot>(Expression<Func<TRoot, bool>>? where = null)
        where TRoot : class, IAggregateRoot =>
        _roots.Add(new InboundRoot(typeof(TRoot), null, [], null, InboundKeyText.Utf8, where, null, null));

    /// <summary>
    /// One of several roots the source polls, named <paramref name="root"/>, as the named <c>ConnectFrom</c>'s; <paramref name="where"/>
    /// given, null for every row, so a call of the unnamed overload with one argument binds to it alone.
    /// </summary>
    public void PollFrom<TRoot>(string root, Expression<Func<TRoot, bool>>? where)
        where TRoot : class, IAggregateRoot
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _roots.Add(new InboundRoot(typeof(TRoot), null, [], null, InboundKeyText.Utf8, where, null, root));
    }

    /// <summary>
    /// Each connection of <typeparamref name="TRoot"/> (one of the source's roots) polled per child, a row of
    /// <typeparamref name="TChild"/> under it (a number, a mailbox, a channel; or a sent item whose status is tracked, with
    /// <paramref name="age"/>): each its own cursor, lease and back-off, the poll naming it as <see cref="InboundPoll.Child"/>.
    /// What a child's poll finds is kept in its root's connection, so a webhook's copy of it is the same delivery.
    /// </summary>
    /// <param name="rootKey">The child's property holding its root's key (<c>n =&gt; n.Account</c>).</param>
    /// <param name="name">The child's property the vendor names it by (<c>n =&gt; n.Number</c>): <see cref="InboundPoll.Child"/>.</param>
    /// <param name="where">Which children are polled (<c>n =&gt; n.Active</c>): one it leaves out isn't, and its cursor is dropped.</param>
    /// <param name="age">
    /// The child's property its age is counted from (<c>t =&gt; t.SentAt</c>), for a cadence <see cref="InboundCadence.ByAge"/>:
    /// past its last age, the child isn't polled.
    /// </param>
    public void PolledPer<TRoot, TChild>(Expression<Func<TChild, object?>> rootKey, Expression<Func<TChild, string?>> name,
        Expression<Func<TChild, bool>>? where = null, Expression<Func<TChild, DateTimeOffset>>? age = null)
        where TRoot : class, IAggregateRoot
        where TChild : class
    {
        ArgumentNullException.ThrowIfNull(rootKey);
        ArgumentNullException.ThrowIfNull(name);
        _children.Add(new InboundChildren(typeof(TRoot), typeof(TChild), rootKey, name, where, age));
    }

    /// <summary>
    /// Each connection the root names (<c>ConnectFrom</c>'s, or <c>PollFrom</c>'s) polled every
    /// <paramref name="every"/> by <typeparamref name="TPoll"/>, an <see cref="IInboundPoll{TRecord}"/> of the source's record:
    /// what it reads is kept under the event keys a webhook's deliveries are, so a delivery both bring is one.
    /// </summary>
    public void PolledBy<TPoll>(TimeSpan every)
        where TPoll : class => Poll = new InboundPolling(typeof(TPoll), InboundCadence.Every(every));

    /// <summary>
    /// Each connection, or each child (<see cref="PolledPer{TRoot, TChild}"/>), polled on <paramref name="cadence"/>: by the
    /// child's age (<see cref="InboundCadence.ByAge"/>), a sent item's status often while it's young and less as it ages.
    /// </summary>
    public void PolledBy<TPoll>(InboundCadence cadence)
        where TPoll : class
    {
        ArgumentNullException.ThrowIfNull(cadence);
        Poll = new InboundPolling(typeof(TPoll), cadence);
    }

    /// <summary>
    /// The connection is the app's aggregate root <typeparamref name="TRoot"/>, for a vendor that pushes over a socket and sends no
    /// webhook: its connections are held open (<see cref="HeldBy{TPort}"/>), each bound and its caller made as <c>ConnectFrom</c> does, with no key.
    /// </summary>
    /// <param name="where">Which roots are held (<c>r =&gt; r.Enabled</c>): one it leaves out isn't, and a hold on it ends.</param>
    public void HoldFrom<TRoot>(Expression<Func<TRoot, bool>>? where = null)
        where TRoot : class, IAggregateRoot =>
        _roots.Add(new InboundRoot(typeof(TRoot), null, [], null, InboundKeyText.Utf8, where, null, null));

    /// <summary>
    /// Each connection the root names held open by one node at a time, for <paramref name="term"/> at most, through
    /// <typeparamref name="TPort"/>: a port of the app's marked <c>[Port(RunsLong = true)]</c> deriving <see cref="IInboundSocket"/>,
    /// whose adapter connects, frames the vendor's envelopes into the inbox, acknowledges each once it's kept, and reconnects
    /// until its term ends. Another holder then takes over, as one does a holder that died.
    /// </summary>
    /// <param name="term">How long one holder holds it, from a minute to a day: past it, nothing it brings is kept.</param>
    /// <param name="queue">The queue its holders run on, apart from <see cref="Queue"/>: each takes a worker for its term.</param>
    public void HeldBy<TPort>(TimeSpan term, string queue)
        where TPort : class, IInboundSocket =>
        Socket = new InboundHolding(typeof(TPort), term, queue,
            (context, socket, ct) => context.LongStepAsync<TPort, Unit>("hold", (port, t) => port.HoldAsync(socket, t), ct));

    private readonly List<InboundRoot> _roots = [];

    private readonly List<InboundChildren> _children = [];

    /// <summary>The roots <c>ConnectFrom</c>, <c>PollFrom</c> and <see cref="HoldFrom"/> name, in order: held to their shape where the source is registered.</summary>
    internal IReadOnlyList<InboundRoot> Roots => _roots;

    /// <summary>The source's one root: null for one from settings, or one of several roots.</summary>
    internal InboundRoot? Root => _roots is [var only] ? only : null;

    /// <summary>The children <see cref="PolledPer{TRoot, TChild}"/> names, each attached to its root where the source is registered.</summary>
    internal IReadOnlyList<InboundChildren> Children => _children;

    /// <summary>The poll <c>PolledBy</c> names; null for a webhook alone.</summary>
    internal InboundPolling? Poll { get; private set; }

    /// <summary>How long a poll holds its connection: it's cancelled before this passes, and another may take the connection after.</summary>
    internal TimeSpan PollLease { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>The socket <see cref="HeldBy{TPort}"/> names; null when none is held.</summary>
    internal InboundHolding? Socket { get; private set; }

    /// <summary>How long a holder's claim is live unless it's renewed: how soon a holder that died is replaced.</summary>
    internal TimeSpan SocketLease { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>A term shorter than <see cref="HeldBy{TPort}"/> takes, for a test; null for the one it was given.</summary>
    internal TimeSpan? SocketTerm { get; set; }

    /// <summary>How often the supervisor looks; null for a quarter of the term, from a second to 30.</summary>
    internal TimeSpan? SocketSupervision { get; set; }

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

    /// <summary>
    /// How long a source's filter (<see cref="IInboundFilter{TRecord}"/>) has to decide, from a millisecond to 5 seconds: past it,
    /// the delivery is kept as if the filter had kept it, and its lookup goes on detached, still only reading.
    /// </summary>
    public TimeSpan FilterTimeout { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>How many of a source's filters and the reads they sent run at once, timed out or not: past it, a delivery is kept without one.</summary>
    internal int FiltersAtOnce { get; set; } = 16;

    /// <summary>How the vendor names members on the wire, where its record's <c>[JsonPropertyName]</c> doesn't say; camelCase when unset.</summary>
    public System.Text.Json.Serialization.JsonKnownNamingPolicy Naming { get; set; } = System.Text.Json.Serialization.JsonKnownNamingPolicy.CamelCase;
}

/// <summary>How a webhook key's text, as the vendor issued it, is the key's bytes.</summary>
public enum InboundKeyText
{
    /// <summary>The text's UTF-8 bytes: an HMAC secret the vendor signs with as it's written.</summary>
    Utf8,

    /// <summary>Base64: a key the vendor issues encoded (an Ed25519 public key).</summary>
    Base64,

    /// <summary>A Standard Webhooks secret: <c>whsec_</c>, then base64, as <see cref="InboundSignatures.StandardWebhooks"/> takes it.</summary>
    StandardWebhooks,

    /// <summary>Hex: a key the vendor issues as hex digits (Discord's application public key).</summary>
    Hex,
}

/// <summary>How the vendor writes a signature in its header: <see cref="InboundSignatures.Ed25519(InboundEnvelope, InboundMaterial, DateTimeOffset, string, InboundSignatureText, string, string, TimeSpan?)"/> reads only that.</summary>
public enum InboundSignatureText
{
    Base64,

    Hex,
}

/// <summary>
/// Who a delivery runs as when the connection it came for (<c>InboundOptions.ConnectFrom</c>) is one scope's root: its
/// deliveries run in that scope. Made by Levee alone, as the delivery is verified with the root's own keys, its subject the
/// source and the root's row; sealed, so nothing poses as one. The app's access policy grants it by its <see cref="Source"/>.
/// </summary>
[Brief("A vendor's webhook (a signed callback: an inbound text, a payment's event)",
    Shape = "A [Credential] record ([property: Secret] string Secret) as Sealed<TKey>? WebhookKeyA and WebhookKeyB on the root; o.ConnectFrom<TRoot, TKey>([r => r.WebhookKeyA, r => r.WebhookKeyB], k => k.Secret); the policy grants ConnectionInScope or ConnectionUnderParent. Never a key looked up in Connect.",
    Index = "`o.ConnectFrom<TRoot, TKey>(...)`, its key sealed on the connection",
    Doc = "docs/inbound.md#From a connection")]
public sealed record ConnectionInScope : Principal, IScopedPrincipal, IHeldPrincipal
{
    internal ConnectionInScope(string source, string row, Guid connection, string scope, string? holder = null)
        : base(ConnectionSubject.Of(source, row, connection))
    {
        Source = source;
        Connection = connection;
        Scope = scope;
        Holder = holder ?? "";
    }

    /// <summary>The inbound source the delivery came to, as it's registered.</summary>
    public string Source { get; }

    /// <summary>The root's key: the connection the route named.</summary>
    public Guid Connection { get; }

    public string Scope { get; }

    /// <summary>
    /// The holder the root's row is held by (<c>EnableScopeHolderIsolation</c>), its deliveries run as inside <see cref="Scope"/>;
    /// blank for a row held by none.
    /// </summary>
    // Out of the read cache's serialized caller: its key holds the holder already, by the scope and the delivery's binding, so an
    // unheld connection's key is what it was before holders.
    [System.Text.Json.Serialization.JsonIgnore]
    public string Holder { get; }

    /// <summary>No person's: a vendor's account, recorded as the platform acting, so no drain counts its deliveries as a customer's.</summary>
    public override SubjectKind Kind => SubjectKind.System;

    public override CredentialKind? Credential => CredentialKind.ApiKey;

    string IScopedPrincipal.ScopeKey => Scope;
}

/// <summary>
/// Who a delivery runs as when the connection it came for is a parent's own root (an organization's): its deliveries run in
/// partitions under that parent. Made by Levee alone, as <see cref="ConnectionInScope"/> is.
/// </summary>
public sealed record ConnectionUnderParent : Principal, IParentScopedPrincipal
{
    internal ConnectionUnderParent(string source, string row, Guid connection, string parent)
        : base(ConnectionSubject.Of(source, row, connection))
    {
        Source = source;
        Connection = connection;
        Parent = parent;
    }

    /// <summary>The inbound source the delivery came to, as it's registered.</summary>
    public string Source { get; }

    /// <summary>The root's key: the connection the route named.</summary>
    public Guid Connection { get; }

    public string Parent { get; }

    /// <summary>No person's: a vendor's account, recorded as the platform acting, so no drain counts its deliveries as a customer's.</summary>
    public override SubjectKind Kind => SubjectKind.System;

    public override CredentialKind? Credential => CredentialKind.ApiKey;

    string IParentScopedPrincipal.ParentKey => Parent;
}

/// <summary>A connection's caller's subject: <c>connection/&lt;source&gt;/&lt;schema&gt;.&lt;table&gt;/&lt;key&gt;</c>, each part escaped, so no source or table extends another's prefix.</summary>
internal static class ConnectionSubject
{
    public static string Of(string source, string row, Guid connection) => $"connection/{Uri.EscapeDataString(source)}/{row}/{connection:D}";
}

/// <summary>A root a source connects from, as <c>InboundOptions.ConnectFrom</c> named it, or, with no key, <c>InboundOptions.PollFrom</c>.</summary>
internal sealed class InboundRoot(Type type, Type? key, IReadOnlyList<LambdaExpression> keySelections, LambdaExpression? secretSelection, InboundKeyText text,
    LambdaExpression? where, LambdaExpression? accountSelection, string? name)
{
    public Type Type { get; } = type;

    /// <summary>The name the app gave it (<c>root:</c>): what a poll job, a route and a hook name it by among several.</summary>
    public string? Name { get; } = name;

    /// <summary>Its children, each polled on its own (<see cref="InboundOptions.PolledPer{TRoot, TChild}"/>); null when it's polled whole.</summary>
    public InboundChildren? Children { get; set; }

    public Type? Key { get; } = key;

    /// <summary>Polled alone: no webhook reaches it, and nothing of it is opened.</summary>
    public bool Keyless => Key is null;

    public IReadOnlyList<LambdaExpression> KeySelections { get; } = keySelections;

    public LambdaExpression? SecretSelection { get; } = secretSelection;

    public InboundKeyText Text { get; } = text;

    public LambdaExpression? Where { get; } = where;

    public LambdaExpression? AccountSelection { get; } = accountSelection;

    /// <summary>The key slots' properties, in order; set where the source is registered.</summary>
    public IReadOnlyList<string> Slots { get; private set; } = [];

    public string Secret { get; private set; } = "";

    public string? Account { get; private set; }

    /// <summary>Each selection a member, never computed: held as the source is registered, so the app doesn't compose.</summary>
    public void Hold(string source)
    {
        if (Key is null || SecretSelection is null)
        {
            return;
        }
        if (KeySelections.Count == 0)
        {
            throw new ArgumentException(InboundChecks.RootKeyNotASlot.Format(source, "nothing", Key.Name, Type.Name));
        }
        Slots = [.. KeySelections.Select(k => Property(k) is { } slot && slot.PropertyType == typeof(Sealed<>).MakeGenericType(Key)
            ? slot.Name
            : throw new ArgumentException(InboundChecks.RootKeyNotASlot.Format(source, k, Key.Name, Type.Name)))];
        if (Slots.Distinct(StringComparer.Ordinal).Count() != Slots.Count)
        {
            throw new ArgumentException(InboundChecks.RootKeyNotASlot.Format(source, "one slot twice", Key.Name, Type.Name));
        }
        var secret = Property(SecretSelection);
        if (secret is null || !SealedPayload.Members(Key).Any(m => m.Name == secret.Name))
        {
            throw new ArgumentException(InboundChecks.RootSecretNotAMember.Format(source, SecretSelection, Key.Name));
        }
        if (!secret.IsDefined(typeof(SecretAttribute), inherit: false))
        {
            throw new ArgumentException(InboundChecks.RootSecretNotSecret.Format(source, Key.Name, secret.Name));
        }
        Secret = secret.Name;
        if (AccountSelection is not null)
        {
            Account = Property(AccountSelection)?.Name ?? throw new ArgumentException(InboundChecks.RootAccountNotAProperty.Format(source, AccountSelection, Type.Name));
        }
    }

    /// <summary>The key's bytes from its text as the vendor issued it; null when it isn't that text.</summary>
    public static byte[]? Bytes(string? text, InboundKeyText kind)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        if (kind == InboundKeyText.Utf8)
        {
            return Encoding.UTF8.GetBytes(text);
        }
        if (kind == InboundKeyText.Hex)
        {
            var hex = text.Trim();
            var bytes = new byte[hex.Length / 2];
            return hex.Length % 2 == 0 && Convert.FromHexString(hex, bytes, out _, out _) == System.Buffers.OperationStatus.Done ? bytes : null;
        }
        var encoded = kind == InboundKeyText.StandardWebhooks && text.StartsWith("whsec_", StringComparison.Ordinal) ? text["whsec_".Length..] : text;
        // Decoded into a buffer of exactly its size: no larger one is left holding the key.
        if (!System.Buffers.Text.Base64.IsValid(encoded, out var length))
        {
            return null;
        }
        var decoded = new byte[length];
        return Convert.TryFromBase64String(encoded, decoded, out _) ? decoded : null;
    }

    internal static PropertyInfo? Property(LambdaExpression selection) =>
        (selection.Body is UnaryExpression { NodeType: ExpressionType.Convert, Operand: var operand } ? operand : selection.Body)
            is MemberExpression { Member: PropertyInfo property, Expression: ParameterExpression on } && on == selection.Parameters[0] ? property : null;
}

/// <summary>A root's children, as <see cref="InboundOptions.PolledPer{TRoot, TChild}"/> named them: each a property of the child's own.</summary>
internal sealed class InboundChildren(Type root, Type type, LambdaExpression rootKeySelection, LambdaExpression nameSelection, LambdaExpression? where,
    LambdaExpression? ageSelection)
{
    public Type Root { get; } = root;

    public Type Type { get; } = type;

    public LambdaExpression? Where { get; } = where;

    public bool Aged => ageSelection is not null;

    public string RootKey { get; private set; } = "";

    public string Name { get; private set; } = "";

    public string? Age { get; private set; }

    /// <summary>Each selection a property of the child's, never computed: held as the source is registered.</summary>
    public void Hold(string source)
    {
        RootKey = Member(source, rootKeySelection);
        Name = Member(source, nameSelection);
        Age = ageSelection is null ? null : Member(source, ageSelection);
    }

    private string Member(string source, LambdaExpression selection) =>
        InboundRoot.Property(selection)?.Name ?? throw new ArgumentException(InboundChecks.ChildNotAProperty.Format(source, selection, Type.Name));
}

/// <summary>How a source's connections are polled, as <c>InboundOptions.PolledBy</c> named it.</summary>
internal sealed record InboundPolling(Type Type, InboundCadence Cadence)
{
    /// <summary>How often its fan-out runs: the cadence's most frequent.</summary>
    public TimeSpan Every => Cadence.Shortest;
}

/// <summary>
/// How often a source's connections are polled: every so often, or by a child's age (a sent item's status, often while it's young
/// and less as it ages, then not at all).
/// </summary>
[Brief("A sent item's status polled by its age until it settles (a text's delivery, a payment's)",
    Shape = "Each sent item a child with an age: o.PolledPer<TRoot, TItem>(..., where: i => !i.<YourSettled>, age: i => i.<YourSentAt>), o.PolledBy<TPoll>(InboundCadence.ByAge((until, every), ...)); the hook writes the status.",
    Index = "`InboundCadence.ByAge(...)` with `PolledPer(..., age:)`",
    Doc = "docs/inbound.md#A status by its age")]
public sealed class InboundCadence
{
    private readonly IReadOnlyList<(TimeSpan Until, TimeSpan Every)> _steps;

    private InboundCadence(IReadOnlyList<(TimeSpan Until, TimeSpan Every)> steps, bool aged)
    {
        _steps = steps;
        Aged = aged;
    }

    /// <summary>Every <paramref name="every"/>, whatever the age.</summary>
    public static InboundCadence Every(TimeSpan every) => new([(TimeSpan.MaxValue, every)], aged: false);

    /// <summary>
    /// By the child's age (<see cref="InboundOptions.PolledPer{TRoot, TChild}"/>'s <c>age</c>): each step polls every
    /// <c>Every</c> until the child is <c>Until</c> old, the steps in order of age; past the last, it isn't polled.
    /// </summary>
    public static InboundCadence ByAge(params IReadOnlyList<(TimeSpan Until, TimeSpan Every)> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        if (steps.Count == 0 || steps.Where((s, i) => s.Until <= TimeSpan.Zero || (i > 0 && s.Until <= steps[i - 1].Until)).Any())
        {
            throw new ArgumentException("A cadence by age is one step or more, each until an age older than the last.", nameof(steps));
        }
        return new([.. steps], aged: true);
    }

    internal bool Aged { get; }

    internal TimeSpan Shortest => _steps.Min(s => s.Every);

    /// <summary>How long after a poll of a child <paramref name="age"/> old the next is due; null past the last step.</summary>
    internal TimeSpan? At(TimeSpan age)
    {
        foreach (var (until, every) in _steps)
        {
            if (age < until)
            {
                return every;
            }
        }
        return null;
    }
}

/// <summary>How a source's connections are held open, as <see cref="InboundOptions.HeldBy{TPort}"/> named it: its port, run as a long step.</summary>
internal sealed record InboundHolding(Type Port, TimeSpan Term, string Queue, Func<ProcessContext, InboundSocket, CancellationToken, Task<Result<Unit>>> Hold)
{
    public static readonly TimeSpan Shortest = TimeSpan.FromMinutes(1);

    public static readonly TimeSpan Longest = TimeSpan.FromDays(1);
}

[Brief("A vendor's deliveries kept, processed as the connection with each write once, polled, replayed",
    Shape = "AddLeveeInbound<TSource, TRecord>(name, o => o.ConnectFrom<TRoot, TKey>([r => r.<YourKeySlotA>, r => r.<YourKeySlotB>], k => k.<YourSecret>, where: r => r.<YourEnabled>)); a key in settings: o.Connect = (services, connection, ct) => an InboundConnection. Never a key opened by hand in Connect.",
    Index = "`AddLeveeInbound<TSource, TRecord>(name, o => o.ConnectFrom<TRoot, TKey>(...))` where the app composes",
    Doc = "docs/inbound.md#Processed as the connection")]
public static class LeveeInboundServiceCollectionExtensions
{
    /// <summary>
    /// A vendor's source, <paramref name="name"/>, kept and processed by Levee's inbound module (<c>Levee.Inbound</c>, referenced
    /// from the project that declares the app's context) on Levee's jobs, whose args protector (<c>AddArgsEncryption</c>, over a key
    /// ring every node shares) seals what a delivery keeps: <c>o.Webhook&lt;TSource&gt;</c> in <c>AddLeveeHost</c> (<c>Levee.Inbound.Host</c>) accepts its deliveries.
    /// </summary>
    public static IServiceCollection AddLeveeInbound<TSource, TRecord>(this IServiceCollection services, string name, Action<InboundOptions> configure)
        where TSource : class, IInboundHook<TRecord>
        where TRecord : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new InboundOptions();
        configure(options);
        if (options.Connect is null && options.Roots.Count == 0)
        {
            throw new ArgumentException(InboundChecks.NoConnect.Format(name), nameof(configure));
        }
        if ((options.Connect is not null && options.Roots.Count > 0) || options.Roots.DistinctBy(r => r.Type).Count() != options.Roots.Count)
        {
            throw new ArgumentException(InboundChecks.ConnectTwice.Format(name), nameof(configure));
        }
        Named(name, options);
        if (!options.Roots.All(r => r.Keyless) || options.Connect is not null)
        {
            if (!typeof(IInboundSource<TRecord>).IsAssignableFrom(typeof(TSource)))
            {
                throw new ArgumentException(InboundChecks.WebhookUnverified.Format(name, typeof(TSource).Name, typeof(TRecord).Name), nameof(configure));
            }
        }
        foreach (var root in options.Roots)
        {
            root.Hold(name);
        }
        Children(name, options);
        if (typeof(IInboundFilter<TRecord>).IsAssignableFrom(typeof(TSource)) && options.Connect is null && options.Roots.All(r => r.Keyless))
        {
            throw new ArgumentException(InboundChecks.FilterUnwebhooked.Format(name, typeof(TSource).Name), nameof(configure));
        }
        if (options.MaxAttempts < 1 || options.MaxBytes < 1 || options.Retain <= TimeSpan.Zero || options.ReplayFor <= TimeSpan.Zero
            || string.IsNullOrWhiteSpace(options.Queue) || options.Poll is { Every: var every } && every < TimeSpan.FromSeconds(1)
            || options.FilterTimeout < TimeSpan.FromMilliseconds(1) || options.FilterTimeout > TimeSpan.FromSeconds(5) || options.FiltersAtOnce < 1)
        {
            throw new ArgumentException(InboundChecks.OutOfBounds.Format(name), nameof(configure));
        }
        Polled<TRecord>(name, options);
        Held(name, options);
        // Across sources too: one's holders on another's delivery queue would take the workers its deliveries and supervisor need.
        if (services.Select(d => d.ImplementationInstance).OfType<InboundSource>().FirstOrDefault(s =>
                (options.Socket is { } mine && string.Equals(mine.Queue, s.Options.Queue, StringComparison.Ordinal))
                || (s.Options.Socket is { } theirs && string.Equals(theirs.Queue, options.Queue, StringComparison.Ordinal))) is { } shared)
        {
            throw new ArgumentException(InboundChecks.HeldQueueShared.Format(name, shared.Name), nameof(configure));
        }
        if (services.Any(s => s.ServiceType == typeof(InboundSource) && s.ImplementationInstance is InboundSource { Name: var taken }
                && (taken == name || ((InboundSource)s.ImplementationInstance).Type == typeof(TSource))))
        {
            throw new ArgumentException(InboundChecks.Twice.Format(name, typeof(TSource).Name), nameof(name));
        }
        services.TryAddScoped<TSource>();
        if (options.Poll is { } poll)
        {
            services.TryAdd(ServiceDescriptor.Scoped(poll.Type, poll.Type));
        }
        services.AddSingleton(InboundSource.Of<TSource, TRecord>(name, options));
        // What keeps, polls and processes it is the inbound module's, composed by its reference; a Host without it doesn't start.
        StartChecks.Add(services, InboundComposedAtStart.Instance);
        return services;
    }

    /// <summary>Several roots each named, apart, so a job, a route and a hook can say which; one root's name is optional.</summary>
    private static void Named(string name, InboundOptions options)
    {
        if (options.Socket is not null && options.Roots.Count > 1)
        {
            throw new ArgumentException(InboundChecks.HeldFromSeveral.Format(name, string.Join(", ", options.Roots.Select(r => r.Type.Name))), nameof(options));
        }
        if (options.Roots.Count > 1 && options.Roots.FirstOrDefault(r => string.IsNullOrWhiteSpace(r.Name)) is { } unnamed)
        {
            throw new ArgumentException(InboundChecks.RootUnnamed.Format(name, string.Join(", ", options.Roots.Select(r => r.Type.Name)), unnamed.Type.Name), nameof(options));
        }
        if (options.Roots.Any(r => r.Name is { } given && string.IsNullOrWhiteSpace(given))
            || options.Roots.Where(r => r.Name is not null).DistinctBy(r => r.Name, StringComparer.Ordinal).Count() != options.Roots.Count(r => r.Name is not null))
        {
            throw new ArgumentException(InboundChecks.RootNamedTwice.Format(name, string.Join(", ", options.Roots.Select(r => $"{r.Type.Name} ({r.Name})"))), nameof(options));
        }
    }

    /// <summary>Each child under one of the source's roots, once, polled, and aged where the cadence is by age.</summary>
    private static void Children(string name, InboundOptions options)
    {
        foreach (var children in options.Children)
        {
            var root = options.Roots.FirstOrDefault(r => r.Type == children.Root)
                ?? throw new ArgumentException(InboundChecks.ChildOfNoRoot.Format(name, children.Type.Name, children.Root.Name), nameof(options));
            if (root.Children is not null)
            {
                throw new ArgumentException(InboundChecks.ChildTwice.Format(name, root.Type.Name), nameof(options));
            }
            if (options.Poll is null)
            {
                throw new ArgumentException(InboundChecks.ChildUnpolled.Format(name, children.Type.Name), nameof(options));
            }
            children.Hold(name);
            root.Children = children;
        }
        if (options.Poll is { Cadence.Aged: true } && options.Roots.FirstOrDefault(r => r.Children is not { Aged: true }) is { } unaged)
        {
            throw new ArgumentException(InboundChecks.AgedUnchilded.Format(name, unaged.Type.Name), nameof(options));
        }
    }

    /// <summary>A held socket's connection is a root's, named by the vendor, through a port of the app's that runs long.</summary>
    private static void Held(string name, InboundOptions options)
    {
        if (options.Socket is not { } held)
        {
            return;
        }
        if (options.Connect is not null)
        {
            throw new ArgumentException(InboundChecks.HeldFromSettings.Format(name), nameof(options));
        }
        if (options.IdentifyByBody)
        {
            throw new ArgumentException(InboundChecks.HeldByBody.Format(name), nameof(options));
        }
        if (!held.Port.IsInterface || held.Port.GetCustomAttribute<PortAttribute>(inherit: false) is not { RunsLong: true, Many: false })
        {
            throw new ArgumentException(InboundChecks.HeldByUnmarked.Format(name, held.Port.Name), nameof(options));
        }
        if (held.Term < InboundHolding.Shortest || held.Term > InboundHolding.Longest || string.IsNullOrWhiteSpace(held.Queue)
            || string.Equals(held.Queue, options.Queue, StringComparison.Ordinal))
        {
            throw new ArgumentException(InboundChecks.HeldOutOfBounds.Format(name, options.Queue, held.Port.Name), nameof(options));
        }
    }

    /// <summary>A poll fits its source, or a root polled alone has one: each held as the source is registered.</summary>
    private static void Polled<TRecord>(string name, InboundOptions options)
        where TRecord : class
    {
        if (options.Poll is not { } poll)
        {
            if (options.Roots.FirstOrDefault(r => r.Keyless) is { } keyless && options.Socket is null)
            {
                throw new ArgumentException(InboundChecks.PolledByNothing.Format(name, keyless.Type.Name), nameof(options));
            }
            return;
        }
        if (options.Connect is not null)
        {
            throw new ArgumentException(InboundChecks.PollFromSettings.Format(name), nameof(options));
        }
        if (options.IdentifyByBody)
        {
            throw new ArgumentException(InboundChecks.PollByBody.Format(name), nameof(options));
        }
        if (!typeof(IInboundPoll<TRecord>).IsAssignableFrom(poll.Type))
        {
            throw new ArgumentException(InboundChecks.PollOfAnother.Format(name, poll.Type.Name, typeof(TRecord).Name), nameof(options));
        }
    }
}

/// <summary>
/// Building blocks for a source's <see cref="IInboundSource{TRecord}.Verify"/>. A secret's signature, which an attacker must
/// not learn byte by byte, is compared in constant time (<see cref="Equal(ReadOnlySpan{byte}, ReadOnlySpan{byte})"/>). Every
/// key is tried, none returning early, so no early return says which one verified; Ed25519's arithmetic, over a public key,
/// a public signature and the message, isn't constant time.
/// </summary>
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

    /// <summary>
    /// Whether <paramref name="signature"/> is <paramref name="publicKey"/>'s Ed25519 signature (RFC 8032) of
    /// <paramref name="message"/>'s parts, in order: false for a key or signature that isn't one, as for a forgery.
    /// </summary>
    public static bool Ed25519(ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> signature, params ReadOnlySpan<ReadOnlyMemory<byte>> message) =>
        Levee.Ed25519.Verify(publicKey, signature, message);

    /// <summary>
    /// A vendor that signs with Ed25519 over its timestamp and the raw body, <c>{timestamp}{separator}{body}</c>, the timestamp in
    /// seconds since the epoch in <paramref name="timestampHeader"/>, the signature in <paramref name="signatureHeader"/>
    /// written as <paramref name="signatureText"/>: Telnyx's <c>telnyx-signature-ed25519</c> (base64) and <c>telnyx-timestamp</c>,
    /// separated by <c>|</c>; Discord's <c>X-Signature-Ed25519</c> (hex) and <c>X-Signature-Timestamp</c>, by nothing. The keys
    /// are the vendor's public keys (32 bytes each); any of them verifies it, so a key rotates with both valid.
    /// </summary>
    public static bool Ed25519(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now, string signatureHeader, InboundSignatureText signatureText,
        string timestampHeader, string separator, TimeSpan? tolerance = null)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(material);
        ArgumentException.ThrowIfNullOrWhiteSpace(signatureHeader);
        ArgumentException.ThrowIfNullOrWhiteSpace(timestampHeader);
        ArgumentNullException.ThrowIfNull(separator);
        var timestamp = envelope.Header(timestampHeader);
        if (!Fresh(timestamp, now, tolerance ?? TimeSpan.FromMinutes(5)) || Signature(envelope.Header(signatureHeader), signatureText) is not { } signature)
        {
            return false;
        }
        var signed = Encoding.UTF8.GetBytes($"{timestamp}{separator}");
        var verified = false;
        foreach (var key in material.Keys)
        {
            verified |= Ed25519(key, signature, signed, envelope.Body);
        }
        return verified;
    }

    // Exactly the 64 bytes written as the vendor writes them: a signature in the other encoding is no signature.
    private static byte[]? Signature(string? text, InboundSignatureText kind)
    {
        var signature = new byte[Levee.Ed25519.SignatureBytes];
        var read = kind switch
        {
            InboundSignatureText.Hex => text is { Length: Levee.Ed25519.SignatureBytes * 2 }
                && Convert.FromHexString(text, signature, out _, out _) == System.Buffers.OperationStatus.Done,
            InboundSignatureText.Base64 => text is not null && Convert.TryFromBase64String(text, signature, out var written) && written == signature.Length,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
        return read ? signature : null;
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
    private readonly Func<string, CancellationToken, Task<string?>> _hand;

    // Sends in flight, or -1 while a handoff is: neither starts during the other, since what a send opened (a stream) would
    // go on where it was opened.
    private int _sending;

    internal InboundSender(Dispatcher dispatcher, Principal caller, ProcessRun run, Func<string, CancellationToken, Task<string?>> decided,
        Func<string, string, CancellationToken, Task<string>> decide, Func<string, CancellationToken, Task<string?>> hand)
    {
        _dispatcher = dispatcher;
        _caller = caller;
        _run = run;
        _decided = decided;
        _decide = decide;
        _hand = hand;
    }

    /// <summary>A handoff refused this attempt: the delivery ends refused with it, whatever its hook answers.</summary>
    internal Error? HandedElsewhere { get; private set; }

    /// <summary>
    /// Hands a delivery bound to the platform to <paramref name="partition"/>, the one the app's routing chose: recorded on the
    /// delivery the first time, so every later attempt and a replay hand it to the same, and from here everything it sends
    /// runs in that partition's own key or one of its subscopes, as each operation's input names it
    /// (<c>WorkScope.Partitioned(partition, "live")</c>), and nothing it enqueues or starts runs. A delivery that already wrote at the platform's level, or
    /// was handed to another partition, is refused <see cref="LeveeErrors.InboundHandedElsewhere"/>, and ends refused.
    /// </summary>
    public async Task<Result<Unit>> HandToAsync(string partition, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(partition);
        if (partition.Contains(WorkScope.PartitionSeparator, StringComparison.Ordinal))
        {
            throw new ArgumentException($"A delivery is handed a partition, which holds no '{WorkScope.PartitionSeparator}': '{partition}'.", nameof(partition));
        }
        if (Dispatcher.DeliveryBinding(_caller) is not { AtPlatform: true } bound)
        {
            throw new InvalidOperationException(InboundChecks.HandedFromTenant.Format(partition));
        }
        if (Interlocked.CompareExchange(ref _sending, -1, 0) != 0)
        {
            throw new InvalidOperationException(InboundChecks.HandedMidSend.Format("another operation"));
        }
        try
        {
            // Recorded first, the dispatcher's hold following only what committed: a superseded attempt hands nothing.
            var recorded = bound.Handed ? bound.HandedTo : await _hand(partition, ct);
            if (recorded != partition)
            {
                HandedElsewhere = Error.Forbidden(LeveeErrors.InboundHandedElsewhere, recorded == ""
                    ? $"The delivery wrote at the platform's level, so it isn't handed to {partition}."
                    : $"The delivery was handed to another partition, so it isn't handed to {partition}.");
                return HandedElsewhere;
            }
            Dispatcher.BindToDelivery(_caller, bound with { HandedTo = partition, Handed = true });
            return Unit.Value;
        }
        finally
        {
            Volatile.Write(ref _sending, 0);
        }
    }

    /// <summary>
    /// A read, sent now: what it reads may differ on every attempt, so nothing a later write depends on is read this way
    /// (<see cref="DecideAsync{TResult}"/> is).
    /// </summary>
    public Task<Result<TResult>> ReadAsync<TResult>(IOperation<TResult> read, CancellationToken ct)
    {
        Reads(read);
        return SendAsync(read, ct);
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
        var answered = await SendAsync(read, ct);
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
        return await SendAsync(write, ct);
    }

    private async Task<Result<TResult>> SendAsync<TResult>(IOperation<TResult> operation, CancellationToken ct)
    {
        for (var seen = Volatile.Read(ref _sending); ; seen = Volatile.Read(ref _sending))
        {
            if (seen < 0)
            {
                throw new InvalidOperationException(InboundChecks.HandedMidSend.Format(_dispatcher.Catalog.Find(operation.GetType())?.Name ?? operation.GetType().Name));
            }
            if (Interlocked.CompareExchange(ref _sending, seen + 1, seen) == seen)
            {
                break;
            }
        }
        try
        {
            return await _dispatcher.SendAsync(operation, _caller, ct);
        }
        finally
        {
            Interlocked.Decrement(ref _sending);
        }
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
[Brief("A vendor's deliveries kept, processed as the connection with each write once, polled, replayed",
    Shape = "IInboundDeliveries in a handler: ListAsync(source, since, take, ct) in a read, what arrived and how each ended; ReplayAsync(delivery, ct) in a write, reprocessing one failed, refused or rejected.",
    Index = "`IInboundDeliveries.ListAsync` and `ReplayAsync` in a handler",
    Doc = "docs/inbound.md#Looked at, and replayed")]
[ProvidedByModule("Levee.Inbound")]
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
/// <see cref="IInboundDeliveries"/> where the app doesn't compose the inbound module: a handler taking it resolves, and its call
/// is refused with the reference that composes it.
/// </summary>
internal sealed class UncomposedInboundDeliveries : IInboundDeliveries
{
    public static readonly RunTimeCheck DeliveriesUncomposed = new("Inbound",
        "A vendor's deliveries were {0}, and the app doesn't compose Levee's inbound module, so there are none to reach. "
        + "Fix: reference the Levee.Inbound package from the project that declares the app's context, <PackageReference Include=\"Levee.Inbound\" />, "
        + "and install it with LeveeSchema.Modules(LeveeComposition.Modules) where the Tool runs the grants.");

    public Task<IReadOnlyList<InboundDeliveryView>> ListAsync(string source, DateTimeOffset since, int take, CancellationToken ct) =>
        throw new InvalidOperationException(UncomposedInboundDeliveries.DeliveriesUncomposed.Format("listed"));

    public Task<InboundReplay> ReplayAsync(Guid delivery, CancellationToken ct) =>
        throw new InvalidOperationException(UncomposedInboundDeliveries.DeliveriesUncomposed.Format("replayed"));
}

/// <summary>
/// A delivery, as the inbox keeps it, without its payload: <see cref="Replayable"/> when <see cref="IInboundDeliveries.ReplayAsync"/>
/// would process it again (it didn't process, and its payload is still kept).
/// </summary>
public sealed record InboundDeliveryView(Guid Id, string Source, string Connection, string EventId, InboundState State, string? Code, int Attempts,
    DateTimeOffset ReceivedAt, DateTimeOffset LastReceivedAt, DateTimeOffset? SettledAt, bool Replayable)
{
    /// <summary>How many times a later copy of it took its place after its record didn't read, each processed afresh.</summary>
    public int Reopened { get; init; }
}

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
