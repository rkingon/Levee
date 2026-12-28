using System.Net;
using Amazon.Runtime;
using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;
using Examples.Adapters;
using Levee;
using Levee.Http;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests;

/// <summary>A mail done once through AWS's own SES SDK, faked at its wire: its marker, not SES, holds it to one send.</summary>
public sealed class SesTests : IAsyncDisposable
{
    private readonly ServiceProvider _services;
    private readonly VendorWire _ses;
    private readonly OnceRecorder _once;

    public SesTests()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddLeveeProvider<SesApi>(http => http.BaseAddress = new Uri("https://email.acme.test/"));
        services.AddSingleton<SesTransport>();
        services.AddSingleton<IAmazonSimpleEmailServiceV2>(p => new AmazonSimpleEmailServiceV2Client(new BasicAWSCredentials("AKIDEXAMPLE", "secret"),
            new AmazonSimpleEmailServiceV2Config
            {
                ServiceURL = "https://email.acme.test/",
                AuthenticationRegion = "us-east-1",
                MaxErrorRetry = 0,
                HttpClientFactory = p.GetRequiredService<SesTransport>(),
            }));
        _ses = services.AddLeveeVendorWire("aws_ses");
        _once = services.AddLeveeOnceRecorder();
        _services = services.BuildServiceProvider();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _services.DisposeAsync();

    private async Task<Result<Unit>> SendAsync(string sendId)
    {
        using (AdapterOperation.Enter())
        {
            return await _services.GetRequiredService<SesApi>().SendAsync("notes@acme.test", "ada@acme.test", new EmailContent
            {
                Simple = new Message { Subject = new Content { Data = "Hi" }, Body = new Body { Text = new Content { Data = "Hello" } } },
            }, sendId, Ct);
        }
    }

    [Fact]
    public async Task A_mail_that_went_is_answered_done_again_and_sent_once()
    {
        _ses.AnswersJson(HttpStatusCode.OK, """{"MessageId":"m-1"}""");

        var first = await SendAsync("mail-1");
        var again = await SendAsync("mail-1");

        Assert.True(first.IsSuccess, first.Error?.Message);
        Assert.True(again.IsSuccess, again.Error?.Message);
        Assert.Contains("mail-1", Assert.Single(_ses.Sent).Body, StringComparison.Ordinal);
        Assert.Equal(("mail-1", "landed"), (_once.Marks.Single().Key, _once.Marks.Single().State));
    }

    [Fact]
    public async Task A_mail_whose_200_the_sdk_couldnt_read_is_never_answered_done()
    {
        _ses.AnswersJson(HttpStatusCode.OK, "{ not json");

        await Assert.ThrowsAnyAsync<Exception>(() => SendAsync("mail-1"));
        var again = await SendAsync("mail-1");

        Assert.Equal(LeveeErrors.EffectMayHaveActed, again.Error?.Code);
        Assert.Equal("pending", _once.Marks.Single().State);
        Assert.Single(_ses.Sent);
    }

    [Fact]
    public async Task A_throttled_mail_is_sent_by_the_next_run()
    {
        _ses.Answers(HttpStatusCode.TooManyRequests).AnswersJson(HttpStatusCode.OK, """{"MessageId":"m-1"}""");

        var throttled = await SendAsync("mail-1");
        var state = _once.Marks.Single().State;
        var again = await SendAsync("mail-1");

        Assert.True(throttled.Error?.Transient);
        Assert.Equal("unsent", state);
        Assert.True(again.IsSuccess, again.Error?.Message);
        Assert.Equal(2, _ses.Sent.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_mail_whose_answer_was_lost_is_never_sent_again(bool unreachable)
    {
        _ = unreachable ? _ses.Unreachable() : _ses.Answers(HttpStatusCode.ServiceUnavailable);

        var lost = await SendAsync("mail-1");
        var again = await SendAsync("mail-1");

        Assert.Equal(LeveeErrors.ProviderUnavailable, lost.Error?.Code);
        Assert.Equal(LeveeErrors.EffectMayHaveActed, again.Error?.Code);
        Assert.Single(_ses.Sent);
    }
}
