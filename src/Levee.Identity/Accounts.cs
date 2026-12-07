using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;

namespace Levee.Identity;

/// <summary>What a sign-in came to.</summary>
internal enum SignedIn
{
    Yes,
    LockedOut,

    /// <summary>The account can't sign in yet (Identity's options ask for a confirmation it lacks).</summary>
    NotAllowed,

    /// <summary>The guest's work didn't move to the member, so no one was signed in: the page says so, and asks again.</summary>
    Unpromoted,
}

/// <summary>
/// Every sign-in's last step: a guest's work moved to the account it becomes, or the account it signs into, before the
/// account's cookie is issued, never after; then the cookie, carrying when and how it was proved, which stays as the stamp is
/// checked on each page. An address is only ever stored confirmed, and only one account holds a confirmed one.
/// </summary>
internal sealed class Accounts(UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, GuestStore guests, GuestPromotions promotions,
    IOpenIddictTokenManager tokens, IOpenIddictAuthorizationManager authorizations, TimeProvider time)
{
    /// <summary>When the cookie's sign-in was proved, kept in its ticket, so a renewed ticket keeps it.</summary>
    public const string AuthTime = "levee.auth_time";

    /// <summary>How the cookie's sign-in was proved: <c>pwd</c>, <c>otp</c>, <c>passkey</c>, <c>external</c>, <c>guest</c>.</summary>
    public const string Method = "levee.amr";

    /// <summary>The guest this browser is signed in as, read before anything signs anyone in; null when it's no live guest.</summary>
    public async Task<IdentityUser?> GuestAsync(HttpContext http, CancellationToken ct)
    {
        var cookie = await http.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        if (cookie.Principal is null || await users.GetUserAsync(cookie.Principal) is not { } user || await guests.FindAsync(user.Id, ct) is not { } row)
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
    public Task<IdentityUser?> HolderAsync(CodeChannel channel, string address, CancellationToken ct)
    {
        var normalized = users.NormalizeEmail(address);
        return channel == CodeChannel.Email
            ? users.Users.Where(u => u.EmailConfirmed && u.NormalizedEmail == normalized).FirstOrDefaultAsync(ct)
            : users.Users.Where(u => u.PhoneNumberConfirmed && u.PhoneNumber == address).FirstOrDefaultAsync(ct);
    }

    /// <summary>
    /// Signs <paramref name="user"/> in, proved by <paramref name="method"/>; a <paramref name="guest"/> on this browser that
    /// isn't them is merged into them first: its work moved by the app's operation, its account removed, its tokens revoked.
    /// </summary>
    public async Task<SignedIn> SignInAsync(HttpContext http, IdentityUser user, IdentityUser? guest, string method, string proof, CancellationToken ct)
    {
        if (users.SupportsUserLockout && await users.IsLockedOutAsync(user))
        {
            return SignedIn.LockedOut;
        }
        if (!await signIn.CanSignInAsync(user))
        {
            return SignedIn.NotAllowed;
        }
        if (guest is not null && guest.Id != user.Id)
        {
            if (await guests.DecideAsync(guest.Id, user.Id, proof, ct) is not { } decided || !await FinishAsync(decided, guest, ct))
            {
                return SignedIn.Unpromoted;
            }
        }
        await CookieAsync(http, user, method);
        return SignedIn.Yes;
    }

    /// <summary>
    /// The guest becomes the account itself, keeping its subject: <paramref name="proof"/> is the credential or address that
    /// verified it. A credential (a passkey, a login, a password) is the caller's to attach before; an address is confirmed
    /// after the app's operation commits, under the reservation the decision holds.
    /// </summary>
    public async Task<SignedIn> PromoteAsync(HttpContext http, IdentityUser guest, string method, string proof, CancellationToken ct)
    {
        if (await guests.DecideAsync(guest.Id, guest.Id, proof, ct) is not { } decided)
        {
            return SignedIn.Unpromoted;
        }
        if (decided.Member != guest.Id)
        {
            // Another browser's verification decided it first: that one stands, and this one signs in as nobody new.
            await FinishAsync(decided, guest, ct);
            return SignedIn.Unpromoted;
        }
        if (!await FinishAsync(decided, guest, ct))
        {
            return SignedIn.Unpromoted;
        }
        var promoted = await users.FindByIdAsync(guest.Id) ?? guest;
        await CookieAsync(http, promoted, method);
        return SignedIn.Yes;
    }

    /// <summary>A new account, of nothing but what verified it; false when Identity refused it.</summary>
    public async Task<IdentityUser?> CreateAsync(CodeChannel? channel, string? address, CancellationToken ct)
    {
        var user = new IdentityUser();
        user.UserName = user.Id;
        if (channel == CodeChannel.Email)
        {
            (user.Email, user.EmailConfirmed) = (address, true);
        }
        else if (channel == CodeChannel.Sms)
        {
            (user.PhoneNumber, user.PhoneNumberConfirmed) = (address, true);
        }
        try
        {
            return (await users.CreateAsync(user)).Succeeded ? user : null;
        }
        catch (DbUpdateException)
        {
            // Another account confirmed the address first.
            return null;
        }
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
            if (Address(decided.Proof) is var (channel, address) && !await ConfirmAsync(guest, channel, address))
            {
                return false;
            }
            // Every cookie and token the guest held ends; the browser that proved it is given its own again.
            await users.UpdateSecurityStampAsync(guest);
            await RevokeAsync(guest.Id, ct);
            await guests.FinishAsync(guest.Id, removed: false, ct);
            return true;
        }
        await RevokeAsync(guest.Id, ct);
        await guests.FinishAsync(guest.Id, removed: true, ct);
        await users.DeleteAsync(guest);
        return true;
    }

    /// <summary><paramref name="user"/> holding <paramref name="address"/>, confirmed; null when another account holds it first.</summary>
    public async Task<IdentityUser?> ConfirmedAsync(IdentityUser user, CodeChannel channel, string address) =>
        await ConfirmAsync(user, channel, address) ? user : null;

    private async Task<bool> ConfirmAsync(IdentityUser user, CodeChannel channel, string address)
    {
        if (channel == CodeChannel.Email)
        {
            (user.Email, user.NormalizedEmail, user.EmailConfirmed) = (address, users.NormalizeEmail(address), true);
        }
        else
        {
            (user.PhoneNumber, user.PhoneNumberConfirmed) = (address, true);
        }
        try
        {
            return (await users.UpdateAsync(user)).Succeeded;
        }
        catch (DbUpdateException)
        {
            return false;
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
    public Task GuestCookieAsync(HttpContext http, IdentityUser guest, TimeSpan lifetime) => CookieAsync(http, guest, "guest", lifetime);

    private async Task CookieAsync(HttpContext http, IdentityUser user, string method, TimeSpan? lifetime = null)
    {
        var properties = new AuthenticationProperties { IsPersistent = true, ExpiresUtc = time.GetUtcNow() + lifetime };
        properties.Items[AuthTime] = time.GetUtcNow().ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        properties.Items[Method] = method;
        await signIn.SignInAsync(user, properties, method);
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
