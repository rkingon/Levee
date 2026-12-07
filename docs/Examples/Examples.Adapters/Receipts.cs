using Examples.Application;
using Levee;

namespace Examples.Adapters;

/// <summary>The printer maker's SDK, stood in for: every print succeeds, and its log finds each one.</summary>
[Adapter]
internal sealed class KioskPrinter : IReceiptPrinter
{
    public Task<Result<Unit>> PrintAsync(string tenant, Guid order, string reference, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);

    public Task<Result<bool?>> PrintedAsync(string reference, CancellationToken ct) => Task.FromResult<Result<bool?>>(true);
}
