namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>
    /// The advisory lock (with a job's table and id) an end Oxbow decided is recorded under, and staff's retry of that job
    /// takes after its row: OxbowSql's retry names the same number.
    /// </summary>
    internal const int JobEndLock = 1818588776;

    /// <summary>Each job's end, for a job whose operation declares a discard: its success, or its discard pending, delivered or refused.</summary>
    internal const string JobEndTable = "levee_job_end";

    /// <summary>Each job whose run handed an unbilled send that changes a vendor to the wire (0.9.0), so its end may say it reached it.</summary>
    internal const string JobReachedTable = "levee_job_reached";

    /// <summary>
    /// The end of each job whose operation declares a discard (0.0.1-alpha.6.6), by the job's table and id alone: decided once,
    /// under the job's attempt's lock, then delivered. The runtime role reaches it only through its functions, which hold what
    /// they write to the attempt that holds the lock, or to a transaction Levee marked its own (<c>levee.job_end</c>, set by
    /// Levee's code alone, as the unit of work sets <c>levee.scope</c>, and refused to the app's by LEVEE004): its
    /// bookkeeping (a lookup, a decision, a refusal, what's stranded, the sweep), which runs no app code, or one job's
    /// discard's unit. A billed send made in such a job's run names it, so the end says whether one may have reached its vendor.
    /// </summary>
    private static string JobEnds(string schema) => $$"""
            create table if not exists {{schema}}.{{JobEndTable}} (
              job_table regclass not null,
              job_id bigint not null,
              state text not null check (state in ('succeeded', 'pending_discard', 'discarded', 'discard_refused')),
              scope text not null,
              platform boolean not null,
              subject text not null,
              system boolean not null,
              caller_scope text,
              credential text,
              ended text,
              error_code text,
              error_kind text,
              attempts integer,
              may_have_reached boolean,
              discard text,
              discard_input text,
              sealed boolean not null default false,
              refused text,
              at timestamptz not null default clock_timestamp(),
              settled_at timestamptz,
              primary key (job_table, job_id)
            );
            -- Whether its caller was a member (0.8.0), so a discard settled later is restored as one.
            alter table {{schema}}.{{JobEndTable}} add column if not exists member boolean not null default false;
            -- The access words its caller's credential limited it to (0.8.0), so a discard settled later is held to them.
            alter table {{schema}}.{{JobEndTable}} add column if not exists access jsonb;
            -- Whether its caller was a guest (0.8.0), so a discard settled later is held to the guest's own partition.
            alter table {{schema}}.{{JobEndTable}} add column if not exists guest boolean not null default false;
            -- The binding of the vendor's delivery that enqueued it (0.11.0), so a discard settled later is held where the delivery was.
            alter table {{schema}}.{{JobEndTable}} add column if not exists bound jsonb;
            -- The holder its job was authorized holding, and its caller's (0.17.0), so a discard settled later holds them: null for none.
            alter table {{schema}}.{{JobEndTable}} add column if not exists holder text;
            alter table {{schema}}.{{JobEndTable}} add column if not exists caller_holder text;
            alter table {{schema}}.{{JobEndTable}} add column if not exists every_holder boolean not null default false;
            -- No policy and no grant: the runtime role reaches it through the functions below alone; their owner reads it whole.
            alter table {{schema}}.{{JobEndTable}} enable row level security;
            revoke all on table {{schema}}.{{JobEndTable}} from public;
            alter table {{schema}}.{{BilledSendTable}} add column if not exists job_table regclass;
            alter table {{schema}}.{{BilledSendTable}} add column if not exists job_id bigint;
            create index if not exists {{BilledSendTable}}_job on {{schema}}.{{BilledSendTable}} (job_table, job_id) where job_id is not null;
            create table if not exists {{schema}}.{{JobReachedTable}} (
              job_table regclass not null,
              job_id bigint not null,
              at timestamptz not null default clock_timestamp(),
              primary key (job_table, job_id)
            );
            alter table {{schema}}.{{JobReachedTable}} enable row level security;
            revoke all on table {{schema}}.{{JobReachedTable}} from public;

            -- A job table the owner named (as the process keys' sweep reads), in public, where Levee holds Oxbow's, and the
            -- attempt guard Oxbow's install has for it: its name is the table's, its prefix before 'job'. Refused where
            -- row-level security would hide a job from the owner, which would read as gone.
            create or replace function {{schema}}.levee_job_end_hold_of(p_jobs regclass) returns text
              language plpgsql stable security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_schema text;
              declare v_name text;
              begin
                select n.nspname, c.relname into v_schema, v_name from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace
                  where c.oid = p_jobs;
                if v_schema is distinct from 'public' or right(v_name, 3) <> 'job'
                   or not exists (select 1 from {{schema}}.levee_process_job_table t where t.job_table = p_jobs) then
                  raise exception '% isn''t a job table the schema''s owner named', p_jobs
                    using hint = 'Run LeveeSchema.ProcessJobTable(''' || p_jobs::text || ''') as the owner, after Oxbow''s tables.';
                end if;
                if pg_catalog.row_security_active(p_jobs) then
                  raise exception 'Row-level security hides rows of % from %, so a job it hides would read as gone', p_jobs, current_user
                    using hint = 'Own the job table with the role that owns Levee''s functions, without forcing row-level security on it.';
                end if;
                return 'levee_' || left(v_name, -3) || 'hold_attempt';
              end $$;
            -- The attempt's lock, in this transaction: Oxbow's guard, which holds it to the job's own caller where it may act and
            -- raises LVJ01 for an attempt no longer running.
            create or replace function {{schema}}.levee_job_end_hold(p_jobs regclass, p_job bigint, p_attempted timestamptz) returns void
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$ begin execute format('select public.%I($1, $2)', {{schema}}.levee_job_end_hold_of(p_jobs)) using p_job, p_attempted; end $$;
            -- Who the transaction runs as, against an end's own.
            create or replace function {{schema}}.levee_job_end_caller(e {{schema}}.{{JobEndTable}}) returns boolean
              language sql stable set search_path = {{schema}}, pg_temp
              as $$ select e.subject = current_setting('levee.subject', true) and e.system = (coalesce(current_setting('levee.system', true), '') = 'on')
                       and e.scope = {{schema}}.levee_scope() and e.platform = {{schema}}.levee_platform()
                       and coalesce(e.holder, '') = {{schema}}.levee_holder() $$;
            -- The transaction as Levee marked it: '{{OwnJobEnds}}' for its bookkeeping, or p_mark for one job's discard's unit. A
            -- platform operation's SQL is no part of either, whatever its scope.
            create or replace function {{schema}}.levee_job_end_guard(p_mark text) returns void
              language plpgsql stable set search_path = {{schema}}, pg_temp
              as $$
              begin
                if coalesce(current_setting('levee.job_end', true), '') <> p_mark then
                  raise exception 'A job''s end is written and read by Levee alone' using errcode = '42501';
                end if;
              end $$;
            -- The job's operation committing: its success, under its attempt's lock. An end decided already is the job's, so
            -- this attempt's commit fails as a superseded one's does.
            create or replace function {{schema}}.levee_job_end_succeed(p_jobs regclass, p_job bigint, p_attempted timestamptz) returns void
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_state text;
              begin
                perform {{schema}}.levee_job_end_hold(p_jobs, p_job, p_attempted);
                insert into {{schema}}.{{JobEndTable}} (job_table, job_id, state, scope, platform, subject, system, settled_at)
                  values (p_jobs, p_job, 'succeeded', {{schema}}.levee_scope(), {{schema}}.levee_platform(), current_setting('levee.subject', true),
                    coalesce(current_setting('levee.system', true), '') = 'on', clock_timestamp())
                  on conflict do nothing;
                if not found then
                  select e.state into v_state from {{schema}}.{{JobEndTable}} e where e.job_table = p_jobs and e.job_id = p_job;
                  if v_state <> 'succeeded' then
                    raise exception 'Job %''s end was decided already (%)', p_job, v_state using errcode = 'LVJ01';
                  end if;
                end if;
              end $$;
            -- Who may decide a job's end: its attempt, under its lock; or, for an end Oxbow decided, the job's own caller once the
            -- job is final.
            create or replace function {{schema}}.levee_job_end_held(p_jobs regclass, p_job bigint, p_attempted timestamptz) returns void
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_final boolean;
              begin
                if p_attempted is not null then
                  perform {{schema}}.levee_job_end_hold(p_jobs, p_job, p_attempted);
                  return;
                end if;
                perform {{schema}}.levee_job_end_hold_of(p_jobs);
                -- Under the job's end lock, held until the end commits: staff's retry, which takes it to run the job again, either
                -- waits for this end and finds it decided, or goes first and leaves this one a job no longer ended. Never the
                -- job's row, which Oxbow's completer may hold as it waits on the hook deciding this.
                perform pg_advisory_xact_lock({{JobEndLock}}, hashtext(p_jobs::oid::text || '/' || p_job));
                -- And of the execution Oxbow ended, where the hook names it: one staff ran again since is no longer ended by it.
                execute format('select state::text in (''cancelled'', ''discarded'') and public.levee_oxbow_runs_as(kind, '
                  || 'public.levee_oxbow_caller(kind, args, metadata), false) and (nullif(current_setting(''levee.job_end_ended'', true), '''') is null '
                  || 'or attempted_at is not distinct from nullif(current_setting(''levee.job_end_ended'', true), '''')::timestamptz) from %s where id = $1', p_jobs)
                  into v_final using p_job;
                if not coalesce(v_final, false) then
                  raise exception 'Job % isn''t one of this caller''s Oxbow ended: its end is its run''s', p_job using errcode = 'LVJ01';
                end if;
              end $$;
            -- Whether a billed send of the job's may have reached its vendor (one with no outcome, or handed to the wire, its
            -- credential not refused), or an effect it did once may have acted (landed, or pending once handed over).
            create or replace function {{schema}}.levee_job_end_reached_of(p_jobs regclass, p_job bigint) returns boolean
              language sql stable security definer set search_path = {{schema}}, pg_temp
              as $$ select coalesce((select bool_or(b.outcome is null or (b.may_have_reached and b.failure is distinct from 'provider.credential_refused'))
                    from {{schema}}.{{BilledSendTable}} b where b.job_table = p_jobs and b.job_id = p_job), false)
                    or exists (select 1 from {{schema}}.{{OnceTable}} o where o.job_table = p_jobs and o.job_id = p_job
                      and (o.state = 'landed' or (o.state = 'pending' and o.handed_at is not null)))
                    or exists (select 1 from {{schema}}.{{JobReachedTable}} r where r.job_table = p_jobs and r.job_id = p_job) $$;
            -- An unbilled send that changes a vendor (keyed, idempotent) handed to the wire by the job's attempt, committed before it
            -- leaves, beside the run's own transaction: in Levee's bookkeeping, held to the attempt and its caller (0.9.0).
            create or replace function {{schema}}.levee_job_end_reach(p_jobs regclass, p_job bigint, p_attempted timestamptz) returns void
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_job_end_guard('{{OwnJobEnds}}');
                perform {{schema}}.levee_job_end_hold(p_jobs, p_job, p_attempted);
                insert into {{schema}}.{{JobReachedTable}} (job_table, job_id) values (p_jobs, p_job) on conflict do nothing;
              end $$;
            create or replace function {{schema}}.levee_job_end_reached(p_jobs regclass, p_job bigint, p_attempted timestamptz) returns boolean
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_job_end_guard('{{OwnJobEnds}}');
                perform {{schema}}.levee_job_end_held(p_jobs, p_job, p_attempted);
                return {{schema}}.levee_job_end_reached_of(p_jobs, p_job);
              end $$;
            -- The end, decided once, as its decider holds it, with what its discard was made of: whether a send may have reached
            -- its vendor is read again here, in the same transaction, and must be what the discard was made with. A success
            -- committed first stands.
            create or replace function {{schema}}.levee_job_end_decide(p_jobs regclass, p_job bigint, p_attempted timestamptz, p_ended text, p_code text,
              p_kind text, p_attempts integer, p_reached boolean, p_discard text, p_input text, p_sealed boolean, p_caller_scope text, p_credential text)
              returns jsonb
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_reached boolean;
              begin
                perform {{schema}}.levee_job_end_guard('{{OwnJobEnds}}');
                perform {{schema}}.levee_job_end_held(p_jobs, p_job, p_attempted);
                v_reached := {{schema}}.levee_job_end_reached_of(p_jobs, p_job);
                if v_reached is distinct from p_reached then
                  raise exception 'Job %''s sends changed while its end was decided', p_job using errcode = '40001';
                end if;
                insert into {{schema}}.{{JobEndTable}} (job_table, job_id, state, scope, platform, subject, system, caller_scope, credential, ended, error_code,
                  error_kind, attempts, may_have_reached, discard, discard_input, sealed, member, access, guest, bound, holder, caller_holder, every_holder)
                  values (p_jobs, p_job, 'pending_discard', {{schema}}.levee_scope(), {{schema}}.levee_platform(), current_setting('levee.subject', true),
                    coalesce(current_setting('levee.system', true), '') = 'on', p_caller_scope, p_credential, p_ended, p_code, p_kind, p_attempts, v_reached,
                    p_discard, p_input, p_sealed, coalesce(current_setting('levee.membered', true), '') = 'on',
                    nullif(coalesce(current_setting('levee.access', true), ''), '')::jsonb, coalesce(current_setting('levee.guest', true), '') = 'on',
                    nullif(coalesce(current_setting('levee.job_bound', true), ''), '')::jsonb, nullif({{schema}}.levee_holder(), ''),
                    nullif(coalesce(current_setting('levee.caller_holder', true), ''), ''), {{schema}}.levee_holders_any())
                  on conflict do nothing;
                return (select to_jsonb(e) from {{schema}}.{{JobEndTable}} e where e.job_table = p_jobs and e.job_id = p_job);
              end $$;
            -- An end, read and never changed.
            create or replace function {{schema}}.levee_job_end_find(p_jobs regclass, p_job bigint) returns jsonb
              language plpgsql stable security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_job_end_guard('{{OwnJobEnds}}');
                return (select to_jsonb(e) from {{schema}}.{{JobEndTable}} e where e.job_table = p_jobs and e.job_id = p_job);
              end $$;
            -- A discard's unit, before its handler: the pending end, locked until it commits, as its own caller in its scope.
            -- False once it's delivered or refused, so a second delivery stops.
            create or replace function {{schema}}.levee_job_end_take(p_jobs regclass, p_job bigint) returns boolean
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_job_end_guard(p_job || '@' || p_jobs::oid);
                perform 1 from {{schema}}.{{JobEndTable}} e
                  where e.job_table = p_jobs and e.job_id = p_job and e.state = 'pending_discard' and {{schema}}.levee_job_end_caller(e) for update;
                return found;
              end $$;
            create or replace function {{schema}}.levee_job_end_delivered(p_jobs regclass, p_job bigint) returns void
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_job_end_guard(p_job || '@' || p_jobs::oid);
                update {{schema}}.{{JobEndTable}} e set state = 'discarded', settled_at = clock_timestamp()
                  where e.job_table = p_jobs and e.job_id = p_job and e.state = 'pending_discard' and {{schema}}.levee_job_end_caller(e);
                if not found then
                  raise exception 'Job %''s discard isn''t pending for this caller', p_job using errcode = 'LVJ01';
                end if;
              end $$;
            -- Levee's own, as the platform: the discard refused for good, or the end refused before any was decided (its caller
            -- not restored as who enqueued it), by a run whose attempt (p_attempted) is still the one running, under its lock,
            -- so a superseded run's refusal loses to its rescuer's end.
            create or replace function {{schema}}.levee_job_end_refuse(p_jobs regclass, p_job bigint, p_attempted timestamptz, p_refused text, p_scope text,
              p_platform boolean, p_subject text, p_system boolean, p_caller_scope text, p_credential text, p_ended text, p_code text, p_kind text,
              p_attempts integer) returns void
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_held boolean;
                v_state text;
                v_attempted timestamptz;
              begin
                perform {{schema}}.levee_job_end_guard('{{OwnJobEnds}}');
                if not {{schema}}.levee_platform() then
                  raise exception 'A job''s discard is refused by Levee alone' using errcode = '42501';
                end if;
                if p_attempted is not null then
                  perform {{schema}}.levee_job_end_hold_of(p_jobs);
                  execute format('select true from %s where id = $1 and state = ''running'' and attempted_at = $2 for share', p_jobs)
                    into v_held using p_job, p_attempted;
                  if v_held is null then
                    raise exception 'Job %''s attempt from % is no longer the one running', p_job, p_attempted using errcode = 'LVJ01';
                  end if;
                elsif exists (select 1 from {{schema}}.levee_process_job_table t where t.job_table = p_jobs) then
                  -- An end Oxbow decided, under the job's end lock as levee_job_end_held takes it: staff's retry either waits for
                  -- this end, or has run the job again, which its run decides.
                  perform pg_advisory_xact_lock({{JobEndLock}}, hashtext(p_jobs::oid::text || '/' || p_job));
                  execute format('select state::text, attempted_at from %s where id = $1', p_jobs) into v_state, v_attempted using p_job;
                  -- An execution staff ran again since the hook was told of it: its end is the new run's to decide.
                  if v_state is not null and nullif(current_setting('levee.job_end_ended', true), '') is not null
                     and v_attempted is distinct from nullif(current_setting('levee.job_end_ended', true), '')::timestamptz then
                    return;
                  end if;
                end if;
                update {{schema}}.{{JobEndTable}} e set state = 'discard_refused', refused = p_refused, settled_at = clock_timestamp()
                  where e.job_table = p_jobs and e.job_id = p_job and e.state = 'pending_discard';
                if not found then
                  if v_state is not null and v_state not in ('cancelled', 'discarded') then
                    return;
                  end if;
                  insert into {{schema}}.{{JobEndTable}} (job_table, job_id, state, scope, platform, subject, system, caller_scope, credential, ended,
                    error_code, error_kind, attempts, refused, settled_at)
                    values (p_jobs, p_job, 'discard_refused', p_scope, p_platform, p_subject, p_system, p_caller_scope, p_credential, p_ended, p_code,
                      p_kind, p_attempts, p_refused, clock_timestamp())
                    on conflict do nothing;
                end if;
              end $$;
            -- Pending ends no run of their job will deliver: its row gone, or final.
            create or replace function {{schema}}.levee_job_end_stranded(p_jobs regclass) returns setof jsonb
              language plpgsql stable security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_job_end_guard('{{OwnJobEnds}}');
                if not {{schema}}.levee_platform() then
                  raise exception 'A job''s stranded ends are read by Levee alone' using errcode = '42501';
                end if;
                perform {{schema}}.levee_job_end_hold_of(p_jobs);
                return query execute format('select to_jsonb(e) from {{schema}}.{{JobEndTable}} e where e.job_table = $1 and e.state = ''pending_discard'' '
                  || 'and not exists (select 1 from %s j where j.id = e.job_id and j.state::text not in (''completed'', ''cancelled'', ''discarded'')) '
                  || 'order by e.at, e.job_id', p_jobs) using p_jobs;
              end $$;
            -- A settled end, kept while its job's row is: Oxbow may run a job again in any state it keeps. A pending one stays
            -- until it's delivered or refused.
            create or replace function {{schema}}.levee_job_end_sweep(p_jobs regclass) returns void
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_job_end_guard('{{OwnJobEnds}}');
                if not {{schema}}.levee_platform() then
                  raise exception 'A job''s ends are swept by Levee alone' using errcode = '42501';
                end if;
                perform {{schema}}.levee_job_end_hold_of(p_jobs);
                execute format('delete from {{schema}}.{{JobEndTable}} e where e.job_table = $1 and e.state <> ''pending_discard'' '
                  || 'and not exists (select 1 from %s j where j.id = e.job_id)', p_jobs) using p_jobs;
                -- A mark is read as long as the job may run or end: kept until its row is gone and no end of it waits to be sent.
                execute format('delete from {{schema}}.{{JobReachedTable}} r where r.job_table = $1 '
                  || 'and not exists (select 1 from %s j where j.id = r.job_id) '
                  || 'and not exists (select 1 from {{schema}}.{{JobEndTable}} e where e.job_table = r.job_table and e.job_id = r.job_id and e.state = ''pending_discard'')',
                  p_jobs) using p_jobs;
              end $$;
            -- A billed send made in a job's run, naming the job; alpha.6.5's writer beside it, for an instance that names none, and
            -- 0.9.0's, for one that names no endpoint's origin.
            create or replace function {{schema}}.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text,
              p_connection text, p_retry_of uuid, p_origin text, p_job_table regclass, p_job bigint)
              returns uuid language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_id uuid := {{schema}}.levee_billed_send_begin(p_id, p_scope, p_subject, p_operation, p_provider, p_action, p_connection, p_retry_of, p_origin);
              begin
                update {{schema}}.{{BilledSendTable}} set job_table = p_job_table, job_id = p_job where id = v_id;
                return v_id;
              end $$;
            drop function if exists {{schema}}.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, regclass, bigint);
            create function {{schema}}.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text,
              p_connection text, p_retry_of uuid, p_job_table regclass, p_job bigint)
              returns uuid language sql
              as $$ select {{schema}}.levee_billed_send_begin(p_id, p_scope, p_subject, p_operation, p_provider, p_action, p_connection, p_retry_of, null, p_job_table, p_job) $$;
            revoke all on function {{schema}}.levee_job_end_hold_of(regclass) from public;
            revoke all on function {{schema}}.levee_job_end_hold(regclass, bigint, timestamptz) from public;
            revoke all on function {{schema}}.levee_job_end_caller({{schema}}.{{JobEndTable}}) from public;
            revoke all on function {{schema}}.levee_job_end_guard(text) from public;
            revoke all on function {{schema}}.levee_job_end_succeed(regclass, bigint, timestamptz) from public;
            revoke all on function {{schema}}.levee_job_end_held(regclass, bigint, timestamptz) from public;
            revoke all on function {{schema}}.levee_job_end_reached_of(regclass, bigint) from public;
            revoke all on function {{schema}}.levee_job_end_reached(regclass, bigint, timestamptz) from public;
            revoke all on function {{schema}}.levee_job_end_reach(regclass, bigint, timestamptz) from public;
            revoke all on function {{schema}}.levee_job_end_decide(regclass, bigint, timestamptz, text, text, text, integer, boolean, text, text, boolean, text, text) from public;
            revoke all on function {{schema}}.levee_job_end_find(regclass, bigint) from public;
            revoke all on function {{schema}}.levee_job_end_take(regclass, bigint) from public;
            revoke all on function {{schema}}.levee_job_end_delivered(regclass, bigint) from public;
            revoke all on function {{schema}}.levee_job_end_refuse(regclass, bigint, timestamptz, text, text, boolean, text, boolean, text, text, text, text, text, integer) from public;
            revoke all on function {{schema}}.levee_job_end_stranded(regclass) from public;
            revoke all on function {{schema}}.levee_job_end_sweep(regclass) from public;
            revoke all on function {{schema}}.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text, regclass, bigint) from public;
            revoke all on function {{schema}}.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, regclass, bigint) from public;
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", JobEndFunctions(schema).Concat(JobReachFunctions(schema)).Concat(JobBilledSendFunctions(schema)))}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>What <c>levee.job_end</c> holds in a transaction of Levee's own bookkeeping of ends.</summary>
    internal const string OwnJobEnds = "levee";

    /// <summary>What the runtime role is granted of a job's mark that its run reached a vendor (0.9.0), apart, as an earlier installation has none.</summary>
    internal static string[] JobReachFunctions(string schema) => [$"{schema}.levee_job_end_reach(regclass, bigint, timestamptz)"];

    /// <summary>What the runtime role is granted of a job's end and a job's billed send: every one of their functions it calls.</summary>
    internal static string[] JobEndFunctions(string schema) =>
    [
        $"{schema}.levee_job_end_hold(regclass, bigint, timestamptz)",
        $"{schema}.levee_job_end_succeed(regclass, bigint, timestamptz)",
        $"{schema}.levee_job_end_reached(regclass, bigint, timestamptz)",
        $"{schema}.levee_job_end_decide(regclass, bigint, timestamptz, text, text, text, integer, boolean, text, text, boolean, text, text)",
        $"{schema}.levee_job_end_find(regclass, bigint)",
        $"{schema}.levee_job_end_take(regclass, bigint)",
        $"{schema}.levee_job_end_delivered(regclass, bigint)",
        $"{schema}.levee_job_end_refuse(regclass, bigint, timestamptz, text, text, boolean, text, boolean, text, text, text, text, text, integer)",
        $"{schema}.levee_job_end_stranded(regclass)",
        $"{schema}.levee_job_end_sweep(regclass)",
        $"{schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, regclass, bigint)",
    ];

    /// <summary>What the runtime role is granted of a job's billed send that names its endpoint's origin (0.10.0), apart, as an earlier installation has none.</summary>
    internal static string[] JobBilledSendFunctions(string schema) => [$"{schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text, regclass, bigint)"];
}
