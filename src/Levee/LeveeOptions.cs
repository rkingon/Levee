namespace Levee;

[ModuleOptions("Events", "Levee.Events")]
[ModuleOptions("Invitations", "Levee.Invitations")]
[ModuleOptions("Staff", "Levee.Identity")]
[ModuleOptions("Webhooks", "Levee.Webhooks")]
public sealed class LeveeOptions
{
    /// <summary>
    /// A handler failing with a code its operation doesn't declare is a bug, answered <c>internal</c>, rather than only
    /// logged. For tests, where every path an assertion takes is checked against the contract; production keeps the code.
    /// </summary>
    public bool RefuseUndeclaredErrors { get; set; }

    /// <summary>How often a projection streaming a subscription writes something, so an idle proxy doesn't close it.</summary>
    public TimeSpan SubscriptionKeepAlive { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// How often a projection checks again that a subscription's caller may still read it (a revoked key, a lost
    /// membership), ending the stream when not: a subscription is authorized as it opens, and may outlive that.
    /// </summary>
    public TimeSpan SubscriptionRecheck { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long a position a resumable subscription's stream hands its reader holds
    /// (<see cref="IResumableSubscriptionHandler{TSubscription, TItem}"/>): one older opens the stream anew, the reader told to
    /// discard what it holds. A source that keeps its changes for less says so itself, as its replay can't reach a position.
    /// </summary>
    public TimeSpan SubscriptionResume { get; set; } = TimeSpan.FromHours(1);

    /// <summary>
    /// How long the <see cref="IOperationOutcome"/> recorders, together, have to record how an operation ended: built,
    /// recording and disposed. The caller waits for them, after the commit too, so past it they're cancelled, logged, and left
    /// running, unawaited.
    /// </summary>
    public TimeSpan OutcomeTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long the <see cref="ICredentialOpenings"/>, together, have to be told of an opening. Nothing that opened it waits:
    /// past it, they're cancelled, logged, and left running.
    /// </summary>
    public TimeSpan CredentialOpeningTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long a write's idempotency key holds, counted from just before its commit (what runs at COMMIT, a deferred
    /// constraint, runs inside it): a retry within it gets the first result back; one after it runs as a new request. A
    /// process's step's key isn't held to it: it's kept while the process's job's row is in Oxbow's table, in any state.
    /// </summary>
    public TimeSpan IdempotencyKeyLifetime { get; set; } = TimeSpan.FromHours(24);

    /// <summary>
    /// The release writing the audit and product events: the entry assembly's informational version by default, so a fact
    /// says which build made it, during a rolling deploy too.
    /// </summary>
    public string? AppVersion { get; set; } = EventFacts.EntryVersion();

    private readonly Dictionary<Type, LeveeModuleOptions> _modules = [];

    /// <summary>A Levee module's options, made the first time its extension or its registration asks.</summary>
    internal T Module<T>()
        where T : LeveeModuleOptions, new()
    {
        if (!_modules.TryGetValue(typeof(T), out var options))
        {
            _modules[typeof(T)] = options = new T();
        }
        return (T)options;
    }

    /// <summary>Every module's options the app configured, or a module asked for.</summary>
    internal IEnumerable<LeveeModuleOptions> Modules => _modules.Values;

    /// <summary>
    /// The platform's jobs a write at a parent's level may enqueue, each sent by the one principal a module declares it with:
    /// the module's own work that write announces (an invitation's email), which commits with it. Any other job from there is
    /// refused, since nothing keeps a parent with a job.
    /// </summary>
    internal List<ParentWriteJob> ParentWriteJobs { get; } = [];

    /// <summary>
    /// The operations a module's own sender runs, each declared by the module as it registers from what the app configured for it
    /// (an invitation's delivery, a webhook's): the sender is granted those alone, by their types, never by a word they share,
    /// and refused anything else; the app's policy still decides the ones it's granted.
    /// </summary>
    internal List<ModuleSend> ModuleSends { get; } = [];

    /// <summary>
    /// The system principals' subjects each composed module sends as, whatever it's configured to send: one with no operation
    /// declared (its delivery taken out) runs none, a job it queued before included.
    /// </summary>
    internal HashSet<string> ModuleSenders { get; } = new(StringComparer.Ordinal);

    /// <summary>The roles a partition's members hold (<see cref="Membership"/>); empty until declared.</summary>
    internal MembershipRoles Roles { get; } = new();

    /// <summary>
    /// Declares, once, the roles a partition's members (<see cref="IMemberPrincipal"/>) hold and the access words each grants:
    /// a member runs a partition's operation only where one of their roles grants its access. The first role is the top one, which
    /// no change leaves a partition without.
    /// </summary>
    public LeveeOptions Membership(Action<MembershipRoles> roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        roles(Roles);
        return this;
    }

    /// <summary>
    /// The leads the credentials the app hands out are written with (an API key's, a registered client's, a third party's client's),
    /// each kind's current lead issued and its retired ones still read, declared once (<c>levee new</c>'s <c>&lt;App&gt;Credentials.Leads</c>).
    /// The database lists the same, which the owner writes after migrating, <c>LeveeSchema.CredentialLeads</c>: its Tool from that
    /// declaration, or a migration where the app's migrations write them instead. A Host whose leads differ doesn't start, nor one that reads
    /// a kind it declares none for (API keys, clients registered at <c>connect/register</c>); a credential issued with none is
    /// refused at the call.
    /// </summary>
    public LeveeOptions CredentialLeads(CredentialLeads leads)
    {
        ArgumentNullException.ThrowIfNull(leads);
        if (leads.Problem() is { } problem)
        {
            throw new ArgumentException(problem, nameof(leads));
        }
        Leads = leads;
        return this;
    }

    internal CredentialLeads Leads { get; private set; } = new();

    /// <summary>
    /// Opens <typeparamref name="TOperation"/>, an operation a module of Levee's own contributes and the platform's staff's
    /// alone by default, to callers who aren't staff: they reach the app's access policy, which decides them as it decides
    /// its own operations (no module grants them). Staff are decided as before. One that isn't a module's operation the app
    /// composes refuses the start.
    /// </summary>
    public LeveeOptions BeyondStaff<TOperation>()
        where TOperation : IOperation
    {
        BeyondStaffOperations.Add(typeof(TOperation));
        return this;
    }

    /// <summary>The staff-only operations the app opened to callers who aren't staff (<see cref="BeyondStaff{TOperation}"/>).</summary>
    internal HashSet<Type> BeyondStaffOperations { get; } = [];

    /// <summary>Where the Host maps what Levee serves over HTTP: its operations and its health.</summary>
    public LeveePaths Paths { get; } = new();
}

/// <summary>An operation a module's sender runs: <paramref name="Operation"/>, sent as the system principal named <paramref name="Sender"/>.</summary>
internal sealed record ModuleSend(string Sender, Type Operation);

/// <summary>A platform job a write at a parent's level may enqueue: <paramref name="Operation"/>, sent as <paramref name="Sender"/> alone.</summary>
internal sealed record ParentWriteJob(SystemPrincipal Sender, Type Operation);
