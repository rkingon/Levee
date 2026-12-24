using Levee.EntityFrameworkCore;

namespace Levee.Events;

/// <summary>
/// The events module's part of the database: each drain's cursor in the audit, what it rejected for good, and the owner's
/// replay of those, as Levee's core made them up to 0.16.0, so its install takes over an installation's objects with every row.
/// Reached by a drain's role alone: its cursor and rejections by the grants declared here, the replay through two functions
/// run as the owner. The runtime role reaches none of it but through staff's functions (0.18.0), from Levee's admin operations
/// alone: each drain's progress, what it rejected (never the event as kept, nor why its receiver said no), and a replay asked.
/// </summary>
internal sealed class EventsSchema : ModuleSchema
{
    public override string Install(string schema) => Places(schema) + "\n" + Replays(schema) + "\n" + Staff(schema);

    public override IReadOnlyList<ModuleFunction> Functions(string schema) =>
        [.. Replay(schema).Select(f => new ModuleFunction(ModuleRole.Drain, f)), .. Admin(schema).Select(f => new ModuleFunction(ModuleRole.Runtime, f))];

    /// <summary>What staff's admin operations call, as a grant names them.</summary>
    internal static string[] Admin(string schema) =>
    [
        $"{schema}.levee_event_admin_drains()", $"{schema}.levee_event_admin_rejected(text, timestamptz, text, text, integer)",
        $"{schema}.levee_event_admin_replay(text, text)",
    ];

    private static string Staff(string schema) => $$"""
            create or replace function {{schema}}.levee_event_admin_guard() returns void
              language plpgsql stable set search_path = {{schema}}, pg_temp
              as $$
              begin
                if coalesce(current_setting('{{StaffAdmin.Setting}}', true), '') <> '{{StaffAdmin.Mark}}' or not coalesce({{schema}}.levee_platform(), false) then
                  raise exception 'The drains are administered by Levee''s staff operations alone' using errcode = '42501';
                end if;
              end $$;
            revoke all on function {{schema}}.levee_event_admin_guard() from public;
            -- Each drain's place as its cursor keeps it, with the time of the record it names where that's a record (never a
            -- pass's end, nor a cursor not yet past any), and what it rejected and was asked to deliver again.
            create or replace function {{schema}}.levee_event_admin_drains() returns setof jsonb
              language plpgsql stable security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_event_admin_guard();
                return query select jsonb_build_object('drain', c.drain, 'phase', case when c.pass is not null then 'pass' else c.phase end,
                    'txid', c.txid::text, 'id', c.id, 'before_at', case when c.before_at = '-infinity' then null else c.before_at end,
                    'pass_txid', c.pass_txid::text, 'pass_id', c.pass_id,
                    'in_flight', c.pending_txid is not null or c.pending_at is not null or c.pass_pending_txid is not null,
                    'at', (select a.at from {{schema}}.{{LeveeSchema.AuditTable}} a
                      where a.id = case when c.pass is not null then c.pass_id else c.id end),
                    'rejected', (select count(*) from {{schema}}.{{LeveeSchema.EventRejectedTable}} r where r.drain = c.drain),
                    'asked', (select count(*) from {{schema}}.{{LeveeSchema.EventReplayTable}} q where q.drain = c.drain))
                  from {{schema}}.{{LeveeSchema.EventCursorTable}} c
                  order by c.drain;
              end $$;
            -- What drains rejected, newest first, a page at a time below (p_before_at, p_before_drain, p_before_event), a rejection's
            -- whole key: which event, never why.
            drop function if exists {{schema}}.levee_event_admin_rejected(text, timestamptz, text, integer);
            create or replace function {{schema}}.levee_event_admin_rejected(p_drain text, p_before_at timestamptz, p_before_drain text, p_before_event text,
              p_take integer)
              returns setof jsonb
              language plpgsql stable security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_event_admin_guard();
                return query select jsonb_build_object('drain', r.drain, 'event_id', r.event_id, 'source', r.source, 'at', r.at,
                    'event', r.event ->> 'event', 'kind', r.event ->> 'kind', 'operation', r.event ->> 'operation', 'scope', r.event ->> 'scope',
                    'occurred_at', r.event ->> 'at',
                    'asked', exists (select 1 from {{schema}}.{{LeveeSchema.EventReplayTable}} q where q.drain = r.drain and q.event_id = r.event_id))
                  from {{schema}}.{{LeveeSchema.EventRejectedTable}} r
                  where (p_drain is null or r.drain = p_drain)
                    and (p_before_at is null or (r.at, r.drain, r.event_id) < (p_before_at, p_before_drain, p_before_event))
                  order by r.at desc, r.drain desc, r.event_id desc
                  limit least(greatest(p_take, 0), 100);
              end $$;
            -- A rejected event asked of its drain again, as the owner's LeveeSchema.ReplayRejected asks: requested, asked already, or none such.
            create or replace function {{schema}}.levee_event_admin_replay(p_drain text, p_event_id text) returns text
              language plpgsql volatile security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_event_admin_guard();
                perform 1 from {{schema}}.{{LeveeSchema.EventRejectedTable}} r where r.drain = p_drain and r.event_id = p_event_id for key share;
                if not found then
                  return 'not_found';
                end if;
                insert into {{schema}}.{{LeveeSchema.EventReplayTable}} (drain, event_id) values (p_drain, p_event_id) on conflict do nothing;
                return case when found then 'requested' else 'asked' end;
              end $$;
            """;

    // The cursor moves; a rejection is added, and settled only through the replay's function, as the owner.
    public override IReadOnlyList<ModuleTable> GrantedTables(string schema) =>
    [
        new(ModuleRole.Drain, $"{schema}.{LeveeSchema.EventCursorTable}", TablePrivileges.Select | TablePrivileges.Insert | TablePrivileges.Update),
        new(ModuleRole.Drain, $"{schema}.{LeveeSchema.EventRejectedTable}", TablePrivileges.Select | TablePrivileges.Insert),
    ];

    /// <summary>What a drain's role runs of the replay, as a grant names them.</summary>
    private static string[] Replay(string schema) =>
        [$"{schema}.levee_event_replay_take(text, text, integer)", $"{schema}.levee_event_replay_settle(text, text[], text)"];

    /// <summary>
    /// Each drain's place in the audit (0.0.1-alpha.5, its snapshot and batch in flight in 0.10.0, its pass in 0.11.0, its batch's
    /// failures in 0.22.0) and what it rejected for good (0.10.0).
    /// </summary>
    private static string Places(string schema) => $"""
            -- Each drain's own place in the audit: none of the runtime role's, granted to a drain's role alone (LeveeSchema.DrainGrants).
            create table if not exists {schema}.{LeveeSchema.EventCursorTable} (
              drain text primary key,
              txid xid8 not null default '0',
              id uuid not null default '00000000-0000-0000-0000-000000000000'
            );
            -- A drain from now skips what its starting snapshot saw committed; a batch in flight is delivered again, exactly, after a lost answer.
            alter table {schema}.{LeveeSchema.EventCursorTable}
              add column if not exists since pg_snapshot,
              add column if not exists phase text not null default 'txid' check (phase in ('before', 'txid')),
              add column if not exists before_at timestamptz not null default '-infinity',
              add column if not exists pending_at timestamptz,
              add column if not exists pending_txid xid8,
              add column if not exists pending_id uuid;
            -- A drain's pass (0.11.0): the snapshot it reads up to, the last record it delivered and its batch in flight. What
            -- commits past a transaction still running is read without waiting for it, and that transaction's records once it
            -- commits. txid, id and since move only as a pass ends, so they stay what a worker from before reads by.
            alter table {schema}.{LeveeSchema.EventCursorTable}
              add column if not exists pass pg_snapshot,
              add column if not exists pass_txid xid8,
              add column if not exists pass_id uuid,
              add column if not exists pass_pending_txid xid8,
              add column if not exists pass_pending_id uuid;
            -- A pass's place and its batch in flight each a record's (txid, id), and neither without the pass's snapshot: a pass
            -- cleared by hand is cleared whole, or not at all.
            do $levee$
            begin
              if not exists (select 1 from pg_constraint c where c.conrelid = '{schema}.{LeveeSchema.EventCursorTable}'::regclass and c.conname = 'levee_event_cursor_pass') then
                alter table {schema}.{LeveeSchema.EventCursorTable} add constraint levee_event_cursor_pass
                  check ((pass_txid is null) = (pass_id is null) and (pass_pending_txid is null) = (pass_pending_id is null)
                    and (pass is not null or (pass_txid is null and pass_pending_txid is null)));
              end if;
            end $levee$;
            -- The batch in flight's consecutive transient failures (0.22.0), what a drain capping its attempts counts, and whether it
            -- was last sent an event at a time: reset by the trigger below as the batch in flight changes, so each is only its batch's.
            alter table {schema}.{LeveeSchema.EventCursorTable}
              add column if not exists failures integer not null default 0,
              add column if not exists failure text,
              add column if not exists failed_at timestamptz,
              add column if not exists alone boolean not null default false;
            -- What a drain rejected for good (a payload its receiver refuses whatever it's sent): skipped, kept here to read and send again by hand.
            create table if not exists {schema}.{LeveeSchema.EventRejectedTable} (
              drain text not null,
              event_id text not null,
              source text not null,
              reason text not null,
              at timestamptz not null default now(),
              event jsonb not null,
              primary key (drain, event_id)
            );
            """;

    /// <summary>
    /// A drain's rejected events asked for again (0.10.0). The owner asks (<see cref="LeveeSchema.ReplayRejected"/>); the
    /// drain's role reaches the requests only through two functions run as the owner, so it can deliver and settle what was
    /// asked and can neither ask itself nor erase a rejection nobody asked about. A batch is marked pending before it's
    /// delivered, so a retry after a lost answer delivers exactly it again, as the cursor's batch in flight is.
    /// </summary>
    private static string Replays(string schema) => $$"""
            {{LeveeSchema.EventReplayRequests(schema)}}
            -- The batch pending for the drain and source, or, with none, the next p_size asked, marked pending first: fresh says
            -- which, since only a fresh batch is still to be decided on.
            create or replace function {{schema}}.levee_event_replay_take(p_drain text, p_source text, p_size integer)
              returns table (event_id text, event jsonb, fresh boolean) language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              #variable_conflict use_column
              declare v_fresh boolean := false;
              begin
                -- An earlier worker is refused here too, since a replay is the first thing its run delivers.
                if exists (select 1 from {{schema}}.{{LeveeSchema.EventCursorTable}} c where c.drain = p_drain and c.pass is not null) then
                  {{PassRefused("p_drain")}}
                end if;
                -- A pass's batch in flight is delivered again first, whichever worker runs the drain.
                if exists (select 1 from {{schema}}.{{LeveeSchema.EventCursorTable}} c where c.drain = p_drain and c.pass_pending_txid is not null) then
                  return;
                end if;
                if not exists (select 1 from {{schema}}.{{LeveeSchema.EventReplayTable}} q join {{schema}}.{{LeveeSchema.EventRejectedTable}} r on r.drain = q.drain and r.event_id = q.event_id
                               where q.drain = p_drain and r.source = p_source and q.pending) then
                  update {{schema}}.{{LeveeSchema.EventReplayTable}} q set pending = true
                    where q.drain = p_drain and q.event_id in (
                      select n.event_id from {{schema}}.{{LeveeSchema.EventReplayTable}} n
                        join {{schema}}.{{LeveeSchema.EventRejectedTable}} r on r.drain = n.drain and r.event_id = n.event_id
                      where n.drain = p_drain and r.source = p_source
                      order by n.requested_at, n.event_id limit p_size);
                  v_fresh := true;
                end if;
                return query select q.event_id, r.event, v_fresh from {{schema}}.{{LeveeSchema.EventReplayTable}} q
                  join {{schema}}.{{LeveeSchema.EventRejectedTable}} r on r.drain = q.drain and r.event_id = q.event_id
                  where q.drain = p_drain and r.source = p_source and q.pending
                  order by q.event_id;
              end $$;
            -- Only what was asked is settled. Delivered, or no longer the drain's (no reason): no longer rejected. Rejected again:
            -- at rest with its new reason, the event as it was first kept, until the owner asks again.
            create or replace function {{schema}}.levee_event_replay_settle(p_drain text, p_event_ids text[], p_reason text)
              returns void language sql security definer set search_path = {{schema}}, pg_temp
              as $$
                update {{schema}}.{{LeveeSchema.EventRejectedTable}} r set reason = p_reason, at = now()
                  from {{schema}}.{{LeveeSchema.EventReplayTable}} q
                  where p_reason is not null and q.drain = r.drain and q.event_id = r.event_id and r.drain = p_drain and r.event_id = any (p_event_ids);
                delete from {{schema}}.{{LeveeSchema.EventRejectedTable}} r
                  using {{schema}}.{{LeveeSchema.EventReplayTable}} q
                  where p_reason is null and q.drain = r.drain and q.event_id = r.event_id and r.drain = p_drain and r.event_id = any (p_event_ids);
                delete from {{schema}}.{{LeveeSchema.EventReplayTable}} where drain = p_drain and event_id = any (p_event_ids);
              $$;
            -- Postgres grants a new function to PUBLIC: these run as the owner, so only a drain's role may call them (LeveeSchema.DrainGrants).
            revoke all on function {{Replay(schema)[0]}} from public;
            revoke all on function {{Replay(schema)[1]}} from public;
            -- A worker from before 0.11.0 reads below the oldest running transaction and would advance over a pass's place: it's
            -- refused while a pass is open, here and at the replay's take, before it delivers anything, and runs again where it may. Made last, in one statement:
            -- a drain reads by passes once this trigger exists, so everything a pass needs, the replay's wait included, is in place.
            create or replace function {{schema}}.levee_event_cursor_passes() returns trigger
              language plpgsql set search_path = {{schema}}, pg_temp
              as $$
              begin
                if NEW.pass is not null then
                  {{PassRefused("NEW.drain")}}
                end if;
                -- A batch's failures are its own, whichever worker moved the batch in flight on (one from before 0.22.0 too).
                if (NEW.pending_txid, NEW.pending_id, NEW.pending_at, NEW.pass_pending_txid, NEW.pass_pending_id)
                   is distinct from (OLD.pending_txid, OLD.pending_id, OLD.pending_at, OLD.pass_pending_txid, OLD.pass_pending_id) then
                  NEW.failures := 0;
                  NEW.failure := null;
                  NEW.failed_at := null;
                  NEW.alone := false;
                end if;
                return NEW;
              end $$;
            revoke all on function {{schema}}.levee_event_cursor_passes() from public;
            create or replace trigger levee_event_cursor_passes before update on {{schema}}.{{LeveeSchema.EventCursorTable}}
              for each row execute function {{schema}}.levee_event_cursor_passes();
            """;

    /// <summary>A worker that doesn't say it reads by passes refused, wherever it would first act on a drain whose pass is open.</summary>
    private static string PassRefused(string drain) => $$"""
        if coalesce(current_setting('{{EventFacts.DrainPasses}}', true), '') <> 'on' then
                    raise exception 'The drain %''s cursor is in the middle of a pass, and a worker from before Levee 0.11.0 can''t read it', {{drain}}
                      using hint = 'Fix: run every process that works the drains'' queue on Levee 0.11.0 or later. To go back to an earlier '
                        || 'Levee, let a 0.11.0 worker end the pass first (events.md, The cursor).';
                  end if;
        """;
}
