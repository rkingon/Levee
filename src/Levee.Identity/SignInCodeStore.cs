using System.Security.Cryptography;
using System.Text;
using Levee.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Levee.Identity;

/// <summary>How a code reaches its address.</summary>
internal enum CodeChannel
{
    Email,
    Sms,
}

/// <summary>What a code proves once it's verified: the address it was sent to, for one purpose.</summary>
internal enum CodePurpose
{
    /// <summary>Signing in (or up) as whoever holds the address.</summary>
    SignIn,

    /// <summary>The second factor after a correct password: the user's own confirmed address.</summary>
    SecondFactor,
}

/// <summary>A code issued: the challenge its flow redeems it by, and what's sent.</summary>
internal sealed record IssuedCode(Guid Challenge, SignInCode Code);

/// <summary>What a try at a code came to.</summary>
internal enum Redeemed
{
    /// <summary>The live code, now spent.</summary>
    Yes,

    /// <summary>A live code, and not this one: a failed try, counted.</summary>
    Wrong,

    /// <summary>No live code at all (none sent, expired, spent, or out of tries): no one's guess to count.</summary>
    NoLiveCode,
}

/// <summary>
/// One-time codes in <c>identity.levee_sign_in_codes</c>: kept as an HMAC under a key of their own the key ring protects, so
/// a copy of the table reverses none of them; single use, short-lived, a few tries each, and a few sent per address and per
/// client address an hour.
/// </summary>
internal sealed partial class SignInCodeStore(
    [FromKeyedServices(IdentitySchema.Login)] NpgsqlDataSource identity,
    IDataProtectionProvider protection,
    TimeProvider time,
    ILogger<SignInCodeStore> log)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    public const int Attempts = 5;

    // Never the address: the page answers the same either way, and the log says which limit to look at.
    [LoggerMessage(LogLevel.Warning, "A sign-in code wasn't sent: {Whose} has had its {Count} codes this hour ({Setting}).")]
    private static partial void LogLimited(ILogger logger, string whose, string setting, int count);

    private readonly IDataProtector _keys = protection.CreateProtector("Levee.Identity.SignInCodes");

    /// <summary>
    /// A new code for <paramref name="address"/>, or null when the address or the client has had its hour's codes: the caller
    /// answers the same either way, and the operator reads which in the log.
    /// </summary>
    public async Task<IssuedCode?> IssueAsync(CodeChannel channel, string address, CodePurpose purpose, string? client, int perAddress, int perClient, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        var key = RandomNumberGenerator.GetBytes(32);
        await using var connection = await identity.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        // One issue per address and per client at a time, on every replica, so two at once can't both fit under the hour's count.
        foreach (var held in client is null ? [address] : new[] { address, "client:" + client }.Order(StringComparer.Ordinal).ToArray())
        {
            await using var turn = new NpgsqlCommand("select pg_advisory_xact_lock(hashtextextended('levee_sign_in_codes:' || $1, 0))", connection, transaction);
            turn.Parameters.Add(new() { Value = held });
            await turn.ExecuteNonQueryAsync(ct);
        }
        await using (var count = new NpgsqlCommand("""
            select (select count(*) from identity.levee_sign_in_codes where address = $1 and created_at > $3),
                   (select count(*) from identity.levee_sign_in_codes where client = $2 and created_at > $3)
            """, connection, transaction))
        {
            count.Parameters.Add(new() { Value = address });
            count.Parameters.Add(new() { Value = (object?)client ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
            count.Parameters.Add(new() { Value = now.AddHours(-1) });
            await using var reader = await count.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            if (reader.GetInt64(0) >= perAddress)
            {
                LogLimited(log, "the address", nameof(SignInMethods.CodesPerAddressPerHour), perAddress);
                return null;
            }
            if (client is not null && reader.GetInt64(1) >= perClient)
            {
                LogLimited(log, "the client address", nameof(SignInMethods.CodesPerClientPerHour), perClient);
                return null;
            }
        }
        var expires = now + Lifetime;
        var challenge = Guid.CreateVersion7();
        await using (var insert = new NpgsqlCommand("""
            insert into identity.levee_sign_in_codes (id, address, purpose, client, key, hash, created_at, expires_at)
            values ($1, $2, $3, $4, $5, $6, $7, $8)
            """, connection, transaction))
        {
            insert.Parameters.Add(new() { Value = challenge });
            insert.Parameters.Add(new() { Value = address });
            insert.Parameters.Add(new() { Value = Purpose(channel, purpose) });
            insert.Parameters.Add(new() { Value = (object?)client ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
            insert.Parameters.Add(new() { Value = _keys.Protect(key) });
            insert.Parameters.Add(new() { Value = Hash(key, code) });
            insert.Parameters.Add(new() { Value = now });
            insert.Parameters.Add(new() { Value = expires });
            await insert.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return new IssuedCode(challenge, new SignInCode(address, code, expires));
    }

    /// <summary>
    /// Whether <paramref name="code"/> is the address's latest for the purpose, unexpired, unused and within its tries: true
    /// spends it; one its own flow (<paramref name="challenge"/>) spent already verifies again for that flow. Every try is counted
    /// before it's compared, so tries sent at once can't outnumber the limit.
    /// </summary>
    public async Task<Redeemed> RedeemAsync(Guid challenge, CodeChannel channel, string address, CodePurpose purpose, string code, CancellationToken ct)
    {
        await using var connection = await identity.OpenConnectionAsync(ct);
        Guid id;
        byte[] key, hash;
        await using (var attempt = new NpgsqlCommand($"""
            update identity.levee_sign_in_codes c set attempts = c.attempts + 1
            where c.id = $5 and c.address = $1 and c.purpose = $2 and {Live}
            returning c.id, c.key, c.hash
            """, connection))
        {
            attempt.Parameters.Add(new() { Value = address });
            attempt.Parameters.Add(new() { Value = Purpose(channel, purpose) });
            attempt.Parameters.Add(new() { Value = time.GetUtcNow() });
            attempt.Parameters.Add(new() { Value = Attempts });
            attempt.Parameters.Add(new() { Value = challenge });
            await using var reader = await attempt.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                (id, key, hash) = (reader.GetGuid(0), reader.GetFieldValue<byte[]>(1), reader.GetFieldValue<byte[]>(2));
            }
            else
            {
                id = Guid.Empty;
                (key, hash) = ([], []);
            }
        }
        if (id == Guid.Empty)
        {
            return await AgainAsync(connection, challenge, channel, address, purpose, code, ct);
        }
        byte[] opened;
        try
        {
            opened = _keys.Unprotect(key);
        }
        catch (CryptographicException)
        {
            // A key ring that lost the key: the code can't be checked, so it's spent, never guessed at.
            return Redeemed.NoLiveCode;
        }
        if (!CryptographicOperations.FixedTimeEquals(Hash(opened, Normalized(code)), hash))
        {
            return Redeemed.Wrong;
        }
        // Spent only if it's still the live one: not expired, not superseded by a newer code, since it was tried.
        await using var spend = new NpgsqlCommand($"""
            update identity.levee_sign_in_codes c set consumed_at = $3
            where c.id = $5 and c.address = $1 and c.purpose = $2 and {Live.Replace("c.attempts < $4", "c.attempts <= $4", StringComparison.Ordinal)}
            """, connection);
        spend.Parameters.Add(new() { Value = address });
        spend.Parameters.Add(new() { Value = Purpose(channel, purpose) });
        spend.Parameters.Add(new() { Value = time.GetUtcNow() });
        spend.Parameters.Add(new() { Value = Attempts });
        spend.Parameters.Add(new() { Value = id });
        return await spend.ExecuteNonQueryAsync(ct) == 1 ? Redeemed.Yes : Redeemed.NoLiveCode;
    }

    /// <summary>
    /// The code its own flow (<paramref name="challenge"/>) redeemed already, tried again by that flow, unexpired and within as many
    /// tries again as it had (so the last try's lost answer is asked again too): verified again, so a flow whose answer was lost, or whose sign-in stopped after the code was spent, finishes
    /// without another code. Only the browser that asked for it holds its flow.
    /// </summary>
    private async Task<Redeemed> AgainAsync(NpgsqlConnection connection, Guid challenge, CodeChannel channel, string address, CodePurpose purpose, string code,
        CancellationToken ct)
    {
        await using var again = new NpgsqlCommand("""
            update identity.levee_sign_in_codes c set attempts = c.attempts + 1
            where c.id = $5 and c.address = $1 and c.purpose = $2 and c.consumed_at is not null and c.expires_at > $3 and c.attempts < $4 * 2
            returning c.key, c.hash
            """, connection);
        again.Parameters.Add(new() { Value = address });
        again.Parameters.Add(new() { Value = Purpose(channel, purpose) });
        again.Parameters.Add(new() { Value = time.GetUtcNow() });
        again.Parameters.Add(new() { Value = Attempts });
        again.Parameters.Add(new() { Value = challenge });
        await using var reader = await again.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return Redeemed.NoLiveCode;
        }
        try
        {
            return CryptographicOperations.FixedTimeEquals(Hash(_keys.Unprotect(reader.GetFieldValue<byte[]>(0)), Normalized(code)), reader.GetFieldValue<byte[]>(1))
                ? Redeemed.Yes
                : Redeemed.Wrong;
        }
        catch (CryptographicException)
        {
            return Redeemed.NoLiveCode;
        }
    }

    // Unspent, unexpired, within its tries, and the newest for its address and purpose: a code sent since supersedes it.
    private const string Live = """
        c.consumed_at is null and c.expires_at > $3 and c.attempts < $4
        and not exists (select 1 from identity.levee_sign_in_codes n where n.address = c.address and n.purpose = c.purpose and n.created_at > c.created_at)
        """;

    private static string Normalized(string code) => new([.. code.Where(char.IsAsciiDigit)]);

    private static byte[] Hash(byte[] key, string code) => HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(code));

    private static string Purpose(CodeChannel channel, CodePurpose purpose) => (channel == CodeChannel.Email ? "email:" : "sms:") + purpose switch
    {
        CodePurpose.SignIn => "sign-in",
        CodePurpose.SecondFactor => "second-factor",
        _ => throw new ArgumentOutOfRangeException(nameof(purpose)),
    };
}
