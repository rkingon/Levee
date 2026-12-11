using System.Security.Cryptography;
using System.Text;
using Levee.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.Identity;

/// <summary>
/// A guest's way back from another browser, or after its cookie is cleared: a link it keeps, its key's HMAC kept in
/// <c>identity.levee_guests</c> under a key of its own the key ring protects, so a copy of the table opens no guest. One link
/// per guest, a new one ending the last; it ends with the guest (promoted, merged, removed), and using it is using the guest.
/// A guest a web started server-to-server has none: it's held by that web's cookie alone.
/// </summary>
internal sealed class GuestReturns([FromKeyedServices(IdentitySchema.Login)] NpgsqlDataSource identity, IDataProtectionProvider protection,
    SignInMethods methods, TimeProvider time)
{
    private readonly IDataProtector _keys = protection.CreateProtector("Levee.Identity.GuestReturns");

    /// <summary>
    /// Still a guest, as the sweep would keep it: undecided, used or started within its lifetime, or holding a token of its own
    /// unexpired (a web refreshing it). The sweep removes a guest exactly when this no longer holds.
    /// </summary>
    public const string Live = """
        g.member is null and g.promoted_at is null and g.deleted_at is null
        and (coalesce(g.used_at, g.created_at) >= @cutoff
             or exists (select 1 from identity."OpenIddictTokens" t where t."Subject" = g.subject and t."Status" = 'valid' and t."ExpirationDate" > @now))
        """;

    /// <summary>A new link's key for <paramref name="guest"/>, back to <paramref name="client"/>'s web at <paramref name="returnUrl"/>; null when it's no live guest.</summary>
    public async Task<string?> MakeAsync(string guest, string client, string returnUrl, CancellationToken ct)
    {
        var secret = RandomNumberGenerator.GetBytes(32);
        var key = RandomNumberGenerator.GetBytes(32);
        await using var command = identity.CreateCommand($"""
            update identity.levee_guests g set return_key = @key, return_hash = @hash, return_client = @client, return_url = @url
            where g.subject = @subject and g.web_client is null and {Live}
            """);
        command.Parameters.AddWithValue("key", _keys.Protect(key));
        command.Parameters.AddWithValue("hash", HMACSHA256.HashData(key, secret));
        command.Parameters.AddWithValue("client", client);
        command.Parameters.AddWithValue("url", returnUrl);
        command.Parameters.AddWithValue("subject", guest);
        Window(command);
        return await command.ExecuteNonQueryAsync(ct) == 1 ? $"{guest}.{Convert.ToBase64String(secret).TrimEnd('=').Replace('+', '-').Replace('/', '_')}" : null;
    }

    /// <summary>
    /// The guest a link's key opens, used now (which keeps it as long again), and the web it goes back to; null for a key that
    /// isn't its guest's latest, or a guest that's gone, decided or past its lifetime.
    /// </summary>
    public async Task<(string Guest, string Client, string ReturnUrl)?> RedeemAsync(string link, CancellationToken ct)
    {
        if (link.Split('.') is not [var guest, var encoded] || Secret(encoded) is not { } secret)
        {
            return null;
        }
        byte[] key;
        await using (var read = identity.CreateCommand("select return_key from identity.levee_guests where subject = $1 and return_key is not null"))
        {
            read.Parameters.Add(new() { Value = guest });
            if (await read.ExecuteScalarAsync(ct) is not byte[] kept)
            {
                return null;
            }
            try
            {
                key = _keys.Unprotect(kept);
            }
            catch (CryptographicException)
            {
                return null;
            }
        }
        await using var command = identity.CreateCommand($"""
            update identity.levee_guests g set used_at = @now
            where g.subject = @subject and g.return_hash = @hash and g.web_client is null and {Live}
            returning g.return_client, g.return_url
            """);
        command.Parameters.AddWithValue("subject", guest);
        command.Parameters.AddWithValue("hash", HMACSHA256.HashData(key, secret));
        Window(command);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? (guest, reader.GetString(0), reader.GetString(1)) : null;
    }

    private void Window(NpgsqlCommand command)
    {
        var now = time.GetUtcNow();
        command.Parameters.AddWithValue("cutoff", now - methods.GuestLifetime);
        command.Parameters.AddWithValue("now", now.UtcDateTime);
    }

    private static byte[]? Secret(string encoded)
    {
        var padded = encoded.Replace('-', '+').Replace('_', '/');
        padded += new string('=', (4 - padded.Length % 4) % 4);
        try
        {
            return Convert.FromBase64String(padded) is { Length: 32 } secret ? secret : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
