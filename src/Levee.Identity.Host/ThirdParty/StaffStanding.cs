using System.Collections.Immutable;
using System.Text.Json;
using OpenIddict.Abstractions;

namespace Levee.Identity;

/// <summary>
/// What a staff connection's authorization bound it to as it was granted: the grant, the resource, when its staff member
/// signed in for it, its deadline and whether it refreshes. Read the same way wherever the connection is used.
/// </summary>
internal sealed record StaffTerms(Guid Grant, string Resource, DateTimeOffset SignedIn, DateTimeOffset Deadline, bool Refreshes)
{
    public static StaffTerms? Of(ImmutableDictionary<string, JsonElement> properties) =>
        Text(properties, ThirdParty.GrantProperty) is { } grant && Guid.TryParse(grant, out var id)
        && Text(properties, ThirdParty.ResourceProperty) is { } resource
        && Seconds(properties, ThirdParty.SignedInProperty) is { } signedIn && Seconds(properties, ThirdParty.DeadlineProperty) is { } deadline
            ? new(id, resource, signedIn, deadline,
                properties.TryGetValue(ThirdParty.RefreshProperty, out var refreshes) && refreshes.ValueKind == JsonValueKind.True)
            : null;

    /// <summary>
    /// The deadline and refresh the connection holds to now: the bound ones, shortened or turned off by what the app says now,
    /// never lengthened; null where the app takes no staff connections now.
    /// </summary>
    public (DateTimeOffset Deadline, bool Refreshes)? Now(LeveeStaffConnections? connections) =>
        connections is null ? null
            : (Deadline < connections.Deadline(SignedIn) ? Deadline : connections.Deadline(SignedIn), Refreshes && connections.Lasting is not null);

    private static string? Text(ImmutableDictionary<string, JsonElement> properties, string name) =>
        properties.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static DateTimeOffset? Seconds(ImmutableDictionary<string, JsonElement> properties, string name) =>
        properties.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var at) ? DateTimeOffset.FromUnixTimeSeconds(at) : null;
}

/// <summary>
/// A staff connection's standing, as each of its tokens is used and as an operation sent through it is redeemed later: its
/// consent's row valid, its staff member's and client's, under the grant and for the resource it was granted, before its
/// deadline as the app sets it now, and that grant live.
/// </summary>
internal sealed class StaffStanding(ThirdPartyStore store, StaffUnit staff, IOpenIddictAuthorizationManager authorizations,
    IOpenIddictApplicationManager applications, LeveeIdentityOptions options, TimeProvider time) : IStaffStanding
{
    public Task<bool> HoldsAsync(string subject, StaffConsent connection, CancellationToken ct) => HoldsAsync(subject, connection, grant: true, ct);

    /// <summary>As <see cref="HoldsAsync(string, StaffConsent, CancellationToken)"/>; with no <paramref name="grant"/>, its grant is the caller's to read.</summary>
    public async Task<bool> HoldsAsync(string subject, StaffConsent connection, bool grant, CancellationToken ct)
    {
        if (!await store.ValidAsync(connection.Consent, ct) || await authorizations.FindByIdAsync(connection.Consent, ct) is not { } authorization
            || await authorizations.GetSubjectAsync(authorization, ct) != subject
            || await authorizations.GetApplicationIdAsync(authorization, ct) is not { } application
            || await applications.FindByIdAsync(application, ct) is not { } client || await applications.GetClientIdAsync(client, ct) != connection.Client
            || StaffTerms.Of(await authorizations.GetPropertiesAsync(authorization, ct)) is not { } terms
            || terms.Grant != connection.Grant || terms.Resource != connection.Resource
            || terms.Now(options.ThirdParty?.StaffConnections) is not { } now || now.Deadline <= time.GetUtcNow())
        {
            return false;
        }
        return !grant || await staff.LiveAsync(connection.Grant, subject, ct);
    }
}
