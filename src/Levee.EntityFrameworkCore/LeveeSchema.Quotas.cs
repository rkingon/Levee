namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    internal const string QuotaTable = "levee_quota";

    internal const string QuotaSecretTable = "levee_quota_secret";

    /// <summary>A quota counted by its parent, taken in a transaction under none.</summary>
    internal const string QuotaNoParentState = "LV009";

    /// <summary>
    /// Each quota's count in each window (0.9.0): a row per name, what it counts by and window, until the window ends. No role
    /// but the owner reaches the table; the runtime role takes a call through <c>levee_quota_take</c> alone, which counts by
    /// the subject it's handed or by its own transaction's scope, and <c>levee_quota_take_value</c> by a member's value under a
    /// keyed digest (0.10.0), and <c>levee_quota_take_across</c> by the transaction's parent or across the platform (0.12.0), in one
    /// statement two calls can't both pass at the last slot.
    /// </summary>
    private static string Quotas(string schema) => $"""
            create table if not exists {schema}.{QuotaTable} (
              name text not null,
              key text not null,
              window_start timestamptz not null,
              expires_at timestamptz not null,
              count integer not null,
              primary key (name, key, window_start)
            );
            create index if not exists {QuotaTable}_expires_at on {schema}.{QuotaTable} (expires_at);
            revoke all on {schema}.{QuotaTable} from public;
            -- The secret a member's value is keyed by (0.10.0): made once with the schema and kept, so every Host, of any
            -- release, counts one value under one key through every window. Only the owner reads it, and only the count's
            -- functions, which run as the owner, use it.
            create table if not exists {schema}.{QuotaSecretTable} (
              one boolean primary key default true check (one),
              secret bytea not null check (octet_length(secret) = 64)
            );
            revoke all on {schema}.{QuotaSecretTable} from public;
            insert into {schema}.{QuotaSecretTable} (secret)
              select decode(replace(gen_random_uuid()::text || gen_random_uuid()::text || gen_random_uuid()::text || gen_random_uuid()::text, '-', ''), 'hex')
              on conflict (one) do nothing;
            -- Counts one call under its key: null when it's within the limit, otherwise the seconds until the window ends. The
            -- window is the database's clock's, on the epoch's multiples of its length. A call waiting on another's count past
            -- the lock's timeout (a nested call of the same quota, whose caller holds the row to its commit) is refused, never
            -- waited on.
            create or replace function {schema}.levee_quota_count(p_name text, p_key text, p_limit integer, p_window integer)
              returns double precision language plpgsql set search_path = {schema}, pg_temp set lock_timeout = '5s'
              as $$
              declare v_start timestamptz := to_timestamp(floor(extract(epoch from clock_timestamp()) / p_window) * p_window);
              declare v_count integer;
              begin
                if p_limit < 1 or p_window < 1 then
                  raise exception 'A quota allows at least one call in a window of at least a second';
                end if;
                insert into {schema}.{QuotaTable} as q (name, key, window_start, expires_at, count)
                  values (p_name, p_key, v_start, v_start + make_interval(secs => p_window), 1)
                  on conflict (name, key, window_start) do update set count = q.count + 1 where q.count < p_limit
                  returning q.count into v_count;
                if v_count is not null then
                  return null;
                end if;
                return greatest(extract(epoch from v_start + make_interval(secs => p_window) - clock_timestamp()), 0);
              end $$;
            revoke all on function {schema}.levee_quota_count(text, text, integer, integer) from public;
            create or replace function {schema}.levee_quota_take(p_name text, p_by text, p_subject text, p_limit integer, p_window integer)
              returns double precision language plpgsql security definer set search_path = {schema}, pg_temp set lock_timeout = '5s'
              as $$
              declare v_key text;
              begin
                v_key := case p_by
                  when 'subject' then 's:' || p_subject
                  when 'scope' then 'c:' || nullif({schema}.levee_scope(), '')
                end;
                if v_key is null then
                  raise exception 'A quota counted by % has nothing to count by in this transaction', p_by;
                end if;
                return {schema}.levee_quota_count(p_name, v_key, p_limit, p_window);
              end $$;
            -- A member's value, as the SHA-256 the Host sends of it, keyed with the quota's name, where it's counted (a scope,
            -- none, the platform's) and the transaction's scope: HMAC-SHA256 by the schema's secret, so the row names no value,
            -- one quota's, place's or tenant's row matches no other's, and a copy of the table without the secret reverses none.
            create or replace function {schema}.levee_quota_take_value(p_name text, p_where text, p_value bytea, p_limit integer, p_window integer)
              returns double precision language plpgsql security definer set search_path = {schema}, pg_temp set lock_timeout = '5s'
              as $$
              declare v_scope text := coalesce({schema}.levee_scope(), '');
              declare v_secret bytea;
              declare v_inner bytea;
              declare v_outer bytea;
              begin
                if octet_length(p_value) is distinct from 32 then
                  raise exception 'A quota counts a member by the SHA-256 of its value';
                end if;
                if p_where is distinct from (case when {schema}.levee_platform() then 'platform' when v_scope <> '' then 'scope' else 'unscoped' end) then
                  raise exception 'A quota counted % is counted elsewhere in this transaction', p_where;
                end if;
                select s.secret into strict v_secret from {schema}.{QuotaSecretTable} s;
                v_inner := v_secret;
                v_outer := v_secret;
                for i in 0..63 loop
                  v_inner := set_byte(v_inner, i, get_byte(v_secret, i) # 54);
                  v_outer := set_byte(v_outer, i, get_byte(v_secret, i) # 92);
                end loop;
                -- Text never holds a zero byte, so each part ends where its zero does.
                return {schema}.levee_quota_count(p_name, 'v:' || encode(sha256(v_outer || sha256(v_inner
                  || convert_to(p_name, 'UTF8') || decode('00', 'hex') || convert_to(p_where, 'UTF8') || decode('00', 'hex')
                  || convert_to(v_scope, 'UTF8') || decode('00', 'hex') || p_value)), 'hex'), p_limit, p_window);
              end $$;
            revoke all on function {schema}.levee_quota_take_value(text, text, bytea, integer, integer) from public;
            revoke all on function {schema}.levee_quota_take(text, text, text, integer, integer) from public;
            -- Counted across the transaction's parent, as the database pins it (0.12.0), or across the platform: never a
            -- parent the Host or the caller names. A transaction under no parent has nothing to count by.
            create or replace function {schema}.levee_quota_take_across(p_name text, p_across text, p_limit integer, p_window integer)
              returns double precision language plpgsql security definer set search_path = {schema}, pg_temp set lock_timeout = '5s'
              as $$
              declare v_key text;
              begin
                if p_across = 'parent' then
                  v_key := 'p:' || nullif({schema}.levee_parent(), '');
                  if v_key is null then
                    raise exception 'A quota counted by its parent has none in this transaction' using errcode = '{QuotaNoParentState}';
                  end if;
                elsif p_across = 'platform' then
                  v_key := 'g:';
                else
                  raise exception 'A quota is counted across a parent or the platform, not %', coalesce(p_across, 'nothing') using errcode = '22023';
                end if;
                return {schema}.levee_quota_count(p_name, v_key, p_limit, p_window);
              end $$;
            revoke all on function {schema}.levee_quota_take_across(text, text, integer, integer) from public;
            do $levee$
            begin
              if to_regprocedure('{schema}.levee_runtime()') is not null then
                execute format('grant execute on function {schema}.levee_quota_take(text, text, text, integer, integer), '
                  || '{schema}.levee_quota_take_value(text, text, bytea, integer, integer), '
                  || '{schema}.levee_quota_take_across(text, text, integer, integer) to %I', {schema}.levee_runtime());
              end if;
            end $levee$;
            """;
}
