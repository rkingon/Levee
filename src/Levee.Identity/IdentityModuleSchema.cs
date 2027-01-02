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

    /// <summary>
    /// The module's schema's version: raised whenever its install makes something an earlier one didn't. 4 asks whether a grant
    /// would match an address without matching it (<c>levee_staff_admits</c>); 5 ends a person's account
    /// (<c>levee_identity_account_end</c>), and matches no staff to one ended.
    /// </summary>
    public const int Version = 5;

    /// <summary>The platform's grants of staff standing (<see cref="IStaff"/>), each an address or a domain.</summary>
    internal const string StaffTable = "levee_staff";

    /// <summary>The people a domain's grant matched, one row each.</summary>
    internal const string StaffLinkTable = "levee_staff_link";

    /// <summary>The destructive calls staff's callers asked for, each waiting for their approval, approved, then spent once (2).</summary>
    internal const string ApprovalTable = "levee_staff_approval";

    /// <summary>How long a call asked for waits for its approval, and an approval for the call it approves.</summary>
    internal static readonly TimeSpan ApprovalLifetime = TimeSpan.FromMinutes(15);

    /// <summary>The connections staff made through a client, each as it was granted, and whether it's ended (3).</summary>
    internal const string ConnectionTable = "levee_staff_connection";

    /// <summary>The store's table each account ended is kept in, written by <see cref="EndFunction"/> alone in the app's transaction.</summary>
    internal const string EndingsTable = IdentitySchema.Name + ".levee_account_endings";

    /// <summary>The store's table of the provider's fresh proofs that it reaches the store the app's transaction does.</summary>
    internal const string ProofsTable = IdentitySchema.Name + ".levee_store_proofs";

    /// <summary>How long a proof the provider wrote is good for: it's made for the one ending that spends it at once.</summary>
    internal static readonly TimeSpan ProofLifetime = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How long an ending or its finisher polls for the subject's turn (<c>levee_account:</c>) before giving up: each takes it
    /// exclusively and never queues for it, so a shared taker beside a holder is never held up behind one waiting.
    /// </summary>
    internal static readonly TimeSpan SubjectTurnWait = TimeSpan.FromSeconds(10);

    /// <summary>The SQLSTATE an ending refuses with, changing nothing: the store isn't the provider's, is older, or holds no such account.</summary>
    internal const string EndRefused = "55000";

    /// <summary>Which refusal an ending's <see cref="EndRefused"/> is, as its HINT names it, so each is told its own fix.</summary>
    internal static class EndHint
    {
        public const string StoreOlder = "store-older";

        public const string Unproved = "unproved";

        public const string NoAccount = "no-account";
    }

    internal static string EndFunction(string schema) => $"{schema}.levee_identity_account_end(text, uuid)";

    public override string Install(string schema) => Staff(schema) + Approvals(schema) + Connections(schema) + Endings(schema);

    public override IReadOnlyList<ModuleFunction> Functions(string schema) =>
        [.. StaffFunctions(schema).Concat(ApprovalFunctions(schema)).Concat(ConnectionFunctions(schema)).Append(EndFunction(schema))
            .Select(f => new ModuleFunction(ModuleRole.Runtime, f))];

    /// <summary>
    /// A person's account ended in the app's transaction, by the person's own call (5): recorded in the identity provider's store,
    /// which every entry point reads from the commit on, and their standing as staff ended with it. Only where the provider's
    /// proof, a nonce it wrote on its own connection moments before, is found in the store this transaction reaches, spent as
    /// it's found: a store of the same names elsewhere, or a copy of this one, holds none, and the ending refuses, changing
    /// nothing. Its body names the store's tables, which Identity's migrations make after this module installs, so it reads them
    /// only as it runs.
    /// </summary>
    private static string Endings(string schema) => $$"""
            create or replace function {{schema}}.levee_identity_account_end(p_subject text, p_proof uuid) returns void
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_until timestamptz;
              declare v_wait double precision := 0.005;
              begin
                if coalesce(p_subject, '') = '' or coalesce(current_setting('levee.subject', true), '') is distinct from p_subject
                   or {{schema}}.levee_platform() or coalesce(current_setting('levee.system', true), '') = 'on'
                   or coalesce(current_setting('levee.guest', true), '') <> '' or coalesce(current_setting('levee.caller_scope', true), '') <> ''
                   or coalesce(current_setting('levee.caller_holder', true), '') <> '' then
                  raise exception 'An account is ended by its person''s own call' using errcode = '42501';
                end if;
                if current_setting('transaction_read_only') = 'on' then
                  raise exception 'An account is ended in a write' using errcode = '25006';
                end if;
                -- The subject's turn, polled and never queued (staff's match waiting on it finds the ending).
                v_until := clock_timestamp() + interval '{{(int)SubjectTurnWait.TotalSeconds}} seconds';
                while not pg_try_advisory_xact_lock(hashtextextended('levee_account:' || p_subject, 0)) loop
                  if clock_timestamp() >= v_until then
                    raise exception 'The account %''s turn was held past its ending''s wait', p_subject using errcode = '55P03';
                  end if;
                  perform pg_sleep(v_wait);
                  v_wait := least(v_wait * 2, 0.1);
                end loop;
                if to_regclass('{{ProofsTable}}') is null or to_regclass('{{EndingsTable}}') is null then
                  raise exception 'The identity provider''s store is older than this release: it keeps no account''s ending' using errcode = '{{EndRefused}}', hint = '{{EndHint.StoreOlder}}';
                end if;
                delete from {{ProofsTable}} p where p.nonce = p_proof and p.subject = p_subject
                  and p.made_at > clock_timestamp() - interval '{{(int)ProofLifetime.TotalMinutes}} minutes';
                if not found then
                  raise exception 'The identity provider''s proof isn''t in the store this transaction reaches' using errcode = '{{EndRefused}}', hint = '{{EndHint.Unproved}}';
                end if;
                if exists (select from {{EndingsTable}} e where e.subject = p_subject) then
                  return;
                end if;
                -- Kept with the ending, in the forms codes and challenges are stored under, so its finisher erases them even once
                -- the account's row is gone.
                insert into {{EndingsTable}} (subject, ended_at, addresses)
                  select u."Id", clock_timestamp(), array_remove(array[case when u."EmailConfirmed" then lower(u."Email") end,
                    case when u."PhoneNumberConfirmed" then u."PhoneNumber" end, 'account:' || u."Id"], null)
                  from identity."AspNetUsers" u where u."Id" = p_subject;
                if not found then
                  raise exception 'No account is %', p_subject using errcode = '{{EndRefused}}', hint = '{{EndHint.NoAccount}}';
                end if;
                -- Their connections ended first, as every revocation ends one before its authorization, and in the order a spend
                -- takes its locks: the connection, then the grant.
                update {{schema}}.{{ConnectionTable}} c set revoked_at = now() where c.subject = p_subject and c.revoked_at is null;
                -- A domain's grant they're linked to, locked as a revocation locks it: a call spending under it commits first.
                perform 1 from {{schema}}.{{StaffTable}} s
                  where exists (select from {{schema}}.{{StaffLinkTable}} l where l.staff = s.id and l.subject = p_subject) for update of s;
                -- Revoked, not unbound: unbound, the next account at the address would claim it.
                update {{schema}}.{{StaffTable}} s set revoked_at = now() where s.subject = p_subject and s.revoked_at is null;
                delete from {{schema}}.{{StaffLinkTable}} l where l.subject = p_subject;
              end $$;
            revoke all on function {{EndFunction(schema)}} from public;
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{EndFunction(schema)}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>The functions the runtime role keeps, holds and ends a staff connection through.</summary>
    internal static string[] ConnectionFunctions(string schema) =>
    [
        $"{schema}.levee_staff_connection_keep(text, text, text, uuid, text, timestamptz, timestamptz, bigint, boolean)",
        $"{schema}.levee_staff_connection_hold(text, text)", $"{schema}.levee_staff_connection_end(text)",
        $"{schema}.levee_staff_connection_live(text, text, uuid)", $"{schema}.levee_staff_connection_end_client(text)",
    ];

    /// <summary>
    /// A staff connection's standing where its calls hold it (3): the terms its consent was granted under, kept by Levee's staff
    /// unit as the consent is made, and ended, by every revocation Levee makes of the consent, before the identity provider's
    /// authorization is. A call spending under the connection holds its row, and its grant's, for share in its own transaction to
    /// its commit, so a revocation commits before the call reads it, or after the call's write, and Postgres sees every wait
    /// between them. A consent with no row stands for nothing here.
    /// </summary>
    private static string Connections(string schema) => $$"""
            -- A row ended before it was kept (its consent revoked as it was made) keeps nothing but its end, so it's never kept after.
            create table if not exists {{schema}}.{{ConnectionTable}} (
              consent text primary key check (consent <> ''),
              subject text check (subject <> ''),
              client text check (client <> ''),
              grant_id uuid,
              resource text check (resource <> ''),
              signed_in timestamptz,
              deadline timestamptz,
              duration_seconds bigint check (duration_seconds > 0),
              refreshes boolean,
              made_at timestamptz not null default now(),
              revoked_at timestamptz,
              check (revoked_at is not null or num_nulls(subject, client, grant_id, resource, signed_in, deadline, duration_seconds, refreshes) = 0)
            );
            revoke all on table {{schema}}.{{ConnectionTable}} from public;
            create or replace function {{schema}}.levee_staff_connection_keep(p_consent text, p_subject text, p_client text, p_grant uuid, p_resource text,
              p_signed_in timestamptz, p_deadline timestamptz, p_duration bigint, p_refreshes boolean) returns void
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if not {{schema}}.levee_staff_reader() then
                  raise exception 'A staff connection is kept by Levee''s staff unit' using errcode = '42501';
                end if;
                if {{schema}}.levee_identity_account_ended(p_subject) then
                  return;
                end if;
                insert into {{schema}}.{{ConnectionTable}} (consent, subject, client, grant_id, resource, signed_in, deadline, duration_seconds, refreshes)
                  values (p_consent, p_subject, p_client, p_grant, p_resource, p_signed_in, p_deadline, p_duration, p_refreshes)
                  on conflict (consent) do nothing;
              end $$;
            -- The connection p_consent of p_subject's, and the grant it was made under, held for share to the transaction's end;
            -- nothing where either has ended. By the staff member's own call, or Levee's staff unit keeping one of its calls.
            create or replace function {{schema}}.levee_staff_connection_hold(p_consent text, p_subject text)
              returns table (client text, grant_id uuid, resource text, signed_in timestamptz, deadline timestamptz, duration_seconds bigint, refreshes boolean)
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              #variable_conflict use_column
              declare v {{schema}}.{{ConnectionTable}};
              begin
                if coalesce(current_setting('levee.subject', true), '') is distinct from p_subject and not {{schema}}.levee_staff_reader() then
                  raise exception 'A staff connection is held by its staff member''s own call' using errcode = '42501';
                end if;
                select * into v from {{schema}}.{{ConnectionTable}} c where c.consent = p_consent and c.subject = p_subject and c.revoked_at is null for share;
                if not found or not {{schema}}.levee_staff_held(v.grant_id, p_subject) then
                  return;
                end if;
                return query select v.client, v.grant_id, v.resource, v.signed_in, v.deadline, v.duration_seconds, v.refreshes;
              end $$;
            -- Ended by Levee's staff unit, committed before the authorization is revoked: waits for each call holding it to end.
            create or replace function {{schema}}.levee_staff_connection_end(p_consent text) returns boolean
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if not {{schema}}.levee_staff_reader() then
                  raise exception 'A staff connection is ended by Levee''s staff unit' using errcode = '42501';
                end if;
                -- Its key taken whether or not it's kept yet: one being kept is waited for, and one kept later finds it ended.
                insert into {{schema}}.{{ConnectionTable}} as c (consent, revoked_at) values (p_consent, now())
                  on conflict (consent) do update set revoked_at = now() where c.revoked_at is null;
                return found;
              end $$;
            -- Every connection made through client p_client ended, by Levee's staff unit, as the client is forgotten.
            create or replace function {{schema}}.levee_staff_connection_end_client(p_client text) returns integer
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_ended integer;
              begin
                if not {{schema}}.levee_staff_reader() then
                  raise exception 'A staff connection is ended by Levee''s staff unit' using errcode = '42501';
                end if;
                update {{schema}}.{{ConnectionTable}} c set revoked_at = now() where c.client = p_client and c.revoked_at is null;
                get diagnostics v_ended = row_count;
                return v_ended;
              end $$;
            -- Whether p_subject's connection p_consent, made under grant p_grant, still stands, that grant live: as each of its
            -- tokens is used.
            create or replace function {{schema}}.levee_staff_connection_live(p_consent text, p_subject text, p_grant uuid) returns boolean
              language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select {{schema}}.levee_staff_reader()
                      and exists (select from {{schema}}.{{ConnectionTable}} c where c.consent = p_consent and c.subject = p_subject and c.grant_id = p_grant
                        and c.revoked_at is null)
                      and {{schema}}.levee_staff_live(p_grant, p_subject) $$;
            {{string.Join("\n", ConnectionFunctions(schema).Select(f => $"revoke all on function {f} from public;"))}}
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", ConnectionFunctions(schema))}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>The functions the runtime role asks for, approves and spends approvals through.</summary>
    internal static string[] ApprovalFunctions(string schema) =>
    [
        $"{schema}.levee_staff_approval_ask(uuid, text, text, text, uuid, text, text, text, jsonb)", $"{schema}.levee_staff_approval_pending(text)",
        $"{schema}.levee_staff_approval_approve(uuid, text)", $"{schema}.levee_staff_approval_spend(text, text, text, uuid, text, text, text, jsonb)",
        $"{schema}.levee_staff_hold(uuid, text)", $"{schema}.levee_staff_approval_held(text)",
        $"{schema}.levee_staff_approval_keep(uuid, text, text, text, uuid, text, text, text, jsonb)",
        $"{schema}.levee_staff_approval_take(text, text, text, uuid, text, text, text, jsonb)",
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
                perform pg_advisory_xact_lock(hashtextextended('levee_staff_approval:' || p_subject || ':' || p_operation || ':' || p_hash, 0));
                delete from {{schema}}.{{ApprovalTable}} a where a.asked_at < now() - interval '1 day';
                select a.id into v_id from {{schema}}.{{ApprovalTable}} a
                  where a.subject = p_subject and a.client is not distinct from p_client and a.consent is not distinct from p_consent
                    and a.grant_id is not distinct from p_grant and a.operation = p_operation and a.scope = p_scope and a.hash = p_hash and a.input = p_input
                    and a.approved_at is null and a.spent_at is null and a.asked_at > now() - interval '{{(int)ApprovalLifetime.TotalMinutes}} minutes'
                  order by a.asked_at desc limit 1;
                if v_id is null then
                  insert into {{schema}}.{{ApprovalTable}} (id, subject, client, consent, grant_id, operation, scope, hash, input)
                    values (p_id, p_subject, p_client, p_consent, p_grant, p_operation, p_scope, p_hash, p_input);
                  v_id := p_id;
                end if;
                return v_id;
              end $$;
            -- As levee_staff_approval_ask (0.18.0's, kept for its Hosts), its lifetimes by the clock as it runs, never as its
            -- transaction began, and its sweep never waiting on another's (3).
            create or replace function {{schema}}.levee_staff_approval_keep(p_id uuid, p_subject text, p_client text, p_consent text, p_grant uuid,
              p_operation text, p_scope text, p_hash text, p_input jsonb) returns uuid language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_id uuid;
              begin
                if not {{schema}}.levee_staff_reader() then
                  raise exception 'Approvals are asked for by Levee''s staff unit' using errcode = '42501';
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
            -- the transaction's write, never between.
            create or replace function {{schema}}.levee_staff_held(p_grant uuid, p_subject text) returns boolean
              language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform 1 from {{schema}}.{{StaffTable}} s where s.revoked_at is null and (p_grant is null or s.id = p_grant)
                  and (s.subject = p_subject or exists (select from {{schema}}.{{StaffLinkTable}} l where l.staff = s.id and l.subject = p_subject))
                  for share of s;
                if not found then
                  return false;
                end if;
                -- Read again once held, in a statement of its own: a link an account's ending removed while this waited on the
                -- grant's lock isn't seen by the statement that waited (5).
                return exists (select from {{schema}}.{{StaffTable}} s where s.revoked_at is null and (p_grant is null or s.id = p_grant)
                  and (s.subject = p_subject or exists (select from {{schema}}.{{StaffLinkTable}} l where l.staff = s.id and l.subject = p_subject)));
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
                -- The oldest, as a sign-in matches: the rest are theirs to revoke meanwhile.
                perform 1 from {{schema}}.{{StaffTable}} s where s.revoked_at is null
                  and (s.subject = p_subject or exists (select from {{schema}}.{{StaffLinkTable}} l where l.staff = s.id and l.subject = p_subject))
                  order by s.granted_at, s.id limit 1 for share of s;
                if not found then
                  return false;
                end if;
                -- Read again once held, as levee_staff_held is (5).
                return exists (select from {{schema}}.{{StaffTable}} s where s.revoked_at is null
                  and (s.subject = p_subject or exists (select from {{schema}}.{{StaffLinkTable}} l where l.staff = s.id and l.subject = p_subject)));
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
            -- As levee_staff_approval_spend (0.18.0's, kept for its Hosts), its lifetime read again as it's spent (3).
            create or replace function {{schema}}.levee_staff_approval_take(p_subject text, p_client text, p_consent text, p_grant uuid,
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
                -- Its lifetime read again as it's spent: the update may have waited past it.
                update {{schema}}.{{ApprovalTable}} a set spent_at = clock_timestamp()
                  where a.id = v_id and a.asked_at > clock_timestamp() - interval '{{(int)ApprovalLifetime.TotalMinutes}} minutes';
                return found;
              end $$;
            revoke all on function {{schema}}.levee_staff_approval_ask(uuid, text, text, text, uuid, text, text, text, jsonb) from public;
            revoke all on function {{schema}}.levee_staff_approval_pending(text) from public;
            revoke all on function {{schema}}.levee_staff_approval_approve(uuid, text) from public;
            revoke all on function {{schema}}.levee_staff_approval_spend(text, text, text, uuid, text, text, text, jsonb) from public;
            revoke all on function {{schema}}.levee_staff_hold(uuid, text) from public;
            revoke all on function {{schema}}.levee_staff_held(uuid, text) from public;
            revoke all on function {{schema}}.levee_staff_approval_held(text) from public;
            revoke all on function {{schema}}.levee_staff_approval_keep(uuid, text, text, text, uuid, text, text, text, jsonb) from public;
            revoke all on function {{schema}}.levee_staff_approval_take(text, text, text, uuid, text, text, text, jsonb) from public;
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
        $"{schema}.levee_staff_match(text, text[])", $"{schema}.levee_staff_admits(text[])", $"{schema}.levee_staff_live(uuid, text)",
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
            -- Whether p_subject's account has ended, read holding the subject's turn shared, so one waiting on the ending finds
            -- it (5). No store yet (its migrations come after this module's install), none has.
            create or replace function {{schema}}.levee_identity_account_ended(p_subject text) returns boolean language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform pg_advisory_xact_lock_shared(hashtextextended('levee_account:' || p_subject, 0));
                if to_regclass('{{EndingsTable}}') is null then
                  return false;
                end if;
                return exists (select from {{EndingsTable}} e where e.subject = p_subject);
              end $$;
            revoke all on function {{schema}}.levee_identity_account_ended(text) from public;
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
                if {{schema}}.levee_identity_account_ended(p_subject) then
                  return null;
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
            -- Whether levee_staff_match would match one of p_addresses (canonical) to a live grant, matching nothing: an address
            -- grant no one has taken, or a grant of an email's domain. What invite-only admits a new account by (4).
            create or replace function {{schema}}.levee_staff_admits(p_addresses text[]) returns boolean
              language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if not {{schema}}.levee_staff_reader() then
                  raise exception 'Staff are matched by Levee''s staff unit' using errcode = '42501';
                end if;
                return exists (select from {{schema}}.{{StaffTable}} s
                  where s.revoked_at is null
                    and (s.subject is null and s.address = any (coalesce(p_addresses, '{}'))
                      or s.domain = any (array(select substring(a from '@([^@]+)$') from unnest(coalesce(p_addresses, '{}')) a where position('@' in a) > 0))));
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
            revoke all on function {{schema}}.levee_staff_admits(text[]) from public;
            revoke all on function {{schema}}.levee_staff_live(uuid, text) from public;
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", StaffFunctions(schema))}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;
}
