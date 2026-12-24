using Examples.Contracts;
using Examples.Domain;
using Levee;

namespace Examples.Application;

public interface IAgentDriveConnections : IRepository<AgentDriveConnection>
{
    void Add(AgentDriveConnection connection);

    Task<AgentDriveConnection?> FindAsync(Guid id, CancellationToken ct);

    Task<AgentDriveConnection> GetAsync(Guid id, CancellationToken ct);
}

// begin-snippet: agent-consent-port
// What's needed of an agent's Drive while an owner consents for it: the consent begun, finished pending the app's decision,
// its read of who consented, and the decision.
[Port]
public interface IAgentDrive
{
    Task<Result<OAuthConsentRequest>> BeginConsentAsync(OAuthGrant grant, CancellationToken ct);

    Task<Result<PendingConsent>> FinishConsentAsync(OAuthConsentCallback callback, CancellationToken ct);

    Task<Result<string>> AccountAsync(PendingConsent pending, CancellationToken ct);

    Task<Result<ConsentGeneration>> ConfirmAsync(PendingConsent pending, CancellationToken ct);

    Task<Result<ConsentGeneration>> ConfirmContinuingAsync(PendingConsent pending, ConsentGeneration replaced, CancellationToken ct);

    Task RejectAsync(PendingConsent pending, CancellationToken ct);
}
// end-snippet

// begin-snippet: agent-consent-handler
// The start: the agent's connection, made the first time (held to the agent, as the database holds the owner's call to it,
// which sees no other agent's) and flushed so its grant is saved, and the consent begun for it.
internal sealed class ConnectAgentDriveHandler(IAgentDriveConnections connections, IFlush flush, IAgentDrive drive)
    : IOperationHandler<ConnectAgentDrive, OAuthConsentRequest>
{
    public async Task<Result<OAuthConsentRequest>> HandleAsync(ConnectAgentDrive operation, OperationContext context, CancellationToken ct)
    {
        if (await connections.FindAsync(operation.Connection, ct) is not { } connection)
        {
            connections.Add(connection = AgentDriveConnection.Start(operation.Connection, operation.Tenant, context.Scope.Holder!));
            await flush.FlushAsync(ct);
        }
        return await drive.BeginConsentAsync(connection.Grant, ct);
    }
}

// The callback: nothing is sent under the new consent until the account it reached is checked and kept, and the consent
// confirmed in this write; otherwise it's rejected, and the agent's Drive goes on as it was.
internal sealed class ConsentAgentDriveHandler(IAgentDriveConnections connections, IAgentDrive drive) : IOperationHandler<ConsentAgentDrive, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ConsentAgentDrive operation, OperationContext context, CancellationToken ct)
    {
        var finished = await drive.FinishConsentAsync(operation.Callback, ct);
        if (!finished.IsSuccess)
        {
            return finished.Error;
        }
        var pending = finished.Value;
        var account = await drive.AccountAsync(pending, ct);
        var connection = await connections.GetAsync(pending.Connection, ct);
        if (!account.IsSuccess || !connection.Reaches(account.Value))
        {
            await drive.RejectAsync(pending, ct);
            return account.IsSuccess
                ? Error.Conflict("agents.drive_other_account", "That consent reached another Acme account than the agent's Drive had: connect it to the same one.")
                : account.Error;
        }
        // The account its last consent reached, read again: this one continues that one, so what's read of the Drive under it
        // goes on from where it was; one standing no longer (disconnected since) is confirmed afresh.
        var replaced = connection.Account == account.Value && connection.Consent is { } kept ? ConsentGeneration.Parse(kept) : (ConsentGeneration?)null;
        connection.Reached(account.Value, pending.Generation);
        var confirmed = replaced is { } continues ? await drive.ConfirmContinuingAsync(pending, continues, ct) : await drive.ConfirmAsync(pending, ct);
        if (confirmed.Error?.Code == LeveeErrors.ProviderConsentDiscontinued)
        {
            confirmed = await drive.ConfirmAsync(pending, ct);
        }
        return confirmed.IsSuccess ? Unit.Value : confirmed.Error;
    }
}
// end-snippet
