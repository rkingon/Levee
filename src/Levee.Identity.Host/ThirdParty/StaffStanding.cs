using System.Collections.Immutable;
using System.Text.Json;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;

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
/// consent's row valid, its staff member's and client's, under the grant and for the resource it was granted, before its
/// deadline as the app sets it now (an access token, within its duration too), and that grant live.
/// </summary>
/// <remarks>
/// What spends under it (an approval asked for or spent, a credential's receipt issued or redeemed) holds it to its end, taking
/// shared locks alone, in one order, its operation's unit already open: the consent's row on an identity connection admitted for
/// it (<see cref="ConsentHolds"/>), then the grant's row in the unit's own transaction, then what the path itself waits on; the
/// clock is read after the last of them. A revocation takes one row's exclusive lock, so it commits before a holder reads that
/// row (the holder is refused) or after the holder's unit ends. Each hold waits at most 5s: a revocation still holding a grant
/// as it waits on a consent a holder holds is a cycle Postgres can't see, so the holder gives up first, refused as contention.
/// </remarks>
internal sealed class StaffStanding(ThirdPartyStore store, StaffUnit staff, LeveeIdentityOptions options, TimeProvider time, ConsentHolds holds,
    CurrentOperation current, IServiceProvider services) : IStaffStanding
{
    public async Task<bool> HoldsAsync(string subject, StaffConsent connection, CancellationToken ct) =>
        await ConsentHeldAsync(subject, connection, current.Context?.SentBy, ct)
        && services.GetService<IStaffStore>() is { } grants && await grants.HoldAsync(connection.Grant, subject, ct) && Still(subject, connection);

    public bool Still(string subject, StaffConsent connection) =>
        holds.Kept(connection.Consent) is { } row && Stands(row, subject, connection, issued: null);

    /// <summary>
    /// The connection's consent held as <see cref="ConsentHolds"/> holds it, for the call <paramref name="sender"/> sent (null for
    /// none), and its row the connection's; its clock not yet read.
    /// </summary>
    public async Task<bool> ConsentHeldAsync(string subject, StaffConsent connection, OperationContext? sender, CancellationToken ct) =>
        await holds.HoldAsync(connection.Consent, sender, ct) is { } row && Matches(row, subject, connection);

    /// <summary>As each of its tokens is used: an access token <paramref name="issued"/> then, held to the duration the connection holds now too.</summary>
    public async Task<bool> StandsAsync(string subject, StaffConsent connection, DateTimeOffset? issued, CancellationToken ct) =>
        await store.ConsentAsync(connection.Consent, ct) is { } row && Stands(row, subject, connection, issued)
        && await staff.LiveAsync(connection.Grant, subject, ct);

    private static bool Matches(ConsentRow row, string subject, StaffConsent connection) =>
        row.Subject == subject && row.Client == connection.Client
        && StaffTerms.Of(row.Properties) is { } terms && terms.Grant == connection.Grant && terms.Resource == connection.Resource;

    private bool Stands(ConsentRow row, string subject, StaffConsent connection, DateTimeOffset? issued) =>
        Matches(row, subject, connection) && StaffTerms.Of(row.Properties)!.Now(options.ThirdParty?.StaffConnections) is { } now
        && now.Deadline > time.GetUtcNow() && !(issued is { } at && at + now.Duration <= time.GetUtcNow());
}

/// <summary>
/// The consents of staff connections a call spends under, each held valid until the call's scope ends, after its unit has
/// committed or rolled back: a revocation of one then commits before the call reads it, and the call is refused, or waits for
/// the call's write, never between. A call its handler sends under a consent the handler's call holds takes a lease on that
/// hold rather than one of its own: the identity store's connection, and the admission that came with it, are kept until the
/// sender and every lease have ended. One holding another consent under a sender that holds any takes an admission only if
/// one is free now: what its senders hold, they can't give back while it waits.
/// </summary>
internal sealed class ConsentHolds(ThirdPartyStore store, CurrentOperation current) : IAsyncDisposable, IDisposable
{
    // Each call's holds, found by the calls its handler sends; gone with the call.
    private static readonly ConditionalWeakTable<OperationContext, ConsentHolds> Calls = [];

    private readonly Dictionary<string, ThirdPartyStore.HeldConsent> _held = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private bool _ended;

    /// <summary>The consent's row as <paramref name="context"/>, or a call that sent it, holds it now; null where none does.</summary>
    public static ConsentRow? HeldBy(OperationContext? context, string consent)
    {
        for (var call = context; call is not null; call = call.SentBy)
        {
            if (Calls.TryGetValue(call, out var holds) && holds.Kept(consent) is { } row)
            {
                return row;
            }
        }
        return null;
    }

    /// <summary>
    /// The consent as it's held valid until this call's end, for the call <paramref name="sender"/> sent (null for none); null
    /// where it isn't valid, and nothing is held.
    /// </summary>
    public async Task<ConsentRow?> HoldAsync(string consent, OperationContext? sender, CancellationToken ct)
    {
        if (Kept(consent) is { } mine)
        {
            return mine;
        }
        var underHold = false;
        for (var above = sender; above is not null; above = above.SentBy)
        {
            if (Calls.TryGetValue(above, out var holds))
            {
                if (holds.Lend(consent) is { } lent)
                {
                    return await KeepAsync(consent, lent);
                }
                underHold |= holds.Holding;
            }
        }
        return await store.HoldValidAsync(consent, underHold, ct) is { } held ? await KeepAsync(consent, held) : null;
    }

    /// <summary>The consent's row as this call holds it now; null where it holds none.</summary>
    public ConsentRow? Kept(string consent)
    {
        // Ended, it holds nothing: a task its call left running takes a hold of its own.
        lock (_lock)
        {
            return !_ended && _held.TryGetValue(consent, out var held) ? held.Row : null;
        }
    }

    private bool Holding
    {
        get
        {
            lock (_lock)
            {
                return !_ended && _held.Count > 0;
            }
        }
    }

    // A lease on this call's hold of the consent, taken as it's found, so it outlasts this call's end.
    private ThirdPartyStore.HeldConsent? Lend(string consent)
    {
        lock (_lock)
        {
            return !_ended && _held.TryGetValue(consent, out var held) && held.TryLease() ? held : null;
        }
    }

    private async Task<ConsentRow?> KeepAsync(string consent, ThirdPartyStore.HeldConsent held)
    {
        ConsentRow? kept = null;
        lock (_lock)
        {
            if (!_ended && _held.TryAdd(consent, held))
            {
                if (current.Context is { } context)
                {
                    Calls.AddOrUpdate(context, this);
                }
                return held.Row;
            }
            if (!_ended)
            {
                kept = _held[consent].Row;
            }
        }
        // Held twice at once by one call, or after it ended: the one taken here isn't kept.
        await held.DisposeAsync();
        return kept;
    }

    public async ValueTask DisposeAsync()
    {
        List<ThirdPartyStore.HeldConsent> held;
        lock (_lock)
        {
            _ended = true;
            held = [.. _held.Values];
            _held.Clear();
        }
        foreach (var each in held)
        {
            await each.DisposeAsync();
        }
    }

    // A scope ended without awaiting: the same release.
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
}
