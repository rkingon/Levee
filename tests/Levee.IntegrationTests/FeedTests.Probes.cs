using Levee.EntityFrameworkCore;

namespace Levee.IntegrationTests;

public sealed record KeptDispatchPage(IReadOnlyList<Guid> Rows, bool Pending, int Run);

/// <summary>A tenant's dispatches from the feed's start, kept.</summary>
[Operation("probe.kept_dispatches", "member")]
[Cached(Seconds = 60)]
public sealed record KeptDispatches(string Tenant) : IOperation<KeptDispatchPage>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Port]
internal interface IDispatchFeed
{
    Task<FeedPage<Guid>> FromStartAsync(CancellationToken ct);
}

[Adapter]
internal sealed class EfDispatchFeed(DispatchesDb db) : IDispatchFeed
{
    public async Task<FeedPage<Guid>> FromStartAsync(CancellationToken ct)
    {
        var page = await db.Set<Dispatch>().AfterAsync(FeedCursor.Start, 10, ct);
        return new FeedPage<Guid>([.. page.Rows.Select(d => d.Id)], page.Next, page.Pending);
    }
}

internal sealed class KeptDispatchesHandler(IDispatchFeed feed) : IOperationHandler<KeptDispatches, KeptDispatchPage>
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Runs = new(StringComparer.Ordinal);

    public async Task<Result<KeptDispatchPage>> HandleAsync(KeptDispatches operation, OperationContext context, CancellationToken ct)
    {
        var page = await feed.FromStartAsync(ct);
        return new KeptDispatchPage(page.Rows, page.Pending, Runs.AddOrUpdate(operation.Tenant, 1, (_, run) => run + 1));
    }
}

/// <summary>A kept read whose admission alone reads the feed.</summary>
[Operation("probe.kept_dispatches_admitted", "member")]
[Cached(Seconds = 60)]
public sealed record KeptDispatchesAdmitted(string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class KeptDispatchesAdmittedHandler : IOperationHandler<KeptDispatchesAdmitted, int>
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Runs = new(StringComparer.Ordinal);

    public Task<Result<int>> HandleAsync(KeptDispatchesAdmitted operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<int>>(Runs.AddOrUpdate(operation.Tenant, 1, (_, run) => run + 1));
}

/// <summary>Pages the feed as it admits <see cref="KeptDispatchesAdmitted"/>.</summary>
internal sealed class PagesDispatchesAsItAdmits(IDispatchFeed feed) : IAdmission
{
    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
    {
        if (operation is KeptDispatchesAdmitted)
        {
            await feed.FromStartAsync(ct);
        }
        return null;
    }
}
