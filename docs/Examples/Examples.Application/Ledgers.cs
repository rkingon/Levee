using Levee;

namespace Examples.Application;

/// <summary>An account's balance at the ledger the platform keeps its books with.</summary>
[Port]
public interface ILedgers
{
    Task<Result<decimal>> BalanceAsync(string account, CancellationToken ct);
}
