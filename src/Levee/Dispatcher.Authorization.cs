using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Levee;

public sealed partial class Dispatcher
{
    /// <summary>Every module's grants, by the word each answers for: composed as the dispatcher is first resolved.</summary>
    internal AccessGrants Grants { get; set; } = AccessGrants.None;

    /// <summary>
    /// Whether <paramref name="principal"/> may run <paramref name="operation"/>, without running it: its scope, then the
    /// access policy. What every call is checked by first, and what a job's enqueue is checked by, as its caller. Asked alone
    /// it's no call (the job is one when it runs), so it isn't observed; but its policy runs as no operation, as every call's
    /// does, even when a handler asks (enqueuing).
    /// </summary>
    /// <returns>Null to allow; the refusal otherwise.</returns>
    internal async Task<Error?> AuthorizeAsync(IOperation operation, Principal principal, CancellationToken ct)
    {
        using var alone = AmbientOperation.Suspend();
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(principal);
        if (catalog.Find(operation.GetType()) is not { } descriptor)
        {
            return Unknown(operation);
        }
        var scope = ScopeOf(descriptor, operation, principal);
        return scope.IsSuccess ? await AuthorizeAsync(descriptor, operation, principal, scope.Value, observed: null, ct) : scope.Error;
    }

    /// <summary>As <see cref="AuthorizeAsync(IOperation, Principal, CancellationToken)"/>, with the scope it authorized: what a job stores to run in.</summary>
    internal async Task<Result<WorkScope>> AuthorizeScopeAsync(IOperation operation, Principal principal, CancellationToken ct)
    {
        var enqueuing = AmbientOperation.Current as OperationContext;
        using var alone = AmbientOperation.Suspend();
        if (catalog.Find(operation.GetType()) is not { } descriptor)
        {
            return Unknown(operation);
        }
        // A job runs with no one to approve it: what a person must approve is sent as a call they approve.
        if (descriptor.Destructive)
        {
            throw new InvalidOperationException(ApprovalChecks.Enqueued.Format(descriptor.Name));
        }
        if (HeldToParent(descriptor, principal, "is enqueued") is { } parent)
        {
            return parent;
        }
        if (HandedOff(descriptor.Name, principal) is { } handed)
        {
            return handed;
        }
        // Nothing keeps a parent with a job, and a parent's write enqueues none: a module's declared platform job
        // aside, sent by the very principal it was declared with.
        if (descriptor.Level == ScopeLevel.Parent)
        {
            throw new InvalidOperationException(MembershipChecks.ParentLevelJob.Format(descriptor.Name));
        }
        if (enqueuing is { Scope.Parent: not null }
            && !options.ParentWriteJobs.Any(j => ReferenceEquals(principal, j.Sender) && j.Operation == descriptor.InputType))
        {
            throw new InvalidOperationException(MembershipChecks.AtParentWrite.Format(enqueuing.Descriptor.Name, $"enqueues {descriptor.Name}",
                "enqueue it from a partition's write, or from the caller once this write has committed"));
        }
        // A confined process's enqueue is held to its scope as its own steps are.
        var scope = Confine(ScopeOf(descriptor, operation, principal), descriptor, principal);
        if (!scope.IsSuccess)
        {
            return scope.Error;
        }
        if (await AuthorizeAsync(descriptor, operation, principal, scope.Value, observed: null, ct) is { } denied)
        {
            return denied;
        }
        return Enqueues(descriptor, principal, scope.Value, enqueuing) is { } unentitled ? unentitled : scope.Value;
    }

    /// <summary>
    /// A member's job in a partition, judged as it's enqueued by the membership its own unit of work pinned: only in that
    /// partition, and only where a role it holds there grants the job's access. Its run is pinned again, as whoever the app restores.
    /// </summary>
    private static Error? Enqueues(OperationDescriptor descriptor, Principal principal, WorkScope scope, OperationContext? enqueuing)
    {
        if (principal is not IMemberPrincipal || scope.Key is null)
        {
            return null;
        }
        if (enqueuing?.MemberGrants is not { } grants || enqueuing.Principal != principal || enqueuing.Scope.Partition != scope.Partition)
        {
            return Error.Forbidden(LeveeErrors.NotAMember, $"{descriptor.Name} is enqueued by a member into a partition its own operation's membership doesn't hold.");
        }
        return grants.Contains(descriptor.Access)
            ? null
            : RoleRefused(enqueuing.Held!.All, descriptor.Access);
    }

    /// <summary>As <see cref="AuthorizeAsync(IOperation, Principal, CancellationToken)"/>, by name and JSON, for a client.</summary>
    internal async Task<Error?> AuthorizeFromClientAsync(string name, JsonElement input, Principal principal, CancellationToken ct)
    {
        using var alone = AmbientOperation.Suspend();
        ArgumentNullException.ThrowIfNull(principal);
        var found = Find(name, fromClient: true);
        if (!found.IsSuccess)
        {
            return found.Error;
        }
        var operation = ContractWire.ReadInput(found.Value, input, e => LogInputRefused(log, e, found.Value.Name));
        if (!operation.IsSuccess)
        {
            return operation.Error;
        }
        var scope = ScopeOf(found.Value, operation.Value, principal);
        if (!scope.IsSuccess)
        {
            return scope.Error;
        }
        try
        {
            return await AuthorizeAsync(found.Value, operation.Value, principal, scope.Value, observed: null, ct)
                ?? await AdmitAsync(found.Value, operation.Value, principal, scope.Value, observed: null, ct);
        }
        catch (Exception e) when (!(e is OperationCanceledException && ct.IsCancellationRequested))
        {
            return Unexpected(e, found.Value);
        }
    }

    /// <summary>
    /// The admissions alone, in a read-only unit of work of their own: what a subscription, which holds no transaction while it
    /// streams, is admitted by as it opens and each time a projection checks it again.
    /// </summary>
    // view: told the caller's roles where it reads (its own, its parent's), as the unit of work found them; none where none opened.
    private async Task<Error?> AdmitAsync(OperationDescriptor descriptor, IOperation operation, Principal principal, WorkScope scope, Observation? observed,
        CancellationToken ct, StrongBox<HeldRoles?>? view = null)
    {
        // A join is written by the write alone, so asking ahead is the policy's: its admissions run once it has joined.
        if (descriptor.Joins != Join.None)
        {
            return null;
        }
        await using var services = OwnedScope.Of(scopes, log, descriptor.Name);
        var admissions = services.ServiceProvider.GetServices<IAdmission>().ToList();
        // A caller held to a parent, or a member, is held as a unit of work opens, and a partition ended is refused there, so one
        // opens to ask wherever there's a partition, admissions or not.
        if (admissions.Count == 0 && scope.Key is null && !(principal is IParentScopedPrincipal or IMemberPrincipal && scope.Parent is not null))
        {
            return null;
        }
        var factory = services.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>();
        try
        {
            var reading = scope with { ReadOnly = true };
            await using var unit = await factory.BeginAsync(reading, principal, (ITransactionWitness?)observed ?? Unwitnessed.Instance, ct);
            var held = Held(unit);
            if (view is not null)
            {
                view.Value = held;
            }
            if (RoleRefuses(descriptor, principal, reading, held) is { } unentitled)
            {
                return unentitled;
            }
            // What opened it depends on what its admissions read, holding no authority of it.
            var context = new OperationContext(principal, descriptor, reading, Now())
            {
                Held = held,
                Declared = catalog.Words,
                AdmittedFor = observed?.PartOf,
                HeldTo = observed?.PartOf?.HeldTo,
            };
            services.ServiceProvider.GetRequiredService<CurrentOperation>().Context = context;
            foreach (var admission in admissions)
            {
                if (await AdmitObservedAsync(admission, operation, context, observed, ct) is { } refused)
                {
                    observed?.Refused(Refuser.Admission, admission.GetType(), refused);
                    return refused;
                }
            }
            return null;
        }
        catch (Exception e) when (factory.Classify(e) is { } error)
        {
            return error;
        }
    }

    /// <summary>
    /// What a person joins as their write's unit of work opens: the top role of a partition no one holds, or an invitation to one
    /// of their verified addresses, asked of the provider before anything opens. Null for an operation that joins nothing.
    /// </summary>
    private async Task<JoinRequest?> JoinOfAsync(OperationDescriptor descriptor, IOperation operation, Principal principal, IServiceProvider services, CancellationToken ct)
    {
        if (descriptor.Joins == Join.None || principal is not IMemberPrincipal)
        {
            return null;
        }
        if (options.Roles.Top is null)
        {
            throw new InvalidOperationException(MembershipChecks.Undeclared.Format(descriptor.Name, principal.GetType().Name));
        }
        // Refused before the provider is asked for addresses nothing would match them against.
        if (descriptor.Joins == Join.Invited && services.GetService<ComposedModules>()?.Provides<IInvitations>() != true)
        {
            throw new InvalidOperationException(UncomposedInvitations.Uncomposed.Format(descriptor.Name, "joins its caller by an invitation (Joins = Join.Invited)"));
        }
        return new JoinRequest(descriptor.Joins, [.. options.Roles.Names],
            descriptor.Joins == Join.Invited ? await VerifiedAddresses.OfAsync(services, principal, descriptor.Name, ct) : [],
            descriptor.Joins == Join.Invited ? (operation as IAcceptsInvitation)?.Invitation : null);
    }

    /// <summary>
    /// For a member in a partition or at a parent's level, whether a role its unit of work pinned grants the operation's
    /// access: in a partition its own and its parent's, any; the membership itself the unit of work held as it opened
    /// (<see cref="LeveeErrors.NotAMember"/>), so no admission of the app's asks.
    /// </summary>
    private Error? RoleRefuses(OperationDescriptor descriptor, Principal principal, WorkScope scope, HeldRoles? held)
    {
        if (!MembershipJudges(descriptor, principal, scope))
        {
            return null;
        }
        if (options.Roles.Top is null)
        {
            throw new InvalidOperationException(MembershipChecks.Undeclared.Format(descriptor.Name, principal.GetType().Name));
        }
        var refused = held is null ? Error.Forbidden(LeveeErrors.NotAMember, "The caller isn't a member here.")
            : held.Access.Contains(descriptor.Access) ? null
            : RoleRefused(held.All, descriptor.Access);
        if (refused is not null)
        {
            LogDenied(log, descriptor.Name, refused.Code);
        }
        return refused;
    }

    /// <summary>The roles a member's unit of work pinned, as sets, and what they grant; null for a caller it pinned none for.</summary>
    private HeldRoles? Held(IUnitOfWork unit) => unit.Pinned is { Member: true } pinned ? options.Roles.Held(pinned) : null;

    private static Error RoleRefused(RoleSet held, string access) =>
        Error.Forbidden(LeveeErrors.RoleRefused, $"None of the caller's roles here ({held}) grants '{access}'.");

    /// <summary>The call that code running here is part of, as a send from here would be (<see cref="OperationContext.PartOf"/>); null outside one.</summary>
    internal static OperationContext? Running =>
        AmbientOperation.Current as OperationContext ?? (AmbientOperation.Current as SubscriptionContext)?.Reader ?? AmbientOperation.CheckedFor;

    /// <summary>As <see cref="AdmitOneAsync"/>, a step of the call's dev trace where it has one: who decided, how long it took, its code if it refused.</summary>
    private async Task<Error?> AdmitObservedAsync(IAdmission admission, IOperation operation, OperationContext context, Observation? observed, CancellationToken ct)
    {
        if (observed?.Dev is not { } dev)
        {
            return await AdmitOneAsync(admission, operation, context, ct);
        }
        var since = DevCapture.Mark();
        var admitter = Telemetry.Name(admission.GetType());
        var detail = $"{admitter} threw";
        try
        {
            var refused = await AdmitOneAsync(admission, operation, context, ct);
            detail = refused is null ? admitter : $"{admitter} refused: {Telemetry.Bounded(refused.Code, context.Descriptor, catalog)}";
            if (refused is not null)
            {
                dev.Refused($"admission {admitter}");
            }
            return refused;
        }
        finally
        {
            dev.Step(DevStepName.Admission, since, detail);
        }
    }

    /// <summary>One admission's decision, in a check's holder of its own: what it left running acts for no call once it returns.</summary>
    private static async Task<Error?> AdmitOneAsync(IAdmission admission, IOperation operation, OperationContext context, CancellationToken ct)
    {
        AmbientOperation.CheckedFor = context;
        using (AmbientOperation.Check())
        {
            return await admission.AdmitAsync(operation, context, ct);
        }
    }

    /// <summary>
    /// What a caller held to a parent may not ask for: work no unit of work holds to its parent as it's asked (a stream, which
    /// opens none; a job, which runs later as whoever enqueued it).
    /// </summary>
    internal static Error? HeldToParent(OperationDescriptor descriptor, Principal principal, string what) =>
        principal is IParentScopedPrincipal
            ? Error.Forbidden(LeveeErrors.ParentElsewhere, $"{descriptor.Name} {what} by a caller held to a parent, which nothing holds to that parent as it runs.")
            : null;

    /// <summary>
    /// What a client a member consented to at a parent may not open: a stream, which holds no unit of work while it streams, so
    /// nothing would hold it to the parent's membership and the partition's parent as each of its answers is read.
    /// </summary>
    internal static Error? StreamsUnderParent(OperationDescriptor descriptor, Principal principal) =>
        ParentBound.Of(principal) is not null
            ? Error.Forbidden(LeveeErrors.ParentElsewhere, $"{descriptor.Name} streams, and its caller acts under a member's consent at a parent, which no stream is held to as it runs. "
                + "Send it from a connection consented in the partition, or from the member's own session.")
            : null;

    /// <summary>
    /// What a client staff connected may not ask for: queued work (a job, a process), which runs later, in a worker, where neither
    /// the consent the staff gave it nor the grant it was issued under is read. Refused for the call that asked too
    /// (<see cref="OperationContext.Refuse"/>), so its write rolls back whatever its handler makes of the refusal.
    /// </summary>
    internal static Error? StaffConnected(string operation, string what, Principal principal, OperationContext? asking) =>
        principal is IStaffDelegatePrincipal || StaffDelegation.Of(principal) is not null
            ? Queued(operation, what, asking)
            : null;

    private static Error Queued(string operation, string what, OperationContext? asking)
    {
        var refusal = Error.Forbidden(LeveeErrors.StaffConnectionQueued, $"{operation} {what} by a client staff connected, whose work runs as it's asked: "
            + "nothing holds queued work to the connection. Send it from the staff's own session.");
        return asking?.Refuse(refusal) ?? refusal;
    }

    private async Task<Error?> AuthorizeAsync(OperationDescriptor descriptor, IOperation operation, Principal principal, WorkScope scope,
        Observation? observed, CancellationToken ct)
    {
        if (observed?.Dev is not { } dev)
        {
            return (await DecideAccessAsync(descriptor, operation, principal, scope, observed, ct)).Denied;
        }
        var since = DevCapture.Mark();
        var policy = Telemetry.Name(access.GetType());
        string? detail = $"{policy} threw";
        try
        {
            var (denied, limited) = await DecideAccessAsync(descriptor, operation, principal, scope, observed, ct);
            // Told apart from the policy's refusal: a credential's limits refuse whatever the policy granted.
            var by = denied is null ? null : limited ? "credential limits" : denied.Code == LeveeErrors.StaffOnly ? "staff-only" : $"access policy {policy}";
            detail = by is null ? policy : $"refused by {by}: {Telemetry.Bounded(denied!.Code, descriptor, catalog)}";
            if (by is not null)
            {
                dev.Refused(by);
            }
            return denied;
        }
        finally
        {
            dev.Step(DevStepName.Authorize, since, detail);
        }
    }

    /// <summary>The policy's decision, then the credential's limits: refused, and whether it was the limits that refused.</summary>
    private async Task<(Error? Denied, bool ByLimits)> DecideAccessAsync(OperationDescriptor descriptor, IOperation operation, Principal principal, WorkScope scope,
        Observation? observed, CancellationToken ct)
    {
        Error? denied;
        var byLimits = false;
        var request = new AccessRequest(principal, descriptor, operation, scope);
        // Before any grant or policy: one that grants by word or by kind never hands a module's staff operation to anyone else.
        if (!StaffCallers.Pass(descriptor, principal, options))
        {
            denied = StaffCallers.Refusal(descriptor);
            LogDenied(log, descriptor.Name, denied.Code);
            observed?.Refused(Refuser.AccessPolicy, access.GetType(), denied);
            return (denied, false);
        }
        // A module's sender runs what its module declared, and nothing else, whatever word it shares or the policy grants by kind.
        var sender = ModuleSenders.Of(principal, options);
        if (sender is not null && !ModuleSenders.Runs(sender, descriptor, options))
        {
            denied = ModuleSenders.Refusal(sender, descriptor);
            LogDenied(log, descriptor.Name, denied.Code);
            observed?.Refused(Refuser.AccessPolicy, access.GetType(), denied);
            return (denied, false);
        }
        // A call sent from inside another is part of it, and so is what its policy sends: the answer decides what that one keeps.
        AmbientOperation.CheckedFor = observed?.PartOf;
        // Staff are granted a module's staff operations by the module, as its grants would, and no one else is: whom the app
        // opened one to, its policy decides as its own. The app's policy still decides staff.
        if (descriptor.StaffOnly)
        {
            request = request with { ModuleGranted = StaffCallers.Are(principal) };
        }
        // Granted by the module that declared it, as its grants would: the app's policy still decides it.
        else if (sender is not null)
        {
            request = request with { ModuleGranted = true };
        }
        else if (Grants.Of(descriptor.Access) is { } grant)
        {
            // Its own holder, ended as it answers: what it left running acts for no call while the policy decides.
            using (AmbientOperation.Check())
            {
                request = request with { ModuleGranted = await grant.GrantsAsync(request, ct) };
            }
        }
        using (AmbientOperation.Check())
        {
            denied = await access.AuthorizeAsync(request, ct);
        }
        // A credential's limit holds whatever the policy grants: Levee's, so no policy can forget it.
        if (denied is null && CredentialLimits.Refuses(descriptor, principal, scope) is { } limited)
        {
            (denied, byLimits) = (limited, true);
        }
        if (denied is not null)
        {
            LogDenied(log, descriptor.Name, denied.Code);
            observed?.Refused(Refuser.AccessPolicy, access.GetType(), denied);
        }
        return (denied, byLimits);
    }

    /// <summary>
    /// Where the operation runs, as it declares: its input's scope, its caller's, or every scope (platform). A scope it needs
    /// and lacks is a refusal, never the platform's by default.
    /// </summary>
    /// <summary>A scope key the app computes (a getter that parses an id) may throw: a bug, answered as one.</summary>
    // pinned: the caller's scope as it was when the work was asked for (a job's enqueue, a stream's opening). A caller-scoped
    // operation whose caller is now scoped elsewhere is refused, not moved there.
    private Result<WorkScope> ScopeOf(OperationDescriptor descriptor, IOperation operation, Principal principal, string? pinned = null)
    {
        try
        {
            // Read once: every decision in the call is about the same scope, however the principal computes it.
            var caller = (principal as IScopedPrincipal)?.ScopeKey;
            if (pinned is not null && descriptor.CallerScoped && caller != pinned)
            {
                return Error.Forbidden(LeveeErrors.ScopeViolation, $"{descriptor.Name}'s caller is now scoped elsewhere than when it was asked for.");
            }
            var scoped = descriptor.Level == ScopeLevel.Parent
                ? AtParent(descriptor, operation, principal)
                : Scoping(descriptor, operation, caller);
            scoped = scoped.IsSuccess ? Holding(descriptor, operation, principal, scoped.Value) : scoped;
            // Only a person becomes a member: a guest verifies first, and a credential or the platform is granted by the policy.
            return descriptor.Joins != Join.None && principal is not IMemberPrincipal && scoped.IsSuccess
                ? principal is AnonymousPrincipal
                    ? Error.Unauthenticated($"{descriptor.Name} makes its caller a member: sign in first.")
                    : Error.Forbidden(LeveeErrors.NotAMember, $"{descriptor.Name} makes its caller a member, and only a person (IMemberPrincipal) becomes one.")
                : principal is AnonymousPrincipal && (scoped is { IsSuccess: false, Error.Code: LeveeErrors.CallerUnscoped })
                ? Error.Unauthenticated($"{descriptor.Name} runs in its caller's own scope: sign in first.")
                : scoped.IsSuccess && (CallerRefused(descriptor.Name, principal, scoped.Value) ?? (principal as ParentNamer)?.Refuses(descriptor, scoped.Value)) is { } refused
                    ? refused
                    : scoped;
        }
        catch (Exception e)
        {
            return Unexpected(e, descriptor);
        }
    }

    /// <summary>
    /// Why <paramref name="principal"/> may never act at <paramref name="at"/>, whatever the policy grants and whatever it runs
    /// (<paramref name="what"/>): null when nothing about the caller alone refuses it.
    /// </summary>
    internal static Error? CallerRefused(string what, Principal principal, WorkScope at) =>
        // Every tenant's rows are never what anyone may do, whatever the policy grants: that's Unscoped, which sees none.
        principal is AnonymousPrincipal && at.Platform
            ? Error.Unauthenticated($"{what} runs across every scope: sign in first.")
            // A policy may grant a caller held to a parent without reading the scope (LEVEE113), since the database holds
            // each partition's work to that parent: so it never reaches every partition's rows at once.
            : principal is IParentScopedPrincipal && at.Platform
                ? Error.Forbidden(LeveeErrors.ParentElsewhere, $"{what} runs across every scope, and its caller is held to a parent.")
                // A member's reach is the partitions it belongs to, so a policy granting it by kind (LEVEE113 credits that)
                // never reaches every partition's rows at once.
                : principal is IMemberPrincipal && at.Platform
                    ? Error.Forbidden(LeveeErrors.NotAMember, $"{what} runs across every scope, and its caller is a member of partitions.")
                    // A guest reaches its own partition and what's in no one's, whatever the policy grants it.
                    : Guests.Confined(principal) && !at.Unscoped && at.Partition != principal.Subject
                        ? Error.Forbidden(LeveeErrors.GuestElsewhere, $"{what} runs {(at.Platform ? "across every scope" : "in another partition")}, and its caller is a guest, held to its own.")
                        : HolderRefused(what, principal, at);

    /// <summary>
    /// A held caller (<see cref="IHeldPrincipal"/>) acts only in its own scope's key, as that key's holder, or in no one's: a key
    /// alone doesn't say whose holder it is, since another tenant may use the same one. Never every holder's rows.
    /// </summary>
    private static Error? HolderRefused(string what, Principal principal, WorkScope at)
    {
        if (HeldBy(principal) is not { } holder)
        {
            return null;
        }
        var bound = (principal as IScopedPrincipal)?.ScopeKey;
        return at.EveryHolder
                ? Error.Forbidden(LeveeErrors.HolderElsewhere, $"{what} reaches every holder's rows, and its caller holds {holder}.")
            : at.Unscoped ? null
            : string.IsNullOrWhiteSpace(bound)
                ? Error.Forbidden(LeveeErrors.HolderElsewhere, $"{what} runs in a scope, and its caller holds {holder} in none: a holder is inside its caller's scope (IScopedPrincipal).")
            : at.Key != bound
                ? Error.Forbidden(LeveeErrors.HolderElsewhere, $"{what} runs {(at.Key is { } key ? $"in {key}" : at.Parent is not null ? "at a parent's level" : "across every scope")}, and its caller holds {holder} in {bound} alone.")
                : null;
    }

    /// <summary>The holder <paramref name="principal"/>'s credentials give it, or null where it's held to none.</summary>
    internal static string? HeldBy(Principal principal) => principal is IHeldPrincipal { Holder: var holder } && !string.IsNullOrWhiteSpace(holder) ? holder : null;

    /// <summary>The platform itself, or a job it enqueued: the only callers whose input may name a holder.</summary>
    private static bool Platforms(Principal principal) => principal is SystemPrincipal or JobPrincipal { System: true };

    /// <summary>
    /// <paramref name="scope"/> with its holder: its caller's, or for the platform's own work, its input's; every holder for an
    /// operation declaring <see cref="Holders.Any"/>, which names none. One state at a time: none, one, or every one.
    /// </summary>
    private static Result<WorkScope> Holding(OperationDescriptor descriptor, IOperation operation, Principal principal, WorkScope scope)
    {
        if (descriptor.Holders == Holders.Consent)
        {
            return Consenting(descriptor, operation, principal, scope);
        }
        var every = descriptor.Holders == Holders.Any;
        // A null or empty key names no holder, whoever sends it.
        if (operation is IHeldOperation { HolderKey: { Length: > 0 } key })
        {
            if (!Platforms(principal))
            {
                return Error.Forbidden(LeveeErrors.HolderElsewhere, $"{descriptor.Name} names its holder in its input, which only the platform's own work does: a caller's holder is its credentials'.");
            }
            return string.IsNullOrWhiteSpace(key) ? Error.Validation(LeveeErrors.InvalidInput, $"{descriptor.Name} names a blank holder.")
                : every ? Error.Forbidden(LeveeErrors.HolderElsewhere, $"{descriptor.Name} reaches every holder's rows, and its input names one.")
                : scope.Key is null ? Error.Forbidden(LeveeErrors.HolderElsewhere, $"{descriptor.Name} names a holder, and runs in no partition's scope, where none is.")
                // The platform's own work held to one holder (a job or a process it started for it) names no other.
                : HeldBy(principal) is { } held && held != key
                    ? Error.Forbidden(LeveeErrors.HolderElsewhere, $"{descriptor.Name} names {key} in its input, and its caller holds {held}.")
                : scope with { Holder = key };
        }
        // Refused, if it must be, where every caller is judged (HolderRefused); in no one's scope it holds nothing.
        return scope with { Holder = scope.Unscoped ? null : HeldBy(principal), EveryHolder = every };
    }

    /// <summary>
    /// A person's consent for the holder its input names: its caller signed in (a sign-in it names) and holding none, in one
    /// partition's scope, acting for that holder, whose rows the database shows it, never as the holder. A held caller, the
    /// holder itself among them, is refused here, before anything of the consent runs.
    /// </summary>
    private static Result<WorkScope> Consenting(OperationDescriptor descriptor, IOperation operation, Principal principal, WorkScope scope)
    {
        if (HeldBy(principal) is { } held)
        {
            return Error.Forbidden(LeveeErrors.HolderElsewhere, $"{descriptor.Name} consents for a holder its caller doesn't hold, and its caller holds {held}: a holder's own call never consents for it.");
        }
        if (descriptor.Streams)
        {
            return Error.Forbidden(LeveeErrors.HolderElsewhere, $"{descriptor.Name} consents for a holder and streams, and a person consenting for a holder reads nothing of the holder's.");
        }
        if (operation is not IHeldOperation { HolderKey: { } key } || string.IsNullOrWhiteSpace(key))
        {
            return Error.Validation(LeveeErrors.InvalidInput, $"{descriptor.Name} consents for a holder, and its input names none (its HolderKey null, empty or blank). "
                + "Fix: name the holder it consents for, string? IHeldOperation.HolderKey => <YourHolder>, and its finish's from its callback, <YourCallback>.Holder.");
        }
        if (scope.Key is null || scope.Unscoped || scope.Parent is not null)
        {
            return Error.Forbidden(LeveeErrors.HolderElsewhere, $"{descriptor.Name} consents for a holder, and runs in no partition's scope, where a holder is.");
        }
        if (principal is not ISessionPrincipal { SessionId: { } session } || string.IsNullOrWhiteSpace(session))
        {
            return Error.Forbidden(LeveeErrors.HolderElsewhere, $"{descriptor.Name} consents for a holder, and its caller names no sign-in (ISessionPrincipal): a holder's consent is begun and finished in one sign-in.");
        }
        return scope with { Holder = key, Consenting = true };
    }

    private static Result<WorkScope> AtParent(OperationDescriptor descriptor, IOperation operation, Principal principal)
    {
        if (descriptor.Platform || descriptor.Unscoped || descriptor.CallerScoped || operation is IScopedOperation)
        {
            return Error.Forbidden(LeveeErrors.ScopeUndeclared, $"{descriptor.Name} must declare one scope: its input's, its caller's, its caller's parent's, none, or the platform's.");
        }
        var held = (principal as IParentScopedPrincipal)?.ParentKey ?? ParentBound.Of(principal);
        if (operation is not IParentScopedOperation named)
        {
            return held is { } key && !string.IsNullOrWhiteSpace(key)
                ? new WorkScope(null, descriptor.ReadOnly) { Parent = key }
                : Error.Forbidden(LeveeErrors.CallerUnscoped, $"{descriptor.Name} runs at its caller's parent's level, and this caller is held to no parent.");
        }
        if (named.ParentKey is not { } parent || string.IsNullOrWhiteSpace(parent))
        {
            return Error.Validation(LeveeErrors.ScopeMissing, $"{descriptor.Name} needs its parent.");
        }
        // A credential bound to one scope reaches no parent, whatever else its principal is.
        if (principal is IScopedPrincipal { ScopeKey: var bound } && !string.IsNullOrWhiteSpace(bound))
        {
            return Error.Forbidden(LeveeErrors.ParentElsewhere, $"{descriptor.Name} runs at the parent its input names, and its caller is bound to one scope.");
        }
        // A member's consent at a parent reaches that parent's level alone, held to their membership there as any member's call.
        if (ParentBound.Of(principal) is { } consented && consented != parent)
        {
            return Error.Forbidden(LeveeErrors.ParentElsewhere, $"{descriptor.Name} names a parent other than the one its caller's consent is at.");
        }
        if (principal is IParentScopedPrincipal)
        {
            return held == parent && !string.IsNullOrWhiteSpace(held) && descriptor.ReadOnly
                ? new WorkScope(null, ReadOnly: true) { Parent = parent }
                : Error.Forbidden(LeveeErrors.ParentElsewhere, held == parent
                    ? $"{descriptor.Name} writes at its parent's level, which only the parent's members do."
                    : $"{descriptor.Name} names a parent other than the one its caller is held to.");
        }
        return principal switch
        {
            IMemberPrincipal => new WorkScope(null, descriptor.ReadOnly) { Parent = parent },
            AnonymousPrincipal => Error.Unauthenticated($"{descriptor.Name} runs at the parent its input names, which its members reach: sign in first."),
            _ => Error.Forbidden(LeveeErrors.NotAMember, $"{descriptor.Name} runs at the parent its input names, which only its members reach."),
        };
    }

    private static Result<WorkScope> Scoping(OperationDescriptor descriptor, IOperation operation, string? caller) =>
        (descriptor.Platform || descriptor.Unscoped, descriptor.CallerScoped, operation) switch
        {
            (true, false, not IScopedOperation) when !(descriptor.Platform && descriptor.Unscoped) =>
                new WorkScope(null, descriptor.ReadOnly) { Unscoped = descriptor.Unscoped },
            (false, true, not IScopedOperation) => caller is { } key && !string.IsNullOrWhiteSpace(key)
                ? new WorkScope(key, descriptor.ReadOnly)
                : Error.Forbidden(LeveeErrors.CallerUnscoped, $"{descriptor.Name} runs in its caller's scope, and this caller has none."),
            (false, false, IScopedOperation { ScopeKey: { } key }) when !string.IsNullOrWhiteSpace(key) => new WorkScope(key, descriptor.ReadOnly),
            (false, false, IScopedOperation) => Error.Validation(LeveeErrors.ScopeMissing, $"{descriptor.Name} needs its scope."),
            _ => Error.Forbidden(LeveeErrors.ScopeUndeclared, $"{descriptor.Name} must declare one scope: its input's, its caller's, none, or the platform's."),
        };

    /// <summary>
    /// A write's turn against its guest's move, taken as its transaction begins, keyed by the guest (the move's partition, a
    /// guest's subject): the move's own, exclusive; a guest's write, scoped or not, shared, then refused where the guest's work
    /// has moved or is moving, so one that passed its authentication before the move never commits after the move read the
    /// guest's work. A write sent from inside a call that holds the same guest's turn goes in it (asked for a lock of its own, it
    /// would queue behind a move waiting on that call), and that call ends only after it. The turn this call holds, and the one
    /// it went in.
    /// </summary>
    private static async Task<(Error? Refused, GuestTurn? Own, GuestTurn? Entered)> GuestTurnAsync(Principal principal, WorkScope scope, IUnitOfWork unit,
        Observation observed, IServiceProvider services, CancellationToken ct)
    {
        if (scope.ReadOnly)
        {
            return (null, null, null);
        }
        if (observed.Once is { Alone: true, Partition: var moving })
        {
            await unit.HoldGuestAsync(moving, exclusive: true, ct);
            return (null, new GuestTurn(moving), null);
        }
        if (principal is not IGuestPrincipal || services.GetService<IGuestWrites>() is not { } writes)
        {
            return (null, null, null);
        }
        var guest = principal.Subject;
        if (TurnAbove(observed.SentBy, guest) is { } above && above.TryEnter())
        {
            return (null, new GuestTurn(guest), above);
        }
        await unit.HoldGuestAsync(guest, exclusive: false, ct);
        return await writes.HoldsAsync(guest, ct)
            ? (null, new GuestTurn(guest), null)
            : (Error.Unauthenticated("The guest's work moved, or is moving, to the person who signed in: sign in as them to go on."), null, null);
    }

    private static GuestTurn? TurnAbove(OperationContext? sending, string guest)
    {
        for (var above = sending; above is not null; above = above.SentBy)
        {
            if (above.GuestTurn is { } turn && turn.Guest == guest)
            {
                return turn;
            }
        }
        return null;
    }
}
