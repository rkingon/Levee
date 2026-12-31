using Levee;

namespace Examples.Application;

public sealed record RaisedInvoice(Guid Id, bool Paid);

/// <summary>Whoever bills the app's customers, in the app's own words.</summary>
[Port]
public interface IInvoicing
{
    Task<Result<RaisedInvoice>> RaiseAsync(Guid id, string customer, long cents, [SendId] string sendId, CancellationToken ct);

    /// <summary>What's said on a customer's support thread, as it's said.</summary>
    Task<Result<IAsyncEnumerable<string>>> SupportAsync(string customer, CancellationToken ct);
}
