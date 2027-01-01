using System.Security.Cryptography;
using System.Text;
using Levee.EntityFrameworkCore;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.Identity;

/// <summary>A first-party challenge, as <c>identity.levee_sign_in_challenges</c> keeps it.</summary>
internal sealed record SignInChallenge(Guid Id, string Client, CodeChannel Channel, string Address, DateTimeOffset ExpiresAt);

/// <summary>A challenge begun: what the client holds (<see cref="Session"/>, never stored).</summary>
internal sealed class StartedChallenge(string session)
{
    public string Session { get; } = session;

    public override string ToString() => nameof(StartedChallenge);
}

/// <summary>
/// What a try at a challenge's code came to, as the client is told it: the challenge's own count, whatever its code's. Its default
/// verifies nothing.
/// </summary>
internal enum Verified
{
    /// <summary>No challenge of this client's (and instance's) holds that session.</summary>
    Unknown,

    Yes,

    /// <summary>Not the code.</summary>
    Wrong,

    /// <summary>The challenge's tries are spent.</summary>
    Exhausted,

    /// <summary>Past its time, or verified already.</summary>
    Expired,
}

internal readonly record struct Verification(Verified Outcome, DateTimeOffset At = default, DateTimeOffset Until = default);

/// <summary>A verification redeemed: the address it proved, and when.</summary>
internal sealed record RedeemedVerification(CodeChannel Channel, string Address, DateTimeOffset VerifiedAt);

/// <summary>
/// First-party challenges on the identity login: begun under a per-client, per-visitor count that refuses the caller's own excess
/// openly, with a code issued as the provider's pages issue one (whose own caps answer nothing different); verified in the
/// transaction that spends the code; redeemed once, by the client registration and session it was made for, within its
/// verification's life.
/// </summary>
internal sealed class SignInChallengeStore([FromKeyedServices(IdentitySchema.Login)] NpgsqlDataSource identity, SignInCodeStore codes, TimeProvider time)
{
    /// <summary>How long a verification may be redeemed for a sign-in after the code proved the address.</summary>
    public static readonly TimeSpan VerificationLifetime = Accounts.FreshFor;

    /// <summary>
    /// A new challenge for <paramref name="address"/>, its code issued (or held back by the address's or visitor's code caps, which
    /// the challenge never tells), or null with how long to wait when <paramref name="visitor"/> began its hour's
    /// <paramref name="perVisitor"/> challenges at this client; and the code to send, if one was issued.
    /// </summary>
    public async Task<(StartedChallenge? Started, TimeSpan Wait, IssuedCode? Issued)> StartAsync(FirstPartyClients.Asking asking, string visitor,
        CodeChannel channel, string address, int perVisitor, int perAddress, int perClientAddress, CancellationToken ct, bool vendors = false)
    {
        var client = asking.Client;
        await using var connection = await identity.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using (var turn = new NpgsqlCommand("select pg_advisory_xact_lock(hashtextextended('levee_sign_in_challenges:' || $1 || chr(10) || $2, 0))",
            connection, transaction))
        {
            turn.Parameters.Add(new() { Value = client });
            turn.Parameters.Add(new() { Value = visitor });
            await turn.ExecuteNonQueryAsync(ct);
        }
        var now = time.GetUtcNow();
        await using (var count = new NpgsqlCommand("""
            select count(*), min(created_at) from identity.levee_sign_in_challenges where client_id = $1 and visitor = $2 and created_at > $3
            """, connection, transaction))
        {
            count.Parameters.Add(new() { Value = client });
            count.Parameters.Add(new() { Value = visitor });
            count.Parameters.Add(new() { Value = now.AddHours(-1) });
            await using var reader = await count.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            if (reader.GetInt64(0) >= perVisitor)
            {
                var wait = reader.IsDBNull(1) ? TimeSpan.FromHours(1) : reader.GetFieldValue<DateTimeOffset>(1).AddHours(1) - now;
                return (null, wait > TimeSpan.Zero ? wait : TimeSpan.FromSeconds(1), null);
            }
        }
        // Issued in the challenge's own transaction: a code is never issued (counted, superseding the last) for no challenge.
        var issued = (await codes.IssueAsync(connection, transaction, channel, address, CodePurpose.SignIn, visitor, perAddress, perClientAddress, ct, vendors)).Code;
        var session = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var expires = issued?.Expires ?? now + SignInCodeStore.Lifetime;
        await using (var insert = new NpgsqlCommand("""
            insert into identity.levee_sign_in_challenges (id, session_hash, client_id, visitor, instance_hash, channel, address, code_id, created_at, expires_at,
              registration)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11)
            """, connection, transaction))
        {
            insert.Parameters.Add(new() { Value = Guid.CreateVersion7() });
            insert.Parameters.Add(new() { Value = Hash(session) });
            insert.Parameters.Add(new() { Value = client });
            insert.Parameters.Add(new() { Value = visitor });
            insert.Parameters.Add(new() { Value = (object?)asking.Instance ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Bytea });
            insert.Parameters.Add(new() { Value = Channel(channel) });
            insert.Parameters.Add(new() { Value = address });
            insert.Parameters.Add(new() { Value = (object?)issued?.Challenge ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Uuid });
            insert.Parameters.Add(new() { Value = now });
            insert.Parameters.Add(new() { Value = expires });
            insert.Parameters.Add(new() { Value = asking.Registration });
            await insert.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return (new StartedChallenge(session), TimeSpan.Zero, issued);
    }

    /// <summary>
    /// The challenge <paramref name="session"/> names for <paramref name="asking"/>'s registration (and its instance), as it is now;
    /// null for none.
    /// </summary>
    public async Task<SignInChallenge?> FindAsync(FirstPartyClients.Asking asking, string session, CancellationToken ct)
    {
        await using var command = identity.CreateCommand($"""
            select id, client_id, channel, address, expires_at from identity.levee_sign_in_challenges
            where session_hash = $4 and {Owned}
            """);
        Own(command, asking);
        command.Parameters.Add(new() { Value = Hash(session) });
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? new SignInChallenge(reader.GetGuid(0), reader.GetString(1), reader.GetString(2) == "email" ? CodeChannel.Email : CodeChannel.Sms, reader.GetString(3),
                reader.GetFieldValue<DateTimeOffset>(4))
            : null;
    }

    /// <summary>
    /// A try at <paramref name="challenge"/>'s code: the code spent and the challenge verified in one transaction, or neither. What
    /// the client is told is the challenge's own count, so a challenge whose code the caps held back, or a newer send superseded,
    /// answers as one whose code is live. A wrong guess at a live code counts against the account <paramref name="guessedAt"/>
    /// finds then, in the transaction that counts the challenge's try, so the two land together or neither does. A
    /// <paramref name="code"/> of null, one no code could be, is a wrong try compared with nothing, counted against no account.
    /// </summary>
    public async Task<Verification> VerifyAsync(SignInChallenge challenge, string? code,
        Func<NpgsqlConnection, NpgsqlTransaction, CancellationToken, Task<FailedGuess?>> guessedAt, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await using var connection = await identity.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var (closed, codeId, attempts) = await LockAsync(connection, transaction, challenge, now, ct);
        if (closed is { } outcome)
        {
            return new(outcome);
        }
        if (attempts >= SignInCodeStore.Attempts)
        {
            return new(Verified.Exhausted);
        }
        var redeemed = codeId is { } id && code is not null
            ? await codes.RedeemAsync(connection, transaction, id, challenge.Channel, challenge.Address, CodePurpose.SignIn, code, ct)
            : Redeemed.NoLiveCode;
        if (redeemed == Redeemed.Yes)
        {
            return await VerifiedAsync(connection, transaction, challenge, now, ct);
        }
        // Judged wrong: the try counts whether or not the client waits for the answer.
        await CountAsync(connection, transaction, challenge, CancellationToken.None);
        if (redeemed == Redeemed.Wrong && await guessedAt(connection, transaction, CancellationToken.None) is { } guess)
        {
            await guess.CountAsync(connection, transaction, now, CancellationToken.None);
        }
        await transaction.CommitAsync(CancellationToken.None);
        return new(Verified.Wrong);
    }

    /// <summary>
    /// As <see cref="VerifyAsync(SignInChallenge, string?, Func{NpgsqlConnection, NpgsqlTransaction, CancellationToken, Task{FailedGuess?}}, CancellationToken)"/>,
    /// for a code the app's vendor made: the try counted and committed, then <paramref name="judge"/> asked with no connection of
    /// sign-in's held and the challenge unlocked, then the code spent and the challenge verified in one transaction, where both are
    /// still as they were and <paramref name="open"/> answers yes. Anything but right is a wrong try to the client, whatever it
    /// was: an unreachable vendor, or a code never sent, told apart would say whether the address was sent one.
    /// </summary>
    public async Task<Verification> VerifyAsync(SignInChallenge challenge, Func<string, Task<SignInCodeVerdict?>> judge, Func<Task<bool>> open,
        Func<NpgsqlConnection, NpgsqlTransaction, CancellationToken, Task<FailedGuess?>> guessedAt, CancellationToken ct)
    {
        Guid? codeId;
        string? reference;
        FailedGuess? guess = null;
        await using (var connection = await identity.OpenConnectionAsync(ct))
        await using (var transaction = await connection.BeginTransactionAsync(ct))
        {
            (var closed, codeId, var attempts) = await LockAsync(connection, transaction, challenge, time.GetUtcNow(), ct);
            if (closed is { } outcome)
            {
                return new(outcome);
            }
            if (attempts >= SignInCodeStore.Attempts)
            {
                return new(Verified.Exhausted);
            }
            await CountAsync(connection, transaction, challenge, ct);
            reference = codeId is { } tried
                ? (await codes.TryAsync(connection, transaction, tried, challenge.Channel, challenge.Address, CodePurpose.SignIn, ct))?.Reference : null;
            if (reference is not null)
            {
                // Who it's a guess at is who holds the address as it's tried, never who came to while the vendor was asked.
                guess = await guessedAt(connection, transaction, ct);
            }
            await transaction.CommitAsync(ct);
        }
        var verdict = reference is null ? null : await judge(reference);
        if (verdict != SignInCodeVerdict.Wrong && !(verdict == SignInCodeVerdict.Right && await open()))
        {
            return new(Verified.Wrong);
        }
        await using (var connection = await identity.OpenConnectionAsync(CancellationToken.None))
        await using (var transaction = await connection.BeginTransactionAsync(CancellationToken.None))
        {
            var now = time.GetUtcNow();
            if (verdict == SignInCodeVerdict.Right)
            {
                var (closed, _, _) = await LockAsync(connection, transaction, challenge, now, CancellationToken.None);
                if (closed is { } outcome)
                {
                    return new(outcome);
                }
                return await codes.SpendJudgedAsync(connection, transaction, codeId!.Value, challenge.Channel, challenge.Address, CodePurpose.SignIn, reference!,
                    CancellationToken.None)
                    ? await VerifiedAsync(connection, transaction, challenge, now, CancellationToken.None)
                    : new(Verified.Wrong);
            }
            if (guess is not null && await SignInCodeStore.UnspentAsync(connection, transaction, codeId!.Value, challenge.Address, reference!, CancellationToken.None))
            {
                await guess.CountAsync(connection, transaction, now, CancellationToken.None);
            }
            await transaction.CommitAsync(CancellationToken.None);
            return new(Verified.Wrong);
        }
    }

    /// <summary>The challenge's row locked as it is at <paramref name="now"/>: what closes it to a try, or its code and the tries it's had.</summary>
    private static async Task<(Verified? Closed, Guid? Code, int Attempts)> LockAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        SignInChallenge challenge, DateTimeOffset now, CancellationToken ct)
    {
        await using var read = new NpgsqlCommand("""
            select code_id, attempts, verified_at is null and expires_at > $2 from identity.levee_sign_in_challenges where id = $1 for update
            """, connection, transaction);
        read.Parameters.Add(new() { Value = challenge.Id });
        read.Parameters.Add(new() { Value = now });
        await using var reader = await read.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return (Verified.Unknown, null, 0);
        }
        return (reader.GetBoolean(2) ? null : Verified.Expired, reader.IsDBNull(0) ? null : reader.GetGuid(0), reader.GetInt32(1));
    }

    private static async Task CountAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, SignInChallenge challenge, CancellationToken ct)
    {
        await using var count = new NpgsqlCommand("update identity.levee_sign_in_challenges set attempts = attempts + 1 where id = $1", connection, transaction);
        count.Parameters.Add(new() { Value = challenge.Id });
        await count.ExecuteNonQueryAsync(ct);
    }

    /// <summary>The challenge verified at <paramref name="now"/> with its code's spending in <paramref name="transaction"/>, and both committed.</summary>
    private static async Task<Verification> VerifiedAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, SignInChallenge challenge, DateTimeOffset now,
        CancellationToken ct)
    {
        var until = now + VerificationLifetime;
        await using var verify = new NpgsqlCommand("""
            update identity.levee_sign_in_challenges set verified_at = $2, verification_expires_at = $3 where id = $1
            """, connection, transaction);
        verify.Parameters.Add(new() { Value = challenge.Id });
        verify.Parameters.Add(new() { Value = now });
        verify.Parameters.Add(new() { Value = until });
        await verify.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
        return new(Verified.Yes, At: now, Until: until);
    }

    /// <summary>
    /// The verification <paramref name="id"/> redeemed, once: <paramref name="asking"/>'s registration's (and its instance's), by
    /// the session it was made under, verified and within its lifetime. Null when it isn't, whatever else it is.
    /// </summary>
    public async Task<RedeemedVerification?> RedeemAsync(Guid id, FirstPartyClients.Asking asking, string session, CancellationToken ct)
    {
        await using var command = identity.CreateCommand($"""
            update identity.levee_sign_in_challenges set redeemed_at = $6
            where id = $5 and session_hash = $4 and {Owned}
              and verified_at is not null and redeemed_at is null and verification_expires_at > $6
            returning channel, address, verified_at
            """);
        Own(command, asking);
        command.Parameters.Add(new() { Value = Hash(session) });
        command.Parameters.Add(new() { Value = id });
        command.Parameters.Add(new() { Value = time.GetUtcNow() });
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? new RedeemedVerification(reader.GetString(0) == "email" ? CodeChannel.Email : CodeChannel.Sms, reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2))
            : null;
    }

    /// <summary>
    /// The address a verification <paramref name="id"/> proved, read without redeeming it, while it could still be redeemed: so the
    /// grant asks the address's route before it spends anything.
    /// </summary>
    public async Task<(CodeChannel Channel, string Address)?> RedeemableAsync(Guid id, FirstPartyClients.Asking asking, string session, CancellationToken ct)
    {
        await using var command = identity.CreateCommand($"""
            select channel, address from identity.levee_sign_in_challenges
            where id = $5 and session_hash = $4 and {Owned}
              and verified_at is not null and redeemed_at is null and verification_expires_at > $6
            """);
        Own(command, asking);
        command.Parameters.Add(new() { Value = Hash(session) });
        command.Parameters.Add(new() { Value = id });
        command.Parameters.Add(new() { Value = time.GetUtcNow() });
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? (reader.GetString(0) == "email" ? CodeChannel.Email : CodeChannel.Sms, reader.GetString(1)) : null;
    }

    /// <summary>Challenges a day past every deadline they had: the address they held goes with them.</summary>
    public static async Task SweepAsync(NpgsqlConnection connection, DateTimeOffset now, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            "delete from identity.levee_sign_in_challenges where greatest(expires_at, coalesce(verification_expires_at, expires_at)) < $1", connection);
        command.Parameters.Add(new() { Value = now.AddDays(-1) });
        await command.ExecuteNonQueryAsync(ct);
    }

    // The client, its registration as the step read it (one made again under the same client_id is another), and its instance:
    // $1 to $3, the first parameters a command adds.
    private const string Owned = "client_id = $1 and registration = $2 and instance_hash is not distinct from $3";

    private static void Own(NpgsqlCommand command, FirstPartyClients.Asking asking)
    {
        command.Parameters.Add(new() { Value = asking.Client });
        command.Parameters.Add(new() { Value = asking.Registration });
        command.Parameters.Add(new() { Value = (object?)asking.Instance ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Bytea });
    }

    public static bool WellFormed(string? session) =>
        session is { Length: 43 } && session.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static byte[] Hash(string session) => SHA256.HashData(Encoding.ASCII.GetBytes(session));

    private static string Channel(CodeChannel channel) => channel == CodeChannel.Email ? "email" : "sms";
}
