using System.Text;
using System.Text.Json;
using Examples.Contracts;
using Levee;

namespace Examples.Projection;

/// <summary>A document the CMS published, as its webhook posts it: the revision is the publish, the CMS's id for the event.</summary>
public sealed record CmsDocument(string Id, string Type, string Revision);

// begin-snippet: cms-source
// The platform's CMS: it signs "{t}.{body}" with its secret, base64 HMAC-SHA256, in "Cms-Signature: t=<seconds>,v1=<signature>".
// What it signs is the body alone, so the event is named from the body (the document's revision), never from a header a replay
// could change. A published document is recorded as the system, at no tenant's level.
public sealed class CmsInbound : IInboundSource<CmsDocument>
{
    public string? EventId(InboundEnvelope envelope)
    {
        try
        {
            using var body = JsonDocument.Parse(envelope.Body);
            return body.RootElement.TryGetProperty("revision", out var revision) && revision.ValueKind == JsonValueKind.String ? revision.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now)
    {
        var parts = (envelope.Header("Cms-Signature") ?? "").Split(',').Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
            .ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);
        if (!parts.TryGetValue("t", out var sent) || !parts.TryGetValue("v1", out var signature) || !InboundSignatures.Fresh(sent, now, TimeSpan.FromMinutes(5)))
        {
            return false;
        }
        var verified = false;
        foreach (var key in material.Keys)
        {
            verified |= InboundSignatures.Equal(Convert.ToBase64String(InboundSignatures.HmacSha256(key, Encoding.ASCII.GetBytes($"{sent}."), envelope.Body)), signature);
        }
        return verified;
    }

    public async Task<Result<Unit>> DeliverAsync(CmsDocument document, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var recorded = await send.WriteAsync("record", new RecordContentPublished(document.Id, document.Type), ct);
        return recorded.IsSuccess ? Unit.Value : recorded.Error;
    }
}
// end-snippet
