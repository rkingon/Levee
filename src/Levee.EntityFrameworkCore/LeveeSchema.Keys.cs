namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>The tables of Levee's own whose policies are named as an app's isolation is, and aren't one.</summary>
    internal static string[] OwnPoliced(string schema) => [$"{schema}.{AuditTable}", $"{schema}.{AuditAggregateTable}", $"{schema}.{AuditPartTable}"];

    /// <summary>
    /// Keys compared exactly (0.15.0): each of Levee's isolation policies an earlier release installed on an app's table moved
    /// to <see cref="Keyed"/>, and each partition's parent mapped again where the mapping kept another spelling than the
    /// table naming it. A policy is moved only where everything about it is what an installer of Levee's wrote: its name,
    /// command, roles, its dependencies (this schema's functions and one column of its own table, of a key's type) and both
    /// predicates, the key cast as that installer cast it for that column or not at all; anything else is the app's, left as it
    /// is, and the Host's start names one that's Levee's by name, with the column's type to move to where it's no key's. Kept
    /// reads move on where anything moved, so a second run changes nothing.
    /// </summary>
    private static string ExactKeys(string schema)
    {
        var platform = $"{Platform(schema)} or ";
        string Moved(string key) => (platform + Keyed("%3$I", key)).Replace("'", "''", StringComparison.Ordinal);
        var (scope, partition, parent) = (Moved($"{schema}.levee_scope()"), Moved(PartitionOf(schema)), Moved($"{schema}.levee_parent()"));
        var own = string.Join(", ", OwnPoliced(schema).Select(t => $"'{t}'"));
        return $$"""
            create or replace function {{schema}}.levee_keys_exact() returns integer language plpgsql volatile
              set search_path = {{schema}}, pg_temp set quote_all_identifiers = off
              as $$
              declare v record;
              declare v_moved integer := 0;
              declare v_key text;
              declare v_owner text;
              declare v_rest text;
              declare v_cast text;
              declare v_source record;
              declare v_stale bigint;
              declare v_was text := current_setting('levee.platform', true);
              declare v_membered text := current_setting('levee.membered', true);
              begin
                for v in
                  select p.oid, p.polrelid, p.polrelid::regclass::text as relation, p.polname::text as name, p.polcmd,
                    pg_catalog.pg_get_expr(p.polqual, p.polrelid) as qual, pg_catalog.pg_get_expr(p.polwithcheck, p.polrelid) as checked,
                    a.attname::text as column_name, pg_catalog.quote_ident(a.attname) as printed, pg_catalog.format_type(a.atttypid, a.atttypmod) as type,
                    a.atttypid in ('text'::regtype, 'character varying'::regtype) as spelled, a.atttypid = 'character varying'::regtype as varying,
                    a.atttypid = 'uuid'::regtype as guid, a.atttypid in ('smallint'::regtype, 'integer'::regtype, 'bigint'::regtype) as whole,
                    a.atttypid in ({{KeyTypeList}}) as keyed,
                    array(select distinct d.refobjid from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid
                      and d.refclassid = 'pg_catalog.pg_proc'::regclass order by 1) as functions
                  from pg_catalog.pg_policy p
                  join pg_catalog.pg_attribute a on a.attrelid = p.polrelid
                    and a.attnum = (select min(d.refobjsubid) from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass
                      and d.objid = p.oid and d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjsubid > 0 having count(distinct d.refobjsubid) = 1)
                  where p.polname in ('levee_scope', 'levee_partition_read', 'levee_parent_read') and p.polpermissive and p.polroles = '{0}'::oid[]
                    and p.polcmd = case p.polname when 'levee_scope' then '*' else 'r' end
                    and p.polrelid not in (select r from unnest(array[{{own}}]) t, pg_catalog.to_regclass(t) r where r is not null)
                    and not exists (select 1 from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid
                      and not (d.refclassid = 'pg_catalog.pg_proc'::regclass or (d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjid = p.polrelid)))
                    and array(select distinct d.refobjid from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid
                          and d.refclassid = 'pg_catalog.pg_proc'::regclass order by 1)
                      = array(select f from unnest(array['{{schema}}.levee_platform()'::regprocedure::oid,
                          case when p.polname = 'levee_parent_read' then '{{schema}}.levee_parent()' else '{{schema}}.levee_scope()' end::regprocedure::oid]) f order by 1)
                loop
                  v_key := case when v.name = 'levee_parent_read' then $k$NULLIF(( SELECT levee_parent() AS levee_parent), ''::text)$k$
                    when v.qual like E'%split\\_part(%' then $k$NULLIF(split_part(levee_scope(), ':'::text, 1), ''::text)$k$
                    else $k$NULLIF(levee_scope(), ''::text)$k$ end;
                  -- A column of no key's type is no key in one spelling: left for the start to name the type it moves to.
                  continue when v.checked is distinct from case when v.polcmd = '*' then v.qual end
                    or (v.name = 'levee_partition_read' and v_key not like E'%split\\_part(%') or not v.keyed;
                  -- What an earlier installer printed for this column, at this level, and nothing else: a text column as it is, a
                  -- varchar's read as text, either equal to the key or to the key cast to varchar and read back as text; a uuid as
                  -- it is, equal to the key cast to uuid; an integer as it is, equal to the key cast to any of the integers, which
                  -- the installer took apart from the column's type and Postgres's own cross-integer equality compared; and
                  -- 0.14.0's declared Guid, its uuid read as text, equal to the whole scope's key.
                  v_owner := case when v.varying then '(' || v.printed || ')::text' else v.printed end;
                  v_rest := case when starts_with(v.qual, '(levee_platform() OR (' || v_owner || ' = ') and right(v.qual, 2) = '))'
                    then left(substr(v.qual, length('(levee_platform() OR (' || v_owner || ' = ') + 1), -2) end;
                  if v.spelled then
                    v_cast := case when starts_with(v_rest, '((' || v_key || ')::') and right(v_rest, 7) = ')::text'
                      then left(substr(v_rest, length('((' || v_key || ')::') + 1), -7) end;
                    continue when v_rest is null or (v_rest <> v_key and coalesce(v_cast, '') !~ E'^character varying(\\([0-9]+\\))?$');
                  elsif v.guid and v.name = 'levee_scope' and v.qual = '(levee_platform() OR ((' || v.printed || ')::text = ' || $k$NULLIF(levee_scope(), ''::text)$k$ || '))' then
                    null;
                  elsif v.whole then
                    continue when v_rest is null or v_rest not in ('(' || v_key || ')::smallint', '(' || v_key || ')::integer', '(' || v_key || ')::bigint');
                  else
                    continue when v_rest is distinct from '(' || v_key || ')::' || v.type;
                  end if;
                  -- Its table locked, as altering its policy locks it, and the policy read again: an owner's change committed since stays.
                  execute format('lock table only %s in access exclusive mode', v.polrelid::regclass);
                  continue when not exists (select 1 from pg_catalog.pg_policy p where p.oid = v.oid and p.polrelid = v.polrelid and p.polname = v.name
                    and p.polcmd = v.polcmd and p.polpermissive and p.polroles = '{0}'::oid[]
                    and pg_catalog.pg_get_expr(p.polqual, p.polrelid) is not distinct from v.qual
                    and pg_catalog.pg_get_expr(p.polwithcheck, p.polrelid) is not distinct from v.checked
                    and not exists (select 1 from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid
                      and not (d.refclassid = 'pg_catalog.pg_proc'::regclass or (d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjid = p.polrelid)))
                    and array(select distinct d.refobjid from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid
                          and d.refclassid = 'pg_catalog.pg_proc'::regclass order by 1) = v.functions);
                  if v.name = 'levee_parent_read' then
                    execute format('alter policy %1$I on %2$s using ({{parent}})', v.name, v.polrelid::regclass, v.column_name);
                  elsif v_key like E'%split\\_part(%' and v.name = 'levee_partition_read' then
                    execute format('alter policy %1$I on %2$s using ({{partition}})', v.name, v.polrelid::regclass, v.column_name);
                  elsif v_key like E'%split\\_part(%' then
                    execute format('alter policy %1$I on %2$s using ({{partition}}) with check ({{partition}})', v.name, v.polrelid::regclass, v.column_name);
                  else
                    execute format('alter policy %1$I on %2$s using ({{scope}}) with check ({{scope}})', v.name, v.polrelid::regclass, v.column_name);
                  end if;
                  v_moved := v_moved + 1;
                end loop;
                -- The mapping as the table naming each partition's parent spells both, byte for byte: a spelling only a
                -- collation took as the same (a case-only rename) is mapped again.
                select s.relation, s.partition_column, s.parent_column into v_source from {{schema}}.{{ScopeParentsSourceTable}} s;
                if v_source.relation is not null then
                  -- The whole table, past its policy: a migration's session a member's settings linger in would read part of it.
                  perform set_config('levee.platform', 'on', true);
                  perform set_config('levee.membered', 'off', true);
                  execute format('select count(*) from ((select %1$I::text collate "C" as p, %2$I::text collate "C" as g from %3$s '
                    || 'except select partition collate "C", parent collate "C" from {{schema}}.{{ScopeParentTable}}) '
                    || 'union all (select partition collate "C", parent collate "C" from {{schema}}.{{ScopeParentTable}} '
                    || 'except select %1$I::text collate "C", %2$I::text collate "C" from %3$s)) d',
                    v_source.partition_column, v_source.parent_column, v_source.relation) into v_stale;
                  if v_stale > 0 then
                    delete from {{schema}}.{{ScopeParentTable}};
                    execute format('insert into {{schema}}.{{ScopeParentTable}} (partition, parent) select %1$I::text, %2$I::text from %3$s',
                      v_source.partition_column, v_source.parent_column, v_source.relation);
                    delete from {{schema}}.{{PartitionClaimTable}} c where c.kind = 'route'
                      and not exists (select 1 from {{schema}}.{{ScopeParentTable}} m where m.partition = c.partition and m.parent = c.parent);
                    v_moved := v_moved + 1;
                  end if;
                  perform set_config('levee.platform', coalesce(v_was, ''), true);
                  perform set_config('levee.membered', coalesce(v_membered, ''), true);
                end if;
                return v_moved;
              end $$;
            revoke all on function {{schema}}.levee_keys_exact() from public;
            do $levee$
            begin
              if {{schema}}.levee_keys_exact() > 0 then
                perform {{schema}}.levee_read_generation_count('');
              end if;
            end $levee$;
            """;
    }
}
