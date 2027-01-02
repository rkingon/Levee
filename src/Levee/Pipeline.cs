using System.Text.Json;

namespace Levee;

public interface IOperationHandler<in TOperation, TResult>
    where TOperation : IOperation<TResult>
{
    Task<Result<TResult>> HandleAsync(TOperation operation, OperationContext context, CancellationToken ct);
}

/// <summary>Streams a subscription's items, for as long as its caller reads them. It holds no transaction: to read data, dispatch an operation.</summary>
public interface ISubscriptionHandler<in TSubscription, out TItem>
    where TSubscription : ISubscription<TItem>
{
    IAsyncEnumerable<TItem> SubscribeAsync(TSubscription subscription, SubscriptionContext context, CancellationToken ct);
}

/// <summary>What every handler is handed, whether it answers once or streams: what Levee's own packages read of a running call.</summary>
internal interface ICallContext
{
    Principal Principal { get; }
    OperationDescriptor Descriptor { get; }
    WorkScope Scope { get; }
}

[Brief("A page hiding the buttons its person can't use here",
    Shape = "A read of the app's own at the place (an IScopedOperation) answering context.Access: the access words the caller may use there, its roles' together held to its credential, null where nothing limits it; the page asks it as it renders. GET /ops?scope=<scope key> (?parent=<parent> at an organization's level) hides from a member what a membership there decides and none of their roles grants. Both only tell: every call is still the policy's.",
    Index = "`context.Access` in a read of the app's at the place; `GET /ops?scope=`",
    Doc = "docs/security.md#What a caller may do here")]
public sealed class OperationContext(Principal principal, OperationDescriptor descriptor, WorkScope scope, DateTimeOffset now) : ICallContext
{
    public Principal Principal { get; } = principal;
    public OperationDescriptor Descriptor { get; } = descriptor;
    public WorkScope Scope { get; } = scope;

    /// <summary>
    /// The roles the caller holds here, when it's a member (<see cref="IMemberPrincipal"/>), as the unit of work found them
    /// opening: in a partition its own there and those its parent's membership gives, together, any of them granting what it may do;
    /// at a parent's level its roles at the parent. Empty for every other caller and scope.
    /// </summary>
    public IReadOnlySet<MembershipRole> Roles => Held?.All ?? RoleSet.Empty;

    /// <summary>The member's roles here as pinned, its own and its parent's apart; null for a caller that isn't a member here.</summary>
    internal HeldRoles? Held { get; init; }

    /// <summary>The access words the member's roles here grant, together; null for a caller that isn't a member here.</summary>
    internal IReadOnlySet<string>? MemberGrants => Held?.Access;

    /// <summary>
    /// The access words the caller may use here, as the unit of work found them opening, for a page hiding what it can't do: a
    /// member's (<see cref="IMemberPrincipal"/>) what their roles here grant together, of those some operation declares, held to
    /// what their credential was issued (a delegate's consent, a job's enqueuer's); any other caller's its credential's words.
    /// Null where nothing limits the caller: the access policy alone decides. It only tells: each call is still the policy's and
    /// the admissions'. A read that reads it isn't kept, nor any read it's part of, so no cached answer hands it to another caller.
    /// </summary>
    public IReadOnlySet<string>? Access
    {
        get
        {
            // An admission judging this call reads it for the call alone; read anywhere else, it may be in what a read answers.
            if (!(AmbientOperation.Checking && ReferenceEquals(AmbientOperation.CheckedFor, this)))
            {
                ReadsBeyondEveryPartition();
            }
            return (_access ??= new(() => CredentialLimits.Here(Principal, Held, Declared))).Value;
        }
    }

    private Lazy<IReadOnlySet<string>?>? _access;

    /// <summary>The access words some operation of the catalog declares, which <see cref="Access"/> is held to; null outside the dispatcher's calls.</summary>
    internal IReadOnlySet<string>? Declared { get; init; }

    /// <summary>
    /// Whether its operation declares <see cref="Effects.Write"/>: what a port's change of the app's data is held to. A writable
    /// transaction isn't one: an External-only operation's is writable too.
    /// </summary>
    internal bool DeclaresWrite => Descriptor.Effects.HasFlag(Effects.Write);

    /// <summary>The unit of work the handler runs in, for what Levee records beside it (a billed send); null outside a handler's.</summary>
    internal IUnitOfWork? Unit { get; set; }

    /// <summary>The operation's one time, at the store's precision (microseconds), so what's written reads back equal.</summary>
    public DateTimeOffset Now { get; } = now;

    /// <summary>
    /// The latest time a send of its job's is handed to a vendor (<see cref="JobOptions.Deadline"/>), carried to what its handler
    /// sends; null outside a job that set one.
    /// </summary>
    public DateTimeOffset? Deadline { get; internal init; }

    /// <summary>The job whose run this is, which its billed sends name; null outside a job that declares a discard.</summary>
    internal JobLink? Job { get; init; }

    /// <summary>A job's discard: it sends no write and no billed or vendor-changing action, so its record covers what it did.</summary>
    internal bool Discarding { get; init; }

    /// <summary>The turn against its guest's move this call's transaction holds: a write sent from here, or below, goes beside it.</summary>
    internal GuestTurn? GuestTurn { get; init; }

    private readonly Lock _ids = new();
    private long _idSequence = -1;

    /// <summary>
    /// A UUIDv7 at the operation's time, later than every one this operation made before it: ids minted in one operation
    /// share its one time, so a 42-bit counter in the version's sequence bits (RFC 9562's method 1, extended into the
    /// random bits) keeps them in creation order, and every one carries the operation's own time.
    /// </summary>
    public Guid NewId()
    {
        Span<byte> bytes = stackalloc byte[16];
        System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
        long sequence;
        lock (_ids)
        {
            // Seeded from random bits of its own, apart from the ones the id keeps: two operations in one millisecond then
            // differ in 41 + 32 bits. The top bit starts clear, so the counter can't run out within an operation.
            if (_idSequence < 0)
            {
                Span<byte> seed = stackalloc byte[8];
                System.Security.Cryptography.RandomNumberGenerator.Fill(seed);
                _idSequence = (long)(BitConverter.ToUInt64(seed) & ((1UL << 41) - 1));
            }
            else
            {
                _idSequence++;
            }
            sequence = _idSequence;
        }
        var milliseconds = Now.ToUnixTimeMilliseconds();
        for (var i = 0; i < 6; i++)
        {
            bytes[i] = (byte)(milliseconds >> (8 * (5 - i)));
        }
        // 12 bits after the version, then 30 after the variant: one counter, high bits first.
        bytes[6] = (byte)(0x70 | ((sequence >> 38) & 0x0F));
        bytes[7] = (byte)(sequence >> 30);
        bytes[8] = (byte)(0x80 | ((sequence >> 24) & 0x3F));
        bytes[9] = (byte)(sequence >> 16);
        bytes[10] = (byte)(sequence >> 8);
        bytes[11] = (byte)sequence;
        var id = new Guid(bytes, bigEndian: true);
        lock (_ids)
        {
            _minted.Add(id);
        }
        return id;
    }

    private readonly HashSet<Guid> _minted = [];

    /// <summary>Whether <paramref name="id"/> is one <see cref="NewId"/> made for this call: a create keyed by it isn't the caller's to repeat.</summary>
    internal bool Minted(Guid id)
    {
        lock (_ids)
        {
            return _minted.Contains(id);
        }
    }

    /// <summary>
    /// Whether it sent a read whose rows its own scope's generation doesn't cover (another partition's, every scope's): its
    /// result, if it's [Cached], isn't kept. Set by the call it sent, which may run on another task.
    /// </summary>
    internal bool ReadsBeyondItsPartition
    {
        get => Volatile.Read(ref _readsBeyond);
        set => Volatile.Write(ref _readsBeyond, value);
    }

    private bool _readsBeyond;

    /// <summary>The operation whose handler sent this one; null for a call from outside a handler.</summary>
    internal OperationContext? SentBy { get; init; }

    private Error? _refused;

    /// <summary>
    /// A refusal of its caller's that no handler answers away (a client staff connected enqueuing): the call answers it, its
    /// write rolled back, whatever its handler, or a handler that sent it, returns. The first one given stands.
    /// </summary>
    internal Error? Refused => Volatile.Read(ref _refused);

    /// <summary>
    /// Holds <paramref name="refusal"/> as <see cref="Refused"/> for this call and every handler's call that sent it: a send's
    /// write commits with what sent it, or the handler that swallowed the refusal answered for it.
    /// </summary>
    internal Error Refuse(Error refusal)
    {
        for (var context = this; context is not null; context = context.SentBy)
        {
            Interlocked.CompareExchange(ref context._refused, refusal, null);
        }
        return refusal;
    }

    /// <summary>
    /// Holds <paramref name="refusal"/> as <see cref="Refused"/> for this call alone: what sent it is answered the refusal and
    /// decides for itself.
    /// </summary>
    internal Error RefuseOwn(Error refusal)
    {
        Interlocked.CompareExchange(ref _refused, refusal, null);
        return refusal;
    }

    /// <summary>
    /// What a read Levee sent for one tenant alone is held to (<see cref="Dispatcher.SendScopedAsync"/>), and so is every read
    /// its handler sends: none of them reads another partition's rows, or every one's.
    /// </summary>
    internal ReadHold? HeldTo { get; init; }

    /// <summary>
    /// The call whose admission sent this one, or, a stream's admission, what opened the stream: what that call's kept result
    /// depends on, holding no authority of it.
    /// </summary>
    internal OperationContext? AdmittedFor { get; init; }

    /// <summary>
    /// The operation reading the subscription whose handler sent this one, as it pulled: what that reader is part of (a kept read),
    /// this is too.
    /// </summary>
    internal OperationContext? ReadFrom { get; init; }

    /// <summary>
    /// The call its result is part of: the handler that sent it, the reader of the stream whose handler did, or the call whose
    /// admission did. One link is all of them: a send comes from a handler or a stream's, never both, and an admission's call
    /// flows down all it sends, so it's reached through the first link too.
    /// </summary>
    internal OperationContext? PartOf => SentBy ?? ReadFrom ?? AdmittedFor;

    /// <summary>
    /// Whether its transaction took a parent's turn by naming the parent (<c>IMemberships.GrantAsync(parent, ...)</c> and its
    /// kin), held with the rows it changed until it commits: a write sent from inside it could wait on them forever.
    /// </summary>
    internal bool HoldsParentTurn { get; set; }

    /// <summary>Whether its handler ended its caller's account (<see cref="ICallerAccount"/>): it sends no write after.</summary>
    internal bool EndsAccount { get; set; }

    /// <summary>
    /// The subject of the person's own token a Levee entry point validated and mapped this very call's caller from: the request's,
    /// never a send's, a job's or a process's. Null for any other call.
    /// </summary>
    internal string? Proven { get; init; }

    /// <summary>The key it was claimed under, which what its handler sends that commits on its own is kept by; null where none was.</summary>
    internal KeyedSend? Keyed { get; set; }

    /// <summary>
    /// What it reads no partition's generation covers (a member's own partitions, across all of them), or its caller's alone
    /// (<see cref="Access"/>): no read it's part of, however many sends, admissions or streams up, keeps its result.
    /// </summary>
    internal void ReadsBeyondEveryPartition()
    {
        for (var context = this; context is not null; context = context.PartOf)
        {
            context.ReadsBeyondItsPartition = true;
        }
    }

    /// <summary>Whether its handler fills a read kept across scopes (<see cref="CachedAttribute.AcrossScopes"/>), whose answer is everyone's.</summary>
    internal bool FillsAcrossScopes { get; init; }

    /// <summary>
    /// The read kept across scopes it runs under, however many sends up, or null: nothing under it reads or keeps a cached
    /// read's result, and nothing under it is sent with a tenant's credential.
    /// </summary>
    internal OperationContext? AcrossScopesFill
    {
        get
        {
            for (var context = this; context is not null; context = context.SentBy)
            {
                if (context.FillsAcrossScopes)
                {
                    return context;
                }
            }
            return null;
        }
    }

    private readonly List<SavedSend> _billed = [];

    /// <summary>
    /// A billed send it made, once its record committed: kept with its result and every read's it's part of, however many
    /// sends up, so a call they answer from what was kept is told what it saved.
    /// </summary>
    internal void Billed(SavedSend send)
    {
        for (var context = this; context is not null; context = context.SentBy)
        {
            lock (context._billed)
            {
                context._billed.Add(send);
            }
        }
    }

    /// <summary>The billed sends it and what it sent made, in order.</summary>
    internal IReadOnlyList<SavedSend> BilledSends
    {
        get
        {
            lock (_billed)
            {
                return [.. _billed];
            }
        }
    }

    /// <summary>The caller as the app's own principal type.</summary>
    public TPrincipal PrincipalAs<TPrincipal>()
        where TPrincipal : Principal =>
        Principal as TPrincipal ?? throw new InvalidOperationException($"{Descriptor.Name} runs as a {Principal.GetType().Name}, not a {typeof(TPrincipal).Name}.");

    private readonly List<TrackedEvent> _tracked = [];

    /// <summary>
    /// A product event of the app's own (a <see cref="ProductEventAttribute"/> record), redacted as it's tracked. A write's
    /// commits with its audit record, so a rollback sends nothing; a read's is observed once the read succeeds. Its type is
    /// what makes it one: a name and a bag of properties would compile with a typo and couldn't be redacted (LEVEE119).
    /// </summary>
    public void Track<TEvent>(TEvent productEvent)
        where TEvent : class
    {
        ArgumentNullException.ThrowIfNull(productEvent);
        var type = productEvent.GetType();
        if (!EventFacts.Declared(type))
        {
            throw new InvalidOperationException(EventChecks.TrackedNoEvent.Format(Descriptor.Name, type.Name));
        }
        // Held as an input is, at every depth: what the catalog says of its members is what every drain is sent.
        if (ContractNulls.Find(JsonSerializer.SerializeToElement(productEvent, type, LeveeJson.Options), type, ContractWire.Root) is { } at)
        {
            throw new InvalidOperationException($"{Descriptor.Name} tracked {type.Name} with null at {at}, which its declaration doesn't take there.");
        }
        var tracked = new TrackedEvent(type, EventFacts.EventOf(type), LeveeJson.Redact(productEvent, type, LeveeJson.Options));
        lock (_tracked)
        {
            _tracked.Add(tracked);
        }
    }

    /// <summary>What the handler tracked, in order.</summary>
    internal IReadOnlyList<TrackedEvent> Tracked
    {
        get
        {
            lock (_tracked)
            {
                return [.. _tracked];
            }
        }
    }
}

/// <summary>
/// What a held read runs in: its partition's own key, or no one's scope. Held to two partitions at once (a stream's cleanup
/// ended by a read held to another than its last pull's), it runs in no one's scope alone.
/// </summary>
internal sealed record ReadHold(string? Partition)
{
    public static ReadHold? Both(ReadHold? one, ReadHold? other) =>
        one is null ? other : other is null || one == other ? one : new ReadHold((string?)null);

    public bool Admits(WorkScope scope) => scope.Unscoped || Partition is { } partition && scope.Key == partition && scope.Parent is null;

    public override string ToString() => Partition ?? "no one's scope alone";
}

public sealed class SubscriptionContext(Principal principal, OperationDescriptor descriptor, WorkScope scope) : ICallContext
{
    public Principal Principal { get; } = principal;
    public OperationDescriptor Descriptor { get; } = descriptor;
    public WorkScope Scope { get; } = scope;

    /// <summary>The operation whose handler is reading it, as of its latest pull; null when it's read from outside one.</summary>
    internal OperationContext? Reader { get; set; }

    /// <summary>The position a resumable handler's reader resumes past, its binding checked; null for one opened anew.</summary>
    internal string? ResumeAfter { get; set; }
}

/// <summary>
/// The operation running in the current DI scope, set by the dispatcher before admission. How scoped services (the job
/// queue) know who's asking.
/// </summary>
internal sealed class CurrentSubscription
{
    /// <summary>The subscription streaming in this DI scope, as the dispatcher authorized it: what a watch is scoped by.</summary>
    public SubscriptionContext? Context { get; set; }

    /// <summary>Where its handler starts following what changes, which the stream that reads it is told.</summary>
    public SubscriptionFollowing Follow { get; set; } = new();

    /// <summary><paramref name="signals"/>, a watch the handler opened, telling <see cref="Follow"/> when it's first read.</summary>
    public IAsyncEnumerable<ChangeSignal> Followed(IAsyncEnumerable<ChangeSignal> signals)
    {
        Follow.Watches = true;
        return Read(signals, Follow);
    }

    private static async IAsyncEnumerable<ChangeSignal> Read(IAsyncEnumerable<ChangeSignal> signals, SubscriptionFollowing follow,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        follow.Start();
        await foreach (var signal in signals.WithCancellation(ct).ConfigureAwait(false))
        {
            yield return signal;
        }
    }
}

/// <summary>
/// Where a subscription's handler has yielded what is (its opening read) and follows what changes: what a projection tells
/// its reader, so one that already shows what is (a page rendered by the server) skips up to it. A handler that watches
/// signals follows from its first read of them; one that watches none, from its first item.
/// </summary>
internal sealed class SubscriptionFollowing
{
    /// <summary>The server-sent event a projection writes there; a client that doesn't know it skips it, as it does a keepalive.</summary>
    public const string Event = "following";

    private readonly TaskCompletionSource _following = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Whether the handler opened a watch.</summary>
    public bool Watches { get; set; }

    /// <summary>Done when the handler first reads the signals it watches.</summary>
    public Task Following => _following.Task;

    public void Start() => _following.TrySetResult();

    /// <summary>Whether an item read now is what changed rather than what is.</summary>
    public bool Follows => _following.Task.IsCompleted || !Watches;
}

/// <summary>
/// The server-sent event a projection writes last when the handler's stream ended on its own: a reader tells a subscription
/// that's done from a connection that closed, and one that doesn't know it skips it.
/// </summary>
internal static class SubscriptionCompleted
{
    public const string Event = "completed";
}

/// <summary>
/// What a resumable subscription's stream says over HTTP beside its items, each a server-sent event of its own with a data
/// line (a reader that doesn't know them skips them, as it does a keepalive), and the header that says it will.
/// </summary>
internal static class SubscriptionResuming
{
    /// <summary>On the response: the stream resumes, so one opened with a position says first whether it was resumed past it.</summary>
    public const string Header = "Levee-Resumes";

    /// <summary>A position: its id is what the reader sends back (<c>Last-Event-ID</c>), and an empty one, none to send.</summary>
    public const string Position = "position";

    /// <summary>First, for a position resumed past: what follows changed since.</summary>
    public const string Resumed = "resumed";

    /// <summary>First, or in a replay, for a position not resumed past: what follows is what is, the reader to discard what it holds.</summary>
    public const string Reset = "reset";
}

internal sealed class CurrentOperation
{
    public OperationContext? Context { get; internal set; }
}

/// <summary>
/// Relations a Levee package installs and answers for (Oxbow's queue), by schema-qualified name: their owner's, so the
/// isolation check leaves exactly these alone, never a whole prefix an app's table could share.
/// </summary>
/// <param name="Names">The relations, schema-qualified.</param>
/// <param name="Verify">What the package holds the app's role to on them, asked on its connection before the first
/// operation: each refusal, with its fix.</param>
internal sealed record OwnedRelations(IReadOnlyList<string> Names,
    Func<System.Data.Common.DbConnection, System.Data.Common.DbTransaction?, CancellationToken, Task<IReadOnlyList<string>>>? Verify = null);

/// <summary>
/// What a unit of work may see and do. A null <see cref="Key"/> is platform scope, or no scope at all when <see cref="Unscoped"/>.
/// A key may have two parts, <c>partition:subscope</c> (a tenant and its mode): a table isolated by partition
/// (<c>EnableScopePartitionIsolation</c>) is shared by every subscope of one partition, and read here as
/// <see cref="Partition"/> and <see cref="Subscope"/>, never parsed by hand. A partition may be under a parent (a project
/// under its organization), which the database reads from the app's own table (<c>EnableScopeParents</c>), never the key.
/// </summary>
/// <param name="Key">The scope row-level security holds the operation to; null when it's every scope's, none's or a parent's.</param>
/// <param name="ReadOnly">Whether its transaction is read-only, as its contract declares.</param>
public sealed record WorkScope(string? Key, bool ReadOnly)
{
    /// <summary>What divides a key's partition from its subscope: the first one in the key, as the database's policy splits it.</summary>
    internal const char PartitionSeparator = ':';

    /// <summary>In no one's scope: no tenant's rows, only what every scope shares (<see cref="OperationAttribute.Unscoped"/>).</summary>
    public bool Unscoped { get; init; }

    /// <summary>
    /// At a parent's level (<see cref="ScopeLevel.Parent"/>): the parent its caller is held to (<see cref="IParentScopedPrincipal"/>)
    /// or its input names (<see cref="IParentScopedOperation"/>), whose own rows it reads, with no partition's; null at every other level.
    /// </summary>
    public string? Parent { get; init; }

    /// <summary>
    /// The holder inside the scope it runs for (an app's agent, a source), opaque to Levee and never part of <see cref="Key"/>:
    /// its caller's (<see cref="IHeldPrincipal"/>) or, for the platform's own work, its input's (<see cref="IHeldOperation"/>).
    /// A table held by holder (<c>EnableScopeHolderIsolation</c>) shows it its own rows and every unheld one; null holds none.
    /// </summary>
    public string? Holder { get; init; }

    /// <summary>It declares <see cref="Holders.Any"/>: every holder's rows in its scope, and no holder of its own.</summary>
    internal bool EveryHolder { get; init; }

    /// <summary>
    /// It declares <see cref="Holders.Consent"/>: its caller holds none and acts for <see cref="Holder"/>, whose rows the
    /// database shows it, to begin and finish a consent for that holder's grant alone, never to use anything of the holder's.
    /// </summary>
    internal bool Consenting { get; init; }

    /// <summary>
    /// The operation whose write ends its partition (<see cref="OperationAttribute.EndsPartition"/>): its unit of work holds the
    /// partition from every other write as it opens.
    /// </summary>
    internal string? Ending { get; init; }

    internal bool EndsPartition => Ending is not null;

    /// <summary>Across every scope: an operator's, never what anyone may call.</summary>
    public bool Platform => Key is null && !Unscoped && Parent is null;

    /// <summary>
    /// The scope a record kept beside the operation (a billed send, a once marker) is under: its key, <c>""</c> for an unscoped
    /// operation's, null for a platform's.
    /// </summary>
    internal string? LedgerKey => Platform ? null : Key ?? "";

    /// <summary>Where it is, by kind, as a span tags it and a request's hash tells a platform's from an unscoped one's.</summary>
    internal string Kind => Platform ? "platform" : Unscoped ? "unscoped" : Parent is not null ? "parent" : "scoped";

    /// <summary>The key's partition: what's before its first <c>:</c>, or the whole key when it has none; null with no key.</summary>
    public string? Partition => Key is null ? null : Key.IndexOf(PartitionSeparator, StringComparison.Ordinal) is var at and >= 0 ? Key[..at] : Key;

    /// <summary>What follows the key's first <c>:</c>; null when the key has none.</summary>
    public string? Subscope => Key?.IndexOf(PartitionSeparator, StringComparison.Ordinal) is { } at and >= 0 ? Key[(at + 1)..] : null;

    /// <summary>
    /// The key of <paramref name="subscope"/> within <paramref name="partition"/>, as an <c>IScopedPrincipal</c> or
    /// <c>IScopedOperation</c> names it: the one way a key is made of parts, so <see cref="Partition"/> reads back the partition.
    /// </summary>
    public static string Partitioned(string partition, string subscope)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(partition);
        ArgumentException.ThrowIfNullOrWhiteSpace(subscope);
        return partition.Contains(PartitionSeparator, StringComparison.Ordinal)
            ? throw new ArgumentException($"A scope's partition is what's before the key's first '{PartitionSeparator}', so it can't hold one: '{partition}'.", nameof(partition))
            : $"{partition}{PartitionSeparator}{subscope}";
    }
}

public sealed record AccessRequest(Principal Principal, OperationDescriptor Operation, IOperation Input, WorkScope Scope)
{
    /// <summary>
    /// The module's <see cref="IAccessGrants"/> that answers for the operation's access word granted it: the app's policy
    /// accepts it by an arm of its own, after what it refuses everyone (<c>_ when request.ModuleGranted =&gt; null</c>), or
    /// refuses it. False where no module answers the word, or it didn't grant.
    /// </summary>
    public bool ModuleGranted { get; init; }
}

/// <summary>The level an operation's scope is at: its declaration's (a partition's, its input's or its caller's; none; every scope), or its caller's parent's.</summary>
public enum ScopeLevel
{
    /// <summary>The scope its declaration names: <see cref="IScopedOperation"/>, <c>CallerScoped</c>, <c>Unscoped</c> or <c>Platform</c>.</summary>
    Partition,

    /// <summary>
    /// A parent, its caller's (<see cref="IParentScopedPrincipal.ParentKey"/>) or its input's (<see cref="IParentScopedOperation.ParentKey"/>),
    /// with no partition: a read of the parent's own rows (<c>EnableScopeParentIsolation</c>) and what every scope shares, and
    /// of no partition's; or a member's write of the parent's memberships.
    /// </summary>
    Parent,
}

/// <summary>
/// What a person's joining write joins as: <paramref name="Roles"/> every declared role from the top down, and for an invitation
/// the canonical forms of the person's verified <paramref name="Addresses"/>, and the <paramref name="Invitation"/> it names, if any
/// (<see cref="IAcceptsInvitation"/>).
/// </summary>
internal sealed record JoinRequest(Join Kind, string[] Roles, string[] Addresses, Guid? Invitation = null)
{
    public string Top => Roles[0];
}

/// <summary>How a person's joining write found them: not joining, joined as it opened, or a member already.</summary>
internal enum Joined
{
    None,
    Joined,
    AlreadyMember,
}

/// <summary>How a person joins the partition of a write they aren't yet a member of (<see cref="OperationAttribute.Joins"/>).</summary>
[Brief("Who may do what",
    Shape = "The founding write: an IScopedOperation keyed by the app (a fresh id or slug), [Operation(..., Effects = Effects.Write, Joins = Join.Found)]; its caller (an IMemberPrincipal) takes the partition's top role, in the handler's transaction; a partition already taken: scope.taken.",
    Index = "`[Operation(..., Joins = Join.Found)]` on the founding write",
    Doc = "docs/security.md#A tenant founded by a person")]
[Brief("An app people sign in to with no organizations (an account each)",
    Shape = "Each person a tenant of one, its key their subject (one that may hold a ':' escaped, Uri.EscapeDataString, in the key and the policy alike): [Operation(\"accounts.open\", \"<YourAccess>\", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Found)] on an IScopedOperation, sent as them after their first sign-in, which the sign-in decision admits with no membership yet; each operation on the account's data an IScopedOperation of that key, its tables under EnableScopeIsolation; the IAccessPolicy grants a person only where request.Scope.Key == <YourPerson>.Subject, so a second member is refused. Deleted by its person in one write that ends the tenant and the account together (ICallerAccount), never by ending the tenant alone, whose key is refused for good. Never Unscoped rows filtered by a user id.",
    Index = "a tenant of one per person, keyed by their subject: `Joins = Join.Found`, the policy comparing `request.Scope.Key` with it",
    Doc = "docs/security.md#An account of each person's own")]
public enum Join
{
    /// <summary>No join: a member of the partition runs it, as their roles there grant.</summary>
    None,

    /// <summary>
    /// The caller becomes the partition's first member, as the top role: refused <see cref="LeveeErrors.Taken"/> where the
    /// partition has a member, or any write was audited in it.
    /// </summary>
    Found,

    /// <summary>
    /// The caller accepts an invitation to the partition sent to one of their verified addresses (<see cref="IInvitations"/>),
    /// becoming a member with its roles: refused <see cref="LeveeErrors.Uninvited"/> where no pending invitation names them.
    /// </summary>
    Invited,
}

/// <summary>
/// The app's authorization, asked once per operation before its unit of work opens. Required: without one, resolving the
/// dispatcher fails, at the first operation. Handlers never check permissions.
/// </summary>
[Brief("Who may do what",
    Shape = "The app's one IAccessPolicy, in Composition (or the Host), asked once per operation before its unit of work opens, deciding by its access and scope (request.Scope.Key), its refusals declared with [Refuses]. Handlers never authorize.",
    Index = "the app's one `IAccessPolicy`, in Composition",
    Doc = "LEVEE113")]
[Brief("An agent's tools or a client's operations, listing only what its caller may call",
    Shape = "ListsAsync on the app's IAccessPolicy, beside AuthorizeAsync (an IAdmission's ListsAsync too): true when some scope would grant the principal the operation, given no input or scope; MCP's tools/list and GET /ops leave out what it doesn't list. It never grants.",
    Index = "`ListsAsync` on the app's `IAccessPolicy`",
    Doc = "docs/security.md#What a caller is shown")]
public interface IAccessPolicy
{
    /// <returns>Null to allow; the refusal otherwise.</returns>
    ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct);

    /// <summary>
    /// Whether a listing of what <paramref name="principal"/> may call (MCP's <c>tools/list</c>, <c>GET /ops</c>) shows
    /// <paramref name="operation"/>: false when no scope and no input would grant it to them. A listing has neither, so it's
    /// asked by the principal and the operation alone. It only hides: a call is still <see cref="AuthorizeAsync"/>'s, so an
    /// operation listed and refused, or called unlisted, answers as it always did. Unanswered, every operation is listed.
    /// </summary>
    ValueTask<bool> ListsAsync(Principal principal, OperationDescriptor operation, CancellationToken ct) => ValueTask.FromResult(true);
}

/// <summary>
/// A module's grants: who may run its operations, for the access words they alone declare. Asked before the app's
/// <see cref="IAccessPolicy"/>, for those words only, which reads the answer as <see cref="AccessRequest.ModuleGranted"/>
/// and still decides. A singleton, as the policy is, registered by its Application's generated registration; checked as the dispatcher is first resolved: every
/// operation declaring one of its words is handled in its own assembly, and no other grant answers that word.
/// </summary>
[Brief("Who may do what",
    Shape = "An internal IAccessGrants in the module's Application, composed with it: Words its operations alone declare, GrantsAsync deciding by caller and scope as a policy does; the app's policy accepts it, _ when request.ModuleGranted => null, below what it refuses everyone. It sends, enqueues or calls nothing.",
    Index = "a module's `IAccessGrants`, accepted by `request.ModuleGranted`",
    Doc = "docs/security.md#A module's grants")]
public interface IAccessGrants
{
    /// <summary>The access words it answers for, as the module's <c>[Operation(name, access)]</c> declare them.</summary>
    IReadOnlyCollection<string> Words { get; }

    /// <summary>Whether it grants <paramref name="request"/>; false leaves the app's policy to decide it as any other.</summary>
    ValueTask<bool> GrantsAsync(AccessRequest request, CancellationToken ct);
}

/// <summary>
/// An app's check that needs the operation's own transaction (a membership row, a lease), run after the unit of work opens
/// and before the handler. Registered as scoped; every one is asked, in registration order.
/// </summary>
[Brief("A check that needs the database (a membership row, a lease)",
    Shape = "An IAdmission, run in the operation's transaction before its handler, its refusals declared with [Refuses]: in Application when it reads through a port (internal, registered by Composition), else in Composition. It decides; it sends, enqueues or calls nothing.",
    Index = "an `IAdmission`, declaring `[Refuses]`: in Application over a port, registered by Composition",
    Doc = "docs/security.md#Through the app's admissions")]
public interface IAdmission
{
    /// <returns>Null to admit; the refusal otherwise.</returns>
    Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct);

    /// <summary>
    /// Which of <paramref name="operations"/> a listing of what the caller may call (MCP's <c>tools/list</c>, <c>GET /ops</c>)
    /// still shows, once the access policy has listed them: the ones this admission wouldn't refuse whatever the input. Asked
    /// once per listing, with every operation together, in a read-only unit of work of its own at the caller's own scope
    /// (<see cref="ListingContext.Scope"/>). It only hides: what it answers beyond <paramref name="operations"/> is ignored,
    /// and a call is still <see cref="AdmitAsync"/>'s. Unanswered, every operation is listed.
    /// </summary>
    ValueTask<IEnumerable<OperationDescriptor>> ListsAsync(IReadOnlyList<OperationDescriptor> operations, ListingContext context, CancellationToken ct) =>
        ValueTask.FromResult<IEnumerable<OperationDescriptor>>(operations);
}

/// <summary>
/// Who a listing is for, and where its admissions read (<see cref="IAdmission.ListsAsync"/>). A listing has no input, so its
/// scope is the place its request names, which only a member names (<c>GET /ops?scope=</c>, <c>?parent=</c>), else the caller's
/// own: an <see cref="IScopedPrincipal"/>'s key, an <see cref="IParentScopedPrincipal"/>'s parent, otherwise none
/// (<see cref="WorkScope.Unscoped"/>, what every scope shares). It's no operation: what reads only within one
/// (<see cref="IBilledSends"/>) refuses here.
/// </summary>
public sealed class ListingContext(Principal principal, WorkScope scope)
{
    public Principal Principal { get; } = principal;

    public WorkScope Scope { get; } = scope;
}

/// <summary>
/// How an operation ended: <see cref="Error"/> is null when it committed (or a subscription opened). <see cref="Input"/> is as
/// the audit keeps it, secrets redacted; <see cref="Scope"/> is null when it never got one.
/// </summary>
public sealed record OperationOutcome(OperationDescriptor Operation, string Input, WorkScope? Scope, Principal Principal, Error? Error)
{
    /// <summary>What it answered, redacted as its input is (a [Secret] it issues is <c>"[secret]"</c>), when it succeeded; null otherwise.</summary>
    public string? Result { get; init; }
}

/// <summary>
/// Told how every dispatched operation ended, after its unit of work committed or rolled back, in a DI scope of its own: so
/// what it keeps of a refusal isn't rolled back with it. To keep something, it dispatches an operation of its own.
/// </summary>
[Brief("A record of how every operation ended, a refusal included",
    Shape = "An IOperationOutcome, told after each operation's unit of work commits or rolls back, the input and a success's Result redacted as audited, within LeveeOptions.OutcomeTimeout; it keeps anything through an operation of its own.",
    Index = "an `IOperationOutcome`, keeping through an operation",
    Doc = "docs/operations.md#How an operation ended")]
public interface IOperationOutcome
{
    Task RecordAsync(OperationOutcome outcome, CancellationToken ct);
}

/// <summary>
/// Sends the operation's pending writes to the store inside its open transaction, so a query or a set-based statement after
/// them sees them, and a handler answering what the save writes (a root's new version) reads it. It never commits: the
/// dispatcher commits once, and outside an operation this refuses. What a handler or an adapter calls instead of saving. A flush that fails fails the operation, however it's caught: every later flush, and the commit,
/// throws the same failure, so nothing the operation wrote commits.
/// </summary>
[Brief("A later query seeing pending writes, or answering what a save writes (a root's new Version)",
    Shape = "IFlush, taken by the handler or the adapter, sends pending writes in the open transaction the dispatcher still commits; a handler answering what the save writes (a versioned edit's new Version) flushes before reading it. Never SaveChanges.",
    Index = "`IFlush.FlushAsync`, never `SaveChanges`",
    Doc = "docs/aggregates.md#A flush")]
public interface IFlush
{
    Task FlushAsync(CancellationToken ct);
}

/// <summary>
/// Who a job runs as: given the <see cref="JobPrincipal"/> stored with it (whoever enqueued it), the app's own principal,
/// looked up as it is now. Without one, jobs run as the <see cref="JobPrincipal"/> itself.
/// </summary>
[Brief("A job run as its enqueuer is now (today's roles, not at enqueue)",
    Shape = "An IJobPrincipals in Composition, turning each job's stored JobPrincipal back into the app's principal; one restored as someone else cancels the job.",
    Index = "an `IJobPrincipals` in Composition",
    Doc = "docs/jobs.md#An operation as a job")]
public interface IJobPrincipals
{
    ValueTask<Principal> RestoreAsync(JobPrincipal job, CancellationToken ct);
}

/// <summary>
/// The current unit of work's connection and transaction, for Levee's own adapters that write through something other
/// than its DbContext (Oxbow's job queue) and must commit or roll back with it. Null outside an operation. Internal: an
/// app's SQL through it would skip the aggregate rules and versioning the context holds.
/// </summary>
internal interface IAmbientTransaction
{
    (System.Data.Common.DbConnection Connection, System.Data.Common.DbTransaction Transaction)? Current { get; }
}

/// <summary>
/// One write's audit record: who, what, where, its input and result redacted, and how it came in (<see cref="Facts"/>), which
/// product events are read from.
/// </summary>
internal sealed record AuditEntry(DateTimeOffset At, string? Scope, string Subject, string Operation, string Input)
{
    public string? Result { get; init; }
    public SubjectKind SubjectKind { get; init; }
    public Entry Entry { get; init; }
    public CredentialKind? Credential { get; init; }
    public string? Client { get; init; }
    public HttpArrival? Http { get; init; }
    public string? TraceId { get; init; }
    public string? AppVersion { get; init; }
    public IReadOnlyList<TrackedEvent> Events { get; init; } = [];

    /// <summary>
    /// The name the operation's own event is published under to a tenant (its catalog name, or its <see cref="ProductEventAttribute"/>'s),
    /// as this release declares it; null for one that publishes none (ignored, or internal). Read in the write's transaction,
    /// never kept on the record.
    /// </summary>
    public string? Published { get; init; }

    /// <summary>
    /// The stamps beyond the five every installation keeps, as one JSON object for <c>levee_audit_write</c>: a stamp a later
    /// release adds is another member, never another signature.
    /// </summary>
    public string Facts()
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer = new System.Text.Json.Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            if (Result is not null)
            {
                writer.WritePropertyName("result");
                writer.WriteRawValue(Storable(Result));
            }
            writer.WriteString("subject_kind", EventFacts.Name(SubjectKind));
            writer.WriteString("entry", EventFacts.Name(Entry));
            writer.WriteString("credential", EventFacts.Name(Credential));
            if (Client is not null)
            {
                writer.WriteString("client", Client);
            }
            if (Http is { } http)
            {
                writer.WriteStartObject("http");
                writer.WriteString("route", http.Route);
                writer.WriteString("method", http.Method);
                if (http.Origin is { } origin)
                {
                    writer.WriteString("origin", origin);
                }
                writer.WriteEndObject();
                if (http.Ui is { } ui)
                {
                    writer.WritePropertyName("ui");
                    UiFacts.Write(writer, ui);
                }
            }
            writer.WriteString("trace_id", TraceId);
            writer.WriteString("app_version", AppVersion);
            if (Published is not null)
            {
                writer.WriteString("event", Published);
            }
            if (Events.Count > 0)
            {
                writer.WriteStartArray("events");
                foreach (var each in Events)
                {
                    writer.WriteStartObject();
                    writer.WriteString("event", each.Name);
                    writer.WritePropertyName("properties");
                    writer.WriteRawValue(Storable(each.Properties));
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
            }
            writer.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>
    /// JSON as jsonb takes it: a NUL in a string, which the wire may carry and jsonb refuses, is U+FFFD, so a result that holds
    /// one is still recorded rather than failing the write it records.
    /// </summary>
    private static string Storable(string json)
    {
        if (!json.Contains("\\u0000", StringComparison.OrdinalIgnoreCase))
        {
            return json;
        }
        static System.Text.Json.Nodes.JsonNode? Clean(System.Text.Json.Nodes.JsonNode? node) => node switch
        {
            System.Text.Json.Nodes.JsonObject o => new System.Text.Json.Nodes.JsonObject(o.Select(m => KeyValuePair.Create(m.Key.Replace('\0', '\uFFFD'), Clean(m.Value)))),
            System.Text.Json.Nodes.JsonArray a => new System.Text.Json.Nodes.JsonArray([.. a.Select(Clean)]),
            System.Text.Json.Nodes.JsonValue v when v.TryGetValue<string>(out var text) => System.Text.Json.Nodes.JsonValue.Create(text.Replace('\0', '\uFFFD')),
            _ => node?.DeepClone(),
        };
        return Clean(System.Text.Json.Nodes.JsonNode.Parse(json))?.ToJsonString() ?? "null";
    }
}

/// <summary>
/// A retried write's key: one request, by who sent it, what to, and the hash of its input. <paramref name="Replayable"/> says
/// whether its result may be answered again at all (not when its contract declares a secret), so what was kept is never read
/// when it may not be. <paramref name="Lifetime"/> is null for a key held until it's released (a process's step's).
/// </summary>
internal sealed record IdempotencyKey(string Subject, string Operation, string Key, byte[] InputHash, TimeSpan? Lifetime, bool Replayable);

/// <summary>What claiming a key found: one of four, and only a kept result carries the wire it answered.</summary>
internal abstract record IdempotencyClaim
{
    private IdempotencyClaim()
    {
    }

    /// <summary>This request holds the key: it runs.</summary>
    public sealed record Claimed : IdempotencyClaim;

    /// <summary>The key was used with other input.</summary>
    public sealed record Mismatch : IdempotencyClaim;

    /// <summary>Done already, and its result isn't kept.</summary>
    public sealed record Replayed : IdempotencyClaim;

    /// <summary>Done already: <paramref name="Result"/> is the wire it answered.</summary>
    public sealed record Kept(string Result) : IdempotencyClaim;
}

/// <summary>One operation's transaction. Opened scoped and read-only as its contract says; committed only by the dispatcher.</summary>
internal interface IUnitOfWork : IAsyncDisposable
{
    WorkScope Scope { get; }

    /// <summary>
    /// A member's roles as the unit of work pinned them opening (<see cref="IMemberPrincipal"/>): their own in the partition, or
    /// at a parent's level the parent's, and in a partition their parent's, which reach it too, with what the tenant roles among
    /// them grant; null for every other caller and scope.
    /// </summary>
    PinnedRoles? Pinned => null;

    /// <summary>How a person's joining write found them as it opened: joined now, or a member already.</summary>
    Joined Joined => Joined.None;

    /// <summary>
    /// Names the root <paramref name="operation"/> is held to, before anything of its call reads, so every read of it is seen
    /// as it's read, tracked or not; nothing is refused until <see cref="Expect"/>.
    /// </summary>
    void Name(IVersionedOperation operation);

    /// <summary>
    /// Names the root an <see cref="IReadVersionedOperation{TId}"/> read, before anything of its call reads, apart from any root
    /// it edits: held from <see cref="Expect"/> as it loads, and as the unit commits.
    /// </summary>
    void NameRead(IOperation operation);

    /// <summary>
    /// Holds each named root to its version from here, as it's loaded and, the edited one, as it's written: read at another
    /// since it was named, or loaded at one now, fails the unit as stale.
    /// </summary>
    void Expect();

    /// <summary>
    /// Names the one aggregate a versioned operation is held to, and its caller's version, to the store, after <see cref="Expect"/>:
    /// what it writes past the unit of work (raw SQL, a set-based write) is held there as its saves are.
    /// </summary>
    Task HoldNamedAsync(CancellationToken ct) => Task.CompletedTask;

    /// <summary>
    /// Holds a <see cref="Idempotency.Conflicts"/> write to what it declares: as it commits, a create keyed by an id
    /// <paramref name="minted"/> says this call made, with no unique key among what it added to refuse a repeat, fails the unit.
    /// </summary>
    void HoldConflicts(string operation, Func<Guid, bool> minted) { }

    /// <summary>
    /// Counts one call against <paramref name="quota"/>: in this transaction for a write, so its rollback gives the call back; on
    /// a connection of its own for a read, committed before the handler. Null when it's within the limit, otherwise how long
    /// until its window ends. <paramref name="limit"/> is the call's own: the declared one, or its plan's. <paramref name="value"/> is
    /// the SHA-256 of the member a <see cref="QuotaBy.Member"/> quota counts by.
    /// </summary>
    Task<TimeSpan?> TakeQuotaAsync(QuotaAttribute quota, int limit, string subject, byte[]? value, CancellationToken ct) => Task.FromResult<TimeSpan?>(null);

    /// <summary>
    /// Records the entry in this transaction as it commits, after its last save, with every aggregate its saves wrote: it
    /// commits or rolls back with the operation.
    /// </summary>
    void Audit(AuditEntry entry);

    /// <summary>
    /// Claims <paramref name="key"/> in this transaction, or says what the request that claimed it committed. An equal claim
    /// still in flight is waited for, so concurrent equal requests make one write.
    /// </summary>
    Task<IdempotencyClaim> ClaimAsync(IdempotencyKey key, CancellationToken ct);

    /// <summary>
    /// Keeps the claimed key's result, as JSON, to replay (null when it isn't kept), written as the unit of work commits,
    /// after its last write and its audit: the key's lifetime runs from there.
    /// </summary>
    void Keep(IdempotencyKey key, string? result);

    /// <summary>
    /// Takes this transaction's turn against <paramref name="guest"/>'s move, held until it ends: shared for the guest's write,
    /// exclusive for the move, so a write either commits before the move reads the guest's work or waits for it.
    /// </summary>
    Task HoldGuestAsync(string guest, bool exclusive, CancellationToken ct) => Task.CompletedTask;

    /// <summary>
    /// A connection of its own, not yet open, to the store and schema this unit's transaction is on, from a pool of its own:
    /// what Levee commits apart from the operation (a billed send's record) goes where the operation's data is, and never
    /// waits on a connection the operation's own pool may have given out to every caller holding one. Its user holds it to
    /// <see cref="Beside.Target"/> once it's open: a connection string may resolve elsewhere (another host of several, a
    /// role or search path an initializer of the app's set on the operation's own).
    /// </summary>
    Task<Beside> BesideAsync(CancellationToken ct);

    /// <summary>
    /// Where this read-only transaction reads, and the generation of its scope's partition and of what every scope shares,
    /// read before the handler: a result read after it is at least as new as the generation, so it's kept under it. Null where
    /// nothing keeps generations (a platform scope, a store without them).
    /// </summary>
    Task<ReadGeneration?> ReadGenerationAsync(CancellationToken ct);

    /// <summary>
    /// Removes, in this transaction, the keys processes in the job table <paramref name="jobs"/> kept for their steps' writes,
    /// once each one's job has completed or is gone.
    /// </summary>
    Task SweepProcessKeysAsync(string jobs, CancellationToken ct);

    /// <summary>
    /// Removes, in this transaction, each kept table's rows of an ended partition past the period it's kept for; a table whose
    /// rows can't be removed is logged, with why, and the rest go on.
    /// </summary>
    Task ExpireKeptAsync(CancellationToken ct);

    /// <summary>
    /// Returns once the store answered that it committed. <paramref name="ct"/> stops what comes before COMMIT (the last save,
    /// the audit, the key's result), which then rolls back; once COMMIT is sent it isn't cancelled, since a cancelled wait
    /// would leave the caller not knowing whether it happened. A refusal the store answers (a deferred constraint) rolled it
    /// back; a transaction the store had already aborted is <see cref="TransactionAbortedException"/>; one whose answer never
    /// came is <see cref="CommitUnconfirmedException"/>. Each way, its witness was told first.
    /// </summary>
    Task CommitAsync(CancellationToken ct);
}

/// <summary>
/// A connection beside a unit of work's, the schema Levee's objects are in there, and where the unit's own transaction
/// resolves names (its server, database, role and search path): what the connection must resolve too before it writes.
/// </summary>
internal sealed record Beside(System.Data.Common.DbConnection Connection, string Schema, object Target)
{
    /// <summary>The server's backend of the transaction it's beside, which a writer beside it may defer to; 0 for none known.</summary>
    public int Of { get; init; }
}

internal enum TransactionOutcome
{
    Committed,
    RolledBack,

    /// <summary>The COMMIT was sent and its answer lost: it may have committed. Never guessed either way.</summary>
    Unknown,
}

/// <summary>
/// Told by a unit of work what its transaction did, as the store answers it: no caller reports it, so none can forget to,
/// and none can mistake a failure after the store's answer (a callback, a bug in what follows) for the transaction's own.
/// </summary>
internal interface ITransactionWitness
{
    /// <summary>A transaction is open: rolled back, unless the store confirms otherwise.</summary>
    void TransactionOpened();

    void TransactionEnded(TransactionOutcome outcome);
}

/// <summary>
/// Told by a unit of work of each audited write whose COMMIT the store didn't refuse: committed, or its answer lost. Told
/// after the store answered, whatever the caller's cancellation; it never throws into the commit.
/// </summary>
internal interface IAuditCommitted
{
    void Committed(AuditEntry entry);
}

/// <summary>For a unit of work no call observes (an authorization a projection asks for alone).</summary>
internal sealed class Unwitnessed : ITransactionWitness
{
    public static Unwitnessed Instance { get; } = new();

    private Unwitnessed()
    {
    }

    public void TransactionOpened()
    {
    }

    public void TransactionEnded(TransactionOutcome outcome)
    {
    }
}

/// <summary>
/// COMMIT was sent and no answer confirmed it either way (the connection broke or timed out, or the session ended as it
/// waited): it may have committed. The store's own failure is its inner exception, which classifies it, so the caller is
/// answered as it would be without this; a retry under the same idempotency key learns which it was.
/// </summary>
internal sealed class CommitUnconfirmedException(Exception cause)
    : Exception("The commit was sent and its answer lost: it may have committed.", cause);

/// <summary>
/// The store had aborted the transaction before COMMIT: one of its statements failed and the code that sent it carried on, so
/// nothing it wrote committed, though it answered as if it had. A bug, the handler's (or an adapter's it calls): its store's
/// failure was the answer, and a statement after a failed one runs only past a savepoint.
/// </summary>
internal sealed class TransactionAbortedException(Exception cause)
    : Exception("Its transaction was aborted by a statement that failed, and the code that sent it carried on: nothing it wrote committed. "
        + "Fix: let the store's failure end the operation (the dispatcher answers it); a statement that may fail and be recovered from "
        + "runs inside a savepoint.", cause);

/// <summary>
/// Resolved from the operation's DI scope, so the unit of work shares that scope's instances with the handler. Levee's
/// alone: every guarantee past the dispatcher (row-level security checked, the guard, the audit, classified failures) is
/// the Postgres unit of work's, so one of an app's own would keep the transaction and lose them.
/// </summary>
internal interface IUnitOfWorkFactory
{
    /// <summary>
    /// Opens a transaction for <paramref name="principal"/>, telling <paramref name="witness"/> as it opens and as it ends; for a
    /// person's joining write, <paramref name="join"/> says what they join as, before anything reads.
    /// </summary>
    Task<IUnitOfWork> BeginAsync(WorkScope scope, Principal principal, ITransactionWitness witness, CancellationToken ct, JoinRequest? join = null);

    /// <summary>
    /// What a failure from the store, beginning or inside a unit of work, means for the caller: an undeclared write, a
    /// conflict, a scope violation, contention or an unreachable store (<see cref="LeveeErrors"/>). Null for a bug. A write
    /// refused by a row's policy is told for the <paramref name="level"/> it wrote at, the store's to know why.
    /// </summary>
    Error? Classify(Exception exception, ScopeLevel level = ScopeLevel.Partition);
}

/// <summary>
/// On an <see cref="IAccessPolicy"/> or <see cref="IAdmission"/>: the codes it refuses with. They apply to every operation, so
/// the catalog lists them once (<see cref="OperationCatalog.Refusals"/>), and a literal code it doesn't declare fails the
/// build (LEVEE111).
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class RefusesAttribute(params string[] codes) : Attribute
{
    public IReadOnlyList<string> Codes { get; } = codes;
}
