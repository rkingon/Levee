using System.Security.Cryptography;
using Examples.Composition;
using Examples.Contracts;
using Levee;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests;

public sealed class AcmeEventsWebhookTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    // begin-snippet: webhook-test
    [Fact]
    public async Task An_event_Acme_signs_is_kept_then_processed_as_the_tenants_connection()
    {
        var ada = new Member("ada", $"acme-{Guid.NewGuid():N}");
        var connection = Guid.CreateVersion7();
        // As Acme issues it, Standard Webhooks' whsec_ and the key's base64: what the connection is given.
        var secret = $"whsec_{Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))}";
        Assert.True((await Dispatcher.SendAsync(new ConnectAcme(connection, ada.Tenant, "acct-1", "key-1"), ada, Ct)).IsSuccess);
        Assert.True((await Dispatcher.SendAsync(new RotateAcmeWebhookKey(connection, ada.Tenant, secret), ada, Ct)).IsSuccess);
        var note = Guid.CreateVersion7();

        // Through the Host's own route, as Acme posts it: verified with the connection's key, kept, then answered.
        using var http = pipeline.Host.CreateClient();
        using var delivery = LeveeStandardWebhook.Delivery($"/webhooks/acme/{connection}", secret, $$"""{"note":"{{note}}","message":"Paid"}""", "evt-1");
        using var answered = await http.SendAsync(delivery, Ct);
        Assert.True(answered.IsSuccessStatusCode, $"{answered.StatusCode}");

        // The 2xx says it was kept, not that it read: what the hook wrote, read back once the Host's worker has processed it.
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!(await Dispatcher.SendAsync(new GetNote(note, ada.Tenant), ada, Ct)).IsSuccess && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        Assert.Equal("Paid", (await Dispatcher.SendAsync(new GetNote(note, ada.Tenant), ada, Ct)).Value.Text);
    }
    // end-snippet
}
