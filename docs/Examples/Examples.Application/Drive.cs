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
    Task<Result<Unit>> ConsentAsync(OAuthGrant grant, string code, string verifier, CancellationToken ct);

    Task DisconnectAsync(OAuthGrant grant, CancellationToken ct);

    Task<Result<int>> CountFilesAsync(OAuthGrant grant, CancellationToken ct);
}
// end-snippet

internal sealed class ConnectDriveHandler(IDriveConnections connections) : IOperationHandler<ConnectDrive, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ConnectDrive operation, OperationContext context, CancellationToken ct)
    {
        if (await connections.FindAsync(operation.Connection, ct) is { } started)
        {
            if (!started.Belongs(context.Principal.Subject))
            {
                return Error.NotFound("drive.unknown_connection", "The member has no such Drive connected.");
            }
            started.Restart(operation.Attempt);
        }
        else
        {
            connections.Add(DriveConnection.Start(operation.Connection, operation.Tenant, context.Principal.Subject, operation.Attempt));
        }
        return Unit.Value;
    }
}

// begin-snippet: consent-handler
// The callback, as the member who started it and for the attempt their browser began: only then is the code exchanged.
internal sealed class ConsentDriveHandler(IDriveConnections connections, IDrive drive) : IOperationHandler<ConsentDrive, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ConsentDrive operation, OperationContext context, CancellationToken ct) =>
        await connections.FindAsync(operation.Connection, ct) is { } connection && connection.Finish(operation.Attempt, context.Principal.Subject)
            ? await drive.ConsentAsync(connection.Grant, operation.Code, operation.Verifier, ct)
            : Error.NotFound("drive.unknown_attempt", "No connection of this member's is waiting for that consent.");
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
