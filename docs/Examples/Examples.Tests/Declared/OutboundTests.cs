using System.Net;
using System.Security.Cryptography;
using System.Text;
using Examples.Composition;
using Examples.Contracts;
using Levee;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests.Declared;

/// <summary>
/// A tenant's endpoint subscribed to its notes: each note it writes recorded with the write and sent by Levee's job on the
/// Host's queue, signed by the endpoint's secret; managed, rotated and replayed by the tenant.
/// </summary>
[Collection(PipelineFixture.Shared)]
public sealed class OutboundTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    private static Member NewMember() => new("ada", $"acme-{Guid.NewGuid():N}");

    // begin-snippet: webhooks-test
    [Fact]
    public async Task A_note_reaches_the_tenants_endpoint_signed_by_its_secret()
    {
        var ada = NewMember();
        var endpoint = Guid.CreateVersion7();
        pipeline.Endpoints.Resolves("hooks.acme.example", "93.184.216.34");
        pipeline.Outbound.Reset();
        pipeline.Outbound.Answers(HttpStatusCode.NoContent).EveryTime();

        var subscribed = await Dispatcher.SendAsync(new SubscribeEndpoint(endpoint, ada.Tenant, "https://hooks.acme.example/in/n-17", ["notes.create"]), ada, Ct);
        var note = await Dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, "Ship it"), ada, Ct);

        Assert.True(subscribed.IsSuccess, subscribed.Error?.Message);
        Assert.True(note.IsSuccess, note.Error?.Message);
        // Sent by Levee's job, after the note committed: waited for, never part of the write.
        await Owner.Until(async () => (await Dispatcher.SendAsync(new ListDeliveries(endpoint, ada.Tenant), ada, Ct)).Value is [{ State: "Sent" }], Ct);
        var sent = Assert.Single(pipeline.Outbound.Sent, s => s.Body.Contains("Ship it", StringComparison.Ordinal));
        Assert.True(sent.SignedWith(subscribed.Value!.Secret));
        Assert.Contains("\"type\":\"notes.create\"", sent.Body, StringComparison.Ordinal);
        // As the tenant's receiver checks it, by Standard Webhooks' own steps: v1, and the base64 HMAC-SHA256 of
        // "{webhook-id}.{webhook-timestamp}." and the body's bytes as sent, under the whsec_ secret's bytes.
        var key = Convert.FromBase64String(subscribed.Value.Secret["whsec_".Length..]);
        byte[] signed = [.. Encoding.UTF8.GetBytes($"{sent.Header("webhook-id")}.{sent.Header("webhook-timestamp")}."), .. sent.Bytes.Span];
        Assert.Contains($"v1,{Convert.ToBase64String(HMACSHA256.HashData(key, signed))}", sent.Header("webhook-signature")!.Split(' '));
    }
    // end-snippet

    [Fact]
    public async Task An_endpoint_is_listed_rotated_replayed_and_unsubscribed_by_its_tenant()
    {
        var ada = NewMember();
        var endpoint = Guid.CreateVersion7();
        pipeline.Endpoints.Resolves("hooks.acme.example", "93.184.216.34");
        pipeline.Outbound.Reset();
        pipeline.Outbound.Answers(HttpStatusCode.NoContent).EveryTime();
        var subscribed = await Dispatcher.SendAsync(new SubscribeEndpoint(endpoint, ada.Tenant, "https://hooks.acme.example/in/n-18", ["notes.create"]), ada, Ct);
        await Dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, "Replay me"), ada, Ct);
        await Owner.Until(async () => (await Dispatcher.SendAsync(new ListDeliveries(endpoint, ada.Tenant), ada, Ct)).Value is [{ State: "Sent" }], Ct);

        var listed = await Dispatcher.SendAsync(new ListEndpoints(ada.Tenant), ada, Ct);
        var rotated = await Dispatcher.SendAsync(new RotateEndpointSecret(endpoint, ada.Tenant), ada, Ct);
        var delivery = Assert.Single((await Dispatcher.SendAsync(new ListDeliveries(endpoint, ada.Tenant), ada, Ct)).Value!);
        var replayed = await Dispatcher.SendAsync(new ReplayDelivery(delivery.Id, ada.Tenant), ada, Ct);
        await Owner.Until(async () => (await Dispatcher.SendAsync(new ListDeliveries(endpoint, ada.Tenant), ada, Ct)).Value is [{ State: "Sent", Attempts: 2 }], Ct);
        var turnedOn = await Dispatcher.SendAsync(new TurnEndpointOn(endpoint, ada.Tenant), ada, Ct);
        var unsubscribed = await Dispatcher.SendAsync(new UnsubscribeEndpoint(endpoint, ada.Tenant), ada, Ct);

        var listedOne = Assert.Single(listed.Value!);
        Assert.Equal("https://hooks.acme.example", listedOne.Origin);
        Assert.Equal(["notes.create"], listedOne.Events);
        Assert.NotEqual(subscribed.Value!.Secret, rotated.Value!.Secret);
        Assert.True(replayed.Value);
        var resent = pipeline.Outbound.Sent.Where(s => s.Body.Contains("Replay me", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, resent.Count);
        Assert.Equal(resent[0].Header("webhook-id"), resent[1].Header("webhook-id"));
        Assert.True(resent[1].SignedWith(rotated.Value.Secret) && resent[1].SignedWith(subscribed.Value.Secret));
        Assert.False(turnedOn.Value); // it was never off
        Assert.True(unsubscribed.Value);
        Assert.Empty((await Dispatcher.SendAsync(new ListEndpoints(ada.Tenant), ada, Ct)).Value!);
    }

    [Fact]
    public async Task A_private_address_or_a_name_the_catalog_doesnt_publish_is_refused_and_no_one_but_Levees_job_delivers()
    {
        var ada = NewMember();

        var privately = await Dispatcher.SendAsync(new SubscribeEndpoint(Guid.CreateVersion7(), ada.Tenant, "https://10.1.2.3/in", ["notes.create"]), ada, Ct);
        var unknown = await Dispatcher.SendAsync(new SubscribeEndpoint(Guid.CreateVersion7(), ada.Tenant, "https://hooks.acme.example/in", ["notes.nope"]), ada, Ct);
        var byHand = await Dispatcher.SendAsync(new DeliverEvent(Guid.CreateVersion7(), ada.Tenant), new SystemPrincipal(WebhookSender.Subject), Ct);

        Outcomes.Failed(privately, ErrorKind.Validation, LeveeErrors.ProviderEndpointRefused);
        Outcomes.Failed(unknown, ErrorKind.Validation, LeveeErrors.WebhookEventUnknown);
        Assert.False(byHand.IsSuccess);
    }
}
