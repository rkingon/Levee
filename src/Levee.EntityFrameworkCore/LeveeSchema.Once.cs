namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>The markers of effects done once (<c>Acts.Once</c>, <see cref="IExternalEffects"/>), one per scope, effect and key.</summary>
    internal const string OnceTable = "levee_once";

    /// <summary>How long a marker that ended is kept: a run under its key within it does nothing again.</summary>
    internal const string OnceKept = "30 days";

    /// <summary>
    /// The once markers (0.9.0). The runtime role reads them, held to its scope as the billed sends are, and writes them only
    /// through their writers, each in a transaction of its own beside the operation's (the claim, its hand-off, its end), held
    /// to the transaction's scope; and the platform's settlement, in its operation's own transaction. A claim is fenced by its
    /// token and a lease, and each change of a marker moves its turn, so a run that lost its claim, or read a marker another
    /// changed since, writes nothing. A pending marker is never swept.
    /// </summary>
    private static string Once(string schema) => $$"""
            create table if not exists {{schema}}.{{OnceTable}} (
              id uuid primary key,
              scope text,
              effect text not null,
              key text not null,
              state text not null check (state in ('pending', 'landed', 'unsent')),
              connection text,
              origin text,
              claim uuid,
              claimed_until timestamptz,
              handed_at timestamptz,
              resend_after timestamptz,
              turn bigint not null default 0,
              at timestamptz not null,
              ended_at timestamptz,
              expires_at timestamptz,
              job_table regclass,
              job_id bigint,
              constraint {{OnceTable}}_effect unique nulls not distinct (scope, effect, key)
            );
            -- The holder whose effect it marks (0.17.0), part of its key: one holder's landed effect is never another's. A marker
            -- from before holds none, as the run that made it did.
            alter table {{schema}}.{{OnceTable}} add column if not exists holder text not null default '';
            alter table {{schema}}.{{OnceTable}} add column if not exists every_holder boolean not null default coalesce(current_setting('levee.holders', true), '') = 'any';
            {{LedgerKeyColumns(schema, OnceTable, "scope", "holder", "every_holder", "effect", "key")}}
            -- Unique by the whole key's ledger_key alone (0.17.2), a null scope (the platform's) apart from every other, as one: an
            -- earlier key, the holder's whole (0.17.0) or its holder_key (0.17.1), is replaced by it at once.
            do $levee$
            begin
              if not exists (select 1 from pg_catalog.pg_constraint c join pg_catalog.pg_attribute a on a.attrelid = c.conrelid and c.conkey = array[a.attnum]
                             where c.conrelid = '{{schema}}.{{OnceTable}}'::regclass and c.conname = '{{OnceTable}}_effect' and a.attname = 'ledger_key') then
                alter table {{schema}}.{{OnceTable}} drop constraint if exists {{OnceTable}}_effect,
                  add constraint {{OnceTable}}_effect unique nulls not distinct (ledger_key);
              end if;
            end $levee$;
            create index if not exists {{OnceTable}}_expires_at on {{schema}}.{{OnceTable}} (expires_at) where expires_at is not null;
            create index if not exists {{OnceTable}}_job on {{schema}}.{{OnceTable}} (job_table, job_id) where job_id is not null;
            create index if not exists {{OnceTable}}_pending on {{schema}}.{{OnceTable}} (at, id) where state = 'pending';
            alter table {{schema}}.{{OnceTable}} enable row level security;
            alter table {{schema}}.{{OnceTable}} force row level security;
            -- Read as the billed sends are; written by the writers below alone, each holding itself to the transaction's scope,
            -- and settled and swept by the platform alone.
            drop policy if exists levee_once_read on {{schema}}.{{OnceTable}};
            create policy levee_once_read on {{schema}}.{{OnceTable}} for select
              using ({{schema}}.levee_platform() or (scope = {{schema}}.levee_scope() and not {{schema}}.levee_parent_level()));
            drop policy if exists levee_once_insert on {{schema}}.{{OnceTable}};
            create policy levee_once_insert on {{schema}}.{{OnceTable}} for insert
              with check (scope is not distinct from {{schema}}.levee_billed_send_scope());
            drop policy if exists levee_once_update on {{schema}}.{{OnceTable}};
            create policy levee_once_update on {{schema}}.{{OnceTable}} for update
              using ({{schema}}.levee_platform() or scope is not distinct from {{schema}}.levee_billed_send_scope())
              with check ({{schema}}.levee_platform() or scope is not distinct from {{schema}}.levee_billed_send_scope());
            drop policy if exists levee_once_delete on {{schema}}.{{OnceTable}};
            create policy levee_once_delete on {{schema}}.{{OnceTable}} for delete using ({{schema}}.levee_platform());
            {{Admit($"{schema}.{OnceTable}", schema, "select")}}

            -- The marker made and claimed, or how it was found. Unsent, or claimed and never handed over by a run whose lease
            -- ran out, it's taken over: nothing of it reached anyone. Handed over and held no longer, it's the caller's to
            -- reconcile, by a read, before anything is sent again.
            create or replace function {{schema}}.levee_once_claim(p_scope text, p_effect text, p_key text, p_connection text, p_origin text,
              p_lease interval, p_job_table regclass, p_job bigint) returns jsonb
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_scope text := {{schema}}.levee_billed_send_scope();
              declare v_holder text := {{schema}}.levee_holder();
              declare v_ledger_key bytea := {{schema}}.levee_ledger_key(v_scope, v_holder, {{schema}}.levee_holders_any()::text, p_effect, p_key);
              declare v_now timestamptz := clock_timestamp();
              declare v_claim uuid := gen_random_uuid();
              declare m {{schema}}.{{OnceTable}};
              begin
                if p_scope is distinct from v_scope or {{schema}}.levee_parent_level() then
                  raise exception 'A once marker is kept in its own transaction''s scope, not %', coalesce(p_scope, 'every scope''s') using errcode = '42501';
                end if;
                -- Again only where the marker went between the insert and its read (swept).
                loop
                  insert into {{schema}}.{{OnceTable}} (id, scope, holder, every_holder, effect, key, state, connection, origin, claim, claimed_until, at, job_table, job_id)
                    values (gen_random_uuid(), v_scope, v_holder, {{schema}}.levee_holders_any(), p_effect, p_key, 'pending', p_connection, p_origin, v_claim, v_now + p_lease, v_now, p_job_table, p_job)
                    on conflict on constraint {{OnceTable}}_effect do nothing
                    returning * into m;
                  if found then
                    return jsonb_build_object('found', 'claimed', 'id', m.id, 'claim', v_claim, 'turn', m.turn);
                  end if;
                  select * into m from {{schema}}.{{OnceTable}} o where o.ledger_key = v_ledger_key for update;
                  exit when found;
                  -- Neither inserted nor read: gone since (swept), so claimed again, or another scope's, refused.
                  insert into {{schema}}.{{OnceTable}} as o (id, scope, holder, every_holder, effect, key, state, connection, origin, claim, claimed_until, at, job_table, job_id)
                    values (gen_random_uuid(), v_scope, v_holder, {{schema}}.levee_holders_any(), p_effect, p_key, 'pending', p_connection, p_origin, v_claim, v_now + p_lease, v_now, p_job_table, p_job)
                    on conflict on constraint {{OnceTable}}_effect do update set ledger_key = excluded.ledger_key
                      where {{schema}}.levee_ledger_taken((o.scope, o.holder, o.every_holder, o.effect, o.key) is distinct from (excluded.scope, excluded.holder, excluded.every_holder, excluded.effect, excluded.key),
                        format('Once marker %s of %s is held under another key with the same ledger key', p_key, p_effect))
                    returning * into m;
                  if found then
                    return jsonb_build_object('found', 'claimed', 'id', m.id, 'claim', v_claim, 'turn', m.turn);
                  end if;
                end loop;
                -- Another key's marker under this one's ledger_key (two keys of one SHA-256): neither claimed nor read.
                if (m.scope, m.holder, m.every_holder, m.effect, m.key) is distinct from (v_scope, v_holder, {{schema}}.levee_holders_any(), p_effect, p_key) then
                  raise exception 'Once marker % of % is held under another key with the same ledger key', p_key, p_effect;
                end if;
                if m.state = 'landed' then
                  return jsonb_build_object('found', 'landed', 'id', m.id, 'turn', m.turn, 'connection', m.connection, 'origin', m.origin);
                end if;
                if m.state = 'pending' and m.claimed_until > v_now then
                  return jsonb_build_object('found', 'in_flight', 'id', m.id, 'turn', m.turn);
                end if;
                if m.state = 'unsent' or m.handed_at is null then
                  update {{schema}}.{{OnceTable}} set state = 'pending', connection = p_connection, origin = p_origin, claim = v_claim,
                    claimed_until = v_now + p_lease, handed_at = null, ended_at = null, expires_at = null, job_table = p_job_table, job_id = p_job,
                    turn = turn + 1
                    where id = m.id returning turn into m.turn;
                  return jsonb_build_object('found', 'claimed', 'id', m.id, 'claim', v_claim, 'turn', m.turn);
                end if;
                return jsonb_build_object('found', 'reconcile', 'id', m.id, 'claim', m.claim, 'turn', m.turn, 'connection', m.connection, 'origin', m.origin);
              end $$;
            -- The claim held as something of it is handed over, with a lease that outlasts the hand-off's answer: false once lost.
            -- Nothing is sent again under it before p_wait has passed, however its claim ends: the hand-off may still be at the
            -- vendor until then.
            create or replace function {{schema}}.levee_once_hand(p_id uuid, p_claim uuid, p_lease interval, p_wait interval) returns boolean
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                update {{schema}}.{{OnceTable}} set handed_at = clock_timestamp(), claimed_until = greatest(claimed_until, clock_timestamp() + p_lease),
                  resend_after = greatest(resend_after, clock_timestamp() + p_wait), turn = turn + 1
                  where id = p_id and claim = p_claim and state = 'pending' and claimed_until > clock_timestamp()
                    and scope is not distinct from {{schema}}.levee_billed_send_scope() and holder = {{schema}}.levee_holder() and every_holder = {{schema}}.levee_holders_any();
                return found;
              end $$;
            -- A marker found to reconcile, claimed once its read said absent: only as it was found, held by no run, and past the
            -- wait of its every hand-off.
            create or replace function {{schema}}.levee_once_reclaim(p_id uuid, p_turn bigint, p_lease interval, p_job_table regclass, p_job bigint)
              returns uuid
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_claim uuid := gen_random_uuid();
              begin
                update {{schema}}.{{OnceTable}} set claim = v_claim, claimed_until = clock_timestamp() + p_lease, handed_at = null,
                  job_table = p_job_table, job_id = p_job, turn = turn + 1
                  where id = p_id and turn = p_turn and state = 'pending' and (claimed_until is null or claimed_until <= clock_timestamp())
                    and (resend_after is null or resend_after <= clock_timestamp())
                    and scope is not distinct from {{schema}}.levee_billed_send_scope() and holder = {{schema}}.levee_holder() and every_holder = {{schema}}.levee_holders_any();
                return case when found then v_claim end;
              end $$;
            -- The marker's end under its claim, its claim let go; with none, a marker no run holds, found landed by its read.
            create or replace function {{schema}}.levee_once_end(p_id uuid, p_claim uuid, p_state text) returns boolean
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                if p_state is null or p_state not in ('pending', 'landed', 'unsent') or (p_claim is null and p_state <> 'landed') then
                  raise exception 'A once marker ends pending, landed or unsent under its claim, or landed by its read' using errcode = '22023';
                end if;
                update {{schema}}.{{OnceTable}} set state = p_state, claim = null, claimed_until = null, turn = turn + 1,
                  ended_at = case when p_state = 'pending' then null else clock_timestamp() end,
                  expires_at = case when p_state = 'pending' then null else clock_timestamp() + interval '{{OnceKept}}' end
                  where id = p_id and state = 'pending' and scope is not distinct from {{schema}}.levee_billed_send_scope() and holder = {{schema}}.levee_holder() and every_holder = {{schema}}.levee_holders_any()
                    and (claim = p_claim or (p_claim is null and (claimed_until is null or claimed_until <= clock_timestamp())));
                return found;
              end $$;
            -- The platform's operator, in its own operation's transaction: a pending marker no run holds, as the vendor's side says.
            create or replace function {{schema}}.levee_once_settle(p_id uuid, p_landed boolean) returns boolean
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                if not {{schema}}.levee_platform() then
                  raise exception 'A once marker is settled by the platform alone' using errcode = '42501';
                end if;
                update {{schema}}.{{OnceTable}} set state = case when p_landed then 'landed' else 'unsent' end, claim = null, claimed_until = null,
                  turn = turn + 1, ended_at = clock_timestamp(), expires_at = clock_timestamp() + interval '{{OnceKept}}'
                  where id = p_id and state = 'pending' and (claimed_until is null or claimed_until <= clock_timestamp());
                return found;
              end $$;
            -- Markers past their keeping, as the platform sweeps them: one made in a job's run once its job's end is recorded (it
            -- says whether the effect may have reached), or once its row in p_jobs, a table its caller holds to the owner's, is gone.
            create or replace function {{schema}}.levee_once_sweep(p_jobs regclass) returns void
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                if not {{schema}}.levee_platform() then
                  raise exception 'Once markers are swept by the platform alone' using errcode = '42501';
                end if;
                delete from {{schema}}.{{OnceTable}} o where o.expires_at <= clock_timestamp()
                  and (o.job_id is null or exists (select 1 from {{schema}}.{{JobEndTable}} e where e.job_table = o.job_table and e.job_id = o.job_id));
                if p_jobs is not null then
                  execute format('delete from {{schema}}.{{OnceTable}} o where o.expires_at <= clock_timestamp() and o.job_table = $1 '
                    || 'and not exists (select 1 from %s j where j.id = o.job_id)', p_jobs) using p_jobs;
                end if;
              end $$;
            revoke all on function {{schema}}.levee_once_claim(text, text, text, text, text, interval, regclass, bigint) from public;
            revoke all on function {{schema}}.levee_once_hand(uuid, uuid, interval, interval) from public;
            revoke all on function {{schema}}.levee_once_reclaim(uuid, bigint, interval, regclass, bigint) from public;
            revoke all on function {{schema}}.levee_once_end(uuid, uuid, text) from public;
            revoke all on function {{schema}}.levee_once_settle(uuid, boolean) from public;
            revoke all on function {{schema}}.levee_once_sweep(regclass) from public;
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", OnceFunctions(schema))}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>What the runtime role is granted of the once markers: every writer but the sweep, which is the platform's own.</summary>
    internal static string[] OnceFunctions(string schema) =>
    [
        $"{schema}.levee_once_claim(text, text, text, text, text, interval, regclass, bigint)",
        $"{schema}.levee_once_hand(uuid, uuid, interval, interval)",
        $"{schema}.levee_once_reclaim(uuid, bigint, interval, regclass, bigint)",
        $"{schema}.levee_once_end(uuid, uuid, text)",
        $"{schema}.levee_once_settle(uuid, boolean)",
    ];
}
