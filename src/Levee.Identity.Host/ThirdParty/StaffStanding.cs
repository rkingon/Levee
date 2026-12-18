using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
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
/// A staff connection's standing, as each of its tokens is used and as an operation sent through it is spent under later: its
/// consent valid, its staff member's and client's, under the grant and for the resource it was granted, before its deadline as
/// the app sets it now (an access token, within its duration too), and that grant live.
/// </summary>
/// <remarks>
/// What spends under it (an approval asked for or spent, a credential's receipt issued or redeemed) holds it in its own
/// transaction to its commit: the connection's row (<see cref="PostgresStaffConnections"/>), then its grant's, for share, and the
/// clock read after whatever the call waits on last. Every revocation Levee makes of its consent ends the row first, so it
/// commits before a holder reads it, or after the holder's write, and Postgres sees every wait between them.
/// </remarks>
internal sealed class StaffStanding(ThirdPartyStore store, StaffUnit staff, LeveeIdentityOptions options, TimeProvider time, IServiceProvider services)
    : IStaffStanding
{
    // What this call holds, by consent, as it was read under its hold.
    private readonly Dictionary<(string Consent, string Subject), StaffTerms> _held = [];
    private readonly Lock _lock = new();

    public async Task<bool> HoldsAsync(string subject, StaffConsent connection, CancellationToken ct)
    {
        if (services.GetService<PostgresStaffConnections>() is not { } connections || await connections.HoldAsync(connection.Consent, subject, ct) is not { } held
            || held.Client != connection.Client || held.Grant != connection.Grant || held.Resource != connection.Resource
            // A 0.18.0 Host revokes the consent's authorization without ending the row: still a refusal here, read after the hold.
            || await store.ConsentAsync(connection.Consent, ct) is not { } consent || consent.Subject != subject || consent.Client != connection.Client)
        {
            return false;
        }
        lock (_lock)
        {
            _held[(connection.Consent, subject)] = new StaffTerms(held.Grant, held.Resource, held.SignedIn, held.Deadline, TimeSpan.FromSeconds(held.DurationSeconds),
                held.Refreshes);
        }
        return Still(subject, connection);
    }

    public bool Still(string subject, StaffConsent connection)
    {
        StaffTerms? terms;
        lock (_lock)
        {
            terms = _held.GetValueOrDefault((connection.Consent, subject));
        }
        return terms?.Now(options.ThirdParty?.StaffConnections) is { } now && now.Deadline > time.GetUtcNow();
    }

    /// <summary>As each of its tokens is used: an access token <paramref name="issued"/> then, held to the duration the connection holds now too.</summary>
    public async Task<bool> StandsAsync(string subject, StaffConsent connection, DateTimeOffset? issued, CancellationToken ct) =>
        // Its clock read after both reads: either may wait.
        await store.ConsentAsync(connection.Consent, ct) is { } row && await staff.LiveAsync(connection.Consent, subject, connection.Grant, ct)
        && Stands(row, subject, connection, issued);

    private bool Stands(ConsentRow row, string subject, StaffConsent connection, DateTimeOffset? issued) =>
        row.Subject == subject && row.Client == connection.Client
        && StaffTerms.Of(row.Properties) is { } terms && terms.Grant == connection.Grant && terms.Resource == connection.Resource
        && terms.Now(options.ThirdParty?.StaffConnections) is { } now && now.Deadline > time.GetUtcNow()
        && !(issued is { } at && at + now.Duration <= time.GetUtcNow());
}

/// <summary>
/// A staff connection's row ended (<see cref="PostgresStaffConnections.EndAsync"/>), committed in Levee's staff unit, before
/// anything revokes its consent's authorization: what every revocation Levee makes of a consent asks first, so a call spending
/// under it commits before or after, never between. A consent that isn't a staff connection's has none.
/// </summary>
internal sealed class StaffConnectionEnds(Dispatcher dispatcher, IOpenIddictAuthorizationManager authorizations)
{
    private static readonly SystemPrincipal Matcher = new(StaffText.Matcher);

    /// <summary>
    /// Ended, waiting for the calls holding it at most <paramref name="wait"/> (null: as long as they run); false where that
    /// wait ran out, and nothing ended.
    /// </summary>
    public async Task<bool> EndAsync(object authorization, TimeSpan? wait, CancellationToken ct)
    {
        if (!(await authorizations.GetPropertiesAsync(authorization, ct)).ContainsKey(ThirdParty.GrantProperty)
            || await authorizations.GetIdAsync(authorization, ct) is not { } id)
        {
            return true;
        }
        try
        {
            await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), Matcher, "a staff connection's end",
                (unit, token) => unit.GetRequiredService<PostgresStaffConnections>().EndAsync(id, wait, token), ct);
            return true;
        }
        catch (Exception e) when (wait is not null && LockWaitRanOut(e))
        {
            return false;
        }
    }

    /// <summary>Each staff connection made through <paramref name="clientId"/> ended, as the client is forgotten.</summary>
    public Task EndAllAsync(string clientId, CancellationToken ct) =>
        dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), Matcher, "a client's staff connections' end",
            (unit, token) => unit.GetService<PostgresStaffConnections>() is { } connections ? connections.EndClientAsync(clientId, token) : Task.FromResult(0), ct);

    private static bool LockWaitRanOut(Exception e)
    {
        for (var each = e; each is not null; each = each.InnerException)
        {
            if (each is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.LockNotAvailable })
            {
                return true;
            }
        }
        return false;
    }
}
