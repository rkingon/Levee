using Examples.Contracts;
using Examples.Domain;
using Levee;

namespace Examples.Application;

public interface IDriveConnections : IRepository<DriveConnection>
{
    void Add(DriveConnection connection);

    Task<DriveConnection?> FindAsync(Guid id, CancellationToken ct);
}

// begin-snippet: consent-port
// What's needed of the member's Drive: the port takes the connection's grant as it is, which only the adapter sends with.
[Port]
public interface IDrive
{
    Task<Result<OAuthConsentRequest>> BeginConsentAsync(OAuthGrant grant, CancellationToken ct);

    Task<Result<Unit>> FinishConsentAsync(OAuthConsentCallback callback, CancellationToken ct);

    Task DisconnectAsync(OAuthGrant grant, CancellationToken ct);

    Task<Result<int>> CountFilesAsync(OAuthGrant grant, CancellationToken ct);
}
// end-snippet

// begin-snippet: consent-handler
// The start: the member's connection, made the first time and flushed so its grant is saved, and the consent begun for it.
internal sealed class ConnectDriveHandler(IDriveConnections connections, IFlush flush, IDrive drive) : IOperationHandler<ConnectDrive, OAuthConsentRequest>
{
    public async Task<Result<OAuthConsentRequest>> HandleAsync(ConnectDrive operation, OperationContext context, CancellationToken ct)
    {
        if (await connections.FindAsync(operation.Connection, ct) is not { } connection)
        {
            connections.Add(connection = DriveConnection.Start(operation.Connection, operation.Tenant, context.Principal.Subject));
            await flush.FlushAsync(ct);
        }
        return connection.Belongs(context.Principal.Subject)
            ? await drive.BeginConsentAsync(connection.Grant, ct)
            : Error.NotFound("drive.unknown_connection", "The member has no such Drive connected.");
    }
}

// The callback, as the browser's mapping checked it: Levee finishes the attempt this member began, or none.
internal sealed class ConsentDriveHandler(IDrive drive) : IOperationHandler<ConsentDrive, Unit>
{
    public Task<Result<Unit>> HandleAsync(ConsentDrive operation, OperationContext context, CancellationToken ct) =>
        drive.FinishConsentAsync(operation.Callback, ct);
}
// end-snippet

internal sealed class DisconnectDriveHandler(IDriveConnections connections, IDrive drive) : IOperationHandler<DisconnectDrive, Unit>
{
    public async Task<Result<Unit>> HandleAsync(DisconnectDrive operation, OperationContext context, CancellationToken ct)
    {
        if (await connections.FindAsync(operation.Connection, ct) is not { } connection || !connection.Belongs(context.Principal.Subject))
        {
            return Error.NotFound("drive.unknown_connection", "The member has no such Drive connected.");
        }
        await drive.DisconnectAsync(connection.Grant, ct);
        return Unit.Value;
    }
}

// begin-snippet: consent-send
// The connection loaded in the operation that sends: its grant goes down the port as it is.
internal sealed class CountDriveFilesHandler(IDriveConnections connections, IDrive drive) : IOperationHandler<CountDriveFiles, int>
{
    public async Task<Result<int>> HandleAsync(CountDriveFiles operation, OperationContext context, CancellationToken ct) =>
        await connections.FindAsync(operation.Connection, ct) is { } connection && connection.Belongs(context.Principal.Subject)
            ? await drive.CountFilesAsync(connection.Grant, ct)
            : Error.NotFound("drive.unknown_connection", "The member has no such Drive connected.");
}
// end-snippet
