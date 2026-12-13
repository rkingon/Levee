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
    /// Unpromoted, and never will be by this attempt: another's decided the guest, or it's gone. What this attempt attached is
    /// no one's, so the page takes it off; a decided attempt that only failed to finish keeps its credential for the sweep.
    /// </summary>
    Lost,
}

/// <summary>
/// Every sign-in's last step: a guest's work moved to the account it becomes, or the account it signs into, before the
/// account's cookie is issued, never after; then the cookie, carrying when and how it was proved, which stays as the stamp is
/// checked on each page. An address is only ever stored confirmed, and only one account holds a confirmed one.
/// </summary>
internal sealed class Accounts(UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, GuestStore guests, GuestPromotions promotions,
    IOpenIddictTokenManager tokens, IOpenIddictAuthorizationManager authorizations, TimeProvider time, SignInMethods methods, Registrations registrations,
    LeveeUsersDb db, ExternalSchemes schemes, LoginEvidence evidence, AddressRoutes routes, Provisionings provisionings, SignInDecisions decisions)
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

    /// <summary>The guest this browser is signed in as, read before anything signs anyone in; null when it's no live guest.</summary>
    public async Task<IdentityUser?> GuestAsync(HttpContext http, CancellationToken ct)
    {
        var cookie = await http.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        // A web's server-made guest is that web's cookie's alone: never one a browser signed in here carries in.
        if (cookie.Principal is null || await users.GetUserAsync(cookie.Principal) is not { } user || await guests.FindAsync(user.Id, ct) is not { Web: null } row)
        {
            return null;
        }
        if (row is { Live: true, Member: not null })
        {
            // A promotion decided and not finished: finish it, so nothing is lost; the browser still signs in as whoever it proves.
            await FinishAsync(row, user, ct);
            return null;
        }
        return row.Live ? user : null;
    }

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
    /// once nothing else can refuse the sign-in, so a refused one leaves the guest as it was. <paramref name="returnUrl"/> is
    /// where the sign-in goes on to, which names the client the app is asked about. <paramref name="existing"/> says the
    /// branch proved an account that was there before: only that sign-in, of an established person, takes a login this
    /// browser chose to link (<see cref="PendingLogin"/>); any other ends it.
    /// </summary>
    public async Task<SignedIn> SignInAsync(HttpContext http, IdentityUser user, IdentityUser? guest, string method, string proof, string returnUrl, CancellationToken ct,
        bool existing = false, string? login = null, UserLoginInfo? provisions = null)
    {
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
        if (guest is not null && guest.Id != user.Id)
        {
            // Another browser's guest is no one's account to sign into, nor to move this one's work to.
            if (await guests.FindAsync(user.Id, ct) is { Live: true })
            {
                return SignedIn.NotAllowed;
            }
            // Asked as the client will ask, before the work moves: once it's the person's, a client refusing them would leave
            // it where this browser can't reach it.
            switch (await decisions.AdmitsAsync(http, returnUrl, new SignInAttempt(user.Id, "", method, SignInEvidence.Read(login)) { Session = session }, ct))
            {
                case Admission.Refused:
                    return SignedIn.Unadmitted;
                case Admission.Unanswered:
                    return SignedIn.Undecided;
            }
            if (await guests.DecideAsync(guest.Id, user.Id, proof, ct) is not { } decided || !await FinishAsync(decided, guest, ct))
            {
                return SignedIn.Unpromoted;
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
    /// The guest becomes the account itself, keeping its subject: <paramref name="proof"/> is the credential or address that
    /// verified it. A credential (a passkey, a login, a password) is the caller's to attach before; an address is confirmed
    /// after the app's operation commits, under the reservation the decision holds.
    /// </summary>
    public async Task<SignedIn> PromoteAsync(HttpContext http, IdentityUser guest, string method, string proof, CancellationToken ct, string? keeps = null)
    {
        PendingLogin.End(http);
        if (await guests.DecideAsync(guest.Id, guest.Id, proof, ct, keeps) is not { } decided)
        {
            return SignedIn.Lost;
        }
        if (decided.Member == guest.Id && decided.Proof != proof)
        {
            // Another browser's attempt for the same guest decided it: that one's credential is the account's, and this one's isn't.
            return SignedIn.Lost;
        }
        if (decided.Member != guest.Id)
        {
            // Another browser's verification decided it first: that one stands, and this one signs in as nobody new.
            await FinishAsync(decided, guest, ct);
            return SignedIn.Lost;
        }
        if (!await FinishAsync(decided, guest, ct))
        {
            return SignedIn.Unpromoted;
        }
        var promoted = await users.FindByIdAsync(guest.Id) ?? guest;
        await CookieAsync(http, promoted, method);
        return SignedIn.Yes;
    }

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

    /// <summary>A promotion decided and not finished (a stop between its steps), finished: the sweep's.</summary>
    public Task<bool> ResumeAsync(GuestRow decided, IdentityUser guest, CancellationToken ct) => FinishAsync(decided, guest, ct);

    /// <summary>Sends the decided promotion, and once it's committed finishes it here: the guest promoted in place, or merged and gone.</summary>
    private async Task<bool> FinishAsync(GuestRow decided, IdentityUser guest, CancellationToken ct)
    {
        if (!await promotions.SendAsync(decided, ct))
        {
            return false;
        }
        if (decided.Member == guest.Id)
        {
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
            await RevokeAsync(guest.Id, ct);
            await guests.FinishAsync(guest.Id, removed: false, ct);
            return true;
        }
        await RevokeAsync(guest.Id, ct);
        await guests.FinishAsync(guest.Id, removed: true, ct);
        await users.DeleteAsync(guest);
        return true;
    }

    /// <summary>
    /// The guest's credentials but the one that won its promotion (<paramref name="proof"/>, and a password its registration
    /// set, <paramref name="keeps"/>): another browser's attempt, abandoned or lost, leaves nothing that signs into the person.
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

    /// <summary>The credential a lost promotion's page attached, taken off again (<paramref name="proof"/> names it).</summary>
    public async Task UndoAsync(string subject, string proof)
    {
        if (await users.FindByIdAsync(subject) is not { } user)
        {
            return;
        }
        if (proof.StartsWith("password:", StringComparison.Ordinal) && await users.HasPasswordAsync(user))
        {
            await users.RemovePasswordAsync(user);
        }
        foreach (var passkey in await users.GetPasskeysAsync(user))
        {
            if (proof == "passkey:" + Convert.ToBase64String(passkey.CredentialId))
            {
                await users.RemovePasskeyAsync(user, passkey.CredentialId);
            }
        }
        foreach (var login in await users.GetLoginsAsync(user))
        {
            if (proof == Login(login.LoginProvider, login.ProviderKey))
            {
                await users.RemoveLoginAsync(user, login.LoginProvider, login.ProviderKey);
            }
        }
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
        await signIn.SignInAsync(user, properties, method);
        return id;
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
