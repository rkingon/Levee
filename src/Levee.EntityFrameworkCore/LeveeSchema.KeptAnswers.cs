namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    internal const string KeptTokenTable = "levee_kept_token";

    internal static string KeptTokensFunction(string schema) => $"{schema}.levee_kept_tokens(bytea, bytea)";

    internal static string KeptForgetFunction(string schema) => $"{schema}.levee_kept_forget(bytea, bytea)";

    internal static string KeptRefreshFunction(string schema) => $"{schema}.levee_kept_refresh(bytea, bytea, uuid, uuid)";

    /// <summary>
    /// What a provider action's kept answers are under besides their request (0.29.0): a token per account (a credential's
    /// row, the provider's own credential) and per request, each a fresh random one as a forget replaces it, so a forget rolled
    /// back is never made again by a later one. Keyed by HMACs of what they name, so the table holds nothing readable. The
    /// runtime role reads and forgets through the two functions alone and reaches the table not at all; no row is the token
    /// every key starts under.
    /// </summary>
    private static string KeptAnswers(string schema) => $"""
            create table if not exists {schema}.{KeptTokenTable} (
              account bytea not null check (octet_length(account) = 32),
              request bytea not null check (octet_length(request) in (0, 32)),
              token uuid not null,
              primary key (account, request)
            );
            revoke all on {schema}.{KeptTokenTable} from public;
            create or replace function {schema}.levee_kept_tokens(p_account bytea, p_request bytea) returns uuid[]
              language sql stable security definer set search_path = {schema}, pg_temp
              as $$ select array[
                coalesce((select token from {schema}.{KeptTokenTable} where account = p_account and request = ''::bytea), '00000000-0000-0000-0000-000000000000'::uuid),
                coalesce((select token from {schema}.{KeptTokenTable} where account = p_account and request = p_request), '00000000-0000-0000-0000-000000000000'::uuid)] $$;
            create or replace function {schema}.levee_kept_forget(p_account bytea, p_request bytea) returns void
              language sql volatile security definer set search_path = {schema}, pg_temp
              as $$ insert into {schema}.{KeptTokenTable} (account, request, token) values (p_account, coalesce(p_request, ''::bytea), gen_random_uuid())
                on conflict (account, request) do update set token = excluded.token $$;
            create or replace function {schema}.levee_kept_refresh(p_account bytea, p_request bytea, p_seen_account uuid, p_seen_request uuid) returns uuid
              language plpgsql volatile security definer set search_path = {schema}, pg_temp
              as $$
              declare
                fresh uuid := gen_random_uuid();
                zero constant uuid := '00000000-0000-0000-0000-000000000000';
              begin
                -- Never waits on a token another transaction holds (the operation's own forget, uncommitted): it's moving, so
                -- nothing is refreshed. The rows locked as they're read, so a forget committing meanwhile is seen or waits.
                perform set_config('lock_timeout', '1', true);
                perform 1 from {schema}.{KeptTokenTable} where account = p_account and request in (''::bytea, p_request) for update nowait;
                if coalesce((select token from {schema}.{KeptTokenTable} where account = p_account and request = ''::bytea), zero) <> p_seen_account
                   or coalesce((select token from {schema}.{KeptTokenTable} where account = p_account and request = p_request), zero) <> p_seen_request then
                  return null;
                end if;
                insert into {schema}.{KeptTokenTable} (account, request, token) values (p_account, p_request, fresh)
                  on conflict (account, request) do update set token = excluded.token
                  where {KeptTokenTable}.token = p_seen_request;
                if not found then
                  return null;
                end if;
                return fresh;
              exception when lock_not_available then
                return null;
              end $$;
            revoke all on function {KeptTokensFunction(schema)}, {KeptForgetFunction(schema)}, {KeptRefreshFunction(schema)} from public;
            do $levee$
            begin
              if to_regprocedure('{schema}.levee_runtime()') is not null then
                execute format('grant execute on function {KeptTokensFunction(schema)}, {KeptForgetFunction(schema)}, {KeptRefreshFunction(schema)} to %I', {schema}.levee_runtime());
              end if;
            end $levee$;
            """;
}
