namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>Each partition's parent, kept in step with the app's own table by <see cref="ScopeParents"/>'s triggers.</summary>
    internal const string ScopeParentTable = "levee_scope_parent";

    /// <summary>The one table, and its two columns, the app named as where its partitions' parents are.</summary>
    internal const string ScopeParentsSourceTable = "levee_scope_parents_source";

    /// <summary>Keys claimed under a parent by work its caller hands one of its partitions (<see cref="IPartitionClaims"/>).</summary>
    internal const string PartitionClaimTable = "levee_partition_claim";

    /// <summary>
    /// What a transaction's <c>levee.parent</c> holds once the unit of work pins it: this, then the parent (nothing after it
    /// for none). Set on purpose, it can't be mistaken for the empty value a setting falls back to after a transaction that
    /// set it locally ends, which means it was never pinned.
    /// </summary>
    internal const string PinnedParent = "=";

    /// <summary>A write that isn't the platform's made, moved or removed a partition.</summary>
    internal const string ParentMovedState = "LVP01";

    /// <summary>
    /// A predicate admitting the platform alone, as Postgres prints it with Levee's schema on the search path or off it: the
    /// call as it is, or read once a statement.
    /// </summary>
    private static string PlatformPrinted(string schema) =>
        string.Join(", ", new[] { $"{schema}.levee_platform()", "levee_platform()" }
            .SelectMany(call => new[] { call, $"( SELECT {call} AS levee_platform)" }).Select(p => $"'{p}'"));

    /// <summary>
    /// The parent above each partition (0.0.1-alpha.6.3): a mapping Levee keeps, the functions that read it, and the runtime
    /// role's way in, which is through the functions alone. A transaction's parent is pinned as its unit of work opens
    /// (<c>levee_scope_parent_pin</c>), so its admission and its handler see one parent even if a move commits between them;
    /// a transaction nothing pinned (a Host from before this release, still running as the schema is upgraded) looks it up
    /// statement by statement instead.
    /// </summary>
    private static string Parents(string schema) => $$"""
            create table if not exists {{schema}}.{{ScopeParentTable}} (
              partition text primary key,
              parent text not null check (parent <> '')
            );
            create table if not exists {{schema}}.{{ScopeParentsSourceTable}} (
              only_one boolean primary key default true check (only_one),
              relation regclass not null,
              partition_column name not null,
              parent_column name not null
            );
            create table if not exists {{schema}}.{{PartitionClaimTable}} (
              parent text not null,
              kind text not null check (kind in ('dedup', 'route')),
              key text not null check (key <> ''),
              partition text not null,
              at timestamptz not null default now(),
              primary key (parent, kind, key)
            );
            create index if not exists {{PartitionClaimTable}}_partition on {{schema}}.{{PartitionClaimTable}} (partition) where kind = 'route';
            revoke all on table {{schema}}.{{ScopeParentTable}} from public;
            revoke all on table {{schema}}.{{ScopeParentsSourceTable}} from public;
            revoke all on table {{schema}}.{{PartitionClaimTable}} from public;
            -- The scope's own partition's parent, looked up: what a pin holds, and what an unpinned transaction reads each time.
            create or replace function {{schema}}.levee_scope_parent_lookup() returns text language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select p.parent from {{schema}}.{{ScopeParentTable}} p
                    where {{schema}}.levee_scope() <> '' and p.partition = split_part({{schema}}.levee_scope(), '{{WorkScope.PartitionSeparator}}', 1) $$;
            -- Null for the platform, which every parent's rows are open to anyway, and for a scope with no parent.
            create or replace function {{schema}}.levee_parent() returns text language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select case
                when {{schema}}.levee_platform() then null
                -- A member's transaction its membership didn't pin reads no partition, so no parent either, whatever is pinned;
                -- at a parent's level, only the parent its membership there pinned.
                when coalesce(current_setting('levee.membered', true), '') = 'on' and {{schema}}.levee_scope() = '' then
                  case when coalesce(current_setting('levee.scope', true), '') = ''
                    and length(coalesce(current_setting('levee.parent_member', true), '')) > {{PinnedParent.Length}}
                    and current_setting('levee.parent_member', true) = coalesce(current_setting('levee.parent', true), '')
                  then substr(current_setting('levee.parent', true), {{PinnedParent.Length + 1}}) end
                when starts_with(coalesce(current_setting('levee.parent', true), ''), '{{PinnedParent}}')
                  then nullif(substr(current_setting('levee.parent', true), {{PinnedParent.Length + 1}}), '')
                else {{schema}}.levee_scope_parent_lookup() end $$;
            -- What the unit of work sets levee.parent to, after levee.scope: no argument, so the runtime role learns only its own
            -- scope's parent.
            create or replace function {{schema}}.levee_scope_parent_pin() returns text language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select '{{PinnedParent}}' || case when {{schema}}.levee_platform() then '' else coalesce({{schema}}.levee_scope_parent_lookup(), '') end $$;
            -- What the unit of work pins a partition's transaction with for a caller held to p_parent (an organization's webhook),
            -- in place of levee_scope_parent_pin: the partition's row, held for share in a write so a move waits for its commit,
            -- is p_parent's, or nothing is pinned and it answers false. Read-only, Postgres takes no lock: the unit of work runs
            -- such a read at repeatable read, so every statement after sees the snapshot this one checked.
            create or replace function {{schema}}.levee_scope_parent_hold(p_parent text) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_parent text;
              begin
                if {{schema}}.levee_platform() or {{schema}}.levee_scope() = '' or coalesce(p_parent, '') = '' then
                  return false;
                end if;
                if current_setting('transaction_read_only') = 'on' then
                  select p.parent into v_parent from {{schema}}.{{ScopeParentTable}} p
                    where p.partition = split_part({{schema}}.levee_scope(), '{{WorkScope.PartitionSeparator}}', 1);
                else
                  select p.parent into v_parent from {{schema}}.{{ScopeParentTable}} p
                    where p.partition = split_part({{schema}}.levee_scope(), '{{WorkScope.PartitionSeparator}}', 1) for share;
                end if;
                if v_parent is distinct from p_parent then
                  return false;
                end if;
                perform set_config('levee.parent', '{{PinnedParent}}' || v_parent, true);
                perform set_config('levee.parent_held', v_parent, true);
                return true;
              end $$;
            -- A read at p_parent's level: no partition (levee.scope is ''), read-only, its parent pinned. False, pinning nothing,
            -- for any other transaction.
            create or replace function {{schema}}.levee_scope_parent_pin_level(p_parent text) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if {{schema}}.levee_platform() or {{schema}}.levee_scope() <> '' or coalesce(p_parent, '') = ''
                  or current_setting('transaction_read_only') <> 'on' then
                  return false;
                end if;
                perform set_config('levee.parent', '{{PinnedParent}}' || p_parent, true);
                return true;
              end $$;
            -- Whether the transaction reads at a parent's level: no partition, its parent pinned. It reads the transaction's own
            -- settings and nothing else, as levee_scope() does, so every role a policy that calls it holds may.
            create or replace function {{schema}}.levee_parent_level() returns boolean language sql stable security invoker
              set search_path = {{schema}}, pg_temp
              as $$ select not {{schema}}.levee_platform() and {{schema}}.levee_scope() = ''
                and starts_with(coalesce(current_setting('levee.parent', true), ''), '{{PinnedParent}}')
                and length(current_setting('levee.parent', true)) > {{PinnedParent.Length}} $$;
            -- The parent a member's transaction at its level is pinned to, their membership there pinned it, a read's or a write's;
            -- null for every other, a caller held to the parent by its credentials and a partition's member included: what the
            -- audit's own records at a parent are read by (0.18.0). Settings alone, as levee_parent_level() reads them.
            create or replace function {{schema}}.levee_parent_member_read() returns text language sql stable security invoker
              set search_path = {{schema}}, pg_temp
              as $$ select case when not {{schema}}.levee_platform()
                  and coalesce(current_setting('levee.membered', true), '') = 'on'
                  and coalesce(current_setting('levee.scope', true), '') = ''
                  and length(coalesce(current_setting('levee.parent_member', true), '')) > {{PinnedParent.Length}}
                  and current_setting('levee.parent_member', true) = coalesce(current_setting('levee.parent', true), '')
                then substr(current_setting('levee.parent_member', true), {{PinnedParent.Length + 1}}) end $$;
            -- The parent whose own rows a member's write at its level writes (0.18.0): their membership there pinned it, the unit
            -- of work declared the write a member's (levee.parent_write, which no earlier Host sets) and it joins no one (an
            -- invitee's acceptance is no role's grant). The raw scope, never levee_scope(), which reads '' for a partition's
            -- member nothing pinned. Null for every other transaction, the platform's included: its own predicate admits it.
            -- Settings alone, as levee_parent_level() reads them, so every role a policy that calls it holds may.
            create or replace function {{schema}}.levee_parent_writer() returns text language sql stable security invoker
              set search_path = {{schema}}, pg_temp
              as $$ select case when not {{schema}}.levee_platform()
                  and coalesce(current_setting('levee.membered', true), '') = 'on'
                  and coalesce(current_setting('levee.scope', true), '') = ''
                  and coalesce(current_setting('levee.joining', true), '') = ''
                  and coalesce(current_setting('levee.parent_write', true), '') = 'on'
                  and current_setting('transaction_read_only') = 'off'
                  and length(coalesce(current_setting('levee.parent_member', true), '')) > {{PinnedParent.Length}}
                  and current_setting('levee.parent_member', true) = coalesce(current_setting('levee.parent', true), '')
                then substr(current_setting('levee.parent_member', true), {{PinnedParent.Length + 1}}) end $$;
            -- A claim of p_key under the transaction's held parent, for its partition: made, or the partition holding it. Its
            -- partition's row is held for share again and must still be the held parent's (a transient refusal, retried,
            -- otherwise), so a move waits for this transaction and its claims commit or roll back with its write.
            create or replace function {{schema}}.levee_partition_claim(p_kind text, p_key text) returns table (acquired boolean, holder text)
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text := split_part({{schema}}.levee_scope(), '{{WorkScope.PartitionSeparator}}', 1);
              declare v_held text := coalesce(current_setting('levee.parent_held', true), '');
              declare v_parent text;
              declare v_holder text;
              begin
                if {{schema}}.levee_platform() or {{schema}}.levee_scope() = '' or v_held = ''
                  or coalesce(current_setting('levee.parent', true), '') <> '{{PinnedParent}}' || v_held then
                  raise exception 'A claim is made in a partition''s write by a caller held to its parent' using errcode = '42501';
                end if;
                if p_kind is null or p_kind not in ('dedup', 'route') or coalesce(p_key, '') = '' then
                  raise exception 'A claim is a dedup or a route, of a key that isn''t empty' using errcode = '22023';
                end if;
                select p.parent into v_parent from {{schema}}.{{ScopeParentTable}} p where p.partition = v_partition for share;
                if v_parent is distinct from v_held then
                  raise exception 'The partition moved from its parent since its transaction was pinned' using errcode = '40001';
                end if;
                insert into {{schema}}.{{PartitionClaimTable}} as c (parent, kind, key, partition) values (v_held, p_kind, p_key, v_partition)
                  on conflict do nothing returning c.partition into v_holder;
                if v_holder is not null then
                  return query select true, v_holder;
                  return;
                end if;
                select c.partition into v_holder from {{schema}}.{{PartitionClaimTable}} c where c.parent = v_held and c.kind = p_kind and c.key = p_key;
                return query select false, v_holder;
              end $$;
            -- The partition holding p_key's route under the parent a parent-level read is pinned to; null for any other transaction.
            create or replace function {{schema}}.levee_partition_route(p_key text) returns text language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select c.partition from {{schema}}.{{PartitionClaimTable}} c
                    where {{schema}}.levee_parent_level() and c.parent = {{schema}}.levee_parent() and c.kind = 'route' and c.key = p_key $$;
            -- Whether a parent is declared at all: the unit of work pins only then, so an app with none spends no round trip on it.
            create or replace function {{schema}}.levee_scope_parents_declared() returns boolean language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select exists (select 1 from {{schema}}.{{ScopeParentsSourceTable}}) $$;
            -- Whether p_policy is the member-write policy EnableScopeParentWrites makes on p_column: for every command, its check
            -- its using, depending on that one column and Levee's two functions alone, printed as the installer writes it, each
            -- call as it is or read once a statement. A policy is held by what it says, not by its name.
            create or replace function {{schema}}.levee_parent_member_write_held(p_policy oid, p_column name) returns boolean language sql stable security definer
              set search_path = {{schema}}, pg_temp set quote_all_identifiers = off
              as $$
                with policy as (
                  select p.oid, p.polrelid, p.polcmd, p.polpermissive, p.polroles,
                    replace(pg_catalog.pg_get_expr(p.polqual, p.polrelid), '{{schema}}.levee_', 'levee_') as qual,
                    replace(pg_catalog.pg_get_expr(p.polwithcheck, p.polrelid), '{{schema}}.levee_', 'levee_') as checked
                  from pg_catalog.pg_policy p where p.oid = p_policy and p.polname = 'levee_parent_member_write'),
                owner as (
                  select case when a.atttypid = 'text'::regtype then pg_catalog.quote_ident(a.attname::text)
                    else '(' || pg_catalog.quote_ident(a.attname::text) || ')::text' end as printed, a.attnum
                  from policy x join pg_catalog.pg_attribute a on a.attrelid = x.polrelid and a.attname = p_column)
                select exists (select 1 from policy x cross join owner o
                  where x.polcmd = '*' and x.polpermissive and x.polroles = '{0}'::oid[] and x.checked = x.qual
                    and x.qual in (
                      '(levee_platform() OR (' || o.printed || ' = (NULLIF(( SELECT levee_parent_writer() AS levee_parent_writer), ''''::text) COLLATE "C")))',
                      '(( SELECT levee_platform() AS levee_platform) OR (' || o.printed || ' = (( SELECT NULLIF(levee_parent_writer(), ''''::text) AS "nullif") COLLATE "C")))')
                    and not exists (select 1 from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = x.oid
                      and not (d.refclassid = 'pg_catalog.pg_proc'::regclass
                          and d.refobjid in (to_regprocedure('{{schema}}.levee_platform()'), to_regprocedure('{{schema}}.levee_parent_writer()'))
                        or d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjid = x.polrelid and d.refobjsubid in (0, o.attnum)))
                    and exists (select 1 from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = x.oid
                      and d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjid = x.polrelid and d.refobjsubid = o.attnum))
              $$;
            -- What lets a partition write the table naming its parent: a permissive policy that admits a write to anyone but the
            -- platform, or no forced row-level security at all. A member's write at the parent's level is held by its parent
            -- column, p_parent_column, and makes, moves and removes no partition, which the table's triggers refuse: only where
            -- every write fires them, so never on a table whose partitions or inheriting tables are written apart.
            create or replace function {{schema}}.levee_scope_parents_unheld(p_source regclass, p_parent_column name) returns setof text language sql stable security definer
              set search_path = {{schema}}, pg_temp set quote_all_identifiers = off
              as $$
                select p_source::text || ': not held by forced row-level security, so a partition could write its own parent'
                from pg_catalog.pg_class c
                where c.oid = p_source and not (c.relrowsecurity and c.relforcerowsecurity
                  and exists (select 1 from pg_catalog.pg_policy p where p.polrelid = p_source))
                union all
                select p_source::text || ': its policy ' || p.polname || ' admits a write to more than the platform, so a partition could write its own parent'
                from pg_catalog.pg_policy p
                where p.polrelid = p_source and p.polpermissive and p.polcmd <> 'r'
                  and not {{schema}}.levee_parent_member_write_held(p.oid, p_parent_column)
                  and (coalesce(pg_catalog.pg_get_expr(p.polwithcheck, p.polrelid), pg_catalog.pg_get_expr(p.polqual, p.polrelid), '')
                         not in ({{PlatformPrinted(schema)}})
                    or coalesce(pg_catalog.pg_get_expr(p.polqual, p.polrelid), '{{schema}}.levee_platform()')
                         not in ({{PlatformPrinted(schema)}}))
                union all
                select p_source::text || ': its members write it at the parent''s level, and it''s partitioned or inherits, and a write through another of its tables fires none of its triggers'
                from pg_catalog.pg_class c
                where c.oid = p_source
                  and exists (select 1 from pg_catalog.pg_policy p where p.polrelid = p_source and p.polname = 'levee_parent_member_write')
                  and (c.relkind = 'p' or exists (select 1 from pg_catalog.pg_inherits i where i.inhparent = p_source or i.inhrelid = p_source))
              $$;
            -- By the parent column the table is declared with; before it's declared, by none, so only the platform may write it.
            create or replace function {{schema}}.levee_scope_parents_unheld(p_source regclass) returns setof text language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select {{schema}}.levee_scope_parents_unheld(p_source,
                    (select s.parent_column from {{schema}}.{{ScopeParentsSourceTable}} s where s.relation = p_source)) $$;
            -- Each parent's table whose column isn't the parent column's type: the two could spell one parent differently ('01'
            -- and 1), whichever was declared first.
            create or replace function {{schema}}.levee_scope_parents_mistyped(p_source regclass, p_parent_column name) returns setof text language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
                select distinct p.polrelid::regclass::text || '.' || a.attname || ' is ' || pg_catalog.format_type(a.atttypid, a.atttypmod)
                  || ', not ' || pg_catalog.format_type(s.atttypid, s.atttypmod) || ' as ' || p_source::text || '.' || p_parent_column
                  || ' is, so the two could name one parent differently'
                from pg_catalog.pg_policy p
                join pg_catalog.pg_depend d on d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid
                  and d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjsubid > 0
                join pg_catalog.pg_attribute a on a.attrelid = d.refobjid and a.attnum = d.refobjsubid
                join pg_catalog.pg_attribute s on s.attrelid = p_source and s.attname = p_parent_column
                where p.polname = 'levee_parent_read' and (a.atttypid, a.atttypmod) is distinct from (s.atttypid, s.atttypmod)
              $$;
            -- What holds the mapping, wrong: read by the Host's start, as the runtime role, which reads none of it.
            create or replace function {{schema}}.levee_scope_parents_problems() returns setof text language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
                -- A trigger fires in an ordinary session only enabled as origin or always: a replica's, or a disabled one, doesn't.
                -- Each as its installer makes it: after the statement, for its one event, with no condition, its transition tables named.
                select s.relation::text || ': its trigger ' || t.name || ' is missing, disabled, fires on a replica alone, runs another function, or isn''t the one EnableScopeParents makes'
                from {{schema}}.{{ScopeParentsSourceTable}} s
                cross join (values ('levee_scope_parent_insert', 4, null, 'new_rows'), ('levee_scope_parent_update', 16, 'old_rows', 'new_rows'),
                  ('levee_scope_parent_delete', 8, 'old_rows', null), ('levee_scope_parent_truncate', 32, null, null)) t(name, type, old, new)
                where not exists (select 1 from pg_catalog.pg_trigger g where g.tgrelid = s.relation and g.tgname = t.name
                  and g.tgenabled in ('O', 'A') and g.tgfoid = to_regprocedure('{{schema}}.levee_scope_parent_sync()')
                  and g.tgtype = t.type and g.tgqual is null and g.tgoldtable is not distinct from t.old and g.tgnewtable is not distinct from t.new)
                union all
                select u from {{schema}}.{{ScopeParentsSourceTable}} s cross join lateral {{schema}}.levee_scope_parents_unheld(s.relation, s.parent_column) u
                union all
                select m from {{schema}}.{{ScopeParentsSourceTable}} s cross join lateral {{schema}}.levee_scope_parents_mistyped(s.relation, s.parent_column) m
                union all
                -- A key's own text is how the mapping holds it: a type that prints one value more than one way would map it twice.
                select s.relation::text || '.' || a.attname || ' is ' || pg_catalog.format_type(a.atttypid, a.atttypmod) || ', which holds no key in one spelling'
                from {{schema}}.{{ScopeParentsSourceTable}} s
                join pg_catalog.pg_attribute a on a.attrelid = s.relation and a.attname in (s.partition_column, s.parent_column)
                where a.atttypid not in ({{KeyTypeList}})
              $$;
            -- The app's table, statement by statement: each partition the statement touched is mapped again from the table as it
            -- now is, never from the statement's own rows, which a nested write (an app's trigger moving the row it inserted)
            -- may have changed since. Read as the platform, past the table's own policy, for this function alone. Every kept
            -- read moves on (a write of no tenant's), since what any partition's parent is may have changed. An update that
            -- leaves every row's partition and parent as they were (a project renamed) maps nothing anew and locks nothing,
            -- so a partition's write that holds its mapping row for share never waits on it. Making, moving or removing a partition
            -- is the platform's alone, a member's write at the parent's level and a cascade from one included.
            create or replace function {{schema}}.levee_scope_parent_sync() returns trigger language plpgsql security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare s record;
              declare v_touched text[];
              declare v_partitions text[];
              declare v_parents text[];
              declare v_empty text;
              declare v_moved boolean;
              declare v_rows boolean;
              declare v_was text := current_setting('levee.platform', true);
              -- Read before this function makes itself the platform: the platform's write, or the table owner's own (a migration).
              declare v_platform boolean := {{schema}}.levee_platform()
                or pg_catalog.pg_has_role(session_user, (select c.relowner from pg_catalog.pg_class c where c.oid = tg_relid), 'MEMBER');
              begin
                select * into s from {{schema}}.{{ScopeParentsSourceTable}};
                if s is null or s.relation <> tg_relid then
                  return null;
                end if;
                if tg_op = 'UPDATE' then
                  execute format('select exists (select %1$I::text collate "C", %2$I::text collate "C" from old_rows except select %1$I::text collate "C", %2$I::text collate "C" from new_rows) '
                      || 'or exists (select %1$I::text collate "C", %2$I::text collate "C" from new_rows except select %1$I::text collate "C", %2$I::text collate "C" from old_rows)',
                    s.partition_column, s.parent_column) into v_moved;
                  if not v_moved then
                    execute 'select exists (select 1 from new_rows)' into v_rows;
                    if v_rows and to_regprocedure('{{schema}}.levee_read_generation_count(text)') is not null then
                      perform {{schema}}.levee_read_generation_count('');
                    end if;
                    return null;
                  end if;
                elsif tg_op <> 'TRUNCATE' then
                  -- Each transition table read by a statement of its own, as every one here is: one trigger's has no other's.
                  execute format('select exists (select 1 from %s)', case tg_op when 'INSERT' then 'new_rows' else 'old_rows' end) into v_rows;
                  if not v_rows then
                    return null;
                  end if;
                end if;
                if not v_platform then
                  raise exception 'A write that isn''t the platform''s made, moved or removed a partition in %', tg_relid::regclass
                    using errcode = '{{ParentMovedState}}';
                end if;
                if tg_op = 'TRUNCATE' then
                  delete from {{schema}}.{{ScopeParentTable}};
                  delete from {{schema}}.{{PartitionClaimTable}} c where c.kind = 'route';
                else
                  if tg_op = 'INSERT' then
                    execute format('select array_agg(%1$I::text collate "C") from new_rows', s.partition_column) into v_touched;
                  elsif tg_op = 'UPDATE' then
                    execute format('select array_agg(p) from (select %1$I::text collate "C" p from old_rows union select %1$I::text collate "C" from new_rows) t', s.partition_column)
                      into v_touched;
                  else
                    execute format('select array_agg(%1$I::text collate "C") from old_rows', s.partition_column) into v_touched;
                  end if;
                  -- Before any of the mapping's rows, in one order: a founding takes the same lock shared before it reads the
                  -- mapping, so a partition mapped as it's founded is one or the other, never both.
                  perform pg_advisory_xact_lock(hashtextextended('{{ScopeParentTable}}:' || t.p, 0))
                    from (select distinct p from unnest(v_touched) p where p is not null order by p) t;
                  perform set_config('levee.platform', 'on', true);
                  execute format('select string_agg(%1$I::text, '', '') from %3$s where %1$I::text = any ($1) and %1$I::text collate "C" = any ($1) and nullif(%2$I::text, '''') is null',
                    s.partition_column, s.parent_column, s.relation) into v_empty using v_touched;
                  if v_empty is not null then
                    raise exception 'A partition''s parent is never empty: %', v_empty using errcode = '23514';
                  end if;
                  -- Taken for update, in one order: a write a caller held to a parent sends holds its partition's row for share from
                  -- its pin to its commit, so a move waits for it, never lands between its pin and its claims.
                  perform 1 from {{schema}}.{{ScopeParentTable}} m where m.partition = any (v_touched) order by m.partition for update;
                  execute format('select coalesce(array_agg(%1$I::text), ''{}''), coalesce(array_agg(%2$I::text), ''{}'') from %3$s where %1$I::text = any ($1) and %1$I::text collate "C" = any ($1)',
                    s.partition_column, s.parent_column, s.relation) into v_partitions, v_parents using v_touched;
                  -- An ended partition is never mapped again: read in a statement of its own, after the mapping's lock an ending
                  -- holds from its write's open, which only read committed sees committed while it waited.
                  if exists (select 1 from unnest(v_partitions, v_parents) n(p, g)
                             where not exists (select 1 from {{schema}}.{{ScopeParentTable}} m where m.partition = n.p and m.parent = n.g)) then
                    if current_setting('transaction_isolation') <> 'read committed' then
                      raise exception 'A partition is mapped to its parent in a transaction at read committed' using errcode = '25001',
                        hint = 'Fix: make, or move, the partition''s row in a transaction at read committed, the default: only it sees an ending that committed while it waited.';
                    end if;
                    select string_agg(e.partition, ', ' order by e.partition) into v_empty from {{schema}}.{{PartitionEndedTable}} e where e.partition = any (v_partitions);
                    if v_empty is not null then
                      raise exception 'The partition % was ended, and an ended partition is never mapped again', v_empty using errcode = '{{PartitionEndedState}}';
                    end if;
                  end if;
                  delete from {{schema}}.{{ScopeParentTable}} m where m.partition = any (v_touched) and not (m.partition = any (v_partitions));
                  insert into {{schema}}.{{ScopeParentTable}} (partition, parent) select * from unnest(v_partitions, v_parents)
                    on conflict (partition) do update set parent = excluded.parent where {{schema}}.{{ScopeParentTable}}.parent is distinct from excluded.parent;
                  -- A route is its partition's under its parent: a partition moved or gone takes its routes with it. An event's
                  -- claim is the parent's, and stays.
                  delete from {{schema}}.{{PartitionClaimTable}} c where c.kind = 'route' and c.partition = any (v_touched)
                    and not exists (select 1 from {{schema}}.{{ScopeParentTable}} m where m.partition = c.partition and m.parent = c.parent);
                  perform set_config('levee.platform', coalesce(v_was, ''), true);
                end if;
                if to_regprocedure('{{schema}}.levee_read_generation_count(text)') is not null then
                  perform {{schema}}.levee_read_generation_count('');
                end if;
                return null;
              end $$;
            revoke all on function {{schema}}.levee_scope_parent_lookup() from public;
            revoke all on function {{schema}}.levee_parent() from public;
            revoke all on function {{schema}}.levee_scope_parent_pin() from public;
            revoke all on function {{schema}}.levee_scope_parents_declared() from public;
            revoke all on function {{schema}}.levee_scope_parents_problems() from public;
            revoke all on function {{schema}}.levee_scope_parents_unheld(regclass) from public;
            revoke all on function {{schema}}.levee_scope_parents_unheld(regclass, name) from public;
            revoke all on function {{schema}}.levee_parent_member_write_held(oid, name) from public;
            revoke all on function {{schema}}.levee_scope_parents_mistyped(regclass, name) from public;
            revoke all on function {{schema}}.levee_scope_parent_sync() from public;
            revoke all on function {{schema}}.levee_scope_parent_hold(text) from public;
            revoke all on function {{schema}}.levee_scope_parent_pin_level(text) from public;
            revoke all on function {{schema}}.levee_partition_claim(text, text) from public;
            revoke all on function {{schema}}.levee_partition_route(text) from public;
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{schema}}.levee_parent(), {{schema}}.levee_scope_parent_pin(), '
                  || '{{schema}}.levee_scope_parents_declared(), {{schema}}.levee_scope_parents_problems(), '
                  || '{{schema}}.levee_scope_parent_hold(text), {{schema}}.levee_scope_parent_pin_level(text), '
                  || '{{schema}}.levee_partition_claim(text, text), {{schema}}.levee_partition_route(text) to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>
    /// Names <paramref name="table"/> as where each partition's parent is: its <paramref name="partitionColumn"/> is a scope's
    /// partition (what's before the key's first <c>:</c>, a project), its <paramref name="parentColumn"/> the parent above it
    /// (an organization). Levee keeps a mapping in step with the table, statement by statement, and a table under
    /// <see cref="ParentIsolation"/> is read by every partition of its parent's alone. Moving a partition to another parent is
    /// an update of its row. Refused unless the partition column is unique by itself, both columns are not null, and the table
    /// is held by <see cref="ParentIsolation"/>, <see cref="Shared"/> or <see cref="PartitionReadOnly"/>, which only the platform writes, so no partition
    /// chooses its own parent; and refused for a second table, since a schema has one hierarchy. Run by the owner after
    /// the table's policy; the rows already there are mapped as it runs.
    /// </summary>
    public static string ScopeParents(string table, string partitionColumn, string parentColumn, string schema = "public")
    {
        Identifier(schema, nameof(schema));
        var relation = Relation(table, nameof(table));
        Quoted(partitionColumn, nameof(partitionColumn));
        Quoted(parentColumn, nameof(parentColumn));
        var literal = relation.Replace("'", "''", StringComparison.Ordinal);
        return $$"""
            do $levee$
            declare v_table regclass := '{{literal}}'::regclass;
            declare v_was text := current_setting('levee.platform', true);
            declare v_declared regclass;
            declare v_problems text;
            declare v_keys text[];
            begin
              if to_regprocedure('{{schema}}.levee_parent()') is null then
                raise exception 'Levee''s schema has no parents yet' using hint = 'Fix: run LeveeSchema.Upgrade (UpgradeLeveeSchema in a migration) as the owner first.';
              end if;
              select relation into v_declared from {{schema}}.{{ScopeParentsSourceTable}};
              if v_declared is not null and v_declared <> v_table then
                raise exception '% already names each partition''s parent, and a schema has one hierarchy', v_declared
                  using hint = 'Fix: keep the parents in ' || v_declared::text || ', or drop its triggers and its row in {{schema}}.{{ScopeParentsSourceTable}} first.';
              end if;
              if exists (select 1 from pg_catalog.pg_attribute a where a.attrelid = v_table and a.attname in ('{{partitionColumn}}', '{{parentColumn}}') and not a.attnotnull) then
                raise exception '%''s {{partitionColumn}} and {{parentColumn}} must both be not null', v_table
                  using hint = 'Fix: alter table ' || v_table::text || ' alter column ... set not null: a row with no partition or no parent maps nothing.';
              end if;
              if (select count(*) from pg_catalog.pg_attribute a where a.attrelid = v_table and a.attname in ('{{partitionColumn}}', '{{parentColumn}}') and a.attnum > 0 and not a.attisdropped) <> 2 then
                raise exception '% has no column {{partitionColumn}} or no column {{parentColumn}}', v_table;
              end if;
              if exists (select 1 from pg_catalog.pg_attribute a where a.attrelid = v_table and a.attname in ('{{partitionColumn}}', '{{parentColumn}}')
                         and a.atttypid not in ({{KeyTypeList}})) then
                raise exception '%''s {{partitionColumn}} and {{parentColumn}} must each hold a key in one spelling', v_table
                  using hint = 'Fix: text, varchar, uuid, smallint, integer or bigint: the mapping holds each as its own text. An earlier migration replayed on a new '
                    || 'database: its call moves to the migration that moves the columns, after the move.';
              end if;
              if not exists (select 1 from pg_catalog.pg_index i
                             where i.indrelid = v_table and i.indisunique and i.indnatts = 1 and i.indpred is null
                               and i.indkey[0] = (select a.attnum from pg_catalog.pg_attribute a where a.attrelid = v_table and a.attname = '{{partitionColumn}}')) then
                raise exception '%''s {{partitionColumn}} isn''t unique by itself, so one partition could have two parents', v_table
                  using hint = 'Fix: a primary key or a unique index on ' || v_table::text || ' ({{partitionColumn}}) alone.';
              end if;
              -- By its parent column where the schema reads one (0.18.0); an earlier schema's, as it reads it.
              if to_regprocedure('{{schema}}.levee_scope_parents_unheld(regclass, name)') is not null then
                select string_agg(u, '; ') into v_problems from {{schema}}.levee_scope_parents_unheld(v_table, '{{parentColumn}}') u;
              else
                select string_agg(u, '; ') into v_problems from {{schema}}.levee_scope_parents_unheld(v_table) u;
              end if;
              if v_problems is not null then
                raise exception '%', v_problems
                  using hint = 'Fix: EnableScopeParentIsolation (or ShareAcrossScopes, or EnableScopePartitionReadOnly) on ' || v_table::text || ' first, in the same migration, and no policy of its own that lets a partition write.';
              end if;
              select string_agg(m, '; ') into v_problems from {{schema}}.levee_scope_parents_mistyped(v_table, '{{parentColumn}}') m;
              if v_problems is not null then
                raise exception '%', v_problems using hint = 'Fix: give each parent''s table''s column the parent column''s type.';
              end if;
              insert into {{schema}}.{{ScopeParentsSourceTable}} (relation, partition_column, parent_column) values (v_table, '{{partitionColumn}}', '{{parentColumn}}')
                on conflict (only_one) do update set relation = excluded.relation, partition_column = excluded.partition_column, parent_column = excluded.parent_column;
              execute format('drop trigger if exists levee_scope_parent_insert on %s', v_table);
              execute format('drop trigger if exists levee_scope_parent_update on %s', v_table);
              execute format('drop trigger if exists levee_scope_parent_delete on %s', v_table);
              execute format('drop trigger if exists levee_scope_parent_truncate on %s', v_table);
              execute format('create trigger levee_scope_parent_insert after insert on %s referencing new table as new_rows '
                || 'for each statement execute function {{schema}}.levee_scope_parent_sync()', v_table);
              execute format('create trigger levee_scope_parent_update after update on %s referencing old table as old_rows new table as new_rows '
                || 'for each statement execute function {{schema}}.levee_scope_parent_sync()', v_table);
              execute format('create trigger levee_scope_parent_delete after delete on %s referencing old table as old_rows '
                || 'for each statement execute function {{schema}}.levee_scope_parent_sync()', v_table);
              execute format('create trigger levee_scope_parent_truncate after truncate on %s '
                || 'for each statement execute function {{schema}}.levee_scope_parent_sync()', v_table);
              -- The rows already there, read past the table's own policy as the platform, for this statement alone.
              perform set_config('levee.platform', 'on', true);
              -- Each key's mapping lock, tried: an ending holds it from its write's open and may go on to remove the partition's row
              -- here, which this statement's own lock on the table would hold up. An ended partition is never mapped.
              execute format('select coalesce(array_agg(p order by p), ''{}'') from (select distinct %1$I::text collate "C" p from %2$s) t', '{{partitionColumn}}', v_table)
                into v_keys;
              if exists (select 1 from unnest(v_keys) k where not pg_try_advisory_xact_lock(hashtextextended('{{ScopeParentTable}}:' || k, 0))) then
                raise exception 'A partition in % is being ended as its parents are mapped', v_table using errcode = '55P03',
                  hint = 'Fix: run the migration again once that write has committed.';
              end if;
              if cardinality(v_keys) > 0 and to_regclass('{{schema}}.{{PartitionEndedTable}}') is not null then
                if current_setting('transaction_isolation') <> 'read committed' then
                  raise exception 'Partitions are mapped to their parents in a transaction at read committed' using errcode = '25001';
                end if;
                select string_agg(e.partition, ', ' order by e.partition) into v_problems from {{schema}}.{{PartitionEndedTable}} e where e.partition = any (v_keys);
                if v_problems is not null then
                  raise exception 'The partition % was ended, and % still has its row', v_problems, v_table using errcode = '{{PartitionEndedState}}',
                    hint = 'Fix: delete the ended partition''s row from ' || v_table::text || ' in the same migration, before EnableScopeParents.';
                end if;
              end if;
              delete from {{schema}}.{{ScopeParentTable}};
              execute format('insert into {{schema}}.{{ScopeParentTable}} (partition, parent) select %1$I::text, %2$I::text from %3$s',
                '{{partitionColumn}}', '{{parentColumn}}', v_table);
              delete from {{schema}}.{{PartitionClaimTable}} c where c.kind = 'route'
                and not exists (select 1 from {{schema}}.{{ScopeParentTable}} m where m.partition = c.partition and m.parent = c.parent);
              perform set_config('levee.platform', coalesce(v_was, ''), true);
              if to_regprocedure('{{schema}}.levee_read_generation_count(text)') is not null then
                perform {{schema}}.levee_read_generation_count('');
              end if;
            end $levee$;
            """;
    }

    /// <summary>
    /// Row-level security on a parent's own table (an organization's members, its vendor connections): every partition of
    /// the parent <paramref name="column"/> names reads its rows, in every subscope (a project's live and test modes alike),
    /// and no other partition does; only a platform operation writes them, as a <see cref="Shared"/> table is written. Run on
    /// a table that was <see cref="Shared"/> it takes that policy's place in the same statement; any policy that isn't
    /// Levee's is refused, since Postgres admits a row any one policy admits. Where a parent is declared
    /// (<see cref="ScopeParents"/>), <paramref name="column"/> is the type of its parent column. Forced, and checked as the
    /// app starts as any policy is.
    /// </summary>
    public static string ParentIsolation(string table, string column, string schema = "public") => ParentHeld(table, column, schema, members: false);

    /// <summary>
    /// <see cref="ParentIsolation"/>'s reads, and a parent's own table its members write (0.18.0): a member's write at the
    /// parent's level (<c>Level = ScopeLevel.Parent</c>, its input naming the parent) inserts, changes and deletes the rows of
    /// the parent their membership there pins, and of no other, as the platform does every parent's. No partition's write and
    /// no caller held to the parent by its credentials writes them. On the table naming each partition's parent
    /// (<see cref="ScopeParents"/>), <paramref name="column"/> is its parent column, and a member changes a partition's other
    /// columns alone: making, moving or removing a partition stays the platform's. Takes the place of Levee's own policies on
    /// the table; any other is refused. Every Host, worker and image the app could roll back to runs 0.18.0 or later before a
    /// table is moved to it.
    /// </summary>
    public static string ParentWrites(string table, string column, string schema = "public") => ParentHeld(table, column, schema, members: true);

    private static string ParentHeld(string table, string column, string schema, bool members)
    {
        Identifier(schema, nameof(schema));
        var relation = Relation(table, nameof(table));
        var quoted = Quoted(column, nameof(column));
        var literal = relation.Replace("'", "''", StringComparison.Ordinal);
        var write = members
            ? $$"""
                create policy levee_parent_member_write on {{relation}} for all
                  using ({{Platform(schema)}} or {{Keyed(quoted, $"{schema}.levee_parent_writer()")}})
                  with check ({{Platform(schema)}} or {{Keyed(quoted, $"{schema}.levee_parent_writer()")}});
                """
            : $$"""
                create policy levee_parent_write on {{relation}} for all
                  using ({{Platform(schema)}}) with check ({{Platform(schema)}});
                """;
        // On the table naming each partition's parent, the policy's column is that one, or a member of the parent a row's other
        // column spells would write it.
        var bySource = members
            ? $$"""
                  if v_source.relation = v_table and v_source.parent_column <> '{{column}}' then
                    raise exception '% names each partition''s parent in %, not {{column}}', v_table, v_source.parent_column
                      using hint = 'Fix: EnableScopeParentWrites("' || v_table::text || '", "' || v_source.parent_column || '"): a member writes the rows of the parent it pins, as that column names it.';
                  end if;
                  if v_source.relation = v_table and exists (select 1 from pg_catalog.pg_class c where c.oid = v_table
                       and (c.relkind = 'p' or exists (select 1 from pg_catalog.pg_inherits i where i.inhparent = v_table or i.inhrelid = v_table))) then
                    raise exception '% is partitioned or inherits, and a write through another of its tables fires none of its triggers, so a member could move a partition through one', v_table
                      using hint = 'Fix: keep ' || v_table::text || ' a plain table under EnableScopeParentIsolation, and its partitions'' changes the platform''s.';
                  end if;
                """
            : "";
        return $$"""
            {{KeyColumnHeld(relation, column)}}
            do $levee$
            declare v_table regclass := '{{literal}}'::regclass;
            declare v_other text;
            declare v_source record;
            begin
              if to_regprocedure('{{schema}}.{{(members ? "levee_parent_writer" : "levee_parent")}}()') is null then
                raise exception 'Levee''s schema has no {{(members ? "parent''s own writes" : "parents")}} yet' using hint = 'Fix: run LeveeSchema.Upgrade (UpgradeLeveeSchema in a migration) as the owner first.';
              end if;
              select s.relation, s.parent_column into v_source from {{schema}}.{{ScopeParentsSourceTable}} s;
              if v_source.relation is not null and (select pg_catalog.format_type(a.atttypid, a.atttypmod) from pg_catalog.pg_attribute a
                    where a.attrelid = v_table and a.attname = '{{column}}')
                  is distinct from (select pg_catalog.format_type(a.atttypid, a.atttypmod) from pg_catalog.pg_attribute a
                    where a.attrelid = v_source.relation and a.attname = v_source.parent_column) then
                raise exception '%.{{column}} isn''t the type of %.%, so the two could name one parent differently', v_table, v_source.relation, v_source.parent_column
                  using hint = 'Fix: give ' || v_table::text || '.{{column}} the parent column''s type.';
              end if;
            {{bySource}}
              select string_agg(p.polname, ', ') into v_other from pg_catalog.pg_policy p where p.polrelid = v_table;
              if v_other is not null then
                raise exception '% has policies of its own (%), and Postgres admits a row any one of them admits', v_table, v_other
                  using hint = 'Fix: drop them, or keep the table''s policies by hand: a parent''s rows are only as held as its loosest policy.';
              end if;
            end $levee$;
            alter table {{relation}} enable row level security;
            alter table {{relation}} force row level security;
            create policy levee_parent_read on {{relation}} for select
              using ({{Platform(schema)}} or {{Keyed(quoted, $"{schema}.levee_parent()")}});
            {{write}}
            {{Admit(relation, schema, "select, insert, update, delete")}}
            {{ReadsMoveOn(schema)}}
            """;
    }
}
