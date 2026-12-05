namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>Each delivery a vendor's source accepted: its key, the binding it was accepted under, its payload until it settles.</summary>
    internal const string InboundTable = "levee_inbound";

    /// <summary>What a delivery's processing read and decided on, recorded so a rerun decides the same.</summary>
    internal const string InboundDecisionTable = "levee_inbound_decision";

    /// <summary>What <c>levee.inbound</c> holds in a transaction of Levee's own bookkeeping of deliveries.</summary>
    internal const string OwnInbound = "levee";

    /// <summary>The job kind a delivery's processing runs as, inserted by <c>levee_inbound_accept</c> alone.</summary>
    internal const string InboundJobKind = "levee_inbound";

    /// <summary>The inbox's check of what a delivery is bound to: a scope, a parent, or neither (the platform's), never both.</summary>
    internal const string InboundBindingCheck = "levee_inbound_binding";

    /// <summary>That check's definition, as Postgres prints it.</summary>
    internal const string InboundBindingCheckDefinition = "CHECK (((bound_scope IS NULL) OR (bound_parent IS NULL)))";

    /// <summary>That check as it was before 0.0.1-alpha.6.9 (a scope or a parent, never neither), as Postgres prints it.</summary>
    internal const string LegacyInboundBindingCheck = "CHECK (((bound_scope IS NULL) <> (bound_parent IS NULL)))";

    /// <summary>
    /// A vendor's deliveries (0.0.1-alpha.6.7), kept before they're acknowledged and processed after, and bound to the platform
    /// too (0.0.1-alpha.6.9). The runtime role reaches them only through these functions: its bookkeeping in a transaction Levee marked its own (<c>levee.inbound</c>, set by
    /// Levee's code alone and refused to the app's by LEVEE004), and a delivery's writes held to the job that processes it and
    /// the binding it was accepted under. Only <c>levee_inbound_accept</c> makes the job, as the owner, so no caller queues
    /// processing of a delivery it didn't accept.
    /// </summary>
    private static string Inbound(string schema) => $$"""
            create table if not exists {{schema}}.{{InboundTable}} (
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
              constraint {{InboundBindingCheck}} check (bound_scope is null or bound_parent is null)
            );
            -- Before 0.0.1-alpha.6.9 a delivery was bound to a scope or a parent, never neither: that check, found by its exact
            -- definition whatever it's named (the new one's name included), gives way to one that admits the platform's.
            do $levee$
            declare r record;
            begin
              for r in select c.conname from pg_constraint c
                  where c.conrelid = '{{schema}}.{{InboundTable}}'::regclass and c.contype = 'c'
                    and pg_get_constraintdef(c.oid) = '{{LegacyInboundBindingCheck}}' loop
                execute format('alter table {{schema}}.{{InboundTable}} drop constraint %I', r.conname);
              end loop;
              if not exists (select 1 from pg_constraint c where c.conrelid = '{{schema}}.{{InboundTable}}'::regclass and c.conname = '{{InboundBindingCheck}}') then
                alter table {{schema}}.{{InboundTable}} add constraint {{InboundBindingCheck}} check (bound_scope is null or bound_parent is null);
              end if;
            end $levee$;
            create index if not exists {{InboundTable}}_job on {{schema}}.{{InboundTable}} (job_table, job_id) where job_id is not null;
            create index if not exists {{InboundTable}}_pending on {{schema}}.{{InboundTable}} (source) where state = 'pending';
            create table if not exists {{schema}}.{{InboundDecisionTable}} (
              receipt uuid not null references {{schema}}.{{InboundTable}} (id) on delete cascade,
              step text not null,
              result text not null,
              at timestamptz not null default clock_timestamp(),
              primary key (receipt, step)
            );
            -- No policy and no grant: the runtime role reaches them through the functions below alone; their owner reads them whole.
            alter table {{schema}}.{{InboundTable}} enable row level security;
            alter table {{schema}}.{{InboundDecisionTable}} enable row level security;
            revoke all on table {{schema}}.{{InboundTable}} from public;
            revoke all on table {{schema}}.{{InboundDecisionTable}} from public;

            -- The transaction as Levee marked it: its own bookkeeping of deliveries. A platform operation's SQL is no part of it.
            create or replace function {{schema}}.levee_inbound_guard() returns void
              language plpgsql stable set search_path = {{schema}}, pg_temp
              as $$
              begin
                if coalesce(current_setting('levee.inbound', true), '') <> '{{OwnInbound}}' then
                  raise exception 'A vendor''s deliveries are written and read by Levee alone' using errcode = '42501';
                end if;
              end $$;
            -- A processing job for p_receipt, inserted as the owner: the one way a job of this kind is made.
            create or replace function {{schema}}.levee_inbound_enqueue(p_jobs regclass, p_receipt uuid, p_queue text, p_max_attempts integer)
              returns bigint language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_job bigint;
              begin
                perform {{schema}}.levee_job_end_hold_of(p_jobs);
                execute format('insert into %s (kind, args, queue, max_attempts) values ($1, $2, $3, $4) returning id', p_jobs)
                  into v_job using '{{InboundJobKind}}', jsonb_build_object('receipt', p_receipt), p_queue, least(p_max_attempts + {{InboundAttemptMargin}}, 32767)::smallint;
                update {{schema}}.{{InboundTable}} set job_table = p_jobs, job_id = v_job where id = p_receipt;
                return v_job;
              end $$;
            -- A verified delivery, kept with its processing job in this transaction; a duplicate (the same key in the same
            -- namespace) keeps nothing new but when it was last received, and is answered as the delivery it repeats.
            create or replace function {{schema}}.levee_inbound_accept(p_jobs regclass, p_id uuid, p_source text, p_namespace text, p_key_kind text,
              p_key text, p_connection text, p_subject text, p_scope text, p_parent text, p_payload text, p_queue text, p_max_attempts integer)
              returns jsonb language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare r record;
              begin
                perform {{schema}}.levee_inbound_guard();
                insert into {{schema}}.{{InboundTable}} (id, source, namespace, key_kind, event_key, connection, subject, bound_scope, bound_parent, payload,
                  max_attempts)
                  values (p_id, p_source, p_namespace, p_key_kind, p_key, p_connection, p_subject, p_scope, p_parent, p_payload, p_max_attempts)
                  on conflict (source, namespace, key_kind, event_key) do update set last_received_at = clock_timestamp()
                  returning id, xmax = 0 as inserted into r;
                if r.inserted then
                  perform {{schema}}.levee_inbound_enqueue(p_jobs, r.id, p_queue, p_max_attempts);
                end if;
                return jsonb_build_object('id', r.id, 'duplicate', not r.inserted);
              end $$;
            -- The job p_job's attempt p_attempted, held for share in this transaction, as the delivery's current job; raises
            -- LVJ01 when it isn't the one running.
            create or replace function {{schema}}.levee_inbound_attempt(p_receipt {{schema}}.{{InboundTable}}, p_jobs regclass, p_job bigint, p_attempted timestamptz)
              returns void language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_held boolean;
              begin
                if p_receipt.job_table is distinct from p_jobs or p_receipt.job_id is distinct from p_job then
                  raise exception 'Job % isn''t delivery %''s job', p_job, p_receipt.id using errcode = 'LVJ01';
                end if;
                perform {{schema}}.levee_job_end_hold_of(p_jobs);
                execute format('select true from %s where id = $1 and kind = $2 and state = ''running'' and attempted_at = $3 for share', p_jobs)
                  into v_held using p_job, '{{InboundJobKind}}', p_attempted;
                if v_held is null then
                  raise exception 'Job %''s attempt from % is no longer the one running', p_job, p_attempted using errcode = 'LVJ01';
                end if;
              end $$;
            -- A write the delivery's processing sends, held in its own transaction to the job's attempt and to the binding the
            -- delivery was accepted under: its subject, and its scope, a partition of its parent, or, bound to the platform, no
            -- tenant's scope and no parent's level, as the system.
            create or replace function {{schema}}.levee_inbound_hold(p_receipt uuid, p_jobs regclass, p_job bigint, p_attempted timestamptz)
              returns void language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare r {{schema}}.{{InboundTable}};
              begin
                select * into r from {{schema}}.{{InboundTable}} i where i.id = p_receipt;
                if not found or r.state <> 'pending' then
                  raise exception 'Delivery % isn''t pending', p_receipt using errcode = 'LVJ01';
                end if;
                perform {{schema}}.levee_inbound_attempt(r, p_jobs, p_job, p_attempted);
                if r.subject is distinct from current_setting('levee.subject', true)
                   or (r.bound_scope is not null and r.bound_scope is distinct from {{schema}}.levee_scope())
                   or (r.bound_parent is not null and r.bound_parent is distinct from {{schema}}.levee_parent())
                   or (r.bound_scope is null and r.bound_parent is null
                       and ({{schema}}.levee_scope() <> '' or {{schema}}.levee_parent() is not null
                            or current_setting('levee.system', true) is distinct from 'on')) then
                  raise exception 'Delivery %''s write runs outside the binding it was accepted under', p_receipt using errcode = '42501';
                end if;
              end $$;
            -- The delivery its job's attempt processes, as the attempt begins: counted once per attempt, whatever loads it.
            create or replace function {{schema}}.levee_inbound_load(p_jobs regclass, p_job bigint, p_attempted timestamptz)
              returns jsonb language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare r {{schema}}.{{InboundTable}};
              begin
                perform {{schema}}.levee_inbound_guard();
                select * into r from {{schema}}.{{InboundTable}} i where i.job_table = p_jobs and i.job_id = p_job for update;
                if not found then
                  return null;
                end if;
                perform {{schema}}.levee_inbound_attempt(r, p_jobs, p_job, p_attempted);
                if r.state = 'pending' and r.last_attempted_at is distinct from p_attempted then
                  update {{schema}}.{{InboundTable}} i set attempts = i.attempts + 1, last_attempted_at = p_attempted where i.id = r.id
                    returning * into r;
                end if;
                return to_jsonb(r);
              end $$;
            -- What a step read and decided on, recorded once: the first recorded is every rerun's.
            create or replace function {{schema}}.levee_inbound_decide(p_receipt uuid, p_step text, p_result text)
              returns text language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_inbound_guard();
                insert into {{schema}}.{{InboundDecisionTable}} (receipt, step, result)
                  select p_receipt, p_step, p_result where exists (select 1 from {{schema}}.{{InboundTable}} i where i.id = p_receipt and i.state = 'pending')
                  on conflict do nothing;
                return (select d.result from {{schema}}.{{InboundDecisionTable}} d where d.receipt = p_receipt and d.step = p_step);
              end $$;
            create or replace function {{schema}}.levee_inbound_decision(p_receipt uuid, p_step text)
              returns text language plpgsql stable security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_inbound_guard();
                return (select d.result from {{schema}}.{{InboundDecisionTable}} d where d.receipt = p_receipt and d.step = p_step);
              end $$;
            -- How the delivery ended, by the attempt still running, under its lock: processed drops its payload and what it
            -- decided; any other end keeps them until the replay window passes.
            create or replace function {{schema}}.levee_inbound_settle(p_jobs regclass, p_job bigint, p_attempted timestamptz, p_state text, p_code text,
              p_reason text) returns void language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare r {{schema}}.{{InboundTable}};
              begin
                perform {{schema}}.levee_inbound_guard();
                if p_state not in ('processed', 'failed', 'refused', 'rejected') then
                  raise exception 'A delivery doesn''t end %', p_state;
                end if;
                select * into r from {{schema}}.{{InboundTable}} i where i.job_table = p_jobs and i.job_id = p_job for update;
                if not found or r.state <> 'pending' then
                  raise exception 'Job %''s delivery isn''t pending', p_job using errcode = 'LVJ01';
                end if;
                perform {{schema}}.levee_inbound_attempt(r, p_jobs, p_job, p_attempted);
                update {{schema}}.{{InboundTable}} i set state = p_state, code = p_code, reason = p_reason, settled_at = clock_timestamp(),
                    payload = case when p_state = 'processed' then null else i.payload end
                  where i.id = r.id;
                if p_state = 'processed' then
                  delete from {{schema}}.{{InboundDecisionTable}} d where d.receipt = r.id;
                end if;
              end $$;
            -- Pending deliveries no run of their job will process: its row gone, or final. Levee's own, as the platform.
            drop function if exists {{schema}}.levee_inbound_stranded(regclass);
            create or replace function {{schema}}.levee_inbound_stranded(p_jobs regclass, p_source text) returns setof uuid
              language plpgsql stable security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_inbound_guard();
                if not {{schema}}.levee_platform() then
                  raise exception 'A vendor''s stranded deliveries are read by Levee alone' using errcode = '42501';
                end if;
                perform {{schema}}.levee_job_end_hold_of(p_jobs);
                return query execute format('select i.id from {{schema}}.{{InboundTable}} i where i.state = ''pending'' and i.job_table = $1 and i.source = $2 '
                  || 'and not exists (select 1 from %s j where j.id = i.job_id and j.state::text not in (''completed'', ''cancelled'', ''discarded'')) '
                  || 'order by i.received_at, i.id', p_jobs) using p_jobs, p_source;
              end $$;
            -- A stranded delivery given a job again while it has attempts left, its count carried; failed once they're spent.
            create or replace function {{schema}}.levee_inbound_requeue(p_receipt uuid, p_jobs regclass, p_queue text) returns text
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare r {{schema}}.{{InboundTable}};
              declare v_live boolean;
              begin
                perform {{schema}}.levee_inbound_guard();
                if not {{schema}}.levee_platform() then
                  raise exception 'A vendor''s deliveries are requeued by Levee alone' using errcode = '42501';
                end if;
                select * into r from {{schema}}.{{InboundTable}} i where i.id = p_receipt and i.state = 'pending' for update;
                if not found then
                  return 'settled';
                end if;
                perform {{schema}}.levee_job_end_hold_of(p_jobs);
                execute format('select true from %s j where j.id = $1 and j.state::text not in (''completed'', ''cancelled'', ''discarded'')', p_jobs)
                  into v_live using r.job_id;
                if r.job_table = p_jobs and v_live then
                  return 'live';
                end if;
                if r.attempts >= r.max_attempts then
                  update {{schema}}.{{InboundTable}} i set state = 'failed', code = 'inbound.attempts_spent', settled_at = clock_timestamp() where i.id = r.id;
                  return 'failed';
                end if;
                perform {{schema}}.levee_inbound_enqueue(p_jobs, r.id, p_queue, r.max_attempts - r.attempts);
                return 'requeued';
              end $$;
            -- A source's settled deliveries swept: a failed one's payload and decisions once its replay window passes, every
            -- settled one's row once its retention passes, and the keys its writes were kept under once nothing replays them.
            create or replace function {{schema}}.levee_inbound_sweep(p_source text, p_retain interval, p_replay interval) returns void
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_inbound_guard();
                if not {{schema}}.levee_platform() then
                  raise exception 'A vendor''s deliveries are swept by Levee alone' using errcode = '42501';
                end if;
                update {{schema}}.{{InboundTable}} i set payload = null
                  where i.source = p_source and i.state <> 'pending' and i.payload is not null and i.settled_at <= clock_timestamp() - p_replay;
                delete from {{schema}}.{{InboundDecisionTable}} d using {{schema}}.{{InboundTable}} i
                  where d.receipt = i.id and i.source = p_source and i.state <> 'pending' and i.payload is null;
                delete from {{schema}}.{{IdempotencyTable}} k using {{schema}}.{{InboundTable}} i
                  where i.source = p_source and i.state <> 'pending' and i.payload is null
                    and starts_with(k.key, 'inbound' || chr(31) || i.id::text || chr(31));
                delete from {{schema}}.{{InboundTable}} i
                  where i.source = p_source and i.state <> 'pending' and i.payload is null and i.last_received_at <= clock_timestamp() - p_retain;
              end $$;
            -- Whether the transaction may see a delivery: the platform; the delivery's scope; or, at its parent's level, its parent's.
            create or replace function {{schema}}.levee_inbound_visible(r {{schema}}.{{InboundTable}}) returns boolean
              language sql stable security definer set search_path = {{schema}}, pg_temp
              as $$ select {{schema}}.levee_platform()
                       or (r.bound_scope is not null and r.bound_scope = {{schema}}.levee_scope())
                       or (r.bound_parent is not null and {{schema}}.levee_parent_level() and r.bound_parent = {{schema}}.levee_parent()) $$;
            -- A source's deliveries the transaction may see, received since p_since, oldest first; never a payload.
            create or replace function {{schema}}.levee_inbound_list(p_source text, p_since timestamptz, p_take integer) returns setof jsonb
              language sql stable security definer set search_path = {{schema}}, pg_temp
              as $$ select to_jsonb(r) - 'payload' || jsonb_build_object('replayable', r.state not in ('pending', 'processed') and r.payload is not null)
                    from {{schema}}.{{InboundTable}} r
                    where r.source = p_source and r.last_received_at >= p_since and {{schema}}.levee_inbound_visible(r)
                    order by r.received_at, r.id
                    limit greatest(p_take, 0) $$;
            -- A delivery that didn't process, processed again: a new budget of attempts, what its writes committed and what it
            -- decided kept, so it resumes where it was. Only in its own scope, or by the platform (a parent's delivery, since a
            -- parent's level writes nothing); its queue the source's, from p_queues.
            create or replace function {{schema}}.levee_inbound_replay(p_receipt uuid, p_jobs regclass, p_queues jsonb) returns text
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare r {{schema}}.{{InboundTable}};
              begin
                -- Held to the caller before anything is locked: another scope's delivery is neither seen nor held up.
                select * into r from {{schema}}.{{InboundTable}} i
                  where i.id = p_receipt and ({{schema}}.levee_platform() or (i.bound_scope is not null and i.bound_scope = {{schema}}.levee_scope()))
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
                update {{schema}}.{{InboundTable}} i set state = 'pending', attempts = 0, code = null, reason = null, settled_at = null, last_attempted_at = null
                  where i.id = r.id;
                perform {{schema}}.levee_inbound_enqueue(p_jobs, r.id, coalesce(p_queues ->> r.source, 'default'), r.max_attempts);
                return 'replayed';
              end $$;
            revoke all on function {{schema}}.levee_inbound_guard() from public;
            revoke all on function {{schema}}.levee_inbound_enqueue(regclass, uuid, text, integer) from public;
            revoke all on function {{schema}}.levee_inbound_attempt({{schema}}.{{InboundTable}}, regclass, bigint, timestamptz) from public;
            revoke all on function {{schema}}.levee_inbound_visible({{schema}}.{{InboundTable}}) from public;
            {{string.Join("\n", InboundFunctions(schema).Select(f => $"revoke all on function {f} from public;"))}}
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", InboundFunctions(schema))}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>Oxbow's attempts past a delivery's own, for runs that crash before Levee decides: the delivery's count is what ends it.</summary>
    internal const int InboundAttemptMargin = 3;

    /// <summary>What the runtime role is granted of a vendor's deliveries: every one of their functions it calls.</summary>
    internal static string[] InboundFunctions(string schema) =>
    [
        $"{schema}.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, integer)",
        $"{schema}.levee_inbound_hold(uuid, regclass, bigint, timestamptz)",
        $"{schema}.levee_inbound_load(regclass, bigint, timestamptz)",
        $"{schema}.levee_inbound_decide(uuid, text, text)",
        $"{schema}.levee_inbound_decision(uuid, text)",
        $"{schema}.levee_inbound_settle(regclass, bigint, timestamptz, text, text, text)",
        $"{schema}.levee_inbound_stranded(regclass, text)",
        $"{schema}.levee_inbound_requeue(uuid, regclass, text)",
        $"{schema}.levee_inbound_sweep(text, interval, interval)",
        $"{schema}.levee_inbound_list(text, timestamptz, integer)",
        $"{schema}.levee_inbound_replay(uuid, regclass, jsonb)",
    ];
}
