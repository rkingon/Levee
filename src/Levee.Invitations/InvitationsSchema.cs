using Levee.EntityFrameworkCore;

namespace Levee.Invitations;

/// <summary>
/// Invitations' part of the app's database: a partition's (0.8.0) and a parent's (0.10.0), each table owner-private and reached
/// by the runtime role through these functions alone, and an invitation's acceptance by the invitee's joining write, after the
/// partition's or the parent's turn, on core's joining setting (<c>levee.joining = 'invited'</c>). The tables, names and columns
/// are those Levee's core made before invitations were a module of their own, so an installation's rows are taken over as they are.
/// </summary>
internal sealed class InvitationsSchema : ModuleSchema
{
    /// <summary>
    /// The schema's version: 2 reads what's pending to a person through one function of a fixed shape; 3 lists the parents with a
    /// pending invitation to the platform's directory; 4 ends a parent's pending invitations as it's ended; 5 tells an accepting
    /// write that names its invitation the address it's for, where that's another account's; 6 holds a set of roles an
    /// invitation, a tenant's by id beside the declared ones, and an acceptance grants every pending invitation's to the person's
    /// addresses together; 7 ends a partition's pending invitations as it's ended, and holds every invitation to it, and its
    /// acceptance, to its partition's fence.
    /// </summary>
    public const int Version = 7;

    /// <summary>Invitations to each partition, by address.</summary>
    public const string Table = "levee_invitation";

    /// <summary>Invitations to each parent, by address, apart from a partition's so no function an earlier Host calls sees them.</summary>
    public const string ParentTable = "levee_parent_invitation";

    /// <summary>What raises an accepting write no pending invitation names, classified as <see cref="LeveeErrors.Uninvited"/>.</summary>
    public const string UninvitedState = "LV003";

    /// <summary>How long an invitation is kept once it has ended or expired, before a sweep removes it, address and all.</summary>
    public const string Kept = "30 days";

    public override string Install(string schema) => Partitions(schema) + "\n" + Parents(schema) + "\n" + Standing(schema);

    public override IReadOnlyList<ModuleFunction> Functions(string schema) => [.. Runtime(schema).Select(f => new ModuleFunction(ModuleRole.Runtime, f))];

    public override IReadOnlyDictionary<string, Error> States { get; } = new Dictionary<string, Error>(StringComparer.Ordinal)
    {
        [UninvitedState] = Error.Forbidden(LeveeErrors.Uninvited, "No pending invitation here names one of the caller's verified addresses."),
    };

    /// <summary>What a listing of invitations answers after its roles, as Postgres prints a function's result.</summary>
    private const string Listed = "invited_by text, invited_at timestamp with time zone, expires_at timestamp with time zone, state text, ended_at timestamp with time zone";

    /// <summary>The functions the runtime role reaches invitations, and accepts one, through.</summary>
    internal static string[] Runtime(string schema) =>
    [
        $"{schema}.levee_invitation_accept(text[], text[], text)", $"{schema}.levee_invitation_addressed(uuid, text[])", $"{schema}.levee_invitation_slot(text)",
        $"{schema}.levee_invitation_invite(uuid, text, text, text[], uuid[], timestamptz)", $"{schema}.levee_invitation_revoke(uuid)",
        $"{schema}.levee_invitation_list()", $"{schema}.levee_invitation_mine(text[])", $"{schema}.levee_invitation_decline(uuid, text[])",
        $"{schema}.levee_parent_invitation_slot(text)", $"{schema}.levee_parent_invitation_invite(uuid, text, text, text[], uuid[], timestamptz)",
        $"{schema}.levee_parent_invitation_revoke(uuid)", $"{schema}.levee_parent_invitation_list()",
        $"{schema}.levee_parent_invitation_accept(text, text[], text[], text)", $"{schema}.levee_parent_invitation_mine(text[])",
        $"{schema}.levee_parent_invitation_decline(uuid, text[])",
        $"{schema}.levee_invitation_standing(text[])",
        .. NamedParent(schema),
        .. Directory(schema),
    ];

    /// <summary>The functions the platform's directory lists the parents with a pending invitation through (version 3).</summary>
    internal static string[] Directory(string schema) => LeveeSchema.InvitationDirectoryFunctions(schema);

    /// <summary>The functions the runtime role reaches a parent's invitations through, named by the platform (0.12.0).</summary>
    internal static string[] NamedParent(string schema) =>
    [
        $"{schema}.levee_parent_invitation_admin_slot(text, text)", $"{schema}.levee_parent_invitation_admin_invite(text, uuid, text, text, text[], uuid[], timestamptz)",
        $"{schema}.levee_parent_invitation_admin_revoke(text, uuid)", $"{schema}.levee_parent_invitation_admin_list(text)",
    ];

    /// <summary>A partition's invitations, its acceptance, a person's own, and the sweep.</summary>
    private static string Partitions(string schema) => $$"""
            create table if not exists {{schema}}.{{Table}} (
              id uuid primary key,
              partition text not null check (partition <> ''),
              address text not null check (address <> ''),
              canonical text not null check (canonical <> ''),
              declared_roles text[] not null,
              tenant_roles uuid[] not null default '{}',
              invited_by text not null check (invited_by <> ''),
              invited_at timestamptz not null default now(),
              expires_at timestamptz not null,
              state text not null default 'pending' check (state in ('pending', 'accepted', 'declined', 'revoked')),
              ended_at timestamptz,
              ended_by text,
              constraint {{Table}}_roles check ({{LeveeSchema.RolesHeld}})
            );
            {{LeveeSchema.TenantRolesColumn($"{schema}.{Table}")}}
            {{LeveeSchema.RolesFromRole($"{schema}.{Table}", $"{Table}_roles")}}
            -- Version 6's shapes, a set of roles where one was: each dropped while it's still the one before.
            {{LeveeSchema.DroppedWhile($"{schema}.levee_invitation_accept(text[], text[], text)", "TABLE(o_role text, o_joined boolean)")}}
            {{LeveeSchema.DroppedWhile($"{schema}.levee_invitation_list()", $"TABLE(id uuid, address text, role text, {Listed})")}}
            {{LeveeSchema.DroppedWhile($"{schema}.levee_invitation_mine(text[])", "TABLE(id uuid, partition text, role text, expires_at timestamp with time zone)")}}
            drop function if exists {{schema}}.levee_invitation_invite(uuid, text, text, text, timestamptz);
            create unique index if not exists {{Table}}_pending on {{schema}}.{{Table}} (partition, canonical) where state = 'pending';
            create index if not exists {{Table}}_canonical on {{schema}}.{{Table}} (canonical) where state = 'pending';
            create index if not exists {{Table}}_ended on {{schema}}.{{Table}} ((coalesce(ended_at, expires_at)));
            revoke all on table {{schema}}.{{Table}} from public;
            -- The caller a member of the transaction's partition by every pending invitation to one of p_addresses (canonical), after
            -- the partition's turn: the declared roles (of p_declared) and the tenant's roles they name together, refused where none
            -- does, where one names a tenant's role that grants here no longer (its partition left that parent), and where it would
            -- leave the partition with no p_top. The invitations are claimed once, so the ones granted are the ones accepted: one
            -- committed after the claim stays pending, and a refusal leaves each pending. A member already (pinned, or made one
            -- while it waited) keeps their roles, and the invitations to them are accepted.
            create or replace function {{schema}}.levee_invitation_accept(p_addresses text[], p_declared text[], p_top text)
              returns table (o_roles text[], o_joined boolean) language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text := {{schema}}.levee_membership_joining('invited');
              declare v_subject text := current_setting('levee.subject', true);
              -- Pinned by their own row: roles their parent's membership alone gives hold no row of the partition's.
              declare v_pinned boolean := coalesce(current_setting('levee.member', true), '') = '{{LeveeSchema.PinnedMember}}' || v_partition
                and coalesce(current_setting('levee.member_inherited', true), '') <> 'on';
              declare v_at timestamptz;
              declare v_roles text[];
              declare v_tenant uuid[];
              declare v_claimed uuid[];
              begin
                if coalesce(p_top, '') = '' or p_declared is null then
                  raise exception 'A partition is joined holding declared roles' using errcode = '22023';
                end if;
                {{LeveeSchema.PartitionFenced(schema, "v_partition")}}
                -- A member pinned as the unit of work opened holds their row for share: taking the turn after it could wait on a
                -- revoke that holds the turn and waits for that row.
                if not v_pinned then
                  perform {{schema}}.levee_membership_turn(v_partition);
                end if;
                select m.declared_roles into v_roles from {{schema}}.{{LeveeSchema.MembershipTable}} m where m.partition = v_partition and m.subject = v_subject for share;
                -- Expiry read by the clock once the turn and each row's lock are had: one that lapsed while this waited stays pending.
                select coalesce(array_agg(c.id), '{}') into v_claimed from (
                  select i.id from {{schema}}.{{Table}} i
                    where i.partition = v_partition and i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending' and i.expires_at > clock_timestamp()
                    for update) c;
                v_at := clock_timestamp();
                v_tenant := array(select distinct t from {{schema}}.{{Table}} i cross join lateral unnest(i.tenant_roles) t where i.id = any (v_claimed) order by t);
                if not {{schema}}.levee_tenant_roles_hold(v_partition, null, v_tenant) then
                  raise exception 'An invitation to the partition % names a role that grants there no longer', v_partition using errcode = '{{LeveeSchema.RoleUnknownState}}';
                end if;
                if v_roles is null then
                  v_roles := array(select distinct r from {{schema}}.{{Table}} i cross join lateral unnest(i.declared_roles) r
                    where i.id = any (v_claimed) and r = any (p_declared) order by r);
                  if cardinality(v_roles) + cardinality(v_tenant) = 0 then
                    raise exception 'No invitation to the partition % names the caller', v_partition using errcode = '{{UninvitedState}}';
                  end if;
                  insert into {{schema}}.{{LeveeSchema.MembershipTable}} (partition, subject, declared_roles, tenant_roles) values (v_partition, v_subject, v_roles, v_tenant);
                  if not {{schema}}.levee_membership_top_held(v_partition, p_top) then
                    raise exception 'The partition would have no %', p_top using errcode = '{{LeveeSchema.LastOwnerState}}';
                  end if;
                  o_joined := true;
                else
                  o_joined := false;
                end if;
                update {{schema}}.{{Table}} i set state = 'accepted', ended_at = v_at, ended_by = v_subject where i.id = any (v_claimed);
                perform set_config('levee.member', '{{LeveeSchema.PinnedMember}}' || v_partition, true);
                return query select v_roles, o_joined;
              end $$;
            -- The address the joining partition's pending invitation p_id is to, where it's none of p_addresses (the person's
            -- verified ones, canonical): an accepting write that named it is told it's another account's. Null for any other.
            create or replace function {{schema}}.levee_invitation_addressed(p_id uuid, p_addresses text[]) returns text language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text := {{schema}}.levee_membership_joining('invited');
              begin
                return (select i.address from {{schema}}.{{Table}} i
                  where i.id = p_id and i.partition = v_partition and i.state = 'pending' and i.expires_at > clock_timestamp()
                    and not (i.canonical = any (coalesce(p_addresses, '{}'))));
              end $$;
            -- Who may change a partition's invitations: a write in that partition, never the platform's across every scope.
            create or replace function {{schema}}.levee_invitation_partition(p_write boolean) returns text language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if {{schema}}.levee_platform() or {{schema}}.levee_scope() = '' then
                  raise exception 'An invitation is a partition''s' using errcode = '42501';
                end if;
                if p_write and current_setting('transaction_read_only') = 'on' then
                  raise exception 'An invitation is changed in a write' using errcode = '25006';
                end if;
                return split_part({{schema}}.levee_scope(), '{{WorkScope.PartitionSeparator}}', 1);
              end $$;
            -- The pending invitation to p_canonical in the transaction's partition, if there's one, its address's turn held until
            -- the transaction ends: so the id a delivery is made with is the one the invitation keeps.
            create or replace function {{schema}}.levee_invitation_slot(p_canonical text) returns uuid language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text := {{schema}}.levee_invitation_partition(true);
              declare v_id uuid;
              begin
                -- Held by the write since it opened: after its own EndAsync, the ending refuses it, before anything's delivered.
                {{LeveeSchema.PartitionFenced(schema, "v_partition")}}
                perform pg_advisory_xact_lock(hashtextextended('{{Table}}:' || v_partition || ':' || coalesce(p_canonical, ''), 0));
                -- Held until the transaction ends, so no accept, revoke or decline ends it before it's refreshed.
                select i.id into v_id from {{schema}}.{{Table}} i where i.partition = v_partition and i.canonical = p_canonical and i.state = 'pending'
                  for update;
                return v_id;
              end $$;
            -- p_address invited to the transaction's partition holding p_roles and p_tenant (each a role granting there, held from
            -- change until this commits), the pending invitation to it refreshed if there's one, by the transaction's subject; and
            -- a few invitations long ended, anyone's, removed.
            create or replace function {{schema}}.levee_invitation_invite(p_id uuid, p_address text, p_canonical text, p_roles text[], p_tenant uuid[], p_expires timestamptz)
              returns table (o_id uuid, o_invited_at timestamptz) language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text := {{schema}}.levee_invitation_partition(true);
              declare v_subject text := coalesce(current_setting('levee.subject', true), '');
              declare v_roles text[] := {{schema}}.levee_roles(p_roles, p_tenant);
              declare v_tenant uuid[] := {{schema}}.levee_tenant_ids(p_tenant);
              begin
                if v_subject = '' or coalesce(p_canonical, '') = '' or p_expires is null then
                  raise exception 'An invitation names its caller, an address, its roles and its expiry' using errcode = '22023';
                end if;
                {{LeveeSchema.PartitionFenced(schema, "v_partition")}}
                if not {{schema}}.levee_tenant_roles_hold(v_partition, null, v_tenant) then
                  raise exception 'A role invited to % isn''t one defined there or at its parent', v_partition using errcode = '{{LeveeSchema.RoleUnknownState}}';
                end if;
                delete from {{schema}}.{{Table}} i where i.ctid = any (array(
                  select o.ctid from {{schema}}.{{Table}} o
                  where coalesce(o.ended_at, o.expires_at) < now() - interval '{{Kept}}' limit 100 for update skip locked));
                return query
                  with invited as (
                    insert into {{schema}}.{{Table}} as i (id, partition, address, canonical, declared_roles, tenant_roles, invited_by, expires_at)
                      values (p_id, v_partition, p_address, p_canonical, v_roles, v_tenant, v_subject, p_expires)
                      on conflict (partition, canonical) where state = 'pending' do update
                        set address = excluded.address, declared_roles = excluded.declared_roles, tenant_roles = excluded.tenant_roles, invited_by = excluded.invited_by, invited_at = now(),
                          expires_at = excluded.expires_at
                      returning i.id, i.invited_at)
                  select invited.id, invited.invited_at from invited;
              end $$;
            -- A pending invitation of the transaction's partition revoked: false when it has none by that id.
            create or replace function {{schema}}.levee_invitation_revoke(p_id uuid) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text := {{schema}}.levee_invitation_partition(true);
              begin
                update {{schema}}.{{Table}} i set state = 'revoked', ended_at = now(), ended_by = coalesce(current_setting('levee.subject', true), '')
                  where i.id = p_id and i.partition = v_partition and i.state = 'pending';
                return found;
              end $$;
            -- The transaction's partition's invitations, one past its expiry as expired.
            create or replace function {{schema}}.levee_invitation_list()
              returns table (id uuid, address text, declared_roles text[], tenant_roles uuid[], invited_by text, invited_at timestamptz, expires_at timestamptz, state text, ended_at timestamptz)
              language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text := {{schema}}.levee_invitation_partition(false);
              begin
                return query select i.id, i.address, i.declared_roles, i.tenant_roles, i.invited_by, i.invited_at, i.expires_at,
                    case when i.state = 'pending' and i.expires_at <= now() then 'expired' else i.state end, i.ended_at
                  from {{schema}}.{{Table}} i where i.partition = v_partition
                  order by i.invited_at desc, i.id;
              end $$;
            -- Whether the transaction is a person's own, in no partition: where they read and decline invitations to them.
            create or replace function {{schema}}.levee_invitation_own(p_write boolean) returns void language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if coalesce(current_setting('levee.membered', true), '') <> 'on' or coalesce(current_setting('levee.scope', true), '') <> ''
                  or {{schema}}.levee_platform() or coalesce(current_setting('levee.subject', true), '') = ''
                  or coalesce(current_setting('levee.parent_member', true), '') <> '' then
                  raise exception 'A person''s own invitations are theirs to read and decline' using errcode = '42501';
                end if;
                if p_write and current_setting('transaction_read_only') = 'on' then
                  raise exception 'An invitation is declined in a write' using errcode = '25006';
                end if;
              end $$;
            -- The pending invitations to p_addresses (the calling person's verified ones, canonical), across every partition.
            create or replace function {{schema}}.levee_invitation_mine(p_addresses text[])
              returns table (id uuid, partition text, declared_roles text[], tenant_roles uuid[], expires_at timestamptz) language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_invitation_own(false);
                return query select i.id, i.partition, i.declared_roles, i.tenant_roles, i.expires_at from {{schema}}.{{Table}} i
                  where i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending' and i.expires_at > now()
                  order by i.invited_at desc, i.id;
              end $$;
            -- A pending invitation to one of p_addresses declined by the calling person: false when none of theirs is by that id.
            create or replace function {{schema}}.levee_invitation_decline(p_id uuid, p_addresses text[]) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_invitation_own(true);
                update {{schema}}.{{Table}} i set state = 'declined', ended_at = now(), ended_by = current_setting('levee.subject', true)
                  where i.id = p_id and i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending' and i.expires_at > now();
                return found;
              end $$;
            -- Invitations long ended or expired, removed a batch at a time: the jobs' sweep's, and each invitation's.
            create or replace function {{schema}}.levee_invitation_sweep() returns integer language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_removed integer;
              declare v_parents integer;
              begin
                delete from {{schema}}.{{Table}} i where i.ctid = any (array(
                  select o.ctid from {{schema}}.{{Table}} o
                  where coalesce(o.ended_at, o.expires_at) < now() - interval '{{Kept}}' limit 1000 for update skip locked));
                get diagnostics v_removed = row_count;
                if to_regclass('{{schema}}.{{ParentTable}}') is not null then
                  delete from {{schema}}.{{ParentTable}} i where i.ctid = any (array(
                    select o.ctid from {{schema}}.{{ParentTable}} o
                    where coalesce(o.ended_at, o.expires_at) < now() - interval '{{Kept}}' limit 1000 for update skip locked));
                  get diagnostics v_parents = row_count;
                  v_removed := v_removed + v_parents;
                end if;
                return v_removed;
              end $$;
            revoke all on function {{schema}}.levee_invitation_accept(text[], text[], text) from public;
            revoke all on function {{schema}}.levee_invitation_addressed(uuid, text[]) from public;
            revoke all on function {{schema}}.levee_invitation_partition(boolean) from public;
            revoke all on function {{schema}}.levee_invitation_slot(text) from public;
            revoke all on function {{schema}}.levee_invitation_invite(uuid, text, text, text[], uuid[], timestamptz) from public;
            revoke all on function {{schema}}.levee_invitation_revoke(uuid) from public;
            revoke all on function {{schema}}.levee_invitation_list() from public;
            revoke all on function {{schema}}.levee_invitation_own(boolean) from public;
            revoke all on function {{schema}}.levee_invitation_mine(text[]) from public;
            revoke all on function {{schema}}.levee_invitation_decline(uuid, text[]) from public;
            revoke all on function {{schema}}.levee_invitation_sweep() from public;
            -- A partition's pending invitations ended as it's ended (version 7), by core's levee_partition_end alone, so granted to
            -- no one; the sweep removes them, address and all. One already expired stays as it's listed, expired.
            create or replace function {{schema}}.levee_partition_end_invitations(p_partition text) returns void language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                update {{schema}}.{{Table}} i set state = 'revoked', ended_at = clock_timestamp(), ended_by = coalesce(current_setting('levee.subject', true), '')
                  where i.partition = p_partition and i.state = 'pending' and i.expires_at > clock_timestamp();
              end $$;
            revoke all on function {{schema}}.levee_partition_end_invitations(text) from public;
            """;

    /// <summary>
    /// A parent's invitations: by a member's write at its level, by the platform's naming it, and its acceptance at its level.
    /// The helpers every entry point shares take no turn and check no caller, so they're granted to no one.
    /// </summary>
    private static string Parents(string schema) => $$"""
            create table if not exists {{schema}}.{{ParentTable}} (
              id uuid primary key,
              parent text not null check (parent <> ''),
              address text not null check (address <> ''),
              canonical text not null check (canonical <> ''),
              declared_roles text[] not null,
              tenant_roles uuid[] not null default '{}',
              invited_by text not null check (invited_by <> ''),
              invited_at timestamptz not null default now(),
              expires_at timestamptz not null,
              state text not null default 'pending' check (state in ('pending', 'accepted', 'declined', 'revoked')),
              ended_at timestamptz,
              ended_by text,
              constraint {{ParentTable}}_roles check ({{LeveeSchema.RolesHeld}})
            );
            {{LeveeSchema.TenantRolesColumn($"{schema}.{ParentTable}")}}
            {{LeveeSchema.RolesFromRole($"{schema}.{ParentTable}", $"{ParentTable}_roles")}}
            -- Version 6's shapes, a set of roles where one was: each dropped while it's still the one before.
            {{LeveeSchema.DroppedWhile($"{schema}.levee_parent_invitation_accept(text, text[], text[], text)", "TABLE(o_role text, o_joined boolean)")}}
            {{LeveeSchema.DroppedWhile($"{schema}.levee_parent_invitations_of(text)", $"TABLE(id uuid, address text, role text, {Listed})")}}
            {{LeveeSchema.DroppedWhile($"{schema}.levee_parent_invitation_list()", $"TABLE(id uuid, address text, role text, {Listed})")}}
            {{LeveeSchema.DroppedWhile($"{schema}.levee_parent_invitation_admin_list(text)", $"TABLE(id uuid, address text, role text, {Listed})")}}
            {{LeveeSchema.DroppedWhile($"{schema}.levee_parent_invitation_mine(text[])", "TABLE(id uuid, parent text, role text, expires_at timestamp with time zone)")}}
            drop function if exists {{schema}}.levee_parent_invitation_put(text, uuid, text, text, text, timestamptz);
            drop function if exists {{schema}}.levee_parent_invitation_invite(uuid, text, text, text, timestamptz);
            drop function if exists {{schema}}.levee_parent_invitation_admin_invite(text, uuid, text, text, text, timestamptz);
            create unique index if not exists {{ParentTable}}_pending on {{schema}}.{{ParentTable}} (parent, canonical) where state = 'pending';
            create index if not exists {{ParentTable}}_canonical on {{schema}}.{{ParentTable}} (canonical) where state = 'pending';
            create index if not exists {{ParentTable}}_ended on {{schema}}.{{ParentTable}} ((coalesce(ended_at, expires_at)));
            revoke all on table {{schema}}.{{ParentTable}} from public;
            -- The pending invitation to p_canonical at p_parent, its address's turn held until the transaction ends.
            create or replace function {{schema}}.levee_parent_invitation_pending(p_parent text, p_canonical text) returns uuid language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_id uuid;
              begin
                perform pg_advisory_xact_lock(hashtextextended('{{ParentTable}}:' || p_parent || ':' || coalesce(p_canonical, ''), 0));
                select i.id into v_id from {{schema}}.{{ParentTable}} i where i.parent = p_parent and i.canonical = p_canonical and i.state = 'pending'
                  for update;
                return v_id;
              end $$;
            create or replace function {{schema}}.levee_parent_invitation_put(p_parent text, p_id uuid, p_address text, p_canonical text, p_roles text[], p_tenant uuid[], p_expires timestamptz)
              returns table (o_id uuid, o_invited_at timestamptz) language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_subject text := coalesce(current_setting('levee.subject', true), '');
              declare v_roles text[] := {{schema}}.levee_roles(p_roles, p_tenant);
              declare v_tenant uuid[] := {{schema}}.levee_tenant_ids(p_tenant);
              begin
                if v_subject = '' or coalesce(p_canonical, '') = '' or p_expires is null then
                  raise exception 'An invitation names its caller, an address, its roles and its expiry' using errcode = '22023';
                end if;
                if not {{schema}}.levee_tenant_roles_hold(null, p_parent, v_tenant) then
                  raise exception 'A role invited to % isn''t one it defined', p_parent using errcode = '{{LeveeSchema.RoleUnknownState}}';
                end if;
                return query
                  with invited as (
                    insert into {{schema}}.{{ParentTable}} as i (id, parent, address, canonical, declared_roles, tenant_roles, invited_by, expires_at)
                      values (p_id, p_parent, p_address, p_canonical, v_roles, v_tenant, v_subject, p_expires)
                      on conflict (parent, canonical) where state = 'pending' do update
                        set address = excluded.address, declared_roles = excluded.declared_roles, tenant_roles = excluded.tenant_roles, invited_by = excluded.invited_by, invited_at = now(),
                          expires_at = excluded.expires_at
                      returning i.id, i.invited_at)
                  select invited.id, invited.invited_at from invited;
              end $$;
            create or replace function {{schema}}.levee_parent_invitation_end(p_parent text, p_id uuid) returns boolean language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                update {{schema}}.{{ParentTable}} i set state = 'revoked', ended_at = now(), ended_by = coalesce(current_setting('levee.subject', true), '')
                  where i.id = p_id and i.parent = p_parent and i.state = 'pending';
                return found;
              end $$;
            create or replace function {{schema}}.levee_parent_invitations_of(p_parent text)
              returns table (id uuid, address text, declared_roles text[], tenant_roles uuid[], invited_by text, invited_at timestamptz, expires_at timestamptz, state text, ended_at timestamptz)
              language sql stable
              set search_path = {{schema}}, pg_temp
              as $$ select i.id, i.address, i.declared_roles, i.tenant_roles, i.invited_by, i.invited_at, i.expires_at,
                    case when i.state = 'pending' and i.expires_at <= now() then 'expired' else i.state end, i.ended_at
                  from {{schema}}.{{ParentTable}} i where i.parent = p_parent
                  order by i.invited_at desc, i.id $$;
            -- The pending invitation to p_canonical at the pinned parent, its address's turn held until the transaction ends.
            create or replace function {{schema}}.levee_parent_invitation_slot(p_canonical text) returns uuid language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                return {{schema}}.levee_parent_invitation_pending({{schema}}.levee_parent_membership_parent(true), p_canonical);
              end $$;
            create or replace function {{schema}}.levee_parent_invitation_invite(p_id uuid, p_address text, p_canonical text, p_roles text[], p_tenant uuid[], p_expires timestamptz)
              returns table (o_id uuid, o_invited_at timestamptz) language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                return query select * from {{schema}}.levee_parent_invitation_put({{schema}}.levee_parent_membership_parent(true), p_id, p_address, p_canonical, p_roles, p_tenant, p_expires);
              end $$;
            create or replace function {{schema}}.levee_parent_invitation_revoke(p_id uuid) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                return {{schema}}.levee_parent_invitation_end({{schema}}.levee_parent_membership_parent(true), p_id);
              end $$;
            create or replace function {{schema}}.levee_parent_invitation_list()
              returns table (id uuid, address text, declared_roles text[], tenant_roles uuid[], invited_by text, invited_at timestamptz, expires_at timestamptz, state text, ended_at timestamptz)
              language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                return query select * from {{schema}}.levee_parent_invitations_of({{schema}}.levee_parent_membership_parent(false));
              end $$;
            -- The parent as its column spells it, which its delivery names, and its pending invitation to p_canonical.
            create or replace function {{schema}}.levee_parent_invitation_admin_slot(p_parent text, p_canonical text) returns table (o_parent text, o_id uuid)
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_parent text := {{schema}}.levee_parent_admin(p_parent, true);
              begin
                return query select v_parent, {{schema}}.levee_parent_invitation_pending(v_parent, p_canonical);
              end $$;
            create or replace function {{schema}}.levee_parent_invitation_admin_invite(p_parent text, p_id uuid, p_address text, p_canonical text, p_roles text[], p_tenant uuid[], p_expires timestamptz)
              returns table (o_id uuid, o_invited_at timestamptz) language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                return query select * from {{schema}}.levee_parent_invitation_put({{schema}}.levee_parent_admin(p_parent, true), p_id, p_address, p_canonical, p_roles, p_tenant, p_expires);
              end $$;
            create or replace function {{schema}}.levee_parent_invitation_admin_revoke(p_parent text, p_id uuid) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                return {{schema}}.levee_parent_invitation_end({{schema}}.levee_parent_admin(p_parent, true), p_id);
              end $$;
            create or replace function {{schema}}.levee_parent_invitation_admin_list(p_parent text)
              returns table (id uuid, address text, declared_roles text[], tenant_roles uuid[], invited_by text, invited_at timestamptz, expires_at timestamptz, state text, ended_at timestamptz)
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                return query select * from {{schema}}.levee_parent_invitations_of({{schema}}.levee_parent_admin(p_parent, false));
              end $$;
            -- The caller a member of p_parent by every pending invitation to one of p_addresses, after the parent's turn: the
            -- declared roles (of p_declared) they name together, claimed once as a partition's are; refused where none does, and
            -- where it would leave the parent with no p_top. A member already keeps their roles, and the invitations to them are accepted.
            create or replace function {{schema}}.levee_parent_invitation_accept(p_parent text, p_addresses text[], p_declared text[], p_top text)
              returns table (o_roles text[], o_joined boolean) language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_subject text := coalesce(current_setting('levee.subject', true), '');
              declare v_at timestamptz;
              declare v_parent text;
              declare v_roles text[];
              declare v_tenant uuid[];
              declare v_claimed uuid[];
              begin
                if coalesce(current_setting('levee.membered', true), '') <> 'on' or coalesce(current_setting('levee.joining', true), '') <> 'invited'
                  or {{schema}}.levee_platform() or coalesce(current_setting('levee.scope', true), '') <> '' or v_subject = '' then
                  raise exception 'A parent is joined by a person''s joining write at its level' using errcode = '42501';
                end if;
                if current_setting('transaction_read_only') = 'on' then
                  raise exception 'A parent is joined in a write' using errcode = '25006';
                end if;
                if coalesce(p_top, '') = '' or p_declared is null then
                  raise exception 'A parent is joined holding declared roles' using errcode = '22023';
                end if;
                v_parent := {{schema}}.levee_parent_key(p_parent);
                perform {{schema}}.levee_parent_membership_turn(v_parent);
                select g.declared_roles into v_roles from {{schema}}.{{LeveeSchema.ParentMembershipTable}} g where g.parent = v_parent and g.subject = v_subject for share;
                -- Expiry read by the clock once the turn and each row's lock are had: one that lapsed while this waited stays pending.
                select coalesce(array_agg(c.id), '{}') into v_claimed from (
                  select i.id from {{schema}}.{{ParentTable}} i
                    where i.parent = v_parent and i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending' and i.expires_at > clock_timestamp()
                    for update) c;
                v_at := clock_timestamp();
                v_tenant := array(select distinct t from {{schema}}.{{ParentTable}} i cross join lateral unnest(i.tenant_roles) t where i.id = any (v_claimed) order by t);
                if not {{schema}}.levee_tenant_roles_hold(null, v_parent, v_tenant) then
                  raise exception 'An invitation to the parent % names a role it defines no longer', v_parent using errcode = '{{LeveeSchema.RoleUnknownState}}';
                end if;
                if v_roles is null then
                  v_roles := array(select distinct r from {{schema}}.{{ParentTable}} i cross join lateral unnest(i.declared_roles) r
                    where i.id = any (v_claimed) and r = any (p_declared) order by r);
                  if cardinality(v_roles) + cardinality(v_tenant) = 0 then
                    raise exception 'No invitation to the parent % names the caller', v_parent using errcode = '{{UninvitedState}}';
                  end if;
                  insert into {{schema}}.{{LeveeSchema.ParentMembershipTable}} (parent, subject, declared_roles, tenant_roles) values (v_parent, v_subject, v_roles, v_tenant);
                  if not exists (select 1 from {{schema}}.{{LeveeSchema.ParentMembershipTable}} g where g.parent = v_parent and p_top = any (g.declared_roles)) then
                    raise exception 'The parent would have no %', p_top using errcode = '{{LeveeSchema.LastOwnerState}}';
                  end if;
                  o_joined := true;
                else
                  o_joined := false;
                end if;
                update {{schema}}.{{ParentTable}} i set state = 'accepted', ended_at = v_at, ended_by = v_subject where i.id = any (v_claimed);
                perform set_config('levee.parent', '{{LeveeSchema.PinnedParent}}' || v_parent, true);
                perform set_config('levee.parent_member', '{{LeveeSchema.PinnedParent}}' || v_parent, true);
                return query select v_roles, o_joined;
              end $$;
            -- The pending invitations to p_addresses (the calling person's verified ones, canonical), at every parent.
            create or replace function {{schema}}.levee_parent_invitation_mine(p_addresses text[])
              returns table (id uuid, parent text, declared_roles text[], tenant_roles uuid[], expires_at timestamptz) language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_invitation_own(false);
                return query select i.id, i.parent, i.declared_roles, i.tenant_roles, i.expires_at from {{schema}}.{{ParentTable}} i
                  where i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending' and i.expires_at > now()
                  order by i.invited_at desc, i.id;
              end $$;
            create or replace function {{schema}}.levee_parent_invitation_decline(p_id uuid, p_addresses text[]) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_invitation_own(true);
                update {{schema}}.{{ParentTable}} i set state = 'declined', ended_at = now(), ended_by = current_setting('levee.subject', true)
                  where i.id = p_id and i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending' and i.expires_at > now();
                return found;
              end $$;
            revoke all on function {{schema}}.levee_parent_invitation_pending(text, text) from public;
            revoke all on function {{schema}}.levee_parent_invitation_put(text, uuid, text, text, text[], uuid[], timestamptz) from public;
            revoke all on function {{schema}}.levee_parent_invitation_end(text, uuid) from public;
            revoke all on function {{schema}}.levee_parent_invitations_of(text) from public;
            revoke all on function {{schema}}.levee_parent_invitation_slot(text) from public;
            revoke all on function {{schema}}.levee_parent_invitation_invite(uuid, text, text, text[], uuid[], timestamptz) from public;
            revoke all on function {{schema}}.levee_parent_invitation_revoke(uuid) from public;
            revoke all on function {{schema}}.levee_parent_invitation_list() from public;
            revoke all on function {{schema}}.levee_parent_invitation_accept(text, text[], text[], text) from public;
            revoke all on function {{schema}}.levee_parent_invitation_mine(text[]) from public;
            revoke all on function {{schema}}.levee_parent_invitation_decline(uuid, text[]) from public;
            revoke all on function {{schema}}.levee_parent_invitation_admin_slot(text, text) from public;
            revoke all on function {{schema}}.levee_parent_invitation_admin_invite(text, uuid, text, text, text[], uuid[], timestamptz) from public;
            revoke all on function {{schema}}.levee_parent_invitation_admin_revoke(text, uuid) from public;
            revoke all on function {{schema}}.levee_parent_invitation_admin_list(text) from public;
            -- The parents a pending, unexpired invitation names, past p_after in key order, p_limit of them; and each named parent's
            -- count of them: the platform's directory, beside core's (an organization invited its first owner has no member yet).
            create or replace function {{schema}}.levee_parent_invitation_directory_keys(p_after text, p_limit integer) returns table (parent text)
              language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if not {{schema}}.levee_platform() then
                  raise exception 'The parents are listed by the platform''s operation' using errcode = '42501';
                end if;
                return query select distinct i.parent from {{schema}}.{{ParentTable}} i
                  where i.state = 'pending' and i.expires_at > now() and (p_after is null or i.parent > p_after)
                  order by i.parent limit p_limit;
              end $$;
            create or replace function {{schema}}.levee_parent_invitation_directory(p_parents text[]) returns table (parent text, pending integer)
              language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if not {{schema}}.levee_platform() then
                  raise exception 'The parents are listed by the platform''s operation' using errcode = '42501';
                end if;
                return query select k.parent, (select count(*)::integer from {{schema}}.{{ParentTable}} i
                    where i.parent = k.parent and i.state = 'pending' and i.expires_at > now())
                  from unnest(p_parents) k(parent);
              end $$;
            -- Whether a pending, unexpired invitation where a tenant's role reaches names p_id: at p_partition, its home, or at
            -- p_parent and every partition under it now. Core's levee_tenant_role_delete alone calls it, so granted to no one.
            create or replace function {{schema}}.levee_tenant_role_invited(p_id uuid, p_parent text, p_partition text) returns boolean language sql stable
              set search_path = {{schema}}, pg_temp
              as $$ select exists (select 1 from {{schema}}.{{Table}} i where i.state = 'pending' and i.expires_at > now() and p_id = any (i.tenant_roles)
                      and (i.partition = p_partition or i.partition in (select s.partition from {{schema}}.{{LeveeSchema.ScopeParentTable}} s where s.parent = p_parent)))
                    or exists (select 1 from {{schema}}.{{ParentTable}} i where i.state = 'pending' and i.expires_at > now() and p_id = any (i.tenant_roles) and i.parent = p_parent) $$;
            revoke all on function {{schema}}.levee_tenant_role_invited(uuid, text, text) from public;
            -- A parent's pending invitations ended as it's ended (version 4), by core's levee_parent_end alone, so granted to no one.
            -- One already expired stays as it's listed, expired.
            create or replace function {{schema}}.levee_parent_invitations_end(p_parent text) returns void language sql volatile
              set search_path = {{schema}}, pg_temp
              as $$ update {{schema}}.{{ParentTable}} i set state = 'revoked', ended_at = clock_timestamp(), ended_by = coalesce(current_setting('levee.subject', true), '')
                    where i.parent = p_parent and i.state = 'pending' and i.expires_at > clock_timestamp() $$;
            revoke all on function {{schema}}.levee_parent_invitations_end(text) from public;
            revoke all on function {{schema}}.levee_parent_invitation_directory_keys(text, integer) from public;
            revoke all on function {{schema}}.levee_parent_invitation_directory(text[]) from public;
            """;

    /// <summary>
    /// What's pending to a person in one shape core reads beside their memberships in one statement
    /// (<c>PostgresMemberPartitions.StandingAsync</c>): a partition's, and a parent's where the caller may read its parent
    /// memberships, the same privilege core gates those on. Stable, so each arm reads the calling statement's snapshot.
    /// </summary>
    private static string Standing(string schema) => $$"""
            {{LeveeSchema.DroppedWhile($"{schema}.levee_invitation_standing(text[])", "TABLE(parent boolean, id uuid, scope text, role text, expires_at timestamp with time zone)")}}
            create or replace function {{schema}}.levee_invitation_standing(p_addresses text[])
              returns table (parent boolean, id uuid, scope text, declared_roles text[], tenant_roles uuid[], expires_at timestamptz) language plpgsql stable
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                return query select false, m.id, m.partition, m.declared_roles, m.tenant_roles, m.expires_at from {{schema}}.levee_invitation_mine(p_addresses) m;
                if coalesce(has_function_privilege(to_regprocedure('{{schema}}.levee_parent_membership_mine()'), 'execute'), false) then
                  return query select true, m.id, m.parent, m.declared_roles, m.tenant_roles, m.expires_at from {{schema}}.levee_parent_invitation_mine(p_addresses) m;
                end if;
              end $$;
            revoke all on function {{schema}}.levee_invitation_standing(text[]) from public;
            """;
}
