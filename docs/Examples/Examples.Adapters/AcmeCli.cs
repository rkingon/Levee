using System.Diagnostics;
using Examples.Application;
using Examples.Domain;
using Levee;

namespace Examples.Adapters;

// begin-snippet: handover-adapter
// Marked for what it's handed: the tenant's account, read as the step's caller and opened into this adapter's own call, which
// puts it in the CLI's environment and answers what it deployed, never the key.
[Adapter(TakesCredentials = true)]
internal sealed class AcmeCliDeploys(ICredentialHandover handover) : IAcmeDeploys
{
    public Task<Result<Deployed>> DeployAsync(Guid connection, string commit, CancellationToken ct) =>
        handover.OpenAsync(this, connection, (TenantConnection c) => c.Account, [a => a.Account, a => a.Key],
            (account, t) => RunAsync(account, commit, t), ct);

    private static async Task<Result<Deployed>> RunAsync(HandedCredential<AcmeAccount> account, string commit, CancellationToken ct)
    {
        using var cli = new Process { StartInfo = new ProcessStartInfo("acme", ["deploy", commit]) { RedirectStandardOutput = true } };
        cli.StartInfo.Environment["ACME_ACCOUNT"] = account.Of(a => a.Account);
        cli.StartInfo.Environment["ACME_KEY"] = account.Of(a => a.Key);
        cli.Start();
        try
        {
            var release = await cli.StandardOutput.ReadToEndAsync(ct);
            await cli.WaitForExitAsync(ct);
            return cli.ExitCode == 0 ? new Deployed(release.Trim()) : Error.Unavailable("deploys.failed", $"acme deploy exited {cli.ExitCode}.");
        }
        catch (OperationCanceledException)
        {
            cli.Kill(entireProcessTree: true);
            await cli.WaitForExitAsync(CancellationToken.None);
            throw;
        }
    }
}
// end-snippet

// begin-snippet: handover-handler-adapter
// In the External operation that loaded the connection, its transaction open while the CLI runs: work for seconds, not minutes.
[Adapter(TakesCredentials = true)]
internal sealed class AcmeCliExports(ICredentialHandover handover) : IAcmeExports
{
    public Task<Result<string>> ExportAsync(Sealed<AcmeAccount> account, string ledger, CancellationToken ct) =>
        handover.OpenAsync<AcmeAccount, string>(this, account, [a => a.Key], async (key, t) =>
        {
            using var cli = new Process { StartInfo = new ProcessStartInfo("acme", ["export", ledger]) { RedirectStandardOutput = true } };
            cli.StartInfo.Environment["ACME_KEY"] = key.Of(a => a.Key);
            cli.Start();
            var exported = await cli.StandardOutput.ReadToEndAsync(t);
            await cli.WaitForExitAsync(t);
            return cli.ExitCode == 0 ? exported.Trim() : Error.Unavailable("exports.failed", $"acme export exited {cli.ExitCode}.");
        }, ct);
}
// end-snippet
