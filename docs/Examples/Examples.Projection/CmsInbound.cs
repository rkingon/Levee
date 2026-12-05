using System.Text;
using Examples.Contracts;
using Levee;

namespace Examples.Projection;

/// <summary>A document the CMS published, as its webhook posts it.</summary>
public sealed record CmsDocument(string Id, string Type);

// begin-snippet: cms-source
// The platform's CMS: it signs "{t}.{body}" with its secret, base64 HMAC-SHA256, in "Cms-Signature: t=<seconds>,v1=<signature>",
// and names each delivery in "Cms-Event-Id". A published document is recorded as the system, at no tenant's level.
public sealed class CmsInbound : IInboundSource<CmsDocument>
{
    public string? EventId(InboundEnvelope envelope) => envelope.Header("Cms-Event-Id");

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
