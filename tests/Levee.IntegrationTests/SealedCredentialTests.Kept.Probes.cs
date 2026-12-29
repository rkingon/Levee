using Levee.Http;
using Microsoft.EntityFrameworkCore;

namespace Levee.IntegrationTests;

/// <summary>A ledger whose statement is kept at the action, each tenant's connection its own OAuth client.</summary>
[Provider("kept_ledger")]
internal sealed class KeptLedgerApi(ProviderClient<KeptLedgerApi> ledger)
{
    [ProviderAction("statement", Acts.Reads, Billed = true, Keeps = true)]
    public Task<Result<LedgerBalance>> StatementAsync(ProviderCredential client, CancellationToken ct) =>
        ledger.SendAsync(ProviderRequest.Get("statement").WithCredential(client), static reply => reply.Read<LedgerBalance>().KeepFor(TimeSpan.FromDays(1)), ct);

    [ProviderAction("statement.shared", Acts.Reads, Keeps = true, KeepsAcrossScopes = true)]
    public Task<Result<LedgerBalance>> SharedStatementAsync(ProviderCredential client, CancellationToken ct) =>
        ledger.SendAsync(ProviderRequest.Get("statement").WithCredential(client), static reply => reply.Read<LedgerBalance>().KeepFor(TimeSpan.FromDays(1)), ct);
}

internal sealed record KeptLedgerSettings(Uri TokenUrl);

[Operation("probe.kept_ledger_statement", "member")]
public sealed record ReadKeptLedgerStatement(string Tenant, Guid Connection, bool Shared = false) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ReadKeptLedgerStatementHandler(IConnections db, KeptLedgerApi ledger) : IOperationHandler<ReadKeptLedgerStatement, decimal>
{
    public async Task<Result<decimal>> HandleAsync(ReadKeptLedgerStatement operation, OperationContext context, CancellationToken ct)
    {
        var connection = await db.Ledgers.SingleAsync(c => c.Id == operation.Connection, ct);
        var client = ProviderCredential.ClientCredentials(connection.Client);
        return (await (operation.Shared ? ledger.SharedStatementAsync(client, ct) : ledger.StatementAsync(client, ct))).Map(b => b.Balance);
    }
}
