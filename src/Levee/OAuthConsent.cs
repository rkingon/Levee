namespace Levee;

/// <summary>
/// What beginning a user's consent at a vendor answers (<c>AuthorizationCode&lt;TClient&gt;.BeginAsync</c>): where the browser
/// goes, the <see cref="State"/> it comes back with, the scope the callback's operation is sent in, and when the attempt
/// ends. The attempt and its PKCE verifier stay in Levee's store; the begin <c>MapLeveeConsent</c> maps binds the browser to it.
/// </summary>
/// <param name="Authorize">The vendor's authorization request, made by Levee: its client, redirect URI, scope, state and PKCE challenge.</param>
/// <param name="State">The attempt's <c>state</c>, which the vendor sends back to the callback.</param>
/// <param name="Callback">The redirect URI the vendor sends the browser back to, as the request names it: the callback <c>MapLeveeConsent</c> maps, which the begin holds it to.</param>
/// <param name="Scope">The scope the attempt was begun in, which its finish is sent in.</param>
/// <param name="Until">When the attempt ends, finished or not.</param>
public sealed record OAuthConsentRequest([property: Secret] Uri Authorize, [property: Secret] string State, Uri Callback, string Scope, DateTimeOffset Until)
{
    /// <summary>
    /// The holder a person's consent was begun for (<see cref="Holders.Consent"/>), which its finish is sent for; null for any
    /// other consent. Left out of its JSON where null, as a client before it reads it.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Holder { get; init; }

    public override string ToString() => $"a consent to {Callback.GetLeftPart(UriPartial.Path)} in '{Scope}' until {Until:O}";
}

/// <summary>
/// The vendor's answer at a consent's callback, as the mapping that checked it hands it on (<c>MapLeveeConsent</c>): the
/// attempt, by its <see cref="State"/> in its <see cref="Scope"/>, and the code. The callback's operation carries it whole to
/// <c>AuthorizationCode&lt;TClient&gt;.FinishAsync</c>, made by the mapping alone (LEVEE252).
/// </summary>
/// <param name="Scope">The scope the attempt was begun in: the callback's operation's scope key.</param>
/// <param name="State">The attempt's <c>state</c>, as the vendor sent it back.</param>
/// <param name="Code">The authorization code, spent once by Levee.</param>
public sealed record OAuthConsentCallback(string Scope, [property: Secret] string State, [property: Secret] string Code)
{
    /// <summary>
    /// The holder the consent was begun for (<see cref="Holders.Consent"/>): the finish's <see cref="IHeldOperation.HolderKey"/>;
    /// null for any other consent. Left out of its JSON where null, as a Host before it reads it.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Holder { get; init; }

    public override string ToString() => $"a consent's callback in '{Scope}'";
}

/// <summary>
/// Which consent of a connection's grant is the one that stands: the grant's own count, which grows with each consent and
/// each disconnect and never comes back (<see cref="Value"/>), of that very grant (its provider, its row, and the grant as
/// <c>OAuthGrant.New()</c> made it, so one made again on the same row counts apart). An app that keeps something per consent
/// (the vendor account a consent reached) keeps it under its text (<see cref="ToString"/>, read back by <see cref="Parse"/>).
/// A disconnect, or the row retired, moves the count on with no consent under it. Sent with
/// <c>ProviderCredential.Granted(grant, generation)</c>, a send goes only under that very consent.
/// </summary>
public readonly record struct ConsentGeneration
{
    internal ConsentGeneration(string owner, Guid row, Guid grant, long value) => (Owner, Row, Grant, Value) = (owner, row, grant, value);

    /// <summary>The grant's count: 0 for a grant never consented to.</summary>
    public long Value { get; }

    /// <summary>The provider whose grant it is: the one registered with its users' grants.</summary>
    internal string Owner { get; }

    internal Guid Row { get; }

    internal Guid Grant { get; }

    internal static ConsentGeneration Of(OAuthGrantKey key, long value) => new(key.Provider, key.Row.Key, key.Row.Grant, value);

    /// <summary>Whether it's a generation of <paramref name="key"/>'s grant.</summary>
    internal bool Of(OAuthGrantKey key, string owner) => Owner == owner && Row == key.Row.Key && Grant == key.Row.Grant;

    /// <summary>Its text, which <see cref="Parse"/> reads back: what an app keeps of it.</summary>
    public override string ToString() => $"{Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}:{Row:N}:{Grant:N}:{Owner}";

    /// <summary>A generation as <see cref="ToString"/> wrote it.</summary>
    public static ConsentGeneration Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var parts = text.Split(':', 4);
        return parts.Length == 4 && long.TryParse(parts[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value)
            && Guid.TryParseExact(parts[1], "N", out var row) && Guid.TryParseExact(parts[2], "N", out var grant) && parts[3].Length > 0
            ? new ConsentGeneration(parts[3], row, grant, value)
            : throw new FormatException("A consent's generation is read back from the text ConsentGeneration.ToString() wrote.");
    }
}

/// <summary>
/// A consent exchanged and waiting for the app's decision (<c>AuthorizationCode&lt;TClient&gt;.FinishPendingAsync</c>): its
/// tokens are kept beside the consent that stands, which goes on being sent until the app confirms this one in its own write
/// (<c>ConfirmAsync</c>), and nothing is sent under this one but its reads of who consented, each once
/// (<c>ProviderCredential.Pending</c>). Rejected (<c>RejectAsync</c>), superseded by a newer consent, disconnected, or left
/// past its attempt's lifetime, it's forgotten. Good in the operation that finished it alone.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Its gate is waited on asynchronously alone, so it never makes the wait handle that disposing frees.")]
public sealed class PendingConsent
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<(string Provider, string Action)> _read = [];

    internal PendingConsent(OAuthGrantKey key, long turn, object unit, IReadOnlyList<string> scopes)
    {
        Key = key;
        Turn = turn;
        Unit = unit;
        Scopes = scopes;
    }

    /// <summary>The key of the connection's row it's for: the app's own id for it, as the row's one-UUID key column holds it.</summary>
    public Guid Connection => Key.Row.Key;

    /// <summary>The generation it becomes once confirmed: <c>ConfirmAsync</c> answers it too.</summary>
    public ConsentGeneration Generation => ConsentGeneration.Of(Key, Turn);

    /// <summary>The scopes the vendor said it granted (its token answer's <c>scope</c>), in its order; none where it named none.</summary>
    public IReadOnlyList<string> Scopes { get; }

    internal OAuthGrantKey Key { get; }

    internal long Turn { get; }

    /// <summary>The unit of work of the operation that finished it: it's read, confirmed and rejected only there.</summary>
    internal object Unit { get; }

    internal PendingState State { get; set; }

    /// <summary>Whether <paramref name="action"/> of <paramref name="provider"/> may still read who consented, taking its one read. Inside the gate.</summary>
    internal bool Reads(string provider, string action) => _read.Add((provider, action));

    /// <summary>
    /// Taken before any store call of its read, confirm or reject, and held to its end: one of them at a time, so a decision never
    /// overtakes a read already on its way to the wire.
    /// </summary>
    internal async Task<IDisposable> EnterAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        return new Exit(_gate);
    }

    public override string ToString() => $"[pending consent for {Key.Row.Connection} at {Turn}]";

    private sealed class Exit(SemaphoreSlim gate) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
            {
                gate.Release();
            }
        }
    }
}

/// <summary>Where a pending consent is: waiting, its reads of who consented each taken once, then decided once.</summary>
internal enum PendingState
{
    Pending,
    Confirmed,
    Rejected,
}
