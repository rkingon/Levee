// fires: LEVEE153
// role: Adapter
using Examples.Application;
using Examples.Domain;
using Levee;

namespace Examples.Wrong.Levee153;

[Adapter(TakesCredentials = true)]
internal sealed class AcmeCliExports(ICredentialHandover handover) : IAcmeExports
{
    public Task<Result<string>> ExportAsync(Sealed<AcmeAccount> account, string ledger, CancellationToken ct) =>
        // begin-snippet: levee153-wrong
        // Wrong: the key answered back, to the handler that called the port and whatever it answers.
        handover.OpenAsync<AcmeAccount, string>(this, account, [a => a.Key], (key, t) => Task.FromResult(Result<string>.Success(key.Of(a => a.Key))), ct);
        // end-snippet
}
