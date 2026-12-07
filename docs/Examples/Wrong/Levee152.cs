// fires: LEVEE152
// role: Adapter
using Examples.Application;
using Examples.Domain;
using Levee;

namespace Examples.Wrong.Levee152;

// begin-snippet: levee152-wrong
// Wrong: an adapter nothing marks as trusted with the key takes the handover, so what it's handed is opened for whatever it is.
[Adapter]
internal sealed class AcmeCliExports(ICredentialHandover handover) : IAcmeExports
// end-snippet
{
    public Task<Result<string>> ExportAsync(Sealed<AcmeAccount> account, string ledger, CancellationToken ct) =>
        handover.OpenAsync<AcmeAccount, string>(this, account, [a => a.Key], (key, t) => Task.FromResult(Result<string>.Success(ledger)), ct);
}
