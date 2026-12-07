namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>The OAuth clients registered in a scope (<see cref="IRegisteredClients"/>).</summary>
    internal const string RegisteredClientTable = "levee_registered_client";

    /// <summary>
    /// Registered clients (0.10.0): a row per client, bound to the full scope key it was issued in (mode and all), its secret
    /// kept as a SHA-256 hash, reached by the runtime role through Levee's functions alone. A scope's write issues and revokes its
    /// own clients, a scope's read lists them, never their hash; reading one by its client id, and recording it active as a
    /// token is issued, are Levee's own clients unit's. The row is the client: the identity provider's application is a copy.
    /// </summary>
    private static string RegisteredClients(string schema) => $$"""
            create table if not exists {{schema}}.{{RegisteredClientTable}} (
              id uuid primary key,
              client_id text not null unique check (client_id <> ''),
              hash bytea not null check (octet_length(hash) = 32),
              scope_key text not null check (scope_key <> ''),
              access text[] not null check (cardinality(access) > 0),
              issued_by text not null check (issued_by <> ''),
              issued_at timestamptz not null default now(),
              activated_at timestamptz,
              revoked_at timestamptz
            );
            create index if not exists {{RegisteredClientTable}}_scope on {{schema}}.{{RegisteredClientTable}} (scope_key);
            revoke all on table {{schema}}.{{RegisteredClientTable}} from public;
            -- The scope a client is issued or revoked in: a write in one scope key, never the platform's across every scope.
            create or replace function {{schema}}.levee_registered_client_scope() returns text language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if {{schema}}.levee_platform() or {{schema}}.levee_scope() = '' then
                  raise exception 'A client is registered and revoked in a scope''s write' using errcode = '42501';
                end if;
                if current_setting('transaction_read_only') = 'on' then
                  raise exception 'A client is registered and revoked in a write' using errcode = '25006';
                end if;
                return {{schema}}.levee_scope();
              end $$;
            create or replace function {{schema}}.levee_registered_client_issue(p_id uuid, p_client_id text, p_hash bytea, p_access text[])
              returns void language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_scope text := {{schema}}.levee_registered_client_scope();
              declare v_subject text := coalesce(current_setting('levee.subject', true), '');
              begin
                if v_subject = '' then
                  raise exception 'A client is registered by a caller' using errcode = '42501';
                end if;
                insert into {{schema}}.{{RegisteredClientTable}} (id, client_id, hash, scope_key, access, issued_by)
                  values (p_id, p_client_id, p_hash, v_scope, p_access, v_subject);
              end $$;
            -- A client of the transaction's scope revoked: false when it isn't one, or was revoked already.
            create or replace function {{schema}}.levee_registered_client_revoke(p_id uuid) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_scope text := {{schema}}.levee_registered_client_scope();
              begin
                update {{schema}}.{{RegisteredClientTable}} c set revoked_at = now() where c.id = p_id and c.scope_key = v_scope and c.revoked_at is null;
                return found;
              end $$;
            -- The transaction's scope's clients, never their hash.
            create or replace function {{schema}}.levee_registered_client_list()
              returns table (id uuid, client_id text, access text[], issued_by text, issued_at timestamptz, activated_at timestamptz, revoked_at timestamptz)
              language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select c.id, c.client_id, c.access, c.issued_by, c.issued_at, c.activated_at, c.revoked_at
                    from {{schema}}.{{RegisteredClientTable}} c
                    where not {{schema}}.levee_platform() and {{schema}}.levee_scope() <> '' and c.scope_key = {{schema}}.levee_scope()
                    order by c.issued_at, c.id $$;
            -- Whether the transaction is Levee's own clients unit: the platform's, as the system subject that reads clients.
            create or replace function {{schema}}.levee_registered_client_reader() returns boolean language sql stable
              set search_path = {{schema}}, pg_temp
              as $$ select {{schema}}.levee_platform() and coalesce(current_setting('levee.system', true), '') = 'on'
                      and coalesce(current_setting('levee.subject', true), '') = '{{ClientText.Resolver}}' $$;
            -- A live client by its client id: nothing for one revoked or unknown, alike.
            create or replace function {{schema}}.levee_registered_client_resolve(p_client_id text)
              returns table (id uuid, hash bytea, scope_key text, access text[])
              language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select c.id, c.hash, c.scope_key, c.access from {{schema}}.{{RegisteredClientTable}} c
                    where {{schema}}.levee_registered_client_reader() and c.client_id = p_client_id and c.revoked_at is null $$;
            -- Whether a token's client is still live, by the id its token carries.
            create or replace function {{schema}}.levee_registered_client_live(p_id uuid) returns boolean language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select {{schema}}.levee_registered_client_reader()
                      and exists (select from {{schema}}.{{RegisteredClientTable}} c where c.id = p_id and c.revoked_at is null) $$;
            -- A live client recorded active as its token is issued, its row locked until the unit commits: what the token binds.
            create or replace function {{schema}}.levee_registered_client_activate(p_client_id text)
              returns table (id uuid, hash bytea, scope_key text, access text[])
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if not {{schema}}.levee_registered_client_reader() then
                  raise exception 'A client is activated by Levee''s clients unit' using errcode = '42501';
                end if;
                return query update {{schema}}.{{RegisteredClientTable}} c set activated_at = coalesce(c.activated_at, now())
                  where c.client_id = p_client_id and c.revoked_at is null
                  returning c.id, c.hash, c.scope_key, c.access;
              end $$;
            revoke all on function {{schema}}.levee_registered_client_scope() from public;
            revoke all on function {{schema}}.levee_registered_client_reader() from public;
            revoke all on function {{schema}}.levee_registered_client_issue(uuid, text, bytea, text[]) from public;
            revoke all on function {{schema}}.levee_registered_client_revoke(uuid) from public;
            revoke all on function {{schema}}.levee_registered_client_list() from public;
            revoke all on function {{schema}}.levee_registered_client_resolve(text) from public;
            revoke all on function {{schema}}.levee_registered_client_live(uuid) from public;
            revoke all on function {{schema}}.levee_registered_client_activate(text) from public;
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", RegisteredClientFunctions(schema))}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>The functions the runtime role reaches registered clients through.</summary>
    internal static string[] RegisteredClientFunctions(string schema) =>
    [
        $"{schema}.levee_registered_client_issue(uuid, text, bytea, text[])", $"{schema}.levee_registered_client_revoke(uuid)",
        $"{schema}.levee_registered_client_list()", $"{schema}.levee_registered_client_resolve(text)",
        $"{schema}.levee_registered_client_live(uuid)", $"{schema}.levee_registered_client_activate(text)",
    ];
}
