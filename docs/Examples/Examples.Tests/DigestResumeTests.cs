using System.Net;
using Examples.Contracts;
using Examples.Host;
using Levee;
using Levee.Testing;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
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
        VendorWire? wire = null;
        await using var host = pipeline.Host.WithWebHostBuilder(h => h.ConfigureTestServices(s => wire = s.AddLeveeVendorWire("acme_mail")));
        var dispatcher = host.Services.GetRequiredService<Dispatcher>(); // the Host made, its queue worked, its wire faked
        // The vendor is down for the first run's mail and names its wait, so the run stops there and is run again after it:
        // the interruption is the test's, never assumed.
        wire!.Answers(HttpStatusCode.ServiceUnavailable, retryAfter: TimeSpan.FromSeconds(1)).Answers(HttpStatusCode.Accepted);
        var ada = new Member("ada", $"acme-{Guid.NewGuid():N}");
        var day = new DateOnly(2026, 11, 29);

        Assert.True((await dispatcher.SendAsync(new RerunDigest(ada.Tenant, day), ada, Ct)).IsSuccess);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!(await dispatcher.SendAsync(new DigestSent(ada.Tenant, day), ada, Ct)).Value && DateTime.UtcNow < deadline)
        {
            await Task.Delay(200, Ct);
        }

        Assert.True((await dispatcher.SendAsync(new DigestSent(ada.Tenant, day), ada, Ct)).Value);
        // Two runs, one mail: the second run resumed at the step that failed, under the key the first sent.
        Assert.Equal([$"digest:{ada.Tenant}:2026-11-29", $"digest:{ada.Tenant}:2026-11-29"], wire.Sent.Select(s => s.Key));
    }
    // end-snippet
}
