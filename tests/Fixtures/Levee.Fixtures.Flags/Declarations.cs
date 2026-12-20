using System.Runtime.CompilerServices;

namespace Levee.Fixtures.Flags;

[Flag("reports.beta")]
public sealed record BetaReports;

[Flag("search.beta")]
public sealed record BetaSearch;

[Operation("flags.report", "member")]
[Gated(typeof(BetaReports))]
public sealed record Report(string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>A second operation behind the same flag: a listing asks the flag once for both.</summary>
[Operation("flags.export", "member")]
[Gated(typeof(BetaReports))]
public sealed record Export(string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("flags.search", "member")]
[Gated(typeof(BetaSearch))]
public sealed record Search(string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Whether the beta is on, as the handler reads it.</summary>
[Operation("flags.read", "member")]
public sealed record ReadBeta(string Tenant) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>A stream behind the flag: each recheck asks it again.</summary>
[Operation("flags.feed", "member")]
[Gated(typeof(BetaReports))]
public sealed record Feed(string Tenant) : ISubscription<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("flags.everywhere", "member", Unscoped = true)]
[Gated(typeof(BetaReports))]
public sealed record Everywhere : IOperation<int>;

public sealed class ReportHandler : IOperationHandler<Report, int>, IOperationHandler<Export, int>, IOperationHandler<Search, int>
{
    public Task<Result<int>> HandleAsync(Report operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<int>>(1);

    public Task<Result<int>> HandleAsync(Export operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<int>>(2);

    public Task<Result<int>> HandleAsync(Search operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<int>>(3);
}

public sealed class ReadBetaHandler(IFlags flags) : IOperationHandler<ReadBeta, bool>
{
    public async Task<Result<bool>> HandleAsync(ReadBeta operation, OperationContext context, CancellationToken ct) => await flags.IsOnAsync<BetaReports>(ct);
}

public sealed class FeedHandler : ISubscriptionHandler<Feed, int>
{
    public async IAsyncEnumerable<int> SubscribeAsync(Feed subscription, SubscriptionContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Yield();
        yield return 1;
    }
}
