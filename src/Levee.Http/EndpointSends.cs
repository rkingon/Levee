using Microsoft.AspNetCore.DataProtection;

namespace Levee.Http;

/// <summary>A tenant's endpoint opened for one send: the whole URL it goes to, its origin, and the row it was loaded from.</summary>
internal sealed record OpenedEndpoint(Uri Target, string Origin, SealedSlot Slot)
{
    /// <summary>What every handler, and .NET's own telemetry of the send, is handed: the origin, never the path or query it seals.</summary>
    public Uri Shown { get; } = new($"{Origin}/{Uri.EscapeDataString(Placeholder)}");

    public const string Placeholder = "{endpoint}";
}

/// <summary>What Levee refuses of a send to a tenant's endpoint, and how it's opened.</summary>
internal static class EndpointChecks
{
    private const string Area = "Vendor calls";

    public static readonly RunTimeCheck EndpointToVendor = new(Area,
        "{0} {1} was sent to a tenant's endpoint, and {0} is registered for its vendor's own address: what a vendor's registration authenticates "
        + "would go to a host the tenant chose. Fix: register the client that sends to tenants' endpoints on its own, "
        + "services.AddLeveeEndpointProvider<<YourEndpointClient>>(), and send the endpoint through it.");

    public static readonly RunTimeCheck PathToEndpointProvider = new(Area,
        "{0} {1} was sent to a path, and {0} sends only to tenants' endpoints. Fix: send it to the endpoint on the connection the operation "
        + "loaded, ProviderRequest.Post(<yourConnection>.Endpoint, <yourBody>).");

    public static readonly RunTimeCheck EndpointUnsaved = new(Area,
        "{0} {1} was sent to a tenant's endpoint that hasn't been saved, so it names no row. Fix: send it from a job the operation that sets it "
        + "enqueues (<yourJobs>.EnqueueAsync(new <YourFirstSend>(<yourConnection>.Id), null, ct)), which loads the connection once it has committed.");

    public static readonly RunTimeCheck EndpointFromNoRow = new(Area,
        "{0} {1} was sent to a tenant's endpoint read from no row (a query that selected the column alone). Fix: load the connection that keeps "
        + "it (await <yourConnections>.FindAsync(<yourConnectionId>, ct)) and send to its endpoint.");

    public static readonly RunTimeCheck EndpointOutsideItsOperation = new(Area,
        "{0} {1} was sent to {2}'s endpoint outside the operation that loaded it (kept past its operation, carried into another). Fix: load the "
        + "connection in the operation that sends, and pass its endpoint down the port within that operation's handler.");

    public static readonly RunTimeCheck EndpointWhereItWasSet = new(Area,
        "{0} {1} was sent to {2}'s endpoint in the operation that set it, which may still roll back. Fix: send it from a job the operation "
        + "enqueues (<yourJobs>.EnqueueAsync(new <YourFirstSend>(<yourConnection>.Id), null, ct)), which loads the connection once it has committed.");

    public static readonly RunTimeCheck EndpointCredentialUnheld = new(Area,
        "{0} {1} was sent to {2}'s endpoint with {3}, which isn't held to it: a tenant who changed where the endpoint points would be handed "
        + "it. Fix: keep the endpoint's credential on the same row as the endpoint, a [Credential] Sealed<<YourSecret>>, and send "
        + "WithCredential(ProviderCredential.Signed([<yourConnection>.<YourSecret>], s => s.<YourSecretMember>)) or "
        + "ProviderCredential.Bearer(<yourConnection>.<YourSecret>, s => s.<YourSecretMember>).");

    public static readonly RunTimeCheck CredentialHeldToEndpoint = new(Area,
        "{0} {1} was sent with {2}'s credential, which is held to that connection's tenant's endpoint, {3}, and the send isn't to it. "
        + "Fix: keep a credential sent to a vendor on a connection of its own, one with no TenantEndpoint.");

    public static readonly RunTimeCheck EndpointQueried = new(Area,
        "{0} {1} was sent to a tenant's endpoint with {2}, which would add to the endpoint's own query: a tenant's endpoint is its URL, whole. "
        + "Fix: send what the action adds in its body or a header, WithHeader(\"<Your-Header>\", <yourValue>).");

    public static readonly RunTimeCheck EndpointHeaderAdded = new(Area,
        "{0} {1} was sent to a tenant's endpoint with {2}, which its action didn't send (a default header of its client, a handler's): nothing "
        + "of the platform's goes to a host the tenant chose. Fix: send what the endpoint reads from the action itself, "
        + "WithHeader(\"<Your-Header>\", <yourValue>), and configure nothing on its client.");

    public static readonly RunTimeCheck EndpointTransportUnheld = new(Area,
        "{0} sends to tenants' endpoints, and {1}: each connection to a tenant's host is Levee's own, made to an address it vetted, carrying "
        + "nothing of the platform's. Fix: configure nothing on its client (no ConfigurePrimaryHttpMessageHandler, AddHttpMessageHandler, "
        + "proxy, certificate or cookie); a test fakes its wire with services.AddLeveeVendorWire(\"<your-provider>\") and "
        + "services.AddLeveeEndpointResolver() (Levee.Testing).");

    /// <summary>
    /// The endpoint opened for a send: in the operation that loaded it, never the one that set it, from its row, its path and
    /// query opened under that row and its origin. One that doesn't open is the tenant's to give again, nothing sent.
    /// </summary>
    public static Result<OpenedEndpoint> Open(TenantEndpoint endpoint, IDataProtectionProvider? protection, string provider, string action)
    {
        if (endpoint.Pending is not null)
        {
            throw new InvalidOperationException(EndpointChecks.EndpointUnsaved.Format(provider, action));
        }
        if (endpoint.Slot is not { } slot)
        {
            throw new InvalidOperationException(EndpointChecks.EndpointFromNoRow.Format(provider, action));
        }
        var running = AmbientOperation.Current as OperationContext;
        if (running?.Unit is not { } unit || !ReferenceEquals(endpoint.LoadedBy, unit))
        {
            throw new InvalidOperationException(EndpointChecks.EndpointOutsideItsOperation.Format(provider, action, slot.Connection));
        }
        if (SealedHere.In(unit, slot))
        {
            throw new InvalidOperationException(EndpointChecks.EndpointWhereItWasSet.Format(provider, action, slot.Connection));
        }
        if (HeldOpen.Refusal(running.Scope, endpoint.Holder) is { } elsewhere)
        {
            throw new InvalidOperationException(SealedChecks.OpenedByAnotherHolder.Format($"{provider} {action}", $"{slot.Connection}'s endpoint", elsewhere));
        }
        var ring = protection ?? throw new InvalidOperationException(SealedChecks.SealedSentWithNoKeyRing.Format(provider, action, slot.Connection));
        if (endpoint.Ciphertext is not { } ciphertext)
        {
            return Unreadable(provider, action, slot, "its column's text isn't an endpoint Levee stored");
        }
        byte[]? plain = null;
        try
        {
            plain = ring.CreateProtector(endpoint.Purposes(slot, endpoint.Holder)).Unprotect(ciphertext);
            var url = endpoint.Origin + System.Text.Encoding.UTF8.GetString(plain);
            return TenantEndpoint.Refuses(url, out var target) is null && TenantEndpoint.OriginOf(target!) == endpoint.Origin
                ? new OpenedEndpoint(target!, endpoint.Origin, slot)
                : Unreadable(provider, action, slot, "what it opened to isn't an endpoint on its origin");
        }
        catch (System.Security.Cryptography.CryptographicException e) when (SealedOpen.Unreachable(e))
        {
            return Error.Unavailable(LeveeErrors.ProviderCredentialUnavailable,
                $"{provider} {action} wasn't sent: the key ring couldn't reach the key {slot.Connection}'s endpoint is sealed under. It may be tried again.");
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return Unreadable(provider, action, slot, "it doesn't open (its origin or its ciphertext changed, copied from another row, or its database restored or renamed)");
        }
        finally
        {
            if (plain is not null)
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(plain);
            }
        }
    }

    private static Error Unreadable(string provider, string action, SealedSlot slot, string why) =>
        Error.Forbidden(LeveeErrors.ProviderCredentialUnreadable,
            $"{provider} {action} wasn't sent: {slot.Connection}'s endpoint can't be sent to, since {why}. It's taken in again (the tenant enters it once more), never copied.");

    /// <summary>
    /// Whether a sealed credential may be opened for this send: to a tenant's endpoint, only one from the endpoint's own row,
    /// held to the origin it's sent to; to anywhere else, only one held to no endpoint. Judged before anything opens.
    /// </summary>
    public static void Hold(ISealed source, OpenedEndpoint? endpoint, string provider, string action, string credential)
    {
        // Unsaved, or from no row: refused as any sealed credential is, as it's opened.
        if (source.Slot is null)
        {
            return;
        }
        if (endpoint is null)
        {
            if (source.HeldTo is { } origin)
            {
                throw new InvalidOperationException(EndpointChecks.CredentialHeldToEndpoint.Format(provider, action, credential, origin));
            }
            return;
        }
        if (!source.Slot.SameRow(endpoint.Slot) || source.HeldTo != endpoint.Origin)
        {
            throw new InvalidOperationException(EndpointChecks.EndpointCredentialUnheld.Format(provider, action, endpoint.Slot.Connection, credential));
        }
    }
}
