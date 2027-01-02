namespace Levee.EntityFrameworkCore;

/// <summary>
/// API access's part of the database (API keys, registered clients, the app's credential leads), the module <c>Levee.ApiAccess</c>
/// installs. Its SQL stays here, beside <see cref="LeveeSchema.CredentialLeads(Levee.CredentialLeads, string)"/>, which an app's
/// migration from before the module calls and which installs it where it isn't (G23). The same SQL core's upgrade ran until
/// 0.17.0, so its install takes over an earlier installation's tables, rows and all.
/// </summary>
internal sealed class ApiAccessSchema : ModuleSchema
{
    /// <summary>The module's name, as its package declares it.</summary>
    public const string Name = "api_access";

    /// <summary>
    /// The module's schema's version, as its package declares it: raised whenever its install makes something new. 3 names a
    /// credential's target from the platform, and keeps a receipt for one; 4 revokes a parent's clients as it's ended; 5 changes a
    /// client's access in place, holding each token to the generation it was issued at; 6 ends a partition's keys and clients as
    /// it's ended, and holds every issue, redemption and platform change of its credentials to its partition's fence.
    /// </summary>
    public const int Version = 6;

    /// <summary>What raises a request asked again for another credential, classified as <see cref="LeveeErrors.IdempotencyMismatch"/>.</summary>
    public const string ReceiptMismatchState = "LV010";

    public override string Install(string schema) => LeveeSchema.ApiAccess(schema);

    public override IReadOnlyList<ModuleFunction> Functions(string schema) =>
    [
        .. LeveeSchema.ApiKeyFunctions(schema).Concat(LeveeSchema.ClientFunctions(schema)).Concat(LeveeSchema.CredentialLeadFunctions(schema))
            .Concat(LeveeSchema.NamedCredentialFunctions(schema)).Select(f => new ModuleFunction(ModuleRole.Runtime, f)),
    ];

    public override IReadOnlyDictionary<string, Error> States { get; } = new Dictionary<string, Error>(StringComparer.Ordinal)
    {
        [ReceiptMismatchState] = Error.Conflict(LeveeErrors.IdempotencyMismatch, "The request was made before, for another credential: a new request has a new id."),
    };

    /// <summary>The module as <see cref="LeveeSchema.ModuleInstall"/> installs it.</summary>
    public static LeveeSchema.InstalledModule Installed { get; } = new(Name, Version, new ApiAccessSchema());
}

public static partial class LeveeSchema
{
    /// <summary>
    /// API access's tables and functions: its keys, its leads, then its clients, as core's upgrade made them until 0.17.0. The receipts
    /// and then the leads' table are locked first where they're there, in the order a write takes them: a write making a client holds
    /// the receipts, then its lead's row, before it inserts, and one issuing a key its lead's row, so DDL on their tables taken first
    /// would wait on that write while it waits on the DDL.
    /// </summary>
    internal static string ApiAccess(string schema) => $"""
        do $levee$
        begin
          if to_regclass('{schema}.{CredentialReceiptTable}') is not null then
            lock table {schema}.{CredentialReceiptTable} in exclusive mode;
          end if;
          if to_regclass('{schema}.{CredentialLeadTable}') is not null then
            lock table {schema}.{CredentialLeadTable} in exclusive mode;
          end if;
        end $levee$;
        {ApiKeys(schema)}
        {CredentialLeadsTable(schema)}
        {RegisteredClients(schema)}
        {NamedCredentials(schema)}
        {ParentClientsEnd(schema)}
        {PartitionCredentialsEnd(schema)}
        """;

    /// <summary>
    /// A parent's clients revoked as it's ended (version 4), by core's <c>levee_parent_end</c> alone, so granted to no one;
    /// refused while a receipt for a client at it is still open, which only the staff who asked may cancel. The receipts are held
    /// first in exclusive mode, which a redemption's lock on its receipt waits for too, then the issued leads clients are made
    /// under, each row for update: every write that makes a client holds its lead's row for share until it commits, so a
    /// redemption, an issue or a rotation under way commits before the revoke reads the clients, and one begun after waits for
    /// the ending. A client of the parent is either revoked or made after it, and a receipt and a client one write made are both
    /// seen or neither; the clients themselves are held only where they're the parent's, so a token to another's isn't held up.
    /// The leads' table is held apart first, so the owner replacing the leads either committed before the rows are read or waits.
    /// </summary>
    private static string ParentClientsEnd(string schema) => $$"""
        create or replace function {{schema}}.levee_parent_clients_end(p_parent text) returns void language plpgsql volatile
          set search_path = {{schema}}, pg_temp
          as $$
          declare v_open integer;
          begin
            lock table {{schema}}.{{CredentialReceiptTable}} in exclusive mode;
            lock table {{schema}}.{{CredentialLeadTable}} in row share mode;
            perform from {{schema}}.{{CredentialLeadTable}} l where l.kind = '{{Levee.CredentialLeads.RegisteredClient}}' and l.issued for update;
            update {{schema}}.{{RegisteredClientTable}} c set revoked_at = clock_timestamp() where c.parent = p_parent and c.revoked_at is null;
            select count(*)::integer into v_open from {{schema}}.{{CredentialReceiptTable}} r
              where r.parent = p_parent and r.ended is null and r.redeem_by > clock_timestamp();
            if v_open > 0 then
              raise exception 'receipts' using errcode = '{{ParentHeldState}}', detail = v_open::text;
            end if;
          end $$;
        revoke all on function {{schema}}.levee_parent_clients_end(text) from public;
        """;

    /// <summary>
    /// A partition's keys and clients revoked as it's ended, every scope's of it (version 6), by core's <c>levee_partition_end</c>
    /// alone, so granted to no one: their rows stay, so no id a row held is ever taken again. Refused while a receipt for a key or a
    /// client in it is still open, which only the staff who asked may cancel. No lock of its own: every issue, redemption and
    /// platform change of the partition's credentials holds its fence shared first, so what committed before the ending is read
    /// here and nothing is made after; no receipt's row is locked, which a redemption holds while it works.
    /// </summary>
    private static string PartitionCredentialsEnd(string schema) => $$"""
        create or replace function {{schema}}.levee_partition_end_api_access(p_partition text) returns void language plpgsql volatile security definer
          set search_path = {{schema}}, pg_temp
          as $$
          declare v_open integer;
          begin
            select count(*)::integer into v_open from {{schema}}.{{CredentialReceiptTable}} r
              where {{InPartition("r.scope_key", "p_partition")}} and r.ended is null and r.redeem_by > clock_timestamp()
                and (r.expires_at is null or r.expires_at > clock_timestamp());
            if v_open > 0 then
              raise exception 'still has % credential receipt(s) open for a key or a client in it, which only the staff who asked may cancel', v_open
                using errcode = '{{PartitionHeldState}}',
                  hint = 'Fix: they cancel it where they redeem it (the Host''s Credentials page), or end the partition once it lapses.';
            end if;
            update {{schema}}.{{ApiKeyTable}} k set revoked_at = clock_timestamp() where {{InPartition("k.scope_key", "p_partition")}} and k.revoked_at is null;
            update {{schema}}.{{RegisteredClientTable}} c set revoked_at = clock_timestamp() where {{InPartition("c.scope_key", "p_partition")}} and c.revoked_at is null;
          end $$;
        revoke all on function {{schema}}.levee_partition_end_api_access(text) from public;
        """;
}
