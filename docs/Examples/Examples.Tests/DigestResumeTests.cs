using System.Net;
using Examples.Contracts;
using Examples.Composition;
using Levee;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests;

[Collection(PipelineFixture.Shared)]
public sealed class DigestResumeTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // begin-snippet: process-resume-test
    [Fact]
    public async Task A_digest_interrupted_at_its_mail_resumes_there_and_reads_nothing_again()
    {
        var ada = new Member("ada", $"acme-{Guid.NewGuid():N}");
        var day = new DateOnly(2026, 11, 29);
        var key = $"digest:{ada.Tenant}:2026-11-29";
        var dispatcher = pipeline.Host.Services.GetRequiredService<Dispatcher>();
        Assert.True((await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, "before the run"), ada, Ct)).IsSuccess);
        // The vendor is down for the first run's mail and names its wait, so the run stops there and runs again after it:
        // the interruption is the test's own, never assumed.
        pipeline.Mail.Answers(HttpStatusCode.ServiceUnavailable, retryAfter: TimeSpan.FromSeconds(1)).Answers(HttpStatusCode.Accepted);

        Assert.True((await dispatcher.SendAsync(new RerunDigest(ada.Tenant, day), ada, Ct)).IsSuccess);
        await Until(() => Task.FromResult(pipeline.Mail.Sent.Any(s => s.SendId == key)));
        // Written between the runs: a resumed run that read the notes again would mail it.
        Assert.True((await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, "between the runs"), ada, Ct)).IsSuccess);
        await Until(async () => (await dispatcher.SendAsync(new DigestSent(ada.Tenant, day), ada, Ct)).Value);

        var mails = pipeline.Mail.Sent.Where(s => s.SendId == key).ToList();
        // Two runs, one mail: the second resumed at the step that failed, under its key, with what the first run read.
        Assert.Equal(2, mails.Count);
        Assert.Equal(mails[0].Body, mails[1].Body);
        Assert.Contains("before the run", mails[1].Body, StringComparison.Ordinal);
        Assert.DoesNotContain("between the runs", mails[1].Body, StringComparison.Ordinal);
    }

    private static async Task Until(Func<Task<bool>> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await done() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        Assert.True(await done());
    }
    // end-snippet
}
