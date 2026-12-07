using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Levee.Identity;

/// <summary>
/// A password's registration waiting on its address's code, in <c>identity.levee_registrations</c>: made with its account in one
/// transaction, ended when the code confirms the address, and an account whose code never came removed after
/// <see cref="Lifetime"/>. An account with no confirmed address by design (a passkey's, a login's, a password's where no code
/// is declared) has none, and is kept.
/// </summary>
internal sealed class Registrations(LeveeUsersDb db, UserManager<IdentityUser> users, TimeProvider time)
{
    /// <summary>Past its code's flow by long enough that no browser can still finish it.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    /// <summary>A new account with <paramref name="password"/>, its registration started: both or neither.</summary>
    public async Task<IdentityResult> CreateAsync(IdentityUser user, string password, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var made = await users.CreateAsync(user, password);
        if (!made.Succeeded)
        {
            return made;
        }
        await db.Database.ExecuteSqlAsync($"insert into identity.levee_registrations (subject, started_at) values ({user.Id}, {time.GetUtcNow()})", ct);
        await transaction.CommitAsync(ct);
        return made;
    }

    /// <summary>Whether <paramref name="subject"/> is a registration still waiting on its code.</summary>
    public async Task<bool> PendingAsync(string subject, CancellationToken ct) =>
        await db.Database.SqlQuery<bool>($"select exists (select 1 from identity.levee_registrations where subject = {subject}) as \"Value\"").SingleAsync(ct);

    /// <summary>The registration finished: its address confirmed.</summary>
    public Task EndAsync(string subject, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"delete from identity.levee_registrations where subject = {subject}", ct);

    /// <summary>A registration abandoned for another account's sign-in: its account removed, if it's still only a registration.</summary>
    public Task DiscardAsync(string subject, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            delete from identity."AspNetUsers" u using identity.levee_registrations r
            where r.subject = u."Id" and u."Id" = {subject} and not u."EmailConfirmed" and not u."PhoneNumberConfirmed"
            """, ct);

    /// <summary>The sweep's: every registration past its lifetime and still unconfirmed, its account removed in the same statement that checks it.</summary>
    public async Task SweepAsync(DateTimeOffset now, CancellationToken ct)
    {
        var before = now - Lifetime;
        await db.Database.ExecuteSqlAsync($"""
            delete from identity."AspNetUsers" u using identity.levee_registrations r
            where r.subject = u."Id" and r.started_at < {before} and not u."EmailConfirmed" and not u."PhoneNumberConfirmed"
            """, ct);
        // One confirmed whose row a stop left behind.
        await db.Database.ExecuteSqlAsync($"""
            delete from identity.levee_registrations r using identity."AspNetUsers" u
            where r.subject = u."Id" and (u."EmailConfirmed" or u."PhoneNumberConfirmed")
            """, ct);
    }
}
