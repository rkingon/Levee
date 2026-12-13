// fires: LEVEE023
// role: Adapter
using System.Net.Http;
using Amazon.Runtime;
using Levee;
using Levee.Http;

namespace Examples.Wrong.Levee023Sdk;

[Provider("aws_s3", Dev = DevUses.Local)]
internal sealed class S3Api(ProviderClient<S3Api> s3)
{
    [ProviderAction("buckets.list", Acts.Reads)]
    public Task<Result<string>> ListAsync(CancellationToken ct) => s3.SendAsync<string>(t => Task.FromResult(Result<string>.Success("")), ct);
}

// begin-snippet: levee023-sdk-wrong
// Wrong: the transport kept, an HttpClient of the adapter's own that anything can send through.
internal sealed class S3Transport(ProviderClient<S3Api> s3) : HttpClientFactory
{
    private readonly HttpClient _kept = s3.Transport();

    public override HttpClient CreateHttpClient(IClientConfig clientConfig) => _kept;
}
// end-snippet
