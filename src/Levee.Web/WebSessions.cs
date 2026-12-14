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
    Shape = "Over a provider other than Levee.Identity, builder.Services.AddSingleton<IWebSessionStore, YourStore>() beside AddLeveeSignIn: ReadAsync(key) and WriteAsync(key, expected, record), the write kept only over the version read, atomically, in anything every replica of the web shares (a Redis WATCH or script, a SQL row version); a web over Levee.Identity registers none.",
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
}

/// <summary>A browser's session as a store keeps it: the version the web chose for it, its sealed state, and when it can be dropped.</summary>
public sealed record WebSessionRecord(string Version, ReadOnlyMemory<byte> State, DateTimeOffset Expires);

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

    /// <summary>The credential a sign-in on this browser moved the session to: this one reads as no one from then.</summary>
    public string? MovedTo { get; init; }

    /// <summary>
    /// A sign-in begun from this credential after it moved (its successor's answer never reached the browser): one only, so no
    /// two such sign-ins, each a tick after this one, race for the browser.
    /// </summary>
    public bool Recovered { get; init; }

    /// <summary>Imported from an earlier release's cookie, which reads as this session only until it begins, ends or moves.</summary>
    public bool Imported { get; init; }

    /// <summary>A sign-in carrying this session's guest, still to be answered.</summary>
    public MergeReference? Reference { get; init; }

    /// <summary>The write that made this state, so a write whose answer was lost knows it landed.</summary>
    public string? Write { get; init; }
}

internal sealed record RefreshClaim(string By, DateTimeOffset Until);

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

    /// <summary>A credential whose session is gone (swept, its key ring lost, an earlier release's ended): answered as ended.</summary>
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

    /// <summary>The earlier release's cookie this request read, to delete as its session moves into the store.</summary>
    public bool Legacy { get; set; }
}

/// <summary>
/// The browser's session kept in the store, behind a credential cookie of its own per session
/// (<c>.Levee.Session.&lt;app&gt;.&lt;label&gt;</c>). Only a sign-in writes a credential cookie, a new one each time, so no
/// response can write over another's; the browser's session is the latest-begun of those it sends. Everything else (a
/// renewal, a sign-out, the guard's end, the guest-merge reference) changes the store's record only, conditional on what the
/// request read, and never writes a cookie.
/// </summary>
internal sealed partial class WebSessions(IWebSessionStore store, IDataProtectionProvider protection, TimeProvider time,
    IOptionsMonitor<CookieAuthenticationOptions> cookies, IHostEnvironment environment, ILogger<WebSessions> log)
{
    public const string SignedOut = "signed_out";

    public const string EndedHere = "ended";

    /// <summary>A test's ticket, whole in the earlier release's cookie, read as it is.</summary>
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

    /// <summary>How long a refresh at a provider that doesn't answer a refresh token twice alike is held by its replica.</summary>
    public static readonly TimeSpan ClaimFor = TimeSpan.FromSeconds(10);

    /// <summary>An earlier release's guest-merge reference cookie, read once as its session moves into the store.</summary>
    private const string LegacyReferencePurpose = "Levee.Web.GuestMerge";

    private static readonly object Key = new();

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly IDataProtector _state = protection.CreateProtector("Levee.Web.Session");

    private readonly IDataProtector _credentials = protection.CreateProtector("Levee.Web.Session.Credential");

    /// <summary>Levee.Identity answers a refresh token presented again for a session the same, so any replica may ask with it.</summary>
    public bool Idempotent => store is IdentitySessionStore;

    public static WebSessions Of(HttpContext http) => http.RequestServices.GetRequiredService<WebSessions>();

    private CookieAuthenticationOptions Options => cookies.Get(CookieAuthenticationDefaults.AuthenticationScheme);

    private string Prefix => LeveeCookies.Name(LeveeCookies.Session, environment.ApplicationName) + ".";

    /// <summary>Whether the request sent any session cookie, this release's or an earlier one's.</summary>
    public bool Presents(HttpRequest request) =>
        request.Cookies.Keys.Any(k => k.StartsWith(Prefix, StringComparison.Ordinal)) || Options.Cookie.Name is { } legacy && request.Cookies.ContainsKey(legacy);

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
        foreach (var (name, value) in http.Request.Cookies.Where(c => c.Key.StartsWith(Prefix, StringComparison.Ordinal)))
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
            session.Selected = ordered[0];
            await ReadSelectedAsync(http, session);
            // Older credentials lost to the latest-begun: a later sign-in or a concurrent first one, never the browser's again;
            // retired only once the latest is read and is the browser's own, never on a store that couldn't answer or a latest
            // whose own successor hasn't arrived yet.
            if (session.State is { MovedTo: null })
            {
                foreach (var older in ordered.Skip(1))
                {
                    await RetireAsync(http, older, session.Selected);
                }
            }
            if (Options.Cookie.Name is { } earlier && http.Request.Cookies.ContainsKey(earlier))
            {
                // An earlier release's whole session beside a credential of this one's never outranks it: only its weight is left.
                DeleteLegacy(http);
            }
            return session;
        }
        if (Options.Cookie.Name is { } legacyName && Options.CookieManager.GetRequestCookie(http, legacyName) is { Length: > 0 } legacy)
        {
            session.Legacy = true;
            await ReadLegacyAsync(http, session, legacy);
            return session;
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
    /// An earlier release's cookie: its session moved into the store once, under an id its own ticket names, so every request
    /// that carries any renewal of it finds the one record, and reads as that session only while it's the import's.
    /// </summary>
    private async Task ReadLegacyAsync(HttpContext http, BrowserSession session, string cookie)
    {
        if (Options.TicketDataFormat.Unprotect(cookie) is not { } sealedTicket)
        {
            session.Status = SessionStatus.Ended;
            return;
        }
        AuthenticationTicket? ticket;
        try
        {
            ticket = await StoredAsync(http, sealedTicket);
        }
        catch (Exception e) when (e is not OperationCanceledException || !http.RequestAborted.IsCancellationRequested)
        {
            // Its ticket store couldn't answer: the cookie, maybe a guest's only credential, is kept for the next request.
            Unavailable(e);
            session.Status = SessionStatus.Unavailable;
            return;
        }
        if (ticket is null)
        {
            session.Status = SessionStatus.Ended;
            return;
        }
        if (ticket.Properties.Items.ContainsKey(SelfContainedItem))
        {
            session.Ticket = ticket;
            session.Status = SessionStatus.SelfContained;
            return;
        }
        if (ImportedId(ticket) is not { } id)
        {
            session.Status = SessionStatus.Ended;
            return;
        }
        var credential = new Credential(id, CookieName(id), DateTimeOffset.MinValue);
        session.Selected = credential;
        WebSessionRecord? record;
        try
        {
            record = await store.ReadAsync(credential.Key, http.RequestAborted);
            var now = time.GetUtcNow();
            if (record is null && ticket.Properties.ExpiresUtc is { } over && over <= now)
            {
                session.Status = SessionStatus.NoOne;
                return;
            }
            if (record is null)
            {
                var ends = ticket.Properties.ExpiresUtc ?? now;
                // Begun when its session did, so it never outranks a session begun on this browser since.
                var began = ends - Options.ExpireTimeSpan < now ? ends - Options.ExpireTimeSpan : now;
                var imported = new SessionState
                {
                    Epoch = NewId(),
                    BegunAt = began,
                    Ends = ends,
                    Ticket = TicketSerializer.Default.Serialize(new AuthenticationTicket(ticket.Principal, ticket.Properties, ticket.AuthenticationScheme)),
                    Imported = true,
                    Reference = LegacyReference(http),
                };
                var made = Seal(imported, ends);
                record = await store.WriteAsync(credential.Key, null, made, http.RequestAborted) ? made : await store.ReadAsync(credential.Key, http.RequestAborted);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException || !http.RequestAborted.IsCancellationRequested)
        {
            Unavailable(e);
            session.Status = SessionStatus.Unavailable;
            return;
        }
        session.Record = record;
        if (record is null || Open(record) is not { } state)
        {
            session.Status = SessionStatus.NoOne;
            return;
        }
        if (!state.Imported || state.Ticket is null)
        {
            // It moved on or ended since its import: no one's now, kept only as what a sign-in from it moves on from.
            session.Selected = credential with { BegunAt = state.BegunAt };
            session.State = state;
            session.Status = SessionStatus.NoOne;
            return;
        }
        session.Selected = credential with { BegunAt = state.BegunAt };
        session.Record = record;
        session.State = state;
        session.Ticket = TicketSerializer.Default.Deserialize(state.Ticket);
        session.Status = SessionStatus.Live;
        // Every request carrying the earlier cookie writes the same credential cookie, which never outranks a sign-in since.
        Append(http, session.Selected);
        DeleteLegacy(http);
    }

    /// <summary>An earlier release's ticket, through the cookie's own ticket store where the app had configured one.</summary>
    private async Task<AuthenticationTicket?> StoredAsync(HttpContext http, AuthenticationTicket ticket)
    {
        if (Options.SessionStore is not { } stored)
        {
            return ticket;
        }
        return ticket.Principal.FindFirst("Microsoft.AspNetCore.Authentication.Cookies-SessionId")?.Value is { } key ? await stored.RetrieveAsync(key, http, http.RequestAborted) : null;
    }

    /// <summary>
    /// The id an earlier release's session is imported under: its subject, its provider sign-in and its end as Levee stamped it
    /// at its sign-in in Unix seconds, which no renewal of it changes (the cookie's own expiry is rewritten as it's renewed).
    /// </summary>
    private static string? ImportedId(AuthenticationTicket ticket)
    {
        if (ticket.Principal.FindFirst(LeveeClaims.Subject)?.Value is not { Length: > 0 } subject || ticket.Principal.FindFirst(LeveeClaims.SessionId)?.Value is not { Length: > 0 } sid
            || !ticket.Properties.Items.TryGetValue(LeveeSignIn.EndsItem, out var ends) || ends is not { Length: > 0 })
        {
            return null;
        }
        var named = string.Join('\n', "levee.import", subject, sid, ends);
        return "i" + Base64UrlEncoder.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(named)));
    }

    private MergeReference? LegacyReference(HttpContext http)
    {
        if (!http.Request.Cookies.TryGetValue(LeveeCookies.Name(LeveeCookies.GuestMerge, environment.ApplicationName), out var sealedReference) || sealedReference is null)
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize<string[]>(protection.CreateProtector(LegacyReferencePurpose).Unprotect(sealedReference)) is [var guest, var sid, var transfer, var until]
                && long.TryParse(until, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
                && DateTimeOffset.FromUnixTimeSeconds(seconds) is var deadline && deadline > time.GetUtcNow()
                    ? new(guest, sid, transfer, deadline)
                    : null;
        }
        catch (Exception e) when (e is CryptographicException or JsonException)
        {
            return null;
        }
    }

    /// <summary>An older credential the browser still sends: its session, if still live, ended (it never outranks the latest again), its cookie deleted.</summary>
    private async Task RetireAsync(HttpContext http, Credential older, Credential winner)
    {
        Delete(http, older.Cookie);
        try
        {
            // Moved to the winner: a request still carrying it begins just after it, never above the winner.
            await UpdateAsync(http, older, s => s.MovedTo is not null ? null
                : s with { Ticket = null, Ended = s.Ended ?? EndedHere, MovedTo = winner.Id, Epoch = NewId(), Refreshing = null });
        }
        catch (Exception e) when (e is not OperationCanceledException || !http.RequestAborted.IsCancellationRequested)
        {
            Unavailable(e);
        }
    }

    /// <summary>
    /// The selected credential's record changed by <paramref name="change"/>, which answers null where the record no longer
    /// holds what it's conditional on: read again and asked again whenever another write came first, so a write to fields it
    /// doesn't read never fails it. The state written, or null where it didn't hold; a store that can't answer throws.
    /// </summary>
    public async Task<SessionState?> UpdateAsync(HttpContext http, Credential credential, Func<SessionState, SessionState?> change)
    {
        var ct = http.RequestAborted;
        var write = NewId();
        var record = http.Items[Key] is BrowserSession { Selected: { } selected } session && selected.Id == credential.Id ? session.Record : null;
        for (var tries = 0; tries < 8; tries++)
        {
            record ??= await store.ReadAsync(credential.Key, ct);
            if (record is null || Open(record) is not { } state)
            {
                Forget(http, credential, record);
                return null;
            }
            if (state.Write == write)
            {
                // A write whose answer was lost, landed.
                Remember(http, credential, record, state);
                return state;
            }
            if (change(state) is not { } next)
            {
                // What it no longer holds against is what this request goes on with (a challenge binds to it).
                Remember(http, credential, record, state);
                return null;
            }
            next = next with { Write = write };
            var written = Seal(next, next.Ends);
            bool kept;
            try
            {
                kept = await store.WriteAsync(credential.Key, record.Version, written, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                Unavailable(e);
                record = null;
                continue;
            }
            if (kept)
            {
                Remember(http, credential, written, next);
                return next;
            }
            record = null;
        }
        throw new InvalidOperationException("The web's session store kept answering that another write came first.");
    }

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

    private static void Remember(HttpContext http, Credential credential, WebSessionRecord record, SessionState state)
    {
        if (http.Items[Key] is BrowserSession { Selected: { } selected } session && selected.Id == credential.Id)
        {
            session.Record = record;
            session.State = state;
        }
    }

    /// <summary>
    /// A sign-in: the session begun under a new credential, conditional on the session the request read (<paramref name="from"/>,
    /// at its epoch, or <paramref name="epoch"/>, the one a callback checked): of two sign-ins from one credential, one wins. From
    /// a live or ended session, it moves that session to the new credential, begun after it. From one that moved already (a
    /// sign-in whose answer the browser never had, or a request sent before it arrived), or whose record is gone, it begins
    /// just after the presented credential, before whatever that one moved to, so a stale request never outranks a later
    /// session. The new credential's cookie is written and the presented one's deleted; false, nothing written, where the
    /// browser's session changed since it was read.
    /// </summary>
    public async Task<bool> BeginAsync(HttpContext http, ClaimsPrincipal principal, AuthenticationProperties properties, BrowserSession from, string? epoch = null)
    {
        var now = time.GetUtcNow();
        if (from.Status == SessionStatus.Unavailable)
        {
            return false;
        }
        var read = from.State;
        var onward = from.Selected is not null && read is not { MovedTo: null };
        var begun = from.Selected is not { } previous ? now
            : onward ? previous.BegunAt.AddTicks(1)
            : previous.BegunAt.AddTicks(Moved) is var after && after > now ? after : now;
        var credential = new Credential(NewId(), "", begun);
        credential = credential with { Cookie = CookieName(credential.Id) };
        var ends = properties.ExpiresUtc ?? now + Options.ExpireTimeSpan;
        var state = new SessionState
        {
            Epoch = NewId(),
            BegunAt = begun,
            Ends = ends,
            Ticket = TicketSerializer.Default.Serialize(new AuthenticationTicket(principal, properties, CookieAuthenticationDefaults.AuthenticationScheme)),
        };
        var record = Seal(state, ends);
        try
        {
            if (!await store.WriteAsync(credential.Key, null, record, http.RequestAborted))
            {
                return false;
            }
            if (from.Selected is { } presented)
            {
                var since = epoch ?? read?.Epoch;
                bool held;
                if (read is null)
                {
                    // Its record gone, or one no key ring opens: put in its place, moved, so a second sign-in from it is refused.
                    // Kept as long as the session it begins, so no second one begins from it while that one lives.
                    var moved = new SessionState { Epoch = NewId(), BegunAt = presented.BegunAt, Ends = ends, MovedTo = credential.Id, Recovered = true, Ended = SignedOut, EndedAt = now };
                    held = await store.WriteAsync(presented.Key, from.Record?.Version, Seal(moved, ends), http.RequestAborted);
                }
                else if (read.MovedTo is { } to)
                {
                    held = await UpdateAsync(http, presented, s => s.Epoch != since || s.MovedTo != to || s.Recovered ? null
                        : s with { Epoch = NewId(), Recovered = true, Ends = s.Ends > ends ? s.Ends : ends }) is not null;
                }
                else
                {
                    held = await UpdateAsync(http, presented, s => s.Epoch != since || s.MovedTo is not null ? null
                        : s with { MovedTo = credential.Id, Ticket = null, Reference = null, Refreshing = null, Imported = false, Epoch = NewId() }) is not null;
                }
                if (!held)
                {
                    return false;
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
        if (from.Legacy)
        {
            DeleteLegacy(http);
        }
        Append(http, credential);
        var ticket = new AuthenticationTicket(principal, properties, CookieAuthenticationDefaults.AuthenticationScheme);
        http.Items[Key] = new BrowserSession { Status = SessionStatus.Live, Selected = credential, Record = record, State = state, Ticket = ticket };
        return true;
    }

    /// <summary>
    /// The session's end, conditional on the epoch the request read (and on <paramref name="generation"/>, the refresh that
    /// decided it, where one did), its credential kept: it stays the session every later sign-in on this browser moves on from,
    /// so two of them are ordered by it. False where the session had already ended, moved, begun anew or been refreshed past
    /// since, which this changes nothing of. A test's self-contained session, or an earlier release's cookie, ends by that
    /// cookie's deletion, which can be no other session's.
    /// </summary>
    public async Task<bool> EndAsync(HttpContext http, string reason, long? generation = null)
    {
        var session = await LoadAsync(http);
        if (session.Status == SessionStatus.SelfContained || session.Legacy && session.Status is SessionStatus.Ended or SessionStatus.NoOne)
        {
            if (reason == SignedOut && session is { Legacy: true, Selected: { } imported, State: { } was })
            {
                // A sign-in already on its way with the earlier cookie is refused, as this browser asked to be no one.
                var seen = was.Epoch;
                await UpdateAsync(http, imported, s => s.Epoch != seen ? null : s with { Epoch = NewId() });
            }
            DeleteLegacy(http);
            return session.Status == SessionStatus.SelfContained;
        }
        var now = time.GetUtcNow();
        if (reason == SignedOut && session is { Selected: { } gone, State: null })
        {
            // Its record gone: a signed-out one in its place, so a sign-in started from it before is refused from now.
            // Moved to a successor it can't name (one may live on past this record): a sign-in from it still begins just after it.
            var signedOut = new SessionState { Epoch = NewId(), BegunAt = gone.BegunAt, Ends = now + Options.ExpireTimeSpan, Ended = SignedOut, EndedAt = now, MovedTo = "" };
            await store.WriteAsync(gone.Key, session.Record?.Version, Seal(signedOut, signedOut.Ends), http.RequestAborted);
            return false;
        }
        if (reason == SignedOut && session is { Selected: { } over, State: { Ticket: null } already })
        {
            // Ended or moved already (the guard's end, another tab's sign-out, a sign-in whose answer hasn't arrived): a sign-in
            // started from it before is refused from now, as this browser asked to be no one; where it moved stays as it is.
            var seen = already.Epoch;
            await UpdateAsync(http, over, s => s.Epoch != seen || s.Ticket is not null ? null
                : s.MovedTo is not null ? s with { Epoch = NewId() } : s with { Epoch = NewId(), Ended = SignedOut, Reference = null });
            return false;
        }
        if (session is not { Selected: { } credential, State: { Ticket: not null } read })
        {
            return false;
        }
        var epoch = read.Epoch;
        var ended = await UpdateAsync(http, credential, s => s.Epoch != epoch || s.MovedTo is not null || generation is { } refreshed && s.Generation != refreshed ? null
            : s with
            {
                Ticket = null, Ended = reason, EndedAt = now, Epoch = NewId(), Refreshing = null, Uncertain = false, Imported = false,
                Reference = reason == SignedOut ? null : s.Reference,
            });
        if (ended is null)
        {
            return false;
        }
        session.Ticket = null;
        session.Status = reason == SignedOut ? SessionStatus.NoOne : SessionStatus.Ended;
        return true;
    }

    /// <summary>The selected credential's merge reference, while it lasts.</summary>
    public async Task<MergeReference?> ReferenceAsync(HttpContext http) =>
        (await LoadAsync(http)).State?.Reference is { } reference && reference.Until > time.GetUtcNow() ? reference : null;

    /// <summary>The merge reference kept with the session the request read, conditional on its epoch and on none other kept since.</summary>
    public async Task<bool> KeepReferenceAsync(HttpContext http, MergeReference reference)
    {
        var session = await LoadAsync(http);
        if (session is not { Selected: { } credential, State: { } read })
        {
            return false;
        }
        var epoch = read.Epoch;
        return await UpdateAsync(http, credential, s => s.Epoch != epoch || s.MovedTo is not null
            || s.Reference is { } kept && kept.Until > time.GetUtcNow() && (kept.Guest != reference.Guest || kept.Session != reference.Session) ? null
            : s with { Reference = reference }) is not null;
    }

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

    private WebSessionRecord Seal(SessionState state, DateTimeOffset ends) =>
        new(NewId(), _state.Protect(JsonSerializer.SerializeToUtf8Bytes(state, Json)), (ends > time.GetUtcNow() ? ends : time.GetUtcNow()) + TimeSpan.FromDays(1));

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
    private string CookieName(string id) => Prefix + Base64UrlEncoder.Encode(SHA256.HashData(Encoding.UTF8.GetBytes("label\n" + id)))[..12];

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

    private void DeleteLegacy(HttpContext http)
    {
        if (Options.Cookie.Name is { } legacy)
        {
            Options.CookieManager.DeleteCookie(http, legacy, Options.Cookie.Build(http));
        }
        var reference = LeveeCookies.Name(LeveeCookies.GuestMerge, environment.ApplicationName);
        if (http.Request.Cookies.ContainsKey(reference))
        {
            http.Response.Cookies.Delete(reference, CookieOptions(http));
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
    public async Task<WebSessionRecord?> ReadAsync(string key, CancellationToken ct)
    {
        var answer = await AskAsync("web/session", ct, ("key", key));
        if (answer.TryGetProperty("record", out var record) && record.ValueKind == JsonValueKind.Object)
        {
            return new(record.GetProperty("version").GetString()!, Convert.FromBase64String(record.GetProperty("state").GetString()!),
                DateTimeOffset.FromUnixTimeMilliseconds(record.GetProperty("expires").GetInt64()));
        }
        return null;
    }

    public async Task<bool> WriteAsync(string key, string? expected, WebSessionRecord record, CancellationToken ct)
    {
        var answer = await AskAsync("web/session/write", ct, ("key", key), ("expected", expected ?? ""), ("version", record.Version),
            ("state", Convert.ToBase64String(record.State.Span)), ("expires", record.Expires.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)));
        return answer.TryGetProperty("written", out var written) && written.ValueKind == JsonValueKind.True;
    }

    private async Task<JsonElement> AskAsync(string path, CancellationToken ct, params (string Key, string Value)[] fields)
    {
        var options = oidc.Get(OpenIdConnectDefaults.AuthenticationScheme);
        var provider = new Provider(options, logs.CreateLogger(typeof(LeveeSignIn)), environment.IsDevelopment());
        var asked = await provider.AskAsync(c => Uri.TryCreate(c.TokenEndpoint, UriKind.Absolute, out var token) ? new Uri(token, path).AbsoluteUri : null, ct, fields);
        return asked switch
        {
            { Status: StatusCodes.Status200OK, Body: { ValueKind: JsonValueKind.Object } body } => body,
            { Status: StatusCodes.Status404NotFound } => throw new NoSessionStoreException(
                "The web's identity provider keeps no sessions for it (it isn't Levee.Identity, or one from before 0.15). Fix: point Identity:Authority at Levee.Identity "
                + "upgraded to this release, or register the web's own store, builder.Services.AddSingleton<IWebSessionStore, YourStore>(), over anything its replicas share "
                + "with an atomic compare-and-swap."),
            _ => throw new HttpRequestException($"The identity provider answered {asked.Status} {asked.Error} to the web's session store."),
        };
    }
}
