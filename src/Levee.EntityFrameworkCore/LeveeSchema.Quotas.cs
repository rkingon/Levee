namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    internal const string QuotaTable = "levee_quota";

    /// <summary>
    /// Each quota's count in each window (0.9.0): a row per name, what it counts by and window, until the window ends. No role
    /// but the owner reaches the table; the runtime role takes a call through <c>levee_quota_take</c> alone, which counts by
    /// the subject it's handed or by its own transaction's scope, in one statement two calls can't both pass at the last slot.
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
            -- Counts one call: null when it's within the limit, otherwise the seconds until the window ends. The window is the
            -- database's clock's, on the epoch's multiples of its length. A call waiting on another's count past the lock's
            -- timeout (a nested call of the same quota, whose caller holds the row to its commit) is refused, never waited on.
            create or replace function {schema}.levee_quota_take(p_name text, p_by text, p_subject text, p_limit integer, p_window integer)
              returns double precision language plpgsql security definer set search_path = {schema}, pg_temp set lock_timeout = '5s'
              as $$
              declare v_key text;
              declare v_start timestamptz := to_timestamp(floor(extract(epoch from clock_timestamp()) / p_window) * p_window);
              declare v_count integer;
              begin
                if p_limit < 1 or p_window < 1 then
                  raise exception 'A quota allows at least one call in a window of at least a second';
                end if;
                v_key := case p_by
                  when 'subject' then 's:' || p_subject
                  when 'scope' then 'c:' || nullif({schema}.levee_scope(), '')
                end;
                if v_key is null then
                  raise exception 'A quota counted by % has nothing to count by in this transaction', p_by;
                end if;
                insert into {schema}.{QuotaTable} as q (name, key, window_start, expires_at, count)
                  values (p_name, v_key, v_start, v_start + make_interval(secs => p_window), 1)
                  on conflict (name, key, window_start) do update set count = q.count + 1 where q.count < p_limit
                  returning q.count into v_count;
                if v_count is not null then
                  return null;
                end if;
                return greatest(extract(epoch from v_start + make_interval(secs => p_window) - clock_timestamp()), 0);
              end $$;
            revoke all on function {schema}.levee_quota_take(text, text, text, integer, integer) from public;
            do $levee$
            begin
              if to_regprocedure('{schema}.levee_runtime()') is not null then
                execute format('grant execute on function {schema}.levee_quota_take(text, text, text, integer, integer) to %I', {schema}.levee_runtime());
              end if;
            end $levee$;
            """;
}
