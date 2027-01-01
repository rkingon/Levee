using System.Net;
using Amazon.Runtime;
using Amazon.S3.Model;
using Examples.Adapters;
using Levee;
using Levee.Generated;
using Levee.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests;

/// <summary>S3 through AWS's own SDK, as the app composes it: the SDK's requests on the provider's pipeline, faked at its wire.</summary>
public sealed class S3Tests : IAsyncDisposable
{
    private readonly ServiceProvider _services;
    private readonly VendorWire _s3;
    private readonly BilledSendRecorder _billed;

    public S3Tests()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Providers:ShippingRates"] = "embedded",
            ["Providers:Payments"] = "acme",
            ["Providers:Mail"] = "acme",
            ["AcmeMail:Key"] = "mail-key-1",
            ["AcmeTexts:Key"] = "texts-key-1",
            ["AcmeVerify:Key"] = "verify-key-1",
            ["AwsS3:Url"] = "https://s3.acme.test/",
        }).Build();
        var services = new ServiceCollection().AddLogging().AddLeveeOperations(configuration);
        services.AddSingleton<AWSCredentials>(new BasicAWSCredentials("AKIDEXAMPLE", "secret"));
        _s3 = services.AddLeveeVendorWire("aws_s3");
        _billed = services.AddLeveeBilledSendRecorder();
        _services = services.BuildServiceProvider();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _services.DisposeAsync();

    [Fact]
    public async Task An_object_is_put_by_the_sdk_as_its_action_recorded_and_never_sent_again_once_it_reached_s3()
    {
        _s3.Answers(HttpStatusCode.OK).Answers(HttpStatusCode.ServiceUnavailable);
        var s3 = _services.GetRequiredService<S3Api>();

        using (AdapterOperation.Enter())
        {
            var put = await s3.PutAsync(new PutObjectRequest { BucketName = "notes", Key = "n-1", ContentBody = "hello" }, Ct);
            var unavailable = await s3.PutAsync(new PutObjectRequest { BucketName = "notes", Key = "n-2", ContentBody = "hello" }, Ct);

            Assert.True(put.IsSuccess, put.Error?.Message);
            Assert.Equal(LeveeErrors.ProviderUnavailable, unavailable.Error?.Code);
        }
        Assert.Equal([("objects.put", "notes/n-1"), ("objects.put", "notes/n-2")], _s3.Sent.Select(s => (s.Action, s.Path)));
        Assert.Equal(["objects.put", "objects.put"], _billed.Sends.Select(s => s.Action));
    }

    [Fact]
    public async Task An_object_s3_has_none_of_is_none()
    {
        _s3.Answers(HttpStatusCode.NotFound);

        var head = await _services.GetRequiredService<S3Api>().HeadAsync("notes", "gone", Ct);

        Assert.True(head.IsSuccess, head.Error?.Message);
        Assert.Null(head.Value);
    }
}
