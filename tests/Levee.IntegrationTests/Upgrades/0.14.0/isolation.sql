-- dotnet levee db isolate notes tenant --type text
alter table "public"."notes" enable row level security;
alter table "public"."notes" force row level security;
create policy levee_scope on "public"."notes"
  using (public.levee_platform() or "tenant" = nullif(public.levee_scope(), '')::text)
  with check (public.levee_platform() or "tenant" = nullif(public.levee_scope(), '')::text);
do $levee$
declare runtime text;
begin
  if to_regprocedure('public.levee_runtime()') is null then return; end if;
  runtime := public.levee_runtime();
  execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = '"public"."notes"'::regclass), runtime);
  execute format('grant select, insert, update, delete on %s to %I', '"public"."notes"'::regclass, runtime);
  perform public.levee_runtime_sequences('"public"."notes"'::regclass);
end $levee$;

-- dotnet levee db isolate legacy_guids tenant --type uuid
alter table "public"."legacy_guids" enable row level security;
alter table "public"."legacy_guids" force row level security;
create policy levee_scope on "public"."legacy_guids"
  using (public.levee_platform() or "tenant" = nullif(public.levee_scope(), '')::uuid)
  with check (public.levee_platform() or "tenant" = nullif(public.levee_scope(), '')::uuid);
do $levee$
declare runtime text;
begin
  if to_regprocedure('public.levee_runtime()') is null then return; end if;
  runtime := public.levee_runtime();
  execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = '"public"."legacy_guids"'::regclass), runtime);
  execute format('grant select, insert, update, delete on %s to %I', '"public"."legacy_guids"'::regclass, runtime);
  perform public.levee_runtime_sequences('"public"."legacy_guids"'::regclass);
end $levee$;

-- dotnet levee db isolate legacy_numbers workspace --partition --type integer
alter table "public"."legacy_numbers" enable row level security;
alter table "public"."legacy_numbers" force row level security;
create policy levee_scope on "public"."legacy_numbers"
  using (public.levee_platform() or "workspace" = nullif(split_part(public.levee_scope(), ':', 1), '')::integer)
  with check (public.levee_platform() or "workspace" = nullif(split_part(public.levee_scope(), ':', 1), '')::integer);
do $levee$
declare runtime text;
begin
  if to_regprocedure('public.levee_runtime()') is null then return; end if;
  runtime := public.levee_runtime();
  execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = '"public"."legacy_numbers"'::regclass), runtime);
  execute format('grant select, insert, update, delete on %s to %I', '"public"."legacy_numbers"'::regclass, runtime);
  perform public.levee_runtime_sequences('"public"."legacy_numbers"'::regclass);
end $levee$;

-- dotnet levee db isolate legacy_wide workspace --type bigint
alter table "public"."legacy_wide" enable row level security;
alter table "public"."legacy_wide" force row level security;
create policy levee_scope on "public"."legacy_wide"
  using (public.levee_platform() or "workspace" = nullif(public.levee_scope(), '')::bigint)
  with check (public.levee_platform() or "workspace" = nullif(public.levee_scope(), '')::bigint);
do $levee$
declare runtime text;
begin
  if to_regprocedure('public.levee_runtime()') is null then return; end if;
  runtime := public.levee_runtime();
  execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = '"public"."legacy_wide"'::regclass), runtime);
  execute format('grant select, insert, update, delete on %s to %I', '"public"."legacy_wide"'::regclass, runtime);
  perform public.levee_runtime_sequences('"public"."legacy_wide"'::regclass);
end $levee$;

-- dotnet levee db isolate legacy_plans workspace --partition --read-only --type varchar
do $levee$
declare v_table regclass := '"public"."legacy_plans"'::regclass;
declare v_other text;
begin
  -- A schema from before 0.12.0 founds a partition without looking at these rows, so one the platform seeded reads as
  -- untaken; levee_quota_take_across is what the same upgrade adds.
  if to_regprocedure('public.levee_partition_written(text)') is not null
    and to_regprocedure('public.levee_quota_take_across(text, text, integer, integer)') is null then
    raise exception 'Levee''s schema predates a partition''s read-only rows'
      using hint = 'Fix: run LeveeSchema.Upgrade (UpgradeLeveeSchema in a migration) as the owner first.';
  end if;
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
    raise exception '% has policies of its own (%), and Postgres admits a row any one of them admits', v_table, v_other
      using hint = 'Fix: drop them: a partition''s read-only rows are only as held as the loosest policy on them.';
  end if;
end $levee$;
alter table "public"."legacy_plans" enable row level security;
alter table "public"."legacy_plans" force row level security;
create policy levee_partition_read on "public"."legacy_plans" for select
  using (public.levee_platform() or "workspace" = nullif(split_part(public.levee_scope(), ':', 1), '')::varchar);
create policy levee_partition_write on "public"."legacy_plans" for all
  using (public.levee_platform()) with check (public.levee_platform());
do $levee$
declare runtime text;
begin
  if to_regprocedure('public.levee_runtime()') is null then return; end if;
  runtime := public.levee_runtime();
  execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = '"public"."legacy_plans"'::regclass), runtime);
  execute format('grant select, insert, update, delete on %s to %I', '"public"."legacy_plans"'::regclass, runtime);
  perform public.levee_runtime_sequences('"public"."legacy_plans"'::regclass);
end $levee$;
do $levee$
begin
  if to_regprocedure('public.levee_read_generation_count(text)') is not null then
    perform public.levee_read_generation_count('');
  end if;
end $levee$;

-- dotnet levee db isolate legacy_org_members org --parent --type uuid
do $levee$
declare v_table regclass := '"public"."legacy_org_members"'::regclass;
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
  execute format('drop policy if exists levee_scope on %s', v_table);
  execute format('drop policy if exists levee_shared_read on %s', v_table);
  execute format('drop policy if exists levee_shared_write on %s', v_table);
  execute format('drop policy if exists levee_parent_read on %s', v_table);
  execute format('drop policy if exists levee_parent_write on %s', v_table);
  execute format('drop policy if exists levee_partition_read on %s', v_table);
  execute format('drop policy if exists levee_partition_write on %s', v_table);
  select string_agg(p.polname, ', ') into v_other from pg_catalog.pg_policy p where p.polrelid = v_table;
  if v_other is not null then
    raise exception '% has policies of its own (%), and Postgres admits a row any one of them admits', v_table, v_other
      using hint = 'Fix: drop them, or keep the table''s policies by hand: a parent''s rows are only as held as its loosest policy.';
  end if;
end $levee$;
alter table "public"."legacy_org_members" enable row level security;
alter table "public"."legacy_org_members" force row level security;
create policy levee_parent_read on "public"."legacy_org_members" for select
  using (public.levee_platform() or "org" = nullif((select public.levee_parent()), '')::uuid);
create policy levee_parent_write on "public"."legacy_org_members" for all
  using (public.levee_platform()) with check (public.levee_platform());
do $levee$
declare runtime text;
begin
  if to_regprocedure('public.levee_runtime()') is null then return; end if;
  runtime := public.levee_runtime();
  execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = '"public"."legacy_org_members"'::regclass), runtime);
  execute format('grant select, insert, update, delete on %s to %I', '"public"."legacy_org_members"'::regclass, runtime);
  perform public.levee_runtime_sequences('"public"."legacy_org_members"'::regclass);
end $levee$;
do $levee$
begin
  -- A read kept while the table was every scope's is kept no more.
  if to_regprocedure('public.levee_read_generation_count(text)') is not null then
    perform public.levee_read_generation_count('');
  end if;
end $levee$;

-- dotnet levee db isolate legacy_amounts account --type numeric
alter table "public"."legacy_amounts" enable row level security;
alter table "public"."legacy_amounts" force row level security;
create policy levee_scope on "public"."legacy_amounts"
  using (public.levee_platform() or "account" = nullif(public.levee_scope(), '')::numeric)
  with check (public.levee_platform() or "account" = nullif(public.levee_scope(), '')::numeric);
do $levee$
declare runtime text;
begin
  if to_regprocedure('public.levee_runtime()') is null then return; end if;
  runtime := public.levee_runtime();
  execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = '"public"."legacy_amounts"'::regclass), runtime);
  execute format('grant select, insert, update, delete on %s to %I', '"public"."legacy_amounts"'::regclass, runtime);
  perform public.levee_runtime_sequences('"public"."legacy_amounts"'::regclass);
end $levee$;
