using System.Text;
using System.Text.Json;
using Examples.Contracts;
using Levee;

namespace Examples.Projection;

/// <summary>An inbound text, as the vendor posts it to its webhook.</summary>
public sealed record VendorText(string EventId, string Profile, string Line, string Phone, string Keyword, string Body);

// begin-snippet: inbound-source
// The vendor's texts: verified over the raw body with the connection's secrets, named by the event id the signed body carries,
// then routed and written as the organization's connection.
public sealed partial class TextsInbound : IInboundSource<VendorText>
{
    // From the body the signature covers, never the bound record, so a payload that won't bind is still named.
    public string? EventId(InboundEnvelope envelope) => Member(envelope, "eventId");

    // The vendor signs "{timestamp}.{body}", hex HMAC-SHA256; any of the line's keys verifies it while one rotates out. One key
    // signs every profile of the vendor's account, so the profile the signed body names must be the line's own.
    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now)
    {
        var sent = envelope.Header("Webhook-Timestamp");
        if (!InboundSignatures.Fresh(sent, now, TimeSpan.FromMinutes(5)))
        {
            return false;
        }
        var verified = false;
        foreach (var key in material.Keys)
        {
            var expected = Convert.ToHexStringLower(InboundSignatures.HmacSha256(key, Encoding.ASCII.GetBytes($"{sent}."), envelope.Body));
            verified |= InboundSignatures.Equal(expected, envelope.Header("Webhook-Signature"));
        }
        return verified && Member(envelope, "profile") is { } profile && profile == material.Account;
    }

    // The route is decided once, and read back on every attempt after: a text with no project yet is tried again later.
    // Each write is a step, answered what it committed if the delivery runs again.
    public async Task<Result<Unit>> DeliverAsync(VendorText text, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var route = await send.DecideAsync("route", new RouteText(text.Line, text.Phone, text.Keyword), r => r.Project is not null, ct);
        if (!route.IsSuccess)
        {
            return route.Error;
        }
        var received = await send.WriteAsync("receive", Receive(route.Value.Project!), ct);
        // Begun in another project since the route was decided: the write's claims rolled back, and it goes where the conversation is.
        if (received.Error is { Code: "routing.elsewhere", Fields: { } held } && held["project"] is [var elsewhere])
        {
            received = await send.WriteAsync("receive-elsewhere", Receive(elsewhere), ct);
        }
        return received.IsSuccess ? Unit.Value : received.Error;

        ReceiveText Receive(string project) => new(project, delivery.EventId, text.Line, text.Phone, text.Body);
    }

    private static string? Member(InboundEnvelope envelope, string name)
    {
        try
        {
            using var body = JsonDocument.Parse(envelope.Body);
            return body.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
// end-snippet

// begin-snippet: inbound-filter
// The vendor posts each of its account's texts to every profile's webhook: one sent to a number none of the organization's lines
// is, is declined before it's kept, by one read at the organization's level as its line. A read that fails keeps it.
public sealed partial class TextsInbound : IInboundFilter<VendorText>
{
    public async Task<bool> KeepsAsync(VendorText text, InboundArrival arrival, CancellationToken ct) =>
        await arrival.ReadAsync(new HoldsNumber(text.Line), ct) is not { IsSuccess: true, Value: false };
}
// end-snippet

// begin-snippet: inbound-roots-source
// A partner's texts, to an organization's line or to a tenant's own account: signed alike (Standard Webhooks), so verified as
// one, then processed by the root the connection is a row of.
public sealed class PartnerTextsInbound : IInboundSource<VendorText>
{
    private readonly TextsInbound _texts = new();

    public string? EventId(InboundEnvelope envelope) => InboundSignatures.StandardWebhooksId(envelope);

    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) => InboundSignatures.StandardWebhooks(envelope, material, now);

    public async Task<Result<Unit>> DeliverAsync(VendorText text, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        if (delivery.Root == "lines")
        {
            return await _texts.DeliverAsync(text, delivery, send, ct);
        }
        var kept = await send.WriteAsync("keep", new KeepAcmeEvent(delivery.Id, text.Body), ct);
        return kept.IsSuccess ? Unit.Value : kept.Error;
    }
}
// end-snippet
