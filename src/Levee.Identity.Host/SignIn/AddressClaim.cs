using Microsoft.AspNetCore.Identity;
using Npgsql;

namespace Levee.Identity;

/// <summary>
/// The one way an address becomes an account's, confirmed: under a transaction-held lock on the address, as the holder's own
/// equality compares it (an email by Identity's normalized form, a phone by its <c>+</c> and digits), the confirmed holder read
/// again, then the change committed before the lock goes. Everything that confirms one (the Tool's person, a code's new
/// account, a registration's confirmation) takes this lock first.
/// </summary>
internal sealed class AddressClaim
{
    private readonly NpgsqlConnection _connection;
    private readonly NpgsqlTransaction _transaction;

    private AddressClaim(NpgsqlConnection connection, NpgsqlTransaction transaction, ILookupNormalizer normalizer, CodeChannel channel, string address)
    {
        (_connection, _transaction, Channel) = (connection, transaction, channel);
        Key = Of(normalizer, channel, address);
    }

    public CodeChannel Channel { get; }

    /// <summary>The address as the confirmed holder's index compares it.</summary>
    public string Key { get; }

    public static string Of(ILookupNormalizer normalizer, CodeChannel channel, string address) =>
        channel == CodeChannel.Email ? normalizer.NormalizeEmail(address) ?? address : address;

    /// <summary>The lock on <paramref name="address"/>, taken in <paramref name="transaction"/> and held until it ends.</summary>
    public static async Task<AddressClaim> TakeAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, ILookupNormalizer normalizer,
        CodeChannel channel, string address, CancellationToken ct)
    {
        var claim = new AddressClaim(connection, transaction, normalizer, channel, address);
        await using var command = claim.Command("select pg_advisory_xact_lock(hashtextextended($1, 0))");
        command.Parameters.Add(new() { Value = Lock(channel, claim.Key) });
        await command.ExecuteNonQueryAsync(ct);
        return claim;
    }

    /// <summary>
    /// A save refused because another account holds the address confirmed: written by what takes no claim (a Host of an earlier
    /// release), so read again, that account is its holder.
    /// </summary>
    public static bool Conflicted(Microsoft.EntityFrameworkCore.DbUpdateException e) =>
        e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "levee_users_confirmed_email" or "levee_users_confirmed_phone" };

    /// <summary>The text the lock is taken on, its key as the holder's index compares it.</summary>
    internal static string Lock(CodeChannel channel, string key) => "levee_address:" + Accounts.Proof(channel, key);

    /// <summary>The account holding the address confirmed besides <paramref name="except"/>, as the holder's index compares it.</summary>
    public async Task<string?> HolderAsync(string? except, CancellationToken ct)
    {
        await using var command = Command($"""
            select "Id" from identity."AspNetUsers"
            where {(Channel == CodeChannel.Email ? "\"EmailConfirmed\" and \"NormalizedEmail\"" : "\"PhoneNumberConfirmed\" and \"PhoneNumber\"")} = $1
              and "Id" is distinct from $2 limit 1
            """);
        command.Parameters.Add(new() { Value = Key });
        command.Parameters.Add(new() { Value = (object?)except ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        return await command.ExecuteScalarAsync(ct) as string;
    }

    /// <summary>Whether <paramref name="holder"/>'s account has ended, read in the claim's transaction: its finisher comes before the address is anyone else's.</summary>
    public async Task<bool> EndedAsync(string holder, CancellationToken ct)
    {
        await using var command = Command("select exists (select from identity.levee_account_endings where subject = $1)");
        command.Parameters.Add(new() { Value = holder });
        return await command.ExecuteScalarAsync(ct) is true;
    }

    private NpgsqlCommand Command(string sql) => new(sql, _connection, _transaction);
}
