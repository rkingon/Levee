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

    /// <summary>A guest's pending promotion holds it for itself.</summary>
    Reserved,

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

    /// <summary>The guest's work didn't move to the member, so no one was signed in: the page says so, and asks again.</summary>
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

    /// <summary>Whether the app admits the person to the client couldn't be decided just now: no one was signed in, the guest kept.</summary>
    Undecided,

    /// <summary>
    /// The app's <c>Guests(...)</c> operation refused the guest's work: no one was signed in, and the guest is undecided again,
    /// its cookie, tokens and work as they were.
    /// </summary>
    Unmerged,
}

/// <summary>What finishing a guest's decided promotion came to.</summary>
internal enum Finished
{
    /// <summary>The guest's work is its member's, here or by a finisher before.</summary>
    Done,

    /// <summary>The app refused it, here or to a finisher before: the guest is undecided again.</summary>
    Refused,

    /// <summary>Not finished now: decided still, for a finisher after.</summary>
    Unfinished,

    /// <summary>The guest went with another decision since, finished by a finisher before: nothing of this one's to finish.</summary>
    Gone,

    /// <summary>
    /// Decided longer ago than any finisher sends it (<see cref="PromotionSent.Stranded"/>), found so in the guest's turn, where
    /// no send that could still undo it is in flight: an operator's to finish.
    /// </summary>
    Stranded,

    /// <summary>
    /// The guest's session the attempt carried it by ended first (another guest replaced it there, or it signed out): nothing
    /// decided, the guest as it was.
    /// </summary>
    Ended,
}

/// <summary>What ending a session came to (<see cref="Accounts.EndSessionAsync"/>).</summary>
internal enum SessionEnd
{
    /// <summary>
    /// Ended, now or before, as asked: an outright end however it ended (the provider's end of it, idempotent), a replacement
    /// where it ended the session or that same replacement did before, its leave to write that successor over the browser's.
    /// </summary>
    Ended,

    /// <summary>Nothing ended: the guest's merge is decided and unresolved, and a refusal gives the guest back to this session.</summary>
    Pending,

    /// <summary>
    /// Ended before, outright (a sign-out) or by another successor, where a replacement asks: nothing is written, since the
    /// browser may hold another's session since.
    /// </summary>
    Over,
}

/// <summary>The guest a browser's cookie names, as a sign-in reads it before signing anyone in (<see cref="Accounts.GuestAsync(HttpContext, CancellationToken)"/>).</summary>
internal abstract record BrowserGuest
{
    /// <summary>No guest the sign-in carries: none, a web's, or one whose promotion has ended without it.</summary>
    public sealed record None : BrowserGuest;

    /// <summary>
    /// A live guest, undecided: merged into whoever signs in, while <paramref name="Session"/>, the cookie's sign-in that carries
    /// it, holds. Null for one no cookie carries (an earlier release's registration flow names it).
    /// </summary>
    public sealed record Live(IdentityUser User, string? Session) : BrowserGuest;

    /// <summary>
    /// A guest whose promotion is decided and unresolved (another finisher's send in flight, or one that may have committed):
    /// no one signs in on this browser until it is, since a refusal then gives the guest back to this cookie.
    /// </summary>
    public sealed record Pending : BrowserGuest;

    /// <summary>The live guest, if it's one.</summary>
    public IdentityUser? LiveUser => (this as Live)?.User;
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
internal sealed class Accounts(UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, GuestStore guests, GuestPromotions promotions,
    IOpenIddictTokenManager tokens, IOpenIddictAuthorizationManager authorizations, TimeProvider time, SignInMethods methods, Registrations registrations,
    LeveeUsersDb db, ExternalSchemes schemes, LoginEvidence evidence, AddressRoutes routes, Provisionings provisionings, SignInDecisions decisions,
    HeldConnections held)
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

    /// <summary>The guest this browser is signed in as, read before anything signs anyone in.</summary>
    public async Task<BrowserGuest> GuestAsync(HttpContext http, CancellationToken ct)
    {
        var cookie = await http.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        // A web's server-made guest is that web's cookie's alone: never one a browser signed in here carries in.
        if (cookie.Principal is null || await users.GetUserAsync(cookie.Principal) is not { } user || await guests.FindAsync(user.Id, ct) is not { Web: null } row)
        {
            return new BrowserGuest.None();
        }
        return await GuestAsync(user, row, ct, cookie.Properties?.Items.TryGetValue(SignInId, out var session) == true && session is { Length: > 0 } ? session : null);
    }

    /// <summary>
    /// The guest <paramref name="row"/> keeps, as a browser holding <paramref name="user"/> carries it into a sign-in by
    /// <paramref name="session"/>.
    /// </summary>
    public async Task<BrowserGuest> GuestAsync(IdentityUser user, GuestRow row, CancellationToken ct, string? session = null)
    {
        if (row is { Live: true, Member: not null })
        {
            // A promotion decided and not finished: finish it, so nothing is lost. One the app refused leaves the guest undecided,
            // still this browser's; one still unresolved keeps the browser the guest's until it is.
            return await FinishAsync(row, user, ct) switch
            {
                Finished.Refused => new BrowserGuest.Live(user, session),
                Finished.Unfinished => new BrowserGuest.Pending(),
                _ => new BrowserGuest.None(),
            };
        }
        return row.Live ? new BrowserGuest.Live(user, session) : new BrowserGuest.None();
    }

    /// <summary>
    /// The guest a sign-in by this browser carries: its cookie's (<paramref name="guest"/>), or, where it has none, the one an
    /// earlier release's password registration left <paramref name="flow"/> naming (<c>Earlier</c>). That registration set the
    /// password on the guest itself, which ended its cookie: the flow, which only this browser holds, still names the guest,
    /// and isn't a registration of its own. No session carries it.
    /// </summary>
    public async Task<(BrowserGuest Guest, IdentityUser? Earlier)> CarriedAsync(BrowserGuest guest, CodeFlow? flow, CancellationToken ct)
    {
        // Read before its row, so a promotion that lands in between leaves a cookie made from it with a stamp that's no longer the account's.
        if (guest is BrowserGuest.None && flow is { Purpose: CodePurpose.SignIn, Pending: { } registrant } && await users.FindByIdAsync(registrant) is { } earlier
            && await guests.FindAsync(registrant, ct) is { Live: true } row && await GuestAsync(earlier, row, ct) is var carried and not BrowserGuest.None)
        {
            return (carried, earlier);
        }
        return (guest, null);
    }

    /// <summary>
    /// Whether <paramref name="subject"/> is a guest's account: live, or merged away and not yet deleted. Never one a sign-in
    /// proves; a guest an earlier release promoted in place is the person's now.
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
    /// Signs <paramref name="user"/> in, proved by <paramref name="method"/>; a <paramref name="guest"/> on this browser that
    /// isn't them is merged into them, its work moved by the app's operation, its account removed, its tokens revoked: last,
    /// once nothing else can refuse the sign-in, so a refused one leaves the guest as it was, nothing decided. A guest another
    /// attempt decided meanwhile (another browser, by its link) goes where that one decided, finished here, and this sign-in
    /// goes on without it; one whose promotion is still unresolved (<see cref="BrowserGuest.Pending"/>) signs no one in.
    /// <paramref name="returnUrl"/> is
    /// where the sign-in goes on to, which names the client the app is asked about. <paramref name="existing"/> says the
    /// branch proved an account that was there before: only that sign-in, of an established person, takes a login this
    /// browser chose to link (<see cref="PendingLogin"/>); any other ends it.
    /// </summary>
    public async Task<SignedIn> SignInAsync(HttpContext http, IdentityUser user, BrowserGuest guest, string method, string proof, string returnUrl, CancellationToken ct,
        bool existing = false, string? login = null, UserLoginInfo? provisions = null)
    {
        if (guest is BrowserGuest.Pending)
        {
            return SignedIn.Unpromoted;
        }
        // A guest is never the account a sign-in proves: only a credential an earlier release left on one could name it.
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
        var session = Guid.NewGuid().ToString("N");
        if (guest is BrowserGuest.Live(var live, var carried) && live.Id != user.Id)
        {
            // Asked as the client will ask, before the work moves: once it's the person's, a client refusing them would leave
            // it where this browser can't reach it.
            switch (await decisions.AdmitsAsync(http, returnUrl, new SignInAttempt(user.Id, "", method, SignInEvidence.Read(login)) { Session = session }, ct))
            {
                case Admission.Refused:
                    return SignedIn.Unadmitted;
                case Admission.Unanswered:
                    return SignedIn.Undecided;
            }
            // One finished already is another attempt's, its work kept: nothing to finish again, and this sign-in goes on without it.
            switch (await MergeAsync(live, user.Id, proof, carried, ct))
            {
                case (_, null) or (Finished.Unfinished or Finished.Stranded or Finished.Ended, _):
                    return SignedIn.Unpromoted;
                case (Finished.Refused, _):
                    return SignedIn.Unmerged;
            }
        }
        var signedIn = await CookieAsync(http, user, method, login: login, session: session);
        if (existing && PendingLogin.Read(http) is { Subject: null } pending && await EstablishedAsync(user, ct))
        {
            if ((pending with { Subject = user.Id, SignIn = signedIn }).Keep(http))
            {
                http.Items[PendingLogin.Bound] = true;
            }
            else
            {
                PendingLogin.End(http);
            }
        }
        else
        {
            PendingLogin.End(http);
        }
        return SignedIn.Yes;
    }

    /// <summary>Where a sign-in goes on to: the confirmation of a login this browser chose to link to the account, or back.</summary>
    public static string Next(HttpContext http, string returnUrl) =>
        http.Items.ContainsKey(PendingLogin.Bound) ? $"{SignInPages.External}?handler=Confirm&returnUrl={Uri.EscapeDataString(returnUrl)}" : returnUrl;

    /// <summary>A person whose account was there before: no live guest, no registration still waiting on its code.</summary>
    private async Task<bool> EstablishedAsync(IdentityUser user, CancellationToken ct) =>
        await guests.FindAsync(user.Id, ct) is not { Live: true } && !await registrations.PendingAsync(user.Id, ct);

    /// <summary>
    /// The account <paramref name="login"/> signs into: <paramref name="holder"/>, or, where that's a live guest (an earlier
    /// release's in-place promotion that stopped short), a new account of the login's own, which the login moves to with its
    /// provisioning as it was recorded, the guest's stamp unmoved so its sessions and its work go on. Null while that guest's
    /// promotion is decided and not finished.
    /// </summary>
    public async Task<IdentityUser?> OwnAsync(IdentityUser holder, UserLoginInfo login, CancellationToken ct)
    {
        if (await guests.FindAsync(holder.Id, ct) is not { Live: true })
        {
            return holder;
        }
        if (await CreateAsync() is not { } own)
        {
            return null;
        }
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            // Locked as it's read, so no promotion decides the guest, taking the login with it, while the login moves.
            var undecided = await db.Database.SqlQuery<bool>($"""
                select member is null as "Value" from identity.levee_guests where subject = {holder.Id} and promoted_at is null and deleted_at is null for update
                """).ToListAsync(ct);
            // Locked against a provisioning in flight, which holds the login for key share as the guest's: moving its holder
            // alone wouldn't wait for it.
            var held = await db.Database.SqlQuery<string>($"""
                select "UserId" as "Value" from identity."AspNetUserLogins"
                where "UserId" = {holder.Id} and "LoginProvider" = {login.LoginProvider} and "ProviderKey" = {login.ProviderKey} for update
                """).ToListAsync(ct);
            // Moved as rows: Identity's removal would move the guest's stamp, ending its sessions.
            if (undecided is [true] && held is [_] && await db.Database.ExecuteSqlAsync($"""
                update identity."AspNetUserLogins" set "UserId" = {own.Id}
                where "UserId" = {holder.Id} and "LoginProvider" = {login.LoginProvider} and "ProviderKey" = {login.ProviderKey}
                """, ct) == 1)
            {
                await db.Database.ExecuteSqlAsync($"""
                    update identity.levee_provisionings set subject = {own.Id}
                    where subject = {holder.Id} and provider = {login.LoginProvider} and provider_key = {login.ProviderKey} and done_at is null
                    """, ct);
                await transaction.CommitAsync(ct);
                return own;
            }
        }
        await users.DeleteAsync(own);
        return null;
    }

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
    /// holds it confirmed is answered instead (<see cref="ClaimOutcome.Held"/>), and a guest's pending promotion keeps it from both.
    /// </summary>
    public async Task<Claimed> ClaimAsync(CodeChannel channel, string address, IdentityUser? registering, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var claim = await AddressClaim.TakeAsync((NpgsqlConnection)db.Database.GetDbConnection(), (NpgsqlTransaction)transaction.GetDbTransaction(),
            users.KeyNormalizer, channel, address, ct);
        var (holder, reserved) = await claim.StateAsync(registering?.Id, ct);
        if (holder is not null)
        {
            return await users.FindByIdAsync(holder) is { } held ? new(ClaimOutcome.Held, held) : new(ClaimOutcome.Refused);
        }
        if (reserved)
        {
            return new(ClaimOutcome.Reserved);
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

    /// <summary>
    /// Decides <paramref name="guest"/>'s merge into <paramref name="member"/> on <paramref name="proof"/> and finishes it, in the
    /// guest's turn, while <paramref name="session"/>, the guest's session the attempt carried it by, holds (<see cref="Finished.Ended"/>
    /// otherwise). The attempt that makes the decision sends it first, so it alone can undo it once the app refused it with
    /// nothing committed; a finisher after can't tell its send's refusal from one after an earlier send that committed. Answers
    /// the decision as it now is (another attempt's, perhaps), null where none could be made, or its turn didn't come.
    /// </summary>
    public async Task<(Finished Outcome, GuestRow? Decided)> MergeAsync(IdentityUser guest, string member, string proof, string? session, CancellationToken ct)
    {
        GuestRow? decided;
        Finished? settled;
        await using (var turn = await guests.TurnAsync(guest.Id, ct))
        {
            if (turn is null)
            {
                return (Finished.Unfinished, null);
            }
            (decided, var here, var ended) = await turn.DecideAsync(member, proof, session, ct);
            if (decided is null)
            {
                return (ended ? Finished.Ended : Finished.Unfinished, null);
            }
            if (!decided.Live)
            {
                return (decided.Member == member && decided.Proof == proof ? Finished.Done : Finished.Gone, decided);
            }
            settled = await SendInTurnAsync(turn, decided, guest, here, ct);
        }
        return (settled ?? await CompleteAsync(decided, guest, ct), decided);
    }

    /// <summary>
    /// The browser's <paramref name="guest"/> held in its turn while what's done for the browser could take it from the guest
    /// (another guest's cookie written over it, a code that supersedes the one it signs in by), so no merge of it is decided
    /// until that's done: one decided before, the session it's carried by ended since, or a turn that didn't come, is
    /// <c>Pending</c>, the turn let go, and nothing is done.
    /// </summary>
    public async Task<(GuestTurn? Turn, bool Pending)> HoldAsync(BrowserGuest.Live guest, CancellationToken ct)
    {
        // Read first, so a decision whose send holds the turn is refused at once rather than waited on.
        if (await guests.FindAsync(guest.User.Id, ct) is { Live: true, Member: not null })
        {
            return (null, true);
        }
        var turn = await guests.TurnAsync(guest.User.Id, ct);
        if (turn is null)
        {
            return (null, true);
        }
        try
        {
            if (await turn.FindAsync(ct) is { Live: true, Member: not null } || guest.Session is { } session && await turn.EndedAsync(session, ct))
            {
                await turn.DisposeAsync();
                return (null, true);
            }
            return (turn, false);
        }
        catch
        {
            await turn.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// <paramref name="session"/> of <paramref name="subject"/> ended for every client it reached, <paramref name="replacement"/>
    /// the session replacing it on its browser, if one is: a guest's in its turn, as a page replacing it ends it
    /// (<see cref="GuestTurn.EndSessionAsync"/>), so a merge it carries is decided before the end or never.
    /// </summary>
    public async Task<SessionEnd> EndSessionAsync(string subject, string session, CancellationToken ct, string? replacement = null)
    {
        if (await guests.FindAsync(subject, ct) is not { Live: true } row || await users.FindByIdAsync(subject) is not { } guest)
        {
            return await guests.EndSessionAsync(subject, session, replacement, ct) ? SessionEnd.Ended : SessionEnd.Over;
        }
        await using var turn = await UndecidedAsync(guest, row, ct);
        if (turn is null)
        {
            return SessionEnd.Pending;
        }
        return await turn.EndSessionAsync(session, replacement, ct) ? SessionEnd.Ended : SessionEnd.Over;
    }

    /// <summary>
    /// Whether <paramref name="subject"/>, a guest, has no merge decided and unresolved just now, read in its turn: what's ended
    /// of a guest outside a session of its own (a grant the app no longer admits) waits on a merge that could still give it back.
    /// </summary>
    public async Task<bool> UndecidedAsync(string subject, CancellationToken ct)
    {
        if (await guests.FindAsync(subject, ct) is not { Live: true } row || await users.FindByIdAsync(subject) is not { } guest)
        {
            return true;
        }
        await using var turn = await UndecidedAsync(guest, row, ct);
        return turn is not null;
    }

    // The guest's turn, with no merge of it decided and unresolved (one stranded past every send is an operator's); null otherwise.
    // A decision found is refused at once, never waited out: one the app then refuses gives the guest back to what asked.
    private async Task<GuestTurn?> UndecidedAsync(IdentityUser guest, GuestRow row, CancellationToken ct)
    {
        if (row is { Member: not null } && !promotions.Stranded(row))
        {
            return null;
        }
        var turn = await guests.TurnAsync(guest.Id, ct);
        if (turn is null)
        {
            return null;
        }
        try
        {
            if (await turn.FindAsync(ct) is { Live: true, Member: not null } decided && !promotions.Stranded(decided))
            {
                await turn.DisposeAsync();
                return null;
            }
            return turn;
        }
        catch
        {
            await turn.DisposeAsync();
            throw;
        }
    }

    /// <summary>A promotion decided and not finished (a stop between its steps), finished: the sweep's, and a web's merge's.</summary>
    public Task<Finished> ResumeAsync(GuestRow decided, IdentityUser guest, CancellationToken ct) => FinishAsync(decided, guest, ct);

    private async Task<Finished> FinishAsync(GuestRow decided, IdentityUser guest, CancellationToken ct)
    {
        Finished? settled;
        await using (var turn = await guests.TurnAsync(guest.Id, ct))
        {
            if (turn is null)
            {
                return Finished.Unfinished;
            }
            settled = await SendInTurnAsync(turn, decided, guest, first: false, ct);
        }
        return settled ?? await CompleteAsync(decided, guest, ct);
    }

    /// <summary>
    /// In the guest's <paramref name="turn"/>, sends the decided promotion: null once it's committed, to complete after the turn,
    /// since nothing undoes a promotion that committed and completing it takes connections of its own. Only its
    /// <paramref name="first"/> send undoes it, refused.
    /// </summary>
    private async Task<Finished?> SendInTurnAsync(GuestTurn turn, GuestRow decided, IdentityUser guest, bool first, CancellationToken ct)
    {
        // Read again in the turn: a finisher before it may have finished, undone or replaced the decision.
        var now = await turn.FindAsync(ct);
        if (now is not { Live: true } || now.Member != decided.Member || now.Proof != decided.Proof || now.DecidedAt != decided.DecidedAt)
        {
            return now switch
            {
                { Live: false } when now.Member == decided.Member && now.Proof == decided.Proof => Finished.Done,
                { Live: false } or null => Finished.Gone,
                { Member: null } => Finished.Refused,
                _ => Finished.Unfinished,
            };
        }
        return await promotions.SendAsync(decided, ct) switch
        {
            PromotionSent.Moved => null,
            PromotionSent.Refused when first => await turn.UndecideAsync(decided, ct) ? Finished.Refused : Finished.Unfinished,
            PromotionSent.Stranded => Finished.Stranded,
            _ => Finished.Unfinished,
        };
    }

    /// <summary>
    /// A committed promotion finished here: the guest merged and gone, or, decided by an earlier release (a Host of it still
    /// running, or stopped before it finished), promoted in place.
    /// </summary>
    private async Task<Finished> CompleteAsync(GuestRow decided, IdentityUser guest, CancellationToken ct)
    {
        if (decided.Member == guest.Id)
        {
            return await InPlaceAsync(decided, guest, ct) ? Finished.Done : Finished.Unfinished;
        }
        await RevokeAsync(guest.Id, ct);
        await guests.MergedAsync(guest.Id, ct);
        await users.DeleteAsync(guest);
        return Finished.Done;
    }

    /// <summary>
    /// An earlier release's promotion in place, finished: under its guest's row, locked, so of two finishers (the sweep, the
    /// browser's next page) only the first ends the guest's sessions, never the person's the second finds signed in by then.
    /// </summary>
    private async Task<bool> InPlaceAsync(GuestRow decided, IdentityUser guest, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var unfinished = await db.Database.SqlQuery<bool>($"""
            select true as "Value" from identity.levee_guests where subject = {guest.Id} and promoted_at is null and deleted_at is null for update
            """).ToListAsync(ct);
        if (unfinished is not [true])
        {
            return true;
        }
        // Read again: the page's copy is stale once a credential was attached.
        if (await users.FindByIdAsync(guest.Id) is not { } promoted || !await StripAsync(promoted, decided.Proof, decided.Keeps))
        {
            return false;
        }
        if (Address(decided.Proof) is var (channel, address) && !await ConfirmAsync(promoted, channel, address))
        {
            return false;
        }
        // Every cookie and token the guest held ends; the browser that proved it is given its own again.
        if (!(await users.UpdateSecurityStampAsync(promoted)).Succeeded)
        {
            return false;
        }
        // On the transaction's own connection: OpenIddict's managers would take another while this one is held.
        await db.Database.ExecuteSqlAsync($"""
            update identity."OpenIddictAuthorizations" set "Status" = {OpenIddictConstants.Statuses.Revoked}, "ConcurrencyToken" = gen_random_uuid()::text
            where "Subject" = {guest.Id} and "Status" is distinct from {OpenIddictConstants.Statuses.Revoked}
            """, ct);
        await db.Database.ExecuteSqlAsync($"""
            update identity."OpenIddictTokens" set "Status" = {OpenIddictConstants.Statuses.Revoked}, "ConcurrencyToken" = gen_random_uuid()::text
            where "Subject" = {guest.Id} and "Status" is distinct from {OpenIddictConstants.Statuses.Revoked}
            """, ct);
        await db.Database.ExecuteSqlAsync($"update identity.levee_guests set promoted_at = {time.GetUtcNow()} where subject = {guest.Id}", ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    /// <summary>
    /// An earlier release's in-place promotion: the guest's credentials but the one that won it (<paramref name="proof"/>, and a
    /// password its registration set, <paramref name="keeps"/>), so another browser's attempt, abandoned or lost, leaves nothing
    /// that signs into the person.
    /// </summary>
    private async Task<bool> StripAsync(IdentityUser user, string? proof, string? keeps)
    {
        if (keeps != "password" && proof?.StartsWith("password:", StringComparison.Ordinal) != true && await users.HasPasswordAsync(user)
            && !(await users.RemovePasswordAsync(user)).Succeeded)
        {
            return false;
        }
        foreach (var passkey in await users.GetPasskeysAsync(user))
        {
            if (proof != "passkey:" + Convert.ToBase64String(passkey.CredentialId) && !(await users.RemovePasskeyAsync(user, passkey.CredentialId)).Succeeded)
            {
                return false;
            }
        }
        foreach (var login in await users.GetLoginsAsync(user))
        {
            if (proof != Login(login.LoginProvider, login.ProviderKey) && !(await users.RemoveLoginAsync(user, login.LoginProvider, login.ProviderKey)).Succeeded)
            {
                return false;
            }
        }
        return true;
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

    private async Task<bool> ConfirmAsync(IdentityUser user, CodeChannel channel, string address)
    {
        Hold(user, channel, address);
        try
        {
            return (await users.UpdateAsync(user)).Succeeded;
        }
        catch (DbUpdateException)
        {
            return false;
        }
    }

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

    private async Task RevokeAsync(string subject, CancellationToken ct)
    {
        await foreach (var authorization in authorizations.FindBySubjectAsync(subject, ct))
        {
            await authorizations.TryRevokeAsync(authorization, ct);
        }
        await tokens.RevokeBySubjectAsync(subject, ct);
    }

    /// <summary>A new guest's cookie on this browser, lasting as long as an unused guest does.</summary>
    public Task GuestCookieAsync(HttpContext http, IdentityUser guest, TimeSpan lifetime, string? session = null) =>
        CookieAsync(http, guest, GuestMethod, lifetime, session: session);

    /// <summary>When the cookie stops, whatever renews it: a native app's guest is this browser's only for its sign-in.</summary>
    public const string Until = "levee.until";

    /// <summary>How long a native app's guest holds the system browser for its sign-in.</summary>
    public static readonly TimeSpan HandoffWindow = TimeSpan.FromMinutes(15);

    /// <summary>A native app's guest, carried into its sign-in on this browser for <see cref="HandoffWindow"/> and no longer.</summary>
    public Task HandoffCookieAsync(HttpContext http, IdentityUser guest) => CookieAsync(http, guest, GuestMethod, HandoffWindow, until: true);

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
        bool until = false, string? session = null)
    {
        var properties = Properties(method, lifetime, login, until, session);
        await signIn.SignInAsync(user, properties, method);
        return properties.Items[SignInId]!;
    }

    /// <summary>
    /// A native app's guest's cookie (<see cref="HandoffCookieAsync"/>), made ready to write: its principal read from the store
    /// now, so writing it in a guest's turn takes no connection.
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

    /// <summary>The address a proof names (<c>email:ada@example.com</c>, <c>sms:+15550100</c>), or null for a credential's.</summary>
    public static (CodeChannel, string)? Address(string? proof) => proof switch
    {
        ['e', 'm', 'a', 'i', 'l', ':', .. var email] => (CodeChannel.Email, email),
        ['s', 'm', 's', ':', .. var phone] => (CodeChannel.Sms, phone),
        _ => null,
    };

    public static string Proof(CodeChannel channel, string address) => (channel == CodeChannel.Email ? "email:" : "sms:") + address;

    /// <summary>When and how the cookie's sign-in was proved, as its ticket keeps it.</summary>
    public static (DateTimeOffset At, string Method)? Proved(AuthenticateResult cookie) =>
        cookie.Properties?.Items is { } items && items.TryGetValue(AuthTime, out var at) && long.TryParse(at, out var seconds)
            && items.TryGetValue(Method, out var method) && method is not null
            ? (DateTimeOffset.FromUnixTimeSeconds(seconds), method)
            : null;
}
