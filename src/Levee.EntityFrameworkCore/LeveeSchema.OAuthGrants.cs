namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>Each connection's OAuth grant for a vendor (<see cref="IOAuthGrantLedger"/>), one per scope, provider and connection row.</summary>
    internal const string OAuthGrantTable = "levee_oauth_grant";

    /// <summary>The digest of every authorization code a consent exchanged, kept so a callback delivered again exchanges nothing.</summary>
    internal const string OAuthCodeTable = "levee_oauth_code";

    /// <summary>
    /// Connections' OAuth grants (0.11.0). No role but the owner reaches either table: the runtime role reads and changes a
    /// grant only through the writers, each holding itself to its transaction's scope, refusing a platform transaction (every
    /// tenant's) and one at a parent's level. Tokens arrive sealed. A refresh is claimed, and committed, before anything is
    /// exchanged, and ended only under its claim while its lease is live: a claim whose lease ran out reads as spent, since
    /// its refresh token may have reached the vendor, and is never handed out again. A consent's turn is taken as its code is
    /// recorded, in one commit, and its end writes only while that turn is the one pending, so a newer consent or a
    /// disconnect fences it; the generation it writes, and a disconnect's, only grows.
    /// </summary>
    private static string OAuthGrants(string schema) => $$"""
            create table if not exists {{schema}}.{{OAuthGrantTable}} (
              scope text not null,
              provider text not null,
              connection text not null,
              consent bigint not null default 0,
              pending bigint,
              generation bigint not null default 0,
              issuance bigint not null default 0,
              state text not null default 'none' check (state in ('none', 'connected', 'refreshing', 'spent')),
              access_token bytea,
              access_until timestamptz,
              refresh_token bytea,
              claim uuid,
              claimed_until timestamptz,
              ended_claim uuid,
              updated_at timestamptz not null default now(),
              primary key (scope, provider, connection)
            );
            create table if not exists {{schema}}.{{OAuthCodeTable}} (
              provider text not null,
              digest bytea not null check (octet_length(digest) = 32),
              scope text not null,
              connection text not null,
              at timestamptz not null default now(),
              primary key (provider, digest)
            );
            revoke all on table {{schema}}.{{OAuthGrantTable}} from public;
            revoke all on table {{schema}}.{{OAuthCodeTable}} from public;

            -- The transaction's scope, as the caller named it: never the platform's, and never a parent's level, where no grant is kept.
            create or replace function {{schema}}.levee_oauth_grant_scope(p_scope text) returns text language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if {{schema}}.levee_platform() or {{schema}}.levee_parent_level() then
                  raise exception 'A connection''s OAuth grant is kept in one scope, not a platform''s or a parent''s' using errcode = '42501';
                end if;
                if p_scope is distinct from {{schema}}.levee_scope() then
                  raise exception 'A connection''s OAuth grant is kept in its own transaction''s scope, not %', coalesce(p_scope, 'none') using errcode = '42501';
                end if;
                return p_scope;
              end $$;
            -- A grant as a send reads it: never its refresh token, only whether one is kept. A claim whose lease ran out reads as
            -- spent, its access token with it.
            drop function if exists {{schema}}.levee_oauth_grant_read(text, text, text);
            create function {{schema}}.levee_oauth_grant_read(p_scope text, p_provider text, p_connection text)
              returns table (generation bigint, issuance bigint, state text, access_token bytea, access_for interval, refreshable boolean)
              language plpgsql stable security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_scope text := {{schema}}.levee_oauth_grant_scope(p_scope);
              begin
                return query select g.generation, g.issuance, s.state,
                    case when s.state in ('connected', 'refreshing') then g.access_token end,
                    case when s.state in ('connected', 'refreshing') and g.access_token is not null then g.access_until - clock_timestamp() end,
                    s.state in ('connected', 'refreshing') and g.refresh_token is not null
                  from {{schema}}.{{OAuthGrantTable}} g
                  cross join lateral (select case when g.state = 'refreshing' and g.claimed_until <= clock_timestamp() then 'spent' else g.state end as state) s
                  where g.scope = v_scope and g.provider = p_provider and g.connection = p_connection;
              end $$;
            -- The code recorded and a consent's turn taken, in one commit: null when the code was recorded before, in any scope.
            create or replace function {{schema}}.levee_oauth_consent_begin(p_scope text, p_provider text, p_connection text, p_digest bytea)
              returns bigint language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_scope text := {{schema}}.levee_oauth_grant_scope(p_scope);
              declare v_turn bigint;
              begin
                insert into {{schema}}.{{OAuthCodeTable}} (provider, digest, scope, connection, at)
                  values (p_provider, p_digest, v_scope, p_connection, clock_timestamp())
                  on conflict do nothing;
                if not found then
                  return null;
                end if;
                insert into {{schema}}.{{OAuthGrantTable}} (scope, provider, connection) values (v_scope, p_provider, p_connection) on conflict do nothing;
                update {{schema}}.{{OAuthGrantTable}} g set consent = g.consent + 1, pending = g.consent + 1, updated_at = clock_timestamp()
                  where g.scope = v_scope and g.provider = p_provider and g.connection = p_connection
                  returning g.pending into v_turn;
                return v_turn;
              end $$;
            -- A consent's tokens, kept as generation p_turn while that turn is the one pending; acknowledged, and not written again,
            -- once it was. Any refresh claimed under the grant before is let go: its end writes nothing. An access token's end is
            -- counted from the statement's arrival, before any wait on the row.
            create or replace function {{schema}}.levee_oauth_consent_end(p_scope text, p_provider text, p_connection text, p_turn bigint,
              p_access bytea, p_left interval, p_refresh bytea)
              returns boolean language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_scope text := {{schema}}.levee_oauth_grant_scope(p_scope);
              declare g {{schema}}.{{OAuthGrantTable}};
              begin
                select * into g from {{schema}}.{{OAuthGrantTable}} r
                  where r.scope = v_scope and r.provider = p_provider and r.connection = p_connection for update;
                if not found then
                  return false;
                end if;
                if g.pending is distinct from p_turn then
                  return g.generation = p_turn;
                end if;
                update {{schema}}.{{OAuthGrantTable}} r set generation = p_turn, pending = null, issuance = r.issuance + 1, state = 'connected',
                    access_token = p_access, access_until = case when p_access is not null and p_left is not null then statement_timestamp() + p_left end,
                    refresh_token = p_refresh, claim = null, claimed_until = null, ended_claim = null, updated_at = clock_timestamp()
                  where r.scope = v_scope and r.provider = p_provider and r.connection = p_connection;
                return true;
              end $$;
            -- A refresh of the issuance the caller read, claimed and committed before the exchange; or how it was found. A newer
            -- issuance is handed back only while its access token is usable; one that's ended is refreshed as the caller's would be.
            -- p_refused: the vendor answered 401 to the caller's issuance at the wire.
            drop function if exists {{schema}}.levee_oauth_refresh_begin(text, text, text, bigint, bigint, interval);
            create or replace function {{schema}}.levee_oauth_refresh_begin(p_scope text, p_provider text, p_connection text, p_generation bigint,
              p_issuance bigint, p_lease interval, p_refused boolean)
              returns table (found text, claim uuid, refresh_token bytea, generation bigint, issuance bigint, access_token bytea, access_for interval)
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_scope text := {{schema}}.levee_oauth_grant_scope(p_scope);
              declare g {{schema}}.{{OAuthGrantTable}};
              declare v_claim uuid := gen_random_uuid();
              begin
                select * into g from {{schema}}.{{OAuthGrantTable}} r
                  where r.scope = v_scope and r.provider = p_provider and r.connection = p_connection for update;
                if not found or g.state = 'none' then
                  return query select 'none'::text, null::uuid, null::bytea, coalesce(g.generation, 0), coalesce(g.issuance, 0), null::bytea, null::interval;
                  return;
                end if;
                if g.generation <> p_generation then
                  return query select 'changed'::text, null::uuid, null::bytea, g.generation, g.issuance, null::bytea, null::interval;
                  return;
                end if;
                if g.state = 'refreshing' and g.claimed_until <= clock_timestamp() then
                  -- Its refresh token may have reached the vendor: forgotten, never handed out again.
                  update {{schema}}.{{OAuthGrantTable}} r set state = 'spent', access_token = null, access_until = null, refresh_token = null,
                      claim = null, claimed_until = null, updated_at = clock_timestamp()
                    where r.scope = v_scope and r.provider = p_provider and r.connection = p_connection;
                  g.state := 'spent';
                end if;
                if g.state = 'spent' then
                  return query select 'spent'::text, null::uuid, null::bytea, g.generation, g.issuance, null::bytea, null::interval;
                  return;
                end if;
                if g.state = 'refreshing' then
                  return query select 'in_flight'::text, null::uuid, null::bytea, g.generation, g.issuance, null::bytea, null::interval;
                  return;
                end if;
                if g.issuance <> p_issuance and g.access_token is not null and (g.access_until is null or g.access_until > clock_timestamp()) then
                  return query select 'newer'::text, null::uuid, null::bytea, g.generation, g.issuance, g.access_token,
                    g.access_until - clock_timestamp();
                  return;
                end if;
                -- Consented with no refresh token: sent while it lives, by the store's clock; refused or ended, retired, so no node
                -- sends it again and only a new consent connects it.
                if g.refresh_token is null and not p_refused and g.access_token is not null
                    and (g.access_until is null or g.access_until > clock_timestamp()) then
                  return query select 'newer'::text, null::uuid, null::bytea, g.generation, g.issuance, g.access_token,
                    g.access_until - clock_timestamp();
                  return;
                end if;
                if g.refresh_token is null then
                  update {{schema}}.{{OAuthGrantTable}} r set state = 'spent', access_token = null, access_until = null, updated_at = clock_timestamp()
                    where r.scope = v_scope and r.provider = p_provider and r.connection = p_connection;
                  return query select 'spent'::text, null::uuid, null::bytea, g.generation, g.issuance, null::bytea, null::interval;
                  return;
                end if;
                update {{schema}}.{{OAuthGrantTable}} r set state = 'refreshing', claim = v_claim, claimed_until = clock_timestamp() + p_lease,
                    ended_claim = null, updated_at = clock_timestamp()
                  where r.scope = v_scope and r.provider = p_provider and r.connection = p_connection;
                return query select 'claimed'::text, v_claim, g.refresh_token, g.generation, g.issuance, null::bytea, null::interval;
              end $$;
            -- A refresh's end under its claim, claimed under consent p_generation, its lease judged once the row is held: kept, and
            -- not applied again, once it was ended under that claim; changed where the consent has since, so the caller sends
            -- nothing it issued under the new one; lapsed otherwise.
            drop function if exists {{schema}}.levee_oauth_refresh_end(text, text, text, uuid, text, bytea, interval, bytea);
            create or replace function {{schema}}.levee_oauth_refresh_end(p_scope text, p_provider text, p_connection text, p_claim uuid,
              p_generation bigint, p_outcome text, p_access bytea, p_left interval, p_refresh bytea)
              returns text language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_scope text := {{schema}}.levee_oauth_grant_scope(p_scope);
              declare g {{schema}}.{{OAuthGrantTable}};
              begin
                if p_outcome is null or p_outcome not in ('refreshed', 'unsent', 'spent') then
                  raise exception 'A refresh ends refreshed, unsent or spent' using errcode = '22023';
                end if;
                select * into g from {{schema}}.{{OAuthGrantTable}} r
                  where r.scope = v_scope and r.provider = p_provider and r.connection = p_connection for update;
                if not found then
                  return 'changed';
                end if;
                if g.ended_claim = p_claim then
                  return 'kept';
                end if;
                if g.generation <> p_generation then
                  return 'changed';
                end if;
                if g.claim is distinct from p_claim or g.state <> 'refreshing' or g.claimed_until <= clock_timestamp() then
                  return 'lapsed';
                end if;
                update {{schema}}.{{OAuthGrantTable}} r set
                    state = case p_outcome when 'spent' then 'spent' else 'connected' end,
                    issuance = case p_outcome when 'refreshed' then r.issuance + 1 else r.issuance end,
                    access_token = case p_outcome when 'refreshed' then p_access when 'spent' then null else r.access_token end,
                    access_until = case p_outcome
                      when 'refreshed' then case when p_access is not null and p_left is not null then statement_timestamp() + p_left end
                      when 'spent' then null else r.access_until end,
                    refresh_token = case p_outcome when 'refreshed' then coalesce(p_refresh, r.refresh_token) when 'spent' then null else r.refresh_token end,
                    claim = null, claimed_until = null, ended_claim = p_claim, updated_at = clock_timestamp()
                  where r.scope = v_scope and r.provider = p_provider and r.connection = p_connection;
                return 'kept';
              end $$;
            -- The grant forgotten at a generation of its own, in the caller's transaction: a consent under way, and any claim, fenced.
            create or replace function {{schema}}.levee_oauth_disconnect(p_scope text, p_provider text, p_connection text)
              returns void language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_scope text := {{schema}}.levee_oauth_grant_scope(p_scope);
              begin
                insert into {{schema}}.{{OAuthGrantTable}} (scope, provider, connection) values (v_scope, p_provider, p_connection) on conflict do nothing;
                update {{schema}}.{{OAuthGrantTable}} r set consent = r.consent + 1, generation = r.consent + 1, pending = null, state = 'none',
                    access_token = null, access_until = null, refresh_token = null, claim = null, claimed_until = null, ended_claim = null,
                    updated_at = clock_timestamp()
                  where r.scope = v_scope and r.provider = p_provider and r.connection = p_connection;
              end $$;
            revoke all on function {{schema}}.levee_oauth_grant_scope(text) from public;
            {{string.Join("\n", OAuthGrantFunctions(schema).Select(f => $"revoke all on function {f} from public;"))}}
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", OAuthGrantFunctions(schema))}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>What the runtime role reaches connections' OAuth grants through: nothing else of either table.</summary>
    internal static string[] OAuthGrantFunctions(string schema) =>
    [
        $"{schema}.levee_oauth_grant_read(text, text, text)",
        $"{schema}.levee_oauth_consent_begin(text, text, text, bytea)",
        $"{schema}.levee_oauth_consent_end(text, text, text, bigint, bytea, interval, bytea)",
        $"{schema}.levee_oauth_refresh_begin(text, text, text, bigint, bigint, interval, boolean)",
        $"{schema}.levee_oauth_refresh_end(text, text, text, uuid, bigint, text, bytea, interval, bytea)",
        $"{schema}.levee_oauth_disconnect(text, text, text)",
    ];
}
