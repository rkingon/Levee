namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>Each partition ended, when and by whom: its key never comes back.</summary>
    internal const string PartitionEndedTable = "levee_partition_ended";

    /// <summary>What each app table's rows of an ended partition become, as the owner's migrations declare it: kept, or removed.</summary>
    internal const string PartitionDispositionTable = "levee_partition_disposition";

    /// <summary>What raises work in an ended partition refused, classified as <see cref="LeveeErrors.PartitionEnded"/>.</summary>
    internal const string PartitionEndedState = "LVP03";

    /// <summary>
    /// What raises a partition's ending refused while something Levee can't end holds it, classified as
    /// <see cref="LeveeErrors.PartitionHeld"/>: raised by a module's part of the ending and caught inside <c>levee_partition_end</c>,
    /// which answers it, its message what holds the partition and its hint the fix.
    /// </summary>
    internal const string PartitionHeldState = "LVP04";

    /// <summary>
    /// What refuses the COMMIT of a write that ended a partition and left rows of it undeclared, or never finished: unclassified,
    /// so the caller is answered <c>internal</c> and the log says what was left.
    /// </summary>
    internal const string PartitionUnfinishedState = "LVP05";

    /// <summary>How long an ending polls for its partition's fence before it's answered as contention, in seconds.</summary>
    internal const int EndingFenceWait = 10;

    /// <summary>
    /// The modules of Levee's own keeping rows of a partition, each with the tables that say it's installed (its registry row, or
    /// a table an earlier core made for it): each ends its rows through <c>levee_partition_end_&lt;module&gt;(text)</c>, and one
    /// installed without it refuses every ending. Identity and Events keep no partition's rows, and take no part.
    /// </summary>
    internal static (string Module, string[] Tables)[] EndingModules =>
    [
        ("api_access", ["levee_api_key", "levee_registered_client", "levee_credential_receipt"]),
        ("inbound", ["levee_inbound"]),
        ("invitations", ["levee_invitation"]),
        ("plans", ["levee_tenant_plan", "levee_tenant_flag", "levee_tenant_settings"]),
        ("webhooks", ["levee_webhook_endpoint"]),
    ];

    /// <summary>The function a module keeping rows of a partition ends them through (called by core as the owner's, granted to no one).</summary>
    internal static string ModuleEndFunction(string schema, string module) => $"{schema}.levee_partition_end_{module}(text)";

    /// <summary>The functions the runtime role holds and ends a partition through.</summary>
    internal static string[] EndingFunctions(string schema) =>
    [
        $"{schema}.levee_partition_fence(text, text)", $"{schema}.levee_partition_end()", $"{schema}.levee_partition_end_finish()",
        $"{schema}.levee_partition_fenced(text, text)",
    ];

    /// <summary>
    /// A partition ended (0.37.0). The tombstone; the fence every scoped unit of work takes as it opens (a write shared, the write
    /// that ends it exclusively, polled and never queued, so a shared request beside a holder is never held up by an ending
    /// waiting; a read the tombstone alone, in its own snapshot); the ending of Levee's own rows, each module's through its
    /// function; the discovery of every table held to a scope, founding's too; and the registry of what the owner declares each
    /// table's rows of an ended partition become, with the finish that removes what's declared removed and refuses to commit
    /// what's left undeclared.
    /// </summary>
    private static string Ending(string schema) => $$"""
            create table if not exists {{schema}}.{{PartitionEndedTable}} (
              partition text primary key check (partition <> ''),
              ended_at timestamptz not null default now(),
              ended_by text not null,
              finished boolean not null default false
            );
            revoke all on table {{schema}}.{{PartitionEndedTable}} from public;
            create table if not exists {{schema}}.{{PartitionDispositionTable}} (
              relation regclass primary key,
              name text not null,
              disposition text not null check (disposition in ('kept', 'removed')),
              reason text check (btrim(reason) <> ''),
              kept_for interval check (kept_for > interval '0'),
              declared_at timestamptz not null default now(),
              constraint {{PartitionDispositionTable}}_kept check ((disposition = 'kept') = (reason is not null) and (disposition = 'kept' or kept_for is null))
            );
            revoke all on table {{schema}}.{{PartitionDispositionTable}} from public;
            -- Whether p_pid holds the advisory lock named p_name in p_mode, in this database.
            create or replace function {{schema}}.levee_lock_held(p_name text, p_mode text, p_pid integer) returns boolean language plpgsql stable
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_key bigint := hashtextextended(p_name, 0);
              begin
                return exists (select 1 from pg_catalog.pg_locks l
                  where l.locktype = 'advisory' and l.granted and l.pid = p_pid and l.mode = p_mode and l.objsubid = 1
                    and l.database = (select d.oid from pg_catalog.pg_database d where d.datname = current_database())
                    and l.classid = ((v_key >> 32) & 4294967295)::oid and l.objid = (v_key & 4294967295)::oid);
              end $$;
            {{Fence(schema, answering: false)}}
            {{Fence(schema, answering: true)}}
            -- What a writer of the partition p_key is in takes, beside its caller's transaction (levee.beside_of, the caller's
            -- backend): where that caller holds the partition exclusively, it's the ending, whose own work goes on until its
            -- EndAsync (a token to disconnect a connection at its vendor) and none after; otherwise the fence shared, then the
            -- tombstone, as any writer.
            create or replace function {{schema}}.levee_partition_unended(p_key text) returns void language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text := split_part(coalesce(p_key, ''), '{{WorkScope.PartitionSeparator}}', 1);
              declare v_of integer := nullif(coalesce(current_setting('levee.beside_of', true), ''), '')::integer;
              begin
                if v_partition = '' then
                  return;
                end if;
                -- The ending's own: the ending marker held shared until this commits, so its EndAsync waits for what's written
                -- here and ends it; once the ending holds the marker, nothing more is.
                if v_of is not null and v_of <> pg_backend_pid()
                  and {{schema}}.levee_lock_held('{{PartitionEndedTable}}:' || v_partition, 'ExclusiveLock', v_of) then
                  if not pg_try_advisory_xact_lock_shared(hashtextextended('levee_partition_ending:' || v_partition, 0)) then
                    raise exception 'The partition % was ended', v_partition using errcode = '{{PartitionEndedState}}';
                  end if;
                  return;
                end if;
                perform {{schema}}.levee_partition_fence(p_key, 'shared');
              end $$;
            -- Every table this installation's levee_scope() holds a row of to a partition (its policy levee_scope, or levee_partition_read),
            -- by its column: whether that column is the partition alone, and whether its type spells its keys as text. The audit's
            -- are left out, read by their own scope. What a founding looks in for anything written, and what an ending looks in
            -- for anything left. The catalog's alone, which every role reads, so it runs as its caller, as the predicate below does.
            create or replace function {{schema}}.levee_partition_tables()
              returns table (relation regclass, name name, type regtype, partition_level boolean, spelled boolean)
              language plpgsql stable
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                return query select distinct p.polrelid::regclass, a.attname, a.atttypid::regtype,
                    pg_catalog.pg_get_expr(p.polqual, p.polrelid) like '%split_part(%', t.typcategory = 'S'
                  from pg_catalog.pg_policy p
                  join pg_catalog.pg_depend f on f.classid = 'pg_catalog.pg_policy'::regclass and f.objid = p.oid
                    and f.refclassid = 'pg_catalog.pg_proc'::regclass and f.refobjid = '{{schema}}.levee_scope()'::regprocedure
                  join pg_catalog.pg_depend c on c.classid = 'pg_catalog.pg_policy'::regclass and c.objid = p.oid
                    and c.refclassid = 'pg_catalog.pg_class'::regclass and c.refobjid = p.polrelid and c.refobjsubid > 0
                  join pg_catalog.pg_attribute a on a.attrelid = p.polrelid and a.attnum = c.refobjsubid
                  join pg_catalog.pg_type t on t.oid = a.atttypid
                  where p.polname in ('levee_scope', 'levee_partition_read')
                    and p.polrelid not in ('{{schema}}.{{AuditTable}}'::regclass, '{{schema}}.{{AuditAggregateTable}}'::regclass, '{{schema}}.{{AuditPartTable}}'::regclass);
              end $$;
            -- The rows of partition p_partition, every subscope's, in a table levee_partition_tables() names, as a predicate over its
            -- own columns; null where the partition can't be a value of its column. Judged by the column's own text, byte for byte,
            -- as its policy reads it (LeveeSchema.Keyed): a row of '1' is no row of '01'. A column of the whole scope that spells its
            -- keys holds the partition's modes too (acme:live).
            create or replace function {{schema}}.levee_partition_rows(p_name name, p_type regtype, p_partition_level boolean, p_spelled boolean, p_partition text)
              returns text language plpgsql stable
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if not p_partition_level and p_spelled then
                  return format('((%1$I = %2$L and %1$I::text = %2$L collate "C") or %1$I::text collate "C" like %3$L)', p_name, p_partition,
                    replace(replace(replace(p_partition, E'\\', E'\\\\'), '%', E'\\%'), '_', E'\\_') || '{{WorkScope.PartitionSeparator}}%');
                end if;
                -- Its type's own equality first, which its index answers; a key that isn't a value of the type names none of its rows.
                if not pg_catalog.pg_input_is_valid(p_partition, p_type::text) then
                  return null;
                end if;
                return format('(%1$I = %2$L::%3$s and %1$I::text = %2$L collate "C")', p_name, p_partition, p_type);
              end $$;
            -- Each table the discovery names, not declared kept, holding a row of p_partition, any holder's, by its own column (an
            -- ordinary table's own rows alone); and each inheriting from one it names that it doesn't, holding one by that one's,
            -- whose rows no declaration decides. Read as the platform, by the caller, who sets it.
            create or replace function {{schema}}.levee_partition_left(p_partition text) returns table (relation regclass)
              language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_table record;
              declare v_rows text;
              declare v_left regclass[] := '{}';
              declare v_found regclass[];
              begin
                for v_table in
                  select t.*, c.relkind = 'r' as ordinary,
                    not exists (select 1 from {{schema}}.{{PartitionDispositionTable}} d
                                where d.relation = t.relation and d.disposition = 'kept' and to_regclass(d.name) = d.relation) as unkept
                  from {{schema}}.levee_partition_tables() t join pg_catalog.pg_class c on c.oid = t.relation
                loop
                  v_rows := {{schema}}.levee_partition_rows(v_table.name, v_table.type, v_table.partition_level, v_table.spelled, p_partition);
                  continue when v_rows is null;
                  if v_table.unkept then
                    execute format('select array[%L::regclass] from %s %s where %s limit 1', v_table.relation,
                      case when v_table.ordinary then 'only' else '' end, v_table.relation, v_rows) into v_found;
                    v_left := v_left || v_found;
                  end if;
                  if v_table.ordinary and exists (select 1 from pg_catalog.pg_inherits i where i.inhparent = v_table.relation) then
                    execute format('select array_agg(distinct tableoid::regclass) from %s where %s '
                      || 'and tableoid <> all (array(select t.relation::oid from {{schema}}.levee_partition_tables() t))', v_table.relation, v_rows) into v_found;
                    v_left := v_left || v_found;
                  end if;
                end loop;
                return query select l.relation from (select distinct unnest(v_left) as relation) l order by l.relation::text;
              end $$;
            -- Whether a row the predicate p_rows names in p_relation is referenced by a foreign key of any table, any action, into
            -- the rows a delete from it reaches: an ordinary table's own, a partitioned table's partitions'. A row that is itself
            -- among them doesn't hold them. What Levee removes goes only where this is false, so no cascade or refusal of another's
            -- fires. A key whose action reaches the referencing rows (cascade, set null, set default) goes past row-level security,
            -- and this read doesn't: its table counts as referencing unless the caller is shown all of it, row security not active,
            -- or a permissive policy of Levee's that calls levee_platform() and none but Levee's. So does a deferrable one, whose
            -- refusal would come at COMMIT; any other that only refuses fails the delete instead.
            create or replace function {{schema}}.levee_partition_referenced(p_relation regclass, p_rows text) returns boolean
              language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_fk record;
              declare v_referenced boolean;
              begin
                for v_fk in
                  with recursive tree(relation) as (
                    select p_relation::oid
                    union select i.inhrelid from pg_catalog.pg_inherits i join tree t on i.inhparent = t.relation
                      join pg_catalog.pg_class c on c.oid = t.relation and c.relkind = 'p')
                  select k.conrelid::regclass as child, k.confrelid::regclass as parent, k.conrelid in (select t.relation from tree t) as inside,
                    -- An ordinary table's key holds its own rows alone, on either side; a partitioned table's, its partitions'.
                    (select case when c.relkind = 'r' then 'only' else '' end from pg_catalog.pg_class c where c.oid = k.conrelid) as child_only,
                    (select case when c.relkind = 'r' then 'only' else '' end from pg_catalog.pg_class c where c.oid = k.confrelid) as parent_only,
                    k.confdeltype in ('c', 'n', 'd') or k.condeferrable as reaching,
                    (select string_agg(format('%I', a.attname), ', ' order by u.n) from unnest(k.conkey) with ordinality u(attnum, n)
                      join pg_catalog.pg_attribute a on a.attrelid = k.conrelid and a.attnum = u.attnum) as child_columns,
                    (select string_agg(format('%I', a.attname), ', ' order by u.n) from unnest(k.confkey) with ordinality u(attnum, n)
                      join pg_catalog.pg_attribute a on a.attrelid = k.confrelid and a.attnum = u.attnum) as parent_columns
                  from pg_catalog.pg_constraint k where k.contype = 'f' and k.confrelid in (select t.relation from tree t)
                loop
                  -- Held first, so no policy changes between the look at it and the read.
                  execute format('lock table %s in access share mode', v_fk.child);
                  if v_fk.reaching and pg_catalog.row_security_active(v_fk.child) and (
                      exists (select 1 from pg_catalog.pg_policy p
                        where p.polrelid = v_fk.child and p.polname not in ({{LeveePolicyList}}, '{{HolderPolicy}}', '{{HolderReadsPolicy}}'))
                      or not exists (select 1 from pg_catalog.pg_policy p
                        join pg_catalog.pg_depend d on d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid
                          and d.refclassid = 'pg_catalog.pg_proc'::regclass and d.refobjid = '{{schema}}.levee_platform()'::regprocedure
                        where p.polrelid = v_fk.child and p.polpermissive and p.polcmd in ('*', 'r')
                          and (0 = any (p.polroles) or exists (select 1 from unnest(p.polroles) r(oid) where pg_catalog.pg_has_role(current_user, r.oid, 'USAGE'))))) then
                    return true;
                  end if;
                  execute format('select exists (select 1 from %s %s where (%s) in (select %s from %s %s where %s)%s)',
                    v_fk.child_only, v_fk.child, v_fk.child_columns, v_fk.parent_columns, v_fk.parent_only, v_fk.parent, p_rows,
                    case when v_fk.inside then format(' and (%s) is not true', p_rows) else '' end) into v_referenced;
                  if v_referenced then
                    return true;
                  end if;
                end loop;
                return false;
              end $$;
            -- Levee's ledger of a partition's OAuth grants retired, every subscope's: each grant's tokens and what's staged cleared
            -- and its consent moved on, as a row's removal retires it, and each attempt begun there, a grant made or not, gone.
            create or replace function {{schema}}.levee_oauth_grants_end(p_partition text) returns void language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_after text := replace(replace(replace(p_partition, E'\\', E'\\\\'), '%', E'\\%'), '_', E'\\_') || '{{WorkScope.PartitionSeparator}}%';
              declare v_connection text;
              begin
                for v_connection in select g.connection from {{schema}}.{{OAuthGrantTable}} g
                    where g.scope = p_partition or g.scope like v_after order by g.provider, g.connection
                loop
                  perform {{schema}}.levee_oauth_grant_retire_connection(v_connection);
                end loop;
                delete from {{schema}}.{{OAuthAttemptTable}} a where a.scope = p_partition or a.scope like v_after;
              end $$;
            -- The transaction's partition ended, as its own write declaring it (levee.ends), holding it exclusively since it opened,
            -- at its key alone, by a caller bound to all of it: its members, the top role's last holder included, its tenant roles,
            -- its route claims, its OAuth grants, and each installed module's rows, then its tombstone. Refused, changing nothing,
            -- with what holds it and the fix: under a parent (the mapping's lock held since the write opened, so no move lands
            -- between), or a module's refusal. What the app keeps of it is the write's own, finished by levee_partition_end_finish.
            create or replace function {{schema}}.levee_partition_end() returns table (o_refused text, o_detail text)
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text := {{schema}}.levee_membership_partition();
              declare v_until timestamptz;
              declare v_wait double precision := 0.005;
              declare v_stale text;
              declare v_parent text;
              declare v_module text;
              declare v_refused text;
              declare v_detail text;
              begin
                if {{schema}}.levee_scope() <> v_partition then
                  raise exception 'A partition is ended from a write at its own key, never a subscope''s' using errcode = '42501';
                end if;
                if position('{{WorkScope.PartitionSeparator}}' in coalesce(current_setting('levee.caller_scope', true), '')) > 0
                  or coalesce(current_setting('levee.holder', true), '') <> '' or coalesce(current_setting('levee.caller_holder', true), '') <> '' then
                  raise exception 'A partition is ended by a caller bound to all of it' using errcode = '42501';
                end if;
                if coalesce(current_setting('levee.ends', true), '') <> 'on'
                  or not {{schema}}.levee_lock_held('{{PartitionEndedTable}}:' || v_partition, 'ExclusiveLock', pg_backend_pid()) then
                  raise exception 'A partition is ended by the write that declares it, holding it from its open' using errcode = '42501';
                end if;
                -- Each look after a lock reads what committed while it waited, which a transaction's one snapshot wouldn't.
                if current_setting('transaction_isolation') <> 'read committed' then
                  raise exception 'A partition is ended in a transaction at read committed' using errcode = '25001';
                end if;
                -- By what's installed, never by what a Host composes: a module's rows of the partition outlive it where its part isn't.
                select string_agg(m.module, ' and ' order by m.module) into v_stale
                  from ({{EndingModulesInstalled(schema)}}) m(module, installed)
                  where m.installed and to_regprocedure(format('{{schema}}.levee_partition_end_%s(text)', m.module)) is null;
                if v_stale is not null then
                  raise exception 'Levee''s module % keeps rows of the partition % and is installed from before it ends them, so they would outlive it', v_stale, v_partition
                    using errcode = '0A000', hint = 'Fix: as the schema''s owner, run this release''s LeveeSchema.Modules with ' || v_stale
                      || ' among the modules (the Tool of a Host that composes it), then the runtime role''s grants (LeveeSchema.Grants).';
                end if;
                select p.parent into v_parent from {{schema}}.{{ScopeParentTable}} p where p.partition = v_partition;
                if v_parent is not null then
                  return query select format('is under the parent %s, whose partition it is', v_parent),
                    'Fix: end it once it''s under no parent: the platform''s write removes or moves its row (the table its declared parent column is in) first, and commits.';
                  return;
                end if;
                -- A block of its own, so a module's refusal takes back everything it changed and leaves the write's transaction usable.
                begin
                  -- What a transaction beside this one reads as the ending done (levee_partition_unended), released with the block:
                  -- polled, since one still writing may be its own handler's, which Postgres sees no cycle with, and then it's contention.
                  v_until := clock_timestamp() + interval '{{EndingFenceWait}} seconds';
                  while not pg_try_advisory_xact_lock(hashtextextended('levee_partition_ending:' || v_partition, 0)) loop
                    if clock_timestamp() >= v_until then
                      raise exception 'A transaction beside the partition %''s ending kept it waiting', v_partition using errcode = '55P03';
                    end if;
                    perform pg_sleep(v_wait);
                    v_wait := least(v_wait * 2, 0.1);
                  end loop;
                  perform {{schema}}.levee_membership_turn(v_partition);
                  delete from {{schema}}.{{MembershipTable}} m where m.partition = v_partition;
                  delete from {{schema}}.{{TenantRoleTable}} r where r.partition = v_partition;
                  delete from {{schema}}.{{PartitionClaimTable}} c where c.partition = v_partition and c.kind = 'route';
                  perform {{schema}}.levee_oauth_grants_end(v_partition);
                  for v_module in select m.module from ({{EndingModulesInstalled(schema)}}) m(module, installed) where m.installed order by m.module loop
                    execute format('select {{schema}}.levee_partition_end_%s($1)', v_module) using v_partition;
                  end loop;
                  insert into {{schema}}.{{PartitionEndedTable}} (partition, ended_by) values (v_partition, coalesce(current_setting('levee.subject', true), ''));
                exception when sqlstate '{{PartitionHeldState}}' then
                  get stacked diagnostics v_refused = message_text, v_detail = pg_exception_hint;
                  return query select v_refused, v_detail;
                  return;
                end;
                return query select null::text, null::text;
              end $$;
            -- The ending's finish, last before its write commits: as the platform, every holder's rows, each table declared removed
            -- emptied of the partition's rows, once nothing references them (a foreign key of any table, any action: so no cascade or
            -- refusal of another's fires), the table held first so a key added after waits, and the rows so a reference made after
            -- waits and fails; passing over them until none moves, so a child goes before its parent whatever was declared first.
            -- Then each table the discovery names, not declared kept, that still holds a row of the partition, answered with what
            -- holds it; where none, the ending's finished.
            create or replace function {{schema}}.levee_partition_end_finish() returns table (o_table text, o_problem text)
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text := split_part({{schema}}.levee_scope(), '{{WorkScope.PartitionSeparator}}', 1);
              declare v_membered text := coalesce(current_setting('levee.membered', true), '');
              declare v_platform text := coalesce(current_setting('levee.platform', true), '');
              declare v_holders text := coalesce(current_setting('levee.holders', true), '');
              declare v_aggregate text := coalesce(current_setting('levee.aggregate', true), '');
              declare v_table record;
              declare v_rows text;
              declare v_done regclass[] := '{}';
              declare v_moved boolean;
              declare v_partitions bigint;
              declare v_held boolean;
              declare v_problems text[] := '{}';
              declare v_tables text[] := '{}';
              begin
                if v_partition = '' or not exists (select 1 from {{schema}}.{{PartitionEndedTable}} e where e.partition = v_partition and not e.finished) then
                  raise exception 'A partition''s ending is finished in the write that ended it' using errcode = '42501';
                end if;
                perform set_config('levee.membered', 'off', true);
                perform set_config('levee.platform', 'on', true);
                perform set_config('levee.holders', 'any', true);
                perform set_config('levee.aggregate', '', true);
                loop
                  v_moved := false;
                  for v_table in
                    select t.*, c.relkind = 'r' as ordinary from {{schema}}.levee_partition_tables() t
                    join {{schema}}.{{PartitionDispositionTable}} d on d.relation = t.relation and d.disposition = 'removed' and to_regclass(d.name) = d.relation
                    join pg_catalog.pg_class c on c.oid = t.relation
                    where not (t.relation = any (v_done))
                    order by t.relation::text
                  loop
                    v_rows := {{schema}}.levee_partition_rows(v_table.name, v_table.type, v_table.partition_level, v_table.spelled, v_partition);
                    if v_rows is null then
                      v_done := v_done || v_table.relation;
                      v_moved := true;
                      continue;
                    end if;
                    if not v_table.ordinary then
                      -- What conflicts with a partition attached below it, so the look at its partitions holds through its delete; again
                      -- until no partition was attached below one while it waited, whose own partitions that lock didn't reach.
                      loop
                        v_partitions := (select count(*) from pg_catalog.pg_partition_tree(v_table.relation));
                        execute format('lock table %s in share update exclusive mode', v_table.relation);
                        exit when v_partitions = (select count(*) from pg_catalog.pg_partition_tree(v_table.relation));
                      end loop;
                      if {{PartitionOfItsOwn(schema, "v_table.relation")}} then
                        execute format('select exists (select 1 from %s where %s)', v_table.relation, v_rows) into v_held;
                        continue when v_held;
                        v_done := v_done || v_table.relation;
                        v_moved := true;
                        continue;
                      end if;
                    end if;
                    if v_table.ordinary then
                      -- Not share update exclusive, which would queue another partition's ending behind this one.
                      execute format('lock table only %s in row exclusive mode', v_table.relation);
                    end if;
                    execute format('select 1 from %s %s where %s for update', case when v_table.ordinary then 'only' else '' end, v_table.relation, v_rows);
                    continue when {{schema}}.levee_partition_referenced(v_table.relation, v_rows);
                    execute format('delete from %s %s where %s', case when v_table.ordinary then 'only' else '' end, v_table.relation, v_rows);
                    v_done := v_done || v_table.relation;
                    v_moved := true;
                  end loop;
                  exit when not v_moved;
                end loop;
                for v_table in
                  select t.relation, {{PartitionOfItsOwn(schema, "t.relation")}} as split from {{schema}}.levee_partition_tables() t
                  join {{schema}}.{{PartitionDispositionTable}} d on d.relation = t.relation and d.disposition = 'removed' and to_regclass(d.name) = d.relation
                  where not (t.relation = any (v_done))
                loop
                  v_tables := v_tables || v_table.relation::text;
                  v_problems := v_problems || case when v_table.split then 'declared removed, and a partition of it is held to a scope of its own'
                    else 'declared removed, and rows of another table, or of another partition, still reference its rows' end;
                end loop;
                for v_table in select l.relation from {{schema}}.levee_partition_left(v_partition) l loop
                  if not (v_table.relation::text = any (v_tables)) then
                    v_tables := v_tables || v_table.relation::text;
                    v_problems := v_problems || 'undeclared, and it still holds rows of the partition'::text;
                  end if;
                end loop;
                perform set_config('levee.aggregate', v_aggregate, true);
                perform set_config('levee.holders', v_holders, true);
                perform set_config('levee.platform', v_platform, true);
                perform set_config('levee.membered', v_membered, true);
                if cardinality(v_tables) = 0 then
                  update {{schema}}.{{PartitionEndedTable}} e set finished = true where e.partition = v_partition;
                end if;
                return query select * from unnest(v_tables, v_problems);
              end $$;
            -- At COMMIT, the write that ended a partition: refused where its ending wasn't finished, or a row of it is left in a table
            -- not declared kept since (the finish ran early, and something wrote after).
            create or replace function {{schema}}.levee_partition_ended_held() returns trigger language plpgsql security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_membered text := coalesce(current_setting('levee.membered', true), '');
              declare v_platform text := coalesce(current_setting('levee.platform', true), '');
              declare v_holders text := coalesce(current_setting('levee.holders', true), '');
              declare v_left text;
              begin
                if not exists (select 1 from {{schema}}.{{PartitionEndedTable}} e where e.partition = new.partition and e.finished) then
                  raise exception 'The partition %''s ending wasn''t finished before its write committed', new.partition using errcode = '{{PartitionUnfinishedState}}';
                end if;
                perform set_config('levee.membered', 'off', true);
                perform set_config('levee.platform', 'on', true);
                perform set_config('levee.holders', 'any', true);
                select string_agg(l.relation::text, ', ') into v_left from {{schema}}.levee_partition_left(new.partition) l;
                perform set_config('levee.holders', v_holders, true);
                perform set_config('levee.platform', v_platform, true);
                perform set_config('levee.membered', v_membered, true);
                if v_left is not null then
                  raise exception 'The partition % ended with rows left in %', new.partition, v_left using errcode = '{{PartitionUnfinishedState}}';
                end if;
                return null;
              end $$;
            drop trigger if exists {{PartitionEndedTable}}_held on {{schema}}.{{PartitionEndedTable}};
            create constraint trigger {{PartitionEndedTable}}_held after insert on {{schema}}.{{PartitionEndedTable}}
              deferrable initially deferred for each row execute function {{schema}}.levee_partition_ended_held();
            -- What the owner's migration declares a table's rows of an ended partition become: one the discovery finds, never one of
            -- Levee's own, declared again in place of what it was.
            create or replace function {{schema}}.levee_partition_disposition_declare(p_table text, p_disposition text, p_reason text, p_kept_for interval)
              returns void language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_relation regclass := to_regclass(p_table);
              declare v_unsweepable text;
              begin
                if v_relation is null then
                  raise exception 'There''s no table %', p_table using errcode = '42P01',
                    hint = 'Fix: declare what an ended partition''s rows become in the migration that makes the table, after its isolation.';
                end if;
                if (select c.relname from pg_catalog.pg_class c where c.oid = v_relation) like 'levee\_%' then
                  raise exception '% is Levee''s own, whose rows of an ended partition Levee ends itself', v_relation using errcode = '22023';
                end if;
                if not exists (select 1 from {{schema}}.levee_partition_tables() t where t.relation = v_relation) then
                  raise exception '% isn''t held to a scope by levee_scope(), so no partition has rows in it to keep or remove', v_relation using errcode = '22023',
                    hint = 'Fix: EnableScopeIsolation (or EnableScopePartitionIsolation, EnableScopePartitionReadOnly) on it first, in the same migration.';
                end if;
                if p_disposition = 'kept' and coalesce(btrim(p_reason), '') = '' then
                  raise exception '% is kept after a partition ends, and says no reason why', v_relation using errcode = '22023',
                    hint = 'Fix: KeepAfterEnding("<your_table>", "<why it''s kept, as a person would read it>", KeptFor.Days(<days>)).';
                end if;
                v_unsweepable := case when p_disposition = 'kept' and p_kept_for is not null then {{schema}}.levee_partition_kept_unsweepable(v_relation) end;
                if v_unsweepable is not null then
                  raise exception '% is kept for a period after a partition ends, and %', v_relation, v_unsweepable using errcode = '22023',
                    hint = 'Fix: KeepAfterEnding("<your_table>", "<why it''s kept>", KeptFor.Ever), and remove its rows yourself once they''re past their period.';
                end if;
                insert into {{schema}}.{{PartitionDispositionTable}} (relation, name, disposition, reason, kept_for)
                  values (v_relation, (select format('%I.%I', n.nspname, c.relname) from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace where c.oid = v_relation),
                    p_disposition, case when p_disposition = 'kept' then p_reason end, case when p_disposition = 'kept' then p_kept_for end)
                  on conflict (relation) do update set name = excluded.name, disposition = excluded.disposition, reason = excluded.reason,
                    kept_for = excluded.kept_for, declared_at = now();
                perform {{schema}}.levee_partition_kept_hold(v_relation);
              end $$;
            revoke all on function {{schema}}.levee_lock_held(text, text, integer) from public;
            revoke all on function {{schema}}.levee_partition_unended(text) from public;
            revoke all on function {{schema}}.levee_partition_left(text) from public;
            revoke all on function {{schema}}.levee_partition_referenced(regclass, text) from public;
            revoke all on function {{schema}}.levee_oauth_grants_end(text) from public;
            revoke all on function {{schema}}.levee_partition_ended_held() from public;
            revoke all on function {{schema}}.levee_partition_disposition_declare(text, text, text, interval) from public;
            {{string.Join("\n", EndingFunctions(schema).Select(f => $"revoke all on function {f} from public;"))}}
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", EndingFunctions(schema))}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>
    /// The partition p_key is in, held as p_mode says, then looked up in the tombstone in a statement of its own: at read
    /// committed what committed while it waited, at repeatable read the transaction's own snapshot. 'read': no lock, a read's.
    /// 'shared': a write's. 'exclusive': the write that ends it, polled and never queued, so no shared request beside a holder
    /// ever waits behind it; then the mapping's lock, shared, before any pin holds the mapping's row. <c>levee_partition_fence</c>
    /// raises an ended one (the functions that write into a partition); <c>levee_partition_fenced</c> answers whether it was
    /// ended, for the opening batch, whose refusal is then no failed statement.
    /// </summary>
    private static string Fence(string schema, bool answering)
    {
        var ended = $"select 1 from {schema}.{PartitionEndedTable} e where e.partition = v_partition";
        var refused = answering
            ? $"return exists ({ended});"
            : $"if exists ({ended}) then raise exception 'The partition % was ended', v_partition using errcode = '{PartitionEndedState}'; end if;";
        return $$"""
        create or replace function {{schema}}.levee_partition_{{(answering ? "fenced" : "fence")}}(p_key text, p_mode text) returns {{(answering ? "boolean" : "void")}}
          language plpgsql volatile security definer
          set search_path = {{schema}}, pg_temp
          as $$
          declare v_partition text := split_part(coalesce(p_key, ''), '{{WorkScope.PartitionSeparator}}', 1);
          declare v_until timestamptz;
          declare v_wait double precision := 0.005;
          begin
            if v_partition = '' then
              return{{(answering ? " false" : "")}};
            end if;
            if p_mode = 'exclusive' then
              if current_setting('transaction_read_only') = 'on' then
                raise exception 'A partition is ended in a write' using errcode = '25006';
              end if;
              v_until := clock_timestamp() + interval '{{EndingFenceWait}} seconds';
              while not pg_try_advisory_xact_lock(hashtextextended('{{PartitionEndedTable}}:' || v_partition, 0)) loop
                if clock_timestamp() >= v_until then
                  raise exception 'The partition %''s writes kept its ending waiting', v_partition using errcode = '55P03';
                end if;
                perform pg_sleep(v_wait);
                v_wait := least(v_wait * 2, 0.1);
              end loop;
              perform pg_advisory_xact_lock_shared(hashtextextended('{{ScopeParentTable}}:' || v_partition, 0));
            elsif p_mode = 'shared' then
              perform pg_advisory_xact_lock_shared(hashtextextended('{{PartitionEndedTable}}:' || v_partition, 0));
            elsif p_mode is distinct from 'read' then
              raise exception 'A partition is fenced to read, shared or exclusive' using errcode = '22023';
            end if;
            {{refused}}
          end $$;
        """;
    }

    /// <summary>
    /// Whether a partition below <paramref name="relation"/> is one the discovery names: its own declaration, by its own column,
    /// decides its rows, so none go through its partitioned table's delete.
    /// </summary>
    private static string PartitionOfItsOwn(string schema, string relation) => $"""
        exists (with recursive tree(relation) as (
            select i.inhrelid from pg_catalog.pg_inherits i where i.inhparent = {relation}
            union select i.inhrelid from pg_catalog.pg_inherits i join tree b on i.inhparent = b.relation)
          select 1 from tree b join {schema}.levee_partition_tables() p on p.relation = b.relation
          where (select c.relkind from pg_catalog.pg_class c where c.oid = {relation}) = 'p')
        """;

    /// <summary>A ledger writer's statement that its home's partition isn't ended, nor ending beside it (<c>levee_partition_unended</c>).</summary>
    private static string Unended(string schema, string home) => $"perform {schema}.levee_partition_unended({home});";

    /// <summary>
    /// A module writer's statements, first in its PL/pgSQL body, holding the partition <paramref name="key"/> is in (an SQL
    /// expression; null or '' for none) shared until it commits, refused where it was ended. A module may be installed over a core
    /// from before 0.37.0 (<see cref="CredentialLeads(Levee.CredentialLeads, string)"/> installs API access in an older migration):
    /// there no partition was ended, and nothing is held; where the tombstone is there without the fence, it's refused.
    /// </summary>
    internal static string PartitionFenced(string schema, string key) => $$"""
        if to_regprocedure('{{schema}}.levee_partition_fence(text, text)') is not null then
          perform {{schema}}.levee_partition_fence({{key}}, 'shared');
        elsif to_regclass('{{schema}}.{{PartitionEndedTable}}') is not null then
          raise exception 'Levee''s schema in {{schema}} ends partitions without the fence that keeps a write out of an ended one' using errcode = '55000',
            hint = 'Fix: as the schema''s owner, run this release''s LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema()), then the runtime role''s grants (LeveeSchema.Grants).';
        end if;
        """;

    /// <summary>Whether <paramref name="column"/> holds a key of the partition <paramref name="partition"/> (SQL expressions), any of its scopes, as its text spells it.</summary>
    internal static string InPartition(string column, string partition) =>
        $$"""({{column}} = {{partition}} or {{column}} like replace(replace(replace({{partition}}, E'\\', E'\\\\'), '%', E'\\%'), '_', E'\\_') || '{{WorkScope.PartitionSeparator}}%')""";

    /// <summary>Each module keeping a partition's rows, and whether it's installed: its registry row, or a table of its there.</summary>
    private static string EndingModulesInstalled(string schema) => "values " + string.Join(", ", EndingModules.Select(m =>
        $"('{m.Module}', exists (select 1 from {schema}.{ModuleTable} r where r.name = '{m.Module}') or "
        + string.Join(" or ", m.Tables.Select(t => $"to_regclass('{schema}.{t}') is not null")) + ")"));

    /// <summary>
    /// <paramref name="table"/>'s rows of an ended partition kept after it ends, every scope's and holder's, for
    /// <paramref name="reason"/> (the law's, a dispute's, said as a person reads it), for <paramref name="period"/> after the
    /// ending, or for ever where it's <see cref="KeptFor.Ever"/>. Run by the owner in a migration, after the table's isolation
    /// (the table must be one <c>levee_scope()</c> holds to a partition); declared again, it replaces what was. A table renamed
    /// or made again loses its declaration, and an ending refuses its rows until it's declared again. Past the period, Levee's
    /// sweep removes them (its jobs', or <see cref="SweepExpiredKeys"/>); a period is refused for a table that's partitioned,
    /// inherits or is inherited from, is held to a scope by more than one column, or carries a policy of the app's own. A table append-only too gives its rows
    /// up only to the installation's expiry role, which the owner makes here: one that can't make roles is refused, with the fix.
    /// </summary>
    public static string KeepAfterEnding(string table, string reason, KeptFor period, string schema = "public")
    {
        Identifier(schema, nameof(schema));
        var relation = Relation(table, nameof(table));
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        ArgumentNullException.ThrowIfNull(period);
        // Free text inside the block's dollar quote and the idempotent script's own, which indents each line: neither a $ nor a
        // line break of it reaches the SQL.
        var escaped = reason.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "''", StringComparison.Ordinal)
            .Replace("$", "\\x24", StringComparison.Ordinal).Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal);
        return Declared(schema, relation, $"'kept', E'{escaped}', {(period.DaysKept is { } days ? $"interval '{days} days'" : "null")}", nameof(KeepAfterEnding), table);
    }

    /// <summary>
    /// <paramref name="table"/>'s rows of an ended partition, every scope's and holder's, removed by Levee as the write that ends it
    /// finishes, after its handler's last save: what reaches rows the handler can't (another subscope's, another holder's, a table
    /// only the platform writes). Each must then hold none of the partition's rows; a row another table still references stays,
    /// and fails the ending. Run by the owner in a migration, after the table's isolation; declared again, it replaces what was.
    /// </summary>
    public static string RemoveAtEnding(string table, string schema = "public")
    {
        Identifier(schema, nameof(schema));
        var relation = Relation(table, nameof(table));
        return Declared(schema, relation, "'removed', null, null", nameof(RemoveAtEnding), table);
    }

    // A block, not a select: an idempotent script runs each migration's statements inside PL/pgSQL of its own. The refusal's Fix
    // is in its message, not a hint: a failed migration is read by its first line.
    private static string Declared(string schema, string relation, string disposition, string call, string table)
    {
        var refusal = PostgresChecks.DispositionBeforeUpgrade.Format(call, table, schema, schema == "public" ? "" : $"\"{schema}\"");
        return $"do $levee$ begin if to_regprocedure('{schema}.levee_partition_disposition_declare(text, text, text, interval)') is null then "
            + $"raise exception using message = '{refusal.Replace("'", "''", StringComparison.Ordinal)}'; end if; "
            + $"perform {schema}.levee_partition_disposition_declare('{relation}', {disposition}); end $levee$;";
    }
}

/// <summary>
/// How long a table's rows of an ended partition are kept after it ends (<see cref="LeveeSchema.KeepAfterEnding"/>): a number of
/// days, or for ever, said so.
/// </summary>
public sealed class KeptFor
{
    private KeptFor(int? days) => DaysKept = days;

    /// <summary>Kept with no end: declared so, never by leaving a period out.</summary>
    public static KeptFor Ever { get; } = new((int?)null);

    /// <summary>The days kept after the ending; null for <see cref="Ever"/>.</summary>
    internal int? DaysKept { get; }

    /// <summary>Kept <paramref name="days"/> days after the ending (days of UTC), then removed by Levee's sweep.</summary>
    public static KeptFor Days(int days)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(days);
        return new(days);
    }
}
