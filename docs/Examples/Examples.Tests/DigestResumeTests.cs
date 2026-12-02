using System.Net;
using Examples.Contracts;
using Examples.Host;
using Levee;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests;

[Collection(PipelineFixture.Name)]
public sealed class DigestResumeTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // begin-snippet: process-resume-test
    [Fact]
    public async Task A_digest_interrupted_at_its_mail_resumes_there_and_sends_it_once()
    {
        var ada = new Member("ada", $"acme-{Guid.NewGuid():N}");
        var day = new DateOnly(2026, 11, 29);
        var key = $"digest:{ada.Tenant}:2026-11-29";
        // The vendor is down for the first run's mail and names its wait, so the run stops there and runs again after it:
        // the interruption is the test's own, never assumed.
        pipeline.Mail.Answers(HttpStatusCode.ServiceUnavailable, retryAfter: TimeSpan.FromSeconds(1)).Answers(HttpStatusCode.Accepted);
        var dispatcher = pipeline.Host.Services.GetRequiredService<Dispatcher>();

        Assert.True((await dispatcher.SendAsync(new RerunDigest(ada.Tenant, day), ada, Ct)).IsSuccess);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!(await dispatcher.SendAsync(new DigestSent(ada.Tenant, day), ada, Ct)).Value && DateTime.UtcNow < deadline)
        {
            await Task.Delay(200, Ct);
        }

        Assert.True((await dispatcher.SendAsync(new DigestSent(ada.Tenant, day), ada, Ct)).Value);
        // Two runs, one mail: the second resumed at the step that failed, under the key the first sent it with.
        Assert.Equal([key, key], pipeline.Mail.Sent.Where(s => s.Key == key).Select(s => s.Key));
    }
    // end-snippet
}
