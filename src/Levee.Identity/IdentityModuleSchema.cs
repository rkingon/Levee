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
    public const int Version = 1;

    /// <summary>The platform's grants of staff standing (<see cref="IStaff"/>), each an address or a domain.</summary>
    internal const string StaffTable = "levee_staff";

    /// <summary>The people a domain's grant matched, one row each.</summary>
    internal const string StaffLinkTable = "levee_staff_link";

    public override string Install(string schema) => Staff(schema);

    public override IReadOnlyList<ModuleFunction> Functions(string schema) => [.. StaffFunctions(schema).Select(f => new ModuleFunction(ModuleRole.Runtime, f))];

    /// <summary>The functions the runtime role reaches staff through.</summary>
    internal static string[] StaffFunctions(string schema) =>
    [
        $"{schema}.levee_staff_grant(uuid, text, text)", $"{schema}.levee_staff_revoke(uuid)", $"{schema}.levee_staff_list()",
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
