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

    /// <summary>
    /// Nothing is sent: the code is one the account's own token provider makes (an authenticator app), and the challenge's
    /// "address" is the account.
    /// </summary>
    Authenticator,
}

/// <summary>What a code proves once it's verified: the address it was sent to, for one purpose.</summary>
internal enum CodePurpose
{
    /// <summary>Signing in (or up) as whoever holds the address.</summary>
    SignIn,

    /// <summary>The second factor after a correct password: the user's own confirmed address.</summary>
    SecondFactor,
}

/// <summary>A code issued: the challenge its flow redeems it by, and what's sent; its code null where the app's vendor makes it.</summary>
internal sealed record IssuedCode(Guid Challenge, string Address, DateTimeOffset Expires, string? Code);

/// <summary>
/// What asking for a code came to: the code, or none, and whether it was the visitor's hour's count that refused it. An address's
/// count refusing it is told no one: it answers as a code sent.
/// </summary>
internal sealed record CodeIssue(IssuedCode? Code, bool VisitorRefused = false);

/// <summary>A try counted at a vendor's code: the vendor's reference to it, or null where none came (its send failed, or hasn't answered).</summary>
internal sealed record TriedCode(string? Reference);

/// <summary>What a try at a code came to. Its default spends nothing.</summary>
internal enum Redeemed
{
    /// <summary>No live code at all (none sent, expired, spent, superseded, or out of tries): no one's guess to count.</summary>
    NoLiveCode,

    /// <summary>The live code, now spent.</summary>
    Yes,

    /// <summary>A live code, and not this one: a failed try, counted.</summary>
    Wrong,

    /// <summary>As <see cref="Wrong"/>, and the try counted against the account is the one that locked it.</summary>
    Locked,

    /// <summary>A vendor's code no one judged (it was never sent, or the vendor couldn't be asked): the try counted, no one's guess.</summary>
    Unjudged,
}

/// <summary>
/// One-time codes in <c>identity.levee_sign_in_codes</c>: kept as an HMAC under a key of their own the key ring protects, so
/// a copy of the table reverses none of them, or, where the app's vendor makes them, as the vendor's reference alone; single use,
/// short-lived, a few tries each, and a few sent per address and per client address an hour.
/// </summary>
internal sealed partial class SignInCodeStore(
    [FromKeyedServices(IdentitySchema.Login)] NpgsqlDataSource identity,
    IDataProtectionProvider protection,
    TimeProvider time,
    ILogger<SignInCodeStore> log)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    /// <summary>The purpose, and the start of the address, of a client's request for a code: counted, never a code.</summary>
    private const string Requests = "client-request:";

    public const int Attempts = 5;

    // Never the address: the page answers the same either way, and the log says which limit to look at.
    [LoggerMessage(LogLevel.Warning, "A sign-in code wasn't sent: {Whose} has had its {Count} codes this hour ({Setting}).")]
    private static partial void LogLimited(ILogger logger, string whose, string setting, int count);

    [LoggerMessage(LogLevel.Warning, "A sign-in code was tried whose key this Host's Data Protection key ring can't open, so it signed no one in: "
        + "the Host that issued it seals under another key ring or another application name, and every code it sends fails here. "
        + "Fix: one key ring every replica shares, under one application name, services.AddDataProtection().SetApplicationName(\"<your-app>\").PersistKeysTo...(...).")]
    private static partial void LogUnopened(ILogger logger);

    private readonly IDataProtector _keys = protection.CreateProtector("Levee.Identity.SignInCodes");

    /// <summary>
    /// A new code for <paramref name="address"/>, or none when the client or the address has had its hour's codes: the operator
    /// reads which in the log, and only the client's is the caller's to tell.
    /// </summary>
    /// <param name="vendors">Whether the app's vendor makes the code and checks it: nothing is made here, and its reference comes with <see cref="AttachAsync"/>.</param>
    public async Task<CodeIssue> IssueAsync(CodeChannel channel, string address, CodePurpose purpose, string? client, int perAddress, int perClient, CancellationToken ct,
        bool vendors = false)
    {
        await using var connection = await identity.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var issue = await IssueAsync(connection, transaction, channel, address, purpose, client, perAddress, perClient, ct, vendors);
        if (!issue.VisitorRefused)
        {
            await transaction.CommitAsync(ct);
        }
        return issue;
    }

    /// <summary>
    /// A challenge for the second factor <paramref name="account"/>'s own token provider answers: nothing is sent, so no hour's
    /// count holds it; its tries, its life and its single use are a code's.
    /// </summary>
    public async Task<Guid> ChallengeAsync(string account, CancellationToken ct) =>
        (await IssueAsync(CodeChannel.Authenticator, Account(account), CodePurpose.SecondFactor, null, int.MaxValue, int.MaxValue, ct)).Code!.Challenge;

    /// <summary>A challenge for a code no one was sent, made as an issued one's is, so the flow it names says nothing of which.</summary>
    public static Guid Unissued() => Guid.CreateVersion7();

    // Never an address a code is sent to, whatever an account's id is (an adopted one's may be an email): every Host counts an
    // address's codes by it alone.
    private static string Account(string account) => "account:" + account;

    /// <summary>
    /// As <see cref="IssueAsync(CodeChannel, string, CodePurpose, string?, int, int, CancellationToken, bool)"/>, within
    /// <paramref name="transaction"/>, which the caller commits: what the code is issued for is written with it or not at all.
    /// </summary>
    public async Task<CodeIssue> IssueAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CodeChannel channel, string address, CodePurpose purpose,
        string? client, int perAddress, int perClient, CancellationToken ct, bool vendors = false)
    {
        var code = vendors ? null : RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        var key = RandomNumberGenerator.GetBytes(32);
        // One issue per address and per client at a time, on every replica, so two at once can't both fit under the hour's count.
        foreach (var held in client is null ? [address] : new[] { address, "client:" + client }.Order(StringComparer.Ordinal).ToArray())
        {
            await TurnAsync(connection, transaction, held, ct);
        }
        // Read in its turn: a count that waited for it counts what was issued meanwhile, as of then.
        var now = time.GetUtcNow();
        if (client is not null)
        {
            // What a page may tell the client of its own count is read from its requests alone, each recorded whatever came of it:
            // never from what was sent, which an address's count (or a Host before 0.20, recording none of its refusals) decides.
            await using var requests = new NpgsqlCommand("""
                select count(*) from identity.levee_sign_in_codes where address = $1 and purpose = $2 and created_at > $3
                """, connection, transaction);
            requests.Parameters.Add(new() { Value = Requests + client });
            requests.Parameters.Add(new() { Value = Requests });
            requests.Parameters.Add(new() { Value = now.AddHours(-1) });
            if ((long)(await requests.ExecuteScalarAsync(ct))! >= perClient)
            {
                LogLimited(log, "the client address", nameof(SignInMethods.CodesPerClientPerHour), perClient);
                return new(null, VisitorRefused: true);
            }
            // No client of its own, so a Host's count of codes sent to a client never counts it; already expired, it's no code.
            await using var request = new NpgsqlCommand("""
                insert into identity.levee_sign_in_codes (id, address, purpose, client, key, hash, created_at, expires_at)
                values ($1, $2, $3, null, '\x00', '\x00', $4, $4)
                """, connection, transaction);
            request.Parameters.Add(new() { Value = Guid.CreateVersion7() });
            request.Parameters.Add(new() { Value = Requests + client });
            request.Parameters.Add(new() { Value = Requests });
            request.Parameters.Add(new() { Value = now });
            await request.ExecuteNonQueryAsync(ct);
        }
        // The newest stamp for an address and purpose is its one live code (Live), on every replica, whatever its clock reads. So a
        // code is stamped after the last one, by a microsecond (Postgres's resolution) at least, even where that one came from a
        // replica whose clock runs ahead: the code issued last is the live one, and never two. A vendor's is stamped after the address's
        // last of any purpose, since a reference the vendor answers twice goes to the one issued last (AttachAsync).
        var stamped = now;
        await using (var latest = new NpgsqlCommand("select max(created_at) from identity.levee_sign_in_codes where address = $1 and (purpose = $2 or $3)",
            connection, transaction))
        {
            latest.Parameters.Add(new() { Value = address });
            latest.Parameters.Add(new() { Value = Purpose(channel, purpose) });
            latest.Parameters.Add(new() { Value = vendors });
            await using var reader = await latest.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct) && !reader.IsDBNull(0) && reader.GetFieldValue<DateTimeOffset>(0).AddTicks(10) is var after && after > stamped)
            {
                stamped = after;
            }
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
                return new(null);
            }
            // Codes sent to the client, counted as a Host before 0.20 counts them too, answered as a code sent.
            if (client is not null && reader.GetInt64(1) >= perClient)
            {
                LogLimited(log, "the client address", nameof(SignInMethods.CodesPerClientPerHour), perClient);
                return new(null);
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
            insert.Parameters.Add(new() { Value = code is null ? Vendors : Hash(key, code) });
            insert.Parameters.Add(new() { Value = stamped });
            insert.Parameters.Add(new() { Value = expires });
            await insert.ExecuteNonQueryAsync(ct);
        }
        return new(new IssuedCode(challenge, address, expires, code));
    }

    private static async Task TurnAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string held, CancellationToken ct)
    {
        await using var turn = new NpgsqlCommand("select pg_advisory_xact_lock(hashtextextended('levee_sign_in_codes:' || $1, 0))", connection, transaction);
        turn.Parameters.Add(new() { Value = held });
        await turn.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// The vendor's <paramref name="reference"/> to the code it sent for <paramref name="challenge"/>, kept so a try can be judged.
    /// A vendor may answer one it's still holding for the address (a code sent again), its digits the same: it's the newest
    /// challenge's alone, taken off any other, whatever browser or purpose asked. False, keeping none, where the challenge is no
    /// longer live, a newer one has it, or one spent it: that code proved the address once.
    /// </summary>
    public async Task<bool> AttachAsync(Guid challenge, string address, string reference, CancellationToken ct)
    {
        await using var connection = await identity.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await TurnAsync(connection, transaction, address, ct);
        // Read before any other is touched: a superseded challenge's late answer would take the reference from a live one for nothing.
        await using (var live = new NpgsqlCommand($"select 1 from identity.levee_sign_in_codes c where c.id = $1 and c.address = $2 and {Live}", connection, transaction))
        {
            live.Parameters.Add(new() { Value = challenge });
            live.Parameters.Add(new() { Value = address });
            live.Parameters.Add(new() { Value = time.GetUtcNow() });
            live.Parameters.Add(new() { Value = Attempts });
            if (await live.ExecuteScalarAsync(ct) is null)
            {
                return false;
            }
        }
        await using (var taken = new NpgsqlCommand("""
            update identity.levee_sign_in_codes o set reference = null from identity.levee_sign_in_codes c
            where c.id = $3 and o.address = $1 and o.reference = $2 and o.id <> $3 and o.consumed_at is null and o.created_at <= c.created_at
            """, connection, transaction))
        {
            taken.Parameters.Add(new() { Value = address });
            taken.Parameters.Add(new() { Value = reference });
            taken.Parameters.Add(new() { Value = challenge });
            await taken.ExecuteNonQueryAsync(ct);
        }
        await using var attach = new NpgsqlCommand("""
            update identity.levee_sign_in_codes c set reference = $2
            where c.id = $3 and c.address = $1 and c.hash = ''::bytea and c.reference is null and c.consumed_at is null
              and not exists (select 1 from identity.levee_sign_in_codes o where o.address = $1 and o.reference = $2)
            """, connection, transaction);
        attach.Parameters.Add(new() { Value = address });
        attach.Parameters.Add(new() { Value = reference });
        attach.Parameters.Add(new() { Value = challenge });
        if (await attach.ExecuteNonQueryAsync(ct) != 1)
        {
            return false;
        }
        await transaction.CommitAsync(ct);
        return true;
    }

    /// <summary>
    /// Whether <paramref name="code"/> is the address's latest for the purpose, unexpired, unused and within its tries: true
    /// spends it, and only as <paramref name="proved"/> says (<see cref="RedeemAsync(NpgsqlConnection, NpgsqlTransaction, Guid, CodeChannel, string, CodePurpose, string, CancellationToken, ValueTuple{string, string}?)"/>).
    /// Every try is counted before it's compared, so tries sent at once can't outnumber the limit, and a wrong one against
    /// <paramref name="guess"/> with it. A try judged wrong isn't the browser's to stop: one it gave up on is counted all the same.
    /// </summary>
    public async Task<Redeemed> RedeemAsync(Guid challenge, CodeChannel channel, string address, CodePurpose purpose, string code, CancellationToken ct,
        FailedGuess? guess = null, (string Account, string Stamp)? proved = null)
    {
        await using var connection = await identity.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var redeemed = await RedeemAsync(connection, transaction, challenge, channel, address, purpose, code, ct, proved);
        if (redeemed != Redeemed.Wrong)
        {
            await transaction.CommitAsync(ct);
            return redeemed;
        }
        var locked = guess is not null && await guess.CountAsync(connection, transaction, time.GetUtcNow(), CancellationToken.None);
        await transaction.CommitAsync(CancellationToken.None);
        return locked ? Redeemed.Locked : redeemed;
    }

    /// <summary>
    /// As <see cref="RedeemAsync(Guid, CodeChannel, string, CodePurpose, string, CancellationToken, FailedGuess?, ValueTuple{string, string}?)"/>, within
    /// <paramref name="transaction"/>, so what a spent code proves is written with its spending or not at all. With
    /// <paramref name="proved"/>, it's spent only while that account still holds that stamp and isn't locked out.
    /// </summary>
    public async Task<Redeemed> RedeemAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid challenge, CodeChannel channel, string address,
        CodePurpose purpose, string code, CancellationToken ct, (string Account, string Stamp)? proved = null)
    {
        Guid id;
        byte[] key, hash;
        await using (var attempt = new NpgsqlCommand($"""
            update identity.levee_sign_in_codes c set attempts = c.attempts + 1
            where c.id = $5 and c.address = $1 and c.purpose = $2 and {Live}
            returning c.id, c.key, c.hash
            """, connection, transaction))
        {
            attempt.Parameters.Add(new() { Value = address });
            attempt.Parameters.Add(new() { Value = Purpose(channel, purpose) });
            attempt.Parameters.Add(new() { Value = time.GetUtcNow() });
            attempt.Parameters.Add(new() { Value = Attempts });
            attempt.Parameters.Add(new() { Value = challenge });
            await using var reader = await attempt.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
            {
                return Redeemed.NoLiveCode;
            }
            (id, key, hash) = (reader.GetGuid(0), reader.GetFieldValue<byte[]>(1), reader.GetFieldValue<byte[]>(2));
        }
        // Its vendor's to judge, on a Host that no longer asks one.
        if (hash.Length == 0)
        {
            return Redeemed.NoLiveCode;
        }
        byte[] opened;
        try
        {
            opened = _keys.Unprotect(key);
        }
        catch (CryptographicException)
        {
            // A key ring that lost the key: the code can't be checked, so it's spent, never guessed at.
            LogUnopened(log);
            return Redeemed.NoLiveCode;
        }
        if (!CryptographicOperations.FixedTimeEquals(Hash(opened, Normalized(code)), hash))
        {
            return Redeemed.Wrong;
        }
        return await SpendAsync(connection, transaction, id, address, Purpose(channel, purpose), proved, ct);
    }

    /// <summary>
    /// A try at a code the app's vendor made: counted before it's judged, and judged by <paramref name="judge"/> with no connection
    /// of sign-in's held, since the vendor may take its time. Once counted it isn't the browser's to stop. Right spends the code
    /// only if <paramref name="open"/> still answers yes (the address's route, which may have changed meanwhile), and as
    /// <paramref name="proved"/> says; only the vendor's own word that it's wrong counts <paramref name="guess"/>.
    /// </summary>
    public async Task<Redeemed> RedeemAsync(Guid challenge, CodeChannel channel, string address, CodePurpose purpose,
        Func<string, Task<SignInCodeVerdict?>> judge, Func<Task<bool>> open, FailedGuess? guess, (string Account, string Stamp)? proved, CancellationToken ct)
    {
        string? reference;
        await using (var connection = await identity.OpenConnectionAsync(ct))
        {
            if (await TryAsync(connection, null, challenge, channel, address, purpose, ct) is not { } tried)
            {
                return Redeemed.NoLiveCode;
            }
            reference = tried.Reference;
        }
        switch (reference is null ? null : await judge(reference))
        {
            case SignInCodeVerdict.Right when await open():
                await using (var connection = await identity.OpenConnectionAsync(CancellationToken.None))
                await using (var transaction = await connection.BeginTransactionAsync(CancellationToken.None))
                {
                    var redeemed = await UnspentAsync(connection, transaction, challenge, address, reference!, CancellationToken.None)
                        ? await SpendAsync(connection, transaction, challenge, address, Purpose(channel, purpose), proved, CancellationToken.None, reference)
                        : Redeemed.NoLiveCode;
                    await transaction.CommitAsync(CancellationToken.None);
                    return redeemed;
                }
            case SignInCodeVerdict.Wrong:
                await using (var connection = await identity.OpenConnectionAsync(CancellationToken.None))
                await using (var transaction = await connection.BeginTransactionAsync(CancellationToken.None))
                {
                    var locked = guess is not null && await UnspentAsync(connection, transaction, challenge, address, reference!, CancellationToken.None)
                        && await guess.CountAsync(connection, transaction, time.GetUtcNow(), CancellationToken.None);
                    await transaction.CommitAsync(CancellationToken.None);
                    return locked ? Redeemed.Locked : Redeemed.Wrong;
                }
            case SignInCodeVerdict.Expired:
                return Redeemed.NoLiveCode;
            default:
                return Redeemed.Unjudged;
        }
    }

    /// <summary>A try counted against the live code <paramref name="challenge"/> names, its vendor's to judge by the reference answered; null for none.</summary>
    public async Task<TriedCode?> TryAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid challenge, CodeChannel channel, string address,
        CodePurpose purpose, CancellationToken ct)
    {
        await using var attempt = new NpgsqlCommand($"""
            update identity.levee_sign_in_codes c set attempts = c.attempts + 1
            where c.id = $5 and c.address = $1 and c.purpose = $2 and c.hash = ''::bytea and {Live}
            returning c.reference
            """, connection, transaction);
        attempt.Parameters.Add(new() { Value = address });
        attempt.Parameters.Add(new() { Value = Purpose(channel, purpose) });
        attempt.Parameters.Add(new() { Value = time.GetUtcNow() });
        attempt.Parameters.Add(new() { Value = Attempts });
        attempt.Parameters.Add(new() { Value = challenge });
        await using var reader = await attempt.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? new TriedCode(reader.IsDBNull(0) ? null : reader.GetString(0)) : null;
    }

    /// <summary>
    /// Whether neither the challenge nor the vendor's code it was tried under is spent, in the address's turn until
    /// <paramref name="transaction"/> ends: a wrong try answered after a right one signed in counts against no one, since that
    /// sign-in ended the tries before it, and the reference may have gone to a newer challenge that spent it
    /// (<see cref="AttachAsync"/>). A right answer and a wrong one both take the turn first, so neither waits on the other's rows.
    /// </summary>
    public static async Task<bool> UnspentAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid challenge, string address, string reference,
        CancellationToken ct)
    {
        await TurnAsync(connection, transaction, address, ct);
        await using var spent = new NpgsqlCommand("""
            select 1 from identity.levee_sign_in_codes where address = $2 and (id = $1 or reference = $3) and consumed_at is not null limit 1
            """, connection, transaction);
        spent.Parameters.Add(new() { Value = challenge });
        spent.Parameters.Add(new() { Value = address });
        spent.Parameters.Add(new() { Value = reference });
        return await spent.ExecuteScalarAsync(ct) is null;
    }

    /// <summary>A code its vendor judged right spent, in <paramref name="transaction"/>: false where it's no longer the live one under <paramref name="reference"/>.</summary>
    public async Task<bool> SpendJudgedAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid challenge, CodeChannel channel, string address,
        CodePurpose purpose, string reference, CancellationToken ct) =>
        await UnspentAsync(connection, transaction, challenge, address, reference, ct)
        && await SpendAsync(connection, transaction, challenge, address, Purpose(channel, purpose), null, ct, reference) == Redeemed.Yes;

    /// <summary>
    /// A try at <paramref name="account"/>'s second-factor challenge (<see cref="ChallengeAsync"/>), its code judged by
    /// <paramref name="matches"/> (the account's token provider). Counted before it's judged, as a code's try is, and judged with
    /// no connection held, since the provider reads the account on one of its own. Spent only while the challenge is still the
    /// live one and the account still holds <paramref name="stamp"/> and isn't locked out, all in one statement: of two right
    /// tries at once, or a try the account changed under, one completes at most.
    /// </summary>
    public async Task<Redeemed> RedeemAsync(Guid challenge, string account, string stamp, Func<Task<bool>> matches, CancellationToken ct)
    {
        var purpose = Purpose(CodeChannel.Authenticator, CodePurpose.SecondFactor);
        await using (var attempt = identity.CreateCommand($"""
            update identity.levee_sign_in_codes c set attempts = c.attempts + 1
            where c.id = $5 and c.address = $1 and c.purpose = $2 and {Live}
            """))
        {
            attempt.Parameters.Add(new() { Value = Account(account) });
            attempt.Parameters.Add(new() { Value = purpose });
            attempt.Parameters.Add(new() { Value = time.GetUtcNow() });
            attempt.Parameters.Add(new() { Value = Attempts });
            attempt.Parameters.Add(new() { Value = challenge });
            if (await attempt.ExecuteNonQueryAsync(ct) != 1)
            {
                return Redeemed.NoLiveCode;
            }
        }
        if (!await matches())
        {
            return Redeemed.Wrong;
        }
        await using var connection = await identity.OpenConnectionAsync(ct);
        return await SpendAsync(connection, null, challenge, Account(account), purpose, (account, stamp), ct);
    }

    /// <summary>
    /// Spends the code <paramref name="id"/> whose try was counted, only if it's still the live one (not expired, not superseded by
    /// a newer code, since it was tried) and, with <paramref name="proved"/>, while that account still holds that stamp and isn't
    /// locked out, all in one statement: of two right tries at once, or a try the account changed under, one completes at most.
    /// The account's row is read locked, so a change to it in flight is waited for and read as it committed.
    /// </summary>
    private async Task<Redeemed> SpendAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid id, string address, string purpose,
        (string Account, string Stamp)? proved, CancellationToken ct, string? reference = null)
    {
        await using var spend = new NpgsqlCommand($"""
            update identity.levee_sign_in_codes c set consumed_at = $3
            where c.id = $5 and c.address = $1 and c.purpose = $2 and {Live.Replace("c.attempts < $4", "c.attempts <= $4", StringComparison.Ordinal)}
            {(proved is null ? "" : """
              and exists (select 1 from identity."AspNetUsers" u where u."Id" = $7 and u."SecurityStamp" = $6
                and not (u."LockoutEnabled" and u."LockoutEnd" is not null and u."LockoutEnd" >= $3) for share)
            """)}
            {(reference is null ? "" : $"and c.reference = ${(proved is null ? 6 : 8)}")}
            """, connection, transaction);
        spend.Parameters.Add(new() { Value = address });
        spend.Parameters.Add(new() { Value = purpose });
        spend.Parameters.Add(new() { Value = time.GetUtcNow() });
        spend.Parameters.Add(new() { Value = Attempts });
        spend.Parameters.Add(new() { Value = id });
        if (proved is var (account, stamp))
        {
            spend.Parameters.Add(new() { Value = stamp });
            spend.Parameters.Add(new() { Value = account });
        }
        if (reference is not null)
        {
            spend.Parameters.Add(new() { Value = reference });
        }
        return await spend.ExecuteNonQueryAsync(ct) == 1 ? Redeemed.Yes : Redeemed.NoLiveCode;
    }

    // Unspent, unexpired, within its tries, and the newest for its address and purpose: a code sent since supersedes it.
    private const string Live = """
        c.consumed_at is null and c.expires_at > $3 and c.attempts < $4
        and not exists (select 1 from identity.levee_sign_in_codes n where n.address = c.address and n.purpose = c.purpose and n.created_at > c.created_at)
        """;

    // A code its vendor made has no hash of Levee's: none a typed code's ever equals.
    private static readonly byte[] Vendors = [];

    private static string Normalized(string code) => new([.. code.Where(char.IsAsciiDigit)]);

    /// <summary>Whether <paramref name="code"/> could be a code as a person types one: six digits once what isn't one is dropped.</summary>
    public static bool Typed(string? code) => code is { Length: > 0 and <= 32 } && Normalized(code).Length == 6;

    /// <summary>What a person typed as a vendor's code, whatever form the vendor's take; null where it's too long to be one, or nothing.</summary>
    public static string? TypedForVendor(string? code) => code is { Length: > 0 and <= 32 } && code.Trim() is { Length: > 0 } typed && !typed.Any(char.IsControl) ? typed : null;

    private static byte[] Hash(byte[] key, string code) => HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(code));

    private static string Purpose(CodeChannel channel, CodePurpose purpose) => channel switch
    {
        CodeChannel.Email => "email:",
        CodeChannel.Sms => "sms:",
        CodeChannel.Authenticator => "authenticator:",
        _ => throw new ArgumentOutOfRangeException(nameof(channel)),
    } + purpose switch
    {
        CodePurpose.SignIn => "sign-in",
        CodePurpose.SecondFactor => "second-factor",
        _ => throw new ArgumentOutOfRangeException(nameof(purpose)),
    };
}
