do $levee_modules$
begin
  perform pg_advisory_xact_lock(hashtextextended('levee_credential_leads', 0));
  perform pg_advisory_xact_lock(5504936297393647460);
  if to_regclass('public.levee_module') is null or to_regclass('public.levee_module_table') is null then
    raise exception 'Levee''s schema in public records no modules (an installation from before 0.17.0, or none)'
      using hint = 'Fix: as the owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration) before Levee''s modules.';
  end if;
    if exists (select from public.levee_module where name = 'inbound' and version > 1) then
      raise exception 'Levee''s module inbound in public is from a newer release than this one (its schema version %, this package''s 1)',
          (select version from public.levee_module where name = 'inbound')
        using hint = 'Fix: run the owner''s deploy step of the release the newer Hosts run, never an older one''s.';
    end if;
create table if not exists public.levee_inbound (
  id uuid primary key,
  source text not null,
  namespace text not null,
  key_kind text not null check (key_kind in ('vendor', 'body_hash')),
  event_key text not null,
  connection text not null,
  subject text not null,
  bound_scope text,
  bound_parent text,
  payload text,
  state text not null default 'pending' check (state in ('pending', 'processed', 'failed', 'refused', 'rejected')),
  code text,
  reason text,
  job_table regclass,
  job_id bigint,
  attempts integer not null default 0,
  max_attempts integer not null check (max_attempts > 0),
  last_attempted_at timestamptz,
  received_at timestamptz not null default clock_timestamp(),
  last_received_at timestamptz not null default clock_timestamp(),
  settled_at timestamptz,
  unique (source, namespace, key_kind, event_key),
  constraint levee_inbound_binding check (bound_scope is null or bound_parent is null)
);
-- Before 0.0.1-alpha.6.9 a delivery was bound to a scope or a parent, never neither: that check, found by its exact
-- definition whatever it's named (the new one's name included), gives way to one that admits the platform's.
do $levee$
declare r record;
begin
  for r in select c.conname from pg_constraint c
      where c.conrelid = 'public.levee_inbound'::regclass and c.contype = 'c'
        and pg_get_constraintdef(c.oid) = 'CHECK (((bound_scope IS NULL) <> (bound_parent IS NULL)))' loop
    execute format('alter table public.levee_inbound drop constraint %I', r.conname);
  end loop;
  if not exists (select 1 from pg_constraint c where c.conrelid = 'public.levee_inbound'::regclass and c.conname = 'levee_inbound_binding') then
    alter table public.levee_inbound add constraint levee_inbound_binding check (bound_scope is null or bound_parent is null);
  end if;
end $levee$;
-- The way each came in (0.9.0): a webhook's, or a poll's or a held socket's (0.11.0), whose processing needs its root
-- and where but no key. 0.9.0's check, found by its exact definition whatever it's named, gives way to one with the socket.
alter table public.levee_inbound add column if not exists via text not null default 'webhook';
do $levee$
declare r record;
declare v_quote text := current_setting('quote_all_identifiers');
begin
  -- Deparsed as the definition was printed: quoting every identifier would miss it.
  perform set_config('quote_all_identifiers', 'off', true);
  for r in select c.conname from pg_constraint c
      where c.conrelid = 'public.levee_inbound'::regclass and c.contype = 'c'
        and pg_get_constraintdef(c.oid) = 'CHECK ((via = ANY (ARRAY[''webhook''::text, ''poll''::text])))' loop
    execute format('alter table public.levee_inbound drop constraint %I', r.conname);
  end loop;
  perform set_config('quote_all_identifiers', v_quote, true);
  if not exists (select 1 from pg_constraint c where c.conrelid = 'public.levee_inbound'::regclass and c.conname = 'levee_inbound_via') then
    alter table public.levee_inbound add constraint levee_inbound_via check (via in ('webhook', 'poll', 'socket'));
  end if;
end $levee$;
-- How many times a later copy took the place of the delivery after its record didn't read (0.9.0).
alter table public.levee_inbound add column if not exists reopened integer not null default 0;
-- The partition it's bound to, any of its scopes (0.10.0): a root its table isolates by partition. Bound so, it's
-- bound to nothing else; one kept before is bound to its partition's own key, and stays so.
alter table public.levee_inbound add column if not exists bound_partition text;
do $levee$
begin
  if not exists (select 1 from pg_constraint c where c.conrelid = 'public.levee_inbound'::regclass and c.conname = 'levee_inbound_partition') then
    alter table public.levee_inbound add constraint levee_inbound_partition
      check (bound_partition is null or (bound_scope is null and bound_parent is null));
  end if;
end $levee$;
-- The one partition a platform's delivery was handed to (0.10.0), recorded once by its hook's handoff: every attempt
-- after, and a replay, writes there or nowhere. Only a platform's delivery is handed one.
alter table public.levee_inbound add column if not exists handed_to text;
do $levee$
begin
  if not exists (select 1 from pg_constraint c where c.conrelid = 'public.levee_inbound'::regclass and c.conname = 'levee_inbound_handed') then
    alter table public.levee_inbound add constraint levee_inbound_handed
      check (handed_to is null or (bound_scope is null and bound_parent is null and bound_partition is null));
  end if;
end $levee$;
create index if not exists levee_inbound_job on public.levee_inbound (job_table, job_id) where job_id is not null;
create index if not exists levee_inbound_pending on public.levee_inbound (source) where state = 'pending';
create table if not exists public.levee_inbound_decision (
  receipt uuid not null references public.levee_inbound (id) on delete cascade,
  step text not null,
  result text not null,
  at timestamptz not null default clock_timestamp(),
  primary key (receipt, step)
);
-- Each polled connection's cursor (0.9.0), by its source and its owner's namespace, so a root reassigned starts fresh: where
-- its last page ended, the lease a poll holds it by, and how long it backs off after a refusal.
create table if not exists public.levee_inbound_cursor (
  source text not null,
  namespace text not null,
  connection text not null,
  cursor text,
  claim uuid,
  claimed_until timestamptz,
  failures integer not null default 0,
  next_at timestamptz,
  at timestamptz not null default clock_timestamp(),
  child text not null default '',
  primary key (source, namespace, child)
);
-- A cursor per child of a connection (0.12.0), empty for the connection polled whole: a cursor kept before is the
-- connection's whole, and its key gains the child.
alter table public.levee_inbound_cursor add column if not exists child text not null default '';
do $levee$
declare r record;
begin
  for r in select c.conname from pg_constraint c where c.conrelid = 'public.levee_inbound_cursor'::regclass and c.contype = 'p'
      and cardinality(c.conkey) = 2 loop
    execute format('alter table public.levee_inbound_cursor drop constraint %I', r.conname);
    alter table public.levee_inbound_cursor add primary key (source, namespace, child);
  end loop;
end $levee$;
-- Each held socket's claim (0.11.0), by its source and its owner's namespace: the token its holder accepts under, until
-- when, and the cursor its envelopes committed. Apart from a poll's: a source held open may be polled as a backstop.
create table if not exists public.levee_inbound_socket (
  source text not null,
  namespace text not null,
  connection text not null,
  claim uuid,
  claimed_until timestamptz,
  taken_at timestamptz,
  held_until timestamptz,
  cursor text,
  at timestamptz not null default clock_timestamp(),
  primary key (source, namespace)
);
-- The end of its holder's term, past which no lease is kept live: added for an install of its first shape, whose live
-- claim then ends at its lease, its cursor kept for the next holder.
alter table public.levee_inbound_socket add column if not exists held_until timestamptz;
update public.levee_inbound_socket set held_until = claimed_until where held_until is null and claim is not null;
-- Each transaction a platform's delivery wrote in at the platform's level (0.10.0), kept as long as the delivery, so it's
-- never handed to a partition after. One kept before 0.10.0 left no such trace (a replay resets its attempts, not its
-- committed steps), so every one is taken to have written so.
do $levee$
begin
  if to_regclass('public.levee_inbound_platform_write') is null then
    create table public.levee_inbound_platform_write (
      receipt uuid not null references public.levee_inbound (id) on delete cascade,
      tx bigint not null,
      primary key (receipt, tx)
    );
    insert into public.levee_inbound_platform_write (receipt, tx)
      select i.id, 0 from public.levee_inbound i
        where i.bound_scope is null and i.bound_parent is null and i.bound_partition is null;
  end if;
end $levee$;
-- No policy and no grant: the runtime role reaches them through the functions below alone; their owner reads them whole.
alter table public.levee_inbound_platform_write enable row level security;
revoke all on table public.levee_inbound_platform_write from public;
alter table public.levee_inbound enable row level security;
alter table public.levee_inbound_decision enable row level security;
alter table public.levee_inbound_cursor enable row level security;
alter table public.levee_inbound_socket enable row level security;
revoke all on table public.levee_inbound from public;
revoke all on table public.levee_inbound_decision from public;
revoke all on table public.levee_inbound_cursor from public;
revoke all on table public.levee_inbound_socket from public;

-- The transaction as Levee marked it: its own bookkeeping of deliveries. A platform operation's SQL is no part of it.
create or replace function public.levee_inbound_guard() returns void
  language plpgsql stable set search_path = public, pg_temp
  as $$
  begin
    if coalesce(current_setting('levee.inbound', true), '') <> 'levee' then
      raise exception 'A vendor''s deliveries are written and read by Levee alone' using errcode = '42501';
    end if;
  end $$;
-- A processing job for p_receipt, inserted as the owner: the one way a job of this kind is made.
create or replace function public.levee_inbound_enqueue(p_jobs regclass, p_receipt uuid, p_queue text, p_max_attempts integer)
  returns bigint language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_job bigint;
  begin
    perform public.levee_job_end_hold_of(p_jobs);
    execute format('insert into %s (kind, args, queue, max_attempts) values ($1, $2, $3, $4) returning id', p_jobs)
      into v_job using 'levee_inbound', jsonb_build_object('receipt', p_receipt), p_queue, least(p_max_attempts + 3, 32767)::smallint;
    update public.levee_inbound set job_table = p_jobs, job_id = v_job where id = p_receipt;
    return v_job;
  end $$;
-- A delivery kept with its processing job in this transaction, a webhook's or a poll's alike; a duplicate (the same
-- key in the same namespace, whichever way either came) keeps nothing new but when it was last received, and is
-- answered as the delivery it repeats. A vendor-named delivery rejected because its record didn't read ran no hook,
-- so a later copy, verified as it arrived, takes its place and is processed afresh (0.9.0): what kept the first from
-- reading (the app's mapping, fixed since) needn't lose the event. Its row's lock decides which copy reopens it.
drop function if exists public.levee_inbound_keep(regclass, uuid, text, text, text, text, text, text, text, text, text, text, integer, text);
create or replace function public.levee_inbound_keep(p_jobs regclass, p_id uuid, p_source text, p_namespace text, p_key_kind text,
  p_key text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_payload text, p_queue text, p_max_attempts integer,
  p_via text)
  returns jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_id uuid;
  begin
    insert into public.levee_inbound (id, source, namespace, key_kind, event_key, connection, subject, bound_scope, bound_parent,
      bound_partition, payload, max_attempts, via)
      values (p_id, p_source, p_namespace, p_key_kind, p_key, p_connection, p_subject, p_scope, p_parent, p_partition, p_payload, p_max_attempts, p_via)
      on conflict (source, namespace, key_kind, event_key) do nothing
      returning id into v_id;
    if v_id is not null then
      perform public.levee_inbound_enqueue(p_jobs, v_id, p_queue, p_max_attempts);
      return jsonb_build_object('id', v_id, 'duplicate', false, 'reopened', false);
    end if;
    update public.levee_inbound i set payload = p_payload, via = p_via, connection = p_connection, subject = p_subject,
        bound_scope = p_scope, bound_parent = p_parent, bound_partition = p_partition, state = 'pending', attempts = 0, max_attempts = p_max_attempts, code = null,
        reason = null, settled_at = null, last_attempted_at = null, last_received_at = clock_timestamp(),
        reopened = i.reopened + 1
      where i.source = p_source and i.namespace = p_namespace and i.key_kind = p_key_kind and i.event_key = p_key
        and i.key_kind = 'vendor' and i.state = 'rejected'
        -- One that was handed to a partition, or wrote at the platform's level, is taken over only by a copy for the
        -- same system, bound to the platform still: any other is its duplicate, the record of where it wrote kept.
        and ((i.handed_to is null and not exists (select 1 from public.levee_inbound_platform_write w where w.receipt = i.id))
          or (p_scope is null and p_parent is null and p_partition is null and i.subject = p_subject))
      returning i.id into v_id;
    if v_id is not null then
      perform public.levee_inbound_enqueue(p_jobs, v_id, p_queue, p_max_attempts);
      return jsonb_build_object('id', v_id, 'duplicate', false, 'reopened', true);
    end if;
    update public.levee_inbound i set last_received_at = clock_timestamp()
      where i.source = p_source and i.namespace = p_namespace and i.key_kind = p_key_kind and i.event_key = p_key
      returning i.id into v_id;
    -- Swept between the insert and here: kept as new after all.
    if v_id is null then
      return public.levee_inbound_keep(p_jobs, p_id, p_source, p_namespace, p_key_kind, p_key, p_connection, p_subject, p_scope, p_parent,
        p_partition, p_payload, p_queue, p_max_attempts, p_via);
    end if;
    return jsonb_build_object('id', v_id, 'duplicate', true, 'reopened', false);
  end $$;
-- A webhook's verified delivery.
drop function if exists public.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, integer);
create or replace function public.levee_inbound_accept(p_jobs regclass, p_id uuid, p_source text, p_namespace text, p_key_kind text,
  p_key text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_payload text, p_queue text, p_max_attempts integer)
  returns jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_guard();
    return public.levee_inbound_keep(p_jobs, p_id, p_source, p_namespace, p_key_kind, p_key, p_connection, p_subject, p_scope, p_parent,
      p_partition, p_payload, p_queue, p_max_attempts, 'webhook');
  end $$;
-- A source's cursors, each its row's version, read in the snapshot its roots are listed in, for its fan-out's sweep.
create or replace function public.levee_inbound_poll_cursors(p_source text) returns setof jsonb
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_poll_guard();
    return query select jsonb_build_object('namespace', c.namespace, 'child', c.child, 'version', c.xmin::text)
      from public.levee_inbound_cursor c where c.source = p_source order by c.namespace, c.child;
  end $$;
-- A source's targets due a poll, of those its roots and their children name now (each namespace and child, empty for the
-- connection whole, with its connection and its root's name): a cursor nothing named in that snapshot (gone, left out by
-- where, reassigned, aged out), p_dead, is swept unless it changed since, so a fan-out that listed before a target was
-- made never sweeps the cursor a later one's poll made (0.11.0); one leased or backing off isn't due; each due is given
-- a poll job naming its root, namespace and child (0.12.0), inserted as the owner, unless one for the same target is
-- still to run, or running and started within p_stale (its lease): one older holds nothing, its node dead until Oxbow
-- rescues it. One fan-out of a source at a time, so two never both find a target with none. Levee's own, as the platform.
drop function if exists public.levee_inbound_poll_due(regclass, text, text, text[], text[]);
create or replace function public.levee_inbound_poll_due(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_children text[],
  p_connections text[], p_roots text[], p_dead text[], p_dead_children text[], p_dead_versions text[], p_stale interval)
  returns setof jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r record;
  declare v_queued boolean;
  begin
    perform public.levee_inbound_poll_guard();
    perform public.levee_job_end_hold_of(p_jobs);
    perform pg_advisory_xact_lock(hashtext('levee_inbound_poll_connection'), hashtext(p_source));
    delete from public.levee_inbound_cursor c using unnest(p_dead, p_dead_children, p_dead_versions) as d(namespace, child, version)
      where c.source = p_source and c.namespace = d.namespace and c.child = d.child and c.xmin::text = d.version
        and not exists (select 1 from unnest(p_namespaces, p_children) as n(namespace, child)
          where n.namespace = c.namespace and n.child = c.child);
    for r in select n.namespace, n.child, n.connection, n.root from unnest(p_namespaces, p_children, p_connections, p_roots) as n(namespace, child, connection, root)
        where not exists (select 1 from public.levee_inbound_cursor c where c.source = p_source and c.namespace = n.namespace
          and c.child = n.child and (c.claimed_until > clock_timestamp() or c.next_at > clock_timestamp()))
        order by n.namespace, n.child loop
      execute format('select true from %s where kind = $1 and args ->> ''source'' = $2 and args ->> ''connection'' = $3 '
        || 'and coalesce(args ->> ''root'', '''') = $5 and coalesce(args ->> ''child'', '''') = $6 '
        || 'and (state::text in (''available'', ''pending'', ''scheduled'', ''retryable'') '
        || 'or (state::text = ''running'' and attempted_at > clock_timestamp() - $4)) limit 1', p_jobs)
        into v_queued using 'levee_inbound_poll_connection', p_source, r.connection, p_stale, r.root, r.child;
      if v_queued is null then
        execute format('insert into %s (kind, args, queue, max_attempts) values ($1, $2, $3, 1)', p_jobs)
          using 'levee_inbound_poll_connection', jsonb_strip_nulls(jsonb_build_object('source', p_source, 'connection', r.connection,
            'root', nullif(r.root, ''), 'namespace', r.namespace, 'child', nullif(r.child, ''))), p_queue;
      end if;
      return next jsonb_build_object('namespace', r.namespace, 'child', r.child);
    end loop;
  end $$;
-- 0.11.0's fan-out, kept for a Host of 0.11.0 through a rolling upgrade: its connections each polled whole.
create or replace function public.levee_inbound_poll_due(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_connections text[],
  p_dead text[], p_dead_versions text[], p_stale interval)
  returns setof text language sql security definer set search_path = public, pg_temp
  as $$
    select d ->> 'namespace' from public.levee_inbound_poll_due(p_jobs, p_source, p_queue, p_namespaces,
      array_fill(''::text, array[cardinality(p_namespaces)]), p_connections, array_fill(''::text, array[cardinality(p_namespaces)]),
      p_dead, array_fill(''::text, array[cardinality(p_dead)]), p_dead_versions, p_stale) d
  $$;
-- A connection's lease, taken in a short transaction of its own, unless another poll holds it or it's backing off: its
-- row made as it's first polled, then skipped while another transaction holds it.
create or replace function public.levee_inbound_poll_claim(p_source text, p_namespace text, p_child text, p_connection text, p_lease interval) returns jsonb
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound_cursor;
  begin
    perform public.levee_inbound_poll_guard();
    insert into public.levee_inbound_cursor (source, namespace, child, connection) values (p_source, p_namespace, p_child, p_connection)
      on conflict do nothing;
    select * into r from public.levee_inbound_cursor c where c.source = p_source and c.namespace = p_namespace and c.child = p_child
      for update skip locked;
    if not found or r.claimed_until > clock_timestamp() or r.next_at > clock_timestamp() then
      return null;
    end if;
    update public.levee_inbound_cursor c set claim = gen_random_uuid(), claimed_until = clock_timestamp() + p_lease
      where c.source = p_source and c.namespace = p_namespace and c.child = p_child returning * into r;
    return jsonb_build_object('claim', r.claim, 'cursor', r.cursor);
  end $$;
create or replace function public.levee_inbound_poll_claim(p_source text, p_namespace text, p_connection text, p_lease interval) returns jsonb
  language sql security definer set search_path = public, pg_temp
  as $$ select public.levee_inbound_poll_claim(p_source, p_namespace, '', p_connection, p_lease) $$;
-- The cursor a claim still holds, live, as its poll started from, locked to the end of the transaction; null when it
-- isn't (lost, lapsed, or advanced by another).
drop function if exists public.levee_inbound_poll_held(text, text, uuid, text);
create or replace function public.levee_inbound_poll_held(p_source text, p_namespace text, p_child text, p_claim uuid, p_from text)
  returns public.levee_inbound_cursor language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound_cursor;
  begin
    select * into r from public.levee_inbound_cursor c where c.source = p_source and c.namespace = p_namespace and c.child = p_child
      for update;
    if not found or r.claim is distinct from p_claim or r.claimed_until <= clock_timestamp() or r.cursor is distinct from p_from then
      return null;
    end if;
    return r;
  end $$;
-- The page a claim read, each event kept as a webhook's delivery is, and the cursor advanced to p_next by compare and
-- set, in this transaction, which also holds the root: all of it, or nothing kept and the cursor where it was.
drop function if exists public.levee_inbound_poll_accept(regclass, text, text, uuid, text, text, jsonb, text, text, text, text, text, integer);
create or replace function public.levee_inbound_poll_accept(p_jobs regclass, p_source text, p_namespace text, p_child text, p_claim uuid, p_from text,
  p_next text, p_wait interval, p_events jsonb, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text,
  p_max_attempts integer)
  returns jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare e jsonb;
  declare v_kept jsonb;
  declare v_accepted integer := 0;
  declare v_duplicates integer := 0;
  declare v_reopened jsonb := '[]';
  begin
    perform public.levee_inbound_poll_guard();
    if (public.levee_inbound_poll_held(p_source, p_namespace, p_child, p_claim, p_from)).source is null then
      return jsonb_build_object('held', false, 'accepted', 0, 'duplicates', 0, 'reopened', v_reopened);
    end if;
    for e in select * from jsonb_array_elements(p_events) loop
      v_kept := public.levee_inbound_keep(p_jobs, (e ->> 'id')::uuid, p_source, p_namespace, e ->> 'kind', e ->> 'key', p_connection, p_subject,
        p_scope, p_parent, p_partition, e ->> 'payload', p_queue, p_max_attempts, 'poll');
      if (v_kept ->> 'duplicate')::boolean then
        v_duplicates := v_duplicates + 1;
      else
        v_accepted := v_accepted + 1;
      end if;
      if (v_kept ->> 'reopened')::boolean then
        v_reopened := v_reopened || to_jsonb(e ->> 'key');
      end if;
    end loop;
    update public.levee_inbound_cursor c set cursor = p_next, claim = null, claimed_until = null, failures = 0,
        next_at = clock_timestamp() + p_wait, at = clock_timestamp()
      where c.source = p_source and c.namespace = p_namespace and c.child = p_child and c.claim = p_claim;
    return jsonb_build_object('held', true, 'accepted', v_accepted, 'duplicates', v_duplicates, 'reopened', v_reopened);
  end $$;
create or replace function public.levee_inbound_poll_accept(p_jobs regclass, p_source text, p_namespace text, p_claim uuid, p_from text,
  p_next text, p_events jsonb, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text, p_max_attempts integer)
  returns jsonb language sql security definer set search_path = public, pg_temp
  as $$ select public.levee_inbound_poll_accept(p_jobs, p_source, p_namespace, '', p_claim, p_from, p_next, null, p_events, p_connection, p_subject,
    p_scope, p_parent, p_partition, p_queue, p_max_attempts) $$;
-- A refused poll's connection backed off, fenced as an accept is: twice as long after each refusal in a row, from
-- p_every to an hour (or p_every, if longer).
create or replace function public.levee_inbound_poll_refused(p_source text, p_namespace text, p_child text, p_claim uuid, p_from text, p_every interval)
  returns boolean language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound_cursor;
  begin
    perform public.levee_inbound_poll_guard();
    r := public.levee_inbound_poll_held(p_source, p_namespace, p_child, p_claim, p_from);
    if r.source is null then
      return false;
    end if;
    update public.levee_inbound_cursor c set claim = null, claimed_until = null, failures = c.failures + 1,
        next_at = clock_timestamp() + least(p_every * power(2, least(c.failures + 1, 16)), greatest(p_every, interval '1 hour')), at = clock_timestamp()
      where c.source = p_source and c.namespace = p_namespace and c.child = p_child;
    return true;
  end $$;
create or replace function public.levee_inbound_poll_refused(p_source text, p_namespace text, p_claim uuid, p_from text, p_every interval)
  returns boolean language sql security definer set search_path = public, pg_temp
  as $$ select public.levee_inbound_poll_refused(p_source, p_namespace, '', p_claim, p_from, p_every) $$;
-- A poll that ended with no page (a failure that may pass): its claim released, so the next fan-out takes it.
create or replace function public.levee_inbound_poll_release(p_source text, p_namespace text, p_child text, p_claim uuid) returns void
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_poll_guard();
    update public.levee_inbound_cursor c set claim = null, claimed_until = null
      where c.source = p_source and c.namespace = p_namespace and c.child = p_child and c.claim = p_claim;
  end $$;
create or replace function public.levee_inbound_poll_release(p_source text, p_namespace text, p_claim uuid) returns void
  language sql security definer set search_path = public, pg_temp
  as $$ select public.levee_inbound_poll_release(p_source, p_namespace, '', p_claim) $$;
-- A poll's bookkeeping: Levee's own transaction, as the platform.
create or replace function public.levee_inbound_poll_guard() returns void
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_guard();
    if not public.levee_platform() then
      raise exception 'A vendor''s polls are kept by Levee alone' using errcode = '42501';
    end if;
  end $$;
-- A held socket's bookkeeping: Levee's own transaction, as the platform.
create or replace function public.levee_inbound_socket_guard() returns void
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_guard();
    if not public.levee_platform() then
      raise exception 'A vendor''s held sockets are kept by Levee alone' using errcode = '42501';
    end if;
  end $$;
-- A connection's socket claimed by its next holder, in the transaction that holds its root: when no one holds it (none
-- yet, released, or lapsed), or when the claim held is p_over, the one its successor was started to take over. It
-- waits on an accept in flight, so all that commits under a claim commits before the next is taken. Its term, p_term,
-- runs from once the row is held: no lease, this one or a renewal, is live past it.
drop function if exists public.levee_inbound_socket_take(text, text, text, uuid, interval);
create or replace function public.levee_inbound_socket_take(p_source text, p_namespace text, p_connection text, p_over uuid, p_lease interval,
  p_term interval)
  returns jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound_socket;
  declare v_until timestamptz;
  begin
    perform public.levee_inbound_socket_guard();
    if p_term is null or not isfinite(p_term) or p_term <= interval '0' then
      raise exception 'A held socket''s claim is taken for a term' using errcode = '22023';
    end if;
    insert into public.levee_inbound_socket (source, namespace, connection) values (p_source, p_namespace, p_connection) on conflict do nothing;
    select * into r from public.levee_inbound_socket c where c.source = p_source and c.namespace = p_namespace for update;
    if r.claim is not null and r.claimed_until > clock_timestamp() and r.claim is distinct from p_over then
      return null;
    end if;
    v_until := clock_timestamp() + p_term;
    update public.levee_inbound_socket c set connection = p_connection, claim = gen_random_uuid(),
        claimed_until = least(clock_timestamp() + p_lease, v_until), taken_at = clock_timestamp(), held_until = v_until,
        at = clock_timestamp()
      where c.source = p_source and c.namespace = p_namespace returning * into r;
    return jsonb_build_object('claim', r.claim, 'cursor', r.cursor);
  end $$;
-- The connection's row, locked to the end of the transaction, while p_claim is the one held and live; null when it
-- isn't. Judged once the lock is held, on the clock then: a wait behind a lock that changed nothing re-reads no row.
create or replace function public.levee_inbound_socket_held(p_source text, p_namespace text, p_claim uuid)
  returns public.levee_inbound_socket language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound_socket;
  begin
    select * into r from public.levee_inbound_socket c where c.source = p_source and c.namespace = p_namespace for update;
    if not found or r.claim is null or r.claim is distinct from p_claim or r.claimed_until <= clock_timestamp() then
      return null;
    end if;
    return r;
  end $$;
-- A holder's claim kept live another p_lease, while it's still the one held and live: null once it isn't.
create or replace function public.levee_inbound_socket_renew(p_source text, p_namespace text, p_claim uuid, p_lease interval)
  returns timestamptz language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_until timestamptz;
  begin
    perform public.levee_inbound_socket_guard();
    if (public.levee_inbound_socket_held(p_source, p_namespace, p_claim)).source is null then
      return null;
    end if;
    -- Capped once the row is held, on the clock then: a renewal that waited on it extends nothing past the term.
    update public.levee_inbound_socket c set claimed_until = least(clock_timestamp() + p_lease, coalesce(c.held_until, 'infinity')), at = clock_timestamp()
      where c.source = p_source and c.namespace = p_namespace
      returning c.claimed_until into v_until;
    return v_until;
  end $$;
-- An envelope the socket brought, kept as a webhook's delivery is, under the vendor's id for it, in this transaction,
-- which also holds the root: only while p_claim is the one held, live, for this connection, and, when it carries a
-- cursor, the cursor its holder last committed is the one kept; held false otherwise, before its key is looked at, so
-- a superseded holder is answered nothing it could acknowledge, its duplicate included.
create or replace function public.levee_inbound_socket_accept(p_jobs regclass, p_source text, p_namespace text, p_claim uuid, p_from text,
  p_next text, p_id uuid, p_key text, p_payload text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text,
  p_max_attempts integer)
  returns jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound_socket;
  declare v_kept jsonb;
  begin
    perform public.levee_inbound_socket_guard();
    if coalesce(p_key, '') = '' then
      raise exception 'A socket''s envelope is named by the vendor''s id for it' using errcode = '22023';
    end if;
    r := public.levee_inbound_socket_held(p_source, p_namespace, p_claim);
    if r.source is null or r.connection is distinct from p_connection or (p_next is not null and r.cursor is distinct from p_from) then
      return jsonb_build_object('held', false);
    end if;
    v_kept := public.levee_inbound_keep(p_jobs, p_id, p_source, p_namespace, 'vendor', p_key, p_connection, p_subject, p_scope, p_parent,
      p_partition, p_payload, p_queue, p_max_attempts, 'socket');
    if p_next is not null then
      update public.levee_inbound_socket c set cursor = p_next, at = clock_timestamp() where c.source = p_source and c.namespace = p_namespace;
    end if;
    return v_kept || jsonb_build_object('held', true);
  end $$;
-- A holder's end with no successor: its claim given up, so the next take needn't wait for it to lapse.
create or replace function public.levee_inbound_socket_release(p_source text, p_namespace text, p_claim uuid) returns void
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_socket_guard();
    update public.levee_inbound_socket c set claim = null, claimed_until = null, at = clock_timestamp()
      where c.source = p_source and c.namespace = p_namespace and c.claim = p_claim;
  end $$;
-- A holder's claim held for share to the end of this transaction while it's the one held and live: what its credential
-- is read under, in the connection's own transaction, so a holder superseded or lapsed opens nothing.
create or replace function public.levee_inbound_socket_fence(p_source text, p_namespace text, p_claim uuid) returns void
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound_socket;
  begin
    perform public.levee_inbound_guard();
    select * into r from public.levee_inbound_socket c where c.source = p_source and c.namespace = p_namespace for share;
    if not found or not coalesce(r.claim = p_claim and r.claimed_until > clock_timestamp(), false) then
      raise exception 'The held socket''s claim % is no longer the one held', p_claim using errcode = 'LVJ01';
    end if;
  end $$;
-- A source's held sockets due a holder, of the connections its roots name now (each namespace with its connection),
-- one supervisor of a source at a time. A row is swept only as one its listing saw no root name (p_dead, each at the
-- row version p_dead_versions it saw), unchanged since, once its claim is gone or lapsed: a live holder on a root gone is ended by its own renewal,
-- which holds the root. Each named one with no claim, a lapsed one, or one whose term ends within p_lead is given a
-- holder over that claim (null for none), inserted as the owner, unless one is still to run: a running one counts only
-- for p_stale after its attempt began, since a holder takes its claim first, so one that hasn't by then is dead.
create or replace function public.levee_inbound_socket_due(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_connections text[],
  p_dead text[], p_dead_versions text[], p_lead interval, p_stale interval)
  returns setof text language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r record;
  declare v_queued boolean;
  begin
    perform public.levee_inbound_socket_guard();
    perform public.levee_job_end_hold_of(p_jobs);
    perform pg_advisory_xact_lock(hashtext('levee_inbound_socket_hold'), hashtext(p_source));
    delete from public.levee_inbound_socket c using unnest(p_dead, p_dead_versions) as d(namespace, version)
      where c.source = p_source and c.namespace = d.namespace and c.xmin::text = d.version and not (c.namespace = any(p_namespaces))
        and (c.claim is null or c.claimed_until <= clock_timestamp());
    for r in select n.namespace, n.connection, c.claim, c.claimed_until, c.held_until
        from unnest(p_namespaces, p_connections) as n(namespace, connection)
        left join public.levee_inbound_socket c on c.source = p_source and c.namespace = n.namespace
        order by n.namespace loop
      continue when r.claim is not null and r.claimed_until > clock_timestamp() and r.held_until - p_lead > clock_timestamp();
      execute format('select true from %s where kind = $1 and args ->> ''source'' = $2 and args ->> ''connection'' = $3 '
        || 'and coalesce(args ->> ''over'', '''') = $4 '
        || 'and (state::text in (''available'', ''pending'', ''scheduled'', ''retryable'') '
        || 'or (state::text = ''running'' and attempted_at > clock_timestamp() - $5)) limit 1', p_jobs)
        into v_queued using 'levee_inbound_socket_hold', p_source, r.connection, coalesce(r.claim::text, ''), p_stale;
      if v_queued is null then
        execute format('insert into %s (kind, args, queue, max_attempts) values ($1, $2, $3, 1)', p_jobs)
          using 'levee_inbound_socket_hold', jsonb_build_object('source', p_source, 'connection', r.connection, 'over', r.claim), p_queue;
      end if;
      return next r.namespace;
    end loop;
  end $$;
-- A source's held sockets, each its claim, when it was taken and until when, for whatever starts their holders.
create or replace function public.levee_inbound_socket_holders(p_source text) returns setof jsonb
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_socket_guard();
    return query select jsonb_build_object('namespace', c.namespace, 'connection', c.connection, 'claim', c.claim, 'taken_at', c.taken_at,
        'claimed_until', c.claimed_until, 'version', c.xmin::text)
      from public.levee_inbound_socket c where c.source = p_source order by c.namespace;
  end $$;
-- The job p_job's attempt p_attempted, held for share in this transaction, as the delivery's current job; raises
-- LVJ01 when it isn't the one running.
create or replace function public.levee_inbound_attempt(p_receipt public.levee_inbound, p_jobs regclass, p_job bigint, p_attempted timestamptz)
  returns void language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_held boolean;
  begin
    if p_receipt.job_table is distinct from p_jobs or p_receipt.job_id is distinct from p_job then
      raise exception 'Job % isn''t delivery %''s job', p_job, p_receipt.id using errcode = 'LVJ01';
    end if;
    perform public.levee_job_end_hold_of(p_jobs);
    execute format('select true from %s where id = $1 and kind = $2 and state = ''running'' and attempted_at = $3 for share', p_jobs)
      into v_held using p_job, 'levee_inbound', p_attempted;
    if v_held is null then
      raise exception 'Job %''s attempt from % is no longer the one running', p_job, p_attempted using errcode = 'LVJ01';
    end if;
  end $$;
-- A write the delivery's processing sends, held in its own transaction to the job's attempt and to the binding the
-- delivery was accepted under: its subject, and its scope, a scope of its partition, a partition of its parent, or,
-- bound to the platform, as the system, no tenant's scope and no parent's level until it's handed to a partition,
-- and a scope of that partition after. A platform's write at no tenant's level holds the delivery's row for share
-- until it commits, so no handoff passes it, and leaves its mark, its transaction's own, so none follows it.
create or replace function public.levee_inbound_hold(p_receipt uuid, p_jobs regclass, p_job bigint, p_attempted timestamptz)
  returns void language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound;
  declare v_platform boolean;
  begin
    select * into r from public.levee_inbound i where i.id = p_receipt;
    if not found or r.state <> 'pending' then
      raise exception 'Delivery % isn''t pending', p_receipt using errcode = 'LVJ01';
    end if;
    v_platform := r.bound_scope is null and r.bound_parent is null and r.bound_partition is null;
    if v_platform and public.levee_scope() = '' then
      select * into r from public.levee_inbound i where i.id = p_receipt for share;
    end if;
    perform public.levee_inbound_attempt(r, p_jobs, p_job, p_attempted);
    if r.subject is distinct from current_setting('levee.subject', true)
       or (r.bound_scope is not null and r.bound_scope is distinct from public.levee_scope())
       or (r.bound_parent is not null and r.bound_parent is distinct from public.levee_parent())
       or (r.bound_partition is not null
           and (public.levee_scope() = '' or split_part(public.levee_scope(), ':', 1) <> r.bound_partition))
       or (v_platform and current_setting('levee.system', true) is distinct from 'on')
       or (v_platform and public.levee_scope() = '' and (public.levee_parent() is not null or r.handed_to is not null))
       or (v_platform and public.levee_scope() <> ''
           and (r.handed_to is null or public.levee_platform()
                or split_part(public.levee_scope(), ':', 1) <> r.handed_to)) then
      raise exception 'Delivery %''s write runs outside the binding it was accepted under', p_receipt using errcode = '42501';
    end if;
    if v_platform and public.levee_scope() = '' then
      insert into public.levee_inbound_platform_write (receipt, tx) values (r.id, txid_current()) on conflict do nothing;
    end if;
  end $$;
-- A platform's delivery handed to one partition by its job's running attempt, the first time: answered what's
-- recorded, the partition, or '' where it wrote at the platform's level already. Its row held for update, so a
-- platform write in flight commits first.
create or replace function public.levee_inbound_hand(p_receipt uuid, p_jobs regclass, p_job bigint, p_attempted timestamptz, p_partition text)
  returns text language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound;
  begin
    perform public.levee_inbound_guard();
    if coalesce(p_partition, '') = '' or strpos(p_partition, ':') > 0 then
      raise exception 'A delivery is handed a partition, not %', coalesce(p_partition, 'null') using errcode = '22023';
    end if;
    select * into r from public.levee_inbound i where i.id = p_receipt for update;
    if not found or r.state <> 'pending' then
      raise exception 'Delivery % isn''t pending', p_receipt using errcode = 'LVJ01';
    end if;
    perform public.levee_inbound_attempt(r, p_jobs, p_job, p_attempted);
    if r.bound_scope is not null or r.bound_parent is not null or r.bound_partition is not null then
      raise exception 'Delivery % isn''t the platform''s: only a platform''s delivery is handed a partition', p_receipt using errcode = '42501';
    end if;
    if r.handed_to is not null then
      return r.handed_to;
    end if;
    if exists (select 1 from public.levee_inbound_platform_write w where w.receipt = r.id) then
      return '';
    end if;
    update public.levee_inbound i set handed_to = p_partition where i.id = r.id;
    return p_partition;
  end $$;
-- The delivery its job's attempt processes, as the attempt begins: counted once per attempt, whatever loads it.
create or replace function public.levee_inbound_load(p_jobs regclass, p_job bigint, p_attempted timestamptz)
  returns jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound;
  begin
    perform public.levee_inbound_guard();
    select * into r from public.levee_inbound i where i.job_table = p_jobs and i.job_id = p_job for update;
    if not found then
      return null;
    end if;
    perform public.levee_inbound_attempt(r, p_jobs, p_job, p_attempted);
    if r.state = 'pending' and r.last_attempted_at is distinct from p_attempted then
      update public.levee_inbound i set attempts = i.attempts + 1, last_attempted_at = p_attempted where i.id = r.id
        returning * into r;
    end if;
    return to_jsonb(r);
  end $$;
-- What a step read and decided on, recorded once: the first recorded is every rerun's.
create or replace function public.levee_inbound_decide(p_receipt uuid, p_step text, p_result text)
  returns text language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_guard();
    insert into public.levee_inbound_decision (receipt, step, result)
      select p_receipt, p_step, p_result where exists (select 1 from public.levee_inbound i where i.id = p_receipt and i.state = 'pending')
      on conflict do nothing;
    return (select d.result from public.levee_inbound_decision d where d.receipt = p_receipt and d.step = p_step);
  end $$;
create or replace function public.levee_inbound_decision(p_receipt uuid, p_step text)
  returns text language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_guard();
    return (select d.result from public.levee_inbound_decision d where d.receipt = p_receipt and d.step = p_step);
  end $$;
-- How the delivery ended, by the attempt still running, under its lock: processed drops its payload and what it
-- decided; any other end keeps them until the replay window passes.
create or replace function public.levee_inbound_settle(p_jobs regclass, p_job bigint, p_attempted timestamptz, p_state text, p_code text,
  p_reason text) returns void language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound;
  begin
    perform public.levee_inbound_guard();
    if p_state not in ('processed', 'failed', 'refused', 'rejected') then
      raise exception 'A delivery doesn''t end %', p_state;
    end if;
    select * into r from public.levee_inbound i where i.job_table = p_jobs and i.job_id = p_job for update;
    if not found or r.state <> 'pending' then
      raise exception 'Job %''s delivery isn''t pending', p_job using errcode = 'LVJ01';
    end if;
    perform public.levee_inbound_attempt(r, p_jobs, p_job, p_attempted);
    update public.levee_inbound i set state = p_state, code = p_code, reason = p_reason, settled_at = clock_timestamp(),
        payload = case when p_state = 'processed' then null else i.payload end
      where i.id = r.id;
    if p_state = 'processed' then
      delete from public.levee_inbound_decision d where d.receipt = r.id;
    end if;
  end $$;
-- Pending deliveries no run of their job will process: its row gone, or final. Levee's own, as the platform.
drop function if exists public.levee_inbound_stranded(regclass);
create or replace function public.levee_inbound_stranded(p_jobs regclass, p_source text) returns setof uuid
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_guard();
    if not public.levee_platform() then
      raise exception 'A vendor''s stranded deliveries are read by Levee alone' using errcode = '42501';
    end if;
    perform public.levee_job_end_hold_of(p_jobs);
    return query execute format('select i.id from public.levee_inbound i where i.state = ''pending'' and i.job_table = $1 and i.source = $2 '
      || 'and not exists (select 1 from %s j where j.id = i.job_id and j.state::text not in (''completed'', ''cancelled'', ''discarded'')) '
      || 'order by i.received_at, i.id', p_jobs) using p_jobs, p_source;
  end $$;
-- A stranded delivery given a job again while it has attempts left, its count carried; failed once they're spent.
create or replace function public.levee_inbound_requeue(p_receipt uuid, p_jobs regclass, p_queue text) returns text
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound;
  declare v_live boolean;
  begin
    perform public.levee_inbound_guard();
    if not public.levee_platform() then
      raise exception 'A vendor''s deliveries are requeued by Levee alone' using errcode = '42501';
    end if;
    select * into r from public.levee_inbound i where i.id = p_receipt and i.state = 'pending' for update;
    if not found then
      return 'settled';
    end if;
    perform public.levee_job_end_hold_of(p_jobs);
    execute format('select true from %s j where j.id = $1 and j.state::text not in (''completed'', ''cancelled'', ''discarded'')', p_jobs)
      into v_live using r.job_id;
    if r.job_table = p_jobs and v_live then
      return 'live';
    end if;
    if r.attempts >= r.max_attempts then
      update public.levee_inbound i set state = 'failed', code = 'inbound.attempts_spent', settled_at = clock_timestamp() where i.id = r.id;
      return 'failed';
    end if;
    perform public.levee_inbound_enqueue(p_jobs, r.id, p_queue, r.max_attempts - r.attempts);
    return 'requeued';
  end $$;
-- A source's settled deliveries swept: a failed one's payload and decisions once its replay window passes, every
-- settled one's row once its retention passes, and the keys its writes were kept under once nothing replays them.
create or replace function public.levee_inbound_sweep(p_source text, p_retain interval, p_replay interval) returns void
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_guard();
    if not public.levee_platform() then
      raise exception 'A vendor''s deliveries are swept by Levee alone' using errcode = '42501';
    end if;
    update public.levee_inbound i set payload = null
      where i.source = p_source and i.state <> 'pending' and i.payload is not null and i.settled_at <= clock_timestamp() - p_replay;
    delete from public.levee_inbound_decision d using public.levee_inbound i
      where d.receipt = i.id and i.source = p_source and i.state <> 'pending' and i.payload is null;
    delete from public.levee_idempotency k using public.levee_inbound i
      where i.source = p_source and i.state <> 'pending' and i.payload is null
        and starts_with(k.key, 'inbound' || chr(31) || i.id::text || chr(31));
    delete from public.levee_inbound i
      where i.source = p_source and i.state <> 'pending' and i.payload is null and i.last_received_at <= clock_timestamp() - p_retain;
  end $$;
-- Whether the transaction may see a delivery: the platform; the delivery's scope, or a scope of its partition; or, at
-- its parent's level, its parent's.
create or replace function public.levee_inbound_visible(r public.levee_inbound) returns boolean
  language sql stable security definer set search_path = public, pg_temp
  as $$ select public.levee_platform()
           or (r.bound_scope is not null and r.bound_scope = public.levee_scope())
           or (r.bound_partition is not null and public.levee_scope() <> ''
               and r.bound_partition = split_part(public.levee_scope(), ':', 1))
           or (r.bound_parent is not null and public.levee_parent_level() and r.bound_parent = public.levee_parent()) $$;
-- A source's deliveries the transaction may see, received since p_since, oldest first; never a payload.
create or replace function public.levee_inbound_list(p_source text, p_since timestamptz, p_take integer) returns setof jsonb
  language sql stable security definer set search_path = public, pg_temp
  as $$ select to_jsonb(r) - 'payload' || jsonb_build_object('replayable', r.state not in ('pending', 'processed') and r.payload is not null)
        from public.levee_inbound r
        where r.source = p_source and r.last_received_at >= p_since and public.levee_inbound_visible(r)
        order by r.received_at, r.id
        limit greatest(p_take, 0) $$;
-- A delivery that didn't process, processed again: a new budget of attempts, what its writes committed and what it
-- decided kept, so it resumes where it was. Only in its own scope or a scope of its partition, or by the platform (a
-- parent's delivery, since a parent's level writes nothing); its queue the source's, from p_queues.
create or replace function public.levee_inbound_replay(p_receipt uuid, p_jobs regclass, p_queues jsonb) returns text
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound;
  begin
    -- Held to the caller before anything is locked: another scope's delivery is neither seen nor held up.
    select * into r from public.levee_inbound i
      where i.id = p_receipt and (public.levee_platform() or (i.bound_scope is not null and i.bound_scope = public.levee_scope())
        or (i.bound_partition is not null and public.levee_scope() <> ''
            and i.bound_partition = split_part(public.levee_scope(), ':', 1)))
      for update;
    if not found then
      return 'not_found';
    end if;
    if r.state = 'pending' then
      return 'unfinished';
    end if;
    if r.state = 'processed' then
      return 'processed';
    end if;
    if r.payload is null then
      return 'expired';
    end if;
    update public.levee_inbound i set state = 'pending', attempts = 0, code = null, reason = null, settled_at = null, last_attempted_at = null
      where i.id = r.id;
    perform public.levee_inbound_enqueue(p_jobs, r.id, coalesce(p_queues ->> r.source, 'default'), r.max_attempts);
    return 'replayed';
  end $$;
revoke all on function public.levee_inbound_guard() from public;
revoke all on function public.levee_inbound_enqueue(regclass, uuid, text, integer) from public;
revoke all on function public.levee_inbound_attempt(public.levee_inbound, regclass, bigint, timestamptz) from public;
revoke all on function public.levee_inbound_visible(public.levee_inbound) from public;
revoke all on function public.levee_inbound_keep(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer, text) from public;
revoke all on function public.levee_inbound_poll_held(text, text, text, uuid, text) from public;
revoke all on function public.levee_inbound_poll_guard() from public;
revoke all on function public.levee_inbound_socket_guard() from public;
revoke all on function public.levee_inbound_socket_held(text, text, uuid) from public;
revoke all on function public.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer) from public;
revoke all on function public.levee_inbound_hold(uuid, regclass, bigint, timestamptz) from public;
revoke all on function public.levee_inbound_load(regclass, bigint, timestamptz) from public;
revoke all on function public.levee_inbound_decide(uuid, text, text) from public;
revoke all on function public.levee_inbound_decision(uuid, text) from public;
revoke all on function public.levee_inbound_hand(uuid, regclass, bigint, timestamptz, text) from public;
revoke all on function public.levee_inbound_settle(regclass, bigint, timestamptz, text, text, text) from public;
revoke all on function public.levee_inbound_stranded(regclass, text) from public;
revoke all on function public.levee_inbound_requeue(uuid, regclass, text) from public;
revoke all on function public.levee_inbound_sweep(text, interval, interval) from public;
revoke all on function public.levee_inbound_list(text, timestamptz, integer) from public;
revoke all on function public.levee_inbound_replay(uuid, regclass, jsonb) from public;
revoke all on function public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], text[], text[], text[], interval) from public;
revoke all on function public.levee_inbound_poll_cursors(text) from public;
revoke all on function public.levee_inbound_poll_claim(text, text, text, text, interval) from public;
revoke all on function public.levee_inbound_poll_accept(regclass, text, text, text, uuid, text, text, interval, jsonb, text, text, text, text, text, text, integer) from public;
revoke all on function public.levee_inbound_poll_refused(text, text, text, uuid, text, interval) from public;
revoke all on function public.levee_inbound_poll_release(text, text, text, uuid) from public;
revoke all on function public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], interval) from public;
revoke all on function public.levee_inbound_poll_claim(text, text, text, interval) from public;
revoke all on function public.levee_inbound_poll_accept(regclass, text, text, uuid, text, text, jsonb, text, text, text, text, text, text, integer) from public;
revoke all on function public.levee_inbound_poll_refused(text, text, uuid, text, interval) from public;
revoke all on function public.levee_inbound_poll_release(text, text, uuid) from public;
revoke all on function public.levee_inbound_socket_take(text, text, text, uuid, interval, interval) from public;
revoke all on function public.levee_inbound_socket_renew(text, text, uuid, interval) from public;
revoke all on function public.levee_inbound_socket_accept(regclass, text, text, uuid, text, text, uuid, text, text, text, text, text, text, text, text, integer) from public;
revoke all on function public.levee_inbound_socket_release(text, text, uuid) from public;
revoke all on function public.levee_inbound_socket_holders(text) from public;
revoke all on function public.levee_inbound_socket_fence(text, text, uuid) from public;
revoke all on function public.levee_inbound_socket_due(regclass, text, text, text[], text[], text[], text[], interval, interval) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer), public.levee_inbound_hold(uuid, regclass, bigint, timestamptz), public.levee_inbound_load(regclass, bigint, timestamptz), public.levee_inbound_decide(uuid, text, text), public.levee_inbound_decision(uuid, text), public.levee_inbound_hand(uuid, regclass, bigint, timestamptz, text), public.levee_inbound_settle(regclass, bigint, timestamptz, text, text, text), public.levee_inbound_stranded(regclass, text), public.levee_inbound_requeue(uuid, regclass, text), public.levee_inbound_sweep(text, interval, interval), public.levee_inbound_list(text, timestamptz, integer), public.levee_inbound_replay(uuid, regclass, jsonb), public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], text[], text[], text[], interval), public.levee_inbound_poll_cursors(text), public.levee_inbound_poll_claim(text, text, text, text, interval), public.levee_inbound_poll_accept(regclass, text, text, text, uuid, text, text, interval, jsonb, text, text, text, text, text, text, integer), public.levee_inbound_poll_refused(text, text, text, uuid, text, interval), public.levee_inbound_poll_release(text, text, text, uuid), public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], interval), public.levee_inbound_poll_claim(text, text, text, interval), public.levee_inbound_poll_accept(regclass, text, text, uuid, text, text, jsonb, text, text, text, text, text, text, integer), public.levee_inbound_poll_refused(text, text, uuid, text, interval), public.levee_inbound_poll_release(text, text, uuid), public.levee_inbound_socket_take(text, text, text, uuid, interval, interval), public.levee_inbound_socket_renew(text, text, uuid, interval), public.levee_inbound_socket_accept(regclass, text, text, uuid, text, text, uuid, text, text, text, text, text, text, text, text, integer), public.levee_inbound_socket_release(text, text, uuid), public.levee_inbound_socket_holders(text), public.levee_inbound_socket_fence(text, text, uuid), public.levee_inbound_socket_due(regclass, text, text, text[], text[], text[], text[], interval, interval) to %I', public.levee_runtime());
  end if;
end $levee$;
insert into public.levee_module (name, version) values ('inbound', 1)
  on conflict (name) do update set version = excluded.version, installed_at = now();
delete from public.levee_module_function where module = 'inbound';
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer)');
revoke all on function public.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_hold(uuid, regclass, bigint, timestamptz)');
revoke all on function public.levee_inbound_hold(uuid, regclass, bigint, timestamptz) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_load(regclass, bigint, timestamptz)');
revoke all on function public.levee_inbound_load(regclass, bigint, timestamptz) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_decide(uuid, text, text)');
revoke all on function public.levee_inbound_decide(uuid, text, text) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_decision(uuid, text)');
revoke all on function public.levee_inbound_decision(uuid, text) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_hand(uuid, regclass, bigint, timestamptz, text)');
revoke all on function public.levee_inbound_hand(uuid, regclass, bigint, timestamptz, text) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_settle(regclass, bigint, timestamptz, text, text, text)');
revoke all on function public.levee_inbound_settle(regclass, bigint, timestamptz, text, text, text) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_stranded(regclass, text)');
revoke all on function public.levee_inbound_stranded(regclass, text) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_requeue(uuid, regclass, text)');
revoke all on function public.levee_inbound_requeue(uuid, regclass, text) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_sweep(text, interval, interval)');
revoke all on function public.levee_inbound_sweep(text, interval, interval) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_list(text, timestamptz, integer)');
revoke all on function public.levee_inbound_list(text, timestamptz, integer) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_replay(uuid, regclass, jsonb)');
revoke all on function public.levee_inbound_replay(uuid, regclass, jsonb) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], text[], text[], text[], interval)');
revoke all on function public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], text[], text[], text[], interval) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_cursors(text)');
revoke all on function public.levee_inbound_poll_cursors(text) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_claim(text, text, text, text, interval)');
revoke all on function public.levee_inbound_poll_claim(text, text, text, text, interval) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_accept(regclass, text, text, text, uuid, text, text, interval, jsonb, text, text, text, text, text, text, integer)');
revoke all on function public.levee_inbound_poll_accept(regclass, text, text, text, uuid, text, text, interval, jsonb, text, text, text, text, text, text, integer) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_refused(text, text, text, uuid, text, interval)');
revoke all on function public.levee_inbound_poll_refused(text, text, text, uuid, text, interval) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_release(text, text, text, uuid)');
revoke all on function public.levee_inbound_poll_release(text, text, text, uuid) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], interval)');
revoke all on function public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], interval) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_claim(text, text, text, interval)');
revoke all on function public.levee_inbound_poll_claim(text, text, text, interval) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_accept(regclass, text, text, uuid, text, text, jsonb, text, text, text, text, text, text, integer)');
revoke all on function public.levee_inbound_poll_accept(regclass, text, text, uuid, text, text, jsonb, text, text, text, text, text, text, integer) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_refused(text, text, uuid, text, interval)');
revoke all on function public.levee_inbound_poll_refused(text, text, uuid, text, interval) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_release(text, text, uuid)');
revoke all on function public.levee_inbound_poll_release(text, text, uuid) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_socket_take(text, text, text, uuid, interval, interval)');
revoke all on function public.levee_inbound_socket_take(text, text, text, uuid, interval, interval) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_socket_renew(text, text, uuid, interval)');
revoke all on function public.levee_inbound_socket_renew(text, text, uuid, interval) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_socket_accept(regclass, text, text, uuid, text, text, uuid, text, text, text, text, text, text, text, text, integer)');
revoke all on function public.levee_inbound_socket_accept(regclass, text, text, uuid, text, text, uuid, text, text, text, text, text, text, text, text, integer) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_socket_release(text, text, uuid)');
revoke all on function public.levee_inbound_socket_release(text, text, uuid) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_socket_holders(text)');
revoke all on function public.levee_inbound_socket_holders(text) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_socket_fence(text, text, uuid)');
revoke all on function public.levee_inbound_socket_fence(text, text, uuid) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_socket_due(regclass, text, text, text[], text[], text[], text[], interval, interval)');
revoke all on function public.levee_inbound_socket_due(regclass, text, text, text[], text[], text[], text[], interval, interval) from public;

delete from public.levee_module_table where module = 'inbound';

end $levee_modules$;