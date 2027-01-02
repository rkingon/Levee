namespace Levee;

public interface IOperation;

/// <summary>A capability of the platform. Declared with <see cref="OperationAttribute"/>; handled by exactly one handler.</summary>
public interface IOperation<TResult> : IOperation;

/// <summary>
/// A stream of <typeparamref name="TItem"/>: what changed, as it happens. Declared like an operation and authorized and
/// scoped once, as it opens; it only reads, holds no transaction, and is projected as server-sent events.
/// </summary>
[Brief("A live screen",
    Shape = "An ISubscription<TItem> declared like an operation, its ISubscriptionHandler streaming items as server-sent events as they change; holding no transaction, it reads through operations.",
    Index = "an `ISubscription<TItem>` and its `ISubscriptionHandler`",
    Doc = "docs/subscriptions.md#The subscription")]
public interface ISubscription<TItem> : IOperation;

/// <summary>
/// An operation that acts inside one scope (a tenant, a team: whatever the app isolates by). Its unit of work sees
/// only that scope's rows. Every operation is scoped or declares <see cref="OperationAttribute.Platform"/> (LEVEE106).
/// </summary>
[Brief("Data that belongs to one tenant (a team, an account)",
    Shape = "An operation whose input names its scope (IScopedOperation.ScopeKey), each table it reads held to it by row-level security (migrationBuilder.EnableScopeIsolation). Over every tenant: Platform = true; over none, Unscoped = true.",
    Index = "`IScopedOperation.ScopeKey`, each table under `EnableScopeIsolation`",
    Doc = "docs/operations.md#Its scope")]
public interface IScopedOperation
{
    /// <summary>Never null or blank: the dispatcher refuses an operation without its scope.</summary>
    string ScopeKey { get; }
}

/// <summary>
/// An operation at a parent's level (<c>Level = ScopeLevel.Parent</c>) that names its parent (an organization): sent by a
/// member of that parent (<see cref="IMemberPrincipal"/>), whose membership there the database pins as its unit of work opens,
/// or by a caller held to that parent (<see cref="IParentScopedPrincipal"/>), a read only. A member's write at a parent's level
/// writes its own rows (<c>EnableScopeParentWrites</c>) and its memberships and invitations (<see cref="IMemberships"/>,
/// <see cref="IInvitations"/>), held to their roles there, and nothing kept under a scope's key (LEVEE124).
/// </summary>
[Brief("Who may do what",
    Shape = "An organization's own operation: [Operation(..., Level = ScopeLevel.Parent)] on an IParentScopedOperation input (ParentKey); its members write its own rows there (tables under EnableScopeParentWrites), and grant, revoke and invite (IMemberships, IInvitations), reaching every project under it.",
    Index = "an `IParentScopedOperation`, `Level = ScopeLevel.Parent`",
    Doc = "docs/security.md#Membership at a parent's level")]
public interface IParentScopedOperation
{
    /// <summary>The parent, as the database's parent column reads as text (an organization's id). Never null or blank.</summary>
    string ParentKey { get; }
}

/// <summary>
/// The platform's own operation acting for one holder inside its partition's scope (<see cref="WorkScope.Holder"/>), which its
/// input names: sent by the platform alone (a <see cref="SystemPrincipal"/>, or a job it enqueued), any other caller refused
/// <see cref="LeveeErrors.HolderElsewhere"/>, so it's declared <c>Internal = true</c> (LEVEE215). A client's call takes its
/// holder from its caller (<see cref="IHeldPrincipal"/>), never its input; a person's consent for a holder
/// (<see cref="Holders.Consent"/>) names the holder it acts for, which it doesn't hold.
/// </summary>
public interface IHeldOperation
{
    /// <summary>
    /// The holder, compared exactly as the database's holder column reads as text. Null or empty names none, whoever sends it:
    /// the call runs as its caller holds (an operation that names a holder only where it has one runs unheld elsewhere). A blank
    /// one is refused, and so is a consent (<see cref="Holders.Consent"/>) naming none.
    /// </summary>
    string? HolderKey { get; }
}

/// <summary>
/// Whose held rows an operation reaches (<see cref="OperationAttribute.Holders"/>): its own holder's, every holder's in its
/// scope, or, consenting, the one its input names. Shown in the catalog, and a change to it is breaking.
/// </summary>
public enum Holders
{
    /// <summary>Its holder's own rows and every unheld one; with no holder, the unheld ones alone.</summary>
    Own,

    /// <summary>
    /// Every holder's rows in its scope: what manages each holder's rows (an admin listing or rotating each agent's connections),
    /// sent by a caller that holds none.
    /// </summary>
    Any,

    /// <summary>
    /// A person's consent for the holder its input names (<see cref="IHeldOperation.HolderKey"/>), who has no browser to consent
    /// with (an agent): its caller, signed in (<see cref="ISessionPrincipal"/>) and holding none, begins and finishes the consent
    /// for that holder's grant alone, its tokens the holder's and opened only by the holder's calls, never anything else of the
    /// holder's. Its begin and finish share one access word, and its finish is the app's to confirm.
    /// </summary>
    Consent,
}

/// <summary>
/// An edit made against the version of an aggregate its caller saw, its precondition: the root it names
/// (<see cref="IVersionedOperation{TId}.RootId"/>) loaded at any other version refuses the edit as
/// <see cref="LeveeErrors.Stale"/> before its handler acts on it, and is written only if it's still at that version.
/// Implemented as <see cref="IVersionedOperation{TId}"/>, explicitly over positional parameters, as
/// <see cref="IScopedOperation"/> is, on an operation that writes (LEVEE114).
/// </summary>
public interface IVersionedOperation
{
    /// <summary>The root's version as the caller read it: a view's <c>Version</c>.</summary>
    uint ExpectedVersion { get; }
}

/// <summary>
/// An <see cref="IVersionedOperation"/> that names the root it edits by that root's own id: the type of its key, which keys
/// that one root alone (a typed id in Kernel, when two roots share a key type). Start refuses an id that keys no root, or
/// more than one.
/// </summary>
[Brief("An edit two people may make at once, or a write derived from a root it only read, which an older one mustn't overwrite",
    Shape = "An IVersionedOperation<TId> naming the root it edits (RootId) and the version its caller saw (ExpectedVersion, a view's Version): a stale edit is refused store.stale before the handler acts.",
    Index = "`IVersionedOperation<TId>` (`RootId`, `ExpectedVersion`)",
    Doc = "LEVEE114")]
public interface IVersionedOperation<TId> : IVersionedOperation
    where TId : notnull
{
    /// <summary>The id of the one root the edit changes.</summary>
    TId RootId { get; }
}

/// <summary>
/// A write derived from a root it only read (a summary, a recompute), held to the version it read that root at: the root
/// (<see cref="ReadRootId"/>) loaded at any other version refuses the call <see cref="LeveeErrors.Stale"/> before its handler
/// acts on it, and as the call commits, after its last save, the root is locked for share and its version compared again:
/// moved, gone, or not the operation's scope's, the call is refused <see cref="LeveeErrors.Stale"/> and nothing it wrote
/// commits. So an older, slower recompute never lands over a newer one. A write of that root in the same call moves its
/// version, so it's refused too: an edit is an <see cref="IVersionedOperation{TId}"/>, which one operation may be as well.
/// <typeparamref name="TId"/> keys one root, as an <see cref="IVersionedOperation{TId}"/>'s does; implemented explicitly, on
/// an operation that writes (LEVEE114).
/// </summary>
[Brief("An edit two people may make at once, or a write derived from a root it only read, which an older one mustn't overwrite",
    Shape = "An IReadVersionedOperation<TId> naming the root it read (ReadRootId) and its version (ReadVersion, the root's Version): moved since, refused store.stale. Derived from some members: e.HasInputs(\"<name>\", r => new { r.A }) in the model, the adapter answering await db.InputsOfAsync(root, \"<name>\", ct) as ReadInputs. Never a counter of the app's.",
    Index = "`IReadVersionedOperation<TId>` (`ReadRootId`, `ReadVersion`, `ReadInputs` with `HasInputs`)",
    Doc = "docs/aggregates.md#A write held to a root it only read")]
public interface IReadVersionedOperation<TId>
    where TId : notnull
{
    /// <summary>The id of the one root the write was derived from.</summary>
    TId ReadRootId { get; }

    /// <summary>The root's version as it was read: its <c>Version</c>.</summary>
    uint ReadVersion { get; }

    /// <summary>
    /// The fingerprint of the root's inputs as it was read (the adapter's <c>InputsOfAsync</c>, over the members its model names
    /// with <c>HasInputs</c>), or null: set, a root moved since <see cref="ReadVersion"/> holds the write only if those inputs
    /// moved, so a write of the root that changes nothing it was derived from (a rename) doesn't make it stale.
    /// </summary>
    string? ReadInputs => null;
}

/// <summary>Whether an operation is an <see cref="IReadVersionedOperation{TId}"/>, and what it read: by reflection, as its id's type is its own.</summary>
internal static class ReadVersioned
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, Type[]> Found = new();

    public static Type[] IdsOf(Type operation) => Found.GetOrAdd(operation, o =>
        [.. o.GetInterfaces().Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IReadVersionedOperation<>)).Select(i => i.GenericTypeArguments[0])]);

    public static bool Is(Type operation) => IdsOf(operation).Length > 0;

    /// <summary>The root's id, the version read and its inputs' fingerprint (null where none), of an operation that names one root.</summary>
    public static (object Id, uint Version, string? Inputs) Read(object operation)
    {
        var named = typeof(IReadVersionedOperation<>).MakeGenericType(IdsOf(operation.GetType()).Single());
        return (named.GetProperty(nameof(IReadVersionedOperation<>.ReadRootId))!.GetValue(operation)!,
            (uint)named.GetProperty(nameof(IReadVersionedOperation<>.ReadVersion))!.GetValue(operation)!,
            (string?)named.GetProperty(nameof(IReadVersionedOperation<>.ReadInputs))!.GetValue(operation));
    }
}

[Flags]
public enum Effects
{
    None = 0,
    Read = 1,
    Write = 2,

    /// <summary>
    /// Acts on the world outside the platform's database (a message, a payment, a vendor call), which its rollback doesn't
    /// undo, and which everything that runs an operation runs again: so it declares <see cref="Idempotency.Idempotent"/>,
    /// always (LEVEE105). Never read-only, even beside <see cref="Read"/>; and the only operation a vendor's keyed action is
    /// sent from.
    /// </summary>
    External = 4,
}

[Brief("A write a client may send again (a lost answer, a retry)",
    Shape = "Its Idempotency on [Operation] (an edit Idempotent; a create whose caller picks the id, Conflicts) and an Idempotency-Key header on the send (or Levee.Client's): sent again, it answers the first result. A result carrying a [Secret] isn't kept, so its repeat answers idempotency.replayed.",
    Index = "its `Idempotency` on `[Operation]`, an `Idempotency-Key` on the send",
    Doc = "docs/operations.md#A write sent again")]
public enum Idempotency
{
    /// <summary>No effects: retry freely.</summary>
    Safe,

    /// <summary>Repeating it leaves the same state.</summary>
    Idempotent,

    /// <summary>Repeating it is refused as a conflict (a natural key already taken).</summary>
    Conflicts,

    None,
}

/// <param name="name">Stable, dotted and lowercase (<c>notes.create</c>): the name every projection exposes and jobs store.</param>
/// <param name="access">What the caller needs, in the app's own vocabulary; the app's <see cref="IAccessPolicy"/> decides.</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
[Brief("A capability: anything a caller, an agent or a job does",
    Shape = "A record in Contracts marked [Operation(name, access)], implementing IOperation<TResult>, handled by one internal IOperationHandler in Application; `dotnet levee generate operation` writes both, with a test.",
    Index = "an `[Operation(name, access)]` record and handler: `dotnet levee generate operation`",
    Doc = "docs/operations.md#You write")]
public sealed class OperationAttribute(string name, string access) : Attribute
{
    public string Name { get; } = name;
    public string Access { get; } = access;
    public string Summary { get; set; } = "";

    /// <summary>Only reads, unless declared: an undeclared write fails at the database.</summary>
    public Effects Effects { get; set; } = Effects.Read;

    public Idempotency Idempotency { get; set; } = Idempotency.Safe;

    /// <summary>
    /// Acts across every scope: its unit of work sees every tenant's rows. An operator's, declared, never the default
    /// (LEVEE106): what touches no one's rows is <see cref="Unscoped"/>.
    /// </summary>
    public bool Platform { get; set; }

    /// <summary>
    /// In no one's scope: its unit of work sees no tenant's rows, only what every scope shares (<c>LeveeSchema.Shared</c>).
    /// For what anyone may call that reads nothing of a tenant's: a health check, a public lookup.
    /// </summary>
    public bool Unscoped { get; set; }

    /// <summary>
    /// Runs in its caller's scope: the principal's (<see cref="IScopedPrincipal"/>), not one its input names. For a caller whose
    /// credentials carry the tenant. One of this, <see cref="IScopedOperation"/>, <see cref="Platform"/> or <see cref="Unscoped"/> (LEVEE106).
    /// </summary>
    public bool CallerScoped { get; set; }

    /// <summary>
    /// <see cref="ScopeLevel.Parent"/>: runs at a parent's level, its caller's (<see cref="IParentScopedPrincipal"/>) or the one
    /// its input names (<see cref="IParentScopedOperation"/>), reading the parent's own rows and none of a partition's: never a
    /// subscription or <c>[Cached]</c>, and a write only where its input names the parent, a member's write of its own rows and
    /// memberships (LEVEE124); its scope's one declaration, in place of the four above (LEVEE106).
    /// </summary>
    public ScopeLevel Level { get; set; }

    /// <summary>
    /// <see cref="Holders.Any"/>: its unit of work reaches every holder's rows in its scope (<c>EnableScopeHolderIsolation</c>),
    /// declared, never the default, and refused to a caller that holds one. <see cref="Holders.Own"/>: its holder's and the
    /// unheld rows alone. <see cref="Holders.Consent"/>: a signed-in caller holding none consents for the holder its
    /// <see cref="IHeldOperation"/> input names, and does nothing else of the holder's.
    /// </summary>
    public Holders Holders { get; set; }

    /// <summary>
    /// A person (<see cref="IMemberPrincipal"/>) who isn't yet a member of its partition joins it as its unit of work opens,
    /// before its handler runs: <see cref="Join.Found"/> as the top role of a partition no one holds, <see cref="Join.Invited"/>
    /// with the role an invitation to one of their verified addresses names. A partition's write, or for an invitation a write at
    /// the parent its input names (LEVEE129).
    /// </summary>
    public Join Joins { get; set; }

    /// <summary>
    /// Its write may end its partition, <see cref="IMemberships.EndAsync"/>, the one call that does: its unit of work holds the
    /// partition from every other write as it opens, so nothing commits into it between the ending and its commit. A
    /// partition's write, its input's or its caller's, that joins no one (LEVEE293).
    /// </summary>
    public bool EndsPartition { get; set; }

    /// <summary>
    /// The platform's own: in the catalog and through the pipeline (authorized, scoped, audited) like any other, but never
    /// projected to a client (HTTP, MCP): no client can call it. <c>dotnet levee catalog</c>, which reads the catalog offline,
    /// lists it, marked internal. For what runs before there's a caller (sign-in) or for the platform alone.
    /// </summary>
    public bool Internal { get; set; }

    /// <summary>
    /// Establishes who its caller is: a sign-in, sent from the Host as a principal made there, with the credential it checks in
    /// its input (a <see cref="SecretAttribute"/> member). Any other operation carrying a secret, sent that way, fails the build
    /// (LEVEE045): a link's token is the app's authentication's to turn into a principal, never a handler's to compare.
    /// </summary>
    public bool SignsIn { get; set; }

    /// <summary>
    /// What it does can't be taken back (a deletion, a revocation, a replay): every call of it from outside (a person's, a
    /// client's, an agent's, over any surface) runs only once a person has approved that very call, its whole input and its
    /// caller, through the approval the app composes; refused <see cref="LeveeErrors.ApprovalRequired"/> otherwise. A write's
    /// alone, never a read's or a subscription's.
    /// </summary>
    public bool Destructive { get; set; }

    /// <summary>
    /// The codes its handler fails with, lowercase and dotted (<c>notes.too_long</c>): its contract, shown to every client.
    /// Levee's own (<see cref="LeveeErrors"/>) needn't be. A literal code the handler doesn't declare fails the build (LEVEE110).
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819", Justification = "Attribute arguments are arrays.")]
    public string[] Errors { get; set; } = [];
}

/// <summary>
/// An operation a module of Levee's own contributes, by the module's name: in the catalog of a composition that composes that
/// module (its handler the module's), never of one that doesn't, and the platform's staff's alone unless the app opens it
/// (<c>o.BeyondStaff&lt;TOperation&gt;()</c>). Written on a contract in a contracts package of Levee's own, which sees it by
/// <c>InternalsVisibleTo</c>: an app can't claim one of its own operations a module's.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
internal sealed class LeveeModuleOperationAttribute(string module) : Attribute
{
    public string Module { get; } = module;
}

/// <summary>
/// Marks an app's own attribute as operation metadata: put on an operation, it's captured into the catalog
/// (<see cref="OperationDescriptor.Get{TMetadata}"/>), where its rules and every projection read it.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
[Brief("The app's own facts about an operation (which agent may call it, its feature)",
    Shape = "An app attribute marked [OperationMetadata], on the operation: captured into the catalog (descriptor.Get<T>()), where the access policy and every projection read it.",
    Index = "an app attribute marked `[OperationMetadata]`",
    Doc = "docs/operations.md#The app's own facts about an operation")]
public sealed class OperationMetadataAttribute : Attribute;

/// <summary>
/// A read whose result the dispatcher keeps and answers again, after the access policy and admissions allow each call: keyed
/// by its input, the database it reads, its scope's partition and the caller (unless <see cref="Shared"/>), and dropped by any
/// write that commits in that partition, which bumps the partition's generation in its own transaction. Every call is still
/// authorized as it's answered. A read only, never a subscription, a platform one or one whose input holds a
/// <see cref="SecretAttribute"/> (LEVEE121).
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
[OperationMetadata]
[Brief("A costly read asked again (a dashboard, a price list, a report)",
    Shape = "[Cached(Seconds = 60)] on the read's [Operation] record; Shared = true where it doesn't depend on who asks, AcrossScopes = true too on an Unscoped read no tenant owns (a market rate). No cache, key or invalidation in the handler.",
    Index = "`[Cached(Seconds = n)]` on the read's operation",
    Doc = "docs/caching.md#You write")]
public sealed class CachedAttribute : Attribute
{
    /// <summary>How long a result is kept at most, from 1 second to a day: a write in the partition drops it sooner.</summary>
    public int Seconds { get; set; }

    /// <summary>
    /// One result for every caller in the scope, where the handler reads nothing of who asks (LEVEE041); otherwise each caller's
    /// is their own.
    /// </summary>
    public bool Shared { get; set; }

    /// <summary>
    /// One result for every caller in every scope, kept its <see cref="Seconds"/> whatever commits: a read of what no tenant
    /// owns (a market rate, a public search), <c>Unscoped</c> and <see cref="Shared"/> alone (LEVEE121). What it's sent to a
    /// vendor with is the platform's own credential; a tenant's, anywhere under it, is refused before it's sent.
    /// </summary>
    public bool AcrossScopes { get; set; }
}

/// <summary>
/// How many calls of an operation (and of every operation naming the same quota) one subject, one scope, or one value of a
/// member of its input may make in a window: <see cref="Limit"/> per <see cref="WindowSeconds"/>, in fixed windows. A write's
/// call is counted in its own transaction, after its admissions and its idempotency key's claim, so a repeat its key answers
/// isn't counted and a rollback gives the call back; a read's is counted apart, before its kept answer or its handler, and
/// stays counted. Past it, the call is refused <see cref="LeveeErrors.QuotaExceeded"/>, with the time until the window ends.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
[OperationMetadata]
[Brief("A rate limit (lookups per hour, invitations per day)",
    Shape = "[Quota(\"lookups\", By = QuotaBy.Subject, Limit = 100, WindowSeconds = 3600)] on the operation, past the limit quota.exceeded; By = QuotaBy.Member, Member = nameof(Address) counts by an input's value; QuotaBy.Parent across an organization, QuotaBy.Platform across all. Never a count then an insert, nor a reservation in an admission.",
    Index = "`[Quota(name, By, Limit, WindowSeconds)]`, `Member = nameof(...)` to count by an input, `QuotaBy.Parent` across an organization",
    Doc = "docs/operations.md#A quota")]
public sealed class QuotaAttribute(string name) : Attribute
{
    /// <summary>Lowercase and dotted (<c>lookups</c>, <c>invitations.sent</c>): operations naming one quota share its count, and declare it alike.</summary>
    public string Name { get; } = name;

    /// <summary>What a count is kept for: each subject, each scope, each value of <see cref="Member"/>, each parent, or the platform.</summary>
    public QuotaBy By { get; set; }

    /// <summary>
    /// The input's property a <see cref="QuotaBy.Member"/> quota counts by, written <c>nameof(...)</c>: a non-nullable
    /// <c>string</c>, <c>Guid</c>, <c>int</c>, <c>long</c>, or a value object written as one of them. Values are the same
    /// when Levee writes them the same, so a normalized value is its value object's to make (an address lower-cased by its parse).
    /// </summary>
    public string? Member { get; set; }

    /// <summary>How many calls a window allows, at least 1.</summary>
    public int Limit { get; set; }

    /// <summary>How long a window is, from 1 second to 31 days; windows start on the epoch's multiples of it, by the database's clock.</summary>
    public int WindowSeconds { get; set; }

    /// <summary>What a read does when its count can't be taken (the count is apart from its transaction): refused, unless declared <see cref="Uncounted.Allow"/>.</summary>
    public Uncounted WhenUncounted { get; set; }
}

/// <summary>What a <see cref="QuotaAttribute"/> counts by.</summary>
public enum QuotaBy
{
    /// <summary>Each caller's own count (<see cref="Principal.Subject"/>), wherever it calls.</summary>
    Subject,

    /// <summary>Each scope's count, whoever calls in it.</summary>
    Scope,

    /// <summary>
    /// Each value of the input's <see cref="QuotaAttribute.Member"/>'s count, whoever calls: within the scope the operation runs
    /// in, or across the platform for one that runs in none. Kept under a keyed digest of the value, never the value.
    /// </summary>
    Member,

    /// <summary>
    /// Each parent's count (an organization's), whoever calls in any partition under it, in any subscope, or at its level: the
    /// parent the database pins the call's transaction to, never one the caller names.
    /// </summary>
    Parent,

    /// <summary>One count across the platform, whoever calls, in any scope or none.</summary>
    Platform,
}

/// <summary>What a read whose <see cref="QuotaAttribute"/> count can't be taken does.</summary>
public enum Uncounted
{
    /// <summary>Refused, <see cref="LeveeErrors.StoreUnavailable"/>: no call goes uncounted.</summary>
    Refuse,

    /// <summary>Let through, uncounted, and logged.</summary>
    Allow,
}

/// <summary>
/// Shown once. On an input, of any type (a value object written by its own converter included): read by the handler as it
/// was sent, write-only in every schema, replaced in the audit, outcomes and product events, its marker in a key's kept hash,
/// keyed by the seal in a process step's (an unsealed process refuses to send it from a step), and in a job's stored input
/// only sealed; a read found by one isn't cached (LEVEE121).
/// On a result: answered by the write that makes it (an issued key) and never again, so a keyed retry of that write isn't
/// replayed and a read never answers one (LEVEE116). Personal data that's shown every time is
/// <see cref="PersonalAttribute"/>. Property-only, so on a positional record it must be <c>[property: Secret]</c>: a bare
/// <c>[Secret]</c> there would land on the constructor parameter and protect nothing.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
[Brief("A key, password, token or identifier only the handler reads (a tax id)",
    Shape = "[Secret] on the property ([property: Secret] on a positional record), any type: the handler reads it as sent, redacted everywhere else; a job or step carrying one needs AddLeveeJobs(sealSecrets: true).AddArgsEncryption(o => o.UniqueKeySecret = ...), from a [Secret] setting.",
    Index = "`[Secret]` on the property",
    Doc = "docs/security.md#Redaction")]
public sealed class SecretAttribute : Attribute;

/// <summary>
/// On an operation's input: the access words the operation hands out (a key's, a client's, words added to a client), a list of
/// strings or one string. A third-party client calling it as an MCP tool, its token lacking one of them, is answered
/// <c>403 insufficient_scope</c> naming the words it holds and those it lacks, where the person who connected it could consent to
/// every one, so it asks them for those and calls again; otherwise the call goes on to the operation's own refusal
/// (<c>access.beyond_issuer</c>). It only says so in HTTP's terms: what the caller may hand out is still the operation's to
/// decide. A value the MCP server binds itself is never read. Property-only: <c>[property: HandsOutAccess]</c> on a positional
/// record.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
[Brief("An operation that hands out access words (issues a key, a client or an invitation holding them), called by an AI's client",
    Shape = "[property: HandsOutAccess] on the input that carries the words (IReadOnlyList<string>): a connected client lacking one is challenged 403 insufficient_scope for it, so its person consents to it and the call is made again.",
    Index = "`[property: HandsOutAccess]` on the input carrying the words",
    Doc = "docs/sign-in.md#A call handing out words its connection lacks")]
public sealed class HandsOutAccessAttribute : Attribute;

/// <summary>
/// A value object written on the wire as a primitive by a converter of its own (a typed id as a string, a zip code, a
/// date of birth): what every schema shows for it, since no schema can read the converter. A contract type written by
/// its own converter declares one (LEVEE104).
/// </summary>
/// <param name="wire">The JSON scalar the converter writes: <c>typeof(string)</c>, <c>typeof(int)</c>, <c>typeof(DateOnly)</c>. Nothing else is one JSON value.</param>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
[Brief("A value with rules of its own (an email address, a postcode, a typed id, a code or identifier with a fixed format: a serial number, a registration)",
    Shape = "A value object in Kernel with its own converter, declared [ValueObject(typeof(string))]; a fixed format, [ValueObject(typeof(string), Pattern = \"^[A-Z0-9]{8}$\")], its converter refusing a mismatch: no handler checks it.",
    Index = "`[ValueObject(typeof(string), Pattern = ...)]` in Kernel, its converter the check",
    Doc = "docs/value-objects.md#You write")]
public sealed class ValueObjectAttribute(Type wire) : Attribute
{
    public Type Wire { get; } = wire;

    /// <summary>The JSON Schema format the value takes, as <c>uuid</c>, <c>date</c>, <c>email</c>.</summary>
    public string? Format { get; set; }

    /// <summary>The pattern the value matches, as a JSON Schema regular expression: <c>^[0-9]{5}$</c>.</summary>
    public string? Pattern { get; set; }
}

/// <summary>
/// A member's wire name its record no longer carries, kept from coming back as another shape (as protobuf reserves a field):
/// what was written with it (a job queued, an answer a key or a step kept, a client not yet upgraded) outlives the release
/// that removed it. <c>dotnet levee diff</c> refuses a member removed without it, and LEVEE104 a member written under it again.
/// </summary>
/// <param name="name">The name as the wire wrote it (<c>score</c>, or its <c>[JsonPropertyName]</c>), read whatever its case.</param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
[Brief("A change to an operation clients or queued jobs were built against",
    Shape = "A member removed from a contract's record leaves its name retired there, [Retired(\"score\")], so nothing reuses it with another shape; a new shape is a new member, newly named.",
    Index = "`[Retired(\"name\")]` on the record",
    Doc = "docs/clients.md#A retired name")]
public sealed class RetiredAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}

/// <summary>
/// A contract's record (or a choice of them) that operations of other Contracts projects may carry too: an address every
/// module's contracts write alike, declared once, so the catalog and each generated client have one type for it. Declared in a
/// Contracts project the others reference, and judged there (LEVEE104) whether or not an operation carries it; every record it
/// carries is marked too. Unmarked, a record is its own project's operations' alone.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
[Brief("One record that several modules' contracts carry (an address)",
    Shape = "[SharedRecord] public sealed record Address(string Line1, string City), in a Contracts project the others reference; the domain's own type stays in Kernel or Domain, and one mapper checks one into the other.",
    Index = "`[SharedRecord]` on the record",
    Doc = "docs/value-objects.md#A record several modules carry")]
public sealed class SharedRecordAttribute : Attribute;

/// <summary>
/// The terms that describe this assembly's contract members, by wire name: a static class of <c>const string</c>s, each
/// named as a member is (its name camel cased, or its <c>[JsonPropertyName]</c>) and saying what every member written under
/// that name is. A member with no <c>[Description]</c> of its own is described by its term in <c>catalog.json</c> and in
/// every schema; one whose own says otherwise is refused (LEVEE122), so a wire name means one thing across the contract.
/// </summary>
/// <param name="terms">The static class of terms: <c>typeof(Terms)</c>.</param>
[AttributeUsage(AttributeTargets.Assembly)]
[Brief("Field descriptions in one vocabulary, not on each member, and a number's unit",
    Shape = "[assembly: Vocabulary(typeof(Terms))] in Contracts, over a static class of const strings named as the members they describe (public const string LastName = \"Surname as on record.\"); no [Description]. Required = true refuses a member with no term.",
    Index = "`[assembly: Vocabulary(typeof(Terms))]` in Contracts",
    Doc = "docs/clients.md#Field descriptions")]
public sealed class VocabularyAttribute(Type terms) : Attribute
{
    public Type Terms { get; } = terms;

    /// <summary>Every contract member's wire name is a term: one with none is refused (LEVEE122), so the vocabulary stays closed.</summary>
    public bool Required { get; set; }
}

/// <summary>
/// What an access word lets a caller do, in the one line a person reads before letting an app act for them: the consent
/// page shows it, and <c>catalog.json</c> and OpenAPI publish it. Declared once in the app (LEVEE154), in a project whose
/// own operations declare the word (Contracts, or Application for an internal one); a word a third-party resource offers
/// needs one, or the Host doesn't start.
/// </summary>
/// <param name="word">The access word, as <c>[Operation(name, access)]</c> declares it.</param>
/// <param name="description">One line, written to the person consenting: what they let an app do with it.</param>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
[Brief("What an access word lets an app do, said to the person consenting",
    Shape = "[assembly: AccessWord(\"<your.access>\", \"<YourLine>\")] in Contracts, once per word, one line written to the person consenting; every word a .LeveeResource(...) offers needs one.",
    Index = "`[assembly: AccessWord(word, description)]` in Contracts",
    Doc = "docs/sign-in.md#An access word's line")]
public sealed class AccessWordAttribute(string word, string description) : Attribute
{
    public string Word { get; } = word;

    public string Description { get; } = description;
}

/// <summary>
/// Personal data (a name, an address, an email): the handler and the result see it, but the audit and
/// <see cref="IOperationOutcome"/> keep <c>[personal]</c> in its place, since an append-only record can never forget it.
/// Property-only, like <see cref="SecretAttribute"/>: <c>[property: Personal]</c> on a positional record.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
[Brief("Data about a person (a name, a phone number, an email)",
    Shape = "[Personal] on the property ([property: Personal] on a positional record): answered, but kept out of the audit, outcomes and events; a write needn't answer a personal value, only its id.",
    Index = "`[Personal]` on the property",
    Doc = "docs/security.md#Data about a person")]
public sealed class PersonalAttribute : Attribute;

/// <summary>
/// What a number is counted in (<c>USD</c>, <c>month</c>, <c>percent</c>), published with the catalog and in every JSON schema
/// (<c>x-levee-unit</c>) so a warehouse reads the value by it, and held by <c>dotnet levee diff</c> as its type is: the same number in another unit means something else.
/// On a contract record's numeric member or list of numbers, <c>[property: Unit("USD")]</c>, counting its items; or on a value
/// object written as a number, <c>[Unit("USD")]</c>, counting it wherever it's carried. The vocabulary is the app's.
/// </summary>
[Brief("Field descriptions in one vocabulary, not on each member, and a number's unit",
    Shape = "[property: Unit(\"USD\")] on a contract record's numeric member or list of numbers, or [Unit(\"USD\")] on a numeric value object's type: its unit in catalog.json and every schema (x-levee-unit), held by levee diff as its type is; the vocabulary is the app's (LEVEE104).",
    Index = "`[property: Unit(\"USD\")]` on a number or numbers, `[Unit(\"USD\")]` on a numeric value object",
    Doc = "docs/events.md#In the catalog")]
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
public sealed class UnitAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}
