namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>
    /// Each of Levee's calls in a policy read once a statement (0.18.0): every policy of Levee's an earlier release wrote with its
    /// calls evaluated again for each row is moved to what this release writes, each call in a scalar subquery Postgres
    /// evaluates once a statement. On an app's table, each one an installer wrote from 0.15.0 to 0.17.2; on Levee's records, the
    /// holder's reads its grants wrote, to the runtime role alone (the records' own policies the upgrade makes again itself).
    /// A policy is moved only where everything about it is what Levee wrote: its name, table, command, permissiveness, roles,
    /// its dependencies (this schema's functions, exactly Levee's, and the columns of its own table it reads, a key's of a key's
    /// type) and both predicates, printed exactly as Levee's are for that column's type. One of the app's own, or one moved
    /// already, is left byte for byte; one written by hand exactly as Levee's is can't be told from it, and is moved. Each table
    /// is locked before its policy is read again and moved, so an owner's change committed since isn't written over. What each
    /// admits is the same, so kept reads stay, and a second run moves nothing. Part of <see cref="Upgrade"/>, so one transaction
    /// with it in a migration: a child and its root, compared node for node at the Host's start, are never left in two forms.
    /// </summary>
    private static string ReadOncePolicies(string schema)
    {
        static string Template(string predicate) => $"$t${predicate}$t$";
        var platform = Platform(schema);
        var (scope, partition, parent, holder) = (Template($"{platform} or {Keyed("%1$I", $"{schema}.levee_scope()")}"),
            Template($"{platform} or {Keyed("%1$I", PartitionOf(schema))}"), Template($"{platform} or {Keyed("%1$I", $"{schema}.levee_parent()")}"),
            Template($"(select {schema}.levee_holders_any()) or %1$I is null or {Keyed("%1$I", $"{schema}.levee_holder()")}"));
        var own = string.Join(", ", OwnPoliced(schema).Select(t => $"'{t}'"));
        var records = string.Join(", ", new[] { AuditTable, AuditAggregateTable, AuditPartTable, BilledSendTable, OnceTable }.Select(t => $"'{schema}.{t}'"));
        return $$"""
            -- What policy p_policy is moved to, using and check (null where its check is left as it is), or nothing where it isn't
            -- exactly a policy of Levee's as an earlier release wrote it.
            create or replace function {{schema}}.levee_policy_read_once(p_policy oid, out o_using text, out o_check text) language plpgsql stable
              set search_path = {{schema}}, pg_temp set quote_all_identifiers = off
              as $$
              declare v record;
              declare v_owner text;
              declare v_command "char";
              declare v_platform oid := '{{schema}}.levee_platform()'::regprocedure::oid;
              begin
                select p.polrelid, p.polname::text as name, p.polcmd, p.polpermissive, p.polroles, p.polroles = '{0}'::oid[] as public,
                  pg_catalog.pg_get_expr(p.polqual, p.polrelid) as qual, pg_catalog.pg_get_expr(p.polwithcheck, p.polrelid) as checked,
                  a.attname::text as column_name, pg_catalog.quote_ident(a.attname) as printed, a.atttypid = 'pg_catalog.text'::regtype as spelled,
                  array(select distinct d.refobjsubid from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid
                    and d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjsubid > 0 order by 1) as columns,
                  array(select distinct d.refobjid from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid
                    and d.refclassid = 'pg_catalog.pg_proc'::regclass order by 1) as functions,
                  -- Nothing of the app's: an operator, a cast, a type or a collation of its own can print as Postgres's.
                  not exists (select 1 from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid
                    and not (d.refclassid = 'pg_catalog.pg_proc'::regclass or (d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjid = p.polrelid))) as plain
                into v
                from pg_catalog.pg_policy p
                left join pg_catalog.pg_attribute a on a.attrelid = p.polrelid and a.atttypid in ({{KeyTypeList}})
                  and a.attnum = (select min(d.refobjsubid) from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass
                    and d.objid = p.oid and d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjsubid > 0 having count(distinct d.refobjsubid) = 1)
                where p.oid = p_policy;
                if not found or not v.plain then
                  return;
                end if;
                -- Levee's records' holder reads, to the runtime role its grants named alone.
                if v.name = '{{HolderReadsPolicy}}' then
                  -- A statement of its own: Postgres resolves every function an expression names before any of it runs.
                  if to_regprocedure('{{schema}}.levee_runtime()') is null then
                    return;
                  end if;
                  if v.polcmd = 'r' and not v.polpermissive and v.checked is null and v.polroles = array[to_regrole({{schema}}.levee_runtime())::oid]
                    and v.polrelid in (select r from unnest(array[{{records}}]) t, pg_catalog.to_regclass(t) r where r is not null)
                    and v.functions = array(select f from unnest(array['{{schema}}.levee_holder()'::regprocedure::oid, '{{schema}}.levee_holders_any()'::regprocedure::oid]) f order by 1)
                    and v.qual = $k$(levee_holders_any() OR ((NOT every_holder) AND (COALESCE(holder, ''::text) = ANY (ARRAY[''::text, levee_holder()]))))$k$ then
                    o_using := $t$(select {{schema}}.levee_holders_any()) or (not every_holder and coalesce(holder, '') in ('', (select {{schema}}.levee_holder())))$t$;
                  end if;
                  return;
                end if;
                -- An app's table: what an installer of 0.15.0 to 0.17.2 wrote, to every role, its check its using where it has one.
                v_command := case when v.name in ('levee_partition_read', 'levee_parent_read') then 'r' else '*' end;
                if not v.public or v.polpermissive is distinct from (v.name <> '{{HolderPolicy}}') or v.polcmd is distinct from v_command
                  or v.checked is distinct from (case when v_command = '*' then v.qual end)
                  or v.polrelid in (select r from unnest(array[{{own}}]) t, pg_catalog.to_regclass(t) r where r is not null) then
                  return;
                end if;
                v_owner := case when v.spelled then v.printed else '(' || v.printed || ')::text' end;
                o_using := case
                  when v.name in ('levee_partition_write', 'levee_parent_write', 'levee_shared_write', 'levee_platform_only') then
                    case when cardinality(v.columns) = 0 and v.functions = array[v_platform] and v.qual = 'levee_platform()' then {{Template(platform)}} end
                  when v.column_name is null then null
                  when v.name = '{{HolderPolicy}}' then
                    case when v.functions = array(select f from unnest(array['{{schema}}.levee_holder()'::regprocedure::oid,
                        '{{schema}}.levee_holders_any()'::regprocedure::oid]) f order by 1)
                      and v.qual = '(levee_holders_any() OR (' || v.printed || ' IS NULL) OR (' || v_owner || $k$ = (NULLIF(levee_holder(), ''::text) COLLATE "C")))$k$
                      then format({{holder}}, v.column_name) end
                  when v.name = 'levee_parent_read' then
                    case when v.functions = array(select f from unnest(array[v_platform, '{{schema}}.levee_parent()'::regprocedure::oid]) f order by 1)
                      and v.qual = '(levee_platform() OR (' || v_owner || $k$ = (NULLIF(( SELECT levee_parent() AS levee_parent), ''::text) COLLATE "C")))$k$
                      then format({{parent}}, v.column_name) end
                  when v.name not in ('levee_scope', 'levee_partition_read')
                    or v.functions <> array(select f from unnest(array[v_platform, '{{schema}}.levee_scope()'::regprocedure::oid]) f order by 1) then null
                  when v.qual = '(levee_platform() OR (' || v_owner || $k$ = (NULLIF(split_part(levee_scope(), ':'::text, 1), ''::text) COLLATE "C")))$k$ then
                    format({{partition}}, v.column_name)
                  when v.name = 'levee_scope' and v.qual = '(levee_platform() OR (' || v_owner || $k$ = (NULLIF(levee_scope(), ''::text) COLLATE "C")))$k$ then
                    format({{scope}}, v.column_name)
                end;
                o_check := case when v.polcmd = '*' then o_using end;
              end $$;
            -- Every policy levee_policy_read_once moves, moved: its table locked first, as altering its policy locks it, and the
            -- policy read again, so what's moved is what's there now. Answers how many.
            create or replace function {{schema}}.levee_policies_read_once() returns integer language plpgsql volatile
              set search_path = {{schema}}, pg_temp set quote_all_identifiers = off
              as $$
              declare v record;
              declare v_moved integer := 0;
              declare v_using text;
              declare v_check text;
              begin
                for v in
                  select p.oid, p.polrelid, p.polname::text as name from pg_catalog.pg_policy p
                  where p.polname in ('levee_scope', 'levee_partition_read', 'levee_parent_read', 'levee_partition_write', 'levee_parent_write',
                      'levee_shared_write', 'levee_platform_only', '{{HolderPolicy}}', '{{HolderReadsPolicy}}')
                    and (select o.o_using from {{schema}}.levee_policy_read_once(p.oid) o) is not null
                  order by p.polrelid::regclass::text, 3
                loop
                  -- Its table by oid, alone (not a partitioned table's partitions); then the same policy, of the same name, on it.
                  execute format('lock table only %s in access exclusive mode', v.polrelid::regclass);
                  continue when not exists (select 1 from pg_catalog.pg_policy p where p.oid = v.oid and p.polrelid = v.polrelid and p.polname = v.name);
                  select o.o_using, o.o_check into v_using, v_check from {{schema}}.levee_policy_read_once(v.oid) o;
                  continue when v_using is null;
                  execute format('alter policy %I on %s using (%s)', v.name, v.polrelid::regclass, v_using)
                    || coalesce(' with check (' || v_check || ')', '');
                  v_moved := v_moved + 1;
                end loop;
                return v_moved;
              end $$;
            revoke all on function {{schema}}.levee_policy_read_once(oid), {{schema}}.levee_policies_read_once() from public;
            do $levee$ begin perform {{schema}}.levee_policies_read_once(); end $levee$;
            """;
    }
}
