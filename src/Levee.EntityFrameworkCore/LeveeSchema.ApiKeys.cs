namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>The keys issued to a scope's integrations (<see cref="IApiKeys"/>).</summary>
    internal const string ApiKeyTable = "levee_api_key";

    /// <summary>
    /// API keys (0.8.0): a row per key, bound to the full scope key it was issued in (mode and all), its secret kept as a
    /// SHA-256 hash, reached by the runtime role through Levee's functions alone. A scope's write issues and revokes its own
    /// keys, a scope's read lists them, never their hash; resolving one by its public id is Levee's own key unit's.
    /// </summary>
    private static string ApiKeys(string schema) => $$"""
            create table if not exists {{schema}}.{{ApiKeyTable}} (
              id uuid primary key,
              prefix text not null unique check (prefix <> ''),
              hash bytea not null check (octet_length(hash) = 32),
              scope_key text not null check (scope_key <> ''),
              access text[] not null check (cardinality(access) > 0),
              issued_by text not null check (issued_by <> ''),
              issued_at timestamptz not null default now(),
              expires_at timestamptz,
              revoked_at timestamptz,
              last_used_at timestamptz
            );
            create index if not exists {{ApiKeyTable}}_scope on {{schema}}.{{ApiKeyTable}} (scope_key);
            -- 0.15.0: the lead a key was issued under, which it's read under alone. Made with the column: a row from before was issued
            -- under 0.14.0's, lvk_.
            do $levee$
            begin
              if not exists (select from pg_catalog.pg_attribute a where a.attrelid = '{{schema}}.{{ApiKeyTable}}'::regclass
                  and a.attname = 'lead' and not a.attisdropped) then
                alter table {{schema}}.{{ApiKeyTable}} add column lead text;
                update {{schema}}.{{ApiKeyTable}} set lead = 'lvk_';
                alter table {{schema}}.{{ApiKeyTable}} alter column lead set not null;
                alter table {{schema}}.{{ApiKeyTable}} add constraint {{ApiKeyTable}}_lead check (lead ~ '{{Levee.CredentialLeads.SqlPattern}}');
              end if;
            end $levee$;
            -- 0.14.0's, which read a key by its public id whatever lead it was presented under.
            drop function if exists {{schema}}.levee_api_key_issue(uuid, text, bytea, text[], timestamptz);
            drop function if exists {{schema}}.levee_api_key_resolve(text);
            revoke all on table {{schema}}.{{ApiKeyTable}} from public;
            -- The scope a key is issued or revoked in: a write in one scope key, never the platform's across every scope.
            create or replace function {{schema}}.levee_api_key_scope() returns text language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if {{schema}}.levee_platform() or {{schema}}.levee_scope() = '' then
                  raise exception 'An API key is issued and revoked in a scope''s write' using errcode = '42501';
                end if;
                if current_setting('transaction_read_only') = 'on' then
                  raise exception 'An API key is issued and revoked in a write' using errcode = '25006';
                end if;
                return {{schema}}.levee_scope();
              end $$;
            create or replace function {{schema}}.levee_api_key_issue(p_id uuid, p_lead text, p_prefix text, p_hash bytea, p_access text[], p_expires timestamptz)
              returns void language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_scope text := {{schema}}.levee_api_key_scope();
              declare v_subject text := coalesce(current_setting('levee.subject', true), '');
              begin
                if v_subject = '' then
                  raise exception 'An API key is issued by a caller' using errcode = '42501';
                end if;
                -- Under the app's issued lead alone, held until this commits so the owner's change of the leads waits for it.
                perform from {{schema}}.{{CredentialLeadTable}} l where l.kind = '{{Levee.CredentialLeads.ApiKey}}' and l.issued and l.lead = p_lead for share;
                if not found then
                  raise exception 'An API key is issued under the lead the app issues keys under' using errcode = '22023',
                    hint = 'Fix: the owner writes the app''s leads, LeveeSchema.CredentialLeads, as the Host declares them.';
                end if;
                insert into {{schema}}.{{ApiKeyTable}} (id, lead, prefix, hash, scope_key, access, issued_by, expires_at)
                  values (p_id, p_lead, p_prefix, p_hash, v_scope, p_access, v_subject, p_expires);
              end $$;
            -- A key of the transaction's scope revoked: false when it isn't one, or was revoked already.
            create or replace function {{schema}}.levee_api_key_revoke(p_id uuid) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_scope text := {{schema}}.levee_api_key_scope();
              begin
                update {{schema}}.{{ApiKeyTable}} k set revoked_at = now() where k.id = p_id and k.scope_key = v_scope and k.revoked_at is null;
                return found;
              end $$;
            -- The transaction's scope's keys, never their hash.
            create or replace function {{schema}}.levee_api_key_list()
              returns table (id uuid, prefix text, access text[], issued_by text, issued_at timestamptz, expires_at timestamptz,
                revoked_at timestamptz, last_used_at timestamptz)
              language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select k.id, k.prefix, k.access, k.issued_by, k.issued_at, k.expires_at, k.revoked_at, k.last_used_at
                    from {{schema}}.{{ApiKeyTable}} k
                    where not {{schema}}.levee_platform() and {{schema}}.levee_scope() <> '' and k.scope_key = {{schema}}.levee_scope()
                    order by k.issued_at, k.id $$;
            -- Whether the transaction is Levee's own key unit: the platform's, as the system subject that resolves keys.
            create or replace function {{schema}}.levee_api_key_resolver() returns boolean language sql stable
              set search_path = {{schema}}, pg_temp
              as $$ select {{schema}}.levee_platform() and coalesce(current_setting('levee.system', true), '') = 'on'
                      and coalesce(current_setting('levee.subject', true), '') = '{{ApiKeyText.Resolver}}' $$;
            -- A live key by its public id, presented under the lead it was issued under: nothing for one revoked, expired, unknown or
            -- under another lead, alike.
            create or replace function {{schema}}.levee_api_key_resolve(p_lead text, p_prefix text)
              returns table (id uuid, hash bytea, scope_key text, access text[], last_used_at timestamptz)
              language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select k.id, k.hash, k.scope_key, k.access, k.last_used_at from {{schema}}.{{ApiKeyTable}} k
                    where {{schema}}.levee_api_key_resolver() and k.prefix = p_prefix and k.lead = p_lead
                      and k.revoked_at is null and (k.expires_at is null or k.expires_at > now()) $$;
            -- When a key was last used, to the hour: written only when it's that stale, so a busy key writes once an hour.
            create or replace function {{schema}}.levee_api_key_touch(p_id uuid) returns void language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if not {{schema}}.levee_api_key_resolver() then
                  raise exception 'A key''s use is recorded by Levee''s key unit' using errcode = '42501';
                end if;
                update {{schema}}.{{ApiKeyTable}} k set last_used_at = now()
                  where k.id = p_id and (k.last_used_at is null or k.last_used_at < now() - interval '1 hour');
              end $$;
            revoke all on function {{schema}}.levee_api_key_scope() from public;
            revoke all on function {{schema}}.levee_api_key_resolver() from public;
            revoke all on function {{schema}}.levee_api_key_issue(uuid, text, text, bytea, text[], timestamptz) from public;
            revoke all on function {{schema}}.levee_api_key_revoke(uuid) from public;
            revoke all on function {{schema}}.levee_api_key_list() from public;
            revoke all on function {{schema}}.levee_api_key_resolve(text, text) from public;
            revoke all on function {{schema}}.levee_api_key_touch(uuid) from public;
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", ApiKeyFunctions(schema))}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>The functions the runtime role reaches API keys through.</summary>
    internal static string[] ApiKeyFunctions(string schema) =>
    [
        $"{schema}.levee_api_key_issue(uuid, text, text, bytea, text[], timestamptz)", $"{schema}.levee_api_key_revoke(uuid)",
        $"{schema}.levee_api_key_list()", $"{schema}.levee_api_key_resolve(text, text)", $"{schema}.levee_api_key_touch(uuid)",
    ];
}
