namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>Each partition's parent, kept in step with the app's own table by <see cref="ScopeParents"/>'s triggers.</summary>
    internal const string ScopeParentTable = "levee_scope_parent";

    /// <summary>The one table, and its two columns, the app named as where its partitions' parents are.</summary>
    internal const string ScopeParentsSourceTable = "levee_scope_parents_source";

    /// <summary>
    /// What a transaction's <c>levee.parent</c> holds once the unit of work pins it: this, then the parent (nothing after it
    /// for none). Set on purpose, it can't be mistaken for the empty value a setting falls back to after a transaction that
    /// set it locally ends, which means it was never pinned.
    /// </summary>
    internal const string PinnedParent = "=";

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
            revoke all on table {{schema}}.{{ScopeParentTable}} from public;
            revoke all on table {{schema}}.{{ScopeParentsSourceTable}} from public;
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
                when starts_with(coalesce(current_setting('levee.parent', true), ''), '{{PinnedParent}}')
                  then nullif(substr(current_setting('levee.parent', true), {{PinnedParent.Length + 1}}), '')
                else {{schema}}.levee_scope_parent_lookup() end $$;
            -- What the unit of work sets levee.parent to, after levee.scope: no argument, so the runtime role learns only its own
            -- scope's parent.
            create or replace function {{schema}}.levee_scope_parent_pin() returns text language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select '{{PinnedParent}}' || case when {{schema}}.levee_platform() then '' else coalesce({{schema}}.levee_scope_parent_lookup(), '') end $$;
            -- Whether a parent is declared at all: the unit of work pins only then, so an app with none spends no round trip on it.
            create or replace function {{schema}}.levee_scope_parents_declared() returns boolean language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select exists (select 1 from {{schema}}.{{ScopeParentsSourceTable}}) $$;
            -- What holds the mapping, wrong: read by the Host's start, as the runtime role, which reads neither table.
            create or replace function {{schema}}.levee_scope_parents_problems() returns setof text language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
                select s.relation::text || ': its trigger ' || t.name || ' is missing or disabled'
                from {{schema}}.{{ScopeParentsSourceTable}} s
                cross join (values ('levee_scope_parent_insert'), ('levee_scope_parent_update'), ('levee_scope_parent_delete'),
                  ('levee_scope_parent_truncate')) t(name)
                where not exists (select 1 from pg_catalog.pg_trigger g where g.tgrelid = s.relation and g.tgname = t.name and g.tgenabled <> 'D')
                union all
                select s.relation::text || ': not held by Levee''s parent or shared policies alone, so a partition could write its own parent'
                from {{schema}}.{{ScopeParentsSourceTable}} s
                join pg_catalog.pg_class c on c.oid = s.relation
                where not (c.relrowsecurity and c.relforcerowsecurity)
                  or exists (select 1 from pg_catalog.pg_policy p where p.polrelid = s.relation
                    and p.polname not in ('levee_parent_read', 'levee_parent_write', 'levee_shared_read', 'levee_shared_write'))
                  or not exists (select 1 from pg_catalog.pg_policy p where p.polrelid = s.relation)
              $$;
            -- The app's table, statement by statement: each partition its rows leave is unmapped, then each it holds is mapped
            -- again, so a statement that swaps two rows' partitions maps both. Every kept read moves on (a write of no tenant's),
            -- since what any partition's parent is may have changed.
            create or replace function {{schema}}.levee_scope_parent_sync() returns trigger language plpgsql security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare s record;
              declare v_empty text;
              begin
                select * into s from {{schema}}.{{ScopeParentsSourceTable}};
                if s is null or s.relation <> tg_relid then
                  return null;
                end if;
                if tg_op = 'TRUNCATE' then
                  delete from {{schema}}.{{ScopeParentTable}};
                elsif tg_op = 'INSERT' then
                  execute format('select string_agg(%1$I::text, '', '') from new_rows where nullif(%2$I::text, '''') is null', s.partition_column, s.parent_column)
                    into v_empty;
                  if v_empty is not null then
                    raise exception 'A partition''s parent is never empty: %', v_empty using errcode = '23514';
                  end if;
                  execute format('insert into {{schema}}.{{ScopeParentTable}} (partition, parent) select %1$I::text, %2$I::text from new_rows '
                    || 'on conflict (partition) do update set parent = excluded.parent', s.partition_column, s.parent_column);
                elsif tg_op = 'UPDATE' then
                  execute format('select string_agg(%1$I::text, '', '') from new_rows where nullif(%2$I::text, '''') is null', s.partition_column, s.parent_column)
                    into v_empty;
                  if v_empty is not null then
                    raise exception 'A partition''s parent is never empty: %', v_empty using errcode = '23514';
                  end if;
                  execute format('delete from {{schema}}.{{ScopeParentTable}} m using old_rows o where m.partition = o.%1$I::text', s.partition_column);
                  execute format('insert into {{schema}}.{{ScopeParentTable}} (partition, parent) select %1$I::text, %2$I::text from new_rows '
                    || 'on conflict (partition) do update set parent = excluded.parent', s.partition_column, s.parent_column);
                else
                  execute format('delete from {{schema}}.{{ScopeParentTable}} m using old_rows o where m.partition = o.%1$I::text', s.partition_column);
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
            revoke all on function {{schema}}.levee_scope_parent_sync() from public;
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{schema}}.levee_parent(), {{schema}}.levee_scope_parent_pin(), '
                  || '{{schema}}.levee_scope_parents_declared(), {{schema}}.levee_scope_parents_problems() to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>
    /// Names <paramref name="table"/> as where each partition's parent is: its <paramref name="partitionColumn"/> is a scope's
    /// partition (what's before the key's first <c>:</c>, a project), its <paramref name="parentColumn"/> the parent above it
    /// (an organization). Levee keeps a mapping in step with the table, statement by statement, and a table under
    /// <see cref="ParentIsolation"/> is read by every partition of its parent's alone. Moving a partition to another parent is
    /// an update of its row. Refused unless the partition column is unique by itself, both columns are not null, and the table
    /// is held by <see cref="ParentIsolation"/> or <see cref="Shared"/>, which only the platform writes, so no partition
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
              if not exists (select 1 from pg_catalog.pg_index i
                             where i.indrelid = v_table and i.indisunique and i.indnatts = 1 and i.indpred is null
                               and i.indkey[0] = (select a.attnum from pg_catalog.pg_attribute a where a.attrelid = v_table and a.attname = '{{partitionColumn}}')) then
                raise exception '%''s {{partitionColumn}} isn''t unique by itself, so one partition could have two parents', v_table
                  using hint = 'Fix: a primary key or a unique index on ' || v_table::text || ' ({{partitionColumn}}) alone.';
              end if;
              if not exists (select 1 from pg_catalog.pg_class c where c.oid = v_table and c.relrowsecurity and c.relforcerowsecurity)
                 or not exists (select 1 from pg_catalog.pg_policy p where p.polrelid = v_table)
                 or exists (select 1 from pg_catalog.pg_policy p where p.polrelid = v_table
                            and p.polname not in ('levee_parent_read', 'levee_parent_write', 'levee_shared_read', 'levee_shared_write')) then
                raise exception '% isn''t held by Levee''s parent or shared policies alone, so a partition could write its own parent', v_table
                  using hint = 'Fix: EnableScopeParentIsolation (or ShareAcrossScopes) on ' || v_table::text || ' first, in the same migration.';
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
              delete from {{schema}}.{{ScopeParentTable}};
              execute format('insert into {{schema}}.{{ScopeParentTable}} (partition, parent) select %1$I::text, %2$I::text from %3$s',
                '{{partitionColumn}}', '{{parentColumn}}', v_table);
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
    public static string ParentIsolation(string table, string column, string columnType = "text", string schema = "public")
    {
        Identifier(schema, nameof(schema));
        var relation = Relation(table, nameof(table));
        var quoted = Quoted(column, nameof(column));
        Identifier(columnType, nameof(columnType));
        var literal = relation.Replace("'", "''", StringComparison.Ordinal);
        return $$"""
            do $levee$
            declare v_table regclass := '{{literal}}'::regclass;
            declare v_other text;
            declare v_source record;
            begin
              if to_regprocedure('{{schema}}.levee_parent()') is null then
                raise exception 'Levee''s schema has no parents yet' using hint = 'Fix: run LeveeSchema.Upgrade (UpgradeLeveeSchema in a migration) as the owner first.';
              end if;
              select s.relation, s.parent_column into v_source from {{schema}}.{{ScopeParentsSourceTable}} s;
              if v_source.relation is not null and (select pg_catalog.format_type(a.atttypid, a.atttypmod) from pg_catalog.pg_attribute a
                    where a.attrelid = v_table and a.attname = '{{column}}')
                  is distinct from (select pg_catalog.format_type(a.atttypid, a.atttypmod) from pg_catalog.pg_attribute a
                    where a.attrelid = v_source.relation and a.attname = v_source.parent_column) then
                raise exception '%.{{column}} isn''t the type of %.%, so the two could name one parent differently', v_table, v_source.relation, v_source.parent_column
                  using hint = 'Fix: give ' || v_table::text || '.{{column}} the parent column''s type.';
              end if;
              execute format('drop policy if exists levee_scope on %s', v_table);
              execute format('drop policy if exists levee_shared_read on %s', v_table);
              execute format('drop policy if exists levee_shared_write on %s', v_table);
              execute format('drop policy if exists levee_parent_read on %s', v_table);
              execute format('drop policy if exists levee_parent_write on %s', v_table);
              select string_agg(p.polname, ', ') into v_other from pg_catalog.pg_policy p where p.polrelid = v_table;
              if v_other is not null then
                raise exception '% has policies of its own (%), and Postgres admits a row any one of them admits', v_table, v_other
                  using hint = 'Fix: drop them, or keep the table''s policies by hand: a parent''s rows are only as held as its loosest policy.';
              end if;
            end $levee$;
            alter table {{relation}} enable row level security;
            alter table {{relation}} force row level security;
            create policy levee_parent_read on {{relation}} for select
              using ({{schema}}.levee_platform() or {{quoted}} = nullif((select {{schema}}.levee_parent()), '')::{{columnType}});
            create policy levee_parent_write on {{relation}} for all
              using ({{schema}}.levee_platform()) with check ({{schema}}.levee_platform());
            {{Admit(relation, schema, "select, insert, update, delete")}}
            do $levee$
            begin
              -- A read kept while the table was every scope's is kept no more.
              if to_regprocedure('{{schema}}.levee_read_generation_count(text)') is not null then
                perform {{schema}}.levee_read_generation_count('');
              end if;
            end $levee$;
            """;
    }
}
