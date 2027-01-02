using Levee.EntityFrameworkCore;

namespace Levee.Inbound;

/// <summary>
/// The inbound module's part of the database: the inbox, what a delivery's processing decided, each polled connection's cursor
/// and each held socket's claim, reached by the runtime role through their functions alone. The same SQL Levee's core installed
/// up to 0.16.0, so its install takes over an installation's tables with every row, and its queued work as it was.
/// </summary>
internal sealed class InboundSchema : ModuleSchema
{
    /// <summary>The module's name, as its package declares it.</summary>
    public const string Name = "inbound";

    /// <summary>
    /// The module's schema's version, as its package declares it: raised whenever its install makes something new. 5 ends a
    /// partition's deliveries still to process as it's ended, and holds a replay to its partition's fence.
    /// </summary>
    public const int Version = 5;

    /// <summary>What a delivery its partition's ending settled says, beside its code (<see cref="LeveeErrors.PartitionEnded"/>).</summary>
    internal const string EndedReason = "Its partition was ended before it was processed.";

    public override string Install(string schema) => Inbox(schema) + "\n" + Admin(schema) + "\n" + Ending(schema);

    /// <summary>
    /// A partition's deliveries still to process ended as it's ended (version 5), by core's <c>levee_partition_end</c> alone, so
    /// granted to no one: each bound to it, any scope of it, or a platform's handed to it, settled refused with the ended
    /// partition's code, as its job records a write the ended partition refuses. Its payload and what it decided are kept for the
    /// source's sweep, as any refused delivery's. One a job is running has its next write refused at open, and its settle is
    /// answered quietly; one whose write is on the wire holds the partition until it commits, so it's settled after.
    /// </summary>
    private static string Ending(string schema) => $$"""
        create or replace function {{schema}}.levee_partition_end_inbound(p_partition text) returns void language plpgsql volatile security definer
          set search_path = {{schema}}, pg_temp
          as $$
          begin
            update {{schema}}.{{InboundTable}} r set state = 'refused', code = '{{LeveeErrors.PartitionEnded}}', reason = '{{EndedReason}}', settled_at = clock_timestamp()
              where r.state = 'pending' and ({{LeveeSchema.InPartition("r.bound_scope", "p_partition")}}
                or r.{{InboundPartitionColumn}} = p_partition or r.{{InboundHandedColumn}} = p_partition);
          end $$;
        revoke all on function {{schema}}.levee_partition_end_inbound(text) from public;
        """;

    public override IReadOnlyList<ModuleFunction> Functions(string schema) =>
        [.. InboundFunctions(schema).Concat(InboundPollFunctions(schema)).Concat(InboundSocketFunctions(schema)).Concat(AdminFunctions(schema))
            .Select(f => new ModuleFunction(ModuleRole.Runtime, f))];

    /// <summary>What staff's admin operations call (0.18.0), each refusing a transaction Levee's own hasn't marked.</summary>
    internal static string[] AdminFunctions(string schema) =>
    [
        $"{schema}.levee_inbound_admin_list(text, text, text, timestamptz, uuid, integer, jsonb)",
        $"{schema}.levee_inbound_admin_replay(uuid, text, jsonb, regclass, jsonb)",
    ];

    /// <summary>
    /// Staff's reach into every delivery, from Levee's admin operations alone: what a person may see of each (never its
    /// payload, its key or what a hook said of it), and a replay of one by its source within that source's window.
    /// </summary>
    private static string Admin(string schema) => $$"""
        create or replace function {{schema}}.levee_inbound_admin_guard() returns void
          language plpgsql stable set search_path = {{schema}}, pg_temp
          as $$
          begin
            if coalesce(current_setting('{{StaffAdmin.Setting}}', true), '') <> '{{StaffAdmin.Mark}}' or not coalesce({{schema}}.levee_platform(), false) then
              raise exception 'Every delivery is administered by Levee''s staff operations alone' using errcode = '42501';
            end if;
          end $$;
        -- Replayable: settled other than processed, its payload kept, its source still configured and within its window
        -- (p_windows, each source's in seconds), whether or not the sweep has come by yet.
        create or replace function {{schema}}.levee_inbound_admin_replayable(r {{schema}}.{{InboundTable}}, p_windows jsonb) returns boolean
          language sql stable set search_path = {{schema}}, pg_temp
          as $$ select r.state not in ('pending', 'processed') and r.payload is not null and coalesce(p_windows ? r.source, false)
                   and not {{schema}}.levee_inbound_ended(r)
                   and (r.settled_at is null
                     or r.settled_at + make_interval(secs => (p_windows ->> r.source)::double precision) > clock_timestamp()) $$;
        -- Newest first, a page at a time below (p_before_at, p_before_id); every scope's, parent's, partition's and holder's.
        create or replace function {{schema}}.levee_inbound_admin_list(p_source text, p_scope text, p_state text, p_before_at timestamptz,
          p_before_id uuid, p_take integer, p_windows jsonb) returns setof jsonb
          language plpgsql stable security definer set search_path = {{schema}}, pg_temp
          as $$
          begin
            perform {{schema}}.levee_inbound_admin_guard();
            return query select jsonb_build_object('id', r.id, 'source', r.source, 'connection', r.connection, 'key_kind', r.key_kind,
                'state', r.state, 'code', r.code, 'attempts', r.attempts, 'max_attempts', r.max_attempts, 'via', r.via,
                'received_at', r.received_at, 'last_received_at', r.last_received_at, 'settled_at', r.settled_at,
                'reopened', r.{{InboundReopenedColumn}}, 'scope', r.bound_scope, 'parent', r.bound_parent,
                'partition', r.{{InboundPartitionColumn}}, 'holder', r.{{InboundHolderColumn}}, 'handed_to', r.{{InboundHandedColumn}},
                'replayable', {{schema}}.levee_inbound_admin_replayable(r, p_windows))
              from {{schema}}.{{InboundTable}} r
              where (p_source is null or r.source = p_source) and (p_scope is null or r.bound_scope = p_scope)
                and (p_state is null or r.state = p_state)
                and (p_before_at is null or (r.received_at, r.id) < (p_before_at, p_before_id))
              order by r.received_at desc, r.id desc
              limit least(greatest(p_take, 0), 100);
          end $$;
        -- One delivery, named with its source, processed again under the binding it was accepted with, whoever's it is.
        create or replace function {{schema}}.levee_inbound_admin_replay(p_receipt uuid, p_source text, p_windows jsonb, p_jobs regclass, p_queues jsonb)
          returns text
          language plpgsql security definer set search_path = {{schema}}, pg_temp
          as $$
          declare r {{schema}}.{{InboundTable}};
          declare v_partition text;
          begin
            perform {{schema}}.levee_inbound_admin_guard();
            -- Its partition held before its row, which an ending settles: an ended one's is refused, one ending waits for it.
            select {{schema}}.levee_inbound_partition(d) into v_partition from {{schema}}.{{InboundTable}} d where d.id = p_receipt and d.source = p_source;
            {{LeveeSchema.PartitionFenced(schema, "v_partition")}}
            select * into r from {{schema}}.{{InboundTable}} i where i.id = p_receipt and i.source = p_source for update;
            if not found then
              return 'not_found';
            end if;
            if {{schema}}.levee_inbound_partition(r) is distinct from v_partition then
              raise exception 'Delivery %''s binding changed as it was replayed', r.id using errcode = '40001';
            end if;
            if r.state = 'pending' then
              return 'unfinished';
            end if;
            if r.state = 'processed' then
              return 'processed';
            end if;
            if not coalesce(p_windows ? r.source, false) or not coalesce(p_queues ? r.source, false) then
              return 'unknown_source';
            end if;
            if not {{schema}}.levee_inbound_admin_replayable(r, p_windows) then
              return 'expired';
            end if;
            if p_jobs is null then
              return 'no_queue';
            end if;
            perform {{schema}}.levee_inbound_replay_of(r.id, p_jobs, p_queues ->> r.source, r.max_attempts);
            return 'replayed';
          end $$;
        revoke all on function {{schema}}.levee_inbound_admin_guard() from public;
        revoke all on function {{schema}}.levee_inbound_admin_replayable({{schema}}.{{InboundTable}}, jsonb) from public;
        """;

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
    private static string Inbox(string schema) => $$"""
            -- Refused before this install replaces anything running: a job table the owner named whose Oxbow insert this module's
            -- enqueues couldn't call.
            do $levee_inbound_oxbow$
            declare
              v_prefix text;
              v_installed int;
              v_unreachable text;
            begin
              if to_regclass('{{schema}}.levee_process_job_table') is not null then
                for v_prefix in select left(c.relname, -3) from {{schema}}.levee_process_job_table t
                    join pg_catalog.pg_class c on c.oid = t.job_table join pg_catalog.pg_namespace n on n.oid = c.relnamespace
                    where n.nspname = 'public' and right(c.relname, 3) = 'job' loop
            {{OxbowSql.Refusal($"{schema}.levee_inbound_enqueue(regclass, uuid, text, integer)",
                $"{schema}.levee_inbound_poll_swept(regclass, text, text, text[], text[], text[], text[], text[], text[], text[], interval)",
                $"{schema}.levee_inbound_socket_due(regclass, text, text, text[], text[], text[], text[], interval, interval)")}}
                end loop;
              end if;
            end $levee_inbound_oxbow$;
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
            -- The way each came in (0.9.0): a webhook's, or a poll's or a held socket's (0.11.0), whose processing needs its root
            -- and where but no key. 0.9.0's check, found by its exact definition whatever it's named, gives way to one with the socket.
            alter table {{schema}}.{{InboundTable}} add column if not exists via text not null default 'webhook';
            do $levee$
            declare r record;
            declare v_quote text := current_setting('quote_all_identifiers');
            begin
              -- Deparsed as the definition was printed: quoting every identifier would miss it.
              perform set_config('quote_all_identifiers', 'off', true);
              for r in select c.conname from pg_constraint c
                  where c.conrelid = '{{schema}}.{{InboundTable}}'::regclass and c.contype = 'c'
                    and pg_get_constraintdef(c.oid) = '{{LegacyInboundViaCheck.Replace("'", "''", StringComparison.Ordinal)}}' loop
                execute format('alter table {{schema}}.{{InboundTable}} drop constraint %I', r.conname);
              end loop;
              perform set_config('quote_all_identifiers', v_quote, true);
              if not exists (select 1 from pg_constraint c where c.conrelid = '{{schema}}.{{InboundTable}}'::regclass and c.conname = '{{InboundViaCheck}}') then
                alter table {{schema}}.{{InboundTable}} add constraint {{InboundViaCheck}} check (via in ('webhook', 'poll', 'socket'));
              end if;
            end $levee$;
            -- How many times a later copy took the place of the delivery after its record didn't read (0.9.0).
            alter table {{schema}}.{{InboundTable}} add column if not exists {{InboundReopenedColumn}} integer not null default 0;
            -- The partition it's bound to, any of its scopes (0.10.0): a root its table isolates by partition. Bound so, it's
            -- bound to nothing else; one kept before is bound to its partition's own key, and stays so.
            alter table {{schema}}.{{InboundTable}} add column if not exists {{InboundPartitionColumn}} text;
            do $levee$
            begin
              if not exists (select 1 from pg_constraint c where c.conrelid = '{{schema}}.{{InboundTable}}'::regclass and c.conname = '{{InboundPartitionCheck}}') then
                alter table {{schema}}.{{InboundTable}} add constraint {{InboundPartitionCheck}}
                  check ({{InboundPartitionColumn}} is null or (bound_scope is null and bound_parent is null));
              end if;
            end $levee$;
            -- The one partition a platform's delivery was handed to (0.10.0), recorded once by its hook's handoff: every attempt
            -- after, and a replay, writes there or nowhere. Only a platform's delivery is handed one.
            alter table {{schema}}.{{InboundTable}} add column if not exists {{InboundHandedColumn}} text;
            do $levee$
            begin
              if not exists (select 1 from pg_constraint c where c.conrelid = '{{schema}}.{{InboundTable}}'::regclass and c.conname = '{{InboundHandedCheck}}') then
                alter table {{schema}}.{{InboundTable}} add constraint {{InboundHandedCheck}}
                  check ({{InboundHandedColumn}} is null or (bound_scope is null and bound_parent is null and {{InboundPartitionColumn}} is null));
              end if;
            end $levee$;
            -- The holder its root's row was held by (0.17.0), inside its scope's binding alone: none for an unheld row, and for
            -- every delivery from before, which is processed as it was.
            alter table {{schema}}.{{InboundTable}} add column if not exists {{InboundHolderColumn}} text;
            do $levee$
            begin
              -- A nullable text, as every unheld delivery's accept writes null into it: a column changed by hand is put back.
              if exists (select 1 from pg_attribute a where a.attrelid = '{{schema}}.{{InboundTable}}'::regclass and a.attname = '{{InboundHolderColumn}}'
                  and not a.attisdropped and (a.atttypid <> 'text'::regtype or a.attnotnull)) then
                alter table {{schema}}.{{InboundTable}} alter column {{InboundHolderColumn}} type text using {{InboundHolderColumn}}::text,
                  alter column {{InboundHolderColumn}} drop not null;
              end if;
              if not exists (select 1 from pg_constraint c where c.conrelid = '{{schema}}.{{InboundTable}}'::regclass and c.conname = '{{InboundHolderCheck}}') then
                alter table {{schema}}.{{InboundTable}} add constraint {{InboundHolderCheck}} check ({{InboundHolderColumn}} is null or bound_scope is not null);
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
            -- Each polled connection's cursor (0.9.0), by its source and its owner's namespace, so a root reassigned starts fresh: where
            -- its last page ended, the lease a poll holds it by, and how long it backs off after a refusal.
            create table if not exists {{schema}}.{{InboundCursorTable}} (
              source text not null,
              namespace text not null,
              connection text not null,
              cursor text,
              claim uuid,
              claimed_until timestamptz,
              failures integer not null default 0,
              next_at timestamptz,
              at timestamptz not null default clock_timestamp(),
              {{InboundCursorChildColumn}} text not null default '',
              primary key (source, namespace, {{InboundCursorChildColumn}})
            );
            -- A cursor per child of a connection (0.12.0), empty for the connection polled whole: a cursor kept before is the
            -- connection's whole, and its key gains the child.
            alter table {{schema}}.{{InboundCursorTable}} add column if not exists {{InboundCursorChildColumn}} text not null default '';
            -- What a cursor is bound to (0.22.0): '{}' for a root with no grant; its grant and each provider's consent that stood as
            -- it was claimed, otherwise. Null for one kept before: adopted for a root with no grant, started afresh under one.
            alter table {{schema}}.{{InboundCursorTable}} add column if not exists {{InboundCursorBoundColumn}} jsonb;
            do $levee$
            declare r record;
            begin
              for r in select c.conname from pg_constraint c where c.conrelid = '{{schema}}.{{InboundCursorTable}}'::regclass and c.contype = 'p'
                  and cardinality(c.conkey) = 2 loop
                execute format('alter table {{schema}}.{{InboundCursorTable}} drop constraint %I', r.conname);
                alter table {{schema}}.{{InboundCursorTable}} add primary key (source, namespace, {{InboundCursorChildColumn}});
              end loop;
            end $levee$;
            -- Each held socket's claim (0.11.0), by its source and its owner's namespace: the token its holder accepts under, until
            -- when, and the cursor its envelopes committed. Apart from a poll's: a source held open may be polled as a backstop.
            create table if not exists {{schema}}.{{InboundSocketTable}} (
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
            alter table {{schema}}.{{InboundSocketTable}} add column if not exists held_until timestamptz;
            update {{schema}}.{{InboundSocketTable}} set held_until = claimed_until where held_until is null and claim is not null;
            -- Each transaction a platform's delivery wrote in at the platform's level (0.10.0), kept as long as the delivery, so it's
            -- never handed to a partition after. One kept before 0.10.0 left no such trace (a replay resets its attempts, not its
            -- committed steps), so every one is taken to have written so.
            do $levee$
            begin
              if to_regclass('{{schema}}.{{InboundPlatformWriteTable}}') is null then
                create table {{schema}}.{{InboundPlatformWriteTable}} (
                  receipt uuid not null references {{schema}}.{{InboundTable}} (id) on delete cascade,
                  tx bigint not null,
                  primary key (receipt, tx)
                );
                insert into {{schema}}.{{InboundPlatformWriteTable}} (receipt, tx)
                  select i.id, 0 from {{schema}}.{{InboundTable}} i
                    where i.bound_scope is null and i.bound_parent is null and i.{{InboundPartitionColumn}} is null;
              end if;
            end $levee$;
            -- No policy and no grant: the runtime role reaches them through the functions below alone; their owner reads them whole.
            alter table {{schema}}.{{InboundPlatformWriteTable}} enable row level security;
            revoke all on table {{schema}}.{{InboundPlatformWriteTable}} from public;
            alter table {{schema}}.{{InboundTable}} enable row level security;
            alter table {{schema}}.{{InboundDecisionTable}} enable row level security;
            alter table {{schema}}.{{InboundCursorTable}} enable row level security;
            alter table {{schema}}.{{InboundSocketTable}} enable row level security;
            revoke all on table {{schema}}.{{InboundTable}} from public;
            revoke all on table {{schema}}.{{InboundDecisionTable}} from public;
            revoke all on table {{schema}}.{{InboundCursorTable}} from public;
            revoke all on table {{schema}}.{{InboundSocketTable}} from public;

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
                execute {{JobInsert}} into v_job
                  using '{{InboundJobKind}}', jsonb_build_object('receipt', p_receipt), least(p_max_attempts + {{InboundAttemptMargin}}, 32767), p_queue;
                update {{schema}}.{{InboundTable}} set job_table = p_jobs, job_id = v_job where id = p_receipt;
                return v_job;
              end $$;
            -- A delivery kept with its processing job in this transaction, a webhook's or a poll's alike; a duplicate (the same
            -- key in the same namespace, whichever way either came) keeps nothing new but when it was last received, and is
            -- answered as the delivery it repeats. A vendor-named delivery rejected because its record didn't read ran no hook,
            -- so a later copy, verified as it arrived, takes its place and is processed afresh (0.9.0): what kept the first from
            -- reading (the app's mapping, fixed since) needn't lose the event. Its row's lock decides which copy reopens it.
            drop function if exists {{schema}}.levee_inbound_keep(regclass, uuid, text, text, text, text, text, text, text, text, text, text, integer, text);
            drop function if exists {{schema}}.levee_inbound_keep(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer, text);
            create or replace function {{schema}}.levee_inbound_keep(p_jobs regclass, p_id uuid, p_source text, p_namespace text, p_key_kind text,
              p_key text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_payload text, p_queue text, p_max_attempts integer,
              p_via text, p_holder text)
              returns jsonb language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_id uuid;
              begin
                insert into {{schema}}.{{InboundTable}} (id, source, namespace, key_kind, event_key, connection, subject, bound_scope, bound_parent,
                  {{InboundPartitionColumn}}, {{InboundHolderColumn}}, payload, max_attempts, via)
                  values (p_id, p_source, p_namespace, p_key_kind, p_key, p_connection, p_subject, p_scope, p_parent, p_partition, p_holder, p_payload, p_max_attempts, p_via)
                  on conflict (source, namespace, key_kind, event_key) do nothing
                  returning id into v_id;
                if v_id is not null then
                  perform {{schema}}.levee_inbound_enqueue(p_jobs, v_id, p_queue, p_max_attempts);
                  return jsonb_build_object('id', v_id, 'duplicate', false, 'reopened', false);
                end if;
                update {{schema}}.{{InboundTable}} i set payload = p_payload, via = p_via, connection = p_connection, subject = p_subject,
                    bound_scope = p_scope, bound_parent = p_parent, {{InboundPartitionColumn}} = p_partition, {{InboundHolderColumn}} = p_holder, state = 'pending', attempts = 0, max_attempts = p_max_attempts, code = null,
                    reason = null, settled_at = null, last_attempted_at = null, last_received_at = clock_timestamp(),
                    {{InboundReopenedColumn}} = i.{{InboundReopenedColumn}} + 1
                  where i.source = p_source and i.namespace = p_namespace and i.key_kind = p_key_kind and i.event_key = p_key
                    and i.key_kind = 'vendor' and i.state = 'rejected'
                    -- One that was handed to a partition, or wrote at the platform's level, is taken over only by a copy for the
                    -- same system, bound to the platform still: any other is its duplicate, the record of where it wrote kept.
                    and ((i.{{InboundHandedColumn}} is null and not exists (select 1 from {{schema}}.{{InboundPlatformWriteTable}} w where w.receipt = i.id))
                      or (p_scope is null and p_parent is null and p_partition is null and i.subject = p_subject))
                  returning i.id into v_id;
                if v_id is not null then
                  perform {{schema}}.levee_inbound_enqueue(p_jobs, v_id, p_queue, p_max_attempts);
                  return jsonb_build_object('id', v_id, 'duplicate', false, 'reopened', true);
                end if;
                update {{schema}}.{{InboundTable}} i set last_received_at = clock_timestamp()
                  where i.source = p_source and i.namespace = p_namespace and i.key_kind = p_key_kind and i.event_key = p_key
                  returning i.id into v_id;
                -- Swept between the insert and here: kept as new after all.
                if v_id is null then
                  return {{schema}}.levee_inbound_keep(p_jobs, p_id, p_source, p_namespace, p_key_kind, p_key, p_connection, p_subject, p_scope, p_parent,
                    p_partition, p_payload, p_queue, p_max_attempts, p_via, p_holder);
                end if;
                return jsonb_build_object('id', v_id, 'duplicate', true, 'reopened', false);
              end $$;
            -- A webhook's verified delivery, bound to its root's row's holder (0.17.0), or to none.
            drop function if exists {{schema}}.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, integer);
            create or replace function {{schema}}.levee_inbound_accept(p_jobs regclass, p_id uuid, p_source text, p_namespace text, p_key_kind text,
              p_key text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_payload text, p_queue text, p_max_attempts integer,
              p_holder text)
              returns jsonb language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_inbound_guard();
                return {{schema}}.levee_inbound_keep(p_jobs, p_id, p_source, p_namespace, p_key_kind, p_key, p_connection, p_subject, p_scope, p_parent,
                  p_partition, p_payload, p_queue, p_max_attempts, 'webhook', p_holder);
              end $$;
            -- As a Host from before 0.17.0 calls it through a rolling deploy: bound to no holder.
            create or replace function {{schema}}.levee_inbound_accept(p_jobs regclass, p_id uuid, p_source text, p_namespace text, p_key_kind text,
              p_key text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_payload text, p_queue text, p_max_attempts integer)
              returns jsonb language sql security definer set search_path = {{schema}}, pg_temp
              as $$ select {{schema}}.levee_inbound_accept(p_jobs, p_id, p_source, p_namespace, p_key_kind, p_key, p_connection, p_subject, p_scope, p_parent,
                p_partition, p_payload, p_queue, p_max_attempts, null) $$;
            -- A source's cursors, each its row's version, read in the snapshot its roots are listed in, for its fan-out's sweep.
            create or replace function {{schema}}.levee_inbound_poll_cursors(p_source text) returns setof jsonb
              language plpgsql stable security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_inbound_poll_guard();
                return query select jsonb_build_object('namespace', c.namespace, '{{InboundCursorChildColumn}}', c.{{InboundCursorChildColumn}}, 'version', c.xmin::text,
                    'connection', c.connection)
                  from {{schema}}.{{InboundCursorTable}} c where c.source = p_source order by c.namespace, c.{{InboundCursorChildColumn}};
              end $$;
            -- What a poll of a root is bound to now (0.22.0): '{}' where its type has no grant (p_grant null); otherwise its grant (null
            -- where the row has none, p_grant empty) and each provider's generation that stands on it, one never consented to left out,
            -- and, for a provider whose consent the app confirmed as continuing an earlier one, the generation its line began at.
            create or replace function {{schema}}.levee_inbound_poll_bound(p_grant text) returns jsonb
              language plpgsql stable security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_lines jsonb;
              begin
                if p_grant is null then
                  return '{}'::jsonb;
                end if;
                -- Read by name from the row, so a schema whose release migration hasn't run yet (no line kept) binds as before.
                select jsonb_object_agg(r.provider, (to_jsonb(r) ->> 'line')::bigint order by r.provider) into v_lines
                  from {{schema}}.{{LeveeSchema.OAuthGrantTable}} r
                  where r.connection = p_grant and r.generation > 0 and (to_jsonb(r) ->> 'line_of')::bigint = r.generation
                    and (to_jsonb(r) ->> 'line')::bigint <> r.generation;
                return jsonb_build_object('grant', nullif(p_grant, ''), 'consents', coalesce((select jsonb_object_agg(r.provider, r.generation order by r.provider)
                  from {{schema}}.{{LeveeSchema.OAuthGrantTable}} r where r.connection = p_grant and r.generation > 0), '{}'::jsonb))
                  || case when v_lines is null then '{}'::jsonb else jsonb_build_object('lines', v_lines) end;
              end $$;
            -- Whether a cursor bound to p_bound may be read for a root bound to p_now: the same binding, or one kept before 0.22.0 for a
            -- root with no grant. A page is kept, and a refusal backed off, only so.
            create or replace function {{schema}}.levee_inbound_poll_bound_holds(p_bound jsonb, p_now jsonb) returns boolean
              language sql immutable set search_path = {{schema}}, pg_temp
              as $$ select p_bound is not distinct from p_now or (p_bound is null and p_now = '{}'::jsonb) $$;
            -- Whether a cursor bound to p_bound is the one to claim and keep for a root bound to p_now (0.22.0): it holds, or it's of the
            -- same grant and providers, and each provider's consent it was read under is in the line that stands, from where that line
            -- began to the generation standing. A generation in between stood only as a continuation: a consent no one continued begins
            -- a line of its own, past every earlier one.
            create or replace function {{schema}}.levee_inbound_poll_bound_continues(p_bound jsonb, p_now jsonb) returns boolean
              language sql immutable set search_path = {{schema}}, pg_temp
              as $$ select {{schema}}.levee_inbound_poll_bound_holds(p_bound, p_now)
                or (p_now ? 'lines' and p_bound ? 'consents' and p_bound -> 'grant' is not distinct from p_now -> 'grant'
                  and (select coalesce(array_agg(k order by k), '{}') from jsonb_object_keys(p_bound -> 'consents') k)
                    = (select coalesce(array_agg(k order by k), '{}') from jsonb_object_keys(p_now -> 'consents') k)
                  and not exists (select 1 from jsonb_each_text(p_now -> 'consents') n(provider, generation)
                    where (p_bound -> 'consents' ->> n.provider)::bigint
                      not between coalesce((p_now -> 'lines' ->> n.provider)::bigint, n.generation::bigint) and n.generation::bigint)) $$;
            -- A source's fan-out (0.22.0): as 0.12.0's, and each standing cursor of p_bound_* (its namespace, child, version as the
            -- listing read it, and its root's grant) whose binding no longer holds swept, unless it changed since or a poll holds
            -- it: a cursor is swept only when its row is gone or rebound (p_dead) or the consent it was read under is superseded,
            -- never because where left its root out.
            create or replace function {{schema}}.levee_inbound_poll_due(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_children text[],
              p_connections text[], p_roots text[], p_dead text[], p_dead_children text[], p_dead_versions text[], p_bound_namespaces text[], p_bound_children text[],
              p_bound_versions text[], p_bound_grants text[], p_stale interval)
              returns setof jsonb language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_inbound_poll_guard();
                perform pg_advisory_xact_lock(hashtext('{{InboundPollJobKind}}'), hashtext(p_source));
                delete from {{schema}}.{{InboundCursorTable}} c using unnest(p_bound_namespaces, p_bound_children, p_bound_versions, p_bound_grants)
                    as b(namespace, child, version, grant_connection)
                  where c.source = p_source and c.namespace = b.namespace and c.{{InboundCursorChildColumn}} = b.child and c.xmin::text = b.version
                    and coalesce(c.claimed_until <= clock_timestamp(), true)
                    and not {{schema}}.levee_inbound_poll_bound_continues(c.{{InboundCursorBoundColumn}}, {{schema}}.levee_inbound_poll_bound(b.grant_connection));
                return query select * from {{schema}}.levee_inbound_poll_swept(p_jobs, p_source, p_queue, p_namespaces, p_children, p_connections, p_roots,
                  p_dead, p_dead_children, p_dead_versions, p_stale);
              end $$;
            -- A source's targets due a poll, of those its roots and their children name now (each namespace and child, empty for the
            -- connection whole, with its connection and its root's name): a cursor its fan-out names dead in that snapshot, p_dead,
            -- is swept unless it changed since, so a fan-out that listed before a target was
            -- made never sweeps the cursor a later one's poll made (0.11.0); one leased or backing off isn't due; each due is given
            -- a poll job naming its root, namespace and child (0.12.0), inserted as the owner, unless one for the same target is
            -- still to run, or running and started within p_stale (its lease): one older holds nothing, its node dead until Oxbow
            -- rescues it. One fan-out of a source at a time, so two never both find a target with none. Levee's own, as the platform.
            drop function if exists {{schema}}.levee_inbound_poll_due(regclass, text, text, text[], text[]);
            create or replace function {{schema}}.levee_inbound_poll_swept(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_children text[],
              p_connections text[], p_roots text[], p_dead text[], p_dead_children text[], p_dead_versions text[], p_stale interval)
              returns setof jsonb language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare r record;
              declare v_queued boolean;
              begin
                perform {{schema}}.levee_inbound_poll_guard();
                perform {{schema}}.levee_job_end_hold_of(p_jobs);
                perform pg_advisory_xact_lock(hashtext('{{InboundPollJobKind}}'), hashtext(p_source));
                delete from {{schema}}.{{InboundCursorTable}} c using unnest(p_dead, p_dead_children, p_dead_versions) as d(namespace, child, version)
                  where c.source = p_source and c.namespace = d.namespace and c.{{InboundCursorChildColumn}} = d.child and c.xmin::text = d.version
                    and not exists (select 1 from unnest(p_namespaces, p_children) as n(namespace, child)
                      where n.namespace = c.namespace and n.child = c.{{InboundCursorChildColumn}});
                for r in select n.namespace, n.child, n.connection, n.root from unnest(p_namespaces, p_children, p_connections, p_roots) as n(namespace, child, connection, root)
                    where not exists (select 1 from {{schema}}.{{InboundCursorTable}} c where c.source = p_source and c.namespace = n.namespace
                      and c.{{InboundCursorChildColumn}} = n.child and (c.claimed_until > clock_timestamp() or c.next_at > clock_timestamp()))
                    order by n.namespace, n.child loop
                  execute format('select true from %s where kind = $1 and args ->> ''source'' = $2 and args ->> ''connection'' = $3 '
                    || 'and coalesce(args ->> ''root'', '''') = $5 and coalesce(args ->> ''child'', '''') = $6 '
                    || 'and (state::text in (''available'', ''pending'', ''scheduled'', ''retryable'') '
                    || 'or (state::text = ''running'' and attempted_at > clock_timestamp() - $4)) limit 1', p_jobs)
                    into v_queued using '{{InboundPollJobKind}}', p_source, r.connection, p_stale, r.root, r.child;
                  if v_queued is null then
                    execute {{JobInsert}}
                      using '{{InboundPollJobKind}}', jsonb_strip_nulls(jsonb_build_object('source', p_source, 'connection', r.connection,
                        'root', nullif(r.root, ''), 'namespace', r.namespace, 'child', nullif(r.child, ''))), 1, p_queue;
                  end if;
                  return next jsonb_build_object('namespace', r.namespace, 'child', r.child);
                end loop;
              end $$;
            -- 0.12.0's fan-out, as a Host from before 0.22.0 calls it through a rolling deploy: it sweeps what it didn't list, so of
            -- what it names dead only a cursor no Host of 0.22.0 has bound, which keeps its cursor through where and is swept by
            -- its own fan-out alone.
            create or replace function {{schema}}.levee_inbound_poll_due(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_children text[],
              p_connections text[], p_roots text[], p_dead text[], p_dead_children text[], p_dead_versions text[], p_stale interval)
              returns setof jsonb language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_dead text[];
              declare v_children text[];
              declare v_versions text[];
              begin
                perform {{schema}}.levee_inbound_poll_guard();
                select coalesce(array_agg(d.namespace), '{}'), coalesce(array_agg(d.child), '{}'), coalesce(array_agg(d.version), '{}')
                  into v_dead, v_children, v_versions
                  from unnest(p_dead, p_dead_children, p_dead_versions) as d(namespace, child, version)
                  where not exists (select 1 from {{schema}}.{{InboundCursorTable}} c where c.source = p_source and c.namespace = d.namespace
                    and c.{{InboundCursorChildColumn}} = d.child and c.{{InboundCursorBoundColumn}} is not null);
                return query select * from {{schema}}.levee_inbound_poll_swept(p_jobs, p_source, p_queue, p_namespaces, p_children, p_connections, p_roots,
                  v_dead, v_children, v_versions, p_stale);
              end $$;
            -- 0.11.0's fan-out, kept for a Host of 0.11.0 through a rolling upgrade: its connections each polled whole.
            create or replace function {{schema}}.levee_inbound_poll_due(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_connections text[],
              p_dead text[], p_dead_versions text[], p_stale interval)
              returns setof text language sql security definer set search_path = {{schema}}, pg_temp
              as $$
                select d ->> 'namespace' from {{schema}}.levee_inbound_poll_due(p_jobs, p_source, p_queue, p_namespaces,
                  array_fill(''::text, array[cardinality(p_namespaces)]), p_connections, array_fill(''::text, array[cardinality(p_namespaces)]),
                  p_dead, array_fill(''::text, array[cardinality(p_dead)]), p_dead_versions, p_stale) d
              $$;
            -- A connection's lease bound to what its root is bound to now (0.22.0), taken in the transaction that holds the root, unless
            -- another poll holds it or it's backing off: its row made as it's first polled, then skipped while another transaction
            -- holds it. A cursor bound to another grant or consent is read from nothing: its cursor, back-off and failures forgotten.
            create or replace function {{schema}}.levee_inbound_poll_claim(p_source text, p_namespace text, p_child text, p_connection text, p_lease interval,
              p_grant text) returns jsonb
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare r {{schema}}.{{InboundCursorTable}};
              declare v_bound jsonb;
              begin
                perform {{schema}}.levee_inbound_poll_guard();
                v_bound := {{schema}}.levee_inbound_poll_bound(p_grant);
                insert into {{schema}}.{{InboundCursorTable}} (source, namespace, {{InboundCursorChildColumn}}, connection, {{InboundCursorBoundColumn}})
                  values (p_source, p_namespace, p_child, p_connection, v_bound)
                  on conflict do nothing;
                select * into r from {{schema}}.{{InboundCursorTable}} c where c.source = p_source and c.namespace = p_namespace and c.{{InboundCursorChildColumn}} = p_child
                  for update skip locked;
                if not found or r.claimed_until > clock_timestamp() then
                  return null;
                end if;
                -- Read again under the cursor's lock: a claimant that read an older consent before another's poll under the newer one
                -- finds what that poll bound, and forgets none of it. One carried by a continuation is bound to the consent standing,
                -- keeping all it was, so its read is fenced to that one.
                v_bound := {{schema}}.levee_inbound_poll_bound(p_grant);
                if not {{schema}}.levee_inbound_poll_bound_continues(r.{{InboundCursorBoundColumn}}, v_bound) then
                  update {{schema}}.{{InboundCursorTable}} c set cursor = null, failures = 0, next_at = null, {{InboundCursorBoundColumn}} = v_bound, at = clock_timestamp()
                    where c.source = p_source and c.namespace = p_namespace and c.{{InboundCursorChildColumn}} = p_child returning * into r;
                elsif r.{{InboundCursorBoundColumn}} is distinct from v_bound then
                  update {{schema}}.{{InboundCursorTable}} c set {{InboundCursorBoundColumn}} = v_bound
                    where c.source = p_source and c.namespace = p_namespace and c.{{InboundCursorChildColumn}} = p_child returning * into r;
                end if;
                if r.next_at > clock_timestamp() then
                  return null;
                end if;
                update {{schema}}.{{InboundCursorTable}} c set claim = gen_random_uuid(), claimed_until = clock_timestamp() + p_lease
                  where c.source = p_source and c.namespace = p_namespace and c.{{InboundCursorChildColumn}} = p_child returning * into r;
                return jsonb_build_object('claim', r.claim, 'cursor', r.cursor, 'bound', r.{{InboundCursorBoundColumn}});
              end $$;
            -- 0.12.0's, as a Host from before 0.22.0 calls it through a rolling deploy: never of a cursor a Host of 0.22.0 bound to a
            -- grant, which it would read under whatever consent stands.
            create or replace function {{schema}}.levee_inbound_poll_claim(p_source text, p_namespace text, p_child text, p_connection text, p_lease interval) returns jsonb
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare r {{schema}}.{{InboundCursorTable}};
              begin
                perform {{schema}}.levee_inbound_poll_guard();
                insert into {{schema}}.{{InboundCursorTable}} (source, namespace, {{InboundCursorChildColumn}}, connection) values (p_source, p_namespace, p_child, p_connection)
                  on conflict do nothing;
                select * into r from {{schema}}.{{InboundCursorTable}} c where c.source = p_source and c.namespace = p_namespace and c.{{InboundCursorChildColumn}} = p_child
                  for update skip locked;
                if not found or r.claimed_until > clock_timestamp() or r.next_at > clock_timestamp()
                    or coalesce(r.{{InboundCursorBoundColumn}}, '{}'::jsonb) <> '{}'::jsonb then
                  return null;
                end if;
                update {{schema}}.{{InboundCursorTable}} c set claim = gen_random_uuid(), claimed_until = clock_timestamp() + p_lease
                  where c.source = p_source and c.namespace = p_namespace and c.{{InboundCursorChildColumn}} = p_child returning * into r;
                return jsonb_build_object('claim', r.claim, 'cursor', r.cursor);
              end $$;
            create or replace function {{schema}}.levee_inbound_poll_claim(p_source text, p_namespace text, p_connection text, p_lease interval) returns jsonb
              language sql security definer set search_path = {{schema}}, pg_temp
              as $$ select {{schema}}.levee_inbound_poll_claim(p_source, p_namespace, '', p_connection, p_lease) $$;
            -- The cursor a claim still holds, live, as its poll started from, locked to the end of the transaction; null when it
            -- isn't (lost, lapsed, or advanced by another).
            drop function if exists {{schema}}.levee_inbound_poll_held(text, text, uuid, text);
            create or replace function {{schema}}.levee_inbound_poll_held(p_source text, p_namespace text, p_child text, p_claim uuid, p_from text)
              returns {{schema}}.{{InboundCursorTable}} language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare r {{schema}}.{{InboundCursorTable}};
              begin
                select * into r from {{schema}}.{{InboundCursorTable}} c where c.source = p_source and c.namespace = p_namespace and c.{{InboundCursorChildColumn}} = p_child
                  for update;
                if not found or r.claim is distinct from p_claim or r.claimed_until <= clock_timestamp() or r.cursor is distinct from p_from then
                  return null;
                end if;
                return r;
              end $$;
            -- The page a claim read, each event kept as a webhook's delivery is, and the cursor advanced to p_next by compare and
            -- set, in this transaction, which also holds the root: all of it, or nothing kept and the cursor where it was.
            drop function if exists {{schema}}.levee_inbound_poll_accept(regclass, text, text, uuid, text, text, jsonb, text, text, text, text, text, integer);
            create or replace function {{schema}}.levee_inbound_poll_accept(p_jobs regclass, p_source text, p_namespace text, p_child text, p_claim uuid, p_from text,
              p_next text, p_wait interval, p_events jsonb, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text,
              p_max_attempts integer, p_holder text)
              returns jsonb language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare e jsonb;
              declare v_kept jsonb;
              declare v_accepted integer := 0;
              declare v_duplicates integer := 0;
              declare v_reopened jsonb := '[]';
              begin
                perform {{schema}}.levee_inbound_poll_guard();
                if ({{schema}}.levee_inbound_poll_held(p_source, p_namespace, p_child, p_claim, p_from)).source is null then
                  return jsonb_build_object('held', false, 'accepted', 0, 'duplicates', 0, 'reopened', v_reopened);
                end if;
                for e in select * from jsonb_array_elements(p_events) loop
                  v_kept := {{schema}}.levee_inbound_keep(p_jobs, (e ->> 'id')::uuid, p_source, p_namespace, e ->> 'kind', e ->> 'key', p_connection, p_subject,
                    p_scope, p_parent, p_partition, e ->> 'payload', p_queue, p_max_attempts, 'poll', p_holder);
                  if (v_kept ->> 'duplicate')::boolean then
                    v_duplicates := v_duplicates + 1;
                  else
                    v_accepted := v_accepted + 1;
                  end if;
                  if (v_kept ->> 'reopened')::boolean then
                    v_reopened := v_reopened || to_jsonb(e ->> 'key');
                  end if;
                end loop;
                update {{schema}}.{{InboundCursorTable}} c set cursor = p_next, claim = null, claimed_until = null, failures = 0,
                    next_at = clock_timestamp() + p_wait, at = clock_timestamp()
                  where c.source = p_source and c.namespace = p_namespace and c.{{InboundCursorChildColumn}} = p_child and c.claim = p_claim;
                return jsonb_build_object('held', true, 'accepted', v_accepted, 'duplicates', v_duplicates, 'reopened', v_reopened);
              end $$;
            -- A page kept only while the cursor's binding is what its root is bound to now (0.22.0): one read as the consent changed is
            -- kept nowhere, its claim released, and the next poll reads under the consent that stands, from nothing, or from where it
            -- was where the app confirmed that consent as continuing the one before. The check is the page's moment: its read was
            -- fenced to the claimed consent, so a consent that commits after it finds the cursor bound to the one before, which its
            -- next claim forgets or carries.
            create or replace function {{schema}}.levee_inbound_poll_accept(p_jobs regclass, p_source text, p_namespace text, p_child text, p_claim uuid, p_from text,
              p_next text, p_wait interval, p_events jsonb, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text,
              p_max_attempts integer, p_holder text, p_grant text)
              returns jsonb language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare r {{schema}}.{{InboundCursorTable}};
              begin
                perform {{schema}}.levee_inbound_poll_guard();
                r := {{schema}}.levee_inbound_poll_held(p_source, p_namespace, p_child, p_claim, p_from);
                if r.source is null then
                  return jsonb_build_object('held', false, 'accepted', 0, 'duplicates', 0, 'reopened', '[]'::jsonb);
                end if;
                if not {{schema}}.levee_inbound_poll_bound_holds(r.{{InboundCursorBoundColumn}}, {{schema}}.levee_inbound_poll_bound(p_grant)) then
                  update {{schema}}.{{InboundCursorTable}} c set claim = null, claimed_until = null
                    where c.source = p_source and c.namespace = p_namespace and c.{{InboundCursorChildColumn}} = p_child and c.claim = p_claim;
                  return jsonb_build_object('held', false, 'accepted', 0, 'duplicates', 0, 'reopened', '[]'::jsonb);
                end if;
                return {{schema}}.levee_inbound_poll_accept(p_jobs, p_source, p_namespace, p_child, p_claim, p_from, p_next, p_wait, p_events, p_connection,
                  p_subject, p_scope, p_parent, p_partition, p_queue, p_max_attempts, p_holder);
              end $$;
            -- 0.12.0's, as a Host from before 0.17.0 calls it through a rolling deploy: bound to no holder.
            create or replace function {{schema}}.levee_inbound_poll_accept(p_jobs regclass, p_source text, p_namespace text, p_child text, p_claim uuid, p_from text,
              p_next text, p_wait interval, p_events jsonb, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text,
              p_max_attempts integer)
              returns jsonb language sql security definer set search_path = {{schema}}, pg_temp
              as $$ select {{schema}}.levee_inbound_poll_accept(p_jobs, p_source, p_namespace, p_child, p_claim, p_from, p_next, p_wait, p_events, p_connection,
                p_subject, p_scope, p_parent, p_partition, p_queue, p_max_attempts, null) $$;
            create or replace function {{schema}}.levee_inbound_poll_accept(p_jobs regclass, p_source text, p_namespace text, p_claim uuid, p_from text,
              p_next text, p_events jsonb, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text, p_max_attempts integer)
              returns jsonb language sql security definer set search_path = {{schema}}, pg_temp
              as $$ select {{schema}}.levee_inbound_poll_accept(p_jobs, p_source, p_namespace, '', p_claim, p_from, p_next, null, p_events, p_connection, p_subject,
                p_scope, p_parent, p_partition, p_queue, p_max_attempts, null) $$;
            -- A refused poll's connection backed off, fenced as an accept is: twice as long after each refusal in a row, from
            -- p_every to an hour (or p_every, if longer).
            create or replace function {{schema}}.levee_inbound_poll_refused(p_source text, p_namespace text, p_child text, p_claim uuid, p_from text, p_every interval)
              returns boolean language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare r {{schema}}.{{InboundCursorTable}};
              begin
                perform {{schema}}.levee_inbound_poll_guard();
                r := {{schema}}.levee_inbound_poll_held(p_source, p_namespace, p_child, p_claim, p_from);
                if r.source is null then
                  return false;
                end if;
                update {{schema}}.{{InboundCursorTable}} c set claim = null, claimed_until = null, failures = c.failures + 1,
                    next_at = clock_timestamp() + least(p_every * power(2, least(c.failures + 1, 16)), greatest(p_every, interval '1 hour')), at = clock_timestamp()
                  where c.source = p_source and c.namespace = p_namespace and c.{{InboundCursorChildColumn}} = p_child;
                return true;
              end $$;
            -- A refusal backed off only while the cursor's binding holds (0.22.0), as an accept is kept: one under a consent since
            -- superseded, or continued, releases its claim, and the next poll reads again at once.
            create or replace function {{schema}}.levee_inbound_poll_refused(p_source text, p_namespace text, p_child text, p_claim uuid, p_from text, p_every interval,
              p_grant text)
              returns boolean language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare r {{schema}}.{{InboundCursorTable}};
              begin
                perform {{schema}}.levee_inbound_poll_guard();
                r := {{schema}}.levee_inbound_poll_held(p_source, p_namespace, p_child, p_claim, p_from);
                if r.source is null then
                  return false;
                end if;
                if not {{schema}}.levee_inbound_poll_bound_holds(r.{{InboundCursorBoundColumn}}, {{schema}}.levee_inbound_poll_bound(p_grant)) then
                  update {{schema}}.{{InboundCursorTable}} c set claim = null, claimed_until = null
                    where c.source = p_source and c.namespace = p_namespace and c.{{InboundCursorChildColumn}} = p_child and c.claim = p_claim;
                  return false;
                end if;
                return {{schema}}.levee_inbound_poll_refused(p_source, p_namespace, p_child, p_claim, p_from, p_every);
              end $$;
            create or replace function {{schema}}.levee_inbound_poll_refused(p_source text, p_namespace text, p_claim uuid, p_from text, p_every interval)
              returns boolean language sql security definer set search_path = {{schema}}, pg_temp
              as $$ select {{schema}}.levee_inbound_poll_refused(p_source, p_namespace, '', p_claim, p_from, p_every) $$;
            -- A poll that ended with no page (a failure that may pass): its claim released, so the next fan-out takes it.
            create or replace function {{schema}}.levee_inbound_poll_release(p_source text, p_namespace text, p_child text, p_claim uuid) returns void
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_inbound_poll_guard();
                update {{schema}}.{{InboundCursorTable}} c set claim = null, claimed_until = null
                  where c.source = p_source and c.namespace = p_namespace and c.{{InboundCursorChildColumn}} = p_child and c.claim = p_claim;
              end $$;
            create or replace function {{schema}}.levee_inbound_poll_release(p_source text, p_namespace text, p_claim uuid) returns void
              language sql security definer set search_path = {{schema}}, pg_temp
              as $$ select {{schema}}.levee_inbound_poll_release(p_source, p_namespace, '', p_claim) $$;
            -- A poll's bookkeeping: Levee's own transaction, as the platform.
            create or replace function {{schema}}.levee_inbound_poll_guard() returns void
              language plpgsql stable security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_inbound_guard();
                if not {{schema}}.levee_platform() then
                  raise exception 'A vendor''s polls are kept by Levee alone' using errcode = '42501';
                end if;
              end $$;
            -- A held socket's bookkeeping: Levee's own transaction, as the platform.
            create or replace function {{schema}}.levee_inbound_socket_guard() returns void
              language plpgsql stable security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_inbound_guard();
                if not {{schema}}.levee_platform() then
                  raise exception 'A vendor''s held sockets are kept by Levee alone' using errcode = '42501';
                end if;
              end $$;
            -- A connection's socket claimed by its next holder, in the transaction that holds its root: when no one holds it (none
            -- yet, released, or lapsed), or when the claim held is p_over, the one its successor was started to take over. It
            -- waits on an accept in flight, so all that commits under a claim commits before the next is taken. Its term, p_term,
            -- runs from once the row is held: no lease, this one or a renewal, is live past it.
            drop function if exists {{schema}}.levee_inbound_socket_take(text, text, text, uuid, interval);
            create or replace function {{schema}}.levee_inbound_socket_take(p_source text, p_namespace text, p_connection text, p_over uuid, p_lease interval,
              p_term interval)
              returns jsonb language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare r {{schema}}.{{InboundSocketTable}};
              declare v_until timestamptz;
              begin
                perform {{schema}}.levee_inbound_socket_guard();
                if p_term is null or not isfinite(p_term) or p_term <= interval '0' then
                  raise exception 'A held socket''s claim is taken for a term' using errcode = '22023';
                end if;
                insert into {{schema}}.{{InboundSocketTable}} (source, namespace, connection) values (p_source, p_namespace, p_connection) on conflict do nothing;
                select * into r from {{schema}}.{{InboundSocketTable}} c where c.source = p_source and c.namespace = p_namespace for update;
                if r.claim is not null and r.claimed_until > clock_timestamp() and r.claim is distinct from p_over then
                  return null;
                end if;
                v_until := clock_timestamp() + p_term;
                update {{schema}}.{{InboundSocketTable}} c set connection = p_connection, claim = gen_random_uuid(),
                    claimed_until = least(clock_timestamp() + p_lease, v_until), taken_at = clock_timestamp(), held_until = v_until,
                    at = clock_timestamp()
                  where c.source = p_source and c.namespace = p_namespace returning * into r;
                return jsonb_build_object('claim', r.claim, 'cursor', r.cursor);
              end $$;
            -- The connection's row, locked to the end of the transaction, while p_claim is the one held and live; null when it
            -- isn't. Judged once the lock is held, on the clock then: a wait behind a lock that changed nothing re-reads no row.
            create or replace function {{schema}}.levee_inbound_socket_held(p_source text, p_namespace text, p_claim uuid)
              returns {{schema}}.{{InboundSocketTable}} language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare r {{schema}}.{{InboundSocketTable}};
              begin
                select * into r from {{schema}}.{{InboundSocketTable}} c where c.source = p_source and c.namespace = p_namespace for update;
                if not found or r.claim is null or r.claim is distinct from p_claim or r.claimed_until <= clock_timestamp() then
                  return null;
                end if;
                return r;
              end $$;
            -- A holder's claim kept live another p_lease, while it's still the one held and live: null once it isn't.
            create or replace function {{schema}}.levee_inbound_socket_renew(p_source text, p_namespace text, p_claim uuid, p_lease interval)
              returns timestamptz language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_until timestamptz;
              begin
                perform {{schema}}.levee_inbound_socket_guard();
                if ({{schema}}.levee_inbound_socket_held(p_source, p_namespace, p_claim)).source is null then
                  return null;
                end if;
                -- Capped once the row is held, on the clock then: a renewal that waited on it extends nothing past the term.
                update {{schema}}.{{InboundSocketTable}} c set claimed_until = least(clock_timestamp() + p_lease, coalesce(c.held_until, 'infinity')), at = clock_timestamp()
                  where c.source = p_source and c.namespace = p_namespace
                  returning c.claimed_until into v_until;
                return v_until;
              end $$;
            -- An envelope the socket brought, kept as a webhook's delivery is, under the vendor's id for it, in this transaction,
            -- which also holds the root: only while p_claim is the one held, live, for this connection, and, when it carries a
            -- cursor, the cursor its holder last committed is the one kept; held false otherwise, before its key is looked at, so
            -- a superseded holder is answered nothing it could acknowledge, its duplicate included.
            create or replace function {{schema}}.levee_inbound_socket_accept(p_jobs regclass, p_source text, p_namespace text, p_claim uuid, p_from text,
              p_next text, p_id uuid, p_key text, p_payload text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text,
              p_max_attempts integer, p_holder text)
              returns jsonb language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare r {{schema}}.{{InboundSocketTable}};
              declare v_kept jsonb;
              begin
                perform {{schema}}.levee_inbound_socket_guard();
                if coalesce(p_key, '') = '' then
                  raise exception 'A socket''s envelope is named by the vendor''s id for it' using errcode = '22023';
                end if;
                r := {{schema}}.levee_inbound_socket_held(p_source, p_namespace, p_claim);
                if r.source is null or r.connection is distinct from p_connection or (p_next is not null and r.cursor is distinct from p_from) then
                  return jsonb_build_object('held', false);
                end if;
                v_kept := {{schema}}.levee_inbound_keep(p_jobs, p_id, p_source, p_namespace, 'vendor', p_key, p_connection, p_subject, p_scope, p_parent,
                  p_partition, p_payload, p_queue, p_max_attempts, 'socket', p_holder);
                if p_next is not null then
                  update {{schema}}.{{InboundSocketTable}} c set cursor = p_next, at = clock_timestamp() where c.source = p_source and c.namespace = p_namespace;
                end if;
                return v_kept || jsonb_build_object('held', true);
              end $$;
            -- As a Host from before 0.17.0 calls it through a rolling deploy: bound to no holder.
            create or replace function {{schema}}.levee_inbound_socket_accept(p_jobs regclass, p_source text, p_namespace text, p_claim uuid, p_from text,
              p_next text, p_id uuid, p_key text, p_payload text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text,
              p_max_attempts integer)
              returns jsonb language sql security definer set search_path = {{schema}}, pg_temp
              as $$ select {{schema}}.levee_inbound_socket_accept(p_jobs, p_source, p_namespace, p_claim, p_from, p_next, p_id, p_key, p_payload, p_connection,
                p_subject, p_scope, p_parent, p_partition, p_queue, p_max_attempts, null) $$;
            -- A holder's end with no successor: its claim given up, so the next take needn't wait for it to lapse.
            create or replace function {{schema}}.levee_inbound_socket_release(p_source text, p_namespace text, p_claim uuid) returns void
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_inbound_socket_guard();
                update {{schema}}.{{InboundSocketTable}} c set claim = null, claimed_until = null, at = clock_timestamp()
                  where c.source = p_source and c.namespace = p_namespace and c.claim = p_claim;
              end $$;
            -- A holder's claim held for share to the end of this transaction while it's the one held and live: what its credential
            -- is read under, in the connection's own transaction, so a holder superseded or lapsed opens nothing.
            create or replace function {{schema}}.levee_inbound_socket_fence(p_source text, p_namespace text, p_claim uuid) returns void
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare r {{schema}}.{{InboundSocketTable}};
              begin
                perform {{schema}}.levee_inbound_guard();
                select * into r from {{schema}}.{{InboundSocketTable}} c where c.source = p_source and c.namespace = p_namespace for share;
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
            create or replace function {{schema}}.levee_inbound_socket_due(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_connections text[],
              p_dead text[], p_dead_versions text[], p_lead interval, p_stale interval)
              returns setof text language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare r record;
              declare v_queued boolean;
              begin
                perform {{schema}}.levee_inbound_socket_guard();
                perform {{schema}}.levee_job_end_hold_of(p_jobs);
                perform pg_advisory_xact_lock(hashtext('{{InboundSocketJobKind}}'), hashtext(p_source));
                delete from {{schema}}.{{InboundSocketTable}} c using unnest(p_dead, p_dead_versions) as d(namespace, version)
                  where c.source = p_source and c.namespace = d.namespace and c.xmin::text = d.version and not (c.namespace = any(p_namespaces))
                    and (c.claim is null or c.claimed_until <= clock_timestamp());
                for r in select n.namespace, n.connection, c.claim, c.claimed_until, c.held_until
                    from unnest(p_namespaces, p_connections) as n(namespace, connection)
                    left join {{schema}}.{{InboundSocketTable}} c on c.source = p_source and c.namespace = n.namespace
                    order by n.namespace loop
                  continue when r.claim is not null and r.claimed_until > clock_timestamp() and r.held_until - p_lead > clock_timestamp();
                  execute format('select true from %s where kind = $1 and args ->> ''source'' = $2 and args ->> ''connection'' = $3 '
                    || 'and coalesce(args ->> ''over'', '''') = $4 '
                    || 'and (state::text in (''available'', ''pending'', ''scheduled'', ''retryable'') '
                    || 'or (state::text = ''running'' and attempted_at > clock_timestamp() - $5)) limit 1', p_jobs)
                    into v_queued using '{{InboundSocketJobKind}}', p_source, r.connection, coalesce(r.claim::text, ''), p_stale;
                  if v_queued is null then
                    execute {{JobInsert}}
                      using '{{InboundSocketJobKind}}', jsonb_build_object('source', p_source, 'connection', r.connection, 'over', r.claim), 1, p_queue;
                  end if;
                  return next r.namespace;
                end loop;
              end $$;
            -- A source's held sockets, each its claim, when it was taken and until when, for whatever starts their holders.
            create or replace function {{schema}}.levee_inbound_socket_holders(p_source text) returns setof jsonb
              language plpgsql stable security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_inbound_socket_guard();
                return query select jsonb_build_object('namespace', c.namespace, 'connection', c.connection, 'claim', c.claim, 'taken_at', c.taken_at,
                    'claimed_until', c.claimed_until, 'version', c.xmin::text)
                  from {{schema}}.{{InboundSocketTable}} c where c.source = p_source order by c.namespace;
              end $$;
            -- The partition a delivery writes in (version 5): its scope's, its partition, or the one a platform's was handed; null for
            -- a parent's, and a platform's not handed.
            create or replace function {{schema}}.levee_inbound_partition(p_receipt {{schema}}.{{InboundTable}}) returns text language sql immutable
              set search_path = {{schema}}, pg_temp
              as $$ select coalesce(split_part(p_receipt.bound_scope, '{{WorkScope.PartitionSeparator}}', 1), p_receipt.{{InboundPartitionColumn}}, p_receipt.{{InboundHandedColumn}}) $$;
            -- Whether that partition was ended, read in the statement's snapshot: never, where Levee's schema ends none.
            create or replace function {{schema}}.levee_inbound_ended(p_receipt {{schema}}.{{InboundTable}}) returns boolean language plpgsql stable
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if to_regclass('{{schema}}.{{LeveeSchema.PartitionEndedTable}}') is null then
                  return false;
                end if;
                return exists (select 1 from {{schema}}.{{LeveeSchema.PartitionEndedTable}} e where e.partition = {{schema}}.levee_inbound_partition(p_receipt));
              end $$;
            -- Whether the delivery was settled by its partition's ending, or its job's write refused by it.
            create or replace function {{schema}}.levee_inbound_ended_settled(p_receipt {{schema}}.{{InboundTable}}) returns boolean language sql immutable
              set search_path = {{schema}}, pg_temp
              as $$ select p_receipt.state = 'refused' and p_receipt.code is not distinct from '{{LeveeErrors.PartitionEnded}}' $$;
            revoke all on function {{schema}}.levee_inbound_partition({{schema}}.{{InboundTable}}) from public;
            revoke all on function {{schema}}.levee_inbound_ended({{schema}}.{{InboundTable}}) from public;
            revoke all on function {{schema}}.levee_inbound_ended_settled({{schema}}.{{InboundTable}}) from public;
            -- Whether a delivery may be kept under a binding to p_scope or p_partition: its partition held from its ending until the
            -- transaction commits, so an ending under way waits for what's kept and then ends it, and false where it was ended.
            -- Taken before the root's row is held, which an ending removing the app's rows locks.
            create or replace function {{schema}}.levee_inbound_binding_live(p_scope text, p_partition text) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                {{LeveeSchema.PartitionFenced(schema, $"coalesce(split_part(p_scope, '{WorkScope.PartitionSeparator}', 1), p_partition)")}}
                return true;
              exception when sqlstate '{{LeveeSchema.PartitionEndedState}}' then
                return false;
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
            -- delivery was accepted under: its subject, and its scope (as its holder, where its root's row was held), a scope of its partition, a partition of its parent, or,
            -- bound to the platform, as the system, no tenant's scope and no parent's level until it's handed to a partition,
            -- and a scope of that partition after. A platform's write at no tenant's level holds the delivery's row for share
            -- until it commits, so no handoff passes it, and leaves its mark, its transaction's own, so none follows it.
            create or replace function {{schema}}.levee_inbound_hold(p_receipt uuid, p_jobs regclass, p_job bigint, p_attempted timestamptz)
              returns void language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare r {{schema}}.{{InboundTable}};
              declare v_platform boolean;
              begin
                select * into r from {{schema}}.{{InboundTable}} i where i.id = p_receipt;
                if found and {{schema}}.levee_inbound_ended_settled(r) then
                  perform {{schema}}.levee_inbound_attempt(r, p_jobs, p_job, p_attempted);
                  raise exception 'The partition % was ended', {{schema}}.levee_inbound_partition(r) using errcode = '{{LeveeSchema.PartitionEndedState}}';
                end if;
                if not found or r.state <> 'pending' then
                  raise exception 'Delivery % isn''t pending', p_receipt using errcode = 'LVJ01';
                end if;
                v_platform := r.bound_scope is null and r.bound_parent is null and r.{{InboundPartitionColumn}} is null;
                if v_platform and {{schema}}.levee_scope() = '' then
                  select * into r from {{schema}}.{{InboundTable}} i where i.id = p_receipt for share;
                end if;
                perform {{schema}}.levee_inbound_attempt(r, p_jobs, p_job, p_attempted);
                if r.subject is distinct from current_setting('levee.subject', true)
                   or (r.bound_scope is not null and r.bound_scope is distinct from {{schema}}.levee_scope())
                   -- Held, as its holder alone, compared as the holder's policy compares: never a sibling, none, or every holder.
                   or (r.{{InboundHolderColumn}} is not null and ({{schema}}.levee_holders_any()
                       or r.{{InboundHolderColumn}} is distinct from (nullif({{schema}}.levee_holder(), '') collate "C")))
                   or (r.bound_parent is not null and r.bound_parent is distinct from {{schema}}.levee_parent())
                   or (r.{{InboundPartitionColumn}} is not null
                       and ({{schema}}.levee_scope() = '' or split_part({{schema}}.levee_scope(), '{{WorkScope.PartitionSeparator}}', 1) <> r.{{InboundPartitionColumn}}))
                   or (v_platform and current_setting('levee.system', true) is distinct from 'on')
                   or (v_platform and {{schema}}.levee_scope() = '' and ({{schema}}.levee_parent() is not null or r.{{InboundHandedColumn}} is not null))
                   or (v_platform and {{schema}}.levee_scope() <> ''
                       and (r.{{InboundHandedColumn}} is null or {{schema}}.levee_platform()
                            or split_part({{schema}}.levee_scope(), '{{WorkScope.PartitionSeparator}}', 1) <> r.{{InboundHandedColumn}})) then
                  raise exception 'Delivery %''s write runs outside the binding it was accepted under', p_receipt using errcode = '42501';
                end if;
                if v_platform and {{schema}}.levee_scope() = '' then
                  insert into {{schema}}.{{InboundPlatformWriteTable}} (receipt, tx) values (r.id, txid_current()) on conflict do nothing;
                end if;
              end $$;
            -- A platform's delivery handed to one partition by its job's running attempt, the first time: answered what's
            -- recorded, the partition, or '' where it wrote at the platform's level already. Its row held for update, so a
            -- platform write in flight commits first.
            create or replace function {{schema}}.levee_inbound_hand(p_receipt uuid, p_jobs regclass, p_job bigint, p_attempted timestamptz, p_partition text)
              returns text language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare r {{schema}}.{{InboundTable}};
              declare v_ended boolean := false;
              begin
                perform {{schema}}.levee_inbound_guard();
                if coalesce(p_partition, '') = '' or strpos(p_partition, '{{WorkScope.PartitionSeparator}}') > 0 then
                  raise exception 'A delivery is handed a partition, not %', coalesce(p_partition, 'null') using errcode = '22023';
                end if;
                -- The partition held before the delivery's row, which its ending settles; one ended is handed to, and ends it.
                begin
                  {{LeveeSchema.PartitionFenced(schema, "p_partition")}}
                exception when sqlstate '{{LeveeSchema.PartitionEndedState}}' then
                  v_ended := true;
                end;
                select * into r from {{schema}}.{{InboundTable}} i where i.id = p_receipt for update;
                -- Settled by the ending under this very attempt: answered where it was handed, and its writes there are refused.
                if found and {{schema}}.levee_inbound_ended_settled(r) and r.{{InboundHandedColumn}} is not null then
                  perform {{schema}}.levee_inbound_attempt(r, p_jobs, p_job, p_attempted);
                  return r.{{InboundHandedColumn}};
                end if;
                if not found or r.state <> 'pending' then
                  raise exception 'Delivery % isn''t pending', p_receipt using errcode = 'LVJ01';
                end if;
                perform {{schema}}.levee_inbound_attempt(r, p_jobs, p_job, p_attempted);
                if r.bound_scope is not null or r.bound_parent is not null or r.{{InboundPartitionColumn}} is not null then
                  raise exception 'Delivery % isn''t the platform''s: only a platform''s delivery is handed a partition', p_receipt using errcode = '42501';
                end if;
                if r.{{InboundHandedColumn}} is not null then
                  return r.{{InboundHandedColumn}};
                end if;
                if exists (select 1 from {{schema}}.{{InboundPlatformWriteTable}} w where w.receipt = r.id) then
                  return '';
                end if;
                update {{schema}}.{{InboundTable}} i set {{InboundHandedColumn}} = p_partition,
                    state = case when v_ended then 'refused' else i.state end, code = case when v_ended then '{{LeveeErrors.PartitionEnded}}' else i.code end,
                    reason = case when v_ended then '{{EndedReason}}' else i.reason end, settled_at = case when v_ended then clock_timestamp() else i.settled_at end
                  where i.id = r.id;
                return p_partition;
              end $$;
            -- The delivery its job's attempt processes, as the attempt begins: counted once per attempt, whatever loads it.
            create or replace function {{schema}}.levee_inbound_load(p_jobs regclass, p_job bigint, p_attempted timestamptz)
              returns jsonb language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare r {{schema}}.{{InboundTable}};
              declare v_partition text;
              begin
                perform {{schema}}.levee_inbound_guard();
                -- Its partition held before its row: an ending under way is waited for, and then read.
                select {{schema}}.levee_inbound_partition(d) into v_partition from {{schema}}.{{InboundTable}} d where d.job_table = p_jobs and d.job_id = p_job;
                begin
                  {{LeveeSchema.PartitionFenced(schema, "v_partition")}}
                exception when sqlstate '{{LeveeSchema.PartitionEndedState}}' then
                  null;
                end;
                select * into r from {{schema}}.{{InboundTable}} i where i.job_table = p_jobs and i.job_id = p_job for update;
                if not found then
                  return null;
                end if;
                if {{schema}}.levee_inbound_partition(r) is distinct from v_partition then
                  raise exception 'Delivery %''s binding changed as it was loaded', r.id using errcode = '40001';
                end if;
                perform {{schema}}.levee_inbound_attempt(r, p_jobs, p_job, p_attempted);
                -- Kept, reopened or handed to a partition since ended: settled here, never processed.
                if r.state = 'pending' and {{schema}}.levee_inbound_ended(r) then
                  update {{schema}}.{{InboundTable}} i set state = 'refused', code = '{{LeveeErrors.PartitionEnded}}', reason = '{{EndedReason}}',
                      settled_at = clock_timestamp()
                    where i.id = r.id returning * into r;
                end if;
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
                -- Its partition's ending settled it under this very attempt, which finishes as it is: no rescuer takes it over.
                if found and {{schema}}.levee_inbound_ended_settled(r) then
                  perform {{schema}}.levee_inbound_attempt(r, p_jobs, p_job, p_attempted);
                  return;
                end if;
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
                delete from {{schema}}.{{LeveeSchema.IdempotencyTable}} k using {{schema}}.{{InboundTable}} i
                  where i.source = p_source and i.state <> 'pending' and i.payload is null
                    and starts_with(k.key, 'inbound' || chr(31) || i.id::text || chr(31));
                delete from {{schema}}.{{InboundTable}} i
                  where i.source = p_source and i.state <> 'pending' and i.payload is null and i.last_received_at <= clock_timestamp() - p_retain;
              end $$;
            -- Whether the transaction holds a delivery's holder: none bound, or exactly its, or every holder's.
            create or replace function {{schema}}.levee_inbound_holds(r {{schema}}.{{InboundTable}}) returns boolean
              language sql stable security definer set search_path = {{schema}}, pg_temp
              as $$ select r.{{InboundHolderColumn}} is null or {{schema}}.levee_holders_any()
                       or r.{{InboundHolderColumn}} = (nullif({{schema}}.levee_holder(), '') collate "C") $$;
            -- Whether the transaction may see a delivery: the platform; the delivery's scope, or a scope of its partition; or, at
            -- its parent's level, its parent's. A held one only by its holder, or reaching every holder, as a held row is seen.
            create or replace function {{schema}}.levee_inbound_visible(r {{schema}}.{{InboundTable}}) returns boolean
              language sql stable security definer set search_path = {{schema}}, pg_temp
              as $$ select ({{schema}}.levee_platform()
                       or (r.bound_scope is not null and r.bound_scope = {{schema}}.levee_scope())
                       or (r.{{InboundPartitionColumn}} is not null and {{schema}}.levee_scope() <> ''
                           and r.{{InboundPartitionColumn}} = split_part({{schema}}.levee_scope(), '{{WorkScope.PartitionSeparator}}', 1))
                       or (r.bound_parent is not null and {{schema}}.levee_parent_level() and r.bound_parent = {{schema}}.levee_parent()))
                     and {{schema}}.levee_inbound_holds(r) $$;
            -- A source's deliveries the transaction may see, received since p_since, oldest first; never a payload.
            create or replace function {{schema}}.levee_inbound_list(p_source text, p_since timestamptz, p_take integer) returns setof jsonb
              language sql stable security definer set search_path = {{schema}}, pg_temp
              as $$ select to_jsonb(r) - 'payload' || jsonb_build_object('replayable', r.state not in ('pending', 'processed') and r.payload is not null
                      and not {{schema}}.levee_inbound_ended(r))
                    from {{schema}}.{{InboundTable}} r
                    where r.source = p_source and r.last_received_at >= p_since and {{schema}}.levee_inbound_visible(r)
                    order by r.received_at, r.id
                    limit greatest(p_take, 0) $$;
            -- A delivery processed again, once its caller has found it theirs to replay: a new budget of attempts, its binding,
            -- what it decided and where it was handed kept, so it resumes where it was. The owner's alone, behind each entry point.
            create or replace function {{schema}}.levee_inbound_replay_of(p_receipt uuid, p_jobs regclass, p_queue text, p_max_attempts integer) returns void
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                update {{schema}}.{{InboundTable}} i set state = 'pending', attempts = 0, code = null, reason = null, settled_at = null, last_attempted_at = null
                  where i.id = p_receipt;
                perform {{schema}}.levee_inbound_enqueue(p_jobs, p_receipt, p_queue, p_max_attempts);
              end $$;
            -- A delivery that didn't process, processed again: a new budget of attempts, what its writes committed and what it
            -- decided kept, so it resumes where it was. Only in its own scope or a scope of its partition, or by the platform (a
            -- parent's delivery, since a parent's level writes nothing), and a held one by its holder; its queue the source's, from p_queues.
            create or replace function {{schema}}.levee_inbound_replay(p_receipt uuid, p_jobs regclass, p_queues jsonb) returns text
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare r {{schema}}.{{InboundTable}};
              declare v_partition text;
              begin
                -- Held to the caller before anything is locked or held: another scope's delivery is neither seen nor held up. Then its
                -- partition held before its row, which an ending settles: an ended one's is refused, one ending waits for it.
                select {{schema}}.levee_inbound_partition(d) into v_partition from {{schema}}.{{InboundTable}} d
                  where d.id = p_receipt and ({{schema}}.levee_platform() or (d.bound_scope is not null and d.bound_scope = {{schema}}.levee_scope())
                    or (d.{{InboundPartitionColumn}} is not null and {{schema}}.levee_scope() <> ''
                        and d.{{InboundPartitionColumn}} = split_part({{schema}}.levee_scope(), '{{WorkScope.PartitionSeparator}}', 1)))
                    and {{schema}}.levee_inbound_holds(d);
                if not found then
                  return 'not_found';
                end if;
                {{LeveeSchema.PartitionFenced(schema, "v_partition")}}
                select * into r from {{schema}}.{{InboundTable}} i
                  where i.id = p_receipt and ({{schema}}.levee_platform() or (i.bound_scope is not null and i.bound_scope = {{schema}}.levee_scope())
                    or (i.{{InboundPartitionColumn}} is not null and {{schema}}.levee_scope() <> ''
                        and i.{{InboundPartitionColumn}} = split_part({{schema}}.levee_scope(), '{{WorkScope.PartitionSeparator}}', 1)))
                    and {{schema}}.levee_inbound_holds(i)
                  for update;
                if not found then
                  return 'not_found';
                end if;
                if {{schema}}.levee_inbound_partition(r) is distinct from v_partition then
                  raise exception 'Delivery %''s binding changed as it was replayed', r.id using errcode = '40001';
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
                perform {{schema}}.levee_inbound_replay_of(r.id, p_jobs, coalesce(p_queues ->> r.source, 'default'), r.max_attempts);
                return 'replayed';
              end $$;
            revoke all on function {{schema}}.levee_inbound_guard() from public;
            revoke all on function {{schema}}.levee_inbound_replay_of(uuid, regclass, text, integer) from public;
            revoke all on function {{schema}}.levee_inbound_enqueue(regclass, uuid, text, integer) from public;
            revoke all on function {{schema}}.levee_inbound_attempt({{schema}}.{{InboundTable}}, regclass, bigint, timestamptz) from public;
            revoke all on function {{schema}}.levee_inbound_visible({{schema}}.{{InboundTable}}) from public;
            revoke all on function {{schema}}.levee_inbound_holds({{schema}}.{{InboundTable}}) from public;
            revoke all on function {{schema}}.levee_inbound_keep(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer, text, text) from public;
            revoke all on function {{schema}}.levee_inbound_poll_held(text, text, text, uuid, text) from public;
            revoke all on function {{schema}}.levee_inbound_poll_bound(text) from public;
            revoke all on function {{schema}}.levee_inbound_poll_bound_holds(jsonb, jsonb) from public;
            revoke all on function {{schema}}.levee_inbound_poll_bound_continues(jsonb, jsonb) from public;
            revoke all on function {{schema}}.levee_inbound_poll_swept(regclass, text, text, text[], text[], text[], text[], text[], text[], text[], interval) from public;
            revoke all on function {{schema}}.levee_inbound_poll_guard() from public;
            revoke all on function {{schema}}.levee_inbound_socket_guard() from public;
            revoke all on function {{schema}}.levee_inbound_socket_held(text, text, uuid) from public;
            {{string.Join("\n", InboundFunctions(schema).Concat(InboundPollFunctions(schema)).Concat(InboundSocketFunctions(schema)).Select(f => $"revoke all on function {f} from public;"))}}
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", InboundFunctions(schema).Concat(InboundPollFunctions(schema)).Concat(InboundSocketFunctions(schema)))}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>The partition a delivery is bound to, any of its scopes (0.10.0): an inbox without it binds a partition's root to its own key alone.</summary>
    internal const string InboundPartitionColumn = "bound_partition";

    /// <summary>The inbox's check that a delivery bound to a partition is bound to nothing else (0.10.0).</summary>
    internal const string InboundPartitionCheck = "levee_inbound_partition";

    /// <summary>That check's definition, as Postgres prints it.</summary>
    internal const string InboundPartitionCheckDefinition = "CHECK (((bound_partition IS NULL) OR ((bound_scope IS NULL) AND (bound_parent IS NULL))))";

    /// <summary>The one partition a platform's delivery was handed to (0.10.0).</summary>
    internal const string InboundHandedColumn = "handed_to";

    /// <summary>The inbox's check that only a platform's delivery is handed a partition (0.10.0).</summary>
    internal const string InboundHandedCheck = "levee_inbound_handed";

    /// <summary>That check's definition, as Postgres prints it.</summary>
    internal const string InboundHandedCheckDefinition =
        "CHECK (((handed_to IS NULL) OR ((bound_scope IS NULL) AND (bound_parent IS NULL) AND (bound_partition IS NULL))))";

    /// <summary>The holder a delivery's root's row was held by (0.17.0), in its scope's binding alone: an inbox without it binds no holder.</summary>
    internal const string InboundHolderColumn = "bound_holder";

    /// <summary>The inbox's check that a delivery bound to a holder is bound to a scope (0.17.0).</summary>
    internal const string InboundHolderCheck = "levee_inbound_holder";

    /// <summary>That check's definition, as Postgres prints it.</summary>
    internal const string InboundHolderCheckDefinition = "CHECK (((bound_holder IS NULL) OR (bound_scope IS NOT NULL)))";

    /// <summary>Each transaction a platform's delivery wrote in at the platform's level (0.10.0): it's never handed to a partition after.</summary>
    internal const string InboundPlatformWriteTable = "levee_inbound_platform_write";

    /// <summary>Each polled connection's cursor and lease (0.9.0), by source and namespace.</summary>
    internal const string InboundCursorTable = "levee_inbound_cursor";

    /// <summary>The job kind one connection's poll runs as, inserted by <c>levee_inbound_poll_due</c> alone.</summary>
    internal const string InboundPollJobKind = "levee_inbound_poll_connection";

    /// <summary>The count of later copies that took a rejected delivery's place (0.9.0): an inbox without it keeps the copy as a duplicate.</summary>
    internal const string InboundReopenedColumn = "reopened";

    /// <summary>A polled cursor's child (0.12.0): empty for a connection polled whole.</summary>
    internal const string InboundCursorChildColumn = "child";

    /// <summary>What a polled cursor is bound to (0.22.0): its root's grant and the consent it was read under.</summary>
    internal const string InboundCursorBoundColumn = "bound";

    /// <summary>What the runtime role is granted of a vendor's polls: every one of their functions it calls, and 0.11.0's a Host of it calls through an upgrade.</summary>
    internal static string[] InboundPollFunctions(string schema) => [.. InboundPollFunctionsBound(schema), PollHolderAccept(schema), .. InboundPollFunctionsBeforeHolders(schema)];

    /// <summary>A poll bound to its root's grant and consent (0.22.0): its fan-out, claim, accept and back-off.</summary>
    internal static string[] InboundPollFunctionsBound(string schema) =>
    [
        $"{schema}.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], text[], text[], text[], text[], text[], text[], text[], interval)",
        $"{schema}.levee_inbound_poll_claim(text, text, text, text, interval, text)",
        $"{schema}.levee_inbound_poll_accept(regclass, text, text, text, uuid, text, text, interval, jsonb, text, text, text, text, text, text, integer, text, text)",
        $"{schema}.levee_inbound_poll_refused(text, text, text, uuid, text, interval, text)",
    ];

    /// <summary>What a poll's Host from before 0.17.0 calls, its accept binding no holder.</summary>
    internal static string[] InboundPollFunctionsBeforeHolders(string schema) =>
    [
        .. InboundPollFanOut(schema),
        $"{schema}.levee_inbound_poll_claim(text, text, text, text, interval)",
        $"{schema}.levee_inbound_poll_accept(regclass, text, text, text, uuid, text, text, interval, jsonb, text, text, text, text, text, text, integer)",
        $"{schema}.levee_inbound_poll_refused(text, text, text, uuid, text, interval)",
        $"{schema}.levee_inbound_poll_release(text, text, text, uuid)",
        .. InboundPollLegacy(schema),
    ];

    /// <summary>A poll's fan-out as 0.12.0 makes it: a cursor per child, and a job naming its root, namespace and child.</summary>
    internal static string[] InboundPollFanOut(string schema) =>
    [
        $"{schema}.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], text[], text[], text[], interval)",
        $"{schema}.levee_inbound_poll_cursors(text)",
    ];

    /// <summary>
    /// 0.11.0's polls, each its connection whole, kept over 0.12.0's for a Host of 0.11.0 through a rolling upgrade; its fan-out
    /// first, which no installation from before 0.11.0 has.
    /// </summary>
    internal static string[] InboundPollLegacy(string schema) =>
    [
        LegacyPollDue(schema),
        $"{schema}.levee_inbound_poll_claim(text, text, text, interval)",
        $"{schema}.levee_inbound_poll_accept(regclass, text, text, uuid, text, text, jsonb, text, text, text, text, text, text, integer)",
        $"{schema}.levee_inbound_poll_refused(text, text, uuid, text, interval)",
        $"{schema}.levee_inbound_poll_release(text, text, uuid)",
    ];

    /// <summary>0.11.0's fan-out, which no installation from before 0.11.0 has.</summary>
    internal static string LegacyPollDue(string schema) => $"{schema}.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], interval)";

    /// <summary>Each held socket's claim and cursor (0.11.0), by source and namespace.</summary>
    internal const string InboundSocketTable = "levee_inbound_socket";

    /// <summary>The inbox's check of the way a delivery came in (0.11.0): a webhook, a poll or a held socket.</summary>
    internal const string InboundViaCheck = "levee_inbound_via";

    /// <summary>0.9.0's check of it, a webhook or a poll, as Postgres prints it.</summary>
    internal const string LegacyInboundViaCheck = "CHECK ((via = ANY (ARRAY['webhook'::text, 'poll'::text])))";

    /// <summary>What the runtime role is granted of a vendor's held sockets (0.11.0): every one of their functions it calls.</summary>
    internal static string[] InboundSocketFunctions(string schema) => [SocketHolderAccept(schema), .. InboundSocketFunctionsBeforeHolders(schema)];

    /// <summary>What a held socket's Host from before 0.17.0 calls, its accept binding no holder.</summary>
    internal static string[] InboundSocketFunctionsBeforeHolders(string schema) =>
    [
        $"{schema}.levee_inbound_socket_take(text, text, text, uuid, interval, interval)",
        $"{schema}.levee_inbound_socket_renew(text, text, uuid, interval)",
        $"{schema}.levee_inbound_socket_accept(regclass, text, text, uuid, text, text, uuid, text, text, text, text, text, text, text, text, integer)",
        $"{schema}.levee_inbound_socket_release(text, text, uuid)",
        $"{schema}.levee_inbound_socket_holders(text)",
        $"{schema}.levee_inbound_socket_fence(text, text, uuid)",
        $"{schema}.levee_inbound_socket_due(regclass, text, text, text[], text[], text[], text[], interval, interval)",
    ];

    /// <summary>The job kind a connection's holder runs as, inserted by <c>levee_inbound_socket_due</c> alone.</summary>
    internal const string InboundSocketJobKind = "levee_inbound_socket_hold";

    /// <summary>
    /// The statement inserting a job into <c>p_jobs</c> by Oxbow's own insert, in that table's schema, its name the table's with
    /// <c>_insert</c>: bound to the kind, the args, the attempts and the queue, in that order. Oxbow's wakes the queue as the
    /// transaction commits.
    /// </summary>
    private const string JobInsert = "(select format('select %I.%I($1, $2, $3, $4)', n.nspname, c.relname || '_insert') "
        + "from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace where c.oid = p_jobs)";

    /// <summary>Oxbow's attempts past a delivery's own, for runs that crash before Levee decides: the delivery's count is what ends it.</summary>
    internal const int InboundAttemptMargin = 3;

    /// <summary>A webhook's accept binding its delivery to its root's row's holder (0.17.0), beside the one a Host from before calls.</summary>
    internal static string HolderAccept(string schema) =>
        $"{schema}.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer, text)";

    /// <summary>A poll's accept binding its page to its root's row's holder (0.17.0).</summary>
    internal static string PollHolderAccept(string schema) =>
        $"{schema}.levee_inbound_poll_accept(regclass, text, text, text, uuid, text, text, interval, jsonb, text, text, text, text, text, text, integer, text)";

    /// <summary>A held socket's accept binding its envelope to its root's row's holder (0.17.0).</summary>
    internal static string SocketHolderAccept(string schema) =>
        $"{schema}.levee_inbound_socket_accept(regclass, text, text, uuid, text, text, uuid, text, text, text, text, text, text, text, text, integer, text)";

    /// <summary>What the runtime role is granted of a vendor's deliveries: every one of their functions it calls.</summary>
    internal static string[] InboundFunctions(string schema) => [HolderAccept(schema), BindingLive(schema), .. InboundFunctionsBeforeHolders(schema)];

    /// <summary>What every path that keeps a delivery asks first, before the root it's bound by (version 5).</summary>
    internal static string BindingLive(string schema) => $"{schema}.levee_inbound_binding_live(text, text)";

    /// <summary>What a webhook's Host from before 0.17.0 calls, its accept binding no holder.</summary>
    internal static string[] InboundFunctionsBeforeHolders(string schema) =>
    [
        $"{schema}.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer)",
        $"{schema}.levee_inbound_hold(uuid, regclass, bigint, timestamptz)",
        $"{schema}.levee_inbound_load(regclass, bigint, timestamptz)",
        $"{schema}.levee_inbound_decide(uuid, text, text)",
        $"{schema}.levee_inbound_decision(uuid, text)",
        $"{schema}.levee_inbound_hand(uuid, regclass, bigint, timestamptz, text)",
        $"{schema}.levee_inbound_settle(regclass, bigint, timestamptz, text, text, text)",
        $"{schema}.levee_inbound_stranded(regclass, text)",
        $"{schema}.levee_inbound_requeue(uuid, regclass, text)",
        $"{schema}.levee_inbound_sweep(text, interval, interval)",
        $"{schema}.levee_inbound_list(text, timestamptz, integer)",
        $"{schema}.levee_inbound_replay(uuid, regclass, jsonb)",
    ];
}
