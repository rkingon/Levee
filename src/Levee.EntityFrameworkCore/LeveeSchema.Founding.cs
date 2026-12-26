namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>What raises a founding write's partition already held or written in, classified as <see cref="LeveeErrors.Taken"/>.</summary>
    internal const string TakenState = "LV002";

    /// <summary>
    /// A person founding a partition (0.8.0), as their write's unit of work opens (<c>levee.joining</c>): its top role, where no one
    /// holds it and nothing was written in it, after the partition's turn, so the check and the membership it makes are one. An
    /// invitation's acceptance, the other way in, is Levee.Invitations', on the same joining setting.
    /// </summary>
    private static string Founding(string schema) => $$"""
            -- The partition a person's joining write joins: its raw scope's, since levee_scope() answers none until it's pinned.
            create or replace function {{schema}}.levee_membership_joining(p_kind text) returns text language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text := split_part(coalesce(current_setting('levee.scope', true), ''), '{{WorkScope.PartitionSeparator}}', 1);
              begin
                if coalesce(current_setting('levee.membered', true), '') <> 'on' or coalesce(current_setting('levee.joining', true), '') <> p_kind
                  or {{schema}}.levee_platform() or v_partition = '' or coalesce(current_setting('levee.subject', true), '') = '' then
                  raise exception 'A partition is joined by a person''s joining write' using errcode = '42501';
                end if;
                if current_setting('transaction_read_only') = 'on' then
                  raise exception 'A partition is joined in a write' using errcode = '25006';
                end if;
                return v_partition;
              end $$;
            -- Whether anything was ever written in partition p_partition that a founding must not take over: an audited write
            -- in it (one from before generations were counted included), a billed send or a once marker committed beside a write
            -- that rolled back, or a row of it in any table this installation's levee_scope() isolates (a platform's write,
            -- whose audit names no scope, a backfill's, raw SQL's), any holder's. Read as the platform for the probe alone: the settings are
            -- put back on the way out, and an error rolls them back with the statement. Answers yes or no, nothing of what it found.
            create index if not exists {{AuditTable}}_partition on {{schema}}.{{AuditTable}} (split_part(scope, '{{WorkScope.PartitionSeparator}}', 1));
            create or replace function {{schema}}.levee_partition_written(p_partition text) returns boolean
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_membered text := coalesce(current_setting('levee.membered', true), '');
              declare v_platform text := coalesce(current_setting('levee.platform', true), '');
              declare v_holders text := coalesce(current_setting('levee.holders', true), '');
              declare v_after text := replace(replace(replace(p_partition, E'\\', E'\\\\'), '%', E'\\%'), '_', E'\\_') || '{{WorkScope.PartitionSeparator}}%';
              declare v_written boolean;
              declare v_table record;
              begin
                perform set_config('levee.membered', 'off', true);
                perform set_config('levee.platform', 'on', true);
                perform set_config('levee.holders', 'any', true);
                v_written := exists (select 1 from {{schema}}.{{AuditTable}} a
                    where split_part(a.scope, '{{WorkScope.PartitionSeparator}}', 1) = p_partition)
                  or exists (select 1 from {{schema}}.{{BilledSendTable}} b where b.scope = p_partition or b.scope like v_after)
                  or exists (select 1 from {{schema}}.{{OnceTable}} o where o.scope = p_partition or o.scope like v_after)
                  or (to_regclass('{{schema}}.{{UsageTable}}') is not null
                    and exists (select 1 from {{schema}}.{{UsageTable}} u where u.scope = p_partition or u.scope like v_after));
                for v_table in
                  select distinct p.polrelid::regclass as relation, a.attname as name, a.atttypid::regtype as type,
                    pg_catalog.pg_get_expr(p.polqual, p.polrelid) like '%split_part(%' as partition_level, t.typcategory = 'S' as spelled
                  from pg_catalog.pg_policy p
                  join pg_catalog.pg_depend f on f.classid = 'pg_catalog.pg_policy'::regclass and f.objid = p.oid
                    and f.refclassid = 'pg_catalog.pg_proc'::regclass and f.refobjid = '{{schema}}.levee_scope()'::regprocedure
                  join pg_catalog.pg_depend c on c.classid = 'pg_catalog.pg_policy'::regclass and c.objid = p.oid
                    and c.refclassid = 'pg_catalog.pg_class'::regclass and c.refobjid = p.polrelid and c.refobjsubid > 0
                  join pg_catalog.pg_attribute a on a.attrelid = p.polrelid and a.attnum = c.refobjsubid
                  join pg_catalog.pg_type t on t.oid = a.atttypid
                  where p.polname in ('levee_scope', 'levee_partition_read')
                    -- The audit's are read above by its own scope alone: their policies read a parent beside it.
                    and p.polrelid not in ('{{schema}}.{{AuditTable}}'::regclass, '{{schema}}.{{AuditAggregateTable}}'::regclass, '{{schema}}.{{AuditPartTable}}'::regclass)
                loop
                  exit when v_written;
                  -- Judged by the column's own text, byte for byte, as its policy reads it (LeveeSchema.Keyed): a row of '1' is
                  -- no row of '01'. A column of the whole scope that spells its keys holds the partition's modes too (acme:live).
                  if not v_table.partition_level and v_table.spelled then
                    execute format('select exists (select 1 from %1$s where (%2$I = $1 and %2$I::text = $1 collate "C") or %2$I::text collate "C" like $2)',
                      v_table.relation, v_table.name) into v_written using p_partition, v_after;
                  else
                    -- Its type's own equality first, which its index answers; a key that isn't a value of the type names none of its rows.
                    continue when not pg_catalog.pg_input_is_valid(p_partition, v_table.type::text);
                    execute format('select exists (select 1 from %1$s where %2$I = $1::%3$s and %2$I::text = $1 collate "C")', v_table.relation, v_table.name, v_table.type)
                      into v_written using p_partition;
                  end if;
                end loop;
                perform set_config('levee.platform', v_platform, true);
                perform set_config('levee.holders', v_holders, true);
                perform set_config('levee.membered', v_membered, true);
                return v_written;
              end $$;
            revoke all on function {{schema}}.levee_partition_written(text) from public;
            {{DroppedWhile($"{schema}.levee_membership_found(text)", "TABLE(o_role text, o_joined boolean)")}}
            -- The caller the transaction's partition's first member, holding p_top: after the partition's turn, refused where it
            -- has a member or anything was ever written in it. Answers the caller's own roles when they became a member while it waited.
            create or replace function {{schema}}.levee_membership_found(p_top text) returns table (o_roles text[], o_joined boolean)
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text := {{schema}}.levee_membership_joining('found');
              declare v_subject text := current_setting('levee.subject', true);
              declare v_roles text[];
              begin
                if coalesce(p_top, '') = '' then
                  raise exception 'A partition is founded as its top role' using errcode = '22023';
                end if;
                -- The mapping's lock before the turn, as a move takes it before the mapping's rows: a partition under a parent
                -- is that parent's, so it's taken.
                perform pg_advisory_xact_lock_shared(hashtextextended('{{ScopeParentTable}}:' || v_partition, 0));
                perform {{schema}}.levee_membership_turn(v_partition);
                select m.declared_roles into v_roles from {{schema}}.{{MembershipTable}} m where m.partition = v_partition and m.subject = v_subject for share;
                if v_roles is null then
                  if exists (select 1 from {{schema}}.{{MembershipTable}} m where m.partition = v_partition)
                    or exists (select 1 from {{schema}}.{{ReadGenerationTable}} g where g.partition = v_partition)
                    or exists (select 1 from {{schema}}.{{ScopeParentTable}} p where p.partition = v_partition)
                    or {{schema}}.levee_partition_written(v_partition) then
                    raise exception 'The partition % is taken', v_partition using errcode = '{{TakenState}}';
                  end if;
                  insert into {{schema}}.{{MembershipTable}} (partition, subject, declared_roles) values (v_partition, v_subject, array[p_top]);
                end if;
                perform set_config('levee.member', '{{PinnedMember}}' || v_partition, true);
                return query select coalesce(v_roles, array[p_top]), v_roles is null;
              end $$;
            revoke all on function {{schema}}.levee_membership_joining(text) from public;
            revoke all on function {{schema}}.levee_membership_found(text) from public;
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", FoundingFunctions(schema))}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>The functions the runtime role founds a partition through.</summary>
    internal static string[] FoundingFunctions(string schema) => [$"{schema}.levee_membership_found(text)"];
}
