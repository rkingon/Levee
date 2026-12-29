// fires: LEVEE290
// role: Adapter
using Levee;
using Levee.Http;

namespace Examples.Wrong.Levee290;

[Provider("acme_crm", Dev = DevUses.Sandbox)]
internal sealed class AcmeCrmApi(ProviderClient<AcmeCrmApi> acme)
{
    // begin-snippet: levee290-wrong
    // Wrong: an upsert kept, so a second one answers the first's contact without sending its change.
    [ProviderAction("contacts.upsert", Acts.Idempotently, Keeps = true)]
    public Task<Result<AcmeContact>> UpsertAsync(AcmeContact contact, CancellationToken ct) =>
        acme.SendAsync(ProviderRequest.Put($"contacts/{Uri.EscapeDataString(contact.Id)}", contact),
            static reply => reply.Read<AcmeContact>().KeepFor(TimeSpan.FromDays(1)), ct);
    // end-snippet
}

internal sealed record AcmeContact(string Id, string Name);
