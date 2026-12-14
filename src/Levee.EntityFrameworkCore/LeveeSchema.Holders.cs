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
        $"{schema}.levee_holders_any() or {column} is null or {Keyed(column, $"{schema}.levee_holder()")}";
}
