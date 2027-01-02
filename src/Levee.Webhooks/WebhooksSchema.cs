using Levee.EntityFrameworkCore;

namespace Levee.Webhooks;

/// <summary>
/// Webhooks' part of the app's database: each scope's endpoints, what was recorded for each, and each attempt, every table
/// owner-private and reached through these functions alone. What's delivered to whom is recorded by a trigger on the audit, in
/// the write's own transaction: the endpoints of the record's exact scope subscribed to an event it carries, its body fixed
/// from what the audit keeps, so a write that rolls back records nothing and a subscription changed later changes nothing.
/// </summary>
internal sealed class WebhooksSchema : ModuleSchema
{
    public const string EndpointTable = "levee_webhook_endpoint";

    public const string DeliveryTable = "levee_webhook_delivery";

    public const string AttemptTable = "levee_webhook_attempt";

    /// <summary>
    /// The schema's version: 2 keeps a replay asked for while an attempt is on the wire until that attempt has settled; 3 lets staff
    /// read and replay every scope's; 4 ends a partition's endpoints and its deliveries still to send as it's ended, and holds a
    /// subscription and a replay to its partition's fence.
    /// </summary>
    public const int Version = 4;

    public const string Trigger = "levee_webhook_record";

    /// <summary>The trigger's <c>pg_trigger.tgtype</c>: for each row (1), on insert (4), after it (no before bit).</summary>
    public const int TriggerType = 5;

    /// <summary>How long a delivery is kept once it was last sent or failed, before the job's sweep removes it with its attempts.</summary>
    public const string Kept = "30 days";

    /// <summary>The longest wait between a delivery's attempts.</summary>
    public const string LongestWait = "6 hours";

    public override string Install(string schema) =>
        Tables(schema) + "\n" + Recording(schema) + "\n" + Tenants(schema) + "\n" + Sending(schema) + "\n" + Staff(schema) + "\n" + Ending(schema);

    /// <summary>
    /// A partition's endpoints and deliveries ended as it's ended, every scope's of it (version 4), by core's
    /// <c>levee_partition_end</c> alone, so granted to no one. Each delivery still to send, claimed or not, ends unsent, the reason
    /// its outcome (<c>scope.ended</c>, as an attempt refused by the ended partition is recorded): one claimed opens nothing after,
    /// and one on the wire, whose operation's unit holds the partition until it commits, finishes first and records nothing after.
    /// Each endpoint is retired, as an unsubscription retires it: nothing more is recorded for it, and the sweep removes it once
    /// its deliveries are gone.
    /// </summary>
    private static string Ending(string schema) => $$"""
        create or replace function {{schema}}.levee_partition_end_webhooks(p_partition text) returns void language plpgsql volatile security definer
          set search_path = {{schema}}, pg_temp
          as $$
          begin
            update {{schema}}.{{DeliveryTable}} d set state = 'failed', last_outcome = '{{LeveeErrors.PartitionEnded}}', ended_at = now(), claim = null,
                claimed_until = null, replay_pending = false
              where {{LeveeSchema.InPartition("d.scope", "p_partition")}} and d.state = 'pending';
            update {{schema}}.{{EndpointTable}} e set retired_at = now()
              where {{LeveeSchema.InPartition("e.scope", "p_partition")}} and e.retired_at is null;
          end $$;
        revoke all on function {{schema}}.levee_partition_end_webhooks(text) from public;
        """;

    public override IReadOnlyList<ModuleFunction> Functions(string schema) => [.. Runtime(schema).Select(f => new ModuleFunction(ModuleRole.Runtime, f))];

    /// <summary>What the runtime role reaches webhooks through: a scope's own, the delivery operation's, and Levee's job's.</summary>
    internal static string[] Runtime(string schema) =>
    [
        $"{schema}.levee_webhook_subscribe(uuid, text, bytea, text[])", $"{schema}.levee_webhook_unsubscribe(uuid)",
        $"{schema}.levee_webhook_rotating(uuid)", $"{schema}.levee_webhook_rotate(uuid, text, bytea, interval)",
        $"{schema}.levee_webhook_turn_on(uuid)", $"{schema}.levee_webhook_list()", $"{schema}.levee_webhook_deliveries(uuid)",
        $"{schema}.levee_webhook_replay(uuid)", $"{schema}.levee_webhook_open(uuid, uuid)",
        $"{schema}.levee_webhook_due(integer, interval)", $"{schema}.levee_webhook_attempted(uuid, uuid, text, boolean, boolean, integer, interval, integer)",
        $"{schema}.levee_webhook_release(uuid, uuid)",
        $"{schema}.levee_webhook_admin_deliveries(text, uuid, text, timestamptz, uuid, integer)", $"{schema}.levee_webhook_admin_replay(text, uuid)",
    ];

    /// <summary>
    /// Every scope's deliveries for staff, from Levee's admin operations alone: what each was and how it went, never its body,
    /// its endpoint's path or a secret; and a replay of one named with its tenant, as the tenant's own replay makes it.
    /// </summary>
    private static string Staff(string schema) => $$"""
        create or replace function {{schema}}.levee_webhook_admin_guard() returns void
          language plpgsql stable set search_path = {{schema}}, pg_temp
          as $$
          begin
            if coalesce(current_setting('{{StaffAdmin.Setting}}', true), '') <> '{{StaffAdmin.Mark}}' or not coalesce({{schema}}.levee_platform(), false) then
              raise exception 'Every scope''s webhooks are administered by Levee''s staff operations alone' using errcode = '42501';
            end if;
          end $$;
        revoke all on function {{schema}}.levee_webhook_admin_guard() from public;
        -- Newest first, a page at a time below (p_before_at, p_before_id).
        create or replace function {{schema}}.levee_webhook_admin_deliveries(p_scope text, p_endpoint uuid, p_state text, p_before_at timestamptz,
          p_before_id uuid, p_take integer) returns setof jsonb
          language plpgsql stable security definer set search_path = {{schema}}, pg_temp
          as $$
          begin
            perform {{schema}}.levee_webhook_admin_guard();
            return query select jsonb_build_object('id', d.id, 'endpoint', d.endpoint, 'stored', e.endpoint, 'scope', d.scope,
                'message', d.message, 'event', d.event, 'recorded_at', d.recorded_at, 'state', d.state, 'attempts', d.attempts,
                'next_at', case when d.state = 'pending' then d.next_at end, 'last_outcome', d.last_outcome, 'sent_at', d.sent_at,
                'replay_pending', d.replay_pending, 'endpoint_off', e.off_at is not null, 'endpoint_retired', e.retired_at is not null)
              from {{schema}}.{{DeliveryTable}} d join {{schema}}.{{EndpointTable}} e on e.id = d.endpoint
              where (p_scope is null or d.scope = p_scope) and (p_endpoint is null or d.endpoint = p_endpoint)
                and (p_state is null or d.state = p_state)
                and (p_before_at is null or (d.recorded_at, d.id) < (p_before_at, p_before_id))
              order by d.recorded_at desc, d.id desc
              limit least(greatest(p_take, 0), 100);
          end $$;
        -- One delivery, named with its tenant: an unsubscribed endpoint's is left as it is, an endpoint turned off is sent once
        -- the tenant turns it on, and one on the wire is sent again once that attempt has settled.
        create or replace function {{schema}}.levee_webhook_admin_replay(p_scope text, p_delivery uuid) returns text
          language plpgsql volatile security definer set search_path = {{schema}}, pg_temp
          as $$
          declare
            v_off boolean;
            v_retired boolean;
          begin
            perform {{schema}}.levee_webhook_admin_guard();
            if current_setting('transaction_read_only') = 'on' then
              raise exception 'A webhook is replayed in a write' using errcode = '25006';
            end if;
            -- Its partition held before its row, which an ending ends: an ended one's is refused, one ending waits for it.
            {{LeveeSchema.PartitionFenced(schema, "p_scope")}}
            select e.off_at is not null, e.retired_at is not null into v_off, v_retired
              from {{schema}}.{{DeliveryTable}} d join {{schema}}.{{EndpointTable}} e on e.id = d.endpoint
              where d.id = p_delivery and d.scope = p_scope
              for update of d;
            if not found then
              return 'not_found';
            end if;
            if v_retired then
              return 'retired';
            end if;
            perform {{schema}}.levee_webhook_replay_of(p_delivery, p_scope);
            return case when v_off then 'held_off' else 'replayed' end;
          end $$;
        """;

    private static string Tables(string schema) => $$"""
        create table if not exists {{schema}}.{{EndpointTable}} (
          id uuid primary key,
          scope text not null check (scope <> ''),
          endpoint text not null,
          secret_a bytea,
          secret_b bytea,
          newest_b boolean not null default false,
          older_until timestamptz,
          names text[] not null,
          subscribed_at timestamptz not null default now(),
          subscribed_by text not null,
          retired_at timestamptz,
          off_at timestamptz,
          off_reason text,
          failures integer not null default 0
        );
        create index if not exists {{EndpointTable}}_scope on {{schema}}.{{EndpointTable}} (scope) where retired_at is null;
        revoke all on table {{schema}}.{{EndpointTable}} from public;
        create table if not exists {{schema}}.{{DeliveryTable}} (
          id uuid primary key,
          endpoint uuid not null references {{schema}}.{{EndpointTable}} (id),
          scope text not null,
          message text not null,
          event text not null,
          body jsonb not null,
          recorded_at timestamptz not null,
          state text not null default 'pending' check (state in ('pending', 'sent', 'failed')),
          attempts integer not null default 0,
          budget integer not null default 0,
          next_at timestamptz not null default now(),
          claim uuid,
          claimed_until timestamptz,
          last_outcome text,
          sent_at timestamptz,
          ended_at timestamptz,
          replay_pending boolean not null default false,
          unique (endpoint, message)
        );
        alter table {{schema}}.{{DeliveryTable}} add column if not exists replay_pending boolean not null default false;
        create index if not exists {{DeliveryTable}}_due on {{schema}}.{{DeliveryTable}} (next_at) where state = 'pending';
        create index if not exists {{DeliveryTable}}_recorded on {{schema}}.{{DeliveryTable}} (endpoint, recorded_at desc);
        revoke all on table {{schema}}.{{DeliveryTable}} from public;
        create table if not exists {{schema}}.{{AttemptTable}} (
          delivery uuid not null references {{schema}}.{{DeliveryTable}} (id) on delete cascade,
          n integer not null,
          at timestamptz not null default now(),
          outcome text not null,
          receiver boolean not null,
          primary key (delivery, n)
        );
        revoke all on table {{schema}}.{{AttemptTable}} from public;
        """;

    /// <summary>
    /// The trigger on the audit: each record of a scope, the operation's own event under the name this release publishes it by
    /// (<c>levee.audit_event</c>, set by the audit's writer; none is the operation's own event unpublished), and each event it
    /// tracked, its id its place in the record (<c>{audit id}:{n}</c>), as a committed drain reads them.
    /// </summary>
    private static string Recording(string schema) => $$"""
        create or replace function {{schema}}.levee_webhook_recorded() returns trigger language plpgsql security definer
          set search_path = {{schema}}, pg_temp
          as $$
          declare v_event text := nullif(current_setting('levee.audit_event', true), '');
          declare v_at text := to_char(new.at at time zone 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"');
          begin
            -- A holder's write, or one reaching every holder's rows, may carry what the scope's own callers can't read: a tenant's
            -- endpoints, the scope's, are sent none of it.
            if new.scope is null or {{schema}}.levee_holder() <> '' or {{schema}}.levee_holders_any() then
              return null;
            end if;
            if v_event is not null then
              insert into {{schema}}.{{DeliveryTable}} (id, endpoint, scope, message, event, body, recorded_at)
                select gen_random_uuid(), e.id, new.scope, new.id::text, v_event,
                    jsonb_build_object('type', v_event, 'timestamp', v_at, 'data', jsonb_build_object('input', new.input, 'result', new.result)), new.at
                  from {{schema}}.{{EndpointTable}} e
                  where e.scope = new.scope and e.retired_at is null and v_event = any (e.names)
                on conflict do nothing;
            end if;
            if jsonb_typeof(new.events) = 'array' then
              insert into {{schema}}.{{DeliveryTable}} (id, endpoint, scope, message, event, body, recorded_at)
                select gen_random_uuid(), e.id, new.scope, new.id::text || ':' || t.n, t.ev ->> 'event',
                    jsonb_build_object('type', t.ev ->> 'event', 'timestamp', v_at, 'data', t.ev -> 'properties'), new.at
                  from jsonb_array_elements(new.events) with ordinality as t(ev, n)
                  join {{schema}}.{{EndpointTable}} e on e.scope = new.scope and e.retired_at is null and (t.ev ->> 'event') = any (e.names)
                on conflict do nothing;
            end if;
            return null;
          end $$;
        revoke all on function {{schema}}.levee_webhook_recorded() from public;
        drop trigger if exists {{Trigger}} on {{schema}}.{{LeveeSchema.AuditTable}};
        create trigger {{Trigger}} after insert on {{schema}}.{{LeveeSchema.AuditTable}} for each row execute function {{schema}}.levee_webhook_recorded();
        """;

    /// <summary>A scope's own: its endpoints, their secrets, their deliveries, from an operation in the scope, a write's for a change.</summary>
    private static string Tenants(string schema) => $$"""
        -- The transaction's whole scope key, mode and all: a webhook is one scope's, never the platform's, no one's, or a holder's
        -- inside it.
        create or replace function {{schema}}.levee_webhook_scope(p_write boolean) returns text language plpgsql stable security definer
          set search_path = {{schema}}, pg_temp
          as $$
          begin
            if {{schema}}.levee_platform() or {{schema}}.levee_scope() = '' or {{schema}}.levee_holder() <> '' or {{schema}}.levee_holders_any() then
              raise exception 'A webhook is a scope''s' using errcode = '42501';
            end if;
            if p_write and current_setting('transaction_read_only') = 'on' then
              raise exception 'A webhook is changed in a write' using errcode = '25006';
            end if;
            return {{schema}}.levee_scope();
          end $$;
        revoke all on function {{schema}}.levee_webhook_scope(boolean) from public;
        -- p_endpoint (its origin, then its path and query sealed) subscribed to p_names in the transaction's scope, as p_id,
        -- its first secret in slot a: false where p_id is taken, anyone's.
        create or replace function {{schema}}.levee_webhook_subscribe(p_id uuid, p_endpoint text, p_secret bytea, p_names text[]) returns boolean
          language plpgsql volatile security definer set search_path = {{schema}}, pg_temp
          as $$
          declare v_scope text := {{schema}}.levee_webhook_scope(true);
          begin
            -- Held by the write since it opened: after its own EndAsync, the ending refuses it.
            {{LeveeSchema.PartitionFenced(schema, "v_scope")}}
            if p_id is null or coalesce(p_endpoint, '') = '' or p_secret is null or coalesce(cardinality(p_names), 0) = 0 then
              raise exception 'An endpoint is subscribed with its id, its address, its secret and an event' using errcode = '22023';
            end if;
            insert into {{schema}}.{{EndpointTable}} (id, scope, endpoint, secret_a, names, subscribed_by)
              values (p_id, v_scope, p_endpoint, p_secret, p_names, coalesce(current_setting('levee.subject', true), ''))
              on conflict (id) do nothing;
            return found;
          end $$;
        create or replace function {{schema}}.levee_webhook_unsubscribe(p_id uuid) returns boolean language plpgsql volatile security definer
          set search_path = {{schema}}, pg_temp
          as $$
          begin
            update {{schema}}.{{EndpointTable}} e set retired_at = now()
              where e.id = p_id and e.scope = {{schema}}.levee_webhook_scope(true) and e.retired_at is null;
            return found;
          end $$;
        -- The slot a rotation writes (the one that isn't newest), its endpoint, and its row held until the transaction ends, so
        -- two rotations take turns: null where the scope has no such endpoint subscribed.
        create or replace function {{schema}}.levee_webhook_rotating(p_id uuid) returns table (o_slot text, o_endpoint text)
          language plpgsql volatile security definer set search_path = {{schema}}, pg_temp
          as $$
          begin
            return query select case when e.newest_b then 'secret_a' else 'secret_b' end, e.endpoint from {{schema}}.{{EndpointTable}} e
              where e.id = p_id and e.scope = {{schema}}.levee_webhook_scope(true) and e.retired_at is null
              for update;
          end $$;
        -- p_secret into p_slot, now the newest: the other signs too until p_overlap has passed.
        create or replace function {{schema}}.levee_webhook_rotate(p_id uuid, p_slot text, p_secret bytea, p_overlap interval) returns boolean
          language plpgsql volatile security definer set search_path = {{schema}}, pg_temp
          as $$
          begin
            update {{schema}}.{{EndpointTable}} e
              set secret_a = case when p_slot = 'secret_a' then p_secret else e.secret_a end,
                  secret_b = case when p_slot = 'secret_b' then p_secret else e.secret_b end,
                  newest_b = p_slot = 'secret_b', older_until = now() + p_overlap
              where e.id = p_id and e.scope = {{schema}}.levee_webhook_scope(true) and e.retired_at is null
                and p_slot = case when e.newest_b then 'secret_a' else 'secret_b' end;
            return found;
          end $$;
        create or replace function {{schema}}.levee_webhook_turn_on(p_id uuid) returns boolean language plpgsql volatile security definer
          set search_path = {{schema}}, pg_temp
          as $$
          begin
            update {{schema}}.{{EndpointTable}} e set off_at = null, off_reason = null, failures = 0
              where e.id = p_id and e.scope = {{schema}}.levee_webhook_scope(true) and e.off_at is not null;
            return found;
          end $$;
        create or replace function {{schema}}.levee_webhook_list()
          returns table (id uuid, endpoint text, names text[], subscribed_at timestamptz, off_at timestamptz, off_reason text)
          language plpgsql stable security definer set search_path = {{schema}}, pg_temp
          as $$
          begin
            return query select e.id, e.endpoint, e.names, e.subscribed_at, e.off_at, e.off_reason from {{schema}}.{{EndpointTable}} e
              where e.scope = {{schema}}.levee_webhook_scope(false) and e.retired_at is null
              order by e.subscribed_at, e.id;
          end $$;
        -- What was recorded for the scope's endpoint, the latest hundred first.
        create or replace function {{schema}}.levee_webhook_deliveries(p_endpoint uuid)
          returns table (id uuid, event text, message text, recorded_at timestamptz, state text, attempts integer, next_at timestamptz,
            last_outcome text, sent_at timestamptz)
          language plpgsql stable security definer set search_path = {{schema}}, pg_temp
          as $$
          begin
            return query select d.id, d.event, d.message, d.recorded_at, d.state, d.attempts, case when d.state = 'pending' then d.next_at end,
                d.last_outcome, d.sent_at
              from {{schema}}.{{DeliveryTable}} d
              where d.endpoint = p_endpoint and d.scope = {{schema}}.levee_webhook_scope(false)
              order by d.recorded_at desc, d.message desc limit 100;
          end $$;
        -- The scope's delivery sent again, as it was recorded, its attempts renewed: at once where no attempt holds it, else once
        -- the attempt holding it has settled, been given back or lost its claim, so the attempt already on the wire is recorded.
        -- One statement: a claim taken as it runs is the one it reads. A claimed delivery is always pending, never sent or ended.
        -- The owner's alone, behind each entry point that found the delivery its caller's: p_scope is the one the update holds it to.
        create or replace function {{schema}}.levee_webhook_replay_of(p_delivery uuid, p_scope text) returns boolean language plpgsql volatile security definer
          set search_path = {{schema}}, pg_temp
          as $$
          begin
            update {{schema}}.{{DeliveryTable}} d set state = 'pending', sent_at = null, ended_at = null, replay_pending = d.claim is not null,
                budget = case when d.claim is null then 0 else d.budget end, next_at = case when d.claim is null then now() else d.next_at end
              where d.id = p_delivery and d.scope = p_scope;
            return found;
          end $$;
        revoke all on function {{schema}}.levee_webhook_replay_of(uuid, text) from public;
        create or replace function {{schema}}.levee_webhook_replay(p_delivery uuid) returns boolean language plpgsql volatile security definer
          set search_path = {{schema}}, pg_temp
          as $$
          declare v_scope text := {{schema}}.levee_webhook_scope(true);
          begin
            -- Held by the write since it opened: after its own EndAsync, the ending refuses it.
            {{LeveeSchema.PartitionFenced(schema, "v_scope")}}
            return {{schema}}.levee_webhook_replay_of(p_delivery, v_scope);
          end $$;
        revoke all on function {{schema}}.levee_webhook_subscribe(uuid, text, bytea, text[]) from public;
        revoke all on function {{schema}}.levee_webhook_unsubscribe(uuid) from public;
        revoke all on function {{schema}}.levee_webhook_rotating(uuid) from public;
        revoke all on function {{schema}}.levee_webhook_rotate(uuid, text, bytea, interval) from public;
        revoke all on function {{schema}}.levee_webhook_turn_on(uuid) from public;
        revoke all on function {{schema}}.levee_webhook_list() from public;
        revoke all on function {{schema}}.levee_webhook_deliveries(uuid) from public;
        revoke all on function {{schema}}.levee_webhook_replay(uuid) from public;
        """;

    /// <summary>
    /// Levee's job's: deliveries claimed and their attempts recorded as the platform's sender, and a claimed delivery opened by
    /// the delivery operation in its scope, as that sender, under its live claim.
    /// </summary>
    private static string Sending(string schema) => $$"""
        -- The transaction Levee's job runs as: its sender, at the platform's scope or a delivery's.
        create or replace function {{schema}}.levee_webhook_sender(p_platform boolean) returns void language plpgsql stable security definer
          set search_path = {{schema}}, pg_temp
          as $$
          begin
            if coalesce(current_setting('levee.system', true), '') <> 'on' or coalesce(current_setting('levee.subject', true), '') <> '{{WebhookSender.Subject}}'
               or {{schema}}.levee_platform() is distinct from p_platform then
              raise exception 'Webhooks are sent by Levee''s job alone' using errcode = '42501';
            end if;
          end $$;
        revoke all on function {{schema}}.levee_webhook_sender(boolean) from public;
        -- The claimed delivery, in its own scope, while its claim is live and its endpoint on: where it's sent, the secrets that
        -- sign it (the newest, and the other while its overlap lasts), and what was recorded.
        create or replace function {{schema}}.levee_webhook_open(p_delivery uuid, p_claim uuid)
          returns table (endpoint_id uuid, endpoint text, newest_slot text, newest bytea, older_slot text, older bytea, message text, body text)
          language plpgsql stable security definer set search_path = {{schema}}, pg_temp
          as $$
          declare v_scope text := {{schema}}.levee_webhook_scope(false);
          begin
            perform {{schema}}.levee_webhook_sender(false);
            return query select e.id, e.endpoint,
                case when e.newest_b then 'secret_b' else 'secret_a' end, case when e.newest_b then e.secret_b else e.secret_a end,
                case when e.newest_b then 'secret_a' else 'secret_b' end,
                case when e.older_until > now() then case when e.newest_b then e.secret_a else e.secret_b end end,
                d.message, d.body::text
              from {{schema}}.{{DeliveryTable}} d join {{schema}}.{{EndpointTable}} e on e.id = d.endpoint
              where d.id = p_delivery and d.scope = v_scope and e.scope = v_scope and d.state = 'pending' and d.claim = p_claim
                and d.claimed_until > now() and e.off_at is null;
          end $$;
        -- Up to p_limit deliveries due, each claimed for p_lease under a claim of its own (one whose lease lapsed with a replay
        -- pending starts that replay); and what's long ended swept.
        create or replace function {{schema}}.levee_webhook_due(p_limit integer, p_lease interval)
          returns table (o_id uuid, o_scope text, o_claim uuid) language plpgsql volatile security definer
          set search_path = {{schema}}, pg_temp
          as $$
          begin
            perform {{schema}}.levee_webhook_sender(true);
            delete from {{schema}}.{{DeliveryTable}} d where d.ctid = any (array(
              select o.ctid from {{schema}}.{{DeliveryTable}} o
              where o.state <> 'pending' and o.ended_at < now() - interval '{{Kept}}' limit 1000 for update skip locked));
            delete from {{schema}}.{{EndpointTable}} e where e.retired_at is not null
              and not exists (select 1 from {{schema}}.{{DeliveryTable}} d where d.endpoint = e.id);
            return query
              update {{schema}}.{{DeliveryTable}} d set claim = gen_random_uuid(), claimed_until = now() + p_lease,
                  budget = case when d.replay_pending then 0 else d.budget end, replay_pending = false
                where d.id in (
                  select o.id from {{schema}}.{{DeliveryTable}} o join {{schema}}.{{EndpointTable}} e on e.id = o.endpoint
                    where o.state = 'pending' and o.next_at <= now() and (o.claimed_until is null or o.claimed_until <= now()) and e.off_at is null
                    order by o.next_at, o.id limit p_limit for update of o skip locked)
                returning d.id, d.scope, d.claim;
          end $$;
        -- A claimed attempt's end, once, under its claim: false for a claim no longer the delivery's. A receiver's failure counts
        -- toward turning its endpoint off; the platform's (refused, unsent) doesn't. Past p_attempts since its write or its replay,
        -- the delivery has failed. A replay asked for while it was on the wire starts once it's recorded, its budget fresh.
        create or replace function {{schema}}.levee_webhook_attempted(p_delivery uuid, p_claim uuid, p_outcome text, p_ok boolean, p_receiver boolean,
          p_attempts integer, p_retry interval, p_off_after integer)
          returns boolean language plpgsql volatile security definer set search_path = {{schema}}, pg_temp
          as $$
          declare v_endpoint uuid;
          declare v_n integer;
          declare v_budget integer;
          declare v_failures integer;
          begin
            perform {{schema}}.levee_webhook_sender(true);
            update {{schema}}.{{DeliveryTable}} d set attempts = d.attempts + 1, budget = d.budget + case when p_ok then 0 else 1 end,
                last_outcome = p_outcome, claim = null, claimed_until = null
              where d.id = p_delivery and d.claim = p_claim and d.state = 'pending'
              returning d.endpoint, d.attempts, d.budget into v_endpoint, v_n, v_budget;
            if v_endpoint is null then
              return false;
            end if;
            insert into {{schema}}.{{AttemptTable}} (delivery, n, outcome, receiver) values (p_delivery, v_n, p_outcome, p_receiver and not p_ok);
            if p_ok then
              update {{schema}}.{{DeliveryTable}} set state = 'sent', sent_at = now(), ended_at = now() where id = p_delivery;
              update {{schema}}.{{EndpointTable}} set failures = 0 where id = v_endpoint;
            else
              update {{schema}}.{{DeliveryTable}} set state = case when v_budget >= p_attempts then 'failed' else 'pending' end,
                  ended_at = case when v_budget >= p_attempts then now() end,
                  next_at = now() + least(p_retry * power(2, greatest(v_budget - 1, 0)), interval '{{LongestWait}}')
                where id = p_delivery;
              if p_receiver then
                update {{schema}}.{{EndpointTable}} e set failures = e.failures + 1 where e.id = v_endpoint returning e.failures into v_failures;
                update {{schema}}.{{EndpointTable}} e set off_at = now(),
                    off_reason = 'turned off after ' || v_failures || ' failed attempts in a row, the last ' || p_outcome
                  where e.id = v_endpoint and e.off_at is null and v_failures >= p_off_after;
              end if;
            end if;
            update {{schema}}.{{DeliveryTable}} set state = 'pending', budget = 0, next_at = now(), sent_at = null, ended_at = null, replay_pending = false
              where id = p_delivery and replay_pending;
            return true;
          end $$;
        revoke all on function {{schema}}.levee_webhook_open(uuid, uuid) from public;
        revoke all on function {{schema}}.levee_webhook_due(integer, interval) from public;
        -- A claim given back unattempted (its endpoint turned off since, its claim lapsed): its budget untouched, due again; a
        -- replay asked for meanwhile starts, its budget fresh.
        create or replace function {{schema}}.levee_webhook_release(p_delivery uuid, p_claim uuid) returns boolean language plpgsql volatile security definer
          set search_path = {{schema}}, pg_temp
          as $$
          begin
            perform {{schema}}.levee_webhook_sender(true);
            update {{schema}}.{{DeliveryTable}} d set claim = null, claimed_until = null, replay_pending = false,
                budget = case when d.replay_pending then 0 else d.budget end, next_at = case when d.replay_pending then now() else d.next_at end
              where d.id = p_delivery and d.claim = p_claim;
            return found;
          end $$;
        revoke all on function {{schema}}.levee_webhook_attempted(uuid, uuid, text, boolean, boolean, integer, interval, integer) from public;
        revoke all on function {{schema}}.levee_webhook_release(uuid, uuid) from public;
        """;
}
