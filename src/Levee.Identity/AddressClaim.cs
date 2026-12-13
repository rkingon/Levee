using Microsoft.AspNetCore.Identity;
using Npgsql;

namespace Levee.Identity;

/// <summary>
/// The one way an address becomes an account's, confirmed: under a transaction-held lock on the address, as the holder's own
/// equality compares it (an email by Identity's normalized form, a phone by its <c>+</c> and digits), the confirmed holder and a
/// guest's pending reservation read again, then the change committed before the lock goes. The confirmed-address indexes are on
/// <c>AspNetUsers</c> and a reservation's on <c>levee_guests</c>, so neither alone keeps a new account from a reserved address:
/// everything that confirms one (the Tool's person, a code's new account, a registration's confirmation, an earlier release's
/// decision that a guest becomes one) takes this lock first. Such a guest's promotion confirms it later under the reservation
/// its decision holds.
/// </summary>
internal sealed class AddressClaim
{
    private readonly NpgsqlConnection _connection;
    private readonly NpgsqlTransaction _transaction;
    private readonly ILookupNormalizer _normalizer;

    private AddressClaim(NpgsqlConnection connection, NpgsqlTransaction transaction, ILookupNormalizer normalizer, CodeChannel channel, string address)
    {
        (_connection, _transaction, _normalizer, Channel) = (connection, transaction, normalizer, channel);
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

    /// <summary>
    /// The account holding the address confirmed besides <paramref name="except"/>, and whether a guest's pending promotion besides
    /// its own holds it, read in one statement so a promotion finishing between two reads can't show neither. A reservation is
    /// compared as the holder's index compares, so two spellings of one mailbox are one.
    /// </summary>
    public async Task<(string? Holder, bool Reserved)> StateAsync(string? except, CancellationToken ct)
    {
        var prefix = Accounts.Proof(Channel, "");
        await using var command = Command($"""
            select (select "Id" from identity."AspNetUsers"
                    where {(Channel == CodeChannel.Email ? "\"EmailConfirmed\" and \"NormalizedEmail\"" : "\"PhoneNumberConfirmed\" and \"PhoneNumber\"")} = $1
                      and "Id" is distinct from $2 limit 1),
                   array(select proof from identity.levee_guests
                         where {(Channel == CodeChannel.Email ? "proof like $3" : "proof = $3")} and promoted_at is null and deleted_at is null
                           and subject is distinct from $2)
            """);
        command.Parameters.Add(new() { Value = Key });
        command.Parameters.Add(new() { Value = (object?)except ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        // A phone number's proof is its one form; an email's spellings Identity normalizes alike are compared below, as its index does.
        command.Parameters.Add(new() { Value = Channel == CodeChannel.Email ? prefix + "%" : prefix + Key });
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        var holder = reader.IsDBNull(0) ? null : reader.GetString(0);
        var reserved = reader.GetFieldValue<string[]>(1).Any(p => Of(_normalizer, Channel, p[prefix.Length..]) == Key);
        return (holder, reserved);
    }

    private NpgsqlCommand Command(string sql) => new(sql, _connection, _transaction);
}
