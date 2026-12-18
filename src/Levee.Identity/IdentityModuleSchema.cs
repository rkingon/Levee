using Levee.EntityFrameworkCore;

namespace Levee.Identity;

/// <summary>
/// Sign-in's part of the app's database, the module <c>identity</c> installs: the platform's staff (0.12.0), whose tables and
/// functions are those Levee's core made before sign-in was a module of its own, so an installation's grants and their matches are
/// taken over as they are. The identity provider's own store (Identity's and OpenIddict's tables, in a schema and on a role of
/// their own, one per database) is set up by the Host side's owner verbs, <c>LeveeIdentitySetup</c>.
/// </summary>
internal sealed class IdentityModuleSchema : ModuleSchema
{
    /// <summary>The module's name, as its package and its Host side declare it.</summary>
    public const string Name = "identity";

    /// <summary>The module's schema's version: raised whenever its install makes something an earlier one didn't.</summary>
    public const int Version = 3;

    /// <summary>The platform's grants of staff standing (<see cref="IStaff"/>), each an address or a domain.</summary>
    internal const string StaffTable = "levee_staff";

    /// <summary>The people a domain's grant matched, one row each.</summary>
    internal const string StaffLinkTable = "levee_staff_link";

    /// <summary>The destructive calls staff's callers asked for, each waiting for their approval, approved, then spent once (2).</summary>
    internal const string ApprovalTable = "levee_staff_approval";

    /// <summary>How long a call asked for waits for its approval, and an approval for the call it approves.</summary>
    internal static readonly TimeSpan ApprovalLifetime = TimeSpan.FromMinutes(15);

    public override string Install(string schema) => Staff(schema) + Approvals(schema);

    public override IReadOnlyList<ModuleFunction> Functions(string schema) =>
        [.. StaffFunctions(schema).Concat(ApprovalFunctions(schema)).Select(f => new ModuleFunction(ModuleRole.Runtime, f))];

    /// <summary>The functions the runtime role asks for, approves and spends approvals through.</summary>
    internal static string[] ApprovalFunctions(string schema) =>
    [
        $"{schema}.levee_staff_approval_ask(uuid, text, text, text, uuid, text, text, text, jsonb)", $"{schema}.levee_staff_approval_pending(text)",
        $"{schema}.levee_staff_approval_approve(uuid, text)", $"{schema}.levee_staff_approval_spend(text, text, text, uuid, text, text, text, jsonb)",
        $"{schema}.levee_staff_hold(uuid, text)", $"{schema}.levee_staff_approval_held(text)",
    ];

    /// <summary>
    /// A destructive call's approval (0.18.0): asked for by Levee's staff unit as the call is refused, listed to and approved by
    /// the staff member it was asked of (while staff) on the provider's page, and spent once, by the very call (its staff member,
    /// client and consent, operation, scope and the hash of its whole input), in that call's own transaction as its caller: so a
    /// call that fails leaves it for its retry, and of two at once, one spends it. Each lives a quarter of an hour from its asking.
    /// </summary>
    private static string Approvals(string schema) => $$"""
            create table if not exists {{schema}}.{{ApprovalTable}} (
              id uuid primary key,
              subject text not null check (subject <> ''),
              client text check (client <> ''),
              consent text check (consent <> ''),
              grant_id uuid,
              operation text not null check (operation <> ''),
              scope text not null,
              hash text not null check (hash <> ''),
              input jsonb not null,
              asked_at timestamptz not null default now(),
              approved_at timestamptz,
              spent_at timestamptz
            );
            alter table {{schema}}.{{ApprovalTable}} add column if not exists grant_id uuid;
            create index if not exists {{ApprovalTable}}_subject on {{schema}}.{{ApprovalTable}} (subject, asked_at);
            revoke all on table {{schema}}.{{ApprovalTable}} from public;
            drop function if exists {{schema}}.levee_staff_approval_ask(uuid, text, text, text, text, text, text, jsonb);
            drop function if exists {{schema}}.levee_staff_approval_spend(text, text, text, text, text, text);
            -- One call waiting is answered one receipt, however many ask at once: asked again while it waits, the same; once it's
            -- approved, a call that found it spent elsewhere (or in flight) is kept anew, for an approval of its own.
            create or replace function {{schema}}.levee_staff_approval_ask(p_id uuid, p_subject text, p_client text, p_consent text, p_grant uuid,
              p_operation text, p_scope text, p_hash text, p_input jsonb) returns uuid language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_id uuid;
              begin
                if not {{schema}}.levee_staff_reader() then
                  raise exception 'Approvals are asked for by Levee''s staff unit' using errcode = '42501';
                end if;
                -- Asked through a connection: its grant held from here to the commit, so a revocation commits before (nothing kept)
                -- or after the call is kept, never between. A connection's ask alone names one.
                if p_grant is not null and not {{schema}}.levee_staff_held(p_grant, p_subject) then
                  return null;
                end if;
                perform pg_advisory_xact_lock(hashtextextended('levee_staff_approval:' || p_subject || ':' || p_operation || ':' || p_hash, 0));
                -- Rows another ask is sweeping are left to it: an ask never waits on another's.
                delete from {{schema}}.{{ApprovalTable}} a where a.id in
                  (select o.id from {{schema}}.{{ApprovalTable}} o where o.asked_at < clock_timestamp() - interval '1 day' for update skip locked);
                select a.id into v_id from {{schema}}.{{ApprovalTable}} a
                  where a.subject = p_subject and a.client is not distinct from p_client and a.consent is not distinct from p_consent
                    and a.grant_id is not distinct from p_grant and a.operation = p_operation and a.scope = p_scope and a.hash = p_hash and a.input = p_input
                    and a.approved_at is null and a.spent_at is null and a.asked_at > clock_timestamp() - interval '{{(int)ApprovalLifetime.TotalMinutes}} minutes'
                  order by a.asked_at desc limit 1;
                if v_id is null then
                  insert into {{schema}}.{{ApprovalTable}} (id, subject, client, consent, grant_id, operation, scope, hash, input, asked_at)
                    values (p_id, p_subject, p_client, p_consent, p_grant, p_operation, p_scope, p_hash, p_input, clock_timestamp());
                  v_id := p_id;
                end if;
                return v_id;
              end $$;
            create or replace function {{schema}}.levee_staff_approval_pending(p_subject text)
              returns table (id uuid, subject text, client text, consent text, operation text, scope text, hash text, input text, asked_at timestamptz)
              language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              #variable_conflict use_column
              begin
                if not {{schema}}.levee_staff_reader() then
                  raise exception 'Approvals are read by Levee''s staff unit' using errcode = '42501';
                end if;
                -- Shown only to someone staff now: a revoked staff member reads no call's input.
                return query select a.id, a.subject, a.client, a.consent, a.operation, a.scope, a.hash, a.input::text, a.asked_at
                  from {{schema}}.{{ApprovalTable}} a
                  where a.subject = p_subject and a.approved_at is null and a.spent_at is null
                    and a.asked_at > now() - interval '{{(int)ApprovalLifetime.TotalMinutes}} minutes'
                    and exists (select from {{schema}}.{{StaffTable}} s where s.revoked_at is null
                      and (s.subject = p_subject or exists (select from {{schema}}.{{StaffLinkTable}} l where l.staff = s.id and l.subject = p_subject)))
                  order by a.asked_at desc;
              end $$;
            -- Approved by the staff member it was asked of, while a live grant still holds them.
            create or replace function {{schema}}.levee_staff_approval_approve(p_id uuid, p_subject text) returns boolean
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if not {{schema}}.levee_staff_reader() then
                  raise exception 'Approvals are given through Levee''s staff unit' using errcode = '42501';
                end if;
                update {{schema}}.{{ApprovalTable}} a set approved_at = now()
                  where a.id = p_id and a.subject = p_subject and a.approved_at is null and a.spent_at is null
                    and a.asked_at > now() - interval '{{(int)ApprovalLifetime.TotalMinutes}} minutes'
                    and exists (select from {{schema}}.{{StaffTable}} s where s.revoked_at is null
                      and (s.subject = p_subject or exists (select from {{schema}}.{{StaffLinkTable}} l where l.staff = s.id and l.subject = p_subject)));
                return found;
              end $$;
            -- A staff member's live grant (p_grant, where a connection names the one it was granted under; any of theirs otherwise),
            -- held for share to its transaction's end: a revocation commits before this reads it, which then finds none, or after
            -- the transaction's write, never between. Its wait is at most 5s (or the transaction's own lock_timeout where shorter):
            -- a holder may hold a consent on another connection meanwhile, which a revocation holding the grant could be waiting
            -- on, where Postgres sees no cycle.
            create or replace function {{schema}}.levee_staff_held(p_grant uuid, p_subject text) returns boolean
              language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_wait text := current_setting('lock_timeout');
              declare v_held boolean;
              begin
                if v_wait::interval = interval '0' or v_wait::interval > interval '5 seconds' then
                  perform set_config('lock_timeout', '5s', true);
                end if;
                perform 1 from {{schema}}.{{StaffTable}} s where s.revoked_at is null and (p_grant is null or s.id = p_grant)
                  and (s.subject = p_subject or exists (select from {{schema}}.{{StaffLinkTable}} l where l.staff = s.id and l.subject = p_subject))
                  for share of s;
                v_held := found;
                perform set_config('lock_timeout', v_wait, true);
                return v_held;
              end $$;
            -- What every call spending under staff standing (an approval, a credential's receipt) holds the grant by, as its own
            -- caller.
            create or replace function {{schema}}.levee_staff_hold(p_grant uuid, p_subject text) returns boolean
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if coalesce(current_setting('levee.subject', true), '') is distinct from p_subject then
                  raise exception 'A staff grant is held by its staff member''s own call' using errcode = '42501';
                end if;
                return {{schema}}.levee_staff_held(p_grant, p_subject);
              end $$;
            -- A staff member's session asking: one live grant of theirs held, by Levee's staff unit, to the ask's commit, so a
            -- revocation commits before (nothing kept) or after the call is kept, never between (3).
            create or replace function {{schema}}.levee_staff_approval_held(p_subject text) returns boolean
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if not {{schema}}.levee_staff_reader() then
                  raise exception 'Approvals are asked for by Levee''s staff unit' using errcode = '42501';
                end if;
                return {{schema}}.levee_staff_held(null, p_subject);
              end $$;
            -- Spent by the call as its own caller, in its own transaction: the transaction's subject must be the one it was asked of,
            -- the input the very one (as written, numbers by their exact value), and the staff member's grant held (levee_staff_hold).
            create or replace function {{schema}}.levee_staff_approval_spend(p_subject text, p_client text, p_consent text, p_grant uuid,
              p_operation text, p_scope text, p_hash text, p_input jsonb) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_id uuid;
              begin
                if coalesce(current_setting('levee.subject', true), '') is distinct from p_subject then
                  raise exception 'An approval is spent by the call it approves, as its caller' using errcode = '42501';
                end if;
                if not {{schema}}.levee_staff_hold(p_grant, p_subject) then
                  return false;
                end if;
                -- Its lifetime by the clock as it's spent, never as the call's transaction began.
                select a.id into v_id from {{schema}}.{{ApprovalTable}} a
                  where a.subject = p_subject and a.client is not distinct from p_client and a.consent is not distinct from p_consent
                    and a.grant_id is not distinct from p_grant and a.operation = p_operation and a.scope = p_scope and a.hash = p_hash and a.input = p_input
                    and a.approved_at is not null and a.spent_at is null
                    and a.asked_at > clock_timestamp() - interval '{{(int)ApprovalLifetime.TotalMinutes}} minutes'
                  order by a.approved_at limit 1 for update of a skip locked;
                if v_id is null then
                  return false;
                end if;
                update {{schema}}.{{ApprovalTable}} a set spent_at = now() where a.id = v_id;
                return true;
              end $$;
            revoke all on function {{schema}}.levee_staff_approval_ask(uuid, text, text, text, uuid, text, text, text, jsonb) from public;
            revoke all on function {{schema}}.levee_staff_approval_pending(text) from public;
            revoke all on function {{schema}}.levee_staff_approval_approve(uuid, text) from public;
            revoke all on function {{schema}}.levee_staff_approval_spend(text, text, text, uuid, text, text, text, jsonb) from public;
            revoke all on function {{schema}}.levee_staff_hold(uuid, text) from public;
            revoke all on function {{schema}}.levee_staff_held(uuid, text) from public;
            revoke all on function {{schema}}.levee_staff_approval_held(text) from public;
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", ApprovalFunctions(schema))}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>The functions the runtime role reaches staff through.</summary>
    internal static string[] StaffFunctions(string schema) =>
    [
        $"{schema}.levee_staff_grant(uuid, text, text)", $"{schema}.levee_staff_revoke(uuid)", $"{schema}.levee_staff_revoke_now(uuid)", $"{schema}.levee_staff_list()",
        $"{schema}.levee_staff_match(text, text[])", $"{schema}.levee_staff_live(uuid, text)",
    ];

    /// <summary>
    /// Staff granted by the platform (0.12.0): a grant per address (canonical) or email domain (upper-cased), live until it's
    /// revoked, reached by the runtime role through Levee's functions alone. The platform's write grants and revokes, its read
    /// lists; matching a signing-in person to a grant, and asking whether a token's grant still holds, are Levee's own staff
    /// unit's. An address's grant links the one person who signs in with it first, on its own row, so two can't take it; a
    /// domain's links each person with a verified address there. A grant revoked ends what it linked from the next call.
    /// </summary>
    private static string Staff(string schema) => $$"""
            create table if not exists {{schema}}.{{StaffTable}} (
              id uuid primary key,
              address text check (address <> ''),
              domain text check (domain <> ''),
              subject text check (subject <> ''),
              granted_by text not null check (granted_by <> ''),
              granted_at timestamptz not null default now(),
              revoked_at timestamptz,
              check ((address is null) <> (domain is null)),
              check (subject is null or address is not null)
            );
            create unique index if not exists {{StaffTable}}_live_address on {{schema}}.{{StaffTable}} (address) where revoked_at is null and address is not null;
            create unique index if not exists {{StaffTable}}_live_domain on {{schema}}.{{StaffTable}} (domain) where revoked_at is null and domain is not null;
            create index if not exists {{StaffTable}}_subject on {{schema}}.{{StaffTable}} (subject) where subject is not null;
            create table if not exists {{schema}}.{{StaffLinkTable}} (
              staff uuid not null references {{schema}}.{{StaffTable}} (id),
              subject text not null check (subject <> ''),
              linked_at timestamptz not null default now(),
              primary key (staff, subject)
            );
            create index if not exists {{StaffLinkTable}}_subject on {{schema}}.{{StaffLinkTable}} (subject);
            revoke all on table {{schema}}.{{StaffTable}} from public;
            revoke all on table {{schema}}.{{StaffLinkTable}} from public;
            -- Staff are the platform's: a tenant's operation, or a read for a grant, reaches none.
            create or replace function {{schema}}.levee_staff_platform(p_write boolean) returns text language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_subject text := coalesce(current_setting('levee.subject', true), '');
              begin
                if not {{schema}}.levee_platform() or v_subject = '' then
                  raise exception 'Staff are granted, revoked and listed by the platform' using errcode = '42501';
                end if;
                if p_write and current_setting('transaction_read_only') = 'on' then
                  raise exception 'Staff are granted and revoked in a write' using errcode = '25006';
                end if;
                return v_subject;
              end $$;
            create or replace function {{schema}}.levee_staff_subjects(p_id uuid, p_subject text) returns text[] language sql stable
              set search_path = {{schema}}, pg_temp
              as $$ select case when p_subject is not null then array[p_subject]
                         else coalesce((select array_agg(l.subject order by l.linked_at, l.subject) from {{schema}}.{{StaffLinkTable}} l where l.staff = p_id), '{}') end $$;
            -- A grant of p_address (canonical) or p_domain (upper-cased): the live one already there for it, else a new one as p_id.
            create or replace function {{schema}}.levee_staff_grant(p_id uuid, p_address text, p_domain text)
              returns table (id uuid, granted_by text, granted_at timestamptz, subjects text[]) language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              #variable_conflict use_column
              declare v_subject text := {{schema}}.levee_staff_platform(true);
              begin
                insert into {{schema}}.{{StaffTable}} (id, address, domain, granted_by) values (p_id, p_address, p_domain, v_subject)
                  on conflict do nothing;
                return query select s.id, s.granted_by, s.granted_at, {{schema}}.levee_staff_subjects(s.id, s.subject) from {{schema}}.{{StaffTable}} s
                  where s.revoked_at is null and (s.address = p_address or s.domain = p_domain);
              end $$;
            -- A live grant revoked, its row locked against a match in flight: false when there's none live by that id.
            create or replace function {{schema}}.levee_staff_revoke(p_id uuid) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_staff_platform(true);
                update {{schema}}.{{StaffTable}} s set revoked_at = now() where s.id = p_id and s.revoked_at is null;
                return found;
              end $$;
            -- As levee_staff_revoke, never waiting: null, nothing revoked, where a call in flight holds the grant (3).
            create or replace function {{schema}}.levee_staff_revoke_now(p_id uuid) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_staff_platform(true);
                begin
                  perform 1 from {{schema}}.{{StaffTable}} s where s.id = p_id and s.revoked_at is null for update nowait;
                exception when lock_not_available then
                  return null;
                end;
                update {{schema}}.{{StaffTable}} s set revoked_at = now() where s.id = p_id and s.revoked_at is null;
                return found;
              end $$;
            create or replace function {{schema}}.levee_staff_list()
              returns table (id uuid, address text, domain text, granted_by text, granted_at timestamptz, revoked_at timestamptz, subjects text[])
              language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              #variable_conflict use_column
              begin
                perform {{schema}}.levee_staff_platform(false);
                return query select s.id, s.address, s.domain, s.granted_by, s.granted_at, s.revoked_at, {{schema}}.levee_staff_subjects(s.id, s.subject)
                  from {{schema}}.{{StaffTable}} s order by s.granted_at, s.id;
              end $$;
            -- Whether the transaction is Levee's own staff unit: the platform's, as the system subject that matches staff.
            create or replace function {{schema}}.levee_staff_reader() returns boolean language sql stable
              set search_path = {{schema}}, pg_temp
              as $$ select {{schema}}.levee_platform() and coalesce(current_setting('levee.system', true), '') = 'on'
                      and coalesce(current_setting('levee.subject', true), '') = '{{StaffText.Matcher}}' $$;
            -- Every live grant the sign-in matches recorded first, whatever else p_subject holds: each address grant to one of
            -- p_addresses (canonical) no one has taken, taken now, and each grant of an email's domain, linked now. Then the
            -- oldest live grant that matched them, null when none, locked as it's read, so a revocation commits before or
            -- after, never between.
            create or replace function {{schema}}.levee_staff_match(p_subject text, p_addresses text[]) returns uuid
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_id uuid;
              begin
                if not {{schema}}.levee_staff_reader() or coalesce(p_subject, '') = '' then
                  raise exception 'Staff are matched by Levee''s staff unit' using errcode = '42501';
                end if;
                update {{schema}}.{{StaffTable}} s set subject = p_subject
                  where s.revoked_at is null and s.subject is null and s.address = any (coalesce(p_addresses, '{}'));
                insert into {{schema}}.{{StaffLinkTable}} (staff, subject)
                  select s.id, p_subject from {{schema}}.{{StaffTable}} s
                    where s.revoked_at is null
                      -- The mailbox's host is after its last @: a quoted local part may hold one too.
                      and s.domain = any (array(select substring(a from '@([^@]+)$') from unnest(coalesce(p_addresses, '{}')) a where position('@' in a) > 0))
                  on conflict do nothing;
                select s.id into v_id from {{schema}}.{{StaffTable}} s
                  where s.revoked_at is null
                    and (s.subject = p_subject or exists (select from {{schema}}.{{StaffLinkTable}} l where l.staff = s.id and l.subject = p_subject))
                  order by s.granted_at, s.id limit 1 for share;
                return v_id;
              end $$;
            -- Whether grant p_id is live and matched p_subject: what a staff token is held to as it's used.
            create or replace function {{schema}}.levee_staff_live(p_id uuid, p_subject text) returns boolean language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select {{schema}}.levee_staff_reader() and exists (select from {{schema}}.{{StaffTable}} s
                      where s.id = p_id and s.revoked_at is null
                        and (s.subject = p_subject or exists (select from {{schema}}.{{StaffLinkTable}} l where l.staff = s.id and l.subject = p_subject))) $$;
            revoke all on function {{schema}}.levee_staff_platform(boolean) from public;
            revoke all on function {{schema}}.levee_staff_reader() from public;
            revoke all on function {{schema}}.levee_staff_subjects(uuid, text) from public;
            revoke all on function {{schema}}.levee_staff_grant(uuid, text, text) from public;
            revoke all on function {{schema}}.levee_staff_revoke(uuid) from public;
            revoke all on function {{schema}}.levee_staff_revoke_now(uuid) from public;
            revoke all on function {{schema}}.levee_staff_list() from public;
            revoke all on function {{schema}}.levee_staff_match(text, text[]) from public;
            revoke all on function {{schema}}.levee_staff_live(uuid, text) from public;
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", StaffFunctions(schema))}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;
}
