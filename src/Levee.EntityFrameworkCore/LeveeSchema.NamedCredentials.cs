namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>The credentials staff asked for through a delegate, made only once the person redeems them (<see cref="ICredentialReceipts"/>).</summary>
    internal const string CredentialReceiptTable = "levee_credential_receipt";

    /// <summary>
    /// Credentials the platform names (0.18.0, API access' version 3): a key or a client issued, revoked and listed at the target a
    /// platform operation names, and a receipt for one, its row of its own until the person who asked redeems it, so no function a
    /// Host of an earlier release calls sees one before it's a credential. The functions refuse outside the platform's transaction,
    /// and a change in a read.
    /// </summary>
    private static string NamedCredentials(string schema) => $$"""
            create table if not exists {{schema}}.{{CredentialReceiptTable}} (
              id uuid primary key,
              request uuid not null,
              kind text not null check (kind in ('key', 'client')),
              scope_key text check (scope_key <> ''),
              holder text check (holder <> ''),
              parent text check (parent <> ''),
              access text[] not null check (cardinality(access) > 0),
              expires_at timestamptz,
              issued_by text not null check (issued_by <> ''),
              client text check (client <> ''),
              consent text check (consent <> ''),
              consent_grant uuid,
              consent_resource text check (consent_resource <> ''),
              issued_at timestamptz not null default now(),
              redeem_by timestamptz not null,
              ended text check (ended in ('redeemed', 'cancelled')),
              ended_at timestamptz,
              credential uuid,
              unique (issued_by, request),
              constraint {{CredentialReceiptTable}}_bound check (num_nonnulls(scope_key, parent) = 1
                and (holder is null or (kind = 'key' and scope_key is not null)) and (parent is null or kind = 'client')
                and (expires_at is null or kind = 'key'))
            );
            create index if not exists {{CredentialReceiptTable}}_open on {{schema}}.{{CredentialReceiptTable}} (issued_by) where ended is null;
            revoke all on table {{schema}}.{{CredentialReceiptTable}} from public;
            -- The caller naming a credential: the platform's transaction alone, a change in a write.
            create or replace function {{schema}}.levee_credential_named(p_write boolean) returns text language plpgsql stable
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_subject text := coalesce(current_setting('levee.subject', true), '');
              begin
                if not {{schema}}.levee_platform() or v_subject = '' then
                  raise exception 'A credential is named by the platform''s operation' using errcode = '42501';
                end if;
                if p_write and current_setting('transaction_read_only') = 'on' then
                  raise exception 'A credential is issued and revoked in a write' using errcode = '25006';
                end if;
                return v_subject;
              end $$;
            -- A key at p_scope_key for p_holder (null: the scope's own), under the app's issued lead, held until this commits.
            create or replace function {{schema}}.levee_api_key_put(p_scope_key text, p_holder text, p_id uuid, p_lead text, p_prefix text, p_hash bytea,
                p_access text[], p_expires timestamptz, p_issued_by text) returns void language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if coalesce(p_scope_key, '') = '' or p_holder = '' then
                  raise exception 'A key is named by its scope key, and a holder that isn''t blank' using errcode = '22023';
                end if;
                {{PartitionFenced(schema, "p_scope_key")}}
                perform {{schema}}.levee_credential_turn();
                perform from {{schema}}.{{CredentialLeadTable}} l where l.kind = '{{Levee.CredentialLeads.ApiKey}}' and l.issued and l.lead = p_lead for share;
                if not found then
                  raise exception 'An API key is issued under the lead the app issues keys under' using errcode = '22023',
                    hint = 'Fix: the owner writes the app''s leads, LeveeSchema.CredentialLeads, as the Host declares them.';
                end if;
                insert into {{schema}}.{{ApiKeyTable}} (id, lead, prefix, hash, scope_key, access, issued_by, expires_at, holder)
                  values (p_id, p_lead, p_prefix, p_hash, p_scope_key, p_access, p_issued_by, p_expires, p_holder);
              end $$;
            create or replace function {{schema}}.levee_api_key_admin_issue(p_scope_key text, p_holder text, p_id uuid, p_lead text, p_prefix text, p_hash bytea,
                p_access text[], p_expires timestamptz) returns void language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_api_key_put(p_scope_key, p_holder, p_id, p_lead, p_prefix, p_hash, p_access, p_expires, {{schema}}.levee_credential_named(true));
              end $$;
            create or replace function {{schema}}.levee_api_key_admin_revoke(p_scope_key text, p_holder text, p_id uuid) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_credential_named(true);
                -- First, as every platform write of the partition's credentials takes it: a rotation's revoke then issue never
                -- holds a row an ending waits on while it waits on the ending.
                {{PartitionFenced(schema, "p_scope_key")}}
                perform {{schema}}.levee_credential_turn();
                update {{schema}}.{{ApiKeyTable}} k set revoked_at = now()
                  where k.id = p_id and k.scope_key = p_scope_key and k.holder is not distinct from p_holder and k.revoked_at is null;
                return found;
              end $$;
            create or replace function {{schema}}.levee_api_key_admin_list(p_scope_key text, p_holder text)
              returns table (id uuid, prefix text, access text[], issued_by text, issued_at timestamptz, expires_at timestamptz,
                revoked_at timestamptz, last_used_at timestamptz, holder text)
              language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_credential_named(false);
                return query select k.id, k.prefix, k.access, k.issued_by, k.issued_at, k.expires_at, k.revoked_at, k.last_used_at, k.holder
                  from {{schema}}.{{ApiKeyTable}} k where k.scope_key = p_scope_key and k.holder is not distinct from p_holder
                  order by k.issued_at, k.id;
              end $$;
            -- A client at p_scope_key or p_parent (spelled as its column), under an id Levee made under the app's issued lead.
            create or replace function {{schema}}.levee_registered_client_put(p_scope_key text, p_parent text, p_id uuid, p_client_id text, p_hash bytea,
                p_access text[], p_issued_by text) returns void language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_lead text;
              begin
                if num_nonnulls(nullif(p_scope_key, ''), nullif(p_parent, '')) <> 1 then
                  raise exception 'A client is named by one scope key or one parent' using errcode = '22023';
                end if;
                {{PartitionFenced(schema, "nullif(p_scope_key, '')")}}
                perform {{schema}}.levee_registered_client_turn();
                select l.lead into v_lead from {{schema}}.{{CredentialLeadTable}} l
                  where l.kind = '{{Levee.CredentialLeads.RegisteredClient}}' and l.issued and starts_with(p_client_id, l.lead)
                  for share;
                if v_lead is null or substr(p_client_id, length(v_lead) + 1) !~ '^[{{ApiKeyText.Alphabet}}]{{{ApiKeyText.PrefixLength}}}$' then
                  raise exception 'A client is registered under an id Levee made, under the lead the app issues clients under' using errcode = '22023',
                    hint = 'Fix: the owner writes the app''s leads, LeveeSchema.CredentialLeads, as the Host declares them.';
                end if;
                insert into {{schema}}.{{RegisteredClientTable}} (id, client_id, hash, scope_key, parent, access, issued_by, handed_over_at)
                  values (p_id, p_client_id, p_hash, nullif(p_scope_key, ''),
                    case when nullif(p_parent, '') is not null then {{schema}}.levee_parent_key(p_parent) end, p_access, p_issued_by, now());
              end $$;
            create or replace function {{schema}}.levee_registered_client_admin_issue(p_scope_key text, p_parent text, p_id uuid, p_client_id text, p_hash bytea,
                p_access text[]) returns void language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_registered_client_put(p_scope_key, p_parent, p_id, p_client_id, p_hash, p_access, {{schema}}.levee_credential_named(true));
              end $$;
            create or replace function {{schema}}.levee_registered_client_admin_revoke(p_scope_key text, p_parent text, p_id uuid) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_parent text;
              begin
                perform {{schema}}.levee_credential_named(true);
                if nullif(p_parent, '') is not null then
                  v_parent := {{schema}}.levee_parent_key(p_parent);
                end if;
                {{PartitionFenced(schema, "nullif(p_scope_key, '')")}}
                -- The receipts and the issued leads before the client's row, as an ending takes them: a write revoking, then issuing
                -- or asking for a receipt, at a parent as it's ended waits for the ending, or the ending for it, never each for the other.
                perform {{schema}}.levee_registered_client_turn();
                update {{schema}}.{{RegisteredClientTable}} c set revoked_at = now()
                  where c.id = p_id and c.scope_key is not distinct from nullif(p_scope_key, '') and c.parent is not distinct from v_parent
                    and c.revoked_at is null;
                return found;
              end $$;
            create or replace function {{schema}}.levee_registered_client_admin_list(p_scope_key text, p_parent text)
              returns table (id uuid, client_id text, access text[], issued_by text, issued_at timestamptz, activated_at timestamptz, revoked_at timestamptz,
                handed_over_at timestamptz)
              language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_parent text;
              begin
                perform {{schema}}.levee_credential_named(false);
                if nullif(p_parent, '') is not null then
                  v_parent := {{schema}}.levee_parent_key(p_parent);
                end if;
                return query select c.id, c.client_id, c.access, c.issued_by, c.issued_at, c.activated_at, c.revoked_at, c.handed_over_at
                  from {{schema}}.{{RegisteredClientTable}} c
                  where c.scope_key is not distinct from nullif(p_scope_key, '') and c.parent is not distinct from v_parent
                  order by c.issued_at, c.id;
              end $$;
            -- A receipt for the caller's request p_request: its own where it asked the same before, made where it didn't; refused
            -- where it asked something else under that request. One request at a time per caller, so two never both make one.
            create or replace function {{schema}}.levee_credential_receipt_issue(p_id uuid, p_request uuid, p_kind text, p_scope_key text, p_holder text,
                p_parent text, p_access text[], p_expires timestamptz, p_client text, p_consent text, p_grant uuid, p_resource text, p_window interval)
              returns table (o_id uuid, o_parent text, o_redeem_by timestamptz) language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_subject text := {{schema}}.levee_credential_named(true);
              declare v_parent text;
              declare v_was {{schema}}.{{CredentialReceiptTable}};
              begin
                if nullif(p_parent, '') is not null then
                  v_parent := {{schema}}.levee_parent_key(p_parent);
                end if;
                {{PartitionFenced(schema, "nullif(p_scope_key, '')")}}
                perform pg_advisory_xact_lock(hashtextextended('{{CredentialReceiptTable}}:' || v_subject || ':' || p_request::text, 0));
                select * into v_was from {{schema}}.{{CredentialReceiptTable}} r where r.issued_by = v_subject and r.request = p_request;
                if found then
                  if v_was.kind is distinct from p_kind or v_was.scope_key is distinct from nullif(p_scope_key, '') or v_was.holder is distinct from p_holder
                      or v_was.parent is distinct from v_parent or v_was.access is distinct from p_access or v_was.expires_at is distinct from p_expires
                      or v_was.client is distinct from p_client or v_was.consent is distinct from p_consent then
                    raise exception 'The request % asked for another credential', p_request using errcode = '{{ApiAccessSchema.ReceiptMismatchState}}';
                  end if;
                  return query select v_was.id, v_was.parent, v_was.redeem_by;
                  return;
                end if;
                insert into {{schema}}.{{CredentialReceiptTable}} as r (id, request, kind, scope_key, holder, parent, access, expires_at, issued_by,
                    client, consent, consent_grant, consent_resource, redeem_by)
                  values (p_id, p_request, p_kind, nullif(p_scope_key, ''), p_holder, v_parent, p_access, p_expires, v_subject, p_client, p_consent, p_grant, p_resource,
                    now() + p_window)
                  returning r.* into v_was;
                return query select v_was.id, v_was.parent, v_was.redeem_by;
              end $$;
            -- The caller's own receipts still open: unredeemed, uncancelled, unlapsed.
            create or replace function {{schema}}.levee_credential_receipt_pending()
              returns table (id uuid, kind text, scope_key text, holder text, parent text, access text[], expires_at timestamptz, client text,
                redeem_by timestamptz)
              language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_subject text := {{schema}}.levee_credential_named(false);
              begin
                return query select r.id, r.kind, r.scope_key, r.holder, r.parent, r.access, r.expires_at, r.client, r.redeem_by
                  from {{schema}}.{{CredentialReceiptTable}} r
                  where r.issued_by = v_subject and r.ended is null and r.redeem_by > clock_timestamp()
                    and (r.expires_at is null or r.expires_at > clock_timestamp())
                  order by r.issued_at, r.id;
              end $$;
            -- p_subject's receipt p_id, locked until this commits, then judged as the lock left it: nothing (a null id) where it has
            -- ended, lapsed, or would make a key already expired. Judged after the lock, never in the locking statement, so a wait
            -- on another's redemption or cancellation sees what it committed, and the time as it is once the wait ends.
            create or replace function {{schema}}.levee_credential_receipt_open(p_id uuid, p_subject text) returns {{schema}}.{{CredentialReceiptTable}}
              language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_receipt {{schema}}.{{CredentialReceiptTable}};
              declare v_scope text;
              begin
                -- Its partition held before its row: a redemption never holds the row while it waits on an ending.
                select r.scope_key into v_scope from {{schema}}.{{CredentialReceiptTable}} r where r.id = p_id and r.issued_by = p_subject;
                {{PartitionFenced(schema, "v_scope")}}
                select * into v_receipt from {{schema}}.{{CredentialReceiptTable}} r where r.id = p_id and r.issued_by = p_subject for update;
                if not found or v_receipt.ended is not null or v_receipt.redeem_by <= clock_timestamp()
                    or (v_receipt.expires_at is not null and v_receipt.expires_at <= clock_timestamp()) then
                  return null;
                end if;
                return v_receipt;
              end $$;
            -- The caller's open receipt p_id, locked until this commits: nothing where it isn't one, read after the lock, so a
            -- redemption or a cancellation that committed while this waited ended it.
            create or replace function {{schema}}.levee_credential_receipt_take(p_id uuid)
              returns table (kind text, scope_key text, holder text, parent text, access text[], expires_at timestamptz, client text, consent text, consent_grant uuid, consent_resource text)
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_subject text := {{schema}}.levee_credential_named(true);
              declare v_receipt {{schema}}.{{CredentialReceiptTable}};
              begin
                v_receipt := {{schema}}.levee_credential_receipt_open(p_id, v_subject);
                if v_receipt.id is not null then
                  return query select v_receipt.kind, v_receipt.scope_key, v_receipt.holder, v_receipt.parent, v_receipt.access, v_receipt.expires_at,
                    v_receipt.client, v_receipt.consent, v_receipt.consent_grant, v_receipt.consent_resource;
                end if;
              end $$;
            -- The credential the caller's taken receipt p_id names, made as p_credential under p_lead and p_public with p_hash, and
            -- the receipt ended: false where it's no longer open.
            create or replace function {{schema}}.levee_credential_receipt_redeem(p_id uuid, p_credential uuid, p_lead text, p_public text, p_hash bytea)
              returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_subject text := {{schema}}.levee_credential_named(true);
              declare v_receipt {{schema}}.{{CredentialReceiptTable}};
              begin
                v_receipt := {{schema}}.levee_credential_receipt_open(p_id, v_subject);
                if v_receipt.id is null then
                  return false;
                end if;
                if v_receipt.kind = 'key' then
                  perform {{schema}}.levee_api_key_put(v_receipt.scope_key, v_receipt.holder, p_credential, p_lead, p_public, p_hash, v_receipt.access,
                    v_receipt.expires_at, v_subject);
                else
                  perform {{schema}}.levee_registered_client_put(v_receipt.scope_key, v_receipt.parent, p_credential, p_public, p_hash, v_receipt.access, v_subject);
                end if;
                update {{schema}}.{{CredentialReceiptTable}} r set ended = 'redeemed', ended_at = clock_timestamp(), credential = p_credential where r.id = p_id;
                return true;
              end $$;
            create or replace function {{schema}}.levee_credential_receipt_cancel(p_id uuid) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_subject text := {{schema}}.levee_credential_named(true);
              begin
                update {{schema}}.{{CredentialReceiptTable}} r set ended = 'cancelled', ended_at = clock_timestamp()
                  where r.id = p_id and r.issued_by = v_subject and r.ended is null;
                return found;
              end $$;
            revoke all on function {{schema}}.levee_credential_named(boolean) from public;
            revoke all on function {{schema}}.levee_api_key_put(text, text, uuid, text, text, bytea, text[], timestamptz, text) from public;
            revoke all on function {{schema}}.levee_registered_client_put(text, text, uuid, text, bytea, text[], text) from public;
            revoke all on function {{schema}}.levee_credential_receipt_open(uuid, text) from public;
            {{string.Join("\n", NamedCredentialFunctions(schema).Select(f => $"revoke all on function {f} from public;"))}}
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", NamedCredentialFunctions(schema))}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>The functions the runtime role names a credential's target, and takes a receipt, through (API access' version 3).</summary>
    internal static string[] NamedCredentialFunctions(string schema) =>
    [
        $"{schema}.levee_api_key_admin_issue(text, text, uuid, text, text, bytea, text[], timestamptz)", $"{schema}.levee_api_key_admin_revoke(text, text, uuid)",
        $"{schema}.levee_api_key_admin_list(text, text)",
        $"{schema}.levee_registered_client_admin_issue(text, text, uuid, text, bytea, text[])", $"{schema}.levee_registered_client_admin_revoke(text, text, uuid)",
        $"{schema}.levee_registered_client_admin_list(text, text)",
        $"{schema}.levee_credential_receipt_issue(uuid, uuid, text, text, text, text, text[], timestamptz, text, text, uuid, text, interval)",
        $"{schema}.levee_credential_receipt_pending()", $"{schema}.levee_credential_receipt_take(uuid)",
        $"{schema}.levee_credential_receipt_redeem(uuid, uuid, text, text, bytea)", $"{schema}.levee_credential_receipt_cancel(uuid)",
    ];
}
