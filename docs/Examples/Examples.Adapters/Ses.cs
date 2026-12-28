using Amazon.Runtime;
using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;
using Levee;
using Levee.Http;

namespace Examples.Adapters;

// begin-snippet: provider-sdk-once
// SES holds a mail to no key: Levee's marker does. The send id rides as a tag, which SES's own events carry back.
[Provider("aws_ses", Dev = DevUses.Sandbox)]
internal sealed class SesApi(ProviderClient<SesApi> ses, IAmazonSimpleEmailServiceV2 sdk)
{
    [ProviderAction("mail.send", Acts.Once)]
    public Task<Result<Unit>> SendAsync(string from, string to, EmailContent content, [SendId] string sendId, CancellationToken ct) =>
        ses.SendAsync<Unit>(async t =>
        {
            await sdk.SendEmailAsync(new SendEmailRequest
            {
                FromEmailAddress = from,
                Destination = new Destination { ToAddresses = [to] },
                Content = content,
                EmailTags = [new MessageTag { Name = "send_id", Value = sendId }],
            }, t);
            return Unit.Value;
        }, sendId, _ => Task.FromResult<Result<Landing<Unit>>>(Landing<Unit>.Unknown), ct); // SES finds no mail by its tag.
}
// end-snippet

internal sealed class SesTransport(ProviderClient<SesApi> ses) : HttpClientFactory
{
    public override HttpClient CreateHttpClient(IClientConfig clientConfig) => ses.Transport();
}
