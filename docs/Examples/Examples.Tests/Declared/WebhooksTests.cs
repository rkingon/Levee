using System.Net;
using Examples.Composition;
using Examples.Contracts;
using Levee;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests.Declared;

/// <summary>A tenant's webhook: pointed at its endpoint, its path sealed, and each event sent there signed by its secret.</summary>
[Collection(PipelineFixture.Shared)]
public sealed class WebhooksTests(PipelineFixture pipeline)
{
    private const string Secret = "whsec_MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    private static Member NewMember() => new("ada", $"acme-{Guid.NewGuid():N}");

    // begin-snippet: endpoint-test
    [Fact]
    public async Task An_event_reaches_the_webhooks_endpoint_signed_by_its_secret()
    {
        var ada = NewMember();
        var webhook = Guid.CreateVersion7();
        pipeline.Endpoints.Resolves("hooks.example.com", "93.184.216.34");
        pipeline.Webhooks.Answers(HttpStatusCode.NoContent);
        var sendId = $"evt-{Guid.CreateVersion7():N}";

        var pointed = await Dispatcher.SendAsync(new PointWebhook(webhook, ada.Tenant, "https://hooks.example.com/in/c-91?token=t-91", Secret), ada, Ct);
        var sent = await Dispatcher.SendAsync(new SendWebhook(webhook, ada.Tenant, sendId, "invoice.paid"), ada, Ct);

        Assert.True(pointed.IsSuccess, pointed.Error?.Message);
        Assert.True(sent.IsSuccess, sent.Error?.Message);
        var delivered = Assert.Single(pipeline.Webhooks.Sent, s => s.SendId == sendId);
        Assert.Equal(("{endpoint}", delivered.Key), (delivered.Path, delivered.Header("webhook-id")));
        Assert.True(delivered.SignedWith(Secret));
    }
    // end-snippet

    [Fact]
    public async Task A_url_the_platform_doesnt_send_to_is_refused_and_an_unknown_webhook_is_sent_nothing()
    {
        var ada = NewMember();

        var refused = await Dispatcher.SendAsync(new PointWebhook(Guid.CreateVersion7(), ada.Tenant, "https://169.254.169.254/latest", Secret), ada, Ct);
        var unknown = await Dispatcher.SendAsync(new SendWebhook(Guid.CreateVersion7(), ada.Tenant, "evt-unknown", "invoice.paid"), ada, Ct);

        Outcomes.Failed(refused, ErrorKind.Validation, LeveeErrors.ProviderEndpointRefused);
        Outcomes.Failed(unknown, ErrorKind.NotFound, "webhooks.unknown");
    }
}
