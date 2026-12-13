namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>Invitations to each partition, by address (<see cref="IInvitations"/>).</summary>
    internal const string InvitationTable = "levee_invitation";

    /// <summary>What raises a founding write's partition already held or written in, classified as <see cref="LeveeErrors.Taken"/>.</summary>
    internal const string TakenState = "LV002";

    /// <summary>What raises an accepting write no pending invitation names, classified as <see cref="LeveeErrors.Uninvited"/>.</summary>
    internal const string UninvitedState = "LV003";

    /// <summary>How long an invitation is kept once it has ended or expired, before a sweep removes it, address and all.</summary>
    internal const string InvitationKept = "30 days";

    /// <summary>
    /// A person joining a partition (0.8.0), as their write's unit of work opens (<c>levee.joining</c>): founding one no one holds,
    /// or accepting an invitation to one of their verified addresses, each after the partition's turn, so the check and the
    /// membership it makes are one; and the invitations, reached by the runtime role through Levee's functions alone.
    /// </summary>
    private static string Joins(string schema) => $$"""
            create table if not exists {{schema}}.{{InvitationTable}} (
              id uuid primary key,
              partition text not null check (partition <> ''),
              address text not null check (address <> ''),
              canonical text not null check (canonical <> ''),
              role text not null check (role <> ''),
              invited_by text not null check (invited_by <> ''),
              invited_at timestamptz not null default now(),
              expires_at timestamptz not null,
              state text not null default 'pending' check (state in ('pending', 'accepted', 'declined', 'revoked')),
              ended_at timestamptz,
              ended_by text
            );
            create unique index if not exists {{InvitationTable}}_pending on {{schema}}.{{InvitationTable}} (partition, canonical) where state = 'pending';
            create index if not exists {{InvitationTable}}_canonical on {{schema}}.{{InvitationTable}} (canonical) where state = 'pending';
            create index if not exists {{InvitationTable}}_ended on {{schema}}.{{InvitationTable}} ((coalesce(ended_at, expires_at)));
            revoke all on table {{schema}}.{{InvitationTable}} from public;
            -- The partition a person's joining write joins: its raw scope's, since levee_scope() answers none until it's pinned.
            create or replace function {{schema}}.levee_membership_joining(p_kind text) returns text language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text := split_part(coalesce(current_setting('levee.scope', true), ''), '{{WorkScope.PartitionSeparator}}', 1);
              begin
                if coalesce(current_setting('levee.membered', true), '') <> 'on' or coalesce(current_setting('levee.joining', true), '') <> p_kind
                  or {{schema}}.levee_platform() or v_partition = '' or coalesce(current_setting('levee.subject', true), '') = '' then
                  raise exception 'A partition is joined by a person''s joining write' using errcode = '42501';
                end if;
                if current_setting('transaction_read_only') = 'on' then
                  raise exception 'A partition is joined in a write' using errcode = '25006';
                end if;
                return v_partition;
              end $$;
            -- Whether anything was ever written in partition p_partition that a founding must not take over: an audited write
            -- in it (one from before generations were counted included), a billed send or a once marker committed beside a write
            -- that rolled back, or a row of it in any table this installation's levee_scope() isolates (a platform's write,
            -- whose audit names no scope, a backfill's, raw SQL's). Read as the platform for the probe alone: the settings are
            -- put back on the way out, and an error rolls them back with the statement. Answers yes or no, nothing of what it found.
            create index if not exists {{AuditTable}}_partition on {{schema}}.{{AuditTable}} (split_part(scope, '{{WorkScope.PartitionSeparator}}', 1));
            create or replace function {{schema}}.levee_partition_written(p_partition text) returns boolean
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_membered text := coalesce(current_setting('levee.membered', true), '');
              declare v_platform text := coalesce(current_setting('levee.platform', true), '');
              declare v_after text := replace(replace(replace(p_partition, '\', '\\'), '%', '\%'), '_', '\_') || '{{WorkScope.PartitionSeparator}}%';
              declare v_written boolean;
              declare v_table record;
              begin
                perform set_config('levee.membered', 'off', true);
                perform set_config('levee.platform', 'on', true);
                v_written := exists (select 1 from {{schema}}.{{AuditTable}} a
                    where split_part(a.scope, '{{WorkScope.PartitionSeparator}}', 1) = p_partition)
                  or exists (select 1 from {{schema}}.{{BilledSendTable}} b where b.scope = p_partition or b.scope like v_after)
                  or exists (select 1 from {{schema}}.{{OnceTable}} o where o.scope = p_partition or o.scope like v_after);
                for v_table in
                  select distinct p.polrelid::regclass as relation, a.attname as name, a.atttypid::regtype as type,
                    pg_catalog.pg_get_expr(p.polqual, p.polrelid) like '%split_part(%' as partition_level, t.typcategory = 'S' as spelled
                  from pg_catalog.pg_policy p
                  join pg_catalog.pg_depend f on f.classid = 'pg_catalog.pg_policy'::regclass and f.objid = p.oid
                    and f.refclassid = 'pg_catalog.pg_proc'::regclass and f.refobjid = '{{schema}}.levee_scope()'::regprocedure
                  join pg_catalog.pg_depend c on c.classid = 'pg_catalog.pg_policy'::regclass and c.objid = p.oid
                    and c.refclassid = 'pg_catalog.pg_class'::regclass and c.refobjid = p.polrelid and c.refobjsubid > 0
                  join pg_catalog.pg_attribute a on a.attrelid = p.polrelid and a.attnum = c.refobjsubid
                  join pg_catalog.pg_type t on t.oid = a.atttypid
                  where p.polname in ('levee_scope', 'levee_partition_read') and p.polrelid <> '{{schema}}.{{AuditTable}}'::regclass
                loop
                  exit when v_written;
                  -- Judged by the column's own text, byte for byte, as its policy reads it (LeveeSchema.Keyed): a row of '1' is
                  -- no row of '01'. A column of the whole scope that spells its keys holds the partition's modes too (acme:live).
                  if not v_table.partition_level and v_table.spelled then
                    execute format('select exists (select 1 from %1$s where (%2$I = $1 and %2$I::text = $1 collate "C") or %2$I::text collate "C" like $2)',
                      v_table.relation, v_table.name) into v_written using p_partition, v_after;
                  else
                    -- Its type's own equality first, which its index answers; a key that isn't a value of the type names none of its rows.
                    continue when not pg_catalog.pg_input_is_valid(p_partition, v_table.type::text);
                    execute format('select exists (select 1 from %1$s where %2$I = $1::%3$s and %2$I::text = $1 collate "C")', v_table.relation, v_table.name, v_table.type)
                      into v_written using p_partition;
                  end if;
                end loop;
                perform set_config('levee.platform', v_platform, true);
                perform set_config('levee.membered', v_membered, true);
                return v_written;
              end $$;
            revoke all on function {{schema}}.levee_partition_written(text) from public;
            -- The caller the transaction's partition's first member, as p_top: after the partition's turn, refused where it has a
            -- member or anything was ever written in it. Answers the caller's own role when they became a member while it waited.
            create or replace function {{schema}}.levee_membership_found(p_top text) returns table (o_role text, o_joined boolean)
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text := {{schema}}.levee_membership_joining('found');
              declare v_subject text := current_setting('levee.subject', true);
              declare v_role text;
              begin
                if coalesce(p_top, '') = '' then
                  raise exception 'A partition is founded as its top role' using errcode = '22023';
                end if;
                -- The mapping's lock before the turn, as a move takes it before the mapping's rows: a partition under a parent
                -- is that parent's, so it's taken.
                perform pg_advisory_xact_lock_shared(hashtextextended('{{ScopeParentTable}}:' || v_partition, 0));
                perform {{schema}}.levee_membership_turn(v_partition);
                select m.role into v_role from {{schema}}.{{MembershipTable}} m where m.partition = v_partition and m.subject = v_subject for share;
                if v_role is null then
                  if exists (select 1 from {{schema}}.{{MembershipTable}} m where m.partition = v_partition)
                    or exists (select 1 from {{schema}}.{{ReadGenerationTable}} g where g.partition = v_partition)
                    or exists (select 1 from {{schema}}.{{ScopeParentTable}} p where p.partition = v_partition)
                    or {{schema}}.levee_partition_written(v_partition) then
                    raise exception 'The partition % is taken', v_partition using errcode = '{{TakenState}}';
                  end if;
                  insert into {{schema}}.{{MembershipTable}} (partition, subject, role) values (v_partition, v_subject, p_top);
                end if;
                perform set_config('levee.member', '{{PinnedMember}}' || v_partition, true);
                return query select coalesce(v_role, p_top), v_role is null;
              end $$;
            -- The caller a member of the transaction's partition by the pending invitation to one of p_addresses (canonical) it
            -- names, of the declared p_roles, the highest first: after the partition's turn, refused where none does, and where it
            -- would leave the partition with no p_top. A member already (pinned, or made one while it waited) keeps their role, and
            -- the invitation to them is accepted.
            create or replace function {{schema}}.levee_invitation_accept(p_addresses text[], p_roles text[], p_top text)
              returns table (o_role text, o_joined boolean) language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text := {{schema}}.levee_membership_joining('invited');
              declare v_subject text := current_setting('levee.subject', true);
              -- Pinned by their own row: a role their parent's membership alone gives holds no row of the partition's.
              declare v_pinned boolean := coalesce(current_setting('levee.member', true), '') = '{{PinnedMember}}' || v_partition
                and coalesce(current_setting('levee.member_inherited', true), '') <> 'on';
              declare v_role text;
              declare v_id uuid;
              declare v_invited text;
              begin
                if coalesce(p_top, '') = '' or p_roles is null then
                  raise exception 'A partition is joined as a declared role' using errcode = '22023';
                end if;
                -- A member pinned as the unit of work opened holds their row for share: taking the turn after it could wait on a
                -- revoke that holds the turn and waits for that row.
                if not v_pinned then
                  perform {{schema}}.levee_membership_turn(v_partition);
                end if;
                select m.role into v_role from {{schema}}.{{MembershipTable}} m where m.partition = v_partition and m.subject = v_subject for share;
                if v_role is not null then
                  update {{schema}}.{{InvitationTable}} i set state = 'accepted', ended_at = clock_timestamp(), ended_by = v_subject
                    where i.partition = v_partition and i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending'
                      and i.expires_at > clock_timestamp();
                  perform set_config('levee.member', '{{PinnedMember}}' || v_partition, true);
                  return query select v_role, false;
                  return;
                end if;
                select i.id, i.role into v_id, v_invited from {{schema}}.{{InvitationTable}} i
                  where i.partition = v_partition and i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending'
                    and i.expires_at > clock_timestamp() and i.role = any (p_roles)
                  order by array_position(p_roles, i.role), i.invited_at desc limit 1 for update;
                if v_id is null then
                  raise exception 'No invitation to the partition % names the caller', v_partition using errcode = '{{UninvitedState}}';
                end if;
                insert into {{schema}}.{{MembershipTable}} (partition, subject, role) values (v_partition, v_subject, v_invited);
                if not {{schema}}.levee_membership_top_held(v_partition, p_top) then
                  raise exception 'The partition would have no %', p_top using errcode = '{{LastOwnerState}}';
                end if;
                update {{schema}}.{{InvitationTable}} i set state = 'accepted', ended_at = clock_timestamp(), ended_by = v_subject
                  where i.partition = v_partition and i.canonical = any (p_addresses) and i.state = 'pending' and i.expires_at > clock_timestamp();
                perform set_config('levee.member', '{{PinnedMember}}' || v_partition, true);
                return query select v_invited, true;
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
                perform pg_advisory_xact_lock(hashtextextended('{{InvitationTable}}:' || v_partition || ':' || coalesce(p_canonical, ''), 0));
                -- Held until the transaction ends, so no accept, revoke or decline ends it before it's refreshed.
                select i.id into v_id from {{schema}}.{{InvitationTable}} i where i.partition = v_partition and i.canonical = p_canonical and i.state = 'pending'
                  for update;
                return v_id;
              end $$;
            -- p_address invited to the transaction's partition as p_role, the pending invitation to it refreshed if there's one, by
            -- the transaction's subject; and a few invitations long ended, anyone's, removed.
            create or replace function {{schema}}.levee_invitation_invite(p_id uuid, p_address text, p_canonical text, p_role text, p_expires timestamptz)
              returns table (o_id uuid, o_invited_at timestamptz) language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text := {{schema}}.levee_invitation_partition(true);
              declare v_subject text := coalesce(current_setting('levee.subject', true), '');
              begin
                if v_subject = '' or coalesce(p_role, '') = '' or coalesce(p_canonical, '') = '' or p_expires is null then
                  raise exception 'An invitation names its caller, an address, a role and its expiry' using errcode = '22023';
                end if;
                delete from {{schema}}.{{InvitationTable}} i where i.ctid = any (array(
                  select o.ctid from {{schema}}.{{InvitationTable}} o
                  where coalesce(o.ended_at, o.expires_at) < now() - interval '{{InvitationKept}}' limit 100 for update skip locked));
                return query
                  with invited as (
                    insert into {{schema}}.{{InvitationTable}} as i (id, partition, address, canonical, role, invited_by, expires_at)
                      values (p_id, v_partition, p_address, p_canonical, p_role, v_subject, p_expires)
                      on conflict (partition, canonical) where state = 'pending' do update
                        set address = excluded.address, role = excluded.role, invited_by = excluded.invited_by, invited_at = now(),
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
                update {{schema}}.{{InvitationTable}} i set state = 'revoked', ended_at = now(), ended_by = coalesce(current_setting('levee.subject', true), '')
                  where i.id = p_id and i.partition = v_partition and i.state = 'pending';
                return found;
              end $$;
            -- The transaction's partition's invitations, one past its expiry as expired.
            create or replace function {{schema}}.levee_invitation_list()
              returns table (id uuid, address text, role text, invited_by text, invited_at timestamptz, expires_at timestamptz, state text, ended_at timestamptz)
              language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text := {{schema}}.levee_invitation_partition(false);
              begin
                return query select i.id, i.address, i.role, i.invited_by, i.invited_at, i.expires_at,
                    case when i.state = 'pending' and i.expires_at <= now() then 'expired' else i.state end, i.ended_at
                  from {{schema}}.{{InvitationTable}} i where i.partition = v_partition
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
              returns table (id uuid, partition text, role text, expires_at timestamptz) language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_invitation_own(false);
                return query select i.id, i.partition, i.role, i.expires_at from {{schema}}.{{InvitationTable}} i
                  where i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending' and i.expires_at > now()
                  order by i.invited_at desc, i.id;
              end $$;
            -- A pending invitation to one of p_addresses declined by the calling person: false when none of theirs is by that id.
            create or replace function {{schema}}.levee_invitation_decline(p_id uuid, p_addresses text[]) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_invitation_own(true);
                update {{schema}}.{{InvitationTable}} i set state = 'declined', ended_at = now(), ended_by = current_setting('levee.subject', true)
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
                delete from {{schema}}.{{InvitationTable}} i where i.ctid = any (array(
                  select o.ctid from {{schema}}.{{InvitationTable}} o
                  where coalesce(o.ended_at, o.expires_at) < now() - interval '{{InvitationKept}}' limit 1000 for update skip locked));
                get diagnostics v_removed = row_count;
                if to_regclass('{{schema}}.{{ParentInvitationTable}}') is not null then
                  delete from {{schema}}.{{ParentInvitationTable}} i where i.ctid = any (array(
                    select o.ctid from {{schema}}.{{ParentInvitationTable}} o
                    where coalesce(o.ended_at, o.expires_at) < now() - interval '{{InvitationKept}}' limit 1000 for update skip locked));
                  get diagnostics v_parents = row_count;
                  v_removed := v_removed + v_parents;
                end if;
                return v_removed;
              end $$;
            revoke all on function {{schema}}.levee_membership_joining(text) from public;
            revoke all on function {{schema}}.levee_membership_found(text) from public;
            revoke all on function {{schema}}.levee_invitation_accept(text[], text[], text) from public;
            revoke all on function {{schema}}.levee_invitation_partition(boolean) from public;
            revoke all on function {{schema}}.levee_invitation_slot(text) from public;
            revoke all on function {{schema}}.levee_invitation_invite(uuid, text, text, text, timestamptz) from public;
            revoke all on function {{schema}}.levee_invitation_revoke(uuid) from public;
            revoke all on function {{schema}}.levee_invitation_list() from public;
            revoke all on function {{schema}}.levee_invitation_own(boolean) from public;
            revoke all on function {{schema}}.levee_invitation_mine(text[]) from public;
            revoke all on function {{schema}}.levee_invitation_decline(uuid, text[]) from public;
            revoke all on function {{schema}}.levee_invitation_sweep() from public;
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", JoinFunctions(schema))}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>The functions the runtime role joins partitions and reaches invitations through.</summary>
    internal static string[] JoinFunctions(string schema) =>
    [
        $"{schema}.levee_membership_found(text)", $"{schema}.levee_invitation_accept(text[], text[], text)", $"{schema}.levee_invitation_slot(text)",
        $"{schema}.levee_invitation_invite(uuid, text, text, text, timestamptz)", $"{schema}.levee_invitation_revoke(uuid)",
        $"{schema}.levee_invitation_list()", $"{schema}.levee_invitation_mine(text[])", $"{schema}.levee_invitation_decline(uuid, text[])",
    ];
}
