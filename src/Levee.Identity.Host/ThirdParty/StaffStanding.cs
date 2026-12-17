using System.Collections.Immutable;
using System.Text.Json;
using OpenIddict.Abstractions;

namespace Levee.Identity;

/// <summary>
/// What a staff connection's authorization bound it to as it was granted: the grant, the resource, when its staff member
/// signed in for it, its deadline, how long each of its access tokens lasts and whether it refreshes. Read the same way
/// wherever the connection is used.
/// </summary>
internal sealed record StaffTerms(Guid Grant, string Resource, DateTimeOffset SignedIn, DateTimeOffset Deadline, TimeSpan Duration, bool Refreshes)
{
    /// <summary>The terms a connection signed in at <paramref name="signedIn"/> is granted under what the app sets now.</summary>
    public static StaffTerms Granted(Guid grant, string resource, DateTimeOffset signedIn, LeveeStaffConnections connections) =>
        new(grant, resource, signedIn, connections.Deadline(signedIn), connections.Duration, connections.Lasting is not null);

    public static StaffTerms? Of(ImmutableDictionary<string, JsonElement> properties) =>
        Text(properties, ThirdParty.GrantProperty) is { } grant && Guid.TryParse(grant, out var id)
        && Text(properties, ThirdParty.ResourceProperty) is { } resource
        && Seconds(properties, ThirdParty.SignedInProperty) is { } signedIn && Seconds(properties, ThirdParty.DeadlineProperty) is { } deadline
        && properties.TryGetValue(ThirdParty.DurationProperty, out var duration) && duration.ValueKind == JsonValueKind.Number
        && duration.TryGetInt64(out var seconds) && seconds > 0
            ? new(id, resource, signedIn, deadline, TimeSpan.FromSeconds(seconds),
                properties.TryGetValue(ThirdParty.RefreshProperty, out var refreshes) && refreshes.ValueKind == JsonValueKind.True)
            : null;

    /// <summary>The authorization's properties these terms are kept as.</summary>
    public IEnumerable<KeyValuePair<string, JsonElement>> Properties() =>
    [
        new(ThirdParty.GrantProperty, JsonSerializer.SerializeToElement(Grant.ToString())),
        new(ThirdParty.ResourceProperty, JsonSerializer.SerializeToElement(Resource)),
        new(ThirdParty.SignedInProperty, JsonSerializer.SerializeToElement(SignedIn.ToUnixTimeSeconds())),
        new(ThirdParty.DeadlineProperty, JsonSerializer.SerializeToElement(Deadline.ToUnixTimeSeconds())),
        new(ThirdParty.DurationProperty, JsonSerializer.SerializeToElement((long)Duration.TotalSeconds)),
        new(ThirdParty.RefreshProperty, JsonSerializer.SerializeToElement(Refreshes)),
    ];

    /// <summary>
    /// The terms the connection holds to now: the bound ones, shortened or turned off by what the app says now, never
    /// lengthened; null where the app takes no staff connections now.
    /// </summary>
    public StaffTerms? Now(LeveeStaffConnections? connections) =>
        connections is null ? null
            : this with
            {
                Deadline = Deadline < connections.Deadline(SignedIn) ? Deadline : connections.Deadline(SignedIn),
                Duration = Duration < connections.Duration ? Duration : connections.Duration,
                Refreshes = Refreshes && connections.Lasting is not null,
            };

    private static string? Text(ImmutableDictionary<string, JsonElement> properties, string name) =>
        properties.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static DateTimeOffset? Seconds(ImmutableDictionary<string, JsonElement> properties, string name) =>
        properties.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var at) ? DateTimeOffset.FromUnixTimeSeconds(at) : null;
}

/// <summary>
/// A staff connection's standing, as each of its tokens is used and as an operation sent through it is redeemed later: its
/// consent's row valid, its staff member's and client's, under the grant and for the resource it was granted, before its
/// deadline as the app sets it now (an access token, within its duration too), and that grant live.
/// </summary>
internal sealed class StaffStanding(ThirdPartyStore store, StaffUnit staff, IOpenIddictAuthorizationManager authorizations,
    IOpenIddictApplicationManager applications, LeveeIdentityOptions options, TimeProvider time, ConsentHolds holds) : IStaffStanding
{
    /// <summary>
    /// As <see cref="HoldsAsync(string, StaffConsent, bool, DateTimeOffset?, CancellationToken)"/>, its consent held valid for the
    /// rest of the asking call (<see cref="ConsentHolds"/>): what's spent under it commits before a revocation of it does.
    /// </summary>
    public async Task<bool> HoldsAsync(string subject, StaffConsent connection, CancellationToken ct) =>
        await holds.HoldAsync(connection.Consent, ct) && await HoldsAsync(subject, connection, grant: true, issued: null, ct);

    /// <summary>
    /// As <see cref="HoldsAsync(string, StaffConsent, CancellationToken)"/>; with no <paramref name="grant"/>, its grant is the
    /// caller's to read; an access token <paramref name="issued"/> then, held to the duration the connection holds now too.
    /// </summary>
    public async Task<bool> HoldsAsync(string subject, StaffConsent connection, bool grant, DateTimeOffset? issued, CancellationToken ct)
    {
        if (!await store.ValidAsync(connection.Consent, ct) || await authorizations.FindByIdAsync(connection.Consent, ct) is not { } authorization
            || await authorizations.GetSubjectAsync(authorization, ct) != subject
            || await authorizations.GetApplicationIdAsync(authorization, ct) is not { } application
            || await applications.FindByIdAsync(application, ct) is not { } client || await applications.GetClientIdAsync(client, ct) != connection.Client
            || StaffTerms.Of(await authorizations.GetPropertiesAsync(authorization, ct)) is not { } terms
            || terms.Grant != connection.Grant || terms.Resource != connection.Resource
            || terms.Now(options.ThirdParty?.StaffConnections) is not { } now || now.Deadline <= time.GetUtcNow()
            || issued is { } at && at + now.Duration <= time.GetUtcNow())
        {
            return false;
        }
        return !grant || await staff.LiveAsync(connection.Grant, subject, ct);
    }
}

/// <summary>
/// The consents of staff connections a call spends under (an approval, a credential's receipt), each held valid until the call's
/// scope ends, after its unit has committed or rolled back: a revocation of one then commits before the call reads it, and the call
/// is refused, or waits for the call's write, never between the two.
/// </summary>
internal sealed class ConsentHolds(ThirdPartyStore store) : IAsyncDisposable, IDisposable
{
    private readonly List<IAsyncDisposable> _held = [];

    /// <summary>Whether <paramref name="consent"/> is valid now, held so until this call's end; false where it isn't, and nothing is held.</summary>
    public async Task<bool> HoldAsync(string consent, CancellationToken ct)
    {
        if (await store.HoldValidAsync(consent, ct) is not { } held)
        {
            return false;
        }
        _held.Add(held);
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var held in _held)
        {
            await held.DisposeAsync();
        }
        _held.Clear();
    }

    // A scope ended without awaiting: the same release.
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
}
