// fires: LEVEE260
// role: Adapter
using Levee;
using Levee.Http;

namespace Examples.Wrong.Levee260;

[Provider("acme_mail", Dev = DevUses.Drop)]
public sealed class AcmeMailApi(ProviderClient<AcmeMailApi> acme)
{
    [ProviderAction("messages.send", Acts.Idempotently)]
    public Task<Result<Unit>> SendAsync(string to, CancellationToken ct) => acme.SendAsync<Unit>(ProviderRequest.Put($"messages/{Uri.EscapeDataString(to)}", to), ct);
}

[Settings("AcmeMail", KeyOf = typeof(AcmeMailApi))]
public sealed partial record AcmeMailKey([property: Secret] string Key);

// begin-snippet: levee260-wrong
// An authentication handler that takes the provider's key: it would run, and hold the key, for a send Development captures.
public sealed class AcmeMailAuth(AcmeMailKey key) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Authorization = new("Bearer", key.Key);
        return base.SendAsync(request, cancellationToken);
    }
}
// end-snippet
