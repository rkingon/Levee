using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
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

    /// <summary>Sign-in is invite-only and no pending invitation names the address: nothing was made, and a registration is left to its sweep.</summary>
    Uninvited,
}

/// <summary>What claiming an address came to, and the account it names (<see cref="ClaimOutcome.Made"/>, <see cref="ClaimOutcome.Held"/>).</summary>
internal sealed record Claimed(ClaimOutcome Outcome, IdentityUser? User = null);

/// <summary>What taking a way in off an account came to (<see cref="Accounts.RemoveAsync"/>).</summary>
internal enum Removal
{
    Removed,

    /// <summary>It's the last way in that still works.</summary>
    Kept,

    /// <summary>The request's cookie no longer holds the account's stamp: nothing was taken off.</summary>
    Outdated,
}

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
    /// The app's provisioning of the login that proved it wasn't sent, or didn't commit, so no one was signed in: the login
    /// is the account's, and its next sign-in, or the sweep, sends it again.
    /// </summary>
    Unprovisioned,

    /// <summary>
    /// The app's provisioning refused the login's sign-in (an address outside its tenant's domains), or its decision refused
    /// the person the client the sign-in is for: no one was signed in, and a guest on the browser is still that guest.
    /// </summary>
    Unadmitted,

    /// <summary>The account changed as its sign-in completed, so the count of wrong tries it would end wasn't ended: no one was signed in.</summary>
    Changed,
}

/// <summary>
/// Every sign-in's last step on the provider's pages: the account's cookie, carrying when and how it was proved, which stays as
/// the stamp is checked on each page. A guest on the browser is never carried: its web merges it at its own sign-in. An
/// address is only ever stored confirmed, and only one account holds a confirmed one.
/// </summary>
internal sealed class Accounts(UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, GuestStore guests, TimeProvider time,
    SignInMethods methods, Registrations registrations, LeveeUsersDb db, ExternalSchemes schemes, LoginEvidence evidence, AddressRoutes routes,
    Provisionings provisionings, HeldConnections held, SessionEnds ends, IUserConfirmation<IdentityUser> confirmation, InviteOnlyAdmission invited,
    AccountEndings endings, DevAccounts? dev = null)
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

    /// <summary>
    /// Whether <paramref name="user"/>'s password is followed by the code its token provider makes (<see cref="SignInMethods.SecondFactorBy"/>):
    /// two-factor enabled, and the provider able to make one for it (an authenticator's key set).
    /// </summary>
    public async Task<bool> EnrolledAsync(IdentityUser user) =>
        methods.SecondFactor && methods.SecondFactorProvider is { } provider && await users.GetTwoFactorEnabledAsync(user)
        && (await users.GetValidTwoFactorProvidersAsync(user)).Contains(provider, StringComparer.Ordinal);

    /// <summary>
    /// Whether the provider mapped under <paramref name="name"/> is Identity's own authenticator, which takes its code as a person
    /// types it (spaces, a hyphen) and keeps its key among the account's tokens: an app's own provider under the name, or registered
    /// in its type's place, one derived from it included, is neither.
    /// </summary>
    public static bool IdentitysAuthenticator(IdentityOptions options, IServiceProvider services, string name) =>
        options.Tokens.ProviderMap.TryGetValue(name, out var mapped)
        && (mapped.ProviderInstance ?? services.GetService(mapped.ProviderType))?.GetType() == typeof(AuthenticatorTokenProvider<IdentityUser>);

    /// <summary>What the Logins and Passkeys pages say when the way in asked to go is the last that works (<see cref="Removal.Kept"/>).</summary>
    public const string LastWayIn = "This is the only way you have to sign in, so it stays.";

    /// <summary>How recently a sign-in must have been proved for what changes how the account is reached (a password set, a login added).</summary>
    public static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(10);

    /// <summary>
    /// A wrong guess at <paramref name="holder"/>'s code sent to its <paramref name="channel"/>, as the account holds it confirmed
    /// (<see cref="FailedGuess.At"/>); null where the store keeps no lockout.
    /// </summary>
    public FailedGuess? GuessAt(IdentityUser holder, CodeChannel channel) => users.SupportsUserLockout
        ? FailedGuess.At(holder.Id, channel, (channel == CodeChannel.Email ? holder.Email : holder.PhoneNumber) ?? "", users.Options.Lockout)
        : null;

    /// <summary>
    /// A wrong password, or a wrong second factor after a right one, at <paramref name="holder"/> as it was under
    /// <paramref name="stamp"/> (<see cref="FailedGuess.Proved"/>); null where the store keeps no lockout.
    /// </summary>
    public FailedGuess? GuessAtProved(IdentityUser holder, string? stamp) =>
        users.SupportsUserLockout ? FailedGuess.Proved(holder.Id, stamp, users.Options.Lockout) : null;

    /// <summary>
    /// <paramref name="guess"/> counted on a connection of its own, whether or not the browser waits for the answer (a try it
    /// gave up on was still judged): whether it locked the account out.
    /// </summary>
    public async Task<bool> CountAsync(FailedGuess? guess)
    {
        if (guess is null)
        {
            return false;
        }
        await db.Database.OpenConnectionAsync(CancellationToken.None);
        try
        {
            return await guess.CountAsync((NpgsqlConnection)db.Database.GetDbConnection(), null, time.GetUtcNow(), CancellationToken.None);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    /// <summary>
    /// The account a wrong guess at <paramref name="address"/>'s code counts against, read in <paramref name="transaction"/> on its
    /// own connection (a lookup that took another from the pool while this one holds the challenge's lock could wait on itself):
    /// the one holding it confirmed, as <see cref="HolderAsync(CodeChannel, string, CancellationToken)"/> finds it and as it was
    /// written, never a guest's; null for none, or where the store keeps no lockout.
    /// </summary>
    public async Task<FailedGuess?> GuessedAtAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CodeChannel channel, string address,
        CancellationToken ct)
    {
        if (!users.SupportsUserLockout)
        {
            return null;
        }
        // A guest's account, live or merged away and not yet deleted (GuestAccountAsync), is never one a guess counts against.
        await using var command = new NpgsqlCommand($"""
            select u."Id", {(channel == CodeChannel.Email ? "u.\"Email\"" : "u.\"PhoneNumber\"")},
                   exists (select from identity.levee_guests g where g.subject = u."Id" and (g.promoted_at is null or g.deleted_at is not null))
            from identity."AspNetUsers" u
            where {(channel == CodeChannel.Email ? "u.\"EmailConfirmed\" and u.\"NormalizedEmail\" = $1" : "u.\"PhoneNumberConfirmed\" and u.\"PhoneNumber\" = $1")}
            limit 1
            """, connection, transaction);
        command.Parameters.Add(new() { Value = channel == CodeChannel.Email ? users.NormalizeEmail(address) : address });
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct) || reader.IsDBNull(1) || reader.GetBoolean(2))
        {
            return null;
        }
        var (id, held) = (reader.GetString(0), reader.GetString(1));
        return channel != CodeChannel.Email || Levee.Addresses.Email(held) == address ? FailedGuess.At(id, channel, held, users.Options.Lockout) : null;
    }

    /// <summary>
    /// Whether <paramref name="subject"/> is a guest's account: live, or merged away and not yet deleted. Never one a sign-in
    /// proves, though a guest's user name, its id, can name one; a guest 0.14 promoted in place is the person's now.
    /// </summary>
    public async Task<bool> GuestAccountAsync(string subject, CancellationToken ct) =>
        await guests.FindAsync(subject, ct) is { Live: true } or { DeletedAt: not null };

    /// <summary>The account that holds <paramref name="address"/>, confirmed; null when none does.</summary>
    public Task<IdentityUser?> HolderAsync(CodeChannel channel, string address, CancellationToken ct) => HolderAsync(users, endings, channel, address, ct);

    /// <summary>
    /// The account that holds <paramref name="address"/>, confirmed, as <paramref name="users"/> finds it; null when none does, or
    /// the one that does has ended: a sign-up at the address finishes it (<see cref="ClaimAsync"/>) and makes another.
    /// </summary>
    public static async Task<IdentityUser?> HolderAsync(UserManager<IdentityUser> users, AccountEndings endings, CodeChannel channel, string address,
        CancellationToken ct)
    {
        var normalized = users.NormalizeEmail(address);
        var holder = channel == CodeChannel.Email
            ? await users.Users.Where(u => u.EmailConfirmed && u.NormalizedEmail == normalized).FirstOrDefaultAsync(ct)
            : await users.Users.Where(u => u.PhoneNumberConfirmed && u.PhoneNumber == address).FirstOrDefaultAsync(ct);
        return holder is not null && await endings.EndedAsync(holder.Id, ct) ? null : holder;
    }

    /// <summary>
    /// Whether <paramref name="holder"/> holds <paramref name="address"/> as it's written: Identity finds a holder by its normalized
    /// form, under which two mailboxes a mail server delivers apart (<c>ς</c> and <c>σ</c>) are one, so an email is compared again in
    /// the form sign-in keeps it. A phone number's one form is the one its holder is found by.
    /// </summary>
    public static bool HeldAs(IdentityUser holder, CodeChannel channel, string address) =>
        channel != CodeChannel.Email || Levee.Addresses.Email(holder.Email) == address;

    /// <summary>
    /// Signs <paramref name="user"/> in, proved by <paramref name="method"/>, as themselves: a guest the browser holds is left as
    /// it is, its session going on for the web that holds it, which merges it at its own sign-in. <paramref name="existing"/>
    /// says the branch proved an account that was there before: only that sign-in, of an established person, takes a login this
    /// browser chose to link (<see cref="PendingLogin"/>); any other ends it. <paramref name="endsTries"/> ends the account's
    /// count of wrong passwords and codes, once nothing else can refuse the sign-in they were tries at: a reset that writes holds
    /// to the account as it was read (its concurrency stamp unchanged). <paramref name="spentAt"/>, the channel of a code already
    /// spent at the account's address, ends it as <see cref="EndTriesAsync"/> does.
    /// </summary>
    public async Task<SignedIn> SignInAsync(HttpContext http, IdentityUser user, string method, CancellationToken ct, bool existing = false,
        string? login = null, UserLoginInfo? provisions = null, bool endsTries = false, CodeChannel? spentAt = null)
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
        if (endsTries && users.SupportsUserLockout && !(await users.ResetAccessFailedCountAsync(user)).Succeeded)
        {
            return SignedIn.Changed;
        }
        if (spentAt is { } channel && !await EndTriesAsync(user, channel, ct))
        {
            return SignedIn.Changed;
        }
        var signedIn = await CookieAsync(http, user, method, login: login);
        LoginProofs.Note(http, user.Id, signedIn);
        if (existing && await EstablishedAsync(user, ct) && PendingLogin.Read(http) is { Subject: null } pending
            && (pending with { Subject = user.Id, SignIn = signedIn }).Keep(http))
        {
            http.Items[PendingLogin.Bound] = true;
        }
        else
        {
            PendingLogin.End(http);
        }
        return SignedIn.Yes;
    }

    /// <summary>
    /// Ends <paramref name="user"/>'s count of wrong passwords and codes once a code already spent at its address on
    /// <paramref name="channel"/> proved it and nothing else refuses the sign-in: in one statement over the row, while the account
    /// still holds that address confirmed, holds every confirmation Identity's options require of it, isn't locked out and keeps the
    /// security stamp it was read with; false, ending nothing, once it doesn't. Not held to its concurrency stamp, which a wrong
    /// guess counted meanwhile moves: a spent code is never refused for one that doesn't lock the account. A count it ends moves
    /// that stamp, as a counted guess does, so a write of the account as read can't put the count back.
    /// </summary>
    public async Task<bool> EndTriesAsync(IdentityUser user, CodeChannel channel, CancellationToken ct)
    {
        if (!users.SupportsUserLockout)
        {
            return true;
        }
        // No sign-in is made of an account with no stamp: Identity refuses to write one into its cookie or token.
        if (user.SecurityStamp is not { } stamp)
        {
            return false;
        }
        var (now, moved, required) = (time.GetUtcNow(), Guid.NewGuid().ToString(), users.Options.SignIn);
        // Identity's own confirmation of an account is its email's; an app's own, one derived from Identity's included, stays
        // judged by CanSignInAsync as read.
        var email = required.RequireConfirmedEmail || required.RequireConfirmedAccount && confirmation.GetType() == typeof(DefaultUserConfirmation<IdentityUser>);
        var holding = db.Users.Where(u => u.Id == user.Id && u.SecurityStamp == stamp && !(u.LockoutEnabled && u.LockoutEnd != null && u.LockoutEnd >= now)
            && (!email || u.EmailConfirmed) && (!required.RequireConfirmedPhoneNumber || u.PhoneNumberConfirmed));
        holding = channel == CodeChannel.Email
            ? holding.Where(u => u.EmailConfirmed && u.Email == user.Email)
            : holding.Where(u => u.PhoneNumberConfirmed && u.PhoneNumber == user.PhoneNumber);
        return await holding.ExecuteUpdateAsync(set => set
            .SetProperty(u => u.ConcurrencyStamp, u => u.AccessFailedCount > 0 ? moved : u.ConcurrencyStamp)
            .SetProperty(u => u.AccessFailedCount, 0), ct) == 1;
    }

    /// <summary>
    /// Where a sign-in goes on to: back, an authorization request's way back bound to this sign-in (<see cref="LoginProofs"/>), or by
    /// the confirmation of a login this browser chose to link to the account, which goes on to that same bound address.
    /// </summary>
    public static string Next(HttpContext http, string returnUrl)
    {
        var back = LoginProofs.Bind(http, returnUrl);
        return http.Items.ContainsKey(PendingLogin.Bound) ? $"{http.Request.PathBase}{SignInPages.Of(http).External}?handler=Confirm&returnUrl={Uri.EscapeDataString(back)}" : back;
    }

    /// <summary>A session ended for every client it reached (<see cref="GuestStore.EndSessionAsync"/>): a sign-out's, a revocation's or a grant's.</summary>
    public Task EndSessionAsync(string subject, string session, CancellationToken ct) => guests.EndSessionAsync(subject, session, ct);

    /// <summary>A person whose account was there before: no live guest, no registration still waiting on its code.</summary>
    private async Task<bool> EstablishedAsync(IdentityUser user, CancellationToken ct) =>
        await guests.FindAsync(user.Id, ct) is not { Live: true } && !await registrations.PendingAsync(user.Id, ct);

    /// <summary>
    /// <paramref name="subject"/>, where its account stands; null where it has ended, the rest of it erased first, so what it held
    /// (a login, an address) is free for whoever signs up with it next.
    /// </summary>
    public async Task<string?> UnlessEndedAsync(string subject, CancellationToken ct)
    {
        if (!await endings.EndedAsync(subject, ct))
        {
            return subject;
        }
        await endings.FinishAsync(subject, ct);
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
    /// holds it confirmed is answered instead (<see cref="ClaimOutcome.Held"/>).
    /// </summary>
    public async Task<Claimed> ClaimAsync(CodeChannel channel, string address, IdentityUser? registering, CancellationToken ct)
    {
        // An account ended that still holds the address is finished first, outside the claim, then the claim taken again.
        for (var tries = 0; ; tries++)
        {
            var (claimed, ended) = await ClaimOnceAsync(channel, address, registering, ct);
            if (ended is null)
            {
                return claimed!;
            }
            if (tries > 0)
            {
                return new(ClaimOutcome.Refused);
            }
            await endings.FinishAsync(ended, ct);
        }
    }

    private async Task<(Claimed? Claimed, string? Ended)> ClaimOnceAsync(CodeChannel channel, string address, IdentityUser? registering, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var claim = await AddressClaim.TakeAsync((NpgsqlConnection)db.Database.GetDbConnection(), (NpgsqlTransaction)transaction.GetDbTransaction(),
            users.KeyNormalizer, channel, address, ct);
        if (await claim.HolderAsync(registering?.Id, ct) is { } holder)
        {
            // Ended, or gone as it was read (its finisher ran meanwhile): finished, then claimed again.
            if (await claim.EndedAsync(holder, ct) || await users.FindByIdAsync(holder) is not { } held)
            {
                return (null, holder);
            }
            return (new(ClaimOutcome.Held, held), null);
        }
        // Read under the address's claim, so the account it would make and the invitation it's made for are judged together.
        if (!await invited.AdmitsAsync(address, ct))
        {
            return (new(ClaimOutcome.Uninvited), null);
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
                return (new(ClaimOutcome.Refused), null);
            }
        }
        catch (DbUpdateException e) when (AddressClaim.Conflicted(e))
        {
            await transaction.RollbackAsync(ct);
            db.Entry(user).State = EntityState.Detached;
            return (await HolderAsync(channel, address, ct) is { } winner ? new(ClaimOutcome.Held, winner) : new(ClaimOutcome.Refused), null);
        }
        await transaction.CommitAsync(ct);
        return (new(ClaimOutcome.Made, user), null);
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
    /// password a declared second factor can follow, its code or its enrolled token provider):
    /// the count and the removal under one lock per account, so two pages removing the last two at once leave one. A way the
    /// account doesn't hold (the same removal sent again) is gone already, and nothing moves.
    /// </summary>
    public async Task<Removal> RemoveAsync(HttpContext http, IdentityUser user, Way way, CancellationToken ct)
    {
        // The address router it asks under its lock may read who holds an address, on another connection.
        await using var admitted = await held.AdmitAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended('levee_ways_in:' || {user.Id}, 0))", ct);
        if (await CurrentAsync(http, user, ct) is not { } stamp)
        {
            return Removal.Outdated;
        }
        var keys = await users.GetPasskeysAsync(user);
        var logins = await users.GetLoginsAsync(user);
        if (way switch
            {
                Way.Passkey p => !keys.Any(k => k.CredentialId.AsSpan().SequenceEqual(p.CredentialId)),
                Way.External l => !logins.Any(k => (k.LoginProvider, k.ProviderKey) == (l.Provider, l.Key)),
                _ => true,
            })
        {
            return Removal.Removed;
        }
        var passkeys = methods.PasskeysDeclared
            ? keys.Count(p => way is not Way.Passkey removed || !p.CredentialId.AsSpan().SequenceEqual(removed.CredentialId))
            : 0;
        var standing = 0;
        if (methods.ExternalDeclared)
        {
            // Resolved under the lock, as the rest is counted: a provider withdrawn while this waited is no way in, nor a
            // login whose sign-in would wait on its provisioning.
            foreach (var login in logins)
            {
                if ((way is not Way.External gone || (login.LoginProvider, login.ProviderKey) != (gone.Provider, gone.Key))
                    && await StandingAsync(user.Id, login, ct) == LoginStanding.WayIn)
                {
                    standing++;
                }
            }
        }
        // A confirmed address is a way in only while its route answers none: one its provider holds is that provider's login.
        var addressed = methods.Email is not null && user.EmailConfirmed && await routes.AskAsync(CodeChannel.Email, user.Email, ct) is AddressRoute.None
            // A phone number held in another form than a code's is no code's way in: the code finds its account by that form.
            || methods.Sms is not null && user.PhoneNumberConfirmed && Addresses.Normalize(CodeChannel.Sms, user.PhoneNumber) == user.PhoneNumber
                && await routes.AskAsync(CodeChannel.Sms, user.PhoneNumber, ct) is AddressRoute.None;
        // A password is a way in where nothing follows it, or what follows it can: a code to an address it holds, or the token
        // provider it enrolled.
        var password = methods.PasswordsDeclared && await users.HasPasswordAsync(user) && (!methods.SecondFactor || addressed || await EnrolledAsync(user));
        if (passkeys + standing == 0 && !addressed && !password)
        {
            return Removal.Kept;
        }
        var removed = way switch
        {
            Way.Passkey p => await users.RemovePasskeyAsync(user, p.CredentialId),
            Way.External l => await users.RemoveLoginAsync(user, l.Provider, l.Key),
            _ => IdentityResult.Failed(),
        };
        // Identity moves the stamp for a login taken off but not a passkey; a passkey's removal ends the other sign-ins alike.
        if (removed.Succeeded && way is Way.Passkey)
        {
            removed = await users.UpdateSecurityStampAsync(user);
        }
        if (!removed.Succeeded)
        {
            return Outdated(removed) ? Removal.Outdated : Removal.Kept;
        }
        if (way is Way.External taken)
        {
            // What the dev provider kept for the login ends with it, whichever Host removes it.
            await DevAccounts.ForgetAsync(db, user.Id, taken.Provider, taken.Key, ct);
        }
        await transaction.CommitAsync(ct);
        await KeepSignInAsync(http, user, stamp, ct);
        return Removal.Removed;
    }

    /// <summary>
    /// <paramref name="change"/> made to <paramref name="user"/>'s account by the browser signed in as them, over the account
    /// as it is now and only while its stamp is still the one their cookie carried; null, nothing changed, when it isn't (another
    /// browser, or another tab of this one, moved it since this request's check). A change that moves the stamp, which
    /// ends every other sign-in of the account, keeps this browser's (<see cref="KeepSignInAsync"/>).
    /// </summary>
    public async Task<IdentityResult?> ChangeAsync(HttpContext http, IdentityUser user, Func<IdentityUser, Task<IdentityResult>> change, CancellationToken ct)
    {
        if (await CurrentAsync(http, user, ct) is not { } stamp)
        {
            return null;
        }
        var result = await change(user);
        if (Outdated(result))
        {
            return null;
        }
        if (result.Succeeded)
        {
            await KeepSignInAsync(http, user, stamp, ct);
        }
        return result;
    }

    /// <summary>
    /// <paramref name="user"/> read again, as the account is now, while its stamp is the one the request's cookie carried: the
    /// stamp, or null when the cookie is outdated. Identity's write of a change goes through only over the row as it was read
    /// here (its concurrency stamp), so a stamp another browser moves after this read refuses the change
    /// (<see cref="Outdated"/>), with no lock held while it's made: a password's validators may need a connection of their own.
    /// </summary>
    private async Task<string?> CurrentAsync(HttpContext http, IdentityUser user, CancellationToken ct)
    {
        if (await PresentedCookie.ReadAsync(http) is not { Principal: var cookie } || users.GetUserId(cookie) != user.Id
            || cookie.FindFirst(signIn.Options.ClaimsIdentity.SecurityStampClaimType)?.Value is not { Length: > 0 } carried)
        {
            return null;
        }
        await db.Entry(user).ReloadAsync(ct);
        return db.Entry(user).State != EntityState.Detached && user.SecurityStamp == carried ? carried : null;
    }

    /// <summary>Whether Identity refused a change because the account's row moved since it was read.</summary>
    private bool Outdated(IdentityResult result) =>
        result.Errors.Any(e => e.Code == users.ErrorDescriber.ConcurrencyFailure().Code);

    /// <summary>
    /// The request's own sign-in written again once its change moved the account's stamp past <paramref name="carried"/>: the
    /// same sign-in (its id, when and how it was proved, its lifetime) and every claim its cookie carried, the stamp alone new.
    /// Never for a sign-in found ended (signed out in another tab, which may have signed someone in since). A sign-in or
    /// sign-out another tab makes while this answer is on its way is written over, as every sign-in's own answer is: the
    /// browser's cookie can't be read as the answer arrives.
    /// </summary>
    private async Task KeepSignInAsync(HttpContext http, IdentityUser user, string carried, CancellationToken ct)
    {
        if (user.SecurityStamp == carried || await PresentedCookie.ReadAsync(http) is not { Principal: var presented, Properties: var properties }
            || !properties.Items.TryGetValue(SignInId, out var session) || session is not { Length: > 0 } || await ends.EndedAsync(session, ct))
        {
            return;
        }
        var principal = EvidenceCapture.Copy(presented);
        var type = signIn.Options.ClaimsIdentity.SecurityStampClaimType;
        foreach (var identity in principal.Identities)
        {
            foreach (var old in identity.FindAll(type).ToList())
            {
                identity.RemoveClaim(old);
                var stamped = new Claim(type, user.SecurityStamp!, old.ValueType, old.Issuer, old.OriginalIssuer);
                foreach (var (key, value) in old.Properties)
                {
                    stamped.Properties[key] = value;
                }
                identity.AddClaim(stamped);
            }
        }
        await http.SignInAsync(IdentityConstants.ApplicationScheme, principal, properties);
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
        if (dev is not null)
        {
            await dev.KeepAsync(user.Id, scheme.Name, login.ProviderKey, ct);
        }
        return true;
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

    /// <summary>Whether a cookie's ticket is a guest's.</summary>
    public static bool IsGuest(AuthenticationProperties properties) => properties.Items.TryGetValue(Method, out var method) && method == GuestMethod;

    /// <summary>Whether the cookie's sign-in was proved within <see cref="FreshFor"/>, by a person, not a guest.</summary>
    public bool Fresh(AuthenticationProperties cookie) =>
        Proved(cookie) is { At: var at, Method: not GuestMethod } && time.GetUtcNow() - at <= FreshFor;

    /// <summary>
    /// The account's cookie; <paramref name="login"/> the external login that proved it (<see cref="SignInEvidence"/>), which
    /// Identity's renewal of the ticket keeps with the rest of its properties.
    /// </summary>
    private async Task<string> CookieAsync(HttpContext http, IdentityUser user, string method, string? login = null)
    {
        var properties = Properties(method, login);
        await signIn.SignInAsync(user, properties, method);
        return properties.Items[SignInId]!;
    }

    private AuthenticationProperties Properties(string method, string? login)
    {
        var properties = new AuthenticationProperties { IsPersistent = true };
        properties.Items[AuthTime] = time.GetUtcNow().ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        properties.Items[Method] = method;
        properties.Items[SignInId] = Guid.NewGuid().ToString("N");
        if (login is not null)
        {
            properties.Items[SignInEvidence.Login] = login;
        }
        return properties;
    }

    public static string Proof(CodeChannel channel, string address) => (channel == CodeChannel.Email ? "email:" : "sms:") + address;

    /// <summary>When and how the cookie's sign-in was proved, as its ticket keeps it.</summary>
    public static (DateTimeOffset At, string Method)? Proved(AuthenticationProperties? cookie) =>
        cookie?.Items is { } items && items.TryGetValue(AuthTime, out var at) && long.TryParse(at, out var seconds)
            && items.TryGetValue(Method, out var method) && method is not null
            ? (DateTimeOffset.FromUnixTimeSeconds(seconds), method)
            : null;
}

/// <summary>
/// The browser's sign-in as its protected cookie presented it: the ticket its handler read, copied as it was read, before
/// Identity's stamp check, a validation event of the app's or its claims transformation could change it, principal and
/// properties together, adopted only once the cookie's handler answered success for that very cookie. Every provider action that issues authority, answers a
/// consent, or reads or changes an account takes the account from here, never from the request's user, which the app's
/// transformation may have made anyone's. Each read is a copy of its own.
/// </summary>
internal sealed record PresentedCookie(ClaimsPrincipal Principal, AuthenticationProperties Properties)
{
    /// <summary>The request's cookie sign-in, as it was presented; null where none succeeded.</summary>
    /// <remarks>An account ended signs no one in from here, whatever the Host's validation of the cookie let through.</remarks>
    public static async Task<PresentedCookie?> ReadAsync(HttpContext http)
    {
        var cookie = await http.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        if (cookie is not { Succeeded: true, Ticket.AuthenticationScheme: var scheme } || scheme != IdentityConstants.ApplicationScheme
            || LeveeEvidence.Existing(http)?.CaptureOf(cookie.Properties) is not { Kind: EvidenceKind.Browser } presented)
        {
            return null;
        }
        var read = new PresentedCookie(presented.Claims(), new AuthenticationProperties(presented.Items()));
        var userId = http.RequestServices.GetRequiredService<IOptions<IdentityOptions>>().Value.ClaimsIdentity.UserIdClaimType;
        return !Accounts.IsGuest(read.Properties) && read.Principal.FindFirst(userId)?.Value is { Length: > 0 } subject
            && await http.RequestServices.GetRequiredService<AccountEndings>().EndedAsync(subject, http.RequestAborted)
            ? null
            : read;
    }

    /// <summary>The account the request's cookie names, as it presented it; null where none is signed in.</summary>
    public static async Task<IdentityUser?> AccountAsync(HttpContext http, UserManager<IdentityUser> users) =>
        await ReadAsync(http) is { } cookie ? await users.GetUserAsync(cookie.Principal) : null;
}

/// <summary>
/// A wrong guess at an account's code or password, counted towards its lockout as Identity's <c>AccessFailedAsync</c> counts one
/// (at the limit its lockout's end set and its count begun again, whether or not its lockout is enabled), in one statement over
/// the row as it is, in whatever transaction the guess is recorded in: two guesses at once both count, where Identity's
/// read-then-write loses one to the other's version. Nothing for an account locked out now, as Identity's callers check first,
/// nor for one no longer as the guess found it: holding the guessed address confirmed (<see cref="At"/>), or the stamp it was
/// guessed at under (<see cref="Proved"/>).
/// </summary>
internal sealed class FailedGuess
{
    private readonly string _holder;
    private readonly string _condition;
    private readonly string? _held;
    private readonly LockoutOptions _lockout;

    private FailedGuess(string holder, string condition, string? held, LockoutOptions lockout) =>
        (_holder, _condition, _held, _lockout) = (holder, condition, held, lockout);

    /// <summary>At the code sent to <paramref name="held"/>, an address <paramref name="holder"/> holds confirmed.</summary>
    public static FailedGuess At(string holder, CodeChannel channel, string held, LockoutOptions lockout) => new(holder, channel switch
    {
        CodeChannel.Email => "\"Email\" = $6 and \"EmailConfirmed\"",
        CodeChannel.Sms => "\"PhoneNumber\" = $6 and \"PhoneNumberConfirmed\"",
        _ => throw new ArgumentOutOfRangeException(nameof(channel)),
    }, held, lockout);

    /// <summary>
    /// At the account as it was under <paramref name="stamp"/>: its password, or the second factor its password was proved under
    /// it. A password or an address changed since moves the stamp, and the guess was at no one.
    /// </summary>
    public static FailedGuess Proved(string holder, string? stamp, LockoutOptions lockout) => new(holder, "\"SecurityStamp\" is not distinct from $6", stamp, lockout);

    /// <summary>Counts the guess: true when the account is locked out now, by this guess (nothing is counted for one already locked).</summary>
    public async Task<bool> CountAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, DateTimeOffset now, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand($"""
            update identity."AspNetUsers" set
              "LockoutEnd" = case when "AccessFailedCount" + 1 >= $2 then $3 else "LockoutEnd" end,
              "AccessFailedCount" = case when "AccessFailedCount" + 1 >= $2 then 0 else "AccessFailedCount" + 1 end,
              "ConcurrencyStamp" = $4
            where "Id" = $1 and not ("LockoutEnabled" and "LockoutEnd" is not null and "LockoutEnd" >= $5) and {_condition}
            returning "LockoutEnabled" and "LockoutEnd" is not null and "LockoutEnd" >= $5
            """, connection, transaction);
        command.Parameters.Add(new() { Value = _holder });
        command.Parameters.Add(new() { Value = _lockout.MaxFailedAccessAttempts });
        command.Parameters.Add(new() { Value = now + _lockout.DefaultLockoutTimeSpan });
        command.Parameters.Add(new() { Value = Guid.NewGuid().ToString() });
        command.Parameters.Add(new() { Value = now });
        command.Parameters.Add(new() { Value = (object?)_held ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        return await command.ExecuteScalarAsync(ct) is true;
    }
}
