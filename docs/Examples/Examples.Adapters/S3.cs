using System.Net;
using Amazon.Runtime;
using Amazon.Runtime.Credentials;
using Amazon.S3;
using Amazon.S3.Model;
using Levee;
using Levee.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Examples.Adapters;

// begin-snippet: provider-sdk
// S3 through AWS's own SDK, on the provider's pipeline: each SDK call made in an action, its one request sent as it.
[Provider("aws_s3")]
internal sealed class S3Api(ProviderClient<S3Api> s3, IAmazonS3 sdk)
{
    // The bucket keeps no versions: the same key and bytes land the same object however often they're sent. S3 bills each
    // request, so each is recorded, and sent again only before the wire.
    [ProviderAction("objects.put", Acts.Idempotently, Billed = true)]
    public Task<Result<PutObjectResponse>> PutAsync(PutObjectRequest put, CancellationToken ct) =>
        s3.SendAsync<PutObjectResponse>(async t => await sdk.PutObjectAsync(put, t), ct);

    [ProviderAction("objects.head", Acts.Reads, Billed = true)]
    public Task<Result<GetObjectMetadataResponse?>> HeadAsync(string bucket, string key, CancellationToken ct) =>
        s3.SendAsync<GetObjectMetadataResponse?>(async t =>
        {
            try
            {
                return await sdk.GetObjectMetadataAsync(bucket, key, t);
            }
            // The SDK reads the answer Levee hands it back: its 404 is no object.
            catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound)
            {
                return Result<GetObjectMetadataResponse?>.Success(null);
            }
        }, ct);
}
// end-snippet

// begin-snippet: provider-sdk-setup
// AWS's SDK asks a factory for its HttpClient: it's handed the provider's transport, and nothing else.
internal sealed class S3Transport(ProviderClient<S3Api> s3) : HttpClientFactory
{
    public override HttpClient CreateHttpClient(IClientConfig clientConfig) => s3.Transport();
}

// On the provider's origin (path-style, so the bucket isn't a host of its own), its own retries off: Levee's are the call's.
internal sealed class S3Sdk(S3Transport transport, S3Address address, AWSCredentials credentials) : AmazonS3Client(credentials, new AmazonS3Config
{
    ServiceURL = address.Url.AbsoluteUri,
    AuthenticationRegion = address.Region,
    ForcePathStyle = true,
    MaxErrorRetry = 0,
    HttpClientFactory = transport,
});

internal sealed record S3Address(Uri Url, string Region);

internal static class S3Setup
{
    [AdapterSetup]
    internal static void AddS3(IServiceCollection services, IConfiguration configuration)
    {
        var address = new S3Address(new Uri(configuration["AwsS3:Url"] ?? "https://s3.us-east-1.amazonaws.com/"), configuration["AwsS3:Region"] ?? "us-east-1");
        services.AddLeveeProvider<S3Api>(http => http.BaseAddress = address.Url);
        services.AddSingleton(address);
        services.AddSingleton<S3Transport>();
        services.AddSingleton<IAmazonS3, S3Sdk>();
        // AWS's own chain (the environment's, a profile's, the instance's role), signed by the SDK: no handler of the provider's.
        services.TryAddSingleton(_ => DefaultAWSCredentialsIdentityResolver.GetCredentials());
    }
}
// end-snippet
