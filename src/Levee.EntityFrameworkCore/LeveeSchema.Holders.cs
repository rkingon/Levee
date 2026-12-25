namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>The policy <see cref="HolderIsolation"/> writes, beside a table's scope's: restrictive, so it narrows and never widens.</summary>
    internal const string HolderPolicy = "levee_holder";

    /// <summary>
    /// The holder inside the scope (0.17.0): <c>levee_holder()</c>, the transaction's holder (<c>''</c> for none), and
    /// <c>levee_holders_any()</c>, whether it reaches every holder's rows, which the unit of work sets beside the scope and
    /// every holder's policy reads. Kept from PUBLIC as the scope's functions are.
    /// </summary>
    private static string Holders(string schema) => $"""
            create or replace function {schema}.levee_holder() returns text language sql stable
              as $$ select coalesce(current_setting('levee.holder', true), '') $$;
            create or replace function {schema}.levee_holders_any() returns boolean language sql stable
              as $$ select coalesce(current_setting('levee.holders', true), '') = 'any' $$;
            -- What the ledgers' keys hold of a holder (0.17.1): its bytes as the database keeps them while under 32 of them, its
            -- SHA-256 from 32 on, so an unheld or short-held key 0.17.0 kept takes the room it took, and a long holder fits; the
            -- two never meet, their lengths differing.
            create or replace function {schema}.levee_holder_key(p_holder text) returns bytea language sql stable
              as $$ select case when octet_length(b) < 32 then b else sha256(b) end from (select convert_to(p_holder, pg_catalog.getdatabaseencoding())) h(b) $$;
            create or replace function {schema}.levee_holder_key() returns trigger language plpgsql set search_path = {schema}, pg_temp
              as $$ begin new.holder_key := {schema}.levee_holder_key(new.holder); return new; end $$;
            revoke all on function {schema}.levee_holder_key(text), {schema}.levee_holder_key() from public;
            do $levee$
            begin
              execute 'revoke all on function {schema}.levee_holder(), {schema}.levee_holders_any() from public';
              if exists (select 1 from pg_proc p cross join lateral aclexplode(coalesce(p.proacl, acldefault('f', p.proowner))) x
                         where p.oid in ('{schema}.levee_holder()'::regprocedure, '{schema}.levee_holders_any()'::regprocedure)
                           and x.grantee = 0 and x.privilege_type = 'EXECUTE') then
                raise exception 'PUBLIC may still run {schema}.levee_holder() or {schema}.levee_holders_any(), which every holder''s policy reads'
                  using hint = 'Fix: as the role that granted it, revoke execute on function {schema}.levee_holder(), {schema}.levee_holders_any() from public; as their owner, run this again.';
              end if;
              if to_regprocedure('{schema}.levee_runtime()') is not null then
                execute format('grant execute on function {schema}.levee_holder(), {schema}.levee_holders_any() to %I', {schema}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>
    /// Row-level security on <paramref name="table"/> by the holder its <paramref name="column"/> names, inside the scope its own
    /// isolation already holds it to (<see cref="Isolation"/> or <see cref="PartitionIsolation"/>, run first): a row with a holder
    /// is read and written only by an operation holding the same one, compared exactly, or by one reaching every holder
    /// (<see cref="Levee.Holders.Any"/>); a row with none by every operation its scope admits. Restrictive, so it only narrows
    /// what the scope's policy admits, the platform's included. Any other policy on the table, or no scope's, refuses it. Safe to
    /// run again; another of Levee's installers run on the table later keeps it, and the Host's start holds it to exactly this.
    /// </summary>
    public static string HolderIsolation(string table, string column, string schema = "public")
    {
        Identifier(schema, nameof(schema));
        var relation = Relation(table, nameof(table));
        var quoted = Quoted(column, nameof(column));
        var literal = relation.Replace("'", "''", StringComparison.Ordinal);
        var held = Held(quoted, schema);
        return $"""
            do $levee$
            begin
              if to_regprocedure('{schema}.levee_holder()') is null then
                raise exception 'Levee''s schema predates holders'
                  using hint = 'Fix: run LeveeSchema.Upgrade (UpgradeLeveeSchema in a migration) as the owner first.';
              end if;
            end $levee$;
            {KeyColumnHeld(relation, column, drop: false)}
            do $levee$
            declare v_table regclass := '{literal}'::regclass;
            declare v_other text;
            begin
              select string_agg(p.polname::text, ', ') into v_other from pg_catalog.pg_policy p
                where p.polrelid = v_table and p.polname not in ('levee_scope', '{HolderPolicy}');
              if v_other is not null or not exists (select 1 from pg_catalog.pg_policy p where p.polrelid = v_table and p.polname = 'levee_scope') then
                raise exception '% isn''t under one scope''s isolation alone (%), which a holder is inside', v_table, coalesce(v_other, 'no levee_scope policy')
                  using hint = 'Fix: EnableScopeIsolation or EnableScopePartitionIsolation (or HasScopeIsolation and EnableDeclaredIsolation) on it first, and no other policy.';
              end if;
              execute format('drop policy if exists {HolderPolicy} on %s', v_table);
            end $levee$;
            create policy {HolderPolicy} on {relation} as restrictive for all
              using ({held})
              with check ({held});
            {ReadsMoveOn(schema)}
            """;
    }

    /// <summary>What a holder's policy admits of a row whose holder is <paramref name="column"/>: none held, its own, or every holder's.</summary>
    private static string Held(string column, string schema) =>
        $"(select {schema}.levee_holders_any()) or {column} is null or {Keyed(column, $"{schema}.levee_holder()")}";

    /// <summary>
    /// The holder's key (0.17.1, <c>levee_holder_key</c>) and the whole key's (0.17.2, <c>levee_ledger_key</c> of
    /// <paramref name="key"/>'s five columns in turn) beside them on <paramref name="table"/>: the ledger's unique key holds the latter
    /// alone, since a key kept whole in an index entry fails its write past 2,704 bytes. Each kept by a trigger, so no writer sets
    /// one that isn't its row's; filled in together for the rows already there by one update the triggers compute both in, not a
    /// rewrite of the table, which a snapshot taken before it would read as empty, and as the owner past the table's policies. One
    /// statement, so a script run statement by statement never stops with the table's policies unforced.
    /// </summary>
    private static string LedgerKeyColumns(string schema, string table, params string[] key) => $"""
            create or replace function {schema}.{table}_ledger_key() returns trigger language plpgsql set search_path = {schema}, pg_temp
              as $$ begin new.ledger_key := {schema}.levee_ledger_key({string.Join(", ", key.Select(c => $"new.{c}::text"))}); return new; end $$;
            revoke all on function {schema}.{table}_ledger_key() from public;
            do $levee$
            begin
              alter table {schema}.{table} add column if not exists holder_key bytea, add column if not exists ledger_key bytea;
              if not exists (select 1 from pg_catalog.pg_trigger t where t.tgrelid = '{schema}.{table}'::regclass and t.tgname = '{table}_holder_key') then
                create trigger {table}_holder_key before insert or update of holder, holder_key on {schema}.{table}
                  for each row execute function {schema}.levee_holder_key();
              end if;
              if not exists (select 1 from pg_catalog.pg_trigger t where t.tgrelid = '{schema}.{table}'::regclass and t.tgname = '{table}_ledger_key') then
                create trigger {table}_ledger_key before insert or update of {string.Join(", ", key)}, ledger_key on {schema}.{table}
                  for each row execute function {schema}.{table}_ledger_key();
              end if;
              if exists (select 1 from pg_catalog.pg_attribute a where a.attrelid = '{schema}.{table}'::regclass and a.attname in ('holder_key', 'ledger_key') and not a.attnotnull) then
                alter table {schema}.{table} no force row level security;
                -- The holder, named in both triggers' columns, so each computes its key once a row as it fires.
                update {schema}.{table} set holder = holder where holder_key is null or ledger_key is null;
                alter table {schema}.{table} alter column holder_key set not null, alter column ledger_key set not null, force row level security;
              end if;
            end $levee$;
            """;

    /// <summary>The restrictive read policy on Levee's own records of a held call (<see cref="HeldRecord"/>), the runtime role's alone.</summary>
    internal const string HolderReadsPolicy = "levee_holder_reads";

    /// <summary>
    /// What the holder a record's write held, and whether it reached every holder, as its writer's transaction set them (0.17.0):
    /// column defaults from the transaction's own settings, so no writer passes them and nothing a caller sends names another. A
    /// record from before holds none. Read through <see cref="HolderReads"/>.
    /// </summary>
    private static string HeldRecord(string schema, string table) => $"""
            alter table {schema}.{table} add column if not exists holder text default nullif(current_setting('levee.holder', true), '');
            alter table {schema}.{table} add column if not exists every_holder boolean not null default coalesce(current_setting('levee.holders', true), '') = 'any';
            """;

    /// <summary>
    /// The runtime role's reads of Levee's records of held calls (the audit, a billed send, a once marker, a usage report): a record a holder's call
    /// wrote, or one reaching every holder's rows, only as the database shows that call's rows, its holder's own or every holder's to an
    /// operation reaching them. Restrictive, to <paramref name="role"/> alone: a drain's role and the owner read every record.
    /// </summary>
    internal static string HolderReads(string schema, string role) => $"""
              if to_regprocedure('{schema}.levee_holder()') is not null then
                for t in select c.oid::regclass from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace
                         where n.nspname = '{schema}' and c.relname in ('{AuditTable}', '{AuditAggregateTable}', '{AuditPartTable}', '{BilledSendTable}', '{OnceTable}', '{UsageTable}')
                           and exists (select 1 from pg_catalog.pg_attribute a where a.attrelid = c.oid and a.attname = 'every_holder' and not a.attisdropped) loop
                  execute format('drop policy if exists {HolderReadsPolicy} on %s', t);
                  execute format('create policy {HolderReadsPolicy} on %s as restrictive for select to {role} using ((select {schema}.levee_holders_any()) '
                    || 'or (not every_holder and coalesce(holder, %L) in (%L, (select {schema}.levee_holder()))))', t, '', '');
                end loop;
              end if;
            """;
}
