using Examples.Contracts;
using Examples.Domain;
using Levee;

namespace Examples.Application;

public interface ITenantConnections : IRepository<TenantConnection>
{
    void Add(TenantConnection connection);

    Task<TenantConnection?> FindAsync(Guid id, CancellationToken ct);
}

// begin-snippet: connection-port
// What's needed from the tenant's own account: the port takes its sealed credential, which only the adapter opens.
[Port]
public interface IAccountRates
{
    Task<Result<decimal>> RateAsync(Zip3 area, Sealed<AcmeAccount> account, CancellationToken ct);

    Task<Result<decimal>> BalanceAsync(string ledgerAccount, Sealed<AcmeLedgerClient> client, CancellationToken ct);
}
// end-snippet

// begin-snippet: connection-intake
// Connected, or its key rotated, and checked once that commits: the key just taken in is never sent by the operation that sealed it.
internal sealed class ConnectAcmeHandler(ITenantConnections connections, IJobs jobs) : IOperationHandler<ConnectAcme, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ConnectAcme operation, OperationContext context, CancellationToken ct)
    {
        var account = new AcmeAccount(operation.Account, operation.Key);
        if (await connections.FindAsync(operation.Connection, ct) is { } connected)
        {
            connected.Rotate(account);
        }
        else
        {
            connections.Add(TenantConnection.Connect(operation.Connection, operation.Tenant, account));
        }
        var queued = await jobs.EnqueueAsync(new CheckAcmeConnection(operation.Connection, operation.Tenant), null, ct);
        return queued.IsSuccess ? Unit.Value : queued.Error;
    }
}
// end-snippet

internal sealed class CheckAcmeConnectionHandler(ITenantConnections connections, IAccountRates rates) : IOperationHandler<CheckAcmeConnection, Unit>
{
    public async Task<Result<Unit>> HandleAsync(CheckAcmeConnection operation, OperationContext context, CancellationToken ct) =>
        await connections.FindAsync(operation.Connection, ct) is { Enabled: true } connection
            ? (await rates.RateAsync(new Zip3("100"), connection.Account, ct)).Map(_ => Unit.Value)
            : Error.NotFound("acme.unknown_connection", "The tenant has no such Acme account connected.");
}

// begin-snippet: connection-read
// The connection loaded in the operation that sends: its credential goes down the port as it is, opened by the adapter.
internal sealed class FindAccountRateHandler(ITenantConnections connections, IAccountRates rates) : IOperationHandler<FindAccountRate, decimal>
{
    public async Task<Result<decimal>> HandleAsync(FindAccountRate operation, OperationContext context, CancellationToken ct) =>
        await connections.FindAsync(operation.Connection, ct) is { Enabled: true } connection
            ? await rates.RateAsync(new Zip3(operation.Zip3), connection.Account, ct)
            : Error.NotFound("acme.unknown_connection", "The tenant has no such Acme account connected.");
}
// end-snippet

// The old secret keeps verifying from its slot until the app ends the overlap, once Acme stops signing with it.
internal sealed class RotateAcmeWebhookKeyHandler(ITenantConnections connections) : IOperationHandler<RotateAcmeWebhookKey, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RotateAcmeWebhookKey operation, OperationContext context, CancellationToken ct)
    {
        if (await connections.FindAsync(operation.Connection, ct) is not { } connection)
        {
            return Error.NotFound("acme.unknown_connection", "The tenant has no such Acme account connected.");
        }
        connection.RotateWebhookKey(new AcmeWebhookKey(operation.Secret));
        return Unit.Value;
    }
}

internal sealed class FindTenantBalanceHandler(ITenantConnections connections, IAccountRates rates) : IOperationHandler<FindTenantBalance, decimal>
{
    public async Task<Result<decimal>> HandleAsync(FindTenantBalance operation, OperationContext context, CancellationToken ct) =>
        await connections.FindAsync(operation.Connection, ct) is { Enabled: true, LedgerClient: { } client }
            ? await rates.BalanceAsync(operation.Account, client, ct)
            : Error.NotFound("acme.unknown_connection", "The tenant has no Acme ledger client connected.");
}

internal sealed class KeepAcmeEventHandler(INotes notes) : IOperationHandler<KeepAcmeEvent, Unit>
{
    public async Task<Result<Unit>> HandleAsync(KeepAcmeEvent operation, OperationContext context, CancellationToken ct)
    {
        var text = operation.Message.Length > Note.MaxLength ? operation.Message[..Note.MaxLength] : operation.Message;
        await notes.AddAsync(Note.Create(operation.Note, context.Scope.Key!, text, context.Now), ct);
        return Unit.Value;
    }
}

internal sealed class KeepAcmePaymentHandler(INotes notes) : IOperationHandler<KeepAcmePayment, Unit>
{
    public async Task<Result<Unit>> HandleAsync(KeepAcmePayment operation, OperationContext context, CancellationToken ct)
    {
        await notes.AddAsync(Note.Create(operation.Payment, context.Scope.Key!, $"Acme paid {operation.Amount}", context.Now), ct);
        return Unit.Value;
    }
}

/// <summary>Acme's feeds for a tenant's account, read page by page with its sealed credential, which only the adapter opens.</summary>
[Port]
public interface IAcmeFeeds
{
    Task<Result<AcmeFeedPage>> PageAsync(string feed, string? cursor, Sealed<AcmeAccount> account, CancellationToken ct);

    Task<Result<AcmeStatuses>> StatusesAsync(string acmeId, string? since, Sealed<AcmeAccount> account, CancellationToken ct);
}

internal sealed class ReadAcmeStatusesHandler(ITenantConnections connections, IAcmeFeeds feeds) : IOperationHandler<ReadAcmeStatuses, AcmeStatuses>
{
    public async Task<Result<AcmeStatuses>> HandleAsync(ReadAcmeStatuses operation, OperationContext context, CancellationToken ct) =>
        await connections.FindAsync(context.PrincipalAs<ConnectionInScope>().Connection, ct) is { } connection
            ? await feeds.StatusesAsync(operation.AcmeId, operation.Since, connection.Account, ct)
            : Error.NotFound("acme.unknown_connection", "The tenant has no such Acme account connected.");
}

internal sealed class ReadAcmeFeedHandler(ITenantConnections connections, IAcmeFeeds feeds) : IOperationHandler<ReadAcmeFeed, AcmeFeedPage>
{
    public async Task<Result<AcmeFeedPage>> HandleAsync(ReadAcmeFeed operation, OperationContext context, CancellationToken ct) =>
        await connections.FindAsync(context.PrincipalAs<ConnectionInScope>().Connection, ct) is { } connection
            ? await feeds.PageAsync(operation.Feed, operation.Cursor, connection.Account, ct)
            : Error.NotFound("acme.unknown_connection", "The tenant has no such Acme account connected.");
}

public interface ISentMessages : IRepository<SentMessage>
{
    Task<SentMessage?> FindAsync(Guid connection, string acmeId, CancellationToken ct);
}

// begin-snippet: inbound-status-handler
// A message its caller's connection sent, found by the caller, never an input: the tenant's scope holds the write to the
// tenant, not to the account the status came for.
internal sealed class TrackAcmeMessageHandler(ISentMessages messages) : IOperationHandler<TrackAcmeMessage, Unit>
{
    public async Task<Result<Unit>> HandleAsync(TrackAcmeMessage operation, OperationContext context, CancellationToken ct)
    {
        if (await messages.FindAsync(context.PrincipalAs<ConnectionInScope>().Connection, operation.AcmeId, ct) is not { } message)
        {
            return Error.NotFound("acme.unknown_message", "The tenant sent no such message.");
        }
        message.Track(operation.Sequence, operation.Status);
        return Unit.Value;
    }
}
// end-snippet
