namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>Each kept table's ended partitions whose rows its sweep has removed, under the declaration in force then.</summary>
    internal const string PartitionExpiredTable = "levee_partition_expired";

    /// <summary>The sweep of kept rows past their period, which the runtime role's sweep and the owner's <see cref="SweepExpiredKeys"/> run.</summary>
    internal static string KeptSweepFunction(string schema) => $"{schema}.levee_partition_expire()";

    /// <summary><see cref="PostgresChecks.PartitionKeptUncleared"/> before its fix, as a SQL literal's text taking the table and the problem.</summary>
    private static string KeptUnclearedMessage => SqlText(PostgresChecks.PartitionKeptUncleared.Message[..PostgresChecks.PartitionKeptUncleared.Message.IndexOf(" Fix: ", StringComparison.Ordinal)]
        .Replace("{0}", "%", StringComparison.Ordinal).Replace("{1}", "%", StringComparison.Ordinal));

    /// <summary><see cref="PostgresChecks.PartitionKeptUncleared"/>'s fix, as a SQL literal's text.</summary>
    private static string KeptUnclearedFix => SqlText(PostgresChecks.PartitionKeptUncleared.Message[(PostgresChecks.PartitionKeptUncleared.Message.IndexOf(" Fix: ", StringComparison.Ordinal) + 1)..]);

    /// <summary>
    /// The settings Levee's policies read, as a function found them (<c>v_settings text[]</c>): a function's own SET clause can't
    /// name them for an owner that isn't a superuser, so each is set and put back by hand.
    /// </summary>
    private const string KeptSettingsSaved = "array[coalesce(current_setting('levee.platform', true), ''), coalesce(current_setting('levee.holders', true), ''), "
        + "coalesce(current_setting('levee.membered', true), ''), coalesce(current_setting('levee.aggregate', true), '')]";

    /// <summary>Every row, as the platform reads it, every holder's.</summary>
    private const string KeptSettingsPlatform = "perform set_config('levee.platform', 'on', true), set_config('levee.holders', 'any', true), "
        + "set_config('levee.membered', 'off', true), set_config('levee.aggregate', '', true);";

    /// <summary>The settings put back as <see cref="KeptSettingsSaved"/> found them.</summary>
    private const string KeptSettingsRestored = "perform set_config('levee.platform', v_settings[1], true), set_config('levee.holders', v_settings[2], true), "
        + "set_config('levee.membered', v_settings[3], true), set_config('levee.aggregate', v_settings[4], true);";

    private static string SqlText(string text) => text.Replace("'", "''", StringComparison.Ordinal);

    /// <summary>
    /// The installation's own role that removes an append-only kept table's rows past their period, and nothing else: its
    /// database's and schema's, so no two installations on a server share one. Worked out where it's read, never kept, so a
    /// database renamed has none, and its append-only rows stay.
    /// </summary>
    private static string ExpiryRole(string schema) => $"('levee_expiry_' || substr(md5(current_database() || '.{schema}'), 1, 16))";

    /// <summary>
    /// A kept table's rows removed once its period has passed since the ending (0.37.0): the sweep, what it reads to judge a row
    /// past its period, and, for a table both append-only and kept for a period, the trigger that admits only that removal and
    /// only from the expiry role, the role made and given its reach where the table's declared (<see cref="KeptHold"/>).
    /// Nothing here makes a role: an installation whose owner can't make one upgrades, declares and sweeps all the same.
    /// </summary>
    private static string Retention(string schema) => $$"""
            create table if not exists {{schema}}.{{PartitionExpiredTable}} (
              relation regclass not null,
              partition text not null,
              declared_at timestamptz not null,
              expired_at timestamptz not null default now(),
              primary key (relation, partition)
            );
            revoke all on table {{schema}}.{{PartitionExpiredTable}} from public;
            -- When a row kept p_kept_for after an ending at p_ended_at has passed its period: in days of UTC, so no session's time zone moves it.
            create or replace function {{schema}}.levee_partition_kept_until(p_ended_at timestamptz, p_kept_for interval) returns timestamptz
              language sql immutable
              as $$ select (p_ended_at at time zone 'UTC' + p_kept_for) at time zone 'UTC' $$;
            -- Why a table's rows past their period aren't Levee's to remove, or null where they are: one declaration must hold
            -- every row a delete reaches, and one column name each row's partition.
            create or replace function {{schema}}.levee_partition_kept_unsweepable(p_relation regclass) returns text
              language plpgsql stable
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if exists (select 1 from pg_catalog.pg_class c where c.oid = p_relation and (c.relkind <> 'r' or c.relispartition)) then
                  return 'it''s partitioned, or a partition, whose rows Levee doesn''t remove past a period';
                end if;
                if exists (select 1 from pg_catalog.pg_inherits i where i.inhrelid = p_relation or i.inhparent = p_relation) then
                  return 'it inherits from another table, or another inherits from it, so no one declaration holds its rows';
                end if;
                if (select count(*) from {{schema}}.levee_partition_tables() t where t.relation = p_relation) <> 1 then
                  return 'it''s held to a scope by no one column, so which partition a row is of is in doubt';
                end if;
                -- The sweep sees every row through Levee's policies alone: one of the app's could hide a row it then takes for gone.
                if exists (select 1 from pg_catalog.pg_policy p where p.polrelid = p_relation
                    and p.polname not in ({{LeveePolicyList}}, '{{HolderPolicy}}', '{{HolderReadsPolicy}}')) then
                  return 'a policy of the app''s own may hide its rows from Levee''s sweep';
                end if;
                return null;
              end $$;
            -- The predicate over p_relation's rows of p_partition where they're past their period: the table's declaration live
            -- and kept for one, held for the rest of the transaction, and the partition ended at least that long ago. Null otherwise.
            create or replace function {{schema}}.levee_partition_kept_expired(p_relation regclass, p_partition text) returns text
              language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_kept interval;
              declare v_table record;
              begin
                if {{schema}}.levee_partition_kept_unsweepable(p_relation) is not null then
                  return null;
                end if;
                select d.kept_for into v_kept from {{schema}}.{{PartitionDispositionTable}} d
                  where d.relation = p_relation and d.disposition = 'kept' and d.kept_for is not null and to_regclass(d.name) = d.relation
                  for share;
                if v_kept is null or not exists (select 1 from {{schema}}.{{PartitionEndedTable}} e
                    where e.partition = p_partition and e.finished and {{schema}}.levee_partition_kept_until(e.ended_at, v_kept) <= now()) then
                  return null;
                end if;
                select t.* into v_table from {{schema}}.levee_partition_tables() t where t.relation = p_relation;
                return {{schema}}.levee_partition_rows(v_table.name, v_table.type, v_table.partition_level, v_table.spelled, p_partition);
              end $$;
            -- What the expiry role's writer deletes by: the rows past their period, locked, and referenced by nothing, in Levee's
            -- own view of every row whatever its caller set; null where any of it doesn't hold.
            create or replace function {{schema}}.levee_partition_expirable(p_relation regclass, p_partition text) returns text
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_rows text := {{schema}}.levee_partition_kept_expired(p_relation, p_partition);
              declare v_settings text[] := {{KeptSettingsSaved}};
              begin
                if v_rows is null then
                  return null;
                end if;
                {{KeptSettingsPlatform}}
                execute format('lock table only %s in share update exclusive mode', p_relation);
                execute format('select 1 from only %s where %s for update', p_relation, v_rows);
                if {{schema}}.levee_partition_referenced(p_relation, v_rows) then
                  v_rows := null;
                end if;
                {{KeptSettingsRestored}}
                return v_rows;
              end $$;
            -- Whether a row of p_relation, whole, is of an ended partition past its period.
            create or replace function {{schema}}.levee_partition_row_expired(p_relation regclass, p_row jsonb) returns boolean
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_table record;
              declare v_value text;
              begin
                if {{schema}}.levee_partition_kept_unsweepable(p_relation) is not null then
                  return false;
                end if;
                select t.* into v_table from {{schema}}.levee_partition_tables() t where t.relation = p_relation;
                v_value := p_row ->> v_table.name::text;
                if v_value is null then
                  return false;
                end if;
                if not v_table.partition_level and v_table.spelled then
                  v_value := split_part(v_value, '{{WorkScope.PartitionSeparator}}', 1);
                end if;
                return {{schema}}.levee_partition_kept_expired(p_relation, v_value) is not null;
              end $$;
            -- An append-only table kept for a period: every update and delete refused, as levee_append_only() refuses them, but
            -- the delete of a row past its period by the expiry role, which only Levee's writer runs as. The audit's stays on
            -- levee_append_only().
            create or replace function {{schema}}.levee_partition_kept_append_only() returns trigger language plpgsql
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if tg_op = 'DELETE' then
                  if current_user = {{ExpiryRole(schema)}} then
                    if {{schema}}.levee_partition_row_expired(tg_relid, to_jsonb(old)) then
                      return old;
                    end if;
                  end if;
                end if;
                raise exception '% is append-only', tg_table_name;
              end $$;
            {{KeptHold(schema)}}
            -- Each kept table's rows of an ended partition past its period removed, for the platform's sweep alone: as the platform,
            -- every holder's, a table at a time, each in a block of its own, so one that can't be cleared is answered with why and
            -- the rest go on. A partition's rows go only where nothing references them, the rows held first; passing over the
            -- tables until none moves, so a child goes before its parent. A table whose trigger passed over rows is answered,
            -- and its partition swept again. Each partition cleared is marked under the declaration then in force, so a sweep
            -- reads only what's newly past its period.
            create or replace function {{KeptSweepFunction(schema)}} returns table (o_table text, o_problem text)
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_settings text[] := {{KeptSettingsSaved}};
              declare v_kept_trigger regprocedure := to_regprocedure('{{schema}}.levee_partition_kept_append_only()');
              declare v_declared record;
              declare v_kept record;
              declare v_partition text;
              declare v_rows text;
              declare v_problem text;
              declare v_held boolean;
              declare v_through boolean;
              declare v_left boolean;
              declare v_moved boolean;
              declare v_table_moved boolean;
              declare v_failed regclass[] := '{}';
              declare v_failed_tables text[] := '{}';
              declare v_failed_problems text[] := '{}';
              declare v_tables text[];
              declare v_problems text[];
              begin
                if not {{schema}}.levee_platform() then
                  raise exception 'Kept rows past their period are removed by the platform''s sweep alone' using errcode = '42501',
                    hint = 'Fix: leave it to Levee''s jobs, or run LeveeSchema.SweepExpiredKeys() as the owner.';
                end if;
                {{KeptSettingsPlatform}}
                delete from {{schema}}.{{PartitionExpiredTable}} m where not exists (select 1 from {{schema}}.{{PartitionDispositionTable}} d
                  where d.relation = m.relation and d.declared_at = m.declared_at and d.disposition = 'kept' and d.kept_for is not null);
                loop
                  v_moved := false;
                  v_tables := '{}';
                  v_problems := '{}';
                  for v_declared in
                    select d.relation from {{schema}}.{{PartitionDispositionTable}} d
                    where d.disposition = 'kept' and d.kept_for is not null and to_regclass(d.name) = d.relation and not (d.relation = any (v_failed))
                    order by d.relation::text
                  loop
                    v_problem := null;
                    v_held := false;
                    v_table_moved := false;
                    begin
                      -- What conflicts with a foreign key added to it, whose cascade the probe below couldn't have seen, and with
                      -- nothing the app's writes take.
                      execute format('lock table only %s in share update exclusive mode', v_declared.relation);
                      select d.kept_for, d.declared_at into v_kept from {{schema}}.{{PartitionDispositionTable}} d
                        where d.relation = v_declared.relation and d.disposition = 'kept' and d.kept_for is not null and to_regclass(d.name) = d.relation
                        for share;
                      if found then
                        v_problem := {{schema}}.levee_partition_kept_unsweepable(v_declared.relation);
                      end if;
                      if found and v_problem is null then
                        v_through := exists (select 1 from pg_catalog.pg_trigger t where t.tgrelid = v_declared.relation and t.tgfoid = v_kept_trigger);
                        for v_partition in
                          select e.partition from {{schema}}.{{PartitionEndedTable}} e
                          where e.finished and {{schema}}.levee_partition_kept_until(e.ended_at, v_kept.kept_for) <= now()
                            and not exists (select 1 from {{schema}}.{{PartitionExpiredTable}} m
                                            where m.relation = v_declared.relation and m.partition = e.partition and m.declared_at = v_kept.declared_at)
                          order by e.ended_at, e.partition
                        loop
                          v_rows := {{schema}}.levee_partition_kept_expired(v_declared.relation, v_partition);
                          if v_rows is not null then
                            execute format('select 1 from only %s where %s for update', v_declared.relation, v_rows);
                            if {{schema}}.levee_partition_referenced(v_declared.relation, v_rows) then
                              v_held := true;
                              continue;
                            end if;
                            if v_through then
                              perform {{schema}}.levee_partition_expire_rows(v_declared.relation, v_partition);
                            else
                              execute format('delete from only %s where %s', v_declared.relation, v_rows);
                            end if;
                            execute format('select exists (select 1 from only %s where %s)', v_declared.relation, v_rows) into v_left;
                            -- Raised, so the table's block takes back what it removed: a row left may be one a deferred key still needs.
                            if v_left then
                              raise exception 'a trigger passed over rows of an ended partition past its period, and they''re still there';
                            end if;
                            v_table_moved := true;
                          end if;
                          insert into {{schema}}.{{PartitionExpiredTable}} (relation, partition, declared_at) values (v_declared.relation, v_partition, v_kept.declared_at)
                            on conflict (relation, partition) do update set declared_at = excluded.declared_at, expired_at = now();
                        end loop;
                        if v_held then
                          v_problem := concat_ws('; ', v_problem, 'rows of another table still reference its rows past their period, or may where a policy hides them');
                        end if;
                      end if;
                      v_moved := v_moved or v_table_moved;
                    exception when others then
                      v_failed := v_failed || v_declared.relation;
                      v_failed_tables := v_failed_tables || v_declared.relation::text;
                      v_failed_problems := v_failed_problems || sqlerrm;
                      v_problem := null;
                    end;
                    if v_problem is not null then
                      v_tables := v_tables || v_declared.relation::text;
                      v_problems := v_problems || v_problem;
                    end if;
                  end loop;
                  exit when not v_moved or cardinality(v_tables) = 0;
                end loop;
                {{KeptSettingsRestored}}
                return query select * from unnest(v_failed_tables || v_tables, v_failed_problems || v_problems);
              end $$;
            revoke all on function {{schema}}.levee_partition_kept_unsweepable(regclass) from public;
            revoke all on function {{schema}}.levee_partition_kept_expired(regclass, text) from public;
            revoke all on function {{schema}}.levee_partition_expirable(regclass, text) from public;
            revoke all on function {{schema}}.levee_partition_row_expired(regclass, jsonb) from public;
            revoke all on function {{schema}}.levee_partition_kept_append_only() from public;
            revoke all on function {{schema}}.levee_partition_kept_hold(regclass) from public;
            revoke all on function {{KeptSweepFunction(schema)}} from public;
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{KeptSweepFunction(schema)}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>
    /// <c>levee_partition_kept_hold(table)</c>, run by the owner as a table's declared kept for a period or made append-only:
    /// nothing unless it's both. Then the expiry role, made where it isn't (the owner without the right to make roles refused,
    /// with what a role that makes them runs), held to log in to nothing and to no one else acting as it, and the owner able to
    /// act as it; its writer, the one function it owns; its reach, the table and what its policies call; and each of the
    /// table's append-only triggers moved to <c>levee_partition_kept_append_only()</c>.
    /// </summary>
    private static string KeptHold(string schema) => $$"""
            create or replace function {{schema}}.levee_partition_kept_hold(p_relation regclass) returns void
              language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_role text := {{ExpiryRole(schema)}};
              declare v_owner text := current_user;
              declare v_found record;
              declare v_others text;
              declare v_function regprocedure;
              declare v_trigger record;
              declare v_fix text;
              begin
                if not exists (select 1 from {{schema}}.{{PartitionDispositionTable}} d
                    where d.relation = p_relation and d.disposition = 'kept' and d.kept_for is not null and to_regclass(d.name) = d.relation)
                  or not exists (select 1 from pg_catalog.pg_trigger t where t.tgrelid = p_relation and t.tgparentid = 0
                    and t.tgfoid in ('{{schema}}.levee_append_only()'::regprocedure, '{{schema}}.levee_partition_kept_append_only()'::regprocedure)) then
                  return;
                end if;
                if exists (select 1 from pg_catalog.pg_trigger t where t.tgrelid = p_relation
                    and t.tgfoid = to_regprocedure('{{schema}}.levee_aggregate_part_written()')) then
                  raise exception '% is an aggregate''s child rows, append-only and kept for a period: removing one past it writes its root, which Levee''s expiry may not', p_relation
                    using errcode = '0A000', hint = 'Fix: keep it KeptFor.Ever, or don''t make it append-only.';
                end if;
                v_fix := format('Fix: as a role that makes roles, run: create role %I nologin; grant %I to %I with inherit true, set true; then this migration again.',
                  v_role, v_role, v_owner);
                select r.* into v_found from pg_catalog.pg_roles r where r.rolname = v_role;
                if not found then
                  begin
                    execute format('create role %I nologin', v_role);
                  exception when insufficient_privilege then
                    raise exception '% is append-only and kept for a period, and % can''t make the role that removes its rows past it', p_relation, v_owner
                      using errcode = '42501', hint = v_fix;
                  end;
                  select r.* into v_found from pg_catalog.pg_roles r where r.rolname = v_role;
                end if;
                if v_found.rolcanlogin or v_found.rolsuper or v_found.rolbypassrls or v_found.rolcreaterole or v_found.rolcreatedb or v_found.rolreplication then
                  raise exception 'The role %, which removes kept rows past their period, can log in or holds more than it needs', v_role
                    using errcode = '42501', hint = format('Fix: as a role that makes roles: alter role %I nologin nosuperuser nobypassrls nocreaterole nocreatedb noreplication;', v_role);
                end if;
                -- ADMIN alone is a role-maker's, which could grant itself anything anyway: only acting as the role is refused.
                select string_agg(m.member::regrole::text, ', ' order by m.member::regrole::text) into v_others from pg_catalog.pg_auth_members m
                  where m.roleid = v_found.oid and m.member <> v_owner::regrole and (m.set_option or m.inherit_option);
                if v_others is not null then
                  raise exception 'The role %, which removes kept rows past their period, can be acted as by %, not the owner alone', v_role, v_others
                    using errcode = '42501', hint = format('Fix: as a role that makes roles: revoke %I from %s;', v_role, v_others);
                end if;
                if not (pg_catalog.pg_has_role(v_owner::name, v_role::name, 'SET') and pg_catalog.pg_has_role(v_owner::name, v_role::name, 'USAGE')) then
                  begin
                    execute format('grant %I to %I with inherit true, set true', v_role, v_owner);
                  exception when insufficient_privilege then
                    raise exception '% is append-only and kept for a period, and % can''t act as %, which removes its rows past it', p_relation, v_owner, v_role
                      using errcode = '42501', hint = format('Fix: as a role that makes roles, run: grant %I to %I with inherit true, set true; then this migration again.', v_role, v_owner);
                  end;
                end if;
                -- The writer it owns: only the rows levee_partition_expirable names, as it, for the sweep's owner to call.
                execute format('grant create on schema {{schema}} to %I', v_role);
                create or replace function {{schema}}.levee_partition_expire_rows(p_relation regclass, p_partition text) returns void
                  language plpgsql volatile security definer
                  set search_path = {{schema}}, pg_temp
                  as $writer$
                  declare v_rows text := {{schema}}.levee_partition_expirable(p_relation, p_partition);
                  declare v_settings text[] := {{KeptSettingsSaved}};
                  begin
                    if v_rows is null then
                      raise exception 'The rows of % in % aren''t past their period, or something references them', p_partition, p_relation using errcode = '42501',
                        hint = 'Fix: leave them to Levee''s sweep, which removes only what''s past its period.';
                    end if;
                    {{KeptSettingsPlatform}}
                    execute format('delete from only %s where %s', p_relation, v_rows);
                    {{KeptSettingsRestored}}
                  end $writer$;
                execute format('alter function {{schema}}.levee_partition_expire_rows(regclass, text) owner to %I', v_role);
                execute format('revoke create on schema {{schema}} from %I', v_role);
                revoke all on function {{schema}}.levee_partition_expire_rows(regclass, text) from public;
                execute format('grant execute on function {{schema}}.levee_partition_expire_rows(regclass, text) to %I',
                  (select pg_catalog.pg_get_userbyid(p.proowner) from pg_catalog.pg_proc p where p.oid = '{{KeptSweepFunction(schema)}}'::regprocedure));
                execute format('grant usage on schema {{schema}} to %I', v_role);
                execute format('grant usage on schema %I to %I', (select n.nspname from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace where c.oid = p_relation), v_role);
                execute format('grant select, delete on %s to %I', p_relation, v_role);
                execute format('grant execute on function {{schema}}.levee_partition_expirable(regclass, text), {{schema}}.levee_partition_row_expired(regclass, jsonb) to %I', v_role);
                for v_function in
                  select distinct d.refobjid::regprocedure from pg_catalog.pg_policy p
                  join pg_catalog.pg_depend d on d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid and d.refclassid = 'pg_catalog.pg_proc'::regclass
                  where p.polrelid = p_relation
                loop
                  execute format('grant usage on schema %I to %I', (select n.nspname from pg_catalog.pg_proc f join pg_catalog.pg_namespace n on n.oid = f.pronamespace where f.oid = v_function), v_role);
                  execute format('grant execute on function %s to %I', v_function, v_role);
                end loop;
                for v_trigger in
                  select t.tgname from pg_catalog.pg_trigger t
                  where t.tgrelid = p_relation and t.tgparentid = 0 and t.tgfoid = '{{schema}}.levee_append_only()'::regprocedure
                loop
                  execute format('drop trigger %I on %s', v_trigger.tgname, p_relation);
                  execute format('create trigger %I before update or delete on %s for each row execute function {{schema}}.levee_partition_kept_append_only()',
                    v_trigger.tgname, p_relation);
                end loop;
              end $$;
            """;
}
