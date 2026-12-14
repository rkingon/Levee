using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using OpenIddict.Abstractions;

namespace Levee.Identity;

/// <summary>What claiming an address came to (<see cref="Accounts.ClaimAsync"/>).</summary>
internal enum ClaimOutcome
{
    /// <summary>The account made, or the registration confirmed, holds it now.</summary>
    Made,

    /// <summary>Another account held it confirmed already: that one is who the address names.</summary>
    Held,

    /// <summary>Identity refused the account.</summary>
    Refused,
}

/// <summary>What claiming an address came to, and the account it names (<see cref="ClaimOutcome.Made"/>, <see cref="ClaimOutcome.Held"/>).</summary>
internal sealed record Claimed(ClaimOutcome Outcome, IdentityUser? User = null);

/// <summary>Whether an account's external login signs it in now (<see cref="Accounts.StandingAsync"/>).</summary>
internal enum LoginStanding
{
    WayIn,

    /// <summary>Its scheme isn't offered now: withdrawn, or answered by another provider than the one its logins are.</summary>
    Unoffered,

    /// <summary>Its provisioning hasn't committed: waiting, or refused by the app's judgment of its sign-in.</summary>
    Unadmitted,
}

/// <summary>What a sign-in came to.</summary>
internal enum SignedIn
{
    Yes,
    LockedOut,

    /// <summary>The account can't sign in yet (Identity's options ask for a confirmation it lacks).</summary>
    NotAllowed,

    /// <summary>
    /// The browser carries as many sign-ins waiting on their last step as it may, so this one's proof wasn't taken: the page asks
    /// to finish or close one first.
    /// </summary>
    Unpromoted,

    /// <summary>
    /// The app's provisioning of the login that proved it wasn't sent, or didn't commit, so no one was signed in: the login
    /// is the account's, and its next sign-in, or the sweep, sends it again.
    /// </summary>
    Unprovisioned,

    /// <summary>
    /// The app's provisioning refused the login's sign-in (an address outside its tenant's domains), or its decision refused
    /// the person the client the sign-in is for: no one was signed in, and a guest on the browser is still that guest.
    /// </summary>
    Unadmitted,

}

/// <summary>The guest a browser's cookie names, as a sign-in reads it before signing anyone in (<see cref="Accounts.GuestAsync(HttpContext, CancellationToken)"/>).</summary>
internal abstract record BrowserGuest
{
    /// <summary>No guest the sign-in carries: none, a web's, or one moved or gone.</summary>
    public sealed record None : BrowserGuest;

    /// <summary>
    /// A live guest: moved into whoever signs in, at the end of their sign-in, while <paramref name="Session"/>, the cookie's
    /// sign-in that carries it, holds; <paramref name="Until"/> when the cookie stops, whatever renews it, if it does (a native
    /// app's guest's). Null where the cookie names no session.
    /// </summary>
    public sealed record Live(IdentityUser User, string? Session, DateTimeOffset? Until = null) : BrowserGuest;
}

/// <summary>
/// A cookie made ready before it's written (<see cref="Accounts.ReadyHandoffCookieAsync"/>): writing it reads nothing, and its
/// lifetime counts from the write.
/// </summary>
internal sealed record ReadyCookie(string Scheme, ClaimsPrincipal Principal, string Session, Func<AuthenticationProperties> Properties)
{
    public async Task WriteAsync(HttpContext http)
    {
        await http.SignInAsync(Scheme, Principal, Properties());
        http.User = Principal;
    }
}

/// <summary>
/// Every sign-in's last step: a guest's work moved to the account it signs into, made just now or there before, before the
/// account's cookie is issued, never after; then the cookie, carrying when and how it was proved, which stays as the stamp is
/// checked on each page. An address is only ever stored confirmed, and only one account holds a confirmed one.
/// </summary>
internal sealed class Accounts(UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, GuestStore guests, GuestMoveStore moves, GuestMoveFlow flow,
    TimeProvider time, SignInMethods methods, Registrations registrations, LeveeUsersDb db, ExternalSchemes schemes, LoginEvidence evidence, AddressRoutes routes,
    Provisionings provisionings, HeldConnections held)
{
    /// <summary>When the cookie's sign-in was proved, kept in its ticket, so a renewed ticket keeps it.</summary>
    public const string AuthTime = "levee.auth_time";

    /// <summary>How the cookie's sign-in was proved: <c>pwd</c>, <c>otp</c>, <c>passkey</c>, <c>external</c>, <c>guest</c>.</summary>
    public const string Method = "levee.amr";

    /// <summary>
    /// Which sign-in the cookie is: a new one each time anyone signs in, so two in the same second are told apart; the tokens'
    /// session id (<c>sid</c>).
    /// </summary>
    public const string SignInId = "levee.sign_in";

    public const string GuestMethod = "guest";

    /// <summary>How recently a sign-in must have been proved for what changes how the account is reached (a password set, a login added).</summary>
    public static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(10);

    /// <summary>The guest this browser is signed in as, read before anything signs anyone in: read, never changed.</summary>
    public async Task<BrowserGuest> GuestAsync(HttpContext http, CancellationToken ct)
    {
        var cookie = await http.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        // A web's server-made guest is that web's cookie's alone: never one a browser signed in here carries in.
        if (cookie.Principal is null || await users.GetUserAsync(cookie.Principal) is not { } user || await guests.FindAsync(user.Id, ct) is not { Web: null, Live: true })
        {
            return new BrowserGuest.None();
        }
        var items = cookie.Properties?.Items;
        return new BrowserGuest.Live(user, items?.TryGetValue(SignInId, out var session) == true && session is { Length: > 0 } ? session : null,
            items?.TryGetValue(Until, out var until) == true && long.TryParse(until, out var seconds) ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null);
    }

    /// <summary>
    /// Whether <paramref name="subject"/> is a guest's account: live, or merged away and not yet deleted. Never one a sign-in
    /// proves, though a guest's user name, its id, can name one; a guest 0.14 promoted in place is the person's now.
    /// </summary>
    public async Task<bool> GuestAccountAsync(string subject, CancellationToken ct) =>
        await guests.FindAsync(subject, ct) is { Live: true } or { DeletedAt: not null };

    /// <summary>The account that holds <paramref name="address"/>, confirmed; null when none does.</summary>
    public Task<IdentityUser?> HolderAsync(CodeChannel channel, string address, CancellationToken ct) => HolderAsync(users, channel, address, ct);

    /// <summary>The account that holds <paramref name="address"/>, confirmed, as <paramref name="users"/> finds it; null when none does.</summary>
    public static Task<IdentityUser?> HolderAsync(UserManager<IdentityUser> users, CodeChannel channel, string address, CancellationToken ct)
    {
        var normalized = users.NormalizeEmail(address);
        return channel == CodeChannel.Email
            ? users.Users.Where(u => u.EmailConfirmed && u.NormalizedEmail == normalized).FirstOrDefaultAsync(ct)
            : users.Users.Where(u => u.PhoneNumberConfirmed && u.PhoneNumber == address).FirstOrDefaultAsync(ct);
    }

    /// <summary>
    /// Whether <paramref name="holder"/> holds <paramref name="address"/> as it's written: Identity finds a holder by its normalized
    /// form, under which two mailboxes a mail server delivers apart (<c>ς</c> and <c>σ</c>) are one, so an email is compared again in
    /// the form sign-in keeps it. A phone number's one form is the one its holder is found by.
    /// </summary>
    public static bool HeldAs(IdentityUser holder, CodeChannel channel, string address) =>
        channel != CodeChannel.Email || Levee.Addresses.Email(holder.Email) == address;

    /// <summary>
    /// Signs <paramref name="user"/> in, proved by <paramref name="method"/>, going on to <paramref name="returnUrl"/>. Where the
    /// browser holds a guest that isn't them, nothing about the guest is decided here: the proof is recorded as its move
    /// (<see cref="GuestMoves"/>), the guest's cookie left as it is, and the sign-in goes on to its last step, which moves the
    /// guest once nothing can refuse it any more: the authorization request it returns to, a device's approval, or, for the
    /// provider's own pages, Finish. <paramref name="move"/> names that move where the proof is one its flow can be asked for
    /// again (a code's), so asking again finds the same one. <paramref name="existing"/> says the branch proved an account that
    /// was there before: only that sign-in, of an established person, takes a login this browser chose to link
    /// (<see cref="PendingLogin"/>); any other ends it.
    /// </summary>
    public async Task<SignedIn> SignInAsync(HttpContext http, IdentityUser user, BrowserGuest guest, string method, string proof, string returnUrl, CancellationToken ct,
        bool existing = false, string? login = null, UserLoginInfo? provisions = null, (string Id, byte[] Secret)? move = null)
    {
        // A guest is never the account a sign-in proves, whatever credential names it.
        if (await GuestAccountAsync(user.Id, ct))
        {
            return SignedIn.NotAllowed;
        }
        if (users.SupportsUserLockout && await users.IsLockedOutAsync(user))
        {
            return SignedIn.LockedOut;
        }
        if (!await signIn.CanSignInAsync(user))
        {
            return SignedIn.NotAllowed;
        }
        if (provisions is not null && await provisionings.SendAsync(user.Id, provisions.LoginProvider, provisions.ProviderKey, ct) is not ProvisionSent.Done and var unsent)
        {
            return unsent == ProvisionSent.Refused ? SignedIn.Unadmitted : SignedIn.Unprovisioned;
        }
        if (guest is BrowserGuest.Live(var live, { } carried, var until) && live.Id != user.Id)
        {
            return await MoveAsync(http, user, live, carried, until, method, login, returnUrl, existing, move, ct);
        }
        await EndRawGuestAsync(http, ct);
        var signedIn = await CookieAsync(http, user, method, login: login);
        Bind(http, existing && await EstablishedAsync(user, ct), user.Id, signedIn);
        return SignedIn.Yes;
    }

    // A login this browser chose to link, bound to the established person's sign-in, or ended.
    private static void Bind(HttpContext http, bool established, string subject, string signedIn)
    {
        if (established && PendingLogin.Read(http) is { Subject: null } pending && (pending with { Subject = subject, SignIn = signedIn }).Keep(http))
        {
            http.Items[PendingLogin.Bound] = true;
        }
        else
        {
            PendingLogin.End(http);
        }
    }

    /// <summary>How long a proof waits for its sign-in's last step.</summary>
    public static readonly TimeSpan MoveLifetime = TimeSpan.FromHours(1);

    private static readonly object MoveNext = new();

    private async Task<SignedIn> MoveAsync(HttpContext http, IdentityUser user, IdentityUser guest, string carried, DateTimeOffset? until, string method, string? login,
        string returnUrl, bool existing, (string Id, byte[] Secret)? keyed, CancellationToken ct)
    {
        if (GuestMoveFlow.Full(http))
        {
            return SignedIn.Unpromoted;
        }
        var (id, secret) = keyed ?? GuestMoveStore.New();
        var now = time.GetUtcNow();
        // One whose client can't be read is refused before anything's recorded, as its decision would refuse it.
        if (GuestMoveFlow.DestinationOf(http.Request.PathBase, returnUrl) is not { } destination)
        {
            return SignedIn.Unadmitted;
        }
        var expires = until is { } deadline && deadline < now + MoveLifetime ? deadline : now + MoveLifetime;
        var move = await moves.RecordAsync(new GuestMove(id, guest.Id, carried, user.Id, await users.GetSecurityStampAsync(user), Guid.NewGuid().ToString("N"), now,
            method, login, destination, System.Security.Cryptography.SHA256.HashData(secret), null, null, null, GuestMove.Pending, expires), ct);
        flow.Keep(http, move.Id, secret, move.ExpiresAt);
        // A login to link waits for the person's cookie, which only a sign-in on the provider's own pages writes (Finish binds it).
        if (!(existing && destination.StartsWith("local:", StringComparison.Ordinal) && await EstablishedAsync(user, ct)))
        {
            PendingLogin.End(http);
        }
        http.Items[MoveNext] = destination.StartsWith("local:", StringComparison.Ordinal)
            ? $"{SignInPages.Finish}?{GuestMoveFlow.Parameter}={Uri.EscapeDataString(move.Id)}&returnUrl={Uri.EscapeDataString(returnUrl)}"
            : GuestMoveFlow.Carry(returnUrl, move.Id);
        return SignedIn.Yes;
    }

    /// <summary>
    /// Where a sign-in goes on to: its move's last step, the confirmation of a login this browser chose to link to the account,
    /// or back.
    /// </summary>
    public static string Next(HttpContext http, string returnUrl) =>
        http.Items.TryGetValue(MoveNext, out var moving) && moving is string next ? next
        : http.Items.ContainsKey(PendingLogin.Bound) ? $"{SignInPages.External}?handler=Confirm&returnUrl={Uri.EscapeDataString(returnUrl)}" : returnUrl;

    /// <summary>
    /// The person's cookie a move done on the provider's own pages ends in (<see cref="SignInPages.Finish"/>): its own sign-in,
    /// proved when and how its proof was, then a login this browser chose to link, bound to it.
    /// </summary>
    public async Task FinishedCookieAsync(HttpContext http, IdentityUser user, GuestMove move, CancellationToken ct)
    {
        var properties = Properties(move.Method, login: move.Evidence, session: move.MemberSession);
        properties.Items[AuthTime] = move.ProvedAt.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        await signIn.SignInAsync(user, properties, move.Method);
        Bind(http, await EstablishedAsync(user, ct), user.Id, move.MemberSession);
    }

    /// <summary>
    /// The guest's sign-in a cookie about to be written replaces, ended first, where the browser presents one no longer live (its
    /// guest moved or gone, or its session ended): so a move's last step sent before this, and answered after, writes nothing over it.
    /// </summary>
    public async Task EndRawGuestAsync(HttpContext http, CancellationToken ct)
    {
        if (RawSignIn.Guest(http) is var (subject, session))
        {
            await guests.EndSessionAsync(subject, session, null, ct);
        }
    }

    /// <summary>
    /// <paramref name="session"/> of <paramref name="subject"/> ended for every client it reached (<see cref="GuestStore.EndSessionAsync"/>),
    /// and, a guest's, what its moves became: every person's session they made or may make, since a sign-out sent while the browser
    /// still held the guest never leaves the person signed in; pending ones cancelled.
    /// </summary>
    public async Task SignOutAsync(string subject, string session, CancellationToken ct)
    {
        // One transaction, so no stop between them leaves the guest's sign-in ended and what its moves made going on.
        await using var together = await guests.BeginAsync(ct);
        foreach (var (member, memberSession) in await moves.SignedOutAsync(session, together, ct))
        {
            await guests.EndSessionAsync(member, memberSession, null, ct, within: together);
        }
        await guests.EndSessionAsync(subject, session, null, ct, within: together);
        await together.CommitAsync(ct);
    }

    /// <summary>A session ended (<see cref="GuestStore.EndSessionAsync"/>): a revocation's, a grant's, or a web's replacement.</summary>
    public Task<SessionEnd> EndSessionAsync(string subject, string session, CancellationToken ct, string? replacement = null) =>
        guests.EndSessionAsync(subject, session, replacement, ct);

    /// <summary>A person whose account was there before: no live guest, no registration still waiting on its code.</summary>
    private async Task<bool> EstablishedAsync(IdentityUser user, CancellationToken ct) =>
        await guests.FindAsync(user.Id, ct) is not { Live: true } && !await registrations.PendingAsync(user.Id, ct);

    /// <summary>A new account of nothing yet (a login attaches to it); null when Identity refused it.</summary>
    public async Task<IdentityUser?> CreateAsync()
    {
        var user = new IdentityUser();
        user.UserName = user.Id;
        return (await users.CreateAsync(user)).Succeeded ? user : null;
    }

    /// <summary>
    /// <paramref name="address"/> made an account's, confirmed, under its claim (<see cref="AddressClaim"/>): a new account of
    /// nothing but the address, or <paramref name="registering"/>'s, the registration its code confirms. Another account that
    /// holds it confirmed is answered instead (<see cref="ClaimOutcome.Held"/>).
    /// </summary>
    public async Task<Claimed> ClaimAsync(CodeChannel channel, string address, IdentityUser? registering, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var claim = await AddressClaim.TakeAsync((NpgsqlConnection)db.Database.GetDbConnection(), (NpgsqlTransaction)transaction.GetDbTransaction(),
            users.KeyNormalizer, channel, address, ct);
        if (await claim.HolderAsync(registering?.Id, ct) is { } holder)
        {
            return await users.FindByIdAsync(holder) is { } held ? new(ClaimOutcome.Held, held) : new(ClaimOutcome.Refused);
        }
        var user = registering;
        if (user is null)
        {
            user = new IdentityUser();
            user.UserName = user.Id;
        }
        Hold(user, channel, address);
        try
        {
            if (!(registering is null ? await users.CreateAsync(user) : await users.UpdateAsync(user)).Succeeded)
            {
                return new(ClaimOutcome.Refused);
            }
        }
        catch (DbUpdateException e) when (AddressClaim.Conflicted(e))
        {
            await transaction.RollbackAsync(ct);
            db.Entry(user).State = EntityState.Detached;
            return await HolderAsync(channel, address, ct) is { } winner ? new(ClaimOutcome.Held, winner) : new(ClaimOutcome.Refused);
        }
        await transaction.CommitAsync(ct);
        return new(ClaimOutcome.Made, user);
    }

    /// <summary>A credential the Passkeys or Logins page takes off an account.</summary>
    public abstract record Way
    {
        public sealed record Passkey(byte[] CredentialId) : Way;

        public sealed record External(string Provider, string Key) : Way;
    }

    /// <summary>
    /// Takes <paramref name="way"/> off <paramref name="user"/> unless it's the last way in that still works (a declared method,
    /// a scheme still offered whose login's provisioning isn't waiting, a confirmed address no provider is routed for, a
    /// password a declared second factor can follow):
    /// the count and the removal under one lock per account, so two pages removing the last two at once leave one. False when
    /// it stays.
    /// </summary>
    public async Task<bool> RemoveAsync(IdentityUser user, Way way, CancellationToken ct)
    {
        // The address router it asks under its lock may read who holds an address, on another connection.
        await using var admitted = await held.AdmitAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended('levee_ways_in:' || {user.Id}, 0))", ct);
        if (await users.FindByIdAsync(user.Id) is not { } current)
        {
            return false;
        }
        var passkeys = methods.PasskeysDeclared
            ? (await users.GetPasskeysAsync(current)).Count(p => way is not Way.Passkey removed || !p.CredentialId.AsSpan().SequenceEqual(removed.CredentialId))
            : 0;
        var logins = 0;
        if (methods.ExternalDeclared)
        {
            // Resolved under the lock, as the rest is counted: a provider withdrawn while this waited is no way in, nor a
            // login whose sign-in would wait on its provisioning.
            foreach (var login in await users.GetLoginsAsync(current))
            {
                if ((way is not Way.External gone || (login.LoginProvider, login.ProviderKey) != (gone.Provider, gone.Key))
                    && await StandingAsync(current.Id, login, ct) == LoginStanding.WayIn)
                {
                    logins++;
                }
            }
        }
        // A confirmed address is a way in only while its route answers none: one its provider holds is that provider's login.
        var addressed = methods.Email is not null && current.EmailConfirmed && await routes.AskAsync(CodeChannel.Email, current.Email, ct) is AddressRoute.None
            // A phone number held in another form than a code's is no code's way in: the code finds its account by that form.
            || methods.Sms is not null && current.PhoneNumberConfirmed && Addresses.Normalize(CodeChannel.Sms, current.PhoneNumber) == current.PhoneNumber
                && await routes.AskAsync(CodeChannel.Sms, current.PhoneNumber, ct) is AddressRoute.None;
        var password = methods.PasswordsDeclared && await users.HasPasswordAsync(current) && (!methods.SecondFactor || addressed);
        if (passkeys + logins == 0 && !addressed && !password)
        {
            return false;
        }
        var removed = way switch
        {
            Way.Passkey p => await users.RemovePasskeyAsync(current, p.CredentialId),
            Way.External l => await users.RemoveLoginAsync(current, l.Provider, l.Key),
            _ => IdentityResult.Failed(),
        };
        if (!removed.Succeeded)
        {
            return false;
        }
        await transaction.CommitAsync(ct);
        return true;
    }

    /// <summary>
    /// Whether <paramref name="login"/> signs <paramref name="subject"/> in now: its scheme still offered, and nothing of its
    /// provisioning waiting. What <see cref="RemoveAsync"/> counts, and what the Logins page shows beside each login.
    /// </summary>
    public async Task<LoginStanding> StandingAsync(string subject, UserLoginInfo login, CancellationToken ct) =>
        await schemes.FindAsync(login.LoginProvider, ct) is not { } scheme ? LoginStanding.Unoffered
        : await provisionings.SatisfiedAsync(subject, scheme, login.ProviderKey, ct) ? LoginStanding.WayIn
        : LoginStanding.Unadmitted;

    /// <summary>
    /// <paramref name="login"/> of <paramref name="scheme"/> added to <paramref name="user"/> with the provider's
    /// <paramref name="answer"/> it came with, and for a scheme the app provisions, its provisioning waiting with what the
    /// provider said (<paramref name="said"/>, which such a scheme's attachment has unless the account's login was recorded
    /// before) and the email it said (<paramref name="address"/>): all or none. False when the login is another account's, or
    /// its scheme's name another provider's.
    /// </summary>
    public async Task<bool> AttachAsync(IdentityUser user, OfferedScheme scheme, UserLoginInfo login, LoginAnswer? answer, CancellationToken ct, string? said = null,
        string? address = null)
    {
        var provisioned = provisionings.Provisioned(scheme);
        if (provisioned && said is null && !await provisionings.RecordedAsync(user.Id, scheme.Name, login.ProviderKey, ct))
        {
            throw new InvalidOperationException($"{scheme.Name} is provisioned, and its login was attached with nothing the provider said to provision it with.");
        }
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await schemes.HoldAsync(scheme, login.ProviderKey, ct) || !(await users.AddLoginAsync(user, login)).Succeeded)
        {
            return false;
        }
        await evidence.AttachedAsync(user.Id, login, answer, ct);
        if (provisioned)
        {
            await provisionings.HoldAsync(user.Id, scheme, login.ProviderKey, said, address, ct);
        }
        await transaction.CommitAsync(ct);
        return true;
    }

    public static string Login(string provider, string key) => $"login:{provider}:{key}";

    private void Hold(IdentityUser user, CodeChannel channel, string address)
    {
        if (channel == CodeChannel.Email)
        {
            (user.Email, user.NormalizedEmail, user.EmailConfirmed) = (address, users.NormalizeEmail(address), true);
        }
        else
        {
            (user.PhoneNumber, user.PhoneNumberConfirmed) = (address, true);
        }
    }

    /// <summary>A new guest's cookie on this browser, lasting as long as an unused guest does.</summary>
    public Task GuestCookieAsync(HttpContext http, IdentityUser guest, TimeSpan lifetime, string? session = null) =>
        CookieAsync(http, guest, GuestMethod, lifetime, session: session);

    /// <summary>When the cookie stops, whatever renews it: a native app's guest is this browser's only for its sign-in.</summary>
    public const string Until = "levee.until";

    /// <summary>How long a native app's guest holds the system browser for its sign-in.</summary>
    public static readonly TimeSpan HandoffWindow = TimeSpan.FromMinutes(15);

    /// <summary>Whether a cookie's own deadline (<see cref="Until"/>) has passed.</summary>
    public static bool Past(AuthenticationProperties properties, TimeProvider time) =>
        properties.Items.TryGetValue(Until, out var until) && long.TryParse(until, out var seconds)
        && time.GetUtcNow() >= DateTimeOffset.FromUnixTimeSeconds(seconds);

    /// <summary>Whether the cookie's sign-in was proved within <see cref="FreshFor"/>, by a person, not a guest.</summary>
    public bool Fresh(AuthenticateResult cookie) =>
        Proved(cookie) is { At: var at, Method: not GuestMethod } && time.GetUtcNow() - at <= FreshFor;

    /// <summary>
    /// The account's cookie; <paramref name="login"/> the external login that proved it (<see cref="SignInEvidence"/>), which
    /// Identity's renewal of the ticket keeps with the rest of its properties.
    /// </summary>
    private async Task<string> CookieAsync(HttpContext http, IdentityUser user, string method, TimeSpan? lifetime = null, string? login = null,
        string? session = null)
    {
        var properties = Properties(method, lifetime, login, session: session);
        await signIn.SignInAsync(user, properties, method);
        return properties.Items[SignInId]!;
    }

    /// <summary>
    /// A native app's guest's cookie, carried into its sign-in on this browser for <see cref="HandoffWindow"/> and no longer, made
    /// ready to write: its principal read from the store now, so writing it in the replacement's transaction takes no connection.
    /// </summary>
    public Task<ReadyCookie> ReadyHandoffCookieAsync(IdentityUser guest) =>
        ReadyAsync(guest, session => Properties(GuestMethod, HandoffWindow, until: true, session: session));

    /// <summary>A guest's cookie (<see cref="GuestCookieAsync"/>), made ready to write as <see cref="ReadyHandoffCookieAsync"/> is.</summary>
    public Task<ReadyCookie> ReadyGuestCookieAsync(IdentityUser guest, TimeSpan lifetime) => ReadyAsync(guest, session => Properties(GuestMethod, lifetime, session: session));

    // The principal SignInManager would write, so a cookie made ready reads as one it signed in.
    private async Task<ReadyCookie> ReadyAsync(IdentityUser user, Func<string, AuthenticationProperties> properties)
    {
        var principal = await signIn.CreateUserPrincipalAsync(user);
        principal.Identities.First().AddClaim(new Claim(ClaimTypes.AuthenticationMethod, GuestMethod));
        var session = Guid.NewGuid().ToString("N");
        return new(signIn.AuthenticationScheme, principal, session, () => properties(session));
    }

    private AuthenticationProperties Properties(string method, TimeSpan? lifetime = null, string? login = null, bool until = false, string? session = null)
    {
        var properties = new AuthenticationProperties { IsPersistent = true, ExpiresUtc = time.GetUtcNow() + lifetime };
        if (until && properties.ExpiresUtc is { } deadline)
        {
            properties.Items[Until] = deadline.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        properties.Items[AuthTime] = time.GetUtcNow().ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        properties.Items[Method] = method;
        var id = session ?? Guid.NewGuid().ToString("N");
        properties.Items[SignInId] = id;
        if (login is not null)
        {
            properties.Items[SignInEvidence.Login] = login;
        }
        return properties;
    }

    public static string Proof(CodeChannel channel, string address) => (channel == CodeChannel.Email ? "email:" : "sms:") + address;

    /// <summary>When and how the cookie's sign-in was proved, as its ticket keeps it.</summary>
    public static (DateTimeOffset At, string Method)? Proved(AuthenticateResult cookie) =>
        cookie.Properties?.Items is { } items && items.TryGetValue(AuthTime, out var at) && long.TryParse(at, out var seconds)
            && items.TryGetValue(Method, out var method) && method is not null
            ? (DateTimeOffset.FromUnixTimeSeconds(seconds), method)
            : null;
}
