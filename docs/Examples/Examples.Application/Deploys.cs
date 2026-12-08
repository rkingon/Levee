using Examples.Domain;
using Levee;

namespace Examples.Application;

// begin-snippet: handover-port
// A deploy runs for minutes on Acme's CLI as the tenant's own account: the port takes the connection's id, never its key.
[Port(RunsLong = true)]
public interface IAcmeDeploys
{
    Task<Result<Deployed>> DeployAsync(Guid connection, string commit, CancellationToken ct);
}

public sealed record Deployed(string Release);
// end-snippet

// begin-snippet: handover-process
internal sealed record DeployDue(Guid Connection, string Commit);

internal sealed class DeployRelease : IProcess<DeployDue>
{
    public async Task RunAsync(DeployDue due, ProcessContext context, CancellationToken ct)
    {
        // The step hands its port the connection's id; the adapter is handed its key, and answers what it deployed.
        var deployed = await context.LongStepAsync<IAcmeDeploys, Deployed>("deploy",
            (deploys, t) => deploys.DeployAsync(due.Connection, due.Commit, t), ct);
        if (!deployed.IsSuccess)
        {
            throw new InvalidOperationException($"{deployed.Error.Code}: {deployed.Error.Message}");
        }
    }
}
// end-snippet

// begin-snippet: handover-handler-port
// An export Acme's CLI makes in seconds, within an External operation: the port takes the credential the operation loaded.
[Port]
public interface IAcmeExports
{
    Task<Result<string>> ExportAsync(Sealed<AcmeAccount> account, string ledger, CancellationToken ct);
}
// end-snippet
