using Levee.Generated;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>A caller bound to one tenant's scope, as an API key is, granted operations by name.</summary>
public sealed record ScopedGranted(string Subject, string ScopeKey, params string[] Operations) : Principal(Subject), IScopedPrincipal;

/// <summary>A caller held to a parent, as an organization's connection is.</summary>
public sealed record HeldToParent(string Subject, string ParentKey) : Principal(Subject), IParentScopedPrincipal;

/// <summary>A caller whose scope the app computes, and whose computing throws: the app's bug.</summary>
public sealed record BrokenScope(string Subject) : Principal(Subject), IScopedPrincipal
{
    public string ScopeKey => throw new InvalidOperationException("The app's getter.");
}

/// <summary>Which listing admissions were asked, in order.</summary>
internal sealed class ListingLog
{
    public List<Type> Asked { get; } = [];

    /// <summary>How many operations each was handed, in order.</summary>
    public List<int> Handed { get; } = [];
}

/// <summary>A suspended caller is refused every call, and listed none of them.</summary>
[Refuses("admission.closed")]
internal sealed class SuspendedAdmission(ListingLog log) : IAdmission
{
    private static bool Suspended(Principal principal) => principal.Subject.StartsWith("suspended", StringComparison.Ordinal);

    public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult(Suspended(context.Principal) ? Error.Forbidden("admission.closed", "Suspended.") : null);

    public ValueTask<IEnumerable<OperationDescriptor>> ListsAsync(IReadOnlyList<OperationDescriptor> operations, ListingContext context, CancellationToken ct)
    {
        log.Asked.Add(GetType());
        log.Handed.Add(operations.Count);
        return ValueTask.FromResult(Suspended(context.Principal) ? [] : operations.AsEnumerable());
    }
}

/// <summary>Hides probe.echo from every listing, and admits every call: a listing only hides.</summary>
internal sealed class HidesEcho(ListingLog log) : IAdmission
{
    public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => Task.FromResult<Error?>(null);

    public ValueTask<IEnumerable<OperationDescriptor>> ListsAsync(IReadOnlyList<OperationDescriptor> operations, ListingContext context, CancellationToken ct)
    {
        log.Asked.Add(GetType());
        log.Handed.Add(operations.Count);
        return ValueTask.FromResult(operations.Where(o => o.Name != "probe.echo"));
    }
}

/// <summary>Answers its list back reversed, repeated and with an operation it wasn't handed, and clears what it was handed.</summary>
internal sealed class Unruly : IAdmission
{
    public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => Task.FromResult<Error?>(null);

    public ValueTask<IEnumerable<OperationDescriptor>> ListsAsync(IReadOnlyList<OperationDescriptor> operations, ListingContext context, CancellationToken ct)
    {
        IEnumerable<OperationDescriptor> answered = [.. operations.Reverse(), .. operations, LeveeComposition.Catalog.Find("platform.reset")!];
        if (operations is IList<OperationDescriptor> { IsReadOnly: false } handed)
        {
            handed.Clear();
        }
        return ValueTask.FromResult(answered);
    }
}

internal sealed class BrokenAdmissionListing : IAdmission
{
    public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => Task.FromResult<Error?>(null);

    public ValueTask<IEnumerable<OperationDescriptor>> ListsAsync(IReadOnlyList<OperationDescriptor> operations, ListingContext context, CancellationToken ct) =>
        throw new InvalidOperationException("The admission's bug.");
}

/// <summary>An admission that answers no listing: every operation listed, nothing opened.</summary>
internal sealed class AdmitsOnly : IAdmission
{
    public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => Task.FromResult<Error?>(null);
}

/// <summary>The dispatcher's listing through the app's admissions: once per listing, read-only, at the caller's own scope.</summary>
public sealed class AdmissionListingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Granted = ["probe.echo", "probe.sneak", "platform.reset"];

    [Fact]
    public async Task A_caller_its_admission_refuses_is_listed_nothing_and_one_it_admits_what_the_policy_lists()
    {
        var (dispatcher, _, _) = Build(s => s.AddScoped<IAdmission, SuspendedAdmission>());

        var suspended = await dispatcher.ListedAsync(new Granted("suspended-1", Granted), LeveeComposition.Catalog.All, Ct);
        var standing = await dispatcher.ListedAsync(new Granted("agent", Granted), LeveeComposition.Catalog.All, Ct);

        Assert.Empty(suspended.Value);
        Assert.Equal(Granted.Order(), standing.Value.Select(o => o.Name).Order());
    }

    [Fact]
    public async Task A_long_catalog_is_one_read_only_unit_and_one_question_per_admission()
    {
        var (dispatcher, store, log) = Build(s => s.AddScoped<IAdmission, SuspendedAdmission>().AddScoped<IAdmission, HidesEcho>(), new ListsAllGrantsNone());
        var catalog = Enumerable.Repeat(LeveeComposition.Catalog.All, 5).SelectMany(o => o).ToList();

        var listed = await dispatcher.ListedAsync(new Granted("agent"), catalog, Ct);

        Assert.True(catalog.Count > 500);
        Assert.Equal(catalog.Count - 5, listed.Value.Count);
        var unit = Assert.Single(store.Begun);
        Assert.True(unit is { ReadOnly: true, Unscoped: true, Key: null, Parent: null });
        Assert.Equal([typeof(SuspendedAdmission), typeof(HidesEcho)], log.Asked);
    }

    [Fact]
    public async Task Every_admission_is_handed_what_the_policy_listed_whatever_one_before_it_hides()
    {
        var (dispatcher, _, log) = Build(s => s.AddScoped<IAdmission, SuspendedAdmission>().AddScoped<IAdmission, HidesEcho>());

        var suspended = await dispatcher.ListedAsync(new Granted("suspended-1", Granted), LeveeComposition.Catalog.All, Ct);

        Assert.Empty(suspended.Value);
        Assert.Equal([typeof(SuspendedAdmission), typeof(HidesEcho)], log.Asked);
        Assert.Equal([Granted.Length, Granted.Length], log.Handed);
    }

    [Fact]
    public async Task An_app_whose_admissions_dont_answer_listing_opens_nothing_and_lists_as_before()
    {
        var (dispatcher, store, _) = Build(s => s.AddScoped<IAdmission, AdmitsOnly>().AddScoped<IAdmission, RefuseEverything>());

        var listed = await dispatcher.ListedAsync(new Granted("agent", Granted), LeveeComposition.Catalog.All, Ct);

        Assert.Equal(Granted.Order(), listed.Value.Select(o => o.Name).Order());
        Assert.Empty(store.Begun);
    }

    [Fact]
    public async Task A_listing_reads_in_the_callers_own_scope_and_never_every_scopes()
    {
        var (dispatcher, store, _) = Build(s => s.AddScoped<IAdmission, SuspendedAdmission>(), new ListsAllGrantsNone());
        Principal[] callers = [new ScopedGranted("key", "acme"), new ScopedGranted("blank", " "), new HeldToParent("line", "org-1"), new Granted("person")];

        foreach (var caller in callers)
        {
            Assert.True((await dispatcher.ListedAsync(caller, LeveeComposition.Catalog.All, Ct)).IsSuccess);
        }

        Assert.Equal(["scoped:acme", "unscoped:", "parent:org-1", "unscoped:"], store.Begun.Select(s => $"{s.Kind}:{s.Key ?? s.Parent}"));
        Assert.All(store.Begun, s => Assert.True(s.ReadOnly));
    }

    [Fact]
    public async Task An_admission_only_hides_whatever_it_answers_or_does_with_what_its_handed()
    {
        var (dispatcher, _, _) = Build(s => s.AddScoped<IAdmission, Unruly>());

        var listed = await dispatcher.ListedAsync(new Granted("agent", "probe.echo", "probe.sneak"), LeveeComposition.Catalog.All, Ct);

        Assert.Equal(LeveeComposition.Catalog.All.Where(o => o.Name is "probe.echo" or "probe.sneak"), listed.Value);
    }

    [Fact]
    public async Task An_admission_hiding_an_operation_it_admits_leaves_its_call_to_run()
    {
        var (dispatcher, _, _) = Build(s => s.AddScoped<IAdmission, HidesEcho>(), new ListsAllGrantsAll());

        var listed = await dispatcher.ListedAsync(new Granted("agent"), LeveeComposition.Catalog.All, Ct);
        var called = await dispatcher.SendAsync(new Echo("hi"), new Granted("agent"), Ct);

        Assert.DoesNotContain(listed.Value, o => o.Name == "probe.echo");
        Assert.Equal("hi", called.Value.Said);
    }

    [Fact]
    public async Task An_admission_or_a_scope_that_throws_fails_the_listing_as_internal_never_every_operation()
    {
        var (throws, _, _) = Build(s => s.AddScoped<IAdmission, BrokenAdmissionListing>());
        var (scoped, _, _) = Build(s => s.AddScoped<IAdmission, SuspendedAdmission>(), new ListsAllGrantsNone());
        var (unresolved, _, _) = Build(s => s.AddScoped<IAdmission>(_ => throw new InvalidOperationException("The app's registration.")));

        Result<IReadOnlyList<OperationDescriptor>>[] failed =
        [
            await throws.ListedAsync(new Granted("agent", Granted), LeveeComposition.Catalog.All, Ct),
            await scoped.ListedAsync(new BrokenScope("key"), LeveeComposition.Catalog.All, Ct),
            await unresolved.ListedAsync(new Granted("agent", Granted), LeveeComposition.Catalog.All, Ct),
        ];

        Assert.All(failed, f => Assert.Equal(LeveeErrors.Internal, f.Error?.Code));
    }

    [Fact]
    public async Task An_admission_that_cant_be_resolved_makes_its_listing_by_caller_and_fails_that_listing()
    {
        var resolved = 0;
        var (dispatcher, _, _) = Build(s => s.AddScoped<IAdmission>(_ =>
            Interlocked.Increment(ref resolved) == 1 ? throw new InvalidOperationException("Once.") : new AdmitsOnly()));

        await using var listing = dispatcher.Listing();
        var byCaller = listing.ByCaller;
        var listed = await listing.ListedAsync(new Granted("agent", Granted), LeveeComposition.Catalog.All, Ct);

        Assert.True(byCaller);
        Assert.Equal(LeveeErrors.Internal, listed.Error?.Code);
    }

    [Fact]
    public async Task What_an_admissions_construction_sends_is_held_to_a_read_and_its_cancellation_is_the_callers()
    {
        Result<Unit>? sent = null;
        var (dispatcher, store, _) = Build(s => s.AddScoped<IAdmission>(sp =>
        {
            sent = sp.GetRequiredService<Dispatcher>().SendAsync(new Reset(), new SystemPrincipal("cron"), CancellationToken.None).GetAwaiter().GetResult();
            return new AdmitsOnly();
        }), new GrantingAccess());
        var (cancelled, _, _) = Build(s => s.AddScoped<IAdmission>(_ => throw new OperationCanceledException()));

        await using (var listing = dispatcher.Listing())
        {
            Assert.False(listing.ByCaller);
        }

        Assert.Equal(LeveeErrors.Internal, sent?.Error?.Code);
        Assert.Equal(0, store.Commits);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled.ListedAsync(new Granted("agent", Granted), LeveeComposition.Catalog.All, Ct));
    }

    [Fact]
    public async Task A_listing_is_by_caller_where_only_an_admission_answers_it()
    {
        var (answers, _, _) = Build(s => s.AddScoped<IAdmission, HidesEcho>(), new GrantingAccess());
        var (neither, _, _) = Build(s => s.AddScoped<IAdmission, AdmitsOnly>(), new GrantingAccess());

        await using var listing = answers.Listing();
        await using var unlisted = neither.Listing();

        Assert.True(listing.ByCaller);
        Assert.False(unlisted.ByCaller);
    }

    private static (Dispatcher Dispatcher, Store Store, ListingLog Log) Build(Action<IServiceCollection> admissions, IAccessPolicy? policy = null)
    {
        var store = new Store();
        var log = new ListingLog();
        var provider = DispatcherTests.Services(store, new Outcomes(), more: s =>
        {
            s.AddSingleton(log).AddSingleton(policy ?? new ListingAccess());
            admissions(s);
        });
        return (provider.GetRequiredService<Dispatcher>(), store, log);
    }
}

/// <summary>Lists and grants every operation: what hides it is the admission's alone.</summary>
[Refuses("access.unknown")]
internal sealed class ListsAllGrantsAll : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult<Error?>(null);

    public ValueTask<bool> ListsAsync(Principal principal, OperationDescriptor operation, CancellationToken ct) => ValueTask.FromResult(true);
}
