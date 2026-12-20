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
    /// Which of <paramref name="operations"/> are listed to <paramref name="principal"/>, in their order: as
    /// <see cref="CatalogListing.ListedAsync"/>, in a listing of its own.
    /// </summary>
    internal async Task<Result<IReadOnlyList<OperationDescriptor>>> ListedAsync(Principal principal, IEnumerable<OperationDescriptor> operations,
        CancellationToken ct)
    {
        await using var listing = Listing();
        return await listing.ListedAsync(principal, operations, ct);
    }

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
            CancellationToken ct)
        {
            using var alone = AmbientOperation.Suspend();
            ArgumentNullException.ThrowIfNull(principal);
            ArgumentNullException.ThrowIfNull(operations);
            List<OperationDescriptor> listed = [];
            foreach (var operation in operations)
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
                if (lists && StaffCallers.Pass(operation, principal, dispatcher.Options) && (CredentialLimits.Of(principal) is not { } limit || limit.Contains(operation.Access)))
                {
                    listed.Add(operation);
                }
            }
            return listed.Count == 0 ? listed : await AdmittedAsync(principal, listed, ct);
        }

        /// <summary>
        /// What the admissions that answer listing leave of <paramref name="listed"/>. An admission has no input to judge here,
        /// so it isn't asked <see cref="IAdmission.AdmitAsync"/> with one made up: it answers what it refuses whatever the
        /// input, for the whole list at once, so a long catalog is one read of its, never one per operation.
        /// </summary>
        private async Task<Result<IReadOnlyList<OperationDescriptor>>> AdmittedAsync(Principal principal, List<OperationDescriptor> listed, CancellationToken ct)
        {
            // What a failure is logged against, whatever the admissions leave.
            var first = listed[0];
            var admissions = Admissions;
            if (_unresolved is { } unresolved)
            {
                return dispatcher.Unexpected(unresolved, first);
            }
            if (admissions.Count == 0)
            {
                return listed;
            }
            IUnitOfWorkFactory? factory = null;
            try
            {
                factory = services.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>();
                // The app's own getters (its principal's keys) run here, so a throw is the listing's failure.
                var scope = ListingScope(principal);
                var context = new ListingContext(principal, scope);
                await using var unit = await factory.BeginAsync(scope, principal, Unwitnessed.Instance, ct);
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
        /// Where a listing's admissions read: the only scope known without an input, the caller's own. Its partition, else the
        /// parent it's held to, else none; never every scope's, and never where the caller alone is refused (a guest elsewhere).
        /// </summary>
        private static WorkScope ListingScope(Principal principal)
        {
            var none = new WorkScope(null, ReadOnly: true) { Unscoped = true };
            var own = principal is IScopedPrincipal { ScopeKey: { } key } && !string.IsNullOrWhiteSpace(key) ? new WorkScope(key, ReadOnly: true) { Holder = HeldBy(principal) }
                : principal is IParentScopedPrincipal { ParentKey: { } parent } && !string.IsNullOrWhiteSpace(parent) ? new WorkScope(null, ReadOnly: true) { Parent = parent }
                : none;
            return CallerRefused("A listing", principal, own) is null ? own : none;
        }

        public async ValueTask DisposeAsync()
        {
            // As is what disposing them runs.
            using var check = AmbientOperation.Check();
            await services.DisposeAsync();
        }
    }
}
