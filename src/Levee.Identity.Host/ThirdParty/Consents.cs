using Levee.EntityFrameworkCore;
using System.Text.Json;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity;

/// <summary>
/// A person's consents, as the consents page and <see cref="IConsents"/> read and revoke them: each a permanent authorization
/// of theirs for a third-party client, a partition and a resource. A staff connection revoked here takes what its next
/// connection's page would have started from with it.
/// </summary>
internal sealed class ConsentList(IOpenIddictAuthorizationManager authorizations, IOpenIddictApplicationManager applications, Delegates delegates,
    ThirdPartyStore store)
{
    public async Task<IReadOnlyList<Consent>> OfAsync(string subject, CancellationToken ct)
    {
        List<Consent> consents = [];
        await foreach (var authorization in authorizations.FindBySubjectAsync(subject, ct))
        {
            if (await Read(authorization, ct) is { } consent)
            {
                consents.Add(consent);
            }
        }
        return [.. consents.OrderByDescending(c => c.GrantedAt)];
    }

    /// <summary>Revokes <paramref name="subject"/>'s consent <paramref name="id"/> and its tokens: false when it isn't theirs, live.</summary>
    public async Task<bool> RevokeAsync(string subject, Guid id, CancellationToken ct)
    {
        if (await authorizations.FindByIdAsync(id.ToString(), ct) is not { } authorization
            || await authorizations.GetSubjectAsync(authorization, ct) != subject || await Read(authorization, ct) is null)
        {
            return false;
        }
        await delegates.RevokeAsync(authorization, ct);
        await store.ForgetChoicesAsync(id.ToString(), ct);
        return true;
    }

    /// <summary>
    /// As <see cref="RevokeAsync"/>, from inside <paramref name="call"/>: a staff connection's consent a call in flight holds is
    /// waited on for a bounded while (<see cref="Delegates.RevokeAsync(object, OperationContext?, CancellationToken)"/>), then
    /// refused, nothing revoked.
    /// </summary>
    public async Task<bool> RevokeInAsync(OperationContext call, string subject, Guid id, CancellationToken ct)
    {
        if (await authorizations.FindByIdAsync(id.ToString(), ct) is not { } authorization
            || await authorizations.GetSubjectAsync(authorization, ct) != subject || await Read(authorization, ct) is null)
        {
            return false;
        }
        if (!await delegates.RevokeAsync(authorization, call, ct))
        {
            throw Held(call, id);
        }
        await store.ForgetChoicesAsync(id.ToString(), ct);
        return true;
    }

    private static OperationRefusedException Held(OperationContext call, Guid id) =>
        new(Error.Conflict(LeveeErrors.Conflict, ConsentChecks.ConsentHeld.Format(call.Descriptor.Name, id)));

    private async Task<Consent?> Read(object authorization, CancellationToken ct)
    {
        if (!await authorizations.HasStatusAsync(authorization, Statuses.Valid, ct) || !await authorizations.HasTypeAsync(authorization, AuthorizationTypes.Permanent, ct)
            || await authorizations.GetApplicationIdAsync(authorization, ct) is not { } applicationId
            || await applications.FindByIdAsync(applicationId, ct) is not { } application
            || ThirdParty.Kind(await applications.GetPropertiesAsync(application, ct)) is null)
        {
            return null;
        }
        var properties = await authorizations.GetPropertiesAsync(authorization, ct);
        var staff = properties.ContainsKey(ThirdParty.GrantProperty);
        return Guid.TryParse(await authorizations.GetIdAsync(authorization, ct), out var id)
            && (staff || properties.ContainsKey(ThirdParty.ScopeProperty)) && properties.TryGetValue(ThirdParty.ResourceProperty, out var resource)
            ? new Consent(id, (await applications.GetClientIdAsync(application, ct))!, await applications.GetDisplayNameAsync(application, ct) ?? "",
                staff ? "" : properties[ThirdParty.ScopeProperty].GetString()!, resource.GetString()!,
                [.. (await authorizations.GetScopesAsync(authorization, ct)).Order(StringComparer.Ordinal)],
                await authorizations.GetCreationDateAsync(authorization, ct) ?? default) { Staff = staff }
            : null;
    }
}

/// <summary>The person's own consents, from their own unscoped operations: read and revoked as the consents page does.</summary>
internal sealed class IdentityConsents(ConsentList consents, CurrentOperation current) : IConsents
{
    public Task<IReadOnlyList<Consent>> MineAsync(CancellationToken ct) =>
        consents.OfAsync(ConsentChecks.Caller(Running(), "list its consents", write: false).Principal.Subject, ct);

    public Task<bool> RevokeAsync(Guid id, CancellationToken ct)
    {
        var call = ConsentChecks.Caller(Running(), "revoke a consent", write: true);
        return consents.RevokeInAsync(call, call.Principal.Subject, id, ct);
    }

    private OperationContext? Running() =>
        AmbientOperation.Current is OperationContext running && ReferenceEquals(running, current.Context) ? running : null;
}
