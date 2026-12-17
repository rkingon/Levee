-- dotnet levee db isolate ro_notes tenant
do $levee$
declare v_table regclass := '"public"."ro_notes"'::regclass;
declare v_type regtype;
declare v_number boolean;
begin
  select a.atttypid, t.typcategory = 'N' into v_type, v_number from pg_catalog.pg_attribute a join pg_catalog.pg_type t on t.oid = a.atttypid
    where a.attrelid = v_table and a.attname = 'tenant' and a.attnum > 0 and not a.attisdropped;
  if v_type is null then
    raise exception '% has no column tenant', v_table;
  end if;
  if v_type not in ('pg_catalog.text'::regtype, 'pg_catalog.varchar'::regtype, 'pg_catalog.uuid'::regtype, 'pg_catalog.int2'::regtype, 'pg_catalog.int4'::regtype, 'pg_catalog.int8'::regtype) then
    raise exception '%.tenant is %, which holds no key in one spelling', v_table, pg_catalog.format_type(v_type, null)
      using hint = pg_catalog.format('Fix: a key column of text, varchar, uuid, smallint, integer or bigint, its own text compared with the scope. '
        || 'Before this, in the migration: drop Levee''s policy on it where an earlier release installed one (Postgres alters no column a policy '
        || 'reads), then alter table %1$s alter column %2$I type %3$s using %2$I::%3$s%4$s (a parent''s with the parent mapping''s column, then EnableScopeParents again), '
        || 'the entity''s property with it. An earlier migration replayed on a new database: its call moves to the migration that moves the column, after the move.', v_table, 'tenant',
        case when v_number then 'bigint' else 'text' end,
        case when v_number then ' where every value is a whole number in its range (text, one spelling per owner, otherwise)' else ' in one spelling per owner' end);
  end if;
  execute format('drop policy if exists levee_scope on %s', v_table);
  execute format('drop policy if exists levee_shared_read on %s', v_table);
  execute format('drop policy if exists levee_shared_write on %s', v_table);
  execute format('drop policy if exists levee_parent_read on %s', v_table);
  execute format('drop policy if exists levee_parent_write on %s', v_table);
  execute format('drop policy if exists levee_platform_only on %s', v_table);
  execute format('drop policy if exists levee_partition_read on %s', v_table);
  execute format('drop policy if exists levee_partition_write on %s', v_table);
end $levee$;
alter table "public"."ro_notes" enable row level security;
alter table "public"."ro_notes" force row level security;
create policy levee_scope on "public"."ro_notes"
  using (public.levee_platform() or ("tenant")::text operator(pg_catalog.=) nullif(public.levee_scope(), '') collate pg_catalog."C")
  with check (public.levee_platform() or ("tenant")::text operator(pg_catalog.=) nullif(public.levee_scope(), '') collate pg_catalog."C");
do $levee$
declare runtime text;
begin
  if to_regprocedure('public.levee_runtime()') is null then return; end if;
  runtime := public.levee_runtime();
  execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = '"public"."ro_notes"'::regclass), runtime);
  execute format('grant select, insert, update, delete on %s to %I', '"public"."ro_notes"'::regclass, runtime);
  perform public.levee_runtime_sequences('"public"."ro_notes"'::regclass);
end $levee$;
do $levee$
begin
  if to_regprocedure('public.levee_read_generation_count(text)') is not null then
    perform public.levee_read_generation_count('');
  end if;
end $levee$;
-- dotnet levee db isolate ro_wide workspace
do $levee$
declare v_table regclass := '"public"."ro_wide"'::regclass;
declare v_type regtype;
declare v_number boolean;
begin
  select a.atttypid, t.typcategory = 'N' into v_type, v_number from pg_catalog.pg_attribute a join pg_catalog.pg_type t on t.oid = a.atttypid
    where a.attrelid = v_table and a.attname = 'workspace' and a.attnum > 0 and not a.attisdropped;
  if v_type is null then
    raise exception '% has no column workspace', v_table;
  end if;
  if v_type not in ('pg_catalog.text'::regtype, 'pg_catalog.varchar'::regtype, 'pg_catalog.uuid'::regtype, 'pg_catalog.int2'::regtype, 'pg_catalog.int4'::regtype, 'pg_catalog.int8'::regtype) then
    raise exception '%.workspace is %, which holds no key in one spelling', v_table, pg_catalog.format_type(v_type, null)
      using hint = pg_catalog.format('Fix: a key column of text, varchar, uuid, smallint, integer or bigint, its own text compared with the scope. '
        || 'Before this, in the migration: drop Levee''s policy on it where an earlier release installed one (Postgres alters no column a policy '
        || 'reads), then alter table %1$s alter column %2$I type %3$s using %2$I::%3$s%4$s (a parent''s with the parent mapping''s column, then EnableScopeParents again), '
        || 'the entity''s property with it. An earlier migration replayed on a new database: its call moves to the migration that moves the column, after the move.', v_table, 'workspace',
        case when v_number then 'bigint' else 'text' end,
        case when v_number then ' where every value is a whole number in its range (text, one spelling per owner, otherwise)' else ' in one spelling per owner' end);
  end if;
  execute format('drop policy if exists levee_scope on %s', v_table);
  execute format('drop policy if exists levee_shared_read on %s', v_table);
  execute format('drop policy if exists levee_shared_write on %s', v_table);
  execute format('drop policy if exists levee_parent_read on %s', v_table);
  execute format('drop policy if exists levee_parent_write on %s', v_table);
  execute format('drop policy if exists levee_platform_only on %s', v_table);
  execute format('drop policy if exists levee_partition_read on %s', v_table);
  execute format('drop policy if exists levee_partition_write on %s', v_table);
end $levee$;
alter table "public"."ro_wide" enable row level security;
alter table "public"."ro_wide" force row level security;
create policy levee_scope on "public"."ro_wide"
  using (public.levee_platform() or ("workspace")::text operator(pg_catalog.=) nullif(public.levee_scope(), '') collate pg_catalog."C")
  with check (public.levee_platform() or ("workspace")::text operator(pg_catalog.=) nullif(public.levee_scope(), '') collate pg_catalog."C");
do $levee$
declare runtime text;
begin
  if to_regprocedure('public.levee_runtime()') is null then return; end if;
  runtime := public.levee_runtime();
  execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = '"public"."ro_wide"'::regclass), runtime);
  execute format('grant select, insert, update, delete on %s to %I', '"public"."ro_wide"'::regclass, runtime);
  perform public.levee_runtime_sequences('"public"."ro_wide"'::regclass);
end $levee$;
do $levee$
begin
  if to_regprocedure('public.levee_read_generation_count(text)') is not null then
    perform public.levee_read_generation_count('');
  end if;
end $levee$;
-- dotnet levee db isolate ro_guids tenant
do $levee$
declare v_table regclass := '"public"."ro_guids"'::regclass;
declare v_type regtype;
declare v_number boolean;
begin
  select a.atttypid, t.typcategory = 'N' into v_type, v_number from pg_catalog.pg_attribute a join pg_catalog.pg_type t on t.oid = a.atttypid
    where a.attrelid = v_table and a.attname = 'tenant' and a.attnum > 0 and not a.attisdropped;
  if v_type is null then
    raise exception '% has no column tenant', v_table;
  end if;
  if v_type not in ('pg_catalog.text'::regtype, 'pg_catalog.varchar'::regtype, 'pg_catalog.uuid'::regtype, 'pg_catalog.int2'::regtype, 'pg_catalog.int4'::regtype, 'pg_catalog.int8'::regtype) then
    raise exception '%.tenant is %, which holds no key in one spelling', v_table, pg_catalog.format_type(v_type, null)
      using hint = pg_catalog.format('Fix: a key column of text, varchar, uuid, smallint, integer or bigint, its own text compared with the scope. '
        || 'Before this, in the migration: drop Levee''s policy on it where an earlier release installed one (Postgres alters no column a policy '
        || 'reads), then alter table %1$s alter column %2$I type %3$s using %2$I::%3$s%4$s (a parent''s with the parent mapping''s column, then EnableScopeParents again), '
        || 'the entity''s property with it. An earlier migration replayed on a new database: its call moves to the migration that moves the column, after the move.', v_table, 'tenant',
        case when v_number then 'bigint' else 'text' end,
        case when v_number then ' where every value is a whole number in its range (text, one spelling per owner, otherwise)' else ' in one spelling per owner' end);
  end if;
  execute format('drop policy if exists levee_scope on %s', v_table);
  execute format('drop policy if exists levee_shared_read on %s', v_table);
  execute format('drop policy if exists levee_shared_write on %s', v_table);
  execute format('drop policy if exists levee_parent_read on %s', v_table);
  execute format('drop policy if exists levee_parent_write on %s', v_table);
  execute format('drop policy if exists levee_platform_only on %s', v_table);
  execute format('drop policy if exists levee_partition_read on %s', v_table);
  execute format('drop policy if exists levee_partition_write on %s', v_table);
end $levee$;
alter table "public"."ro_guids" enable row level security;
alter table "public"."ro_guids" force row level security;
create policy levee_scope on "public"."ro_guids"
  using (public.levee_platform() or ("tenant")::text operator(pg_catalog.=) nullif(public.levee_scope(), '') collate pg_catalog."C")
  with check (public.levee_platform() or ("tenant")::text operator(pg_catalog.=) nullif(public.levee_scope(), '') collate pg_catalog."C");
do $levee$
declare runtime text;
begin
  if to_regprocedure('public.levee_runtime()') is null then return; end if;
  runtime := public.levee_runtime();
  execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = '"public"."ro_guids"'::regclass), runtime);
  execute format('grant select, insert, update, delete on %s to %I', '"public"."ro_guids"'::regclass, runtime);
  perform public.levee_runtime_sequences('"public"."ro_guids"'::regclass);
end $levee$;
do $levee$
begin
  if to_regprocedure('public.levee_read_generation_count(text)') is not null then
    perform public.levee_read_generation_count('');
  end if;
end $levee$;
-- dotnet levee db isolate ro_numbers workspace --partition
do $levee$
declare v_table regclass := '"public"."ro_numbers"'::regclass;
declare v_type regtype;
declare v_number boolean;
begin
  select a.atttypid, t.typcategory = 'N' into v_type, v_number from pg_catalog.pg_attribute a join pg_catalog.pg_type t on t.oid = a.atttypid
    where a.attrelid = v_table and a.attname = 'workspace' and a.attnum > 0 and not a.attisdropped;
  if v_type is null then
    raise exception '% has no column workspace', v_table;
  end if;
  if v_type not in ('pg_catalog.text'::regtype, 'pg_catalog.varchar'::regtype, 'pg_catalog.uuid'::regtype, 'pg_catalog.int2'::regtype, 'pg_catalog.int4'::regtype, 'pg_catalog.int8'::regtype) then
    raise exception '%.workspace is %, which holds no key in one spelling', v_table, pg_catalog.format_type(v_type, null)
      using hint = pg_catalog.format('Fix: a key column of text, varchar, uuid, smallint, integer or bigint, its own text compared with the scope. '
        || 'Before this, in the migration: drop Levee''s policy on it where an earlier release installed one (Postgres alters no column a policy '
        || 'reads), then alter table %1$s alter column %2$I type %3$s using %2$I::%3$s%4$s (a parent''s with the parent mapping''s column, then EnableScopeParents again), '
        || 'the entity''s property with it. An earlier migration replayed on a new database: its call moves to the migration that moves the column, after the move.', v_table, 'workspace',
        case when v_number then 'bigint' else 'text' end,
        case when v_number then ' where every value is a whole number in its range (text, one spelling per owner, otherwise)' else ' in one spelling per owner' end);
  end if;
  execute format('drop policy if exists levee_scope on %s', v_table);
  execute format('drop policy if exists levee_shared_read on %s', v_table);
  execute format('drop policy if exists levee_shared_write on %s', v_table);
  execute format('drop policy if exists levee_parent_read on %s', v_table);
  execute format('drop policy if exists levee_parent_write on %s', v_table);
  execute format('drop policy if exists levee_platform_only on %s', v_table);
  execute format('drop policy if exists levee_partition_read on %s', v_table);
  execute format('drop policy if exists levee_partition_write on %s', v_table);
end $levee$;
alter table "public"."ro_numbers" enable row level security;
alter table "public"."ro_numbers" force row level security;
create policy levee_scope on "public"."ro_numbers"
  using (public.levee_platform() or ("workspace")::text operator(pg_catalog.=) nullif(split_part(public.levee_scope(), ':', 1), '') collate pg_catalog."C")
  with check (public.levee_platform() or ("workspace")::text operator(pg_catalog.=) nullif(split_part(public.levee_scope(), ':', 1), '') collate pg_catalog."C");
do $levee$
declare runtime text;
begin
  if to_regprocedure('public.levee_runtime()') is null then return; end if;
  runtime := public.levee_runtime();
  execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = '"public"."ro_numbers"'::regclass), runtime);
  execute format('grant select, insert, update, delete on %s to %I', '"public"."ro_numbers"'::regclass, runtime);
  perform public.levee_runtime_sequences('"public"."ro_numbers"'::regclass);
end $levee$;
do $levee$
begin
  if to_regprocedure('public.levee_read_generation_count(text)') is not null then
    perform public.levee_read_generation_count('');
  end if;
end $levee$;
-- dotnet levee db isolate ro_plans workspace --partition --read-only
do $levee$
begin
  -- A schema from before 0.12.0 founds a partition without looking at these rows, so one the platform seeded reads as
  -- untaken; levee_quota_take_across is what the same upgrade adds.
  if to_regprocedure('public.levee_partition_written(text)') is not null
    and to_regprocedure('public.levee_quota_take_across(text, text, integer, integer)') is null then
    raise exception 'Levee''s schema predates a partition''s read-only rows'
      using hint = 'Fix: run LeveeSchema.Upgrade (UpgradeLeveeSchema in a migration) as the owner first.';
  end if;
end $levee$;
do $levee$
declare v_table regclass := '"public"."ro_plans"'::regclass;
declare v_type regtype;
declare v_number boolean;
begin
  select a.atttypid, t.typcategory = 'N' into v_type, v_number from pg_catalog.pg_attribute a join pg_catalog.pg_type t on t.oid = a.atttypid
    where a.attrelid = v_table and a.attname = 'workspace' and a.attnum > 0 and not a.attisdropped;
  if v_type is null then
    raise exception '% has no column workspace', v_table;
  end if;
  if v_type not in ('pg_catalog.text'::regtype, 'pg_catalog.varchar'::regtype, 'pg_catalog.uuid'::regtype, 'pg_catalog.int2'::regtype, 'pg_catalog.int4'::regtype, 'pg_catalog.int8'::regtype) then
    raise exception '%.workspace is %, which holds no key in one spelling', v_table, pg_catalog.format_type(v_type, null)
      using hint = pg_catalog.format('Fix: a key column of text, varchar, uuid, smallint, integer or bigint, its own text compared with the scope. '
        || 'Before this, in the migration: drop Levee''s policy on it where an earlier release installed one (Postgres alters no column a policy '
        || 'reads), then alter table %1$s alter column %2$I type %3$s using %2$I::%3$s%4$s (a parent''s with the parent mapping''s column, then EnableScopeParents again), '
        || 'the entity''s property with it. An earlier migration replayed on a new database: its call moves to the migration that moves the column, after the move.', v_table, 'workspace',
        case when v_number then 'bigint' else 'text' end,
        case when v_number then ' where every value is a whole number in its range (text, one spelling per owner, otherwise)' else ' in one spelling per owner' end);
  end if;
  execute format('drop policy if exists levee_scope on %s', v_table);
  execute format('drop policy if exists levee_shared_read on %s', v_table);
  execute format('drop policy if exists levee_shared_write on %s', v_table);
  execute format('drop policy if exists levee_parent_read on %s', v_table);
  execute format('drop policy if exists levee_parent_write on %s', v_table);
  execute format('drop policy if exists levee_platform_only on %s', v_table);
  execute format('drop policy if exists levee_partition_read on %s', v_table);
  execute format('drop policy if exists levee_partition_write on %s', v_table);
end $levee$;
do $levee$
declare v_table regclass := '"public"."ro_plans"'::regclass;
declare v_other text;
begin
  select string_agg(p.polname::text, ', ') into v_other from pg_catalog.pg_policy p where p.polrelid = v_table;
  if v_other is not null then
    raise exception '% has policies of its own (%), and Postgres admits a row any one of them admits', v_table, v_other
      using hint = 'Fix: drop them: a partition''s read-only rows are only as held as the loosest policy on them.';
  end if;
end $levee$;
alter table "public"."ro_plans" enable row level security;
alter table "public"."ro_plans" force row level security;
create policy levee_partition_read on "public"."ro_plans" for select
  using (public.levee_platform() or ("workspace")::text operator(pg_catalog.=) nullif(split_part(public.levee_scope(), ':', 1), '') collate pg_catalog."C");
create policy levee_partition_write on "public"."ro_plans" for all
  using (public.levee_platform()) with check (public.levee_platform());
do $levee$
declare runtime text;
begin
  if to_regprocedure('public.levee_runtime()') is null then return; end if;
  runtime := public.levee_runtime();
  execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = '"public"."ro_plans"'::regclass), runtime);
  execute format('grant select, insert, update, delete on %s to %I', '"public"."ro_plans"'::regclass, runtime);
  perform public.levee_runtime_sequences('"public"."ro_plans"'::regclass);
end $levee$;
do $levee$
begin
  if to_regprocedure('public.levee_read_generation_count(text)') is not null then
    perform public.levee_read_generation_count('');
  end if;
end $levee$;
-- dotnet levee db share ro_projects
do $levee$
begin
  if exists (select 1 from pg_catalog.pg_policy p where p.polrelid = '"public"."ro_projects"'::regclass and p.polname = 'levee_holder') then
    raise exception '% is held by holder (levee_holder), and a holder is inside a scope: shared, its unheld rows would be every scope''s', '"public"."ro_projects"'::regclass
      using hint = 'Fix: keep it under its scope''s isolation, or drop policy levee_holder on it first.';
  end if;
end $levee$;
alter table "public"."ro_projects" enable row level security;
alter table "public"."ro_projects" force row level security;
create policy levee_shared_read on "public"."ro_projects" for select using (true);
create policy levee_shared_write on "public"."ro_projects" for all
  using (public.levee_platform()) with check (public.levee_platform());
do $levee$
declare runtime text;
begin
  if to_regprocedure('public.levee_runtime()') is null then return; end if;
  runtime := public.levee_runtime();
  execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = '"public"."ro_projects"'::regclass), runtime);
  execute format('grant select, insert, update, delete on %s to %I', '"public"."ro_projects"'::regclass, runtime);
  perform public.levee_runtime_sequences('"public"."ro_projects"'::regclass);
end $levee$;
-- dotnet levee db parents ro_projects id org
do $levee$
declare v_table regclass := '"public"."ro_projects"'::regclass;
declare v_was text := current_setting('levee.platform', true);
declare v_declared regclass;
declare v_problems text;
begin
  if to_regprocedure('public.levee_parent()') is null then
    raise exception 'Levee''s schema has no parents yet' using hint = 'Fix: run LeveeSchema.Upgrade (UpgradeLeveeSchema in a migration) as the owner first.';
  end if;
  select relation into v_declared from public.levee_scope_parents_source;
  if v_declared is not null and v_declared <> v_table then
    raise exception '% already names each partition''s parent, and a schema has one hierarchy', v_declared
      using hint = 'Fix: keep the parents in ' || v_declared::text || ', or drop its triggers and its row in public.levee_scope_parents_source first.';
  end if;
  if exists (select 1 from pg_catalog.pg_attribute a where a.attrelid = v_table and a.attname in ('id', 'org') and not a.attnotnull) then
    raise exception '%''s id and org must both be not null', v_table
      using hint = 'Fix: alter table ' || v_table::text || ' alter column ... set not null: a row with no partition or no parent maps nothing.';
  end if;
  if (select count(*) from pg_catalog.pg_attribute a where a.attrelid = v_table and a.attname in ('id', 'org') and a.attnum > 0 and not a.attisdropped) <> 2 then
    raise exception '% has no column id or no column org', v_table;
  end if;
  if exists (select 1 from pg_catalog.pg_attribute a where a.attrelid = v_table and a.attname in ('id', 'org')
             and a.atttypid not in ('pg_catalog.text'::regtype, 'pg_catalog.varchar'::regtype, 'pg_catalog.uuid'::regtype, 'pg_catalog.int2'::regtype, 'pg_catalog.int4'::regtype, 'pg_catalog.int8'::regtype)) then
    raise exception '%''s id and org must each hold a key in one spelling', v_table
      using hint = 'Fix: text, varchar, uuid, smallint, integer or bigint: the mapping holds each as its own text. An earlier migration replayed on a new '
        || 'database: its call moves to the migration that moves the columns, after the move.';
  end if;
  if not exists (select 1 from pg_catalog.pg_index i
                 where i.indrelid = v_table and i.indisunique and i.indnatts = 1 and i.indpred is null
                   and i.indkey[0] = (select a.attnum from pg_catalog.pg_attribute a where a.attrelid = v_table and a.attname = 'id')) then
    raise exception '%''s id isn''t unique by itself, so one partition could have two parents', v_table
      using hint = 'Fix: a primary key or a unique index on ' || v_table::text || ' (id) alone.';
  end if;
  select string_agg(u, '; ') into v_problems from public.levee_scope_parents_unheld(v_table) u;
  if v_problems is not null then
    raise exception '%', v_problems
      using hint = 'Fix: EnableScopeParentIsolation (or ShareAcrossScopes, or EnableScopePartitionReadOnly) on ' || v_table::text || ' first, in the same migration, and no policy of its own that lets a partition write.';
  end if;
  select string_agg(m, '; ') into v_problems from public.levee_scope_parents_mistyped(v_table, 'org') m;
  if v_problems is not null then
    raise exception '%', v_problems using hint = 'Fix: give each parent''s table''s column the parent column''s type.';
  end if;
  insert into public.levee_scope_parents_source (relation, partition_column, parent_column) values (v_table, 'id', 'org')
    on conflict (only_one) do update set relation = excluded.relation, partition_column = excluded.partition_column, parent_column = excluded.parent_column;
  execute format('drop trigger if exists levee_scope_parent_insert on %s', v_table);
  execute format('drop trigger if exists levee_scope_parent_update on %s', v_table);
  execute format('drop trigger if exists levee_scope_parent_delete on %s', v_table);
  execute format('drop trigger if exists levee_scope_parent_truncate on %s', v_table);
  execute format('create trigger levee_scope_parent_insert after insert on %s referencing new table as new_rows '
    || 'for each statement execute function public.levee_scope_parent_sync()', v_table);
  execute format('create trigger levee_scope_parent_update after update on %s referencing old table as old_rows new table as new_rows '
    || 'for each statement execute function public.levee_scope_parent_sync()', v_table);
  execute format('create trigger levee_scope_parent_delete after delete on %s referencing old table as old_rows '
    || 'for each statement execute function public.levee_scope_parent_sync()', v_table);
  execute format('create trigger levee_scope_parent_truncate after truncate on %s '
    || 'for each statement execute function public.levee_scope_parent_sync()', v_table);
  -- The rows already there, read past the table's own policy as the platform, for this statement alone.
  perform set_config('levee.platform', 'on', true);
  delete from public.levee_scope_parent;
  execute format('insert into public.levee_scope_parent (partition, parent) select %1$I::text, %2$I::text from %3$s',
    'id', 'org', v_table);
  delete from public.levee_partition_claim c where c.kind = 'route'
    and not exists (select 1 from public.levee_scope_parent m where m.partition = c.partition and m.parent = c.parent);
  perform set_config('levee.platform', coalesce(v_was, ''), true);
  if to_regprocedure('public.levee_read_generation_count(text)') is not null then
    perform public.levee_read_generation_count('');
  end if;
end $levee$;
-- dotnet levee db isolate ro_org_members org --parent
do $levee$
declare v_table regclass := '"public"."ro_org_members"'::regclass;
declare v_type regtype;
declare v_number boolean;
begin
  select a.atttypid, t.typcategory = 'N' into v_type, v_number from pg_catalog.pg_attribute a join pg_catalog.pg_type t on t.oid = a.atttypid
    where a.attrelid = v_table and a.attname = 'org' and a.attnum > 0 and not a.attisdropped;
  if v_type is null then
    raise exception '% has no column org', v_table;
  end if;
  if v_type not in ('pg_catalog.text'::regtype, 'pg_catalog.varchar'::regtype, 'pg_catalog.uuid'::regtype, 'pg_catalog.int2'::regtype, 'pg_catalog.int4'::regtype, 'pg_catalog.int8'::regtype) then
    raise exception '%.org is %, which holds no key in one spelling', v_table, pg_catalog.format_type(v_type, null)
      using hint = pg_catalog.format('Fix: a key column of text, varchar, uuid, smallint, integer or bigint, its own text compared with the scope. '
        || 'Before this, in the migration: drop Levee''s policy on it where an earlier release installed one (Postgres alters no column a policy '
        || 'reads), then alter table %1$s alter column %2$I type %3$s using %2$I::%3$s%4$s (a parent''s with the parent mapping''s column, then EnableScopeParents again), '
        || 'the entity''s property with it. An earlier migration replayed on a new database: its call moves to the migration that moves the column, after the move.', v_table, 'org',
        case when v_number then 'bigint' else 'text' end,
        case when v_number then ' where every value is a whole number in its range (text, one spelling per owner, otherwise)' else ' in one spelling per owner' end);
  end if;
  execute format('drop policy if exists levee_scope on %s', v_table);
  execute format('drop policy if exists levee_shared_read on %s', v_table);
  execute format('drop policy if exists levee_shared_write on %s', v_table);
  execute format('drop policy if exists levee_parent_read on %s', v_table);
  execute format('drop policy if exists levee_parent_write on %s', v_table);
  execute format('drop policy if exists levee_platform_only on %s', v_table);
  execute format('drop policy if exists levee_partition_read on %s', v_table);
  execute format('drop policy if exists levee_partition_write on %s', v_table);
end $levee$;
do $levee$
declare v_table regclass := '"public"."ro_org_members"'::regclass;
declare v_other text;
declare v_source record;
begin
  if to_regprocedure('public.levee_parent()') is null then
    raise exception 'Levee''s schema has no parents yet' using hint = 'Fix: run LeveeSchema.Upgrade (UpgradeLeveeSchema in a migration) as the owner first.';
  end if;
  select s.relation, s.parent_column into v_source from public.levee_scope_parents_source s;
  if v_source.relation is not null and (select pg_catalog.format_type(a.atttypid, a.atttypmod) from pg_catalog.pg_attribute a
        where a.attrelid = v_table and a.attname = 'org')
      is distinct from (select pg_catalog.format_type(a.atttypid, a.atttypmod) from pg_catalog.pg_attribute a
        where a.attrelid = v_source.relation and a.attname = v_source.parent_column) then
    raise exception '%.org isn''t the type of %.%, so the two could name one parent differently', v_table, v_source.relation, v_source.parent_column
      using hint = 'Fix: give ' || v_table::text || '.org the parent column''s type.';
  end if;
  select string_agg(p.polname, ', ') into v_other from pg_catalog.pg_policy p where p.polrelid = v_table;
  if v_other is not null then
    raise exception '% has policies of its own (%), and Postgres admits a row any one of them admits', v_table, v_other
      using hint = 'Fix: drop them, or keep the table''s policies by hand: a parent''s rows are only as held as its loosest policy.';
  end if;
end $levee$;
alter table "public"."ro_org_members" enable row level security;
alter table "public"."ro_org_members" force row level security;
create policy levee_parent_read on "public"."ro_org_members" for select
  using (public.levee_platform() or ("org")::text operator(pg_catalog.=) nullif((select public.levee_parent()), '') collate pg_catalog."C");
create policy levee_parent_write on "public"."ro_org_members" for all
  using (public.levee_platform()) with check (public.levee_platform());
do $levee$
declare runtime text;
begin
  if to_regprocedure('public.levee_runtime()') is null then return; end if;
  runtime := public.levee_runtime();
  execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = '"public"."ro_org_members"'::regclass), runtime);
  execute format('grant select, insert, update, delete on %s to %I', '"public"."ro_org_members"'::regclass, runtime);
  perform public.levee_runtime_sequences('"public"."ro_org_members"'::regclass);
end $levee$;
do $levee$
begin
  if to_regprocedure('public.levee_read_generation_count(text)') is not null then
    perform public.levee_read_generation_count('');
  end if;
end $levee$;
-- dotnet levee db share ro_countries
do $levee$
begin
  if exists (select 1 from pg_catalog.pg_policy p where p.polrelid = '"public"."ro_countries"'::regclass and p.polname = 'levee_holder') then
    raise exception '% is held by holder (levee_holder), and a holder is inside a scope: shared, its unheld rows would be every scope''s', '"public"."ro_countries"'::regclass
      using hint = 'Fix: keep it under its scope''s isolation, or drop policy levee_holder on it first.';
  end if;
end $levee$;
alter table "public"."ro_countries" enable row level security;
alter table "public"."ro_countries" force row level security;
create policy levee_shared_read on "public"."ro_countries" for select using (true);
create policy levee_shared_write on "public"."ro_countries" for all
  using (public.levee_platform()) with check (public.levee_platform());
do $levee$
declare runtime text;
begin
  if to_regprocedure('public.levee_runtime()') is null then return; end if;
  runtime := public.levee_runtime();
  execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = '"public"."ro_countries"'::regclass), runtime);
  execute format('grant select, insert, update, delete on %s to %I', '"public"."ro_countries"'::regclass, runtime);
  perform public.levee_runtime_sequences('"public"."ro_countries"'::regclass);
end $levee$;
-- dotnet levee db platform ro_secrets
do $levee$
declare v_table regclass := '"public"."ro_secrets"'::regclass;
declare v_other text;
begin
  -- Levee's own isolations give way, so no permissive policy of theirs is left beside it to read the table open.
  execute format('drop policy if exists levee_scope on %s', v_table);
  execute format('drop policy if exists levee_shared_read on %s', v_table);
  execute format('drop policy if exists levee_shared_write on %s', v_table);
  execute format('drop policy if exists levee_parent_read on %s', v_table);
  execute format('drop policy if exists levee_parent_write on %s', v_table);
  execute format('drop policy if exists levee_platform_only on %s', v_table);
  execute format('drop policy if exists levee_partition_read on %s', v_table);
  execute format('drop policy if exists levee_partition_write on %s', v_table);
  select string_agg(p.polname::text, ', ') into v_other from pg_catalog.pg_policy p where p.polrelid = v_table;
  if v_other is not null then
    raise exception '% has policies of its own (%), which would read beside the platform''s', v_table, v_other
      using hint = 'Drop them first: a table only the platform reaches has Levee''s policy alone.';
  end if;
end $levee$;
alter table "public"."ro_secrets" enable row level security;
alter table "public"."ro_secrets" force row level security;
create policy levee_platform_only on "public"."ro_secrets"
  using (public.levee_platform()) with check (public.levee_platform());
do $levee$
declare runtime text;
begin
  if to_regprocedure('public.levee_runtime()') is null then return; end if;
  runtime := public.levee_runtime();
  execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = '"public"."ro_secrets"'::regclass), runtime);
  execute format('grant select, insert, update, delete on %s to %I', '"public"."ro_secrets"'::regclass, runtime);
  perform public.levee_runtime_sequences('"public"."ro_secrets"'::regclass);
end $levee$;
do $levee$
begin
  if to_regprocedure('public.levee_read_generation_count(text)') is not null then
    perform public.levee_read_generation_count('');
  end if;
end $levee$;
-- dotnet levee db isolate ro_crews tenant
do $levee$
declare v_table regclass := '"public"."ro_crews"'::regclass;
declare v_type regtype;
declare v_number boolean;
begin
  select a.atttypid, t.typcategory = 'N' into v_type, v_number from pg_catalog.pg_attribute a join pg_catalog.pg_type t on t.oid = a.atttypid
    where a.attrelid = v_table and a.attname = 'tenant' and a.attnum > 0 and not a.attisdropped;
  if v_type is null then
    raise exception '% has no column tenant', v_table;
  end if;
  if v_type not in ('pg_catalog.text'::regtype, 'pg_catalog.varchar'::regtype, 'pg_catalog.uuid'::regtype, 'pg_catalog.int2'::regtype, 'pg_catalog.int4'::regtype, 'pg_catalog.int8'::regtype) then
    raise exception '%.tenant is %, which holds no key in one spelling', v_table, pg_catalog.format_type(v_type, null)
      using hint = pg_catalog.format('Fix: a key column of text, varchar, uuid, smallint, integer or bigint, its own text compared with the scope. '
        || 'Before this, in the migration: drop Levee''s policy on it where an earlier release installed one (Postgres alters no column a policy '
        || 'reads), then alter table %1$s alter column %2$I type %3$s using %2$I::%3$s%4$s (a parent''s with the parent mapping''s column, then EnableScopeParents again), '
        || 'the entity''s property with it. An earlier migration replayed on a new database: its call moves to the migration that moves the column, after the move.', v_table, 'tenant',
        case when v_number then 'bigint' else 'text' end,
        case when v_number then ' where every value is a whole number in its range (text, one spelling per owner, otherwise)' else ' in one spelling per owner' end);
  end if;
  execute format('drop policy if exists levee_scope on %s', v_table);
  execute format('drop policy if exists levee_shared_read on %s', v_table);
  execute format('drop policy if exists levee_shared_write on %s', v_table);
  execute format('drop policy if exists levee_parent_read on %s', v_table);
  execute format('drop policy if exists levee_parent_write on %s', v_table);
  execute format('drop policy if exists levee_platform_only on %s', v_table);
  execute format('drop policy if exists levee_partition_read on %s', v_table);
  execute format('drop policy if exists levee_partition_write on %s', v_table);
end $levee$;
alter table "public"."ro_crews" enable row level security;
alter table "public"."ro_crews" force row level security;
create policy levee_scope on "public"."ro_crews"
  using (public.levee_platform() or ("tenant")::text operator(pg_catalog.=) nullif(public.levee_scope(), '') collate pg_catalog."C")
  with check (public.levee_platform() or ("tenant")::text operator(pg_catalog.=) nullif(public.levee_scope(), '') collate pg_catalog."C");
do $levee$
declare runtime text;
begin
  if to_regprocedure('public.levee_runtime()') is null then return; end if;
  runtime := public.levee_runtime();
  execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = '"public"."ro_crews"'::regclass), runtime);
  execute format('grant select, insert, update, delete on %s to %I', '"public"."ro_crews"'::regclass, runtime);
  perform public.levee_runtime_sequences('"public"."ro_crews"'::regclass);
end $levee$;
do $levee$
begin
  if to_regprocedure('public.levee_read_generation_count(text)') is not null then
    perform public.levee_read_generation_count('');
  end if;
end $levee$;
-- dotnet levee db isolate ro_hands tenant
do $levee$
declare v_table regclass := '"public"."ro_hands"'::regclass;
declare v_type regtype;
declare v_number boolean;
begin
  select a.atttypid, t.typcategory = 'N' into v_type, v_number from pg_catalog.pg_attribute a join pg_catalog.pg_type t on t.oid = a.atttypid
    where a.attrelid = v_table and a.attname = 'tenant' and a.attnum > 0 and not a.attisdropped;
  if v_type is null then
    raise exception '% has no column tenant', v_table;
  end if;
  if v_type not in ('pg_catalog.text'::regtype, 'pg_catalog.varchar'::regtype, 'pg_catalog.uuid'::regtype, 'pg_catalog.int2'::regtype, 'pg_catalog.int4'::regtype, 'pg_catalog.int8'::regtype) then
    raise exception '%.tenant is %, which holds no key in one spelling', v_table, pg_catalog.format_type(v_type, null)
      using hint = pg_catalog.format('Fix: a key column of text, varchar, uuid, smallint, integer or bigint, its own text compared with the scope. '
        || 'Before this, in the migration: drop Levee''s policy on it where an earlier release installed one (Postgres alters no column a policy '
        || 'reads), then alter table %1$s alter column %2$I type %3$s using %2$I::%3$s%4$s (a parent''s with the parent mapping''s column, then EnableScopeParents again), '
        || 'the entity''s property with it. An earlier migration replayed on a new database: its call moves to the migration that moves the column, after the move.', v_table, 'tenant',
        case when v_number then 'bigint' else 'text' end,
        case when v_number then ' where every value is a whole number in its range (text, one spelling per owner, otherwise)' else ' in one spelling per owner' end);
  end if;
  execute format('drop policy if exists levee_scope on %s', v_table);
  execute format('drop policy if exists levee_shared_read on %s', v_table);
  execute format('drop policy if exists levee_shared_write on %s', v_table);
  execute format('drop policy if exists levee_parent_read on %s', v_table);
  execute format('drop policy if exists levee_parent_write on %s', v_table);
  execute format('drop policy if exists levee_platform_only on %s', v_table);
  execute format('drop policy if exists levee_partition_read on %s', v_table);
  execute format('drop policy if exists levee_partition_write on %s', v_table);
end $levee$;
alter table "public"."ro_hands" enable row level security;
alter table "public"."ro_hands" force row level security;
create policy levee_scope on "public"."ro_hands"
  using (public.levee_platform() or ("tenant")::text operator(pg_catalog.=) nullif(public.levee_scope(), '') collate pg_catalog."C")
  with check (public.levee_platform() or ("tenant")::text operator(pg_catalog.=) nullif(public.levee_scope(), '') collate pg_catalog."C");
do $levee$
declare runtime text;
begin
  if to_regprocedure('public.levee_runtime()') is null then return; end if;
  runtime := public.levee_runtime();
  execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = '"public"."ro_hands"'::regclass), runtime);
  execute format('grant select, insert, update, delete on %s to %I', '"public"."ro_hands"'::regclass, runtime);
  perform public.levee_runtime_sequences('"public"."ro_hands"'::regclass);
end $levee$;
do $levee$
begin
  if to_regprocedure('public.levee_read_generation_count(text)') is not null then
    perform public.levee_read_generation_count('');
  end if;
end $levee$;
-- dotnet levee db child ro_hands crew_id ro_crews id tenant
do $levee$
declare v_loose text;
begin
  select string_agg(a.attrelid::regclass::text || '.' || a.attname || ' (' || pg_catalog.format_type(a.atttypid, a.atttypmod)
      || coalesce(' collate ' || c.collname, '') || ')', ', ') into v_loose
    from pg_catalog.pg_attribute a left join pg_catalog.pg_collation c on c.oid = a.attcollation
    where a.attrelid in ('"public"."ro_hands"'::regclass, '"public"."ro_crews"'::regclass)
      and a.attname = 'tenant'
      and (a.atttypid not in ('pg_catalog.text'::regtype, 'pg_catalog.varchar'::regtype, 'pg_catalog.uuid'::regtype, 'pg_catalog.int2'::regtype, 'pg_catalog.int4'::regtype, 'pg_catalog.int8'::regtype) or not coalesce(c.collisdeterministic, true));
  if v_loose is not null then
    raise exception 'A child''s key to its root would take two spellings of a scope as one: %', v_loose
      using hint = 'Fix: the scope column of a child and its root is text or varchar under a deterministic collation (alter column ... type text collate "default"), or a uuid or integer.';
  end if;
  if not exists (select 1 from pg_catalog.pg_constraint where conrelid = '"public"."ro_crews"'::regclass and conname = 'ro_crews_levee_scope_key') then
    alter table "public"."ro_crews" add constraint "ro_crews_levee_scope_key" unique ("id", "tenant");
  end if;
end $levee$;
alter table "public"."ro_hands" add constraint "ro_hands_levee_root" foreign key ("crew_id", "tenant") references "public"."ro_crews" ("id", "tenant") on delete cascade;
-- dotnet levee db isolate ro_held tenant
do $levee$
declare v_table regclass := '"public"."ro_held"'::regclass;
declare v_type regtype;
declare v_number boolean;
begin
  select a.atttypid, t.typcategory = 'N' into v_type, v_number from pg_catalog.pg_attribute a join pg_catalog.pg_type t on t.oid = a.atttypid
    where a.attrelid = v_table and a.attname = 'tenant' and a.attnum > 0 and not a.attisdropped;
  if v_type is null then
    raise exception '% has no column tenant', v_table;
  end if;
  if v_type not in ('pg_catalog.text'::regtype, 'pg_catalog.varchar'::regtype, 'pg_catalog.uuid'::regtype, 'pg_catalog.int2'::regtype, 'pg_catalog.int4'::regtype, 'pg_catalog.int8'::regtype) then
    raise exception '%.tenant is %, which holds no key in one spelling', v_table, pg_catalog.format_type(v_type, null)
      using hint = pg_catalog.format('Fix: a key column of text, varchar, uuid, smallint, integer or bigint, its own text compared with the scope. '
        || 'Before this, in the migration: drop Levee''s policy on it where an earlier release installed one (Postgres alters no column a policy '
        || 'reads), then alter table %1$s alter column %2$I type %3$s using %2$I::%3$s%4$s (a parent''s with the parent mapping''s column, then EnableScopeParents again), '
        || 'the entity''s property with it. An earlier migration replayed on a new database: its call moves to the migration that moves the column, after the move.', v_table, 'tenant',
        case when v_number then 'bigint' else 'text' end,
        case when v_number then ' where every value is a whole number in its range (text, one spelling per owner, otherwise)' else ' in one spelling per owner' end);
  end if;
  execute format('drop policy if exists levee_scope on %s', v_table);
  execute format('drop policy if exists levee_shared_read on %s', v_table);
  execute format('drop policy if exists levee_shared_write on %s', v_table);
  execute format('drop policy if exists levee_parent_read on %s', v_table);
  execute format('drop policy if exists levee_parent_write on %s', v_table);
  execute format('drop policy if exists levee_platform_only on %s', v_table);
  execute format('drop policy if exists levee_partition_read on %s', v_table);
  execute format('drop policy if exists levee_partition_write on %s', v_table);
end $levee$;
alter table "public"."ro_held" enable row level security;
alter table "public"."ro_held" force row level security;
create policy levee_scope on "public"."ro_held"
  using (public.levee_platform() or ("tenant")::text operator(pg_catalog.=) nullif(public.levee_scope(), '') collate pg_catalog."C")
  with check (public.levee_platform() or ("tenant")::text operator(pg_catalog.=) nullif(public.levee_scope(), '') collate pg_catalog."C");
do $levee$
declare runtime text;
begin
  if to_regprocedure('public.levee_runtime()') is null then return; end if;
  runtime := public.levee_runtime();
  execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = '"public"."ro_held"'::regclass), runtime);
  execute format('grant select, insert, update, delete on %s to %I', '"public"."ro_held"'::regclass, runtime);
  perform public.levee_runtime_sequences('"public"."ro_held"'::regclass);
end $levee$;
do $levee$
begin
  if to_regprocedure('public.levee_read_generation_count(text)') is not null then
    perform public.levee_read_generation_count('');
  end if;
end $levee$;
-- LeveeSchema.HolderIsolation("ro_held", "holder"), as 0.17.2 wrote it (no CLI command prints it)
do $levee$
begin
  if to_regprocedure('public.levee_holder()') is null then
    raise exception 'Levee''s schema predates holders'
      using hint = 'Fix: run LeveeSchema.Upgrade (UpgradeLeveeSchema in a migration) as the owner first.';
  end if;
end $levee$;
do $levee$
declare v_table regclass := '"ro_held"'::regclass;
declare v_type regtype;
declare v_number boolean;
begin
  select a.atttypid, t.typcategory = 'N' into v_type, v_number from pg_catalog.pg_attribute a join pg_catalog.pg_type t on t.oid = a.atttypid
    where a.attrelid = v_table and a.attname = 'holder' and a.attnum > 0 and not a.attisdropped;
  if v_type is null then
    raise exception '% has no column holder', v_table;
  end if;
  if v_type not in ('pg_catalog.text'::regtype, 'pg_catalog.varchar'::regtype, 'pg_catalog.uuid'::regtype, 'pg_catalog.int2'::regtype, 'pg_catalog.int4'::regtype, 'pg_catalog.int8'::regtype) then
    raise exception '%.holder is %, which holds no key in one spelling', v_table, pg_catalog.format_type(v_type, null)
      using hint = pg_catalog.format('Fix: a key column of text, varchar, uuid, smallint, integer or bigint, its own text compared with the scope. '
        || 'Before this, in the migration: drop Levee''s policy on it where an earlier release installed one (Postgres alters no column a policy '
        || 'reads), then alter table %1$s alter column %2$I type %3$s using %2$I::%3$s%4$s (a parent''s with the parent mapping''s column, then EnableScopeParents again), '
        || 'the entity''s property with it. An earlier migration replayed on a new database: its call moves to the migration that moves the column, after the move.', v_table, 'holder',
        case when v_number then 'bigint' else 'text' end,
        case when v_number then ' where every value is a whole number in its range (text, one spelling per owner, otherwise)' else ' in one spelling per owner' end);
  end if;

end $levee$;
do $levee$
declare v_table regclass := '"ro_held"'::regclass;
declare v_other text;
begin
  select string_agg(p.polname::text, ', ') into v_other from pg_catalog.pg_policy p
    where p.polrelid = v_table and p.polname not in ('levee_scope', 'levee_holder');
  if v_other is not null or not exists (select 1 from pg_catalog.pg_policy p where p.polrelid = v_table and p.polname = 'levee_scope') then
    raise exception '% isn''t under one scope''s isolation alone (%), which a holder is inside', v_table, coalesce(v_other, 'no levee_scope policy')
      using hint = 'Fix: EnableScopeIsolation or EnableScopePartitionIsolation (or HasScopeIsolation and EnableDeclaredIsolation) on it first, and no other policy.';
  end if;
  execute format('drop policy if exists levee_holder on %s', v_table);
end $levee$;
create policy levee_holder on "ro_held" as restrictive for all
  using (public.levee_holders_any() or "holder" is null or ("holder")::text operator(pg_catalog.=) nullif(public.levee_holder(), '') collate pg_catalog."C")
  with check (public.levee_holders_any() or "holder" is null or ("holder")::text operator(pg_catalog.=) nullif(public.levee_holder(), '') collate pg_catalog."C");
do $levee$
begin
  if to_regprocedure('public.levee_read_generation_count(text)') is not null then
    perform public.levee_read_generation_count('');
  end if;
end $levee$;
