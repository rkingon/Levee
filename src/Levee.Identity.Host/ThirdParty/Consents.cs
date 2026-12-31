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
        await using (await StaffTurnAsync(authorization, wait: null, ct))
        {
            await delegates.RevokeAsync(authorization, ct);
            await store.ForgetChoicesAsync(id.ToString(), ct);
        }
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
        // Bounded as the revocation's own wait is: a reconnection holding the turn may be waiting on this very call.
        await using (await StaffTurnAsync(authorization, call.SentBy is null ? TimeSpan.FromSeconds(5) : TimeSpan.Zero, ct) ?? throw Held(call, id))
        {
            if (!await delegates.RevokeAsync(authorization, call, ct))
            {
                throw Held(call, id);
            }
            await store.ForgetChoicesAsync(id.ToString(), ct);
        }
        return true;
    }

    // A staff connection's revocation takes the turn its client's connections are made under, which a grant holds until it has
    // remembered its choices: nothing it forgets is remembered again after it. Null where a bounded wait ran out.
    private async Task<IAsyncDisposable?> StaffTurnAsync(object authorization, TimeSpan? wait, CancellationToken ct)
    {
        if (!(await authorizations.GetPropertiesAsync(authorization, ct)).ContainsKey(ThirdParty.GrantProperty)
            || await authorizations.GetApplicationIdAsync(authorization, ct) is not { } applicationId
            || await applications.FindByIdAsync(applicationId, ct) is not { } application || await applications.GetClientIdAsync(application, ct) is not { } clientId)
        {
            return NoTurn.Instance;
        }
        var key = ThirdPartyStore.StaffTurn(clientId);
        return wait is { } most ? await store.TryTurnAsync(key, most, ct) : await store.TurnAsync(key, ct);
    }

    private sealed class NoTurn : IAsyncDisposable
    {
        public static readonly NoTurn Instance = new();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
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
        // Listed, and so revocable, whether or not the Host still takes consents at a parent.
        var granted = staff ? null : Delegates.Granted(properties);
        return Guid.TryParse(await authorizations.GetIdAsync(authorization, ct), out var id)
            && (staff || granted is not null) && properties.TryGetValue(ThirdParty.ResourceProperty, out var resource)
            ? new Consent(id, (await applications.GetClientIdAsync(application, ct))!, await applications.GetDisplayNameAsync(application, ct) ?? "",
                staff || ThirdParty.ChosenParent(granted) is not null ? "" : granted!, resource.GetString()!,
                [.. (await authorizations.GetScopesAsync(authorization, ct)).Order(StringComparer.Ordinal)],
                await authorizations.GetCreationDateAsync(authorization, ct) ?? default) { Staff = staff, Parent = ThirdParty.ChosenParent(granted) }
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
