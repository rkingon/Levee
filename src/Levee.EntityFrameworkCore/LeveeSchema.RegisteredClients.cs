namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>The OAuth clients registered in a scope (<see cref="IRegisteredClients"/>).</summary>
    internal const string RegisteredClientTable = "levee_registered_client";

    /// <summary>
    /// Registered clients (0.10.0): a row per client, bound to the full scope key it was issued in (mode and all), or, from 0.12.0,
    /// to the parent a member's write at its level issued it at; its secret kept as a SHA-256 hash, reached by the runtime role
    /// through Levee's functions alone. That write issues, hands over and revokes its own clients, its read lists them, never their
    /// hash; reading one by its client id, and recording it active as a token is issued, are Levee's own clients unit's. The row is
    /// the client: the identity provider's application is a copy. A client issued for a hand-over (<c>handed_over_at</c> null) is
    /// let in only by its hand-over write; one issued before 0.12.0 was let in as it was issued.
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
            -- 0.12.0: a parent's client, bound to its parent in place of a scope key, never both.
            alter table {{schema}}.{{RegisteredClientTable}} alter column scope_key drop not null;
            alter table {{schema}}.{{RegisteredClientTable}} add column if not exists parent text check (parent <> '');
            alter table {{schema}}.{{RegisteredClientTable}} drop constraint if exists {{RegisteredClientTable}}_bound;
            alter table {{schema}}.{{RegisteredClientTable}} add constraint {{RegisteredClientTable}}_bound check (num_nonnulls(scope_key, parent) = 1);
            create index if not exists {{RegisteredClientTable}}_parent on {{schema}}.{{RegisteredClientTable}} (parent) where parent is not null;
            -- 0.12.0: when a client was let in. Made with the column, so a rerun never lets in one still awaiting its hand-over; a
            -- row from before was let in as it was issued, and a Host from before still issues clients let in at once.
            do $levee$
            begin
              if not exists (select from pg_catalog.pg_attribute a where a.attrelid = '{{schema}}.{{RegisteredClientTable}}'::regclass
                  and a.attname = 'handed_over_at' and not a.attisdropped) then
                alter table {{schema}}.{{RegisteredClientTable}} add column handed_over_at timestamptz default now();
                update {{schema}}.{{RegisteredClientTable}} set handed_over_at = issued_at;
              end if;
            end $levee$;
            -- 0.15.0: whether the owner adopted the client under the app's own id, which is what names its tokens' subject, never its id's
            -- spelling. Made with the column: a row from before was adopted unless its id is one 0.14.0 made.
            do $levee$
            begin
              if not exists (select from pg_catalog.pg_attribute a where a.attrelid = '{{schema}}.{{RegisteredClientTable}}'::regclass
                  and a.attname = 'adopted' and not a.attisdropped) then
                alter table {{schema}}.{{RegisteredClientTable}} add column adopted boolean not null default false;
                update {{schema}}.{{RegisteredClientTable}} set adopted = client_id !~ '^lvs_[{{ApiKeyText.Alphabet}}]{{{ApiKeyText.PrefixLength}}}$';
              end if;
            end $levee$;
            revoke all on table {{schema}}.{{RegisteredClientTable}} from public;
            -- Where a client is issued, handed over, revoked or listed: a write's (or a read's) one scope key, or the parent a member's
            -- transaction at its level is pinned to; never the platform's across every scope.
            create or replace function {{schema}}.levee_registered_client_at(p_write boolean, out o_scope text, out o_parent text)
              language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if {{schema}}.levee_platform() then
                  raise exception 'A client is registered in a scope''s write, or at a parent''s level by its member' using errcode = '42501';
                end if;
                if {{schema}}.levee_scope() <> '' then
                  o_scope := {{schema}}.levee_scope();
                elsif coalesce(current_setting('levee.parent_member', true), '') <> '' then
                  o_parent := {{schema}}.levee_parent_membership_parent(p_write);
                else
                  raise exception 'A client is registered in a scope''s write, or at a parent''s level by its member' using errcode = '42501';
                end if;
                if p_write and current_setting('transaction_read_only') = 'on' then
                  raise exception 'A client is registered and revoked in a write' using errcode = '25006';
                end if;
              end $$;
            create or replace function {{schema}}.levee_registered_client_issue(p_id uuid, p_client_id text, p_hash bytea, p_access text[], p_handed_over boolean)
              returns void language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_at record;
              declare v_subject text := coalesce(current_setting('levee.subject', true), '');
              declare v_lead text;
              begin
                select * into v_at from {{schema}}.levee_registered_client_at(true);
                if v_subject = '' then
                  raise exception 'A client is registered by a caller' using errcode = '42501';
                end if;
                -- An id of the app's own is the owner's to adopt; a write registers only one Levee made, under the app's issued lead,
                -- held until this commits so the owner's change of the leads waits for it.
                select l.lead into v_lead from {{schema}}.{{CredentialLeadTable}} l
                  where l.kind = '{{Levee.CredentialLeads.RegisteredClient}}' and l.issued and starts_with(p_client_id, l.lead)
                  for share;
                if v_lead is null or substr(p_client_id, length(v_lead) + 1) !~ '^[{{ApiKeyText.Alphabet}}]{{{ApiKeyText.PrefixLength}}}$' then
                  raise exception 'A client is registered under an id Levee made, under the lead the app issues clients under' using errcode = '22023',
                    hint = 'Fix: the owner writes the app''s leads, LeveeSchema.CredentialLeads, as the Host declares them.';
                end if;
                insert into {{schema}}.{{RegisteredClientTable}} (id, client_id, hash, scope_key, parent, access, issued_by, handed_over_at)
                  values (p_id, p_client_id, p_hash, v_at.o_scope, v_at.o_parent, p_access, v_subject, case when p_handed_over then now() end);
              end $$;
            -- 0.10.0's, kept for a Host from before: let in as it's issued.
            create or replace function {{schema}}.levee_registered_client_issue(p_id uuid, p_client_id text, p_hash bytea, p_access text[])
              returns void language sql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$ select {{schema}}.levee_registered_client_issue(p_id, p_client_id, p_hash, p_access, true) $$;
            -- A client of the write's scope or parent, awaiting its hand-over, let in: false when it isn't one.
            create or replace function {{schema}}.levee_registered_client_hand_over(p_id uuid) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_at record;
              begin
                select * into v_at from {{schema}}.levee_registered_client_at(true);
                update {{schema}}.{{RegisteredClientTable}} c set handed_over_at = now()
                  where c.id = p_id and c.scope_key is not distinct from v_at.o_scope and c.parent is not distinct from v_at.o_parent
                    and c.handed_over_at is null and c.revoked_at is null;
                return found;
              end $$;
            -- A client of the write's scope or parent revoked: false when it isn't one, or was revoked already.
            create or replace function {{schema}}.levee_registered_client_revoke(p_id uuid) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_at record;
              begin
                select * into v_at from {{schema}}.levee_registered_client_at(true);
                update {{schema}}.{{RegisteredClientTable}} c set revoked_at = now()
                  where c.id = p_id and c.scope_key is not distinct from v_at.o_scope and c.parent is not distinct from v_at.o_parent
                    and c.revoked_at is null;
                return found;
              end $$;
            -- 0.10.0's, kept for a Host from before: the transaction's scope's clients it can issue a token to, never their hash.
            create or replace function {{schema}}.levee_registered_client_list()
              returns table (id uuid, client_id text, access text[], issued_by text, issued_at timestamptz, activated_at timestamptz, revoked_at timestamptz)
              language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select c.id, c.client_id, c.access, c.issued_by, c.issued_at, c.activated_at, c.revoked_at
                    from {{schema}}.{{RegisteredClientTable}} c
                    where not {{schema}}.levee_platform() and {{schema}}.levee_scope() <> '' and c.scope_key = {{schema}}.levee_scope()
                      and not c.adopted and c.handed_over_at is not null
                    order by c.issued_at, c.id $$;
            -- The write's or read's scope's, or parent's, clients, never their hash.
            create or replace function {{schema}}.levee_registered_client_listed()
              returns table (id uuid, client_id text, access text[], issued_by text, issued_at timestamptz, activated_at timestamptz, revoked_at timestamptz,
                handed_over_at timestamptz)
              language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_at record;
              begin
                select * into v_at from {{schema}}.levee_registered_client_at(false);
                return query select c.id, c.client_id, c.access, c.issued_by, c.issued_at, c.activated_at, c.revoked_at, c.handed_over_at
                  from {{schema}}.{{RegisteredClientTable}} c
                  where c.scope_key is not distinct from v_at.o_scope and c.parent is not distinct from v_at.o_parent
                  order by c.issued_at, c.id;
              end $$;
            -- Whether the transaction is Levee's own clients unit: the platform's, as the system subject that reads clients.
            create or replace function {{schema}}.levee_registered_client_reader() returns boolean language sql stable
              set search_path = {{schema}}, pg_temp
              as $$ select {{schema}}.levee_platform() and coalesce(current_setting('levee.system', true), '') = 'on'
                      and coalesce(current_setting('levee.subject', true), '') = '{{ClientText.Resolver}}' $$;
            -- 0.10.0's, kept for a Host from before: a live client by its client id, of the rows such a Host can issue a token to
            -- (a scope's, let in, under an id Levee made, whose subject is its id); nothing for any other, alike.
            create or replace function {{schema}}.levee_registered_client_resolve(p_client_id text)
              returns table (id uuid, hash bytea, scope_key text, access text[])
              language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select c.id, c.hash, c.scope_key, c.access from {{schema}}.{{RegisteredClientTable}} c
                    where {{schema}}.levee_registered_client_reader() and c.client_id = p_client_id and c.revoked_at is null
                      and not c.adopted and c.scope_key is not null and c.handed_over_at is not null $$;
            -- 0.15.0's find and take answer whether the client was adopted: made again where they're from before.
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_registered_client_find(text)') is not null
                  and pg_catalog.pg_get_function_result(to_regprocedure('{{schema}}.levee_registered_client_find(text)')) not like '%adopted%' then
                drop function {{schema}}.levee_registered_client_find(text);
              end if;
              if to_regprocedure('{{schema}}.levee_registered_client_take(text)') is not null
                  and pg_catalog.pg_get_function_result(to_regprocedure('{{schema}}.levee_registered_client_take(text)')) not like '%adopted%' then
                drop function {{schema}}.levee_registered_client_take(text);
              end if;
            end $levee$;
            -- The row holding a client id, revoked or not, so an id a row has held is never taken for another client.
            create or replace function {{schema}}.levee_registered_client_find(p_client_id text)
              returns table (id uuid, hash bytea, scope_key text, parent text, access text[], handed_over boolean, revoked boolean, adopted boolean)
              language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select c.id, c.hash, c.scope_key, c.parent, c.access, c.handed_over_at is not null, c.revoked_at is not null, c.adopted
                    from {{schema}}.{{RegisteredClientTable}} c
                    where {{schema}}.levee_registered_client_reader() and c.client_id = p_client_id $$;
            -- Whether a token's client is still live, by the id its token carries.
            create or replace function {{schema}}.levee_registered_client_live(p_id uuid) returns boolean language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select {{schema}}.levee_registered_client_reader()
                      and exists (select from {{schema}}.{{RegisteredClientTable}} c where c.id = p_id and c.revoked_at is null) $$;
            -- 0.10.0's, kept for a Host from before: as levee_registered_client_take, of a scope's client alone.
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
                  where c.client_id = p_client_id and c.revoked_at is null and not c.adopted
                    and c.scope_key is not null and c.handed_over_at is not null
                  returning c.id, c.hash, c.scope_key, c.access;
              end $$;
            -- A live client, let in, recorded active as its token is issued, its row locked until the unit commits: what the token
            -- binds. One awaiting its hand-over is found by nothing here.
            create or replace function {{schema}}.levee_registered_client_take(p_client_id text)
              returns table (id uuid, hash bytea, scope_key text, parent text, access text[], handed_over boolean, revoked boolean, adopted boolean)
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if not {{schema}}.levee_registered_client_reader() then
                  raise exception 'A client is activated by Levee''s clients unit' using errcode = '42501';
                end if;
                return query update {{schema}}.{{RegisteredClientTable}} c set activated_at = coalesce(c.activated_at, now())
                  where c.client_id = p_client_id and c.revoked_at is null and c.handed_over_at is not null
                  returning c.id, c.hash, c.scope_key, c.parent, c.access, true, false, c.adopted;
              end $$;
            -- 0.10.0's, which levee_registered_client_at took the place of: dropped once nothing calls it.
            drop function if exists {{schema}}.levee_registered_client_scope();
            revoke all on function {{schema}}.levee_registered_client_at(boolean) from public;
            revoke all on function {{schema}}.levee_registered_client_reader() from public;
            revoke all on function {{schema}}.levee_registered_client_issue(uuid, text, bytea, text[]) from public;
            revoke all on function {{schema}}.levee_registered_client_issue(uuid, text, bytea, text[], boolean) from public;
            revoke all on function {{schema}}.levee_registered_client_hand_over(uuid) from public;
            revoke all on function {{schema}}.levee_registered_client_revoke(uuid) from public;
            revoke all on function {{schema}}.levee_registered_client_list() from public;
            revoke all on function {{schema}}.levee_registered_client_resolve(text) from public;
            revoke all on function {{schema}}.levee_registered_client_live(uuid) from public;
            revoke all on function {{schema}}.levee_registered_client_activate(text) from public;
            revoke all on function {{schema}}.levee_registered_client_listed() from public;
            revoke all on function {{schema}}.levee_registered_client_find(text) from public;
            revoke all on function {{schema}}.levee_registered_client_take(text) from public;
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", ClientFunctions(schema))}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>Every function the runtime role reaches registered clients through: what an upgrade grants and a Host's start checks.</summary>
    internal static string[] ClientFunctions(string schema) => [.. RegisteredClientFunctions(schema), .. HandedOverClientFunctions(schema)];

    /// <summary>
    /// The functions the runtime role reaches 0.12.0's registered clients through: a hand-over, a parent's clients, and the readers
    /// that see every row. Apart from 0.10.0's, so an installation not yet upgraded is granted what it has.
    /// </summary>
    internal static string[] HandedOverClientFunctions(string schema) =>
    [
        $"{schema}.levee_registered_client_issue(uuid, text, bytea, text[], boolean)", $"{schema}.levee_registered_client_hand_over(uuid)",
        $"{schema}.levee_registered_client_listed()", $"{schema}.levee_registered_client_find(text)", $"{schema}.levee_registered_client_take(text)",
    ];

    /// <summary>The functions the runtime role reaches registered clients through (0.10.0's).</summary>
    internal static string[] RegisteredClientFunctions(string schema) =>
    [
        $"{schema}.levee_registered_client_issue(uuid, text, bytea, text[])", $"{schema}.levee_registered_client_revoke(uuid)",
        $"{schema}.levee_registered_client_list()", $"{schema}.levee_registered_client_resolve(text)",
        $"{schema}.levee_registered_client_live(uuid)", $"{schema}.levee_registered_client_activate(text)",
    ];
}
