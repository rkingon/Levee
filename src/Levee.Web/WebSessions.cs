using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Levee.Web;

/// <summary>
/// Where a web keeps its browsers' sessions, which every replica of it shares: a record per key, replaced only over the
/// version the web read, so a response a browser receives late can't put back what a later one replaced. A web whose
/// identity provider is Levee.Identity keeps them there with nothing registered; a web over another provider registers
/// one of its own (<c>services.AddSingleton&lt;IWebSessionStore, YourStore&gt;()</c>) over anything with an atomic
/// compare-and-swap its replicas share. Levee seals what it keeps: the store never reads a session.
/// </summary>
[Brief("Signing people in, in production (a password, a passkey, an external login)",
    Shape = "Over a provider other than Levee.Identity, builder.Services.AddSingleton<IWebSessionStore, YourStore>() beside AddLeveeSignIn: ReadAsync(key) and WriteAsync(key, expected, record), the write kept only over the version read, atomically, in anything every replica of the web shares (a Redis WATCH or script, a SQL row version), and RevokingAsync() listing the unexpired keys whose latest record says Revoking; AddLeveeSignIn(builder.Configuration, o => o.ProviderRevokesRotatedTokens = true) once the provider's revocation endpoint ends what a token rotated into (or it never rotates); a web over Levee.Identity registers none.",
    Index = "`IWebSessionStore` for a web over another provider",
    Doc = "docs/web.md#In production")]
public interface IWebSessionStore
{
    /// <summary>
    /// The record kept under <paramref name="key"/>, or null for none: every write acknowledged before the read is seen, and a
    /// record past its <see cref="WebSessionRecord.Expires"/> is none. A store that can't answer throws.
    /// </summary>
    Task<WebSessionRecord?> ReadAsync(string key, CancellationToken ct);

    /// <summary>
    /// Keeps <paramref name="record"/> under <paramref name="key"/> only while the record kept there is still the version
    /// <paramref name="expected"/> (null: none is kept, or it expired), atomically: false when another write came first. A store
    /// that can't answer throws, whether or not it kept the record.
    /// </summary>
    Task<bool> WriteAsync(string key, string? expected, WebSessionRecord record, CancellationToken ct);

    /// <summary>
    /// The keys of the records whose latest write is <see cref="WebSessionRecord.Revoking"/>, unexpired: tokens the provider hasn't
    /// acknowledged revoking, or a refresh claimed and not yet published, which every replica asks about again, whether or not the
    /// browser comes back. A store that can't answer throws.
    /// </summary>
    Task<IReadOnlyList<string>> RevokingAsync(CancellationToken ct);
}

/// <summary>
/// A browser's session as a store keeps it: the version the web chose for it, its sealed state, when it can be dropped, and
/// whether it holds tokens still to revoke, or a refresh's claim (<see cref="IWebSessionStore.RevokingAsync"/>).
/// </summary>
public sealed record WebSessionRecord(string Version, ReadOnlyMemory<byte> State, DateTimeOffset Expires, bool Revoking = false);

/// <summary>A browser's session, kept in the store under its credential's id, sealed whole.</summary>
internal sealed record SessionState
{
    /// <summary>Changes as the session begins, ends or moves, never as it's renewed: what a transition is conditional on.</summary>
    public required string Epoch { get; init; }

    public required DateTimeOffset BegunAt { get; init; }

    /// <summary>When the session ends, however it's renewed: the record is kept a day past it.</summary>
    public required DateTimeOffset Ends { get; init; }

    /// <summary>The ticket the browser is signed in as; none once it ended or moved.</summary>
    public byte[]? Ticket { get; init; }

    /// <summary>Why there's no ticket: <see cref="WebSessions.SignedOut"/> or <see cref="WebSessions.EndedHere"/>.</summary>
    public string? Ended { get; init; }

    /// <summary>When it ended: a request sent under it until <see cref="WebSessions.EndedFor"/> after is answered as ended.</summary>
    public DateTimeOffset? EndedAt { get; init; }

    /// <summary>The refresh token's generation: each refresh publishes the next over this one.</summary>
    public long Generation { get; init; }

    /// <summary>A refresh in flight at a provider that may not answer the same refresh token twice alike, and until when.</summary>
    public RefreshClaim? Refreshing { get; init; }

    /// <summary>A refresh whose answer never came back from such a provider: its refresh token isn't presented again.</summary>
    public bool Uncertain { get; init; }

    /// <summary>The generation whose refresh the provider refused: every request on it is answered as that refusal.</summary>
    public long? Refused { get; init; }

    /// <summary>
    /// The generation the browser's own sign-out cleared, kept through any move after: a refresh of it still in flight then
    /// revokes the successor it was answered, which nothing holds.
    /// </summary>
    public long? SignedOutGeneration { get; init; }

    /// <summary>
    /// The refresh tokens a sign-out cleared that the provider hasn't yet acknowledged revoked: kept with the end that cleared
    /// them, so a request that stopped as it ended loses none, asked again as the browser presents this credential, and carried
    /// to the one a sign-in or a guest's reservation moves it on to.
    /// </summary>
    public IReadOnlyList<string>? Unrevoked { get; init; }

    /// <summary>
    /// The credential a sign-in on this browser moved the session to, or a sign-in after it took over from (forfeited): this
    /// one reads as no one from then.
    /// </summary>
    public string? MovedTo { get; init; }

    /// <summary>When <see cref="MovedTo"/>'s session began: a sign-in from this credential after it moved begins after that.</summary>
    public DateTimeOffset? Successor { get; init; }

    /// <summary>How many recoveries from this credential, after it moved, have gone on: each counts the one before it.</summary>
    public long Recoveries { get; init; }

    /// <summary>
    /// Which of its predecessor's recoveries took this credential over (<see cref="Recoveries"/> as that one counted it): only
    /// a later recovery follows it to what that one wrote, never an earlier one paused meanwhile.
    /// </summary>
    public long? ForfeitedBy { get; init; }

    /// <summary>The credential the recovery that took this one over (<see cref="ForfeitedBy"/>) moved on from: counts compare within it alone.</summary>
    public string? ForfeitedFrom { get; init; }

    /// <summary>
    /// The browser has presented this credential: it holds it, so no sign-in from its predecessor may take over from it. A
    /// credential never presented may be (its answer lost, or still on its way when the browser started over).
    /// </summary>
    public bool Seen { get; init; }

    /// <summary>When the browser first presented it: a form rendered after that, sent with none, is a browser that lost it.</summary>
    public DateTimeOffset? SeenAt { get; init; }

    /// <summary>
    /// A credential reserved for the guest a browser holding a non-live one starts: no one's until a guest start presenting it
    /// writes its guest here, so the guest's first write is under a credential the browser held before it.
    /// </summary>
    public Reservation? Reserved { get; init; }

    /// <summary>A sign-in carrying this session's guest, still to be answered.</summary>
    public MergeReference? Reference { get; init; }

    /// <summary>The write that made this state, so a write whose answer was lost knows it landed.</summary>
    public string? Write { get; init; }
}

internal sealed record RefreshClaim(string By, DateTimeOffset Until);

/// <summary>
/// A refresh's answer this replica holds and the store hasn't taken yet (<see cref="LeveeSignIn.PublishAsync"/>): the session's
/// next ticket over <see cref="Generation"/>, and the refresh token it rotated to, which may be the only copy of a live one.
/// </summary>
internal sealed record Successor(Credential Credential, long Generation, string Refresh, string Next, byte[] Ticket)
{
    public string Key => Credential.Key + "\n" + Generation.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// What a reservation is conditional on: the credential it was reserved from at the epoch it read, and, where that one had
/// moved, the successor it observed, which its guest takes over from while the browser has never presented it.
/// </summary>
internal sealed record Reservation(string From, string? FromEpoch, string? Forfeits);

/// <summary>A sign-in carrying a guest, answered by <see cref="Until"/> at the latest, however often it's tried again.</summary>
internal sealed record MergeReference(string Guest, string Session, string Transfer, DateTimeOffset Until);

/// <summary>A credential cookie the browser sent: its id (the store's key is its hash), and when its session began.</summary>
internal sealed record Credential(string Id, string Cookie, DateTimeOffset BegunAt)
{
    public string Key => Base64UrlEncoder.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(Id)));
}

internal enum SessionStatus
{
    /// <summary>No session cookie at all.</summary>
    None,

    /// <summary>Signed in, its ticket in the store.</summary>
    Live,

    /// <summary>Signed out, or moved to a credential this browser doesn't hold (yet): no one, nothing to end.</summary>
    NoOne,

    /// <summary>A credential whose session is gone (swept, its key ring lost): answered as ended.</summary>
    Ended,

    /// <summary>The store couldn't answer: refused, the credential kept.</summary>
    Unavailable,

    /// <summary>A test's session (<c>LeveeWebSession</c>), whole in its cookie: read as it is, never kept.</summary>
    SelfContained,
}

/// <summary>What this request's browser sent and what the store holds for it, read once.</summary>
internal sealed class BrowserSession
{
    public SessionStatus Status { get; set; }

    public Credential? Selected { get; set; }

    public WebSessionRecord? Record { get; set; }

    public SessionState? State { get; set; }

    /// <summary>The session's ticket, opened: a live one's, or the self-contained cookie's.</summary>
    public AuthenticationTicket? Ticket { get; set; }

    /// <summary>The latest reservation the browser sent and nothing has used yet, its record as read: a guest start's to use.</summary>
    public (Credential Credential, WebSessionRecord Record, SessionState State)? Reservation { get; set; }

    /// <summary>Every unused reservation the browser sent, the latest first: a sign-out's to retire.</summary>
    public List<(Credential Credential, WebSessionRecord Record, SessionState State)> Reservations { get; } = [];

    /// <summary>The credentials the browser sent below the one selected, unread: a sign-out reads them for reservations too.</summary>
    public List<Credential> Older { get; } = [];
}

/// <summary>
/// The browser's session kept in the store, behind a credential cookie of its own per session
/// (<c>.Levee.Session.&lt;app&gt;.&lt;label&gt;</c>, a checkout after the app in Development). Only a sign-in, or a guest's reservation, writes a credential cookie,
/// a new one each time, so no response can write over another's; the browser's session is the latest-begun of those it sends.
/// Everything else (a renewal, a sign-out, the guard's end, the guest-merge reference) changes the store's record only,
/// conditional on what the request read: an end writes no cookie but the reservation it hands the browser for its next guest.
/// </summary>
internal sealed partial class WebSessions(IWebSessionStore store, IDataProtectionProvider protection, TimeProvider time,
    IOptionsMonitor<CookieAuthenticationOptions> cookies, IHostEnvironment environment, ILogger<WebSessions> log)
{
    public const string SignedOut = "signed_out";

    public const string EndedHere = "ended";

    /// <summary>A test's ticket, whole in the web's sign-in cookie, read as it is.</summary>
    public const string SelfContainedItem = "levee.self_contained";

    /// <summary>
    /// How long after a session ends here a request carrying its credential is answered as ended rather than as no one: long
    /// enough for the requests sent under it as it ended, never so long the browser can't go on as no one.
    /// </summary>
    public static readonly TimeSpan EndedFor = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How far after the session it moves on from a sign-in begins, at least: two ticks, so one begun from that session's
    /// stale credential, a tick after it, never outranks it.
    /// </summary>
    private const long Moved = 2;

    /// <summary>How long a refresh at a provider that doesn't answer a refresh token twice alike waits for the provider at most.</summary>
    public static readonly TimeSpan ClaimFor = TimeSpan.FromSeconds(10);

    private static readonly object Key = new();

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly IDataProtector _state = protection.CreateProtector("Levee.Web.Session");

    private readonly IDataProtector _credentials = protection.CreateProtector("Levee.Web.Session.Credential");

    private readonly IDataProtector _keys = protection.CreateProtector("Levee.Web.Session.GuestKey");

    /// <summary>Set on a request about to sign in a guest: the credential its session begins under, which its form's key names.</summary>
    internal static readonly object BeginsUnder = new();

    /// <summary>A key claimed and still unanswered this long is one whose try died with it: claimed again, for the same credential.</summary>
    private static readonly TimeSpan KeyClaimFor = TimeSpan.FromMinutes(2);

    /// <summary>
    /// How long a reservation made for another request's browser holds off any other over the same session: past its answer's
    /// way to the browser, which presents it from then. One whose answer was lost is retired past that, and reserved afresh.
    /// </summary>
    internal static readonly TimeSpan ReservedFor = TimeSpan.FromSeconds(30);

    /// <summary>How far apart two replicas' clocks may be: a form's render and its guest's first presentation are read across them.</summary>
    internal static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(30);

    /// <summary>Levee.Identity answers a refresh token presented again for a session the same, so any replica may ask with it.</summary>
    public bool Idempotent => store is IdentitySessionStore;

    /// <summary>Whether a write that signs a session out ends its sign-in at the provider with it (Levee.Identity's store).</summary>
    public bool EndsWithWrite => store is IdentitySessionStore;

    public static WebSessions Of(HttpContext http) => http.RequestServices.GetRequiredService<WebSessions>();

    /// <summary>
    /// Successors whose publication the store didn't answer, by <see cref="Successor.Key"/>: kept until it does, asked again by
    /// <see cref="PendingRevocations"/>. A replica that stops loses them; over Levee.Identity's store any replica asks again for the same.
    /// </summary>
    internal System.Collections.Concurrent.ConcurrentDictionary<string, Successor> Unpublished { get; } = new(StringComparer.Ordinal);

    /// <summary>The credentials whose sign-out's refresh tokens a request is revoking beside it now.</summary>
    internal System.Collections.Concurrent.ConcurrentDictionary<string, byte> Revoking { get; } = new(StringComparer.Ordinal);

    private CookieAuthenticationOptions Options => cookies.Get(CookieAuthenticationDefaults.AuthenticationScheme);

    private string Prefix => field ??= LeveeCookies.Name(LeveeCookies.Session, environment) + ".";

    /// <summary>Whether the request sent any session cookie, a credential or a test's whole one.</summary>
    public bool Presents(HttpRequest request) =>
        request.Cookies.Keys.Any(IsCredential) || Options.Cookie.Name is { } whole && request.Cookies.ContainsKey(whole);

    /// <summary>
    /// A credential cookie of this web's: its prefix and a label, exactly. A web whose name extends this one's (<c>Acme.Admin</c>
    /// beside <c>Acme</c>) shares the prefix, and its cookies, on the same path, are never opened or deleted here.
    /// </summary>
    private bool IsCredential(string name) =>
        name.Length == Prefix.Length + LabelLength && name.StartsWith(Prefix, StringComparison.Ordinal)
        && name.AsSpan(Prefix.Length).IndexOfAnyExcept(Base64Url) < 0;

    private const int LabelLength = 12;

    private static readonly System.Buffers.SearchValues<char> Base64Url =
        System.Buffers.SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_");

    /// <summary>The browser's session as this request found it, read once.</summary>
    public async Task<BrowserSession> LoadAsync(HttpContext http)
    {
        if (http.Items[Key] is BrowserSession loaded)
        {
            return loaded;
        }
        var session = new BrowserSession();
        http.Items[Key] = session;
        var presented = new List<Credential>();
        var unreadable = false;
        foreach (var (name, value) in http.Request.Cookies.Where(c => IsCredential(c.Key)))
        {
            if (OpenCredential(name, value) is { } credential)
            {
                presented.Add(credential);
            }
            else
            {
                unreadable = true;
                Delete(http, name);
            }
        }
        if (presented.Count > 0)
        {
            var ordered = presented.OrderByDescending(c => c.BegunAt).ThenByDescending(c => c.Id, StringComparer.Ordinal).ToList();
            var older = new List<Credential>();
            foreach (var credential in ordered)
            {
                if (session.Selected is not null)
                {
                    older.Add(credential);
                    continue;
                }
                session.Selected = credential;
                await ReadSelectedAsync(http, session);
                if (session.Status == SessionStatus.Unavailable)
                {
                    return session;
                }
                if (session is { Record: { } record, State: { Reserved: not null, Ticket: null } reservation })
                {
                    // A reservation is no one's session until a guest start uses it, and never once it's retired unused: the
                    // browser's is the next it sent.
                    if (reservation is { MovedTo: null, Ended: null })
                    {
                        session.Reservation ??= (credential, record, reservation);
                        session.Reservations.Add((credential, record, reservation));
                    }
                    else
                    {
                        Delete(http, credential.Cookie);
                    }
                    (session.Selected, session.Record, session.State, session.Ticket, session.Status) = (null, null, null, null, SessionStatus.None);
                }
            }
            if (session.Selected is null)
            {
                return session;
            }
            // Moved to a credential the browser sent too (one a recovery took over, its answer arriving after the recovery's):
            // the browser's session is that one.
            for (var hops = 0; hops < 8 && session.State?.MovedTo is { Length: > 0 } to && older.FirstOrDefault(c => c.Id == to) is { } next; hops++)
            {
                var (moved, record, state) = (session.Selected, session.Record, session.State);
                session.Selected = next;
                await ReadSelectedAsync(http, session);
                if (session.Status == SessionStatus.Unavailable)
                {
                    return session;
                }
                if (session.State is { Reserved: not null, Ticket: null })
                {
                    (session.Selected, session.Record, session.State, session.Status) = (moved, record, state, SessionStatus.NoOne);
                    break;
                }
                older.Remove(next);
                older.Add(moved);
            }
            // Of several reservations (two ends answered at once), the one reserved against the session as it is now.
            if (session.Reservations.Count > 1 && session.Reservations.FirstOrDefault(r => r.State.Reserved is { } reserved && reserved.From == session.Selected.Id
                && (reserved.FromEpoch == session.State?.Epoch || session.State?.MovedTo == r.Credential.Id)) is { Credential: not null } holding)
            {
                session.Reservation = holding;
            }
            session.Older.AddRange(older);
            // Older credentials lost to the latest-begun: a later sign-in or a concurrent first one, never the browser's again;
            // retired only once the latest is read and is the browser's own, never on a store that couldn't answer or a latest
            // whose own successor hasn't arrived yet.
            if (session.State is { MovedTo: null })
            {
                foreach (var retired in older)
                {
                    await RetireAsync(http, retired, session.Selected, session.State.Epoch, session.State.Ends);
                }
            }
            if (session.Status == SessionStatus.Live)
            {
                // Signed in: a reservation has nothing left to start, and a guest start on its way with one makes nothing.
                foreach (var (unused, _, state) in session.Reservations)
                {
                    await RetireReservationAsync(http, unused, state.Epoch);
                }
                session.Reservation = null;
                session.Reservations.Clear();
            }
            if (Options.Cookie.Name is { } whole && http.Request.Cookies.ContainsKey(whole))
            {
                // A whole cookie beside a credential never outranks it: only its weight is left.
                DeleteWhole(http);
            }
            return session;
        }
        if (Options.Cookie.Name is { } wholeName && Options.CookieManager.GetRequestCookie(http, wholeName) is { Length: > 0 } cookie)
        {
            // A test's session alone: any other ticket whole in it (0.14's) is no one's, and the browser signs in again.
            if (Options.TicketDataFormat.Unprotect(cookie) is { } ticket && ticket.Properties.Items.ContainsKey(SelfContainedItem))
            {
                (session.Ticket, session.Status) = (ticket, SessionStatus.SelfContained);
                return session;
            }
            DeleteWhole(http);
        }
        session.Status = unreadable ? SessionStatus.Ended : SessionStatus.None;
        return session;
    }

    private async Task ReadSelectedAsync(HttpContext http, BrowserSession session)
    {
        try
        {
            session.Record = await store.ReadAsync(session.Selected!.Key, http.RequestAborted);
        }
        catch (Exception e) when (e is not OperationCanceledException || !http.RequestAborted.IsCancellationRequested)
        {
            Unavailable(e);
            session.Status = SessionStatus.Unavailable;
            return;
        }
        if (session.Record is null || Open(session.Record) is not { } state)
        {
            // Swept a day past its end, long after any request sent under it, or one no key ring opens: no one.
            session.Status = SessionStatus.NoOne;
            return;
        }
        session.State = state;
        if (state is { Seen: false, Reserved: null })
        {
            // Presented: the browser holds it from now, so no sign-in from its predecessor takes over from it, nor follows it to
            // what took it over. Never read as the browser's on a mark the store didn't keep, nor once one did take over.
            try
            {
                var presentedAt = time.GetUtcNow();
                await UpdateAsync(http, session.Selected!, s => s.Seen ? null : s with { Seen = true, SeenAt = presentedAt });
            }
            catch (Exception e) when (e is not OperationCanceledException || !http.RequestAborted.IsCancellationRequested)
            {
                Unavailable(e);
                session.Status = SessionStatus.Unavailable;
                return;
            }
            if (session.State is not { } marked)
            {
                session.Status = SessionStatus.NoOne;
                return;
            }
            state = marked;
        }
        if (state.MovedTo is not null)
        {
            // Kept: until its successor's credential arrives, it's what orders this browser's next sign-in.
            session.Status = SessionStatus.NoOne;
            return;
        }
        session.Ticket = state.Ticket is { } ticket ? TicketSerializer.Default.Deserialize(ticket) : null;
        // Ended as a request was authenticated (its refresh refused, its lifetime over): a request sent under it since is
        // answered as ended too, never run as no one; signed out, the browser is no one.
        session.Status = session.Ticket is not null ? SessionStatus.Live
            : state.Ended == EndedHere && state.EndedAt is { } at && time.GetUtcNow() - at < EndedFor ? SessionStatus.Ended
            : SessionStatus.NoOne;
    }

    /// <summary>
    /// An older credential the browser still sends: its session, if still live, ended (it never outranks the latest again), its
    /// cookie deleted, once the sign-out revocations it still holds are the winner's too, while the winner is still the
    /// session the request read: until then the browser keeps sending it, and it's retired again.
    /// </summary>
    private async Task RetireAsync(HttpContext http, Credential older, Credential winner, string winnerEpoch, DateTimeOffset winnerEnds)
    {
        // Until it's known what it held and that the winner holds it too: a store that throws leaves it kept.
        var kept = true;
        try
        {
            IReadOnlyList<string>? unrevoked = null;
            // Moved to the winner, and kept as long as it: a request still carrying it begins after the winner.
            await UpdateAsync(http, older, s =>
            {
                unrevoked = s.Unrevoked;
                return s.MovedTo is not null ? null
                    : s with
                    {
                        Ticket = null, Ended = s.Ended ?? EndedHere, MovedTo = winner.Id, Successor = winner.BegunAt, Epoch = NewId(), Refreshing = null,
                        Ends = s.Ends > winnerEnds ? s.Ends : winnerEnds,
                    };
            });
            // Over the store's record, never the request's: the winner may have been refreshed since, and the request goes on with
            // the ticket it read, its generation with it.
            kept = unrevoked is { Count: > 0 } carried && !(await UpdateAsync(winner, null, s => s.Epoch != winnerEpoch || s.MovedTo is not null ? null
                : s with { Unrevoked = Union(s.Unrevoked, carried) }, http.RequestAborted)).Written;
        }
        catch (Exception e) when (e is not OperationCanceledException || !http.RequestAborted.IsCancellationRequested)
        {
            Unavailable(e);
        }
        if (!kept)
        {
            Delete(http, older.Cookie);
        }
    }

    internal static IReadOnlyList<string> Union(IReadOnlyList<string>? kept, IEnumerable<string> more) =>
        [.. kept ?? [], .. more.Where(t => kept?.Contains(t) != true).Distinct()];

    /// <summary>
    /// The selected credential's record changed by <paramref name="change"/>, which answers null where the record no longer
    /// holds what it's conditional on: read again and asked again whenever another write came first, so a write to fields it
    /// doesn't read never fails it. The state written, or null where it didn't hold; a store that can't answer throws.
    /// </summary>
    public async Task<SessionState?> UpdateAsync(HttpContext http, Credential credential, Func<SessionState, SessionState?> change,
        Func<SessionState, string?>? ends = null)
    {
        var read = http.Items[Key] is BrowserSession { Selected: { } selected } session && selected.Id == credential.Id ? session.Record : null;
        var updated = await UpdateAsync(credential, read, change, http.RequestAborted, ends);
        if (updated.State is null)
        {
            Forget(http, credential, updated.Record);
            return null;
        }
        // Written, or what it no longer holds against: what this request goes on with (a challenge binds to it).
        Remember(http, credential, updated.Record!, updated.State);
        return updated.Written ? updated.State : null;
    }

    /// <summary>
    /// <see cref="UpdateAsync(HttpContext, Credential, Func{SessionState, SessionState?}, Func{SessionState, string?})"/> for work no request owns (a refresh
    /// its requests share): over <paramref name="read"/> where one was, else the store's record now. The record and state
    /// written, or the ones it no longer held against; none where the record is gone.
    /// </summary>
    /// <param name="ends">
    /// For a write that signs a session out: the identity token of the ticket it clears, from the state it's made over, so a
    /// store over Levee.Identity ends that sign-in with the write.
    /// </param>
    public Task<Updated> UpdateAsync(Credential credential, WebSessionRecord? read, Func<SessionState, SessionState?> change, CancellationToken ct,
        Func<SessionState, string?>? ends = null) => UpdateAsync(credential.Key, read, change, ends, ct);

    private async Task<Updated> UpdateAsync(string key, WebSessionRecord? read, Func<SessionState, SessionState?> change, Func<SessionState, string?>? ends,
        CancellationToken ct)
    {
        var write = NewId();
        var record = read;
        // The version a write whose answer was lost was made over: read back as that, it didn't land; as anything else not its
        // own, it may have.
        string? unanswered = null;
        var ambiguous = false;
        for (var tries = 0; tries < 8; tries++)
        {
            record ??= await store.ReadAsync(key, ct);
            if (record is null || Open(record) is not { } state)
            {
                return new(record, null, false, ambiguous || unanswered is not null);
            }
            if (state.Write == write)
            {
                // A write whose answer was lost, landed.
                return new(record, state, true);
            }
            if (unanswered is not null)
            {
                ambiguous |= record.Version != unanswered;
                unanswered = null;
            }
            if (change(state) is not { } next)
            {
                return new(record, state, false, ambiguous);
            }
            next = next with { Write = write };
            var written = Seal(next, next.Ends);
            bool kept;
            try
            {
                kept = store is IdentitySessionStore identity && ends?.Invoke(state) is { } token
                    ? await identity.WriteAsync(key, record.Version, written, token, ct)
                    : await store.WriteAsync(key, record.Version, written, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                Unavailable(e);
                unanswered = record.Version;
                record = null;
                continue;
            }
            if (kept)
            {
                return new(written, next, true);
            }
            record = null;
        }
        throw new InvalidOperationException("The web's session store kept answering that another write came first.");
    }

    /// <summary>
    /// What an update left: the record and its state (none where the record is gone), whether it wrote them, and, where it
    /// didn't, whether a write of its may have landed after all (its answer lost, and the record changed by another since).
    /// </summary>
    internal readonly record struct Updated(WebSessionRecord? Record, SessionState? State, bool Written, bool Ambiguous = false);

    /// <summary>
    /// A reservation nothing will use, retired while it's still unused at the epoch read, its cookie deleted only then: one a
    /// guest start used meanwhile is that guest's, its first write done.
    /// </summary>
    private async Task RetireReservationAsync(HttpContext http, Credential reserved, string epoch)
    {
        try
        {
            if ((await UpdateAsync(reserved, null, s => s.Epoch != epoch || s is not { Reserved: not null, Ticket: null, Ended: null } ? null
                    : s with { Ended = SignedOut, EndedAt = time.GetUtcNow(), Epoch = NewId() }, http.RequestAborted)).Written)
            {
                Delete(http, reserved.Cookie);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException || !http.RequestAborted.IsCancellationRequested)
        {
            Unavailable(e);
        }
    }

    /// <summary>The credential's state as the store holds it now, for work no request owns.</summary>
    public async Task<SessionState?> StateAsync(Credential credential, CancellationToken ct) =>
        await store.ReadAsync(credential.Key, ct) is { } record ? Open(record) : null;

    /// <summary>The credential's state as the store holds it now, not as the request first read it.</summary>
    public async Task<SessionState?> ReadFreshAsync(HttpContext http, Credential credential)
    {
        if (await store.ReadAsync(credential.Key, http.RequestAborted) is not { } record || Open(record) is not { } state)
        {
            return null;
        }
        Remember(http, credential, record, state);
        return state;
    }

    private static void Forget(HttpContext http, Credential credential, WebSessionRecord? record)
    {
        if (http.Items[Key] is BrowserSession { Selected: { } selected } session && selected.Id == credential.Id)
        {
            (session.Record, session.State, session.Ticket) = (record, null, null);
        }
    }

    /// <summary>A record this request read or wrote, or work no request owns wrote for it: what the request goes on from.</summary>
    internal static void Remember(HttpContext http, Credential credential, WebSessionRecord record, SessionState state)
    {
        if (http.Items[Key] is BrowserSession { Selected: { } selected } session && selected.Id == credential.Id)
        {
            session.Record = record;
            session.State = state;
        }
    }

    /// <summary>
    /// A sign-in: the session begun under a new credential, conditional on the session the request read (<paramref name="from"/>,
    /// at its epoch, or <paramref name="epoch"/>, the one a callback checked): of two sign-ins from one credential, one wins.
    /// From a live or ended session, it moves that session to the new credential, begun after it. From one that moved already
    /// (a sign-in whose answer the browser never had, or a request sent before it arrived), only a callback begins (its round
    /// trip is the browser's, made from the moved credential): it takes over from that successor while the browser has never
    /// presented it, and begins after it, so the successor's answer arriving later is the older credential. A guest the web
    /// made goes into the reservation the request presented (<see cref="ReserveAsync"/>). The new credential's cookie is
    /// written and the presented one's deleted; false, nothing written, where the browser's session changed since it was read.
    /// </summary>
    public async Task<bool> BeginAsync(HttpContext http, ClaimsPrincipal principal, AuthenticationProperties properties, BrowserSession from, string? epoch = null)
    {
        if (from.Status == SessionStatus.Unavailable)
        {
            return false;
        }
        if (epoch is null && from.Reservation is { } reservation && GuestMerge.MadeByTheWeb(properties))
        {
            return await ConsumeAsync(http, principal, properties, from, reservation);
        }
        var now = time.GetUtcNow();
        var read = from.State;
        // Moved on (its record gone counts: nothing says it didn't): nothing begins from it alone but a callback's round trip,
        // one bound to a record that was gone as it began (Absent) included.
        var moved = from.Selected is not null && read is not { MovedTo: null };
        if (moved && epoch is null)
        {
            return false;
        }
        if (epoch == Absent)
        {
            epoch = null;
        }
        var begun = from.Selected is not { } previous ? now
            : moved ? Latest(now, (read?.Successor ?? previous.BegunAt).AddTicks(1))
            : Latest(now, previous.BegunAt.AddTicks(Moved));
        var credential = new Credential(http.Items[BeginsUnder] as string ?? NewId(), "", begun);
        credential = credential with { Cookie = CookieName(credential.Id) };
        var ends = properties.ExpiresUtc ?? now + Options.ExpireTimeSpan;
        var state = new SessionState
        {
            Epoch = NewId(),
            BegunAt = begun,
            Ends = ends,
            Ticket = TicketSerializer.Default.Serialize(new AuthenticationTicket(principal, properties, CookieAuthenticationDefaults.AuthenticationScheme)),
            // Carried from the credential it moves on from, whose cookie this deletes.
            Unrevoked = read?.Unrevoked,
        };
        var record = Seal(state, ends);
        if (from.Selected is not null && read is null && from.Record is { Revoking: true })
        {
            // Tokens queued to revoke under a record this replica can't open: never written over, so never dropped.
            Unavailable(Unopened());
            return false;
        }
        try
        {
            if (!await WriteNewAsync(http, credential, record, state, http.RequestAborted))
            {
                return false;
            }
            if (from.Selected is { } presented)
            {
                var since = epoch ?? read?.Epoch;
                bool held;
                IReadOnlyList<string>? latest = null;
                if (read is null)
                {
                    // Its record gone, or one no key ring opens: put in its place, moved, so a second sign-in from it is refused.
                    // Kept as long as the session it begins, so no second one begins from it while that one lives.
                    var placeholder = new SessionState
                    {
                        Epoch = NewId(), BegunAt = presented.BegunAt, Ends = ends, MovedTo = credential.Id, Successor = begun, Ended = SignedOut, EndedAt = now, Seen = true,
                    };
                    held = await store.WriteAsync(presented.Key, from.Record?.Version, Seal(placeholder, ends), http.RequestAborted);
                }
                else if (read.MovedTo is { Length: > 0 } successor)
                {
                    // The session it moved on from decides first, at the epoch the callback began from: of two recoveries from it
                    // (or one and the browser's sign-out), one goes on, and the other touches nothing. Then what it moved to is
                    // taken over, unless the browser has presented it since: then it's the browser's, and this loses.
                    held = await UpdateAsync(http, presented, s =>
                        {
                            latest = s.Unrevoked;
                            return s.Epoch != since || s.MovedTo != successor ? null
                                : s with { Epoch = NewId(), Recoveries = s.Recoveries + 1, Ends = s.Ends > ends ? s.Ends : ends };
                        }) is { } fenced
                        && await ForfeitAsync(successor, credential, ends, presented.Id, fenced.Recoveries, http.RequestAborted);
                }
                else
                {
                    held = await UpdateAsync(http, presented, s =>
                    {
                        latest = s.Unrevoked;
                        // Its merge reference kept: until the browser presents the successor, a sign-in from here (this one's answer
                        // lost) carries the same transfer, which only the person it moved the guest to recovers.
                        return s.Epoch != since || s.MovedTo != read.MovedTo ? null
                            : s with
                            {
                                MovedTo = credential.Id, Successor = begun, Ticket = null, Refreshing = null, Epoch = NewId(),
                                Reserved = null, Ends = s.Ends > ends ? s.Ends : ends,
                            };
                    }) is not null;
                }
                if (!held)
                {
                    // Written, and lost to what the browser's session became since (a sign-out, another sign-in): no one's, its
                    // tokens left at the provider, whose sign-in another client may share.
                    await UpdateAsync(credential, record, s => s.Ticket is null ? null : s with { Ticket = null, Ended = EndedHere, EndedAt = now, Epoch = NewId() },
                        http.RequestAborted);
                    return false;
                }
                // Revocations another request's retirement gave the predecessor after it was read: its cookie is deleted below.
                if (latest?.Except(state.Unrevoked ?? []).Any() == true
                    && await UpdateAsync(credential, record, s => s with { Unrevoked = Union(s.Unrevoked, latest) }, http.RequestAborted) is { Record: { } carried, State: { } union })
                {
                    (record, state) = (carried, union);
                }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException || !http.RequestAborted.IsCancellationRequested)
        {
            Unavailable(e);
            return false;
        }
        if (from.Selected is { } earlier)
        {
            Delete(http, earlier.Cookie);
        }
        if (from.Status == SessionStatus.SelfContained)
        {
            DeleteWhole(http);
        }
        Append(http, credential);
        var ticket = new AuthenticationTicket(principal, properties, CookieAuthenticationDefaults.AuthenticationScheme);
        http.Items[Key] = new BrowserSession { Status = SessionStatus.Live, Selected = credential, Record = record, State = state, Ticket = ticket };
        return true;
    }

    /// <summary>The epoch a callback carries when the browser's session had no record as its challenge began.</summary>
    public const string Absent = "-";

    /// <summary>
    /// A successor the browser has never presented, taken over by <paramref name="by"/>, the <paramref name="recovery"/>th
    /// recovery from the credential it moved on from: no one's from now, its late answer read as moved to <paramref name="by"/>,
    /// kept as long as <paramref name="by"/>'s session. Its provider session is left as it is (another client may share it).
    /// One an earlier recovery from the same <paramref name="origin"/> took over (its own answer never arrived: never presented
    /// either) is followed to what that one wrote; one a later recovery took over, one from elsewhere, or one the browser
    /// presented ends it: this one loses. One whose record is gone has a
    /// moved one put in its place, so of two recoveries one wins. Already taken over by <paramref name="by"/> is won.
    /// </summary>
    private async Task<bool> ForfeitAsync(string successor, Credential by, DateTimeOffset ends, string origin, long recovery, CancellationToken ct)
    {
        var target = successor;
        for (var hops = 0; hops < 32; hops++)
        {
            var credential = new Credential(target, "", default);
            var record = await store.ReadAsync(credential.Key, ct);
            if (record is { Revoking: true } && Open(record) is null)
            {
                return false;
            }
            if (record is null || Open(record) is not { } state)
            {
                var placeholder = new SessionState
                {
                    Epoch = NewId(), BegunAt = default, Ends = ends, MovedTo = by.Id, Successor = by.BegunAt, Ended = SignedOut, ForfeitedBy = recovery,
                    ForfeitedFrom = origin,
                };
                if (await store.WriteAsync(credential.Key, record?.Version, Seal(placeholder, ends), ct))
                {
                    return true;
                }
                continue;
            }
            if (state.MovedTo == by.Id)
            {
                return true;
            }
            if (state.Seen)
            {
                return false;
            }
            if (state.MovedTo is { Length: > 0 } next)
            {
                if (state.ForfeitedFrom != origin || state.ForfeitedBy is not { } earlier || earlier >= recovery)
                {
                    return false;
                }
                target = next;
                continue;
            }
            // An explicit sign-out's end is final: a recovery that began before it never takes over what it ended.
            var taken = await UpdateAsync(credential, record, s => s.Seen || s.MovedTo is not null || s.Ended == SignedOut ? null
                : s with
                {
                    Ticket = null, MovedTo = by.Id, Successor = by.BegunAt, Epoch = NewId(), Refreshing = null, Reference = null,
                    ForfeitedBy = recovery, ForfeitedFrom = origin, Ends = s.Ends > ends ? s.Ends : ends,
                }, ct);
            if (taken.Written || taken.State?.MovedTo == by.Id)
            {
                return true;
            }
            if (taken.State is { Seen: true } or { MovedTo: not null })
            {
                return false;
            }
        }
        return false;
    }

    /// <summary>
    /// A new credential's record, written over none; a write whose answer was lost, read back as this state, landed. False
    /// where another write came first; where the store can't say either way, false with <see cref="Uncertain"/> set on the
    /// request, so nothing the record may hold is revoked as if it never was.
    /// </summary>
    private async Task<bool> WriteNewAsync(HttpContext http, Credential credential, WebSessionRecord record, SessionState state, CancellationToken ct)
    {
        try
        {
            if (await store.WriteAsync(credential.Key, null, record, ct))
            {
                return true;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Unavailable(e);
        }
        try
        {
            return await store.ReadAsync(credential.Key, ct) is { } kept && Open(kept)?.Epoch == state.Epoch;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Unavailable(e);
            http.Items[Uncertain] = true;
            return false;
        }
    }

    /// <summary>Set on a request whose new credential the store may or may not have kept.</summary>
    internal static readonly object Uncertain = new();

    /// <summary>
    /// A guest the web made, written into the reservation the request presented, so its first write is under a credential the
    /// browser held before it: what it was reserved against decided first (the successor it observed taken over, else the
    /// credential it was reserved from moved to it, at the epoch it read), then the reservation, still unused at the epoch read.
    /// Each step already done for this reservation is won, so a try whose answer was lost, or two at once, end on it.
    /// </summary>
    private async Task<bool> ConsumeAsync(HttpContext http, ClaimsPrincipal principal, AuthenticationProperties properties, BrowserSession from,
        (Credential Credential, WebSessionRecord Record, SessionState State) reservation)
    {
        var (credential, _, pending) = reservation;
        var claim = pending.Reserved!;
        var ct = http.RequestAborted;
        var ends = properties.ExpiresUtc ?? time.GetUtcNow() + Options.ExpireTimeSpan;
        try
        {
            bool held;
            // What the predecessor holds as the move wins, a retirement into it since the reservation was made included.
            IReadOnlyList<string>? latest;
            var origin = new Credential(claim.From, "", default);
            if (claim.Forfeits is { Length: > 0 } successor)
            {
                // Reserved against the session the browser had moved on from, at its epoch: that decides first, so a recovery
                // from it since (a sign-in's callback, another reservation) or the browser's sign-out of it wins over this one.
                var fenced = await UpdateAsync(origin, null, s => s.Epoch != claim.FromEpoch || s.MovedTo != successor ? null
                    : s with { Epoch = NewId(), Recoveries = s.Recoveries + 1, Ends = s.Ends > ends ? s.Ends : ends }, ct);
                held = fenced is { Written: true, State: { } fence } && await ForfeitAsync(successor, credential, ends, claim.From, fence.Recoveries, ct);
                latest = fenced.State?.Unrevoked;
            }
            else
            {
                var moved = await UpdateAsync(origin, null, s => s.MovedTo == credential.Id || s.Epoch != claim.FromEpoch || s.MovedTo is { Length: > 0 } ? null
                    : s with
                    {
                        MovedTo = credential.Id, Successor = credential.BegunAt, Ticket = null, Reference = null, Refreshing = null, Epoch = NewId(),
                        Reserved = null, Ends = s.Ends > ends ? s.Ends : ends,
                    }, ct);
                latest = moved.State?.Unrevoked;
                held = moved.Written || moved.State?.MovedTo == credential.Id
                    // Reserved from a credential whose record was gone: put in its place, moved, so no second one begins from it.
                    || moved.State is null && claim.FromEpoch is null && await store.WriteAsync(origin.Key, null, Seal(new SessionState
                    {
                        Epoch = NewId(), BegunAt = default, Ends = ends, MovedTo = credential.Id, Successor = credential.BegunAt, Ended = SignedOut, Seen = true,
                    }, ends), ct);
            }
            if (!held)
            {
                // Lost for good (the browser presented what it was reserved against, or that moved on): no try of it ever wins, so
                // it's retired and its cookie deleted, and the next try reserves afresh.
                if ((await UpdateAsync(credential, null, s => s.Epoch != pending.Epoch || s is not { Reserved: not null, Ticket: null, Ended: null } ? null
                        : s with { Ended = SignedOut, EndedAt = time.GetUtcNow(), Epoch = NewId() }, ct)).Written)
                {
                    Delete(http, credential.Cookie);
                }
                return false;
            }
            var ticket = TicketSerializer.Default.Serialize(new AuthenticationTicket(principal, properties, CookieAuthenticationDefaults.AuthenticationScheme));
            Updated used;
            try
            {
                used = await UpdateAsync(credential, null, s => s.Epoch != pending.Epoch || s is not { Reserved: not null, Ticket: null, MovedTo: null, Ended: null } ? null
                    : s with { Ticket = ticket, Reserved = null, Seen = true, Epoch = NewId(), Ends = ends, Unrevoked = latest is { Count: > 0 } ? Union(s.Unrevoked, latest) : s.Unrevoked }, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // The guest may be in the reservation, which the browser holds: nothing of it is revoked as if it weren't.
                Unavailable(e);
                http.Items[Uncertain] = true;
                return false;
            }
            if (used.Ambiguous)
            {
                http.Items[Uncertain] = true;
                return false;
            }
            if (!used.Written || used is not { Record: { } record, State: { } state })
            {
                // Used by another try at once (its guest the browser's), or signed out of: either way its cookie stays as it is.
                return false;
            }
            if (from.Selected is { } earlier)
            {
                Delete(http, earlier.Cookie);
            }
            if (from.Status == SessionStatus.SelfContained)
            {
                DeleteWhole(http);
            }
            http.Items[Key] = new BrowserSession
            {
                Status = SessionStatus.Live, Selected = credential, Record = record, State = state,
                Ticket = new AuthenticationTicket(principal, properties, CookieAuthenticationDefaults.AuthenticationScheme),
            };
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Unavailable(e);
            return false;
        }
    }

    /// <summary>
    /// A credential reserved for the guest the browser starts while it holds a session that isn't live (signed out, ended, moved,
    /// its record gone): no one's, begun after that session and after whatever it moved to, its cookie written. The guest is
    /// made on the browser's next try, which presents it (<see cref="BeginAsync"/>). False where the request is stale: what the
    /// presented session moved to has been presented by the browser since, so the browser holds a newer session. One that
    /// moved on again unpresented (a recovery whose answer never arrived) is followed as the guest is made.
    /// </summary>
    /// <param name="owing">
    /// Whether it carries the tokens the session still has to revoke. One reserved as the session ends doesn't: they're revoked
    /// from the session's own record, and carried to the guest as it's made (<see cref="ConsumeAsync"/>).
    /// </param>
    public async Task<bool> ReserveAsync(HttpContext http, bool owing = true)
    {
        var session = await LoadAsync(http);
        if (session is not { Selected: { } presented } || session.Status is SessionStatus.Live or SessionStatus.Unavailable or SessionStatus.SelfContained)
        {
            return false;
        }
        var read = session.State;
        var now = time.GetUtcNow();
        try
        {
            string? forfeits = null;
            var after = presented.BegunAt.AddTicks(Moved);
            if (read is { MovedTo: { Length: > 0 } successor })
            {
                if (await store.ReadAsync(new Credential(successor, "", default).Key, http.RequestAborted) is { } next && Open(next) is { Seen: true })
                {
                    return false;
                }
                forfeits = successor;
                after = Latest(after, (read.Successor ?? presented.BegunAt).AddTicks(1));
            }
            // One reservation at a time over what the browser presents, so every form it sends at once goes on into the same one.
            var browser = BrowserOf(http);
            var shared = KeyOf("reserve\n" + presented.Id + "\n" + read?.Epoch);
            var slot = await store.ReadAsync(shared, http.RequestAborted);
            if (slot is not null && OpenKey(slot) is { } earlier && await UnusedAsync(earlier, http.RequestAborted) is var (unused, state))
            {
                if (browser.Length > 0 && earlier.Browser == browser)
                {
                    Append(http, unused);
                    return true;
                }
                // Made for a request this one can't be told to share a browser with (an end answered from another site, with no
                // antiforgery cookie, its answer on its way; another holding this credential): never given to it. None made beside
                // it while that answer may still arrive; past that, retired first, unused and over the session as read, so the
                // browser only ever holds one it can use.
                if (earlier.Claimed is not { } made || now - made < ReservedFor
                    || await store.ReadAsync(presented.Key, http.RequestAborted) is not { } origin || Open(origin)?.Epoch != read?.Epoch
                    || !(await UpdateAsync(unused, null, s => s.Epoch != state.Epoch || s is not { Reserved: not null, Ticket: null, MovedTo: null, Ended: null } ? null
                        : s with { Ended = SignedOut, EndedAt = now, Epoch = NewId() }, http.RequestAborted)).Written)
                {
                    return false;
                }
            }
            var begun = Latest(now, after);
            var credential = new Credential(NewId(), "", begun);
            credential = credential with { Cookie = CookieName(credential.Id) };
            var reserved = new SessionState
            {
                Epoch = NewId(), BegunAt = begun, Ends = now + Options.ExpireTimeSpan,
                Reserved = new(presented.Id, read?.Epoch, forfeits), Unrevoked = owing ? read?.Unrevoked : null,
            };
            if (!await store.WriteAsync(credential.Key, null, Seal(reserved, reserved.Ends), http.RequestAborted))
            {
                return false;
            }
            var claim = new WebSessionRecord(NewId(), _keys.Protect(JsonSerializer.SerializeToUtf8Bytes(new KeyedGuest(credential.Id, browser, now), Json)),
                reserved.Ends);
            if (!await store.WriteAsync(shared, slot?.Version, claim, http.RequestAborted))
            {
                // Another form's reservation came first: this one's retired unused, and that one's the browser's on its next try.
                await UpdateAsync(credential, null, s => s is { Reserved: not null, Ticket: null, Ended: null } ? s with { Ended = SignedOut, EndedAt = now, Epoch = NewId() } : null,
                    http.RequestAborted);
                return false;
            }
            Append(http, credential);
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException || !http.RequestAborted.IsCancellationRequested)
        {
            Unavailable(e);
            return false;
        }
    }

    private static DateTimeOffset Latest(DateTimeOffset one, DateTimeOffset other) => one > other ? one : other;

    /// <summary>The reservation a slot names, while it's still unused.</summary>
    private async Task<(Credential, SessionState)?> UnusedAsync(KeyedGuest earlier, CancellationToken ct) =>
        await store.ReadAsync(new Credential(earlier.Credential, "", default).Key, ct) is { } existing
            && Open(existing) is { Reserved: not null, Ticket: null, MovedTo: null, Ended: null } unused
            ? (new Credential(earlier.Credential, CookieName(earlier.Credential), unused.BegunAt), unused)
            : null;

    /// <summary>
    /// Whether the browser presents a reservation it can still use: reserved against the session it presents at the epoch that
    /// session is at now, or against another (one it doesn't present). One the session moved on from since (another end of it)
    /// can't: the browser's reserved afresh before a guest is asked of the provider for it.
    /// </summary>
    public static bool HoldsReservation(BrowserSession session) =>
        session.Reservation is (var credential, _, var reservation) && Holds(credential, reservation, session.Selected, session.State);

    /// <summary>
    /// A reservation not against <paramref name="selected"/>, or against it as it is now: at its epoch, or moved to it already.
    /// One taking over what the session moved to is left to its use, which decides it against the session as it's written.
    /// </summary>
    private static bool Holds(Credential credential, SessionState reservation, Credential? selected, SessionState? state) =>
        selected is null || reservation.Reserved is not { Forfeits: null } reserved || reserved.From != selected.Id || reserved.FromEpoch == state?.Epoch
        || state?.MovedTo == credential.Id;

    /// <summary>
    /// A browser's guest claim: the credential its guest begins under, the browser it's for (a digest of its antiforgery
    /// cookie), since when it's claimed (none: released), and until when a sign-in carrying that credential's guest may still
    /// be answered (<see cref="KeepReferenceAsync"/>), which no form claims over.
    /// </summary>
    private sealed record KeyedGuest(string Credential, string Browser, DateTimeOffset? Claimed, string? From = null, DateTimeOffset? Carried = null);

    /// <summary>
    /// What this browser's guest start, from what it presents now (none, or the reservation it holds), names: claimed now (make
    /// the guest under <c>Credential</c>), or the guest a try of it made already and the browser hasn't presented (<c>Made</c>:
    /// its answer lost, or another tab's on its way), or, while another try is still being answered, or the guest it made is the
    /// browser's already (a form sent before the browser had it), nothing: so every form a browser sends converges on one guest,
    /// or is told to try again before any writes under a second. One claim per browser and what it presents, never per form:
    /// each form's key is its first write's, never its guest's. A claim keeps its credential however often it's claimed again,
    /// so two tries never write two guests: the second's write of that credential finds the first's. A form rendered after the
    /// guest it named was presented (<paramref name="rendered"/>) is a browser that lost that guest's cookie: it begins anew.
    /// </summary>
    public async Task<(bool Claimed, string? Credential, bool Made)> ClaimKeyAsync(HttpContext http, string? reservation, string proposed, DateTimeOffset? rendered)
    {
        var ct = http.RequestAborted;
        var browser = BrowserOf(http);
        var stored = KeyOf("browser\n" + browser + "\n");
        for (var tries = 0; tries < 4; tries++)
        {
            var now = time.GetUtcNow();
            var record = await store.ReadAsync(stored, ct);
            var kept = record is null ? null : OpenKey(record);
            // A sign-in carrying the guest the claim names, still to be answered, is answered first: no form claims over it. Marked on
            // the claim before its reference is kept anywhere, so this claim's own write, made over the version read here, loses to it.
            if (kept is not null && await CarriedAsync(kept, now, ct))
            {
                return (false, null, false);
            }
            // Claimed from what the browser presented then: one claimed from another (none, then a reservation since) is made
            // unwritable before this one's claimed, so a try still on its way under it makes nothing; one that wrote its guest
            // after all is the browser's, given back.
            if (kept is not null && kept.From != reservation)
            {
                if (!(await store.ReadAsync(new Credential(kept.Credential, "", default).Key, ct) is { } held && Open(held) is { Ticket: not null })
                    && !await UnwritableAsync(new Credential(kept.Credential, "", default), now, ct))
                {
                    continue;
                }
                if (await store.ReadAsync(new Credential(kept.Credential, "", default).Key, ct) is { } other
                    && Open(other) is { Ticket: not null, Seen: false, MovedTo: null } && kept.Credential != reservation)
                {
                    return (false, kept.Credential, true);
                }
                kept = null;
            }
            if (kept is not null)
            {
                if (kept.Browser != browser)
                {
                    return (false, null, false);
                }
                var named = await store.ReadAsync(new Credential(kept.Credential, "", default).Key, ct) is { } made ? Open(made) : null;
                if (named is { Ticket: not null, Seen: false, MovedTo: null })
                {
                    return (false, kept.Credential, true);
                }
                // Still being made by another try: nothing in it yet.
                if (named is not { Ticket: not null } && kept.Claimed is { } claimed && now - claimed < KeyClaimFor)
                {
                    return (false, null, false);
                }
                // Sent before the browser had it (its form rendered before its first presentation, as far apart as any two replicas'
                // clocks can be): told to try again, never a second.
                if (named is { Ticket: not null } && !(named.SeenAt is { } seen && rendered > seen + ClockSkew))
                {
                    return (false, null, false);
                }
            }
            // A guest the browser held and lost, past a page rendered since: a credential of its own, the old one's claim replaced.
            var credential = reservation ?? (kept is not null && await store.ReadAsync(new Credential(kept.Credential, "", default).Key, ct) is not null
                ? proposed
                : kept?.Credential ?? proposed);
            var claim = new WebSessionRecord(NewId(), _keys.Protect(JsonSerializer.SerializeToUtf8Bytes(new KeyedGuest(credential, browser, now, reservation), Json)),
                now + Options.ExpireTimeSpan);
            if (await store.WriteAsync(stored, record?.Version, claim, ct))
            {
                return (true, credential, false);
            }
        }
        return (false, null, false);
    }

    /// <summary>
    /// The credential a key named before, made one no try can write a guest into: an ended record put where there's none, a
    /// reservation still unused retired. False where a guest is in it, or a try is using it now.
    /// </summary>
    private async Task<bool> UnwritableAsync(Credential named, DateTimeOffset now, CancellationToken ct)
    {
        if (await store.WriteAsync(named.Key, null, Seal(new SessionState { Epoch = NewId(), BegunAt = default, Ends = now, Ended = SignedOut, MovedTo = "" }, now), ct))
        {
            return true;
        }
        var retired = await UpdateAsync(named, null, s => s is not { Reserved: not null, Ticket: null, Ended: null } ? null
            : s with { Ended = SignedOut, EndedAt = now, Epoch = NewId() }, ct);
        return retired.Written || retired.State is { Ticket: null } and not { Reserved: not null, Ended: null };
    }

    /// <summary>A claim whose try made nothing, free at once for the form sent again.</summary>
    public async Task ReleaseKeyAsync(HttpContext http, string? reservation, string credential)
    {
        var stored = KeyOf("browser\n" + BrowserOf(http) + "\n");
        try
        {
            if (await store.ReadAsync(stored, CancellationToken.None) is { } record && OpenKey(record) is { } kept && kept.Credential == credential)
            {
                await store.WriteAsync(stored, record.Version,
                    record with { Version = NewId(), State = _keys.Protect(JsonSerializer.SerializeToUtf8Bytes(kept with { Claimed = null }, Json)) }, CancellationToken.None);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Left claimed, it's free once its claim lapses.
            Unavailable(e);
        }
    }

    /// <summary>
    /// The guest a form's key made, given back to the browser that sent the form again: its credential's cookie written again,
    /// and this request's session from now, while the browser has never presented it (its answer was lost) and it's still a
    /// live guest's the web made. Null where it isn't; the caller validates it as any session is before running as it.
    /// </summary>
    /// <param name="held">
    /// A guest the browser's claim holds, given back as its sign-in begins (<see cref="HeldGuestAsync"/>): presented or not,
    /// whoever started it. Otherwise a form's, the web's own, never presented.
    /// </param>
    public async Task<AuthenticationTicket?> ResumeAsync(HttpContext http, string made, bool held = false)
    {
        // Given back only to a browser the key's claim names: one with no antiforgery cookie can't be told from another.
        if (BrowserOf(http) is not { Length: > 0 })
        {
            return null;
        }
        var credential = new Credential(made, CookieName(made), default);
        if (await store.ReadAsync(credential.Key, http.RequestAborted) is not { } record
            || Open(record) is not { Ticket: { } ticket, MovedTo: null, Ended: null } state
            || TicketSerializer.Default.Deserialize(ticket) is not { } opened
            || !(held ? GuestMerge.IsGuest(opened.Principal) : !state.Seen && GuestMerge.MadeByTheWeb(opened.Properties)))
        {
            return null;
        }
        credential = credential with { BegunAt = state.BegunAt };
        Append(http, credential);
        http.Items[Key] = new BrowserSession { Status = SessionStatus.Live, Selected = credential, Record = record, State = state, Ticket = opened };
        return opened;
    }

    /// <summary>
    /// The browser a request comes from, as far as a form key binds it: its antiforgery cookie, digested; or the one this request
    /// gave it (<see cref="Issued"/>).
    /// </summary>
    internal static string BrowserOf(HttpContext http) =>
        http.Items[IssuedKey] is string issued ? Digest(issued)
        : http.RequestServices.GetService<IOptions<Microsoft.AspNetCore.Antiforgery.AntiforgeryOptions>>()?.Value.Cookie.Name is { } name
            && http.Request.Cookies.TryGetValue(name, out var cookie) && cookie is { Length: > 0 }
            ? Digest(cookie)
            : "";

    /// <summary>The antiforgery cookie this request gave a browser that had none: the browser it is from now on.</summary>
    internal static void Issued(HttpContext http, string cookie) => http.Items[IssuedKey] = cookie;

    private static readonly object IssuedKey = new();

    private static string Digest(string cookie) => Base64UrlEncoder.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(cookie)));

    /// <summary>A form key's record, under a key of the store's shape (a SHA-256), which no credential's id hashes to.</summary>
    private static string KeyOf(string key) => Base64UrlEncoder.Encode(SHA256.HashData(Encoding.UTF8.GetBytes("levee.guest-key\n" + key)));

    private KeyedGuest? OpenKey(WebSessionRecord record)
    {
        try
        {
            return JsonSerializer.Deserialize<KeyedGuest>(_keys.Unprotect(record.State.ToArray()), Json);
        }
        catch (Exception e) when (e is CryptographicException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The session's end, its credential kept: it stays the session every later sign-in on this browser moves on from, so two
    /// of them are ordered by it. An explicit sign-out (<see cref="SignedOut"/>) ends what the record holds as it's written
    /// (<see cref="SignOutAsync"/>); any other end is conditional on the epoch the request read (and on
    /// <paramref name="generation"/>, the refresh that decided it, where one did), and changes nothing of a session that ended,
    /// moved, began anew or was refreshed past since. The ticket it cleared, which a refresh may have replaced since the request
    /// read it, so its refresh token is the one to revoke. A test's self-contained session ends by its cookie's deletion, which
    /// can be no other session's.
    /// </summary>
    public async Task<AuthenticationTicket?> EndAsync(HttpContext http, string reason, long? generation = null)
    {
        var session = await LoadAsync(http);
        if (reason == SignedOut)
        {
            // The browser asked to be no one: a guest start already on its way with any reservation it sent makes nothing. One
            // used meanwhile is that guest's, its cookie kept: its first write is done.
            foreach (var older in session.Older)
            {
                if (await store.ReadAsync(older.Key, http.RequestAborted) is { } kept && Open(kept) is { Reserved: not null, Ticket: null, MovedTo: null, Ended: null } pending)
                {
                    session.Reservations.Add((older, kept, pending));
                }
            }
            foreach (var (reserved, _, state) in session.Reservations)
            {
                await RetireReservationAsync(http, reserved, state.Epoch);
            }
            session.Reservations.Clear();
            session.Reservation = null;
        }
        if (session.Status == SessionStatus.SelfContained)
        {
            DeleteWhole(http);
            return session.Ticket;
        }
        var now = time.GetUtcNow();
        if (reason == SignedOut)
        {
            if (session.Selected is not { } presented)
            {
                await EndUnpresentedAsync(http, now);
                return null;
            }
            return await SignOutAsync(http, session, presented, now);
        }
        if (session is not { Selected: { } credential, State: { Ticket: not null } read })
        {
            return null;
        }
        var epoch = read.Epoch;
        byte[]? cleared = null;
        var ended = await UpdateAsync(http, credential, s =>
        {
            if (s.Epoch != epoch || s.MovedTo is not null || generation is { } refreshed && s.Generation != refreshed)
            {
                return null;
            }
            // The last state asked about is the one the write that landed replaced.
            cleared = s.Ticket;
            return s with
            {
                Ticket = null, Ended = reason, EndedAt = now, Epoch = NewId(), Refreshing = null, Uncertain = false, Unrevoked = Owing(s),
            };
        });
        if (ended is null || cleared is null)
        {
            return null;
        }
        session.Ticket = null;
        session.Status = SessionStatus.Ended;
        await ReserveAsEndedAsync(http);
        return TicketSerializer.Default.Deserialize(cleared);
    }

    /// <summary>
    /// The browser's next guest reserved in the answer that ended its session, over the end's own write: so its first form after
    /// presents the reservation and makes the guest at once. An answer lost, or one already under way, leaves it to that form.
    /// </summary>
    private async Task ReserveAsEndedAsync(HttpContext http)
    {
        if (!http.Response.HasStarted)
        {
            await ReserveAsync(http, owing: false);
        }
    }

    /// <summary>
    /// An explicit sign-out of <paramref name="credential"/>, against what its record holds as it's written, never only what the
    /// request read: read again whenever another write came first (a callback's mark, its move, a refresh), so a sign-in begun
    /// before it never writes after it. What it moved to and the browser hasn't presented ends first, one presented first being
    /// the browser's, kept; then the credential itself, so a sign-in begun from it is refused from now. The ticket it cleared,
    /// which a refresh may have replaced since the request read it, so its refresh token is the one to revoke; null where it
    /// cleared none.
    /// </summary>
    private async Task<AuthenticationTicket?> SignOutAsync(HttpContext http, BrowserSession session, Credential credential, DateTimeOffset now)
    {
        var ct = http.RequestAborted;
        var record = session.Record;
        for (var tries = 0; tries < 8; tries++)
        {
            if (record is not null && Open(record) is null)
            {
                // A replica whose key ring isn't refreshed yet: what it would end (a ticket, tokens queued to revoke) is unread, and
                // a record written over it would drop them. Refused, for a replica that opens it.
                throw Unopened();
            }
            if (record is null || Open(record) is not { } state)
            {
                // Its record gone: a signed-out one in its place, so a sign-in started from it before is refused from now. Moved to
                // a successor it can't name (one may live on past this record): a sign-in from it still begins just after it.
                var signedOut = new SessionState
                {
                    Epoch = NewId(), BegunAt = credential.BegunAt, Ends = now + Options.ExpireTimeSpan, Ended = SignedOut, EndedAt = now, MovedTo = "",
                };
                if (await store.WriteAsync(credential.Key, record?.Version, Seal(signedOut, signedOut.Ends), ct))
                {
                    return null;
                }
                record = await store.ReadAsync(credential.Key, ct);
                continue;
            }
            // Every successor the browser never had ended: this one is no longer moved on, a signed-out session the next sign-in
            // begins from as any, its merge reference dropped with the rest (an explicit end discards the guest it carried).
            var freed = state.MovedTo is { Length: > 0 } && await EndSuccessorsAsync(http, credential, state, now);
            byte[]? cleared = null;
            var ended = await UpdateAsync(credential, record, s =>
            {
                if (s.Epoch != state.Epoch)
                {
                    return null;
                }
                if (s.Ticket is not { } ticket)
                {
                    return s.MovedTo is null || freed && s.MovedTo == state.MovedTo
                        ? s with { Epoch = NewId(), Ended = SignedOut, EndedAt = s.EndedAt ?? now, Reference = null, MovedTo = null }
                        : s with { Epoch = NewId(), Reference = null };
                }
                cleared = ticket;
                return s with
                {
                    Ticket = null, Ended = SignedOut, EndedAt = now, Epoch = NewId(), Refreshing = null, Uncertain = false, Reference = null,
                    SignedOutGeneration = s.Generation,
                    Unrevoked = TicketSerializer.Default.Deserialize(ticket)?.Properties.GetTokenValue("refresh_token") is { } refresh
                        ? Union(s.Unrevoked, [refresh]) : s.Unrevoked,
                };
            }, ct, IdentityTokenOf);
            if (ended is { Written: true, Record: { } written, State: { } kept })
            {
                Remember(http, credential, written, kept);
                // No one, as written: another sign-out of it at once (which cleared the ticket first) included.
                session.Ticket = null;
                session.Status = SessionStatus.NoOne;
                await ReserveAsEndedAsync(http);
                return cleared is null ? null : TicketSerializer.Default.Deserialize(cleared);
            }
            record = ended.Record;
        }
        throw new InvalidOperationException("The web's session store kept answering that another write came first.");
    }

    /// <summary>
    /// The sessions <paramref name="origin"/> moved to that the browser hasn't presented, ended by an explicit sign-out sent while
    /// it still presented the origin: each conditional on its own record, racing its first presentation there (a presented one
    /// is the browser's, and kept, and so is all after it), following only what took over from this origin. Ended over
    /// Levee.Identity, the provider's sign-in of each ends with the write.
    /// </summary>
    private async Task<bool> EndSuccessorsAsync(HttpContext http, Credential origin, SessionState state, DateTimeOffset now)
    {
        var to = state.MovedTo;
        for (var hops = 0; hops < 256 && to is { Length: > 0 }; hops++)
        {
            string? onward = null;
            var updated = await UpdateAsync(new Credential(to, CookieName(to), default), null, s =>
            {
                onward = s.MovedTo is { Length: > 0 } next && s.ForfeitedFrom == origin.Id ? next : null;
                return s.Seen || s.MovedTo is not null || s.Ticket is not { } ticket || s.Reserved is not null ? null : s with
                {
                    Ticket = null, Ended = SignedOut, EndedAt = now, Epoch = NewId(), Refreshing = null, Uncertain = false, Reference = null,
                    SignedOutGeneration = s.Generation,
                    Unrevoked = TicketSerializer.Default.Deserialize(ticket)?.Properties.GetTokenValue("refresh_token") is { } refresh
                        ? Union(s.Unrevoked, [refresh]) : s.Unrevoked,
                };
            }, http.RequestAborted, IdentityTokenOf);
            if (updated is { Record: not null, State: null })
            {
                throw Unopened();
            }
            if (updated.State is { Seen: true })
            {
                return false;
            }
            if (updated.Written || updated.State is null)
            {
                return true;
            }
            to = onward;
        }
        return to is null;
    }

    /// <summary>
    /// A generation's refresh another replica claimed and never published (its claim past, or its own answer lost): no one's
    /// to send again, and the token it refreshed queued to revoke, since the provider may have rotated it into one nothing
    /// holds, which the provider ends with it (<see cref="LeveeSignInOptions.ProviderRevokesRotatedTokens"/>).
    /// </summary>
    internal static SessionState Abandoned(SessionState s) => s with { Refreshing = null, Uncertain = true, Unrevoked = Owing(s) };

    /// <summary>
    /// What a state owes once its ticket goes by an end: the token its claimed or abandoned refresh was for, with what it owed
    /// already. A sign-in that replaces a session owes none of its tokens, a claimed rotation included: the provider's sign-in
    /// they came from may be the new session's too, and revoking one may end it.
    /// </summary>
    private static IReadOnlyList<string>? Owing(SessionState s) =>
        (s.Refreshing is not null || s.Uncertain) && s.Ticket is { } ticket && TicketSerializer.Default.Deserialize(ticket)?.Properties.GetTokenValue("refresh_token") is { } refresh
            ? Union(s.Unrevoked, [refresh])
            : s.Unrevoked;

    /// <summary>
    /// The record under <paramref name="key"/>, where its refresh is claimed past the claim's own end: taken as abandoned
    /// (<see cref="Abandoned"/>). The revoker's, which every replica runs, so a replica that stopped mid-refresh with the
    /// browser gone still has its rotation ended.
    /// </summary>
    public async Task AbandonedAsync(string key, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await UpdateAsync(key, null, s => s.Refreshing is { } claim && claim.Until <= now ? Abandoned(s) : null, null, ct);
    }

    private static string? IdentityTokenOf(SessionState state) =>
        state.Ticket is { } ticket ? TicketSerializer.Default.Deserialize(ticket)?.Properties.GetTokenValue("id_token") : null;

    /// <summary>
    /// The refresh tokens <paramref name="credential"/>'s sign-out cleared that the provider has now acknowledged revoked, no
    /// longer kept; a token cleared since stays. Work no request owns, under <paramref name="ct"/>, never the request's.
    /// </summary>
    public Task RevokedAsync(Credential credential, IReadOnlyCollection<string> acknowledged, CancellationToken ct) => RevokedAsync(credential.Key, acknowledged, ct);

    /// <summary>As <see cref="RevokedAsync(Credential, IReadOnlyCollection{string}, CancellationToken)"/>, by the store's key: the worker's, which knows no credential.</summary>
    public async Task RevokedAsync(string key, IReadOnlyCollection<string> acknowledged, CancellationToken ct) =>
        await UpdateAsync(key, null, s => s.Unrevoked is not { } kept || !kept.Any(acknowledged.Contains) ? null
            : s with { Unrevoked = kept.Where(t => !acknowledged.Contains(t)).ToList() is { Count: > 0 } left ? left : null }, null, ct);

    /// <summary>The tokens the record under <paramref name="key"/> still has to revoke.</summary>
    public async Task<IReadOnlyList<string>> UnrevokedAsync(string key, CancellationToken ct) =>
        await store.ReadAsync(key, ct) is { } record && Open(record) is { Unrevoked: { } kept } ? kept : [];

    /// <summary>The selected credential's merge reference, while it lasts.</summary>
    public async Task<MergeReference?> ReferenceAsync(HttpContext http) =>
        (await LoadAsync(http)).State?.Reference is { } reference && reference.Until > time.GetUtcNow() ? reference : null;

    /// <summary>
    /// The merge reference kept with the session the request read, conditional on its epoch and on none kept since: one kept since
    /// for the same guest's session (another tab's challenge, at once) is the one this sign-in carries, so one sign-in is one
    /// transfer. The browser's guest claim, where it names this session, is marked as carrying it first: so no form claims over
    /// it once any challenge can see the reference. Null where none can be carried (the session changed, or another guest's is kept).
    /// </summary>
    public async Task<MergeReference?> KeepReferenceAsync(HttpContext http, MergeReference reference)
    {
        var session = await LoadAsync(http);
        if (session is not { Selected: { } credential, State: { } read })
        {
            return null;
        }
        if (read.Reference is { } live && live.Until > time.GetUtcNow())
        {
            return live.Guest == reference.Guest && live.Session == reference.Session ? live : null;
        }
        await CarryAsync(http, credential, reference.Until);
        var epoch = read.Epoch;
        MergeReference? kept = null;
        var written = await UpdateAsync(http, credential, s =>
        {
            if (s.Epoch != epoch || s.MovedTo is not null)
            {
                return null;
            }
            if (s.Reference is { } current && current.Until > time.GetUtcNow())
            {
                kept = current.Guest == reference.Guest && current.Session == reference.Session ? current : null;
                return null;
            }
            return s with { Reference = reference };
        });
        return written is not null ? reference : kept;
    }

    /// <summary>
    /// The browser's guest claim marked as carrying <paramref name="credential"/>'s guest into a sign-in until <paramref name="until"/>,
    /// over the version read: where it names another credential (a form claimed the browser anew before), nothing.
    /// </summary>
    private async Task CarryAsync(HttpContext http, Credential credential, DateTimeOffset until)
    {
        if (BrowserOf(http) is not { Length: > 0 } browser)
        {
            return;
        }
        var stored = KeyOf("browser\n" + browser + "\n");
        for (var tries = 0; tries < 8; tries++)
        {
            if (await store.ReadAsync(stored, http.RequestAborted) is not { } slot || OpenKey(slot) is not { } claim || claim.Credential != credential.Id
                || claim.Carried >= until)
            {
                return;
            }
            var carried = _keys.Protect(JsonSerializer.SerializeToUtf8Bytes(claim with { Carried = until }, Json));
            if (await store.WriteAsync(stored, slot.Version, slot with { Version = NewId(), State = carried }, http.RequestAborted))
            {
                return;
            }
        }
        throw new InvalidOperationException("The web's session store kept answering that another write came first.");
    }

    /// <summary>
    /// Whether a sign-in carrying a guest of this browser's is still to be answered from what it presents: its session's (moved on
    /// or not), the one a reservation it holds was made from, or, presenting none, the one its guest claim names. Its transfer is
    /// answered first: no other guest begins over it.
    /// </summary>
    public async Task<bool> OutstandingAsync(HttpContext http)
    {
        var session = await LoadAsync(http);
        if (session.State?.Reference is { } reference && reference.Until > time.GetUtcNow())
        {
            return true;
        }
        if (session.Reservation is { State.Reserved.From: { } reserved })
        {
            return await store.ReadAsync(new Credential(reserved, "", default).Key, http.RequestAborted) is { } record
                && Open(record)?.Reference is { } carried && carried.Until > time.GetUtcNow();
        }
        return session.Selected is null && BrowserOf(http) is { Length: > 0 } browser && http.Items[IssuedKey] is null
            && await store.ReadAsync(KeyOf("browser\n" + browser + "\n"), http.RequestAborted) is { } slot && OpenKey(slot) is { Browser: var named } kept
            && named == browser && await CarriedAsync(kept, time.GetUtcNow(), http.RequestAborted);
    }

    /// <summary>
    /// Whether the session a guest claim names is still being carried into a sign-in: its merge reference live and the browser
    /// not yet holding what that sign-in moved it to (it presented the successor), or the claim marked as carrying it and the
    /// session, still the guest's, about to keep its reference. Signed out, answered for good, or lapsed: not.
    /// </summary>
    private async Task<bool> CarriedAsync(KeyedGuest claim, DateTimeOffset now, CancellationToken ct)
    {
        if (await store.ReadAsync(new Credential(claim.Credential, "", default).Key, ct) is not { } record || Open(record) is not { } state)
        {
            return false;
        }
        if (state.Reference is { } reference)
        {
            return reference.Until > now
                && !(state.MovedTo is { Length: > 0 } to && await store.ReadAsync(new Credential(to, "", default).Key, ct) is { } moved && Open(moved) is { Seen: true });
        }
        return claim.Carried > now && state is { Ticket: not null, Ended: null, MovedTo: null };
    }

    /// <summary>The browser's guest claim as a browser with no session holds it (its version, "-" for none): what a sign-in it begins is bound to.</summary>
    public async Task<string> SlotAsync(HttpContext http, string browser, CancellationToken ct) =>
        browser.Length > 0 && http.Items[IssuedKey] is null && await store.ReadAsync(KeyOf("browser\n" + browser + "\n"), ct) is { } slot ? slot.Version : Absent;

    /// <summary>
    /// A person's sign-in begun with no session taking this browser's guest claim from the version its challenge read: its
    /// credential named there, so a guest started since (another tab's first form) keeps the browser, and one started after finds
    /// the claim the person's. False where the claim moved on since.
    /// </summary>
    public async Task<bool> ClaimForPersonAsync(string browser, string version, string credential, CancellationToken ct)
    {
        // A sign-in that took its same-site step names its browser: one bound to none has no claim to take, and publishes nothing.
        if (browser.Length == 0)
        {
            return false;
        }
        var stored = KeyOf("browser\n" + browser + "\n");
        var slot = await store.ReadAsync(stored, ct);
        if ((slot?.Version ?? Absent) != version)
        {
            return false;
        }
        var now = time.GetUtcNow();
        // A guest the claim names is the browser's, whenever it was published and whether or not the browser has presented it since
        // (another tab's, as this callback was on its way): the sign-in's try carries it. One still being made, or a reservation a form
        // may yet publish into, is made unwritable first, so it never publishes under the person's claim. A person's session is no
        // one's work: this sign-in takes the claim over.
        if (slot is not null && OpenKey(slot) is { } kept)
        {
            var named = new Credential(kept.Credential, "", default);
            var state = await store.ReadAsync(named.Key, ct) is { } record ? Open(record) : null;
            // So is a sign-in carrying a guest the claim's credential held, still to be answered: its transfer is answered first.
            if (state is { Ticket: { } ticket, MovedTo: null }
                ? TicketSerializer.Default.Deserialize(ticket) is not { } opened || GuestMerge.IsGuest(opened.Principal)
                : state?.Reference is { } carried && carried.Until > now || state is null or { Ticket: null } && !await UnwritableAsync(named, now, ct))
            {
                return false;
            }
        }
        var claim = new WebSessionRecord(NewId(), _keys.Protect(JsonSerializer.SerializeToUtf8Bytes(new KeyedGuest(credential, browser, null), Json)),
            now + Options.ExpireTimeSpan);
        return await store.WriteAsync(stored, slot?.Version, claim, ct);
    }

    /// <summary>
    /// The guest a browser presenting no session holds by its guest claim (a first form's, its answer lost, or one another tab has
    /// presented since this request was sent): the credential to give back to it as its sign-in begins, so that sign-in carries
    /// it. Null for none.
    /// </summary>
    public async Task<string?> HeldGuestAsync(HttpContext http)
    {
        // A browser given its first antiforgery cookie just now has no claim under it yet.
        if (BrowserOf(http) is not { Length: > 0 } browser || http.Items[IssuedKey] is not null
            || await store.ReadAsync(KeyOf("browser\n" + browser + "\n"), http.RequestAborted) is not { } slot
            || OpenKey(slot) is not { Browser: var named } kept || named != browser)
        {
            return null;
        }
        return await store.ReadAsync(new Credential(kept.Credential, "", default).Key, http.RequestAborted) is { } record
            && Open(record) is { Ticket: { } ticket, MovedTo: null, Ended: null } && TicketSerializer.Default.Deserialize(ticket) is { } opened
            && GuestMerge.IsGuest(opened.Principal)
                ? kept.Credential
                : null;
    }

    /// <summary>
    /// The session the request read marked before a guest's merge is asked of the provider for it: its epoch moved on from
    /// <paramref name="epoch"/>, so of two such begun from the same view, one goes on. The new epoch, or null where it moved on already.
    /// </summary>
    public async Task<string?> MarkAsync(HttpContext http, string epoch, string transfer)
    {
        if ((await LoadAsync(http)).Selected is not { } credential)
        {
            return null;
        }
        var next = NewId();
        // One moved on is marked too: a sign-in from it recovers a merge whose answer the browser never had, held to its epoch. And
        // only while the transfer is still the one kept: one sign-in, one transfer.
        return await UpdateAsync(http, credential, s => s.Epoch != epoch || s.Reference?.Transfer != transfer ? null : s with { Epoch = next }) is not null
            ? next
            : null;
    }

    /// <summary>
    /// A browser with no session signing out: a first guest its claim started and the browser hasn't presented ends (one still
    /// being made makes nothing), and a sign-in begun under the claim's version writes nothing. Against the claim as it's
    /// written: one taken meanwhile (another tab's first form) is read again and ended as well.
    /// </summary>
    private async Task EndUnpresentedAsync(HttpContext http, DateTimeOffset now)
    {
        var browser = BrowserOf(http);
        if (browser.Length == 0)
        {
            return;
        }
        var ct = http.RequestAborted;
        var stored = KeyOf("browser\n" + browser + "\n");
        for (var tries = 0; tries < 8; tries++)
        {
            var slot = await store.ReadAsync(stored, ct);
            if (slot is null || OpenKey(slot) is not { } kept)
            {
                // None yet: one now, so a sign-in challenged under none writes nothing.
                if (await store.WriteAsync(stored, slot?.Version, new WebSessionRecord(NewId(),
                    _keys.Protect(JsonSerializer.SerializeToUtf8Bytes(new KeyedGuest(NewId(), browser, null), Json)), now + Options.ExpireTimeSpan), ct))
                {
                    return;
                }
                continue;
            }
            var named = new Credential(kept.Credential, CookieName(kept.Credential), default);
            // Nothing there yet, or a reservation still unused: made unwritable, so no form publishes into it after this.
            if (!await UnwritableAsync(named, now, ct))
            {
                await UpdateAsync(named, null, s => s.Seen || s.Ticket is not { } ticket ? null
                    : s with
                    {
                        Ticket = null, Ended = SignedOut, EndedAt = now, Epoch = NewId(), Refreshing = null, Reference = null, SignedOutGeneration = s.Generation,
                        Unrevoked = TicketSerializer.Default.Deserialize(ticket)?.Properties.GetTokenValue("refresh_token") is { } refresh
                            ? Union(s.Unrevoked, [refresh]) : s.Unrevoked,
                    }, ct, IdentityTokenOf);
            }
            if (await store.WriteAsync(stored, slot.Version, slot with { Version = NewId() }, ct))
            {
                return;
            }
        }
        throw new InvalidOperationException("The web's session store kept answering that another write came first.");
    }

    /// <summary>
    /// The sign-in carrying the guest named by <paramref name="transfer"/> answered for good (refused, or its guest's session ended
    /// first): its reference dropped, so the next sign-in is a new transfer, asked afresh, never this one's answer again.
    /// </summary>
    public async Task ForgetReferenceAsync(HttpContext http, string transfer, string marked)
    {
        if ((await LoadAsync(http)).Selected is { } credential)
        {
            // Lapsed rather than dropped: a claim marked as carrying it reads it as answered.
            await UpdateAsync(http, credential, s => s.Epoch == marked && s.Reference is { } kept && kept.Transfer == transfer
                ? s with { Reference = kept with { Until = time.GetUtcNow() } } : null);
        }
    }

    private static InvalidOperationException Unopened() =>
        new("The web's session record couldn't be opened here (this replica's key ring isn't refreshed yet), so nothing is written over it.");

    public SessionState? Open(WebSessionRecord record)
    {
        try
        {
            return JsonSerializer.Deserialize<SessionState>(_state.Unprotect(record.State.ToArray()), Json);
        }
        catch (Exception e) when (e is CryptographicException or JsonException)
        {
            return null;
        }
    }

    // One holding tokens to revoke is kept as long as a store keeps anything, so no outage of the provider or of every replica
    // outlasts it: its token's own expiry isn't the web's to know. So is one whose refresh is claimed: the token it refreshes is
    // what ends a rotation lost with the replica that asked, and every replica's revoker lists it (RevokingAsync).
    private WebSessionRecord Seal(SessionState state, DateTimeOffset ends) => (state.Unrevoked is { Count: > 0 } || state.Refreshing is not null) && !EndsWithWrite
        ? new(NewId(), _state.Protect(JsonSerializer.SerializeToUtf8Bytes(state, Json)), time.GetUtcNow() + RevokingFor, Revoking: true)
        : new(NewId(), _state.Protect(JsonSerializer.SerializeToUtf8Bytes(state, Json)), (ends > time.GetUtcNow() ? ends : time.GetUtcNow()) + TimeSpan.FromDays(1));

    /// <summary>
    /// How long a record holding tokens to revoke is kept in a store of the app's own: past any refresh token's life. Over
    /// Levee.Identity's store none is: the sign-out's write ended its sign-in there.
    /// </summary>
    internal static readonly TimeSpan RevokingFor = TimeSpan.FromDays(3650);

    private Credential? OpenCredential(string name, string value)
    {
        try
        {
            return JsonSerializer.Deserialize<string[]>(_credentials.Unprotect(value)) is [var id, var begun]
                && long.TryParse(begun, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ticks) && CookieName(id) == name
                    ? new(id, name, new DateTimeOffset(ticks, TimeSpan.Zero))
                    : null;
        }
        catch (Exception e) when (e is CryptographicException or JsonException or FormatException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>A credential's cookie: named for a label of its id, so a response can write or delete only its own.</summary>
    private string CookieName(string id) => Prefix + Base64UrlEncoder.Encode(SHA256.HashData(Encoding.UTF8.GetBytes("label\n" + id)))[..LabelLength];

    private void Append(HttpContext http, Credential credential)
    {
        var value = _credentials.Protect(JsonSerializer.Serialize(new[] { credential.Id, credential.BegunAt.UtcTicks.ToString(CultureInfo.InvariantCulture) }));
        http.Response.Cookies.Append(credential.Cookie, value, CookieOptions(http));
        // A response carrying a credential is the browser's alone: no cache between keeps it for another, whatever the endpoint
        // said of its caching after this was written.
        http.Response.OnStarting(() =>
        {
            http.Response.Headers.CacheControl = "no-cache,no-store";
            http.Response.Headers.Pragma = "no-cache";
            http.Response.Headers.Expires = "-1";
            return Task.CompletedTask;
        });
    }

    private void Delete(HttpContext http, string name) => http.Response.Cookies.Delete(name, CookieOptions(http));

    private void DeleteWhole(HttpContext http)
    {
        if (Options.Cookie.Name is { } whole)
        {
            Options.CookieManager.DeleteCookie(http, whole, Options.Cookie.Build(http));
        }
    }

    /// <summary>As the web's cookie is configured, for as long as the browser runs: the store holds when the session ends.</summary>
    private CookieOptions CookieOptions(HttpContext http)
    {
        var options = Options.Cookie.Build(http);
        options.Expires = null;
        options.MaxAge = null;
        options.IsEssential = true;
        return options;
    }

    internal static string NewId() => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(16));

    [LoggerMessage(LogLevel.Warning, "The web's session store couldn't be asked: the request is refused, its session kept.")]
    private static partial void LogUnavailable(ILogger logger, Exception exception);

    [LoggerMessage(LogLevel.Error, "The web has no session store: {Fix}")]
    private static partial void LogNoStore(ILogger logger, string fix);

    private void Unavailable(Exception e)
    {
        if (e is NoSessionStoreException)
        {
            LogNoStore(log, e.Message);
        }
        else
        {
            LogUnavailable(log, e);
        }
    }
}

/// <summary>The web's provider keeps no sessions for it, and the app registered no store of its own.</summary>
internal sealed class NoSessionStoreException(string message) : InvalidOperationException(message);

/// <summary>
/// The sessions kept by the web's identity provider, Levee.Identity, beside its token endpoint, reached with the web's own
/// client: every replica of every web over it shares them, with nothing configured.
/// </summary>
internal sealed class IdentitySessionStore(IOptionsMonitor<OpenIdConnectOptions> oidc, ILoggerFactory logs, IHostEnvironment environment) : IWebSessionStore
{
    /// <summary>
    /// None: over Levee.Identity a sign-out's write ends its sign-in there (<see cref="WriteAsync(string, string?, WebSessionRecord, string?, CancellationToken)"/>),
    /// so every token of it is refused whether or not its revocation is ever acknowledged.
    /// </summary>
    public Task<IReadOnlyList<string>> RevokingAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([]);

    public async Task<WebSessionRecord?> ReadAsync(string key, CancellationToken ct)
    {
        var answer = await AskAsync("levee_web_session_endpoint", ct, ("key", key));
        if (answer.TryGetProperty("record", out var record) && record.ValueKind == JsonValueKind.Object)
        {
            return new(record.GetProperty("version").GetString()!, Convert.FromBase64String(record.GetProperty("state").GetString()!),
                DateTimeOffset.FromUnixTimeMilliseconds(record.GetProperty("expires").GetInt64()));
        }
        return null;
    }

    public Task<bool> WriteAsync(string key, string? expected, WebSessionRecord record, CancellationToken ct) => WriteAsync(key, expected, record, ends: null, ct);

    /// <summary>
    /// As <see cref="WriteAsync(string, string?, WebSessionRecord, CancellationToken)"/>, and, where it writes, the provider's
    /// sign-in <paramref name="ends"/> names (the identity token of the ticket the write clears) ended in the same transaction:
    /// every token of it refused from then, a rotation the web never received included, whether or not the browser comes back.
    /// </summary>
    public async Task<bool> WriteAsync(string key, string? expected, WebSessionRecord record, string? ends, CancellationToken ct)
    {
        var answer = await AskAsync("levee_web_session_write_endpoint", ct, ("key", key), ("expected", expected ?? ""), ("version", record.Version),
            ("state", Convert.ToBase64String(record.State.Span)), ("expires", record.Expires.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)),
            ("ends", ends ?? ""));
        return answer.TryGetProperty("written", out var written) && written.ValueKind == JsonValueKind.True;
    }

    private async Task<JsonElement> AskAsync(string endpoint, CancellationToken ct, params (string Key, string Value)[] fields)
    {
        var options = oidc.Get(OpenIdConnectDefaults.AuthenticationScheme);
        var provider = new Provider(options, logs.CreateLogger(typeof(LeveeSignIn)), environment.IsDevelopment());
        // Unread (discovery unreachable) is a failure to retry; read and naming none is a provider that keeps no sessions.
        bool? named = null;
        string? Find(Microsoft.IdentityModel.Protocols.OpenIdConnect.OpenIdConnectConfiguration configuration)
        {
            var found = Provider.Named(configuration, endpoint);
            named = found is not null;
            return found;
        }
        var asked = await provider.AskAsync(Find, ct, fields);
        return asked switch
        {
            { Status: StatusCodes.Status200OK, Body: { ValueKind: JsonValueKind.Object } body } => body,
            _ when asked.Status == StatusCodes.Status404NotFound || asked.Status == 0 && named == false => throw new NoSessionStoreException(
                "The web's identity provider keeps no sessions for it (it isn't Levee.Identity, or one from before 0.15). Fix: point Identity:Authority at Levee.Identity "
                + "upgraded to this release, or register the web's own store, builder.Services.AddSingleton<IWebSessionStore, YourStore>(), over anything its replicas share "
                + "with an atomic compare-and-swap."),
            _ => throw new HttpRequestException($"The identity provider answered {asked.Status} {asked.Error} to the web's session store."),
        };
    }
}
