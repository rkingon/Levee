using Levee.EntityFrameworkCore;

namespace Levee.Sandbox;

/// <summary>
/// The sandbox's stand-in state and captured deliveries: no role is granted a table, so the runtime role reaches each through
/// the functions below alone, and a reset and a stand-in's keep of the same provider take its generation's row in turn, so no
/// keep read before a reset lands after it. Captured deliveries are kept a week, swept by the jobs' sweep.
/// </summary>
internal sealed class SandboxSchema : ModuleSchema
{
    public const string Generation = "levee_standin_generation";

    public const string Scenario = "levee_standin_scenario";

    public const string State = "levee_standin_state";

    public const string Delivery = "levee_standin_delivery";

    public const string Kept = "7 days";

    /// <summary>What a listing returns at most, whatever it's asked for.</summary>
    public const int Listed = StandIns.Listed;

    public override string Install(string schema) => $$"""
        create table if not exists {{schema}}.{{Generation}} (
          provider text primary key,
          generation bigint not null default 0
        );
        create table if not exists {{schema}}.{{Scenario}} (
          provider text primary key,
          scenario text not null
        );
        create table if not exists {{schema}}.{{State}} (
          provider text not null,
          person text not null,
          state text not null,
          kept_at timestamptz not null default now(),
          primary key (provider, person)
        );
        create table if not exists {{schema}}.{{Delivery}} (
          id text primary key,
          call_id text not null,
          channel text not null,
          provider text not null,
          action text not null,
          recipients text[] not null,
          subject text,
          body_text text,
          body_html text,
          sent_at timestamptz not null,
          code_bearing boolean not null,
          refused boolean not null,
          answer bytea,
          expires_at timestamptz not null
        );
        create index if not exists {{Delivery}}_sent on {{schema}}.{{Delivery}} (sent_at desc);
        create index if not exists {{Delivery}}_expires on {{schema}}.{{Delivery}} (expires_at);
        revoke all on table {{schema}}.{{Generation}}, {{schema}}.{{Scenario}}, {{schema}}.{{State}}, {{schema}}.{{Delivery}} from public;

        create or replace function {{schema}}.levee_standin_scenario(p_provider text) returns text
          language sql stable security definer set search_path = {{schema}}, pg_temp
          as $$ select s.scenario from {{schema}}.{{Scenario}} s where s.provider = p_provider $$;
        create or replace function {{schema}}.levee_standin_choose(p_provider text, p_scenario text) returns void
          language plpgsql volatile security definer set search_path = {{schema}}, pg_temp
          as $$
          begin
            if p_scenario is null then
              delete from {{schema}}.{{Scenario}} s where s.provider = p_provider;
            else
              insert into {{schema}}.{{Scenario}} (provider, scenario) values (p_provider, p_scenario)
                on conflict (provider) do update set scenario = excluded.scenario;
            end if;
          end $$;
        create or replace function {{schema}}.levee_standin_generation(p_provider text) returns bigint
          language sql stable security definer set search_path = {{schema}}, pg_temp
          as $$ select coalesce((select g.generation from {{schema}}.{{Generation}} g where g.provider = p_provider), 0) $$;
        create or replace function {{schema}}.levee_standin_state(p_provider text, p_person text) returns table (o_state text, o_generation bigint)
          language sql stable security definer set search_path = {{schema}}, pg_temp
          as $$
            select (select s.state from {{schema}}.{{State}} s where s.provider = p_provider and s.person = p_person),
              {{schema}}.levee_standin_generation(p_provider)
          $$;
        -- The provider's generation row taken first, made where it isn't: a reset holding it is waited for, then seen.
        create or replace function {{schema}}.levee_standin_keep(p_provider text, p_person text, p_state text, p_generation bigint) returns boolean
          language plpgsql volatile security definer set search_path = {{schema}}, pg_temp
          as $$
          declare v_generation bigint;
          begin
            insert into {{schema}}.{{Generation}} (provider) values (p_provider) on conflict (provider) do nothing;
            select g.generation into v_generation from {{schema}}.{{Generation}} g where g.provider = p_provider for update;
            if v_generation <> p_generation then
              return false;
            end if;
            insert into {{schema}}.{{State}} (provider, person, state) values (p_provider, p_person, p_state)
              on conflict (provider, person) do update set state = excluded.state, kept_at = now();
            return true;
          end $$;
        create or replace function {{schema}}.levee_standin_reset(p_provider text, p_person text) returns bigint
          language plpgsql volatile security definer set search_path = {{schema}}, pg_temp
          as $$
          declare v_generation bigint;
          begin
            insert into {{schema}}.{{Generation}} (provider) values (p_provider) on conflict (provider) do nothing;
            perform 1 from {{schema}}.{{Generation}} g where g.provider = p_provider for update;
            delete from {{schema}}.{{State}} s where s.provider = p_provider and (p_person is null or s.person = p_person);
            update {{schema}}.{{Generation}} g set generation = g.generation + 1 where g.provider = p_provider returning g.generation into v_generation;
            return v_generation;
          end $$;
        -- Once by its id: a refusal (its provider off) gives way to the first capture that isn't one, which then stands.
        create or replace function {{schema}}.levee_standin_capture(p_id text, p_call_id text, p_channel text, p_provider text, p_action text,
            p_recipients text[], p_subject text, p_text text, p_html text, p_sent_at timestamptz, p_code_bearing boolean, p_refused boolean, p_answer bytea)
          returns bytea
          language plpgsql volatile security definer set search_path = {{schema}}, pg_temp
          as $$
          begin
            insert into {{schema}}.{{Delivery}} as d (id, call_id, channel, provider, action, recipients, subject, body_text, body_html, sent_at,
                code_bearing, refused, answer, expires_at)
              values (p_id, p_call_id, p_channel, p_provider, p_action, p_recipients, p_subject, p_text, p_html, p_sent_at,
                p_code_bearing, p_refused, p_answer, p_sent_at + interval '{{Kept}}')
              on conflict (id) do update set call_id = excluded.call_id, channel = excluded.channel, recipients = excluded.recipients,
                subject = excluded.subject, body_text = excluded.body_text, body_html = excluded.body_html, sent_at = excluded.sent_at,
                code_bearing = excluded.code_bearing, refused = false, answer = excluded.answer, expires_at = excluded.expires_at
              where d.refused and not excluded.refused;
            return (select d.answer from {{schema}}.{{Delivery}} d where d.id = p_id);
          end $$;
        -- A code-bearing delivery's content is withheld here: only its recipient's reveal shows it.
        create or replace function {{schema}}.levee_standin_captured(p_last integer)
          returns table (o_id text, o_call_id text, o_channel text, o_provider text, o_action text, o_recipients text[], o_subject text,
            o_text text, o_html text, o_sent_at timestamptz, o_code_bearing boolean, o_refused boolean)
          language sql stable security definer set search_path = {{schema}}, pg_temp
          as $$
            select d.id, d.call_id, d.channel, d.provider, d.action, d.recipients,
              case when d.code_bearing then null else d.subject end, case when d.code_bearing then null else d.body_text end,
              case when d.code_bearing then null else d.body_html end, d.sent_at, d.code_bearing, d.refused
            from {{schema}}.{{Delivery}} d where d.expires_at > now()
            order by d.sent_at desc, d.id limit least(greatest(p_last, 0), {{Listed}})
          $$;
        create or replace function {{schema}}.levee_standin_codes(p_to text, p_last integer)
          returns table (o_id text, o_call_id text, o_channel text, o_provider text, o_action text, o_recipients text[], o_subject text,
            o_text text, o_html text, o_sent_at timestamptz, o_code_bearing boolean, o_refused boolean)
          language sql stable security definer set search_path = {{schema}}, pg_temp
          as $$
            select d.id, d.call_id, d.channel, d.provider, d.action, d.recipients, d.subject, d.body_text, d.body_html, d.sent_at, d.code_bearing, d.refused
            from {{schema}}.{{Delivery}} d
            where nullif(btrim(p_to), '') is not null and d.code_bearing and not d.refused and d.expires_at > now()
              and exists (select 1 from unnest(d.recipients) r where lower(r) = lower(btrim(p_to)))
            order by d.sent_at desc, d.id limit least(greatest(p_last, 0), {{Listed}})
          $$;
        -- Deliveries past their keeping, a batch at a time: the jobs' sweep's (levee_idempotency_sweep_processes), and the owner's.
        create or replace function {{schema}}.levee_standin_sweep() returns integer
          language plpgsql volatile security definer set search_path = {{schema}}, pg_temp
          as $$
          declare v_removed integer;
          begin
            delete from {{schema}}.{{Delivery}} d where d.ctid = any (array(
              select o.ctid from {{schema}}.{{Delivery}} o where o.expires_at <= now() limit 1000 for update skip locked));
            get diagnostics v_removed = row_count;
            return v_removed;
          end $$;
        revoke all on function {{schema}}.levee_standin_scenario(text) from public;
        revoke all on function {{schema}}.levee_standin_choose(text, text) from public;
        revoke all on function {{schema}}.levee_standin_generation(text) from public;
        revoke all on function {{schema}}.levee_standin_state(text, text) from public;
        revoke all on function {{schema}}.levee_standin_keep(text, text, text, bigint) from public;
        revoke all on function {{schema}}.levee_standin_reset(text, text) from public;
        revoke all on function {{schema}}.levee_standin_capture(text, text, text, text, text, text[], text, text, text, timestamptz, boolean, boolean, bytea) from public;
        revoke all on function {{schema}}.levee_standin_captured(integer) from public;
        revoke all on function {{schema}}.levee_standin_codes(text, integer) from public;
        revoke all on function {{schema}}.levee_standin_sweep() from public;
        """;

    public override IReadOnlyList<ModuleFunction> Functions(string schema) =>
    [
        new(ModuleRole.Runtime, $"{schema}.levee_standin_scenario(text)"),
        new(ModuleRole.Runtime, $"{schema}.levee_standin_choose(text, text)"),
        new(ModuleRole.Runtime, $"{schema}.levee_standin_generation(text)"),
        new(ModuleRole.Runtime, $"{schema}.levee_standin_state(text, text)"),
        new(ModuleRole.Runtime, $"{schema}.levee_standin_keep(text, text, text, bigint)"),
        new(ModuleRole.Runtime, $"{schema}.levee_standin_reset(text, text)"),
        new(ModuleRole.Runtime, $"{schema}.levee_standin_capture(text, text, text, text, text, text[], text, text, text, timestamptz, boolean, boolean, bytea)"),
        new(ModuleRole.Runtime, $"{schema}.levee_standin_captured(integer)"),
        new(ModuleRole.Runtime, $"{schema}.levee_standin_codes(text, integer)"),
    ];
}
