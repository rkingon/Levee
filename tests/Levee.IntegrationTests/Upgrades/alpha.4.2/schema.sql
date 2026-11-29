-- Levee: scope functions and the audit
create function public.levee_scope() returns text language sql stable
  as $$ select coalesce(current_setting('levee.scope', true), '') $$;
create function public.levee_platform() returns boolean language sql stable
  as $$ select coalesce(current_setting('levee.platform', true), '') = 'on' $$;
create function public.levee_append_only() returns trigger language plpgsql
  as $$ begin raise exception '% is append-only', tg_table_name; end $$;

create table public.levee_audit (
  id uuid primary key,
  at timestamptz not null,
  scope text,
  subject text not null,
  operation text not null,
  input jsonb not null
);
create index levee_audit_scope_at on public.levee_audit (scope, at);
-- The runtime role adds to the audit only through this, as the owner, stamped with the transaction's own time: it
-- holds no insert, update or delete of its own, so it can neither backdate a record nor change or remove one.
create function public.levee_audit_write(p_id uuid, p_scope text, p_subject text, p_operation text, p_input jsonb)
  returns void language sql security definer set search_path = public, pg_temp
  as $$ insert into public.levee_audit (id, at, scope, subject, operation, input)
        values (p_id, now(), p_scope, p_subject, p_operation, p_input) $$;
create trigger "levee_audit_append_only" before update or delete on "public"."levee_audit" for each row execute function public.levee_append_only();
alter table public.levee_audit enable row level security;
alter table public.levee_audit force row level security;
-- Read as any isolated table is. Added to with the transaction's own scope, or none for an unscoped operation's
-- record, which no tenant reads: forced, so the writer function's owner is held to it too.
create policy levee_scope on public.levee_audit for select
  using (public.levee_platform() or scope = nullif(public.levee_scope(), ''));
create policy levee_audit_insert on public.levee_audit for insert
  with check (public.levee_platform() or scope is not distinct from nullif(public.levee_scope(), ''));
do $levee$
declare runtime text;
begin
  if to_regprocedure('public.levee_runtime()') is null then return; end if;
  runtime := public.levee_runtime();
  execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = 'public.levee_audit'::regclass), runtime);
  execute format('grant select on %s to %I', 'public.levee_audit'::regclass, runtime);
  perform public.levee_runtime_sequences('public.levee_audit'::regclass);
end $levee$;
create table if not exists public.levee_idempotency (
  scope text not null,
  subject text not null,
  operation text not null,
  key text not null,
  input_hash bytea not null,
  result text,
  expires_at timestamptz not null,
  primary key (scope, subject, operation, key)
);
create index if not exists levee_idempotency_expires_at on public.levee_idempotency (expires_at);
alter table public.levee_idempotency enable row level security;
alter table public.levee_idempotency force row level security;
drop policy if exists levee_idempotency_scope on public.levee_idempotency;
create policy levee_idempotency_scope on public.levee_idempotency
  using (public.levee_platform() or scope = public.levee_scope())
  with check (scope = public.levee_scope());
-- Claims the key for this transaction, or says what an earlier request with it committed. An equal claim still in
-- flight is waited for: if it commits, this one reads its row; if it rolls back, this one takes the key. A row that
-- goes between the two (swept, or rolled back) is claimed again. Time is the clock's, not the transaction's start. A
-- result that may not be replayed (its contract declares a secret) isn't read, whatever was kept.
drop function if exists public.levee_idempotency_claim(text, text, text, bytea);
create or replace function public.levee_idempotency_claim(p_subject text, p_operation text, p_key text, p_hash bytea, p_replayable boolean)
  returns jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_scope text := public.levee_scope();
  declare r record;
  begin
    loop
      delete from public.levee_idempotency i
        where i.scope = v_scope and i.subject = p_subject and i.operation = p_operation and i.key = p_key
          and i.expires_at <= clock_timestamp();
      -- Until it commits it holds no lifetime: one counts from when its result is kept.
      insert into public.levee_idempotency (scope, subject, operation, key, input_hash, expires_at)
        values (v_scope, p_subject, p_operation, p_key, p_hash, 'infinity')
        on conflict do nothing;
      if found then
        return jsonb_build_object('state', 'claimed');
      end if;
      -- One read of the row: its result only when it may be replayed.
      select i.input_hash, case when p_replayable then i.result end as result into r from public.levee_idempotency i
        where i.scope = v_scope and i.subject = p_subject and i.operation = p_operation and i.key = p_key;
      if found then
        return case when r.input_hash <> p_hash then jsonb_build_object('state', 'mismatch')
                    when r.result is null then jsonb_build_object('state', 'replayed')
                    else jsonb_build_object('state', 'kept', 'result', r.result) end;
      end if;
    end loop;
  end $$;
-- The result the claimed key's request commits with, as the wire wrote it (text, so what jsonb refuses, a \u0000,
-- is kept too), null when it isn't kept (it carries a secret, shown once); and the key's lifetime from now, the
-- last thing before its commit.
create or replace function public.levee_idempotency_complete(p_subject text, p_operation text, p_key text, p_result text, p_lifetime interval)
  returns void language sql security definer set search_path = public, pg_temp
  as $$ update public.levee_idempotency set result = p_result, expires_at = clock_timestamp() + p_lifetime
        where scope = public.levee_scope() and subject = p_subject and operation = p_operation and key = p_key $$;
revoke all on function public.levee_idempotency_claim(text, text, text, bytea, boolean) from public;
revoke all on function public.levee_idempotency_complete(text, text, text, text, interval) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_idempotency_claim(text, text, text, bytea, boolean), '
      || 'public.levee_idempotency_complete(text, text, text, text, interval) to %I', public.levee_runtime());
  end if;
end $levee$;
-- Oxbow schema version 1
CREATE TYPE public.oxbow_job_state AS ENUM (
    'available',
    'cancelled',
    'completed',
    'discarded',
    'pending',
    'retryable',
    'running',
    'scheduled'
);

CREATE TABLE public.oxbow_job (
    id bigserial PRIMARY KEY,
    state public.oxbow_job_state NOT NULL DEFAULT 'available',
    attempt smallint NOT NULL DEFAULT 0,
    max_attempts smallint NOT NULL DEFAULT 25,
    attempted_at timestamptz,
    created_at timestamptz NOT NULL DEFAULT now(),
    finalized_at timestamptz,
    scheduled_at timestamptz NOT NULL DEFAULT now(),
    priority smallint NOT NULL DEFAULT 1,
    args jsonb NOT NULL,
    attempted_by text[],
    errors jsonb[],
    kind text NOT NULL,
    metadata jsonb NOT NULL DEFAULT '{}',
    queue text NOT NULL DEFAULT 'default',
    tags varchar(255)[] NOT NULL DEFAULT '{}',
    unique_key bytea,
    unique_states bit(8),
    CONSTRAINT oxbow_job_finalized_or_finalized_at_null CHECK (
        (finalized_at IS NULL AND state NOT IN ('cancelled', 'completed', 'discarded')) OR
        (finalized_at IS NOT NULL AND state IN ('cancelled', 'completed', 'discarded'))
    ),
    CONSTRAINT oxbow_job_max_attempts_is_positive CHECK (max_attempts > 0),
    CONSTRAINT oxbow_job_priority_in_range CHECK (priority >= 1 AND priority <= 4),
    CONSTRAINT oxbow_job_queue_length CHECK (char_length(queue) > 0 AND char_length(queue) < 128),
    CONSTRAINT oxbow_job_kind_length CHECK (char_length(kind) > 0 AND char_length(kind) < 128)
);

CREATE INDEX oxbow_job_kind_idx ON public.oxbow_job USING btree (kind);

CREATE INDEX oxbow_job_finalized_idx ON public.oxbow_job USING btree (state, finalized_at)
    WHERE finalized_at IS NOT NULL;

CREATE INDEX oxbow_job_fetch_idx ON public.oxbow_job USING btree (state, queue, priority, scheduled_at, id);

CREATE INDEX oxbow_job_args_idx ON public.oxbow_job USING gin (args);

CREATE INDEX oxbow_job_metadata_idx ON public.oxbow_job USING gin (metadata);

-- Bit positions match the int the client sends: available = 1, cancelled = 2, ..., scheduled = 128.
CREATE FUNCTION public.oxbow_job_state_in_bitmask(bitmask bit(8), state public.oxbow_job_state)
RETURNS boolean
LANGUAGE sql
IMMUTABLE
AS $$
    SELECT CASE state
        WHEN 'available' THEN get_bit(bitmask, 7)
        WHEN 'cancelled' THEN get_bit(bitmask, 6)
        WHEN 'completed' THEN get_bit(bitmask, 5)
        WHEN 'discarded' THEN get_bit(bitmask, 4)
        WHEN 'pending'   THEN get_bit(bitmask, 3)
        WHEN 'retryable' THEN get_bit(bitmask, 2)
        WHEN 'running'   THEN get_bit(bitmask, 1)
        WHEN 'scheduled' THEN get_bit(bitmask, 0)
        ELSE 0
    END = 1;
$$;

CREATE UNIQUE INDEX oxbow_job_unique_idx ON public.oxbow_job (unique_key)
    WHERE unique_key IS NOT NULL
      AND unique_states IS NOT NULL
      AND public.oxbow_job_state_in_bitmask(unique_states, state);

CREATE UNLOGGED TABLE public.oxbow_leader (
    elected_at timestamptz NOT NULL,
    expires_at timestamptz NOT NULL,
    leader_id text NOT NULL,
    name text PRIMARY KEY DEFAULT 'default',
    CONSTRAINT oxbow_leader_name_default CHECK (name = 'default'),
    CONSTRAINT oxbow_leader_leader_id_length CHECK (char_length(leader_id) > 0 AND char_length(leader_id) < 128)
);

CREATE TABLE public.oxbow_queue (
    name text PRIMARY KEY,
    created_at timestamptz NOT NULL DEFAULT now(),
    metadata jsonb NOT NULL DEFAULT '{}',
    paused_at timestamptz,
    updated_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE public.oxbow_migration (
    version integer PRIMARY KEY,
    applied_at timestamptz NOT NULL DEFAULT now()
);

INSERT INTO public.oxbow_migration (version) VALUES (1);

-- Oxbow schema version 2
-- durable periodic jobs
CREATE TABLE public.oxbow_periodic_job (
    name text PRIMARY KEY,
    registered_in_code boolean NOT NULL DEFAULT false,
    kind text,
    args jsonb,
    options jsonb,
    cron text,
    time_zone text,
    every interval,
    paused_at timestamptz,
    next_run_at timestamptz,
    last_run_at timestamptz,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT oxbow_periodic_job_name_length CHECK (char_length(name) > 0 AND char_length(name) < 256),
    CONSTRAINT oxbow_periodic_job_one_schedule CHECK ((cron IS NULL) <> (every IS NULL)),
    CONSTRAINT oxbow_periodic_job_stored_definition CHECK (registered_in_code OR (kind IS NOT NULL AND args IS NOT NULL))
);

CREATE INDEX oxbow_periodic_job_next_run_at_idx ON public.oxbow_periodic_job USING btree (next_run_at)
    WHERE paused_at IS NULL;

-- batches
CREATE TABLE public.oxbow_batch (
    id bigserial PRIMARY KEY,
    created_at timestamptz NOT NULL DEFAULT now(),
    finalized_at timestamptz,
    total integer NOT NULL,
    -- Member outcomes, snapshotted when the batch finishes so they survive the job cleaner.
    completed integer,
    discarded integer,
    cancelled integer,
    -- Callbacks, prepared at insert; the finisher inserts them as jobs.
    on_complete jsonb,
    on_success jsonb,
    on_complete_job_id bigint,
    on_success_job_id bigint,
    CONSTRAINT oxbow_batch_total_not_negative CHECK (total >= 0)
);

CREATE INDEX oxbow_batch_unfinished_idx ON public.oxbow_batch USING btree (id) WHERE finalized_at IS NULL;

CREATE INDEX oxbow_batch_finalized_idx ON public.oxbow_batch USING btree (finalized_at)
    WHERE finalized_at IS NOT NULL;

ALTER TABLE public.oxbow_job ADD COLUMN batch_id bigint;

CREATE INDEX oxbow_job_batch_idx ON public.oxbow_job USING btree (batch_id, state) WHERE batch_id IS NOT NULL;

-- sequences
ALTER TABLE public.oxbow_job ADD COLUMN sequence_key text;

-- Bits: 1 = continue past a cancelled job, 2 = past a discarded one. NULL halts on both.
ALTER TABLE public.oxbow_job ADD COLUMN sequence_continue_on smallint;

-- The oldest pending job of each sequence: the next one to promote.
CREATE INDEX oxbow_job_sequence_pending_idx ON public.oxbow_job (sequence_key, id)
    WHERE state = 'pending' AND sequence_key IS NOT NULL;

-- At most one live job per sequence. Promotion is the only way in, and concurrent promoters that race lose here.
CREATE UNIQUE INDEX oxbow_job_sequence_live_idx ON public.oxbow_job (sequence_key)
    WHERE state IN ('available', 'retryable', 'running', 'scheduled') AND sequence_key IS NOT NULL;

-- Cancelled and discarded jobs, which may halt their sequence.
CREATE INDEX oxbow_job_sequence_failed_idx ON public.oxbow_job (sequence_key)
    WHERE state IN ('cancelled', 'discarded') AND sequence_key IS NOT NULL;

-- partitioned concurrency limits

-- The partition key that queue concurrency limits apply to. NULL is unlimited.
ALTER TABLE public.oxbow_job ADD COLUMN partition_key text
    CONSTRAINT oxbow_job_partition_key_length CHECK (char_length(partition_key) > 0 AND char_length(partition_key) < 256);

-- Running jobs per (queue, key), counted by every limited fetch. Running rows are few, so this stays small.
CREATE INDEX oxbow_job_partition_idx ON public.oxbow_job USING btree (queue, partition_key)
    WHERE state = 'running' AND partition_key IS NOT NULL;

-- rate limiting

-- The queue's GCRA theoretical arrival time: a start is allowed once it is within the burst tolerance of now().
ALTER TABLE public.oxbow_queue ADD COLUMN rate_limit_tat timestamptz;

-- The same, per (queue, partition key). A row whose tat has passed is the same as no row, so maintenance deletes them.
CREATE TABLE public.oxbow_rate_limit (
    queue text NOT NULL,
    partition_key text NOT NULL,
    tat timestamptz NOT NULL,
    PRIMARY KEY (queue, partition_key)
);

INSERT INTO public.oxbow_migration (version) VALUES (2);

-- Oxbow schema version 3
-- GIN never removes an entry once a key has been indexed: vacuum empties its posting list and leaves it in place. Every
-- distinct value ever written to args or metadata (IDs, outputs, heartbeat times) stays in these indexes, so they grow
-- with every job inserted, not with the jobs kept, until a REINDEX. Nothing in Oxbow queries args by containment, and a
-- metadata filter scans only the retained rows.
DROP INDEX IF EXISTS public.oxbow_job_args_idx;
DROP INDEX IF EXISTS public.oxbow_job_metadata_idx;

-- job steps

-- A step's recorded result. The first one recorded wins, and it goes with its job.
CREATE TABLE public.oxbow_job_step (
    job_id bigint NOT NULL REFERENCES public.oxbow_job (id) ON DELETE CASCADE,
    name text NOT NULL,
    output jsonb NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (job_id, name),
    CONSTRAINT oxbow_job_step_name_length CHECK (char_length(name) > 0 AND char_length(name) < 256)
);

INSERT INTO public.oxbow_migration (version) VALUES (3);

