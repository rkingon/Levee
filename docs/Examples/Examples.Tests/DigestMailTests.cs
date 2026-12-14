using System.Net;
using Examples.Application;
using Examples.Contracts;
using Examples.Composition;
using Levee;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests;

/// <summary>
/// The digest's mail, as Jobs & processes shows it: sent from the step's own External operation through the keyed provider,
/// over the fixture's fake of the vendor's wire, the same key however often the step runs. The mail port called outside an
/// operation, as a step would call it directly, is thrown before anything is sent.
/// </summary>
[Collection(PipelineFixture.Shared)]
public sealed class DigestMailTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_steps_operation_sends_the_same_key_on_every_run()
    {
        pipeline.Mail.Answers(HttpStatusCode.Accepted).Answers(HttpStatusCode.Accepted);
        var ada = new Member("ada", $"acme-{Guid.NewGuid():N}");
        var mail = new MailDigest(ada.Tenant, "Notes for 2026-11-29", "Hello", $"digest:{ada.Tenant}:2026-11-29");
        var dispatcher = pipeline.Host.Services.GetRequiredService<Dispatcher>();

        var first = await dispatcher.SendAsync(mail, ada, Ct);
        var again = await dispatcher.SendAsync(mail, ada, Ct);

        Assert.True(first.IsSuccess, first.Error?.Message);
        Assert.True(again.IsSuccess, again.Error?.Message);
        Assert.Equal([mail.SendId, mail.SendId], pipeline.Mail.Sent.Where(s => s.SendId == mail.SendId).Select(s => s.SendId));
    }

    [Fact]
    public async Task The_mail_port_outside_an_operation_is_thrown_before_anything_is_sent()
    {
        var sent = pipeline.Mail.Sent.Count;
        await using var scope = pipeline.Host.Services.CreateAsyncScope();
        var mailer = scope.ServiceProvider.GetRequiredService<IMailer>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => mailer.SendAsync(new Mail("acme", "Notes", "Hello"), "digest:acme:2026-11-29", Ct));
        Assert.Equal(sent, pipeline.Mail.Sent.Count);
    }
}
