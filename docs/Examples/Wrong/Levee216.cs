// fires: LEVEE216
// role: Application
using Examples.Domain;
using Levee;

namespace Examples.Wrong.Levee216;

[Operation("acme.balances", "admin", Summary = "Every agent's Acme balance.", Internal = true, Holders = Holders.Any, Errors = ["acme.unknown_connection"])]
public sealed record EveryBalance(string Tenant, Guid Connection, string Account) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Port]
public interface IAgentConnections
{
    Task<TenantConnection?> FindAsync(Guid id, CancellationToken ct);
}

[Port]
public interface ILedger
{
    Task<Result<decimal>> BalanceAsync(string account, Sealed<AcmeLedgerClient> client, CancellationToken ct);
}

// begin-snippet: levee216-wrong
// It reaches every holder's rows, and sends with one holder's credential: Levee refuses the send as it runs.
internal sealed class EveryBalanceHandler(IAgentConnections connections, ILedger ledger) : IOperationHandler<EveryBalance, decimal>
{
    public async Task<Result<decimal>> HandleAsync(EveryBalance operation, OperationContext context, CancellationToken ct) =>
        await connections.FindAsync(operation.Connection, ct) is { LedgerClient: { } client }
            ? await ledger.BalanceAsync(operation.Account, client, ct)
            : Error.NotFound("acme.unknown_connection", "The tenant has no Acme ledger client connected.");
}
// end-snippet
