using Microsoft.Extensions.DependencyInjection;

namespace Levee;

public sealed partial class Dispatcher
{
    private bool? _policyLists;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, bool> AdmissionLists = new();

    private IAccessPolicy Access => access;

    /// <summary>
    /// Whether the catalog holds an operation only staff are shown: a listing then judges its caller, whatever the app's policy
    /// and admissions answer of listing.
    /// </summary>
    private bool StaffOnlyListed => _staffOnlyListed ??= catalog.All.Any(o => o.StaffOnly && !o.Internal);

    private bool? _staffOnlyListed;

    private LeveeOptions Options => options;

    /// <summary>Whether the app's policy answers <see cref="IAccessPolicy.ListsAsync"/>.</summary>
    private bool PolicyLists => _policyLists ??= Answers(access.GetType(), typeof(IAccessPolicy), nameof(IAccessPolicy.ListsAsync));

    /// <summary>One listing of the catalog, its admissions resolved once for it, in a scope it disposes.</summary>
    internal CatalogListing Listing() => new(this, OwnedScope.Of(scopes, log, "a listing"));

    /// <summary>
    /// Which of <paramref name="operations"/> are listed to <paramref name="principal"/>, in their order, at
    /// <paramref name="place"/> where the request names one: as <see cref="CatalogListing.ListedAsync"/>, in a listing of its own.
    /// </summary>
    internal async Task<Result<IReadOnlyList<OperationDescriptor>>> ListedAsync(Principal principal, IEnumerable<OperationDescriptor> operations,
        CancellationToken ct, ListingPlace? place = null)
    {
        await using var listing = Listing();
        return await listing.ListedAsync(principal, operations, ct, place);
    }

    /// <summary>
    /// Whether a member's roles decide <paramref name="descriptor"/> at <paramref name="scope"/>: what <see cref="RoleRefuses"/>
    /// judges, and a listing at a place hides by.
    /// </summary>
    private static bool MembershipJudges(OperationDescriptor descriptor, Principal principal, WorkScope scope) =>
        // A joining write is the policy's to grant: the caller's role there is the one it joins as, or already holds. A caller
        // held to a parent reads at its level by that hold, not a membership.
        principal is IMemberPrincipal && (scope.Key is not null || scope.Parent is not null) && descriptor.Joins == Join.None
        && !(scope.Parent is not null && principal is IParentScopedPrincipal);

    /// <summary>
    /// Whether <paramref name="descriptor"/> runs at <paramref name="at"/>, a listing's place, and a member's roles there decide
    /// it: a partition's operation whose input names the partition, or that runs in the caller's own scope where that's the
    /// place; a parent's level's whose input names the parent. One that runs elsewhere, or that no membership decides, isn't.
    /// </summary>
    private static bool JudgedAt(OperationDescriptor descriptor, Principal principal, WorkScope at)
    {
        if (descriptor.Platform || descriptor.Unscoped)
        {
            return false;
        }
        var runsHere = descriptor.Level == ScopeLevel.Parent
            ? at.Parent is not null && !descriptor.CallerScoped
                && (typeof(IParentScopedOperation).IsAssignableFrom(descriptor.InputType) || ParentBound.Of(principal) == at.Parent)
            : at.Key is not null && (descriptor.CallerScoped
                ? (principal as IScopedPrincipal)?.ScopeKey == at.Key
                : typeof(IScopedOperation).IsAssignableFrom(descriptor.InputType));
        return runsHere && MembershipJudges(descriptor, principal, at);
    }

    /// <summary>
    /// Whether a client a member consented to at a parent could never run <paramref name="descriptor"/>, whatever its input: a
    /// join, a stream, every scope's or no one's, or one in a caller's own scope key, which it has none of.
    /// </summary>
    private static bool BeyondParent(OperationDescriptor descriptor, Principal principal) =>
        ParentBound.Of(principal) is not null
        && (descriptor.Joins != Join.None || descriptor.Streams || descriptor.Platform || descriptor.Unscoped
            || descriptor.CallerScoped && descriptor.Level != ScopeLevel.Parent);

    private static bool Lists(IAdmission admission) =>
        AdmissionLists.GetOrAdd(admission.GetType(), t => Answers(t, typeof(IAdmission), nameof(IAdmission.ListsAsync)));

    private static bool Answers(Type implementation, Type contract, string member)
    {
        var map = implementation.GetInterfaceMap(contract);
        var at = Array.FindIndex(map.InterfaceMethods, m => m.Name == member);
        return map.TargetMethods[at].DeclaringType != contract;
    }

    /// <summary>
    /// What a listing shows a caller: what the access policy lists, then what every admission that answers listing leaves, all
    /// of them asked in one read-only unit of work at the caller's own scope, however long the catalog. The admissions are
    /// resolved once, so whether the listing is by caller and what filters it are the same ones.
    /// </summary>
    internal sealed class CatalogListing(Dispatcher dispatcher, OwnedScope services) : IAsyncDisposable
    {
        private List<IAdmission>? _admissions;
        private Exception? _unresolved;

        private List<IAdmission> Admissions
        {
            get
            {
                if (_admissions is null && _unresolved is null)
                {
                    // An admission's factory and constructor are its code, so they run as a check's, whoever asks first.
                    using var check = AmbientOperation.Check();
                    try
                    {
                        _admissions = [.. services.ServiceProvider.GetServices<IAdmission>().Where(Lists)];
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        _unresolved = e;
                    }
                }
                return _admissions ?? [];
            }
        }

        /// <summary>
        /// Whether it's by caller: the policy or an admission answers listing, or an operation is listed to staff alone. Where it
        /// isn't, a projection lists every operation to a request that presented no one, as it always did. An admission that can't be resolved makes it by caller too, so
        /// its failure is the listing's answer, never every operation.
        /// </summary>
        public bool ByCaller => dispatcher.PolicyLists || dispatcher.StaffOnlyListed || Admissions.Count > 0 || _unresolved is not null;

        /// <summary>
        /// Which of <paramref name="operations"/> are listed to <paramref name="principal"/>, in their order. A policy or an
        /// admission that throws fails the listing, as it fails a call: answered internal, never as every operation.
        /// </summary>
        public async Task<Result<IReadOnlyList<OperationDescriptor>>> ListedAsync(Principal principal, IEnumerable<OperationDescriptor> operations,
            CancellationToken ct, ListingPlace? place = null)
        {
            using var alone = AmbientOperation.Suspend();
            ArgumentNullException.ThrowIfNull(principal);
            ArgumentNullException.ThrowIfNull(operations);
            List<OperationDescriptor> asked = [.. operations];
            if (asked.Count == 0)
            {
                return asked;
            }
            Result<WorkScope> at;
            try
            {
                // The app's own getters (its principal's keys) run here, so a throw is the listing's failure.
                at = ListingScope(principal, place);
            }
            catch (Exception e)
            {
                return dispatcher.Unexpected(e, asked[0]);
            }
            if (!at.IsSuccess)
            {
                return at.Error;
            }
            List<OperationDescriptor> listed = [];
            foreach (var operation in asked)
            {
                bool lists;
                try
                {
                    using (AmbientOperation.Check())
                    {
                        lists = await dispatcher.Access.ListsAsync(principal, operation, ct);
                    }
                }
                catch (Exception e) when (!(e is OperationCanceledException && ct.IsCancellationRequested))
                {
                    return dispatcher.Unexpected(e, operation);
                }
                if (lists && StaffCallers.Pass(operation, principal, dispatcher.Options) && (CredentialLimits.Of(principal) is not { } limit || limit.Contains(operation.Access))
                    && !BeyondParent(operation, principal))
                {
                    listed.Add(operation);
                }
            }
            return listed.Count == 0 ? listed : await AdmittedAsync(principal, listed, at.Value, ct);
        }

        /// <summary>
        /// What the member's roles at the listing's place and the admissions that answer listing leave of <paramref name="listed"/>,
        /// in one read-only unit of work there. An admission has no input to judge here, so it isn't asked
        /// <see cref="IAdmission.AdmitAsync"/> with one made up: it answers what it refuses whatever the input, for the whole list at
        /// once, so a long catalog is one read of its, never one per operation.
        /// </summary>
        private async Task<Result<IReadOnlyList<OperationDescriptor>>> AdmittedAsync(Principal principal, List<OperationDescriptor> listed, WorkScope scope,
            CancellationToken ct)
        {
            // What a failure is logged against, whatever the admissions leave.
            var first = listed[0];
            var admissions = Admissions;
            if (_unresolved is { } unresolved)
            {
                return dispatcher.Unexpected(unresolved, first);
            }
            // A member at a place is pinned to their membership there, which is what hides what their roles don't grant.
            var judged = principal is IMemberPrincipal && (scope.Key is not null || scope.Parent is not null);
            if (admissions.Count == 0 && !judged)
            {
                return listed;
            }
            IUnitOfWorkFactory? factory = null;
            try
            {
                factory = services.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>();
                await using var unit = await factory.BeginAsync(scope, principal, Unwitnessed.Instance, ct);
                if (judged)
                {
                    if (dispatcher.Held(unit) is { } held)
                    {
                        listed = [.. listed.Where(o => !JudgedAt(o, principal, scope) || held.Access.Contains(o.Access))];
                    }
                    // At its own parent's level, a caller held to it reads by that hold, a member there or not.
                    else if (!(scope.Parent is not null && principal is IParentScopedPrincipal))
                    {
                        return Error.Forbidden(LeveeErrors.NotAMember, "The caller isn't a member here.");
                    }
                    if (listed.Count == 0 || admissions.Count == 0)
                    {
                        return listed;
                    }
                }
                var context = new ListingContext(principal, scope);
                // Each is handed what the policy listed, never what another left, so none's answer hangs on their order.
                var shown = listed.ToHashSet();
                foreach (var admission in admissions)
                {
                    // Enumerated inside the check, since an iterator's code is the admission's.
                    using (AmbientOperation.Check())
                    {
                        // A copy: what it does with what it's handed never changes what's intersected.
                        shown.IntersectWith(await admission.ListsAsync([.. listed], context, ct));
                    }
                }
                return listed.Where(shown.Contains).ToList();
            }
            catch (Exception e) when (factory?.Classify(e) is { } error)
            {
                return error;
            }
            catch (Exception e) when (!(e is OperationCanceledException && ct.IsCancellationRequested))
            {
                return dispatcher.Unexpected(e, first);
            }
        }

        /// <summary>
        /// Where a listing is: the place the request names, which only a member names, and a caller bound to a place by its
        /// credential names only as its own; else the caller's own, its partition, else the parent it's held to or consented at,
        /// else none.
        /// Never every scope's, and never where the caller alone is refused (a guest elsewhere).
        /// </summary>
        private static Result<WorkScope> ListingScope(Principal principal, ListingPlace? place)
        {
            var none = new WorkScope(null, ReadOnly: true) { Unscoped = true };
            var key = principal is IScopedPrincipal { ScopeKey: { } k } && !string.IsNullOrWhiteSpace(k) ? k : null;
            var parent = principal is IParentScopedPrincipal { ParentKey: { } p } && !string.IsNullOrWhiteSpace(p) ? p
                : ParentBound.Of(principal) is { } consented && !string.IsNullOrWhiteSpace(consented) ? consented
                : null;
            var own = key is not null ? new WorkScope(key, ReadOnly: true) { Holder = HeldBy(principal) }
                : parent is not null ? new WorkScope(null, ReadOnly: true) { Parent = parent }
                : none;
            if (place is null)
            {
                return CallerRefused("A listing", principal, own) is null ? own : none;
            }
            if (principal is not IMemberPrincipal)
            {
                return Error.Forbidden(LeveeErrors.ScopeViolation, "A listing names its place for a member alone: any other caller's is its own scope's.");
            }
            var named = place.Scope is { } scope ? new WorkScope(scope, ReadOnly: true) { Holder = HeldBy(principal) } : new WorkScope(null, ReadOnly: true) { Parent = place.Parent };
            // Its credential's place is the only one it acts in, so it's the only one it's listed at; one bound to none names none.
            if (principal is IScopedPrincipal or IParentScopedPrincipal && (own.Unscoped || named.Key != own.Key || named.Parent != own.Parent))
            {
                return Error.Forbidden(LeveeErrors.ScopeViolation, "A listing names a place other than the one the caller's credential is bound to.");
            }
            return (CallerRefused("A listing", principal, named) ?? CredentialLimits.RefusesScope("A listing", principal, named)) is { } refused ? refused : named;
        }

        public async ValueTask DisposeAsync()
        {
            // As is what disposing them runs.
            using var check = AmbientOperation.Check();
            await services.DisposeAsync();
        }
    }
}

/// <summary>Where a listing a request names is: a partition's scope key, or a parent's level; never both.</summary>
internal sealed record ListingPlace
{
    private ListingPlace(string? scope, string? parent) => (Scope, Parent) = (scope, parent);

    public string? Scope { get; }

    public string? Parent { get; }

    public static ListingPlace InScope(string key) => new(Checked(key), null);

    public static ListingPlace AtParent(string parent) => new(null, Checked(parent));

    private static string Checked(string key) =>
        string.IsNullOrWhiteSpace(key) ? throw new ArgumentException("A listing's place names a key.", nameof(key)) : key;
}
