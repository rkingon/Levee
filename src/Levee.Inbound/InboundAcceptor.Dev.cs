using System.Security.Cryptography;
using System.Text;
using Levee.EntityFrameworkCore;
using Levee.Oxbow;

namespace Levee.Inbound;

internal sealed partial class InboundAcceptor
{
    /// <summary>
    /// A replay's envelope signed for the connection its route names, as the vendor would sign it: each scheme Levee knows
    /// tried, the first the source's own verifier accepts kept. Its keys are opened here alone, never handed out, and those
    /// opened for it zeroed after; what's handed back is the envelope with that scheme's headers, which <see cref="AcceptAsync"/>
    /// then verifies again, as any delivery.
    /// </summary>
    public async Task<DevSigned> DevSignAsync(InboundSource source, string connection, InboundEnvelope envelope, string? rootName, CancellationToken ct)
    {
        await using var services = OwnedScope.Of(scopes, log, source.Name);
        var found = await source.ConnectAsync(services.ServiceProvider, dispatcher, connection, source.WebhookRoot(rootName), accepting: true, keyed: true, ct);
        if (found is not { Material: { } material })
        {
            return DevSigned.Refused(DevInboundChecks.NoConnection.Format(source.Name, connection));
        }
        try
        {
            var now = time.GetUtcNow();
            foreach (var signer in DevWebhookSigners.All)
            {
                var signed = DevWebhookSigners.With(envelope, signer.Sign(envelope, material.Keys[0], now));
                bool verified;
                try
                {
                    verified = source.Verify(services.ServiceProvider, signed, material, now);
                }
                catch (Exception e) when (e is FormatException or ArgumentException or InvalidOperationException)
                {
                    verified = false;
                }
                if (verified)
                {
                    return DevSigned.By(signed, signer.Name);
                }
            }
            return DevSigned.Refused(DevInboundChecks.Unsigned.Format(source.Name, string.Join(", ", DevWebhookSigners.All.Select(s => s.Name))));
        }
        finally
        {
            if (found.Owned)
            {
                foreach (var opened in material.Keys)
                {
                    CryptographicOperations.ZeroMemory(opened);
                }
            }
        }
    }
}
