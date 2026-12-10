namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>Who belongs to each parent (an organization), with which role, reaching every partition under it.</summary>
    internal const string ParentMembershipTable = "levee_parent_membership";

    /// <summary>Invitations to each parent, by address, apart from a partition's so no function an earlier Host calls sees them.</summary>
    internal const string ParentInvitationTable = "levee_parent_invitation";

    /// <summary>
    /// Membership at a parent's level (0.10.0): a parent's members, each reaching every partition under it with their role
    /// there, and its invitations. A member's operation at the parent's level, naming it, is pinned to their membership of it
    /// (<c>levee.parent_member</c>), a write after the parent's turn, so its changes take turns and a revoke waits for it; a
    /// partition's member transaction is pinned to the union of its direct role and the one its parent's membership gives
    /// (<c>levee_membership_pin_inherited</c>), the mapping row and the parent's membership row held for share in a write, so
    /// a move and a revoke wait for its commit. Every parent key is compared as the declared parent column spells it.
    /// </summary>
    private static string ParentMembership(string schema) => $$"""
            create table if not exists {{schema}}.{{ParentMembershipTable}} (
              parent text not null check (parent <> ''),
              subject text not null check (subject <> ''),
              role text not null check (role <> ''),
              granted_at timestamptz not null default now(),
              primary key (parent, subject)
            );
            create index if not exists {{ParentMembershipTable}}_subject on {{schema}}.{{ParentMembershipTable}} (subject);
            revoke all on table {{schema}}.{{ParentMembershipTable}} from public;
            create table if not exists {{schema}}.{{ParentInvitationTable}} (
              id uuid primary key,
              parent text not null check (parent <> ''),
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
            create unique index if not exists {{ParentInvitationTable}}_pending on {{schema}}.{{ParentInvitationTable}} (parent, canonical) where state = 'pending';
            create index if not exists {{ParentInvitationTable}}_canonical on {{schema}}.{{ParentInvitationTable}} (canonical) where state = 'pending';
            create index if not exists {{ParentInvitationTable}}_ended on {{schema}}.{{ParentInvitationTable}} ((coalesce(ended_at, expires_at)));
            revoke all on table {{schema}}.{{ParentInvitationTable}} from public;
            -- p_key as a column of p_type spells it, so two spellings of one value ('01' and 1) are one key: only for a type
            -- whose every value has one text spelling. Null for a key that isn't one of the type's values.
            create or replace function {{schema}}.levee_key_spelled(p_key text, p_type regtype, p_deterministic boolean) returns text language plpgsql stable
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_spelled text;
              begin
                if p_type in ('text'::regtype, 'character varying'::regtype) then
                  if not p_deterministic then
                    raise exception 'A key compared by a nondeterministic collation has more than one spelling of a value' using errcode = '0A000';
                  end if;
                  return p_key;
                end if;
                if p_type not in ('uuid'::regtype, 'smallint'::regtype, 'integer'::regtype, 'bigint'::regtype) then
                  raise exception 'A key of type % has more than one spelling of a value', p_type using errcode = '0A000';
                end if;
                if not pg_catalog.pg_input_is_valid(p_key, p_type::text) then
                  return null;
                end if;
                execute format('select ($1::%s)::text', p_type) into v_spelled using p_key;
                return v_spelled;
              end $$;
            -- p_parent as the declared parent column spells it, as given where none is declared; refused where it's no value of the column's type.
            create or replace function {{schema}}.levee_parent_key(p_parent text) returns text language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_type regtype;
              declare v_deterministic boolean;
              declare v_key text;
              begin
                select a.atttypid::regtype, coalesce(c.collisdeterministic, true) into v_type, v_deterministic
                  from {{schema}}.{{ScopeParentsSourceTable}} s
                  join pg_catalog.pg_attribute a on a.attrelid = s.relation and a.attname = s.parent_column
                  left join pg_catalog.pg_collation c on c.oid = a.attcollation;
                if coalesce(p_parent, '') = '' then
                  raise exception 'A parent is named' using errcode = '22023';
                end if;
                if v_type is null then
                  return p_parent;
                end if;
                v_key := {{schema}}.levee_key_spelled(p_parent, v_type, v_deterministic);
                if coalesce(v_key, '') = '' then
                  raise exception 'invalid input syntax for the parent column''s type %: "%"', v_type, p_parent using errcode = '22P02';
                end if;
                return v_key;
              end $$;
            -- p_partition as the declared partition column spells it, or as it's given where none is declared or it's no value of it.
            create or replace function {{schema}}.levee_partition_key(p_partition text) returns text language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_type regtype;
              declare v_deterministic boolean;
              begin
                select a.atttypid::regtype, coalesce(c.collisdeterministic, true) into v_type, v_deterministic
                  from {{schema}}.{{ScopeParentsSourceTable}} s
                  join pg_catalog.pg_attribute a on a.attrelid = s.relation and a.attname = s.partition_column
                  left join pg_catalog.pg_collation c on c.oid = a.attcollation;
                if v_type is null or not v_deterministic or v_type not in ('text'::regtype, 'character varying'::regtype, 'uuid'::regtype, 'smallint'::regtype, 'integer'::regtype,
                    'bigint'::regtype) then
                  return p_partition;
                end if;
                return coalesce({{schema}}.levee_key_spelled(p_partition, v_type, true), p_partition);
              end $$;
            -- One change to a parent's memberships at a time, until its transaction ends.
            create or replace function {{schema}}.levee_parent_membership_turn(p_parent text) returns void language sql volatile
              set search_path = {{schema}}, pg_temp
              as $$ select pg_advisory_xact_lock(hashtextextended('{{ParentMembershipTable}}:' || p_parent, 0)) $$;
            -- Whether p_partition has a holder of p_top, its own or through its parent's membership.
            create or replace function {{schema}}.levee_membership_top_held(p_partition text, p_top text) returns boolean language sql stable
              set search_path = {{schema}}, pg_temp
              as $$ select exists (select 1 from {{schema}}.{{MembershipTable}} m where m.partition = p_partition and m.role = p_top)
                or exists (select 1 from {{schema}}.{{ScopeParentTable}} p join {{schema}}.{{ParentMembershipTable}} g on g.parent = p.parent
                           where p.partition = {{schema}}.levee_partition_key(p_partition) and g.role = p_top) $$;
            -- A member's role in the transaction's partition, its own and the one its parent's membership gives, pinning the
            -- transaction to the partition where either is found, and its parent (none included), in
            -- one look at the mapping: a write holds its own row, the mapping's and the parent's membership row for share, so a
            -- revoke or a move waits for its commit. levee.member_inherited says the role is the parent's alone.
            create or replace function {{schema}}.levee_membership_pin_inherited() returns table (o_role text, o_parent_role text)
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text := split_part(coalesce(current_setting('levee.scope', true), ''), '{{WorkScope.PartitionSeparator}}', 1);
              declare v_subject text := coalesce(current_setting('levee.subject', true), '');
              declare v_write boolean := current_setting('transaction_read_only') <> 'on';
              declare v_role text;
              declare v_parent text;
              declare v_parent_role text;
              begin
                if coalesce(current_setting('levee.membered', true), '') <> 'on' or {{schema}}.levee_platform() or v_partition = '' or v_subject = '' then
                  return query select null::text, null::text;
                  return;
                end if;
                if v_write then
                  select m.role into v_role from {{schema}}.{{MembershipTable}} m where m.partition = v_partition and m.subject = v_subject for share;
                else
                  select m.role into v_role from {{schema}}.{{MembershipTable}} m where m.partition = v_partition and m.subject = v_subject;
                end if;
                -- A founding takes the mapping's lock before it reads the mapping, as levee_membership_found does again.
                if coalesce(current_setting('levee.joining', true), '') = 'found' then
                  perform pg_advisory_xact_lock_shared(hashtextextended('{{ScopeParentTable}}:' || {{schema}}.levee_partition_key(v_partition), 0));
                end if;
                if v_write then
                  select p.parent into v_parent from {{schema}}.{{ScopeParentTable}} p where p.partition = v_partition for share;
                else
                  select p.parent into v_parent from {{schema}}.{{ScopeParentTable}} p where p.partition = v_partition;
                end if;
                if v_parent is not null then
                  if v_write then
                    select g.role into v_parent_role from {{schema}}.{{ParentMembershipTable}} g where g.parent = v_parent and g.subject = v_subject for share;
                  else
                    select g.role into v_parent_role from {{schema}}.{{ParentMembershipTable}} g where g.parent = v_parent and g.subject = v_subject;
                  end if;
                end if;
                perform set_config('levee.parent', '{{PinnedParent}}' || coalesce(v_parent, ''), true);
                if v_role is not null or v_parent_role is not null then
                  perform set_config('levee.member', '{{PinnedMember}}' || v_partition, true);
                  perform set_config('levee.member_inherited', case when v_role is null then 'on' else '' end, true);
                end if;
                return query select v_role, v_parent_role;
              end $$;
            -- A member's role at p_parent's level, pinning the transaction to that parent: a write after the parent's turn, its row
            -- held for share; null, pinning nothing, where they hold none or the transaction isn't a member's at no partition.
            create or replace function {{schema}}.levee_parent_membership_pin(p_parent text) returns text language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_subject text := coalesce(current_setting('levee.subject', true), '');
              declare v_parent text;
              declare v_role text;
              begin
                if coalesce(current_setting('levee.membered', true), '') <> 'on' or {{schema}}.levee_platform()
                  or coalesce(current_setting('levee.scope', true), '') <> '' or v_subject = '' then
                  return null;
                end if;
                v_parent := {{schema}}.levee_parent_key(p_parent);
                if current_setting('transaction_read_only') = 'on' then
                  select g.role into v_role from {{schema}}.{{ParentMembershipTable}} g where g.parent = v_parent and g.subject = v_subject;
                else
                  perform {{schema}}.levee_parent_membership_turn(v_parent);
                  select g.role into v_role from {{schema}}.{{ParentMembershipTable}} g where g.parent = v_parent and g.subject = v_subject for share;
                end if;
                if v_role is not null then
                  perform set_config('levee.parent', '{{PinnedParent}}' || v_parent, true);
                  perform set_config('levee.parent_member', '{{PinnedParent}}' || v_parent, true);
                end if;
                return v_role;
              end $$;
            -- The parent a member's transaction at its level is pinned to: refused for any other.
            create or replace function {{schema}}.levee_parent_membership_parent(p_write boolean) returns text language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_pinned text := coalesce(current_setting('levee.parent_member', true), '');
              begin
                if coalesce(current_setting('levee.membered', true), '') <> 'on' or {{schema}}.levee_platform()
                  or coalesce(current_setting('levee.scope', true), '') <> '' or length(v_pinned) <= {{PinnedParent.Length}}
                  or v_pinned <> coalesce(current_setting('levee.parent', true), '') then
                  raise exception 'A parent''s members are reached by its member, at its level' using errcode = '42501';
                end if;
                if p_write and current_setting('transaction_read_only') = 'on' then
                  raise exception 'A parent''s membership is changed in a write' using errcode = '25006';
                end if;
                return substr(v_pinned, {{PinnedParent.Length + 1}});
              end $$;
            -- A parent's members, its memberships changed and its invitations made, listed and revoked, by the parent's spelled key:
            -- what a member's call at its level and the platform's naming the parent both do, so they hold one rule. Neither
            -- checks who calls nor takes the parent's turn, so they're granted to no one.
            create or replace function {{schema}}.levee_parent_members_of(p_parent text) returns table (subject text, role text) language sql stable
              set search_path = {{schema}}, pg_temp
              as $$ select g.subject, g.role from {{schema}}.{{ParentMembershipTable}} g where g.parent = p_parent order by g.subject $$;
            -- p_subject a member of p_parent as p_role, leaving it a holder of p_top.
            create or replace function {{schema}}.levee_parent_membership_set(p_parent text, p_subject text, p_role text, p_top text) returns void language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if coalesce(p_subject, '') = '' or coalesce(p_role, '') = '' or coalesce(p_top, '') = '' then
                  raise exception 'A membership names a subject and a role' using errcode = '22023';
                end if;
                insert into {{schema}}.{{ParentMembershipTable}} as g (parent, subject, role) values (p_parent, p_subject, p_role)
                  on conflict (parent, subject) do update set role = excluded.role,
                    granted_at = case when g.role = excluded.role then g.granted_at else now() end;
                if not exists (select 1 from {{schema}}.{{ParentMembershipTable}} g where g.parent = p_parent and g.role = p_top) then
                  raise exception 'The parent would have no %', p_top using errcode = '{{LastOwnerState}}';
                end if;
              end $$;
            -- p_subject no longer a member of p_parent: false when it wasn't one; refused where it was the last holder of p_top.
            create or replace function {{schema}}.levee_parent_membership_unset(p_parent text, p_subject text, p_top text) returns boolean language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_was text;
              begin
                if coalesce(p_subject, '') = '' or coalesce(p_top, '') = '' then
                  raise exception 'A membership names a subject' using errcode = '22023';
                end if;
                delete from {{schema}}.{{ParentMembershipTable}} g where g.parent = p_parent and g.subject = p_subject returning g.role into v_was;
                if v_was = p_top and not exists (select 1 from {{schema}}.{{ParentMembershipTable}} g where g.parent = p_parent and g.role = p_top) then
                  raise exception 'The parent would have no %', p_top using errcode = '{{LastOwnerState}}';
                end if;
                return v_was is not null;
              end $$;
            -- The pending invitation to p_canonical at p_parent, its address's turn held until the transaction ends.
            create or replace function {{schema}}.levee_parent_invitation_pending(p_parent text, p_canonical text) returns uuid language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_id uuid;
              begin
                perform pg_advisory_xact_lock(hashtextextended('{{ParentInvitationTable}}:' || p_parent || ':' || coalesce(p_canonical, ''), 0));
                select i.id into v_id from {{schema}}.{{ParentInvitationTable}} i where i.parent = p_parent and i.canonical = p_canonical and i.state = 'pending'
                  for update;
                return v_id;
              end $$;
            create or replace function {{schema}}.levee_parent_invitation_put(p_parent text, p_id uuid, p_address text, p_canonical text, p_role text, p_expires timestamptz)
              returns table (o_id uuid, o_invited_at timestamptz) language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_subject text := coalesce(current_setting('levee.subject', true), '');
              begin
                if v_subject = '' or coalesce(p_role, '') = '' or coalesce(p_canonical, '') = '' or p_expires is null then
                  raise exception 'An invitation names its caller, an address, a role and its expiry' using errcode = '22023';
                end if;
                return query
                  with invited as (
                    insert into {{schema}}.{{ParentInvitationTable}} as i (id, parent, address, canonical, role, invited_by, expires_at)
                      values (p_id, p_parent, p_address, p_canonical, p_role, v_subject, p_expires)
                      on conflict (parent, canonical) where state = 'pending' do update
                        set address = excluded.address, role = excluded.role, invited_by = excluded.invited_by, invited_at = now(),
                          expires_at = excluded.expires_at
                      returning i.id, i.invited_at)
                  select invited.id, invited.invited_at from invited;
              end $$;
            create or replace function {{schema}}.levee_parent_invitation_end(p_parent text, p_id uuid) returns boolean language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                update {{schema}}.{{ParentInvitationTable}} i set state = 'revoked', ended_at = now(), ended_by = coalesce(current_setting('levee.subject', true), '')
                  where i.id = p_id and i.parent = p_parent and i.state = 'pending';
                return found;
              end $$;
            create or replace function {{schema}}.levee_parent_invitations_of(p_parent text)
              returns table (id uuid, address text, role text, invited_by text, invited_at timestamptz, expires_at timestamptz, state text, ended_at timestamptz)
              language sql stable
              set search_path = {{schema}}, pg_temp
              as $$ select i.id, i.address, i.role, i.invited_by, i.invited_at, i.expires_at,
                    case when i.state = 'pending' and i.expires_at <= now() then 'expired' else i.state end, i.ended_at
                  from {{schema}}.{{ParentInvitationTable}} i where i.parent = p_parent
                  order by i.invited_at desc, i.id $$;
            create or replace function {{schema}}.levee_parent_membership_list() returns table (subject text, role text) language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                return query select * from {{schema}}.levee_parent_members_of({{schema}}.levee_parent_membership_parent(false));
              end $$;
            -- p_subject a member of the pinned parent as p_role, leaving it a holder of p_top. Its turn was taken as the write was pinned.
            create or replace function {{schema}}.levee_parent_membership_grant(p_subject text, p_role text, p_top text) returns void language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_parent_membership_set({{schema}}.levee_parent_membership_parent(true), p_subject, p_role, p_top);
              end $$;
            -- p_subject no longer a member of the pinned parent, its turn taken as it was pinned: false when it wasn't one.
            create or replace function {{schema}}.levee_parent_membership_revoke(p_subject text, p_top text) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                return {{schema}}.levee_parent_membership_unset({{schema}}.levee_parent_membership_parent(true), p_subject, p_top);
              end $$;
            -- The calling member's own parents: only in a member's transaction at no partition and no parent.
            create or replace function {{schema}}.levee_parent_membership_mine() returns table (parent text, role text) language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select g.parent, g.role from {{schema}}.{{ParentMembershipTable}} g
                    where coalesce(current_setting('levee.membered', true), '') = 'on'
                      and coalesce(current_setting('levee.scope', true), '') = '' and not {{schema}}.levee_platform()
                      and coalesce(current_setting('levee.parent_member', true), '') = ''
                      and g.subject = coalesce(current_setting('levee.subject', true), '')
                    order by g.parent $$;
            -- p_subject the first member of p_parent, as p_top: from a platform write (the one that makes the parent's row), after
            -- the parent's turn, refused where it has a member.
            create or replace function {{schema}}.levee_parent_membership_found(p_parent text, p_subject text, p_top text) returns text language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_parent text;
              begin
                if not {{schema}}.levee_platform() then
                  raise exception 'A parent''s first member is made by the platform''s write' using errcode = '42501';
                end if;
                if current_setting('transaction_read_only') = 'on' then
                  raise exception 'A parent''s first member is made in a write' using errcode = '25006';
                end if;
                if coalesce(p_subject, '') = '' or coalesce(p_top, '') = '' then
                  raise exception 'A membership names a subject and a role' using errcode = '22023';
                end if;
                v_parent := {{schema}}.levee_parent_key(p_parent);
                perform {{schema}}.levee_parent_membership_turn(v_parent);
                if exists (select 1 from {{schema}}.{{ParentMembershipTable}} g where g.parent = v_parent) then
                  raise exception 'The parent % has its members', v_parent using errcode = '{{TakenState}}';
                end if;
                insert into {{schema}}.{{ParentMembershipTable}} (parent, subject, role) values (v_parent, p_subject, p_top);
                return v_parent;
              end $$;
            -- The pending invitation to p_canonical at the pinned parent, its address's turn held until the transaction ends.
            create or replace function {{schema}}.levee_parent_invitation_slot(p_canonical text) returns uuid language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                return {{schema}}.levee_parent_invitation_pending({{schema}}.levee_parent_membership_parent(true), p_canonical);
              end $$;
            create or replace function {{schema}}.levee_parent_invitation_invite(p_id uuid, p_address text, p_canonical text, p_role text, p_expires timestamptz)
              returns table (o_id uuid, o_invited_at timestamptz) language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                return query select * from {{schema}}.levee_parent_invitation_put({{schema}}.levee_parent_membership_parent(true), p_id, p_address, p_canonical, p_role, p_expires);
              end $$;
            create or replace function {{schema}}.levee_parent_invitation_revoke(p_id uuid) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                return {{schema}}.levee_parent_invitation_end({{schema}}.levee_parent_membership_parent(true), p_id);
              end $$;
            create or replace function {{schema}}.levee_parent_invitation_list()
              returns table (id uuid, address text, role text, invited_by text, invited_at timestamptz, expires_at timestamptz, state text, ended_at timestamptz)
              language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                return query select * from {{schema}}.levee_parent_invitations_of({{schema}}.levee_parent_membership_parent(false));
              end $$;
            -- p_parent as its column spells it, named by the platform's transaction (0.12.0): refused in any other, and a change
            -- in a read. A write takes the parent's turn, as a member's is taken as it's pinned, before its address's or its rows.
            create or replace function {{schema}}.levee_parent_admin(p_parent text, p_write boolean) returns text language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_parent text;
              begin
                if not {{schema}}.levee_platform() then
                  raise exception 'A parent named by its key is administered by the platform''s operation' using errcode = '42501';
                end if;
                if p_write and current_setting('transaction_read_only') = 'on' then
                  raise exception 'A parent''s membership is changed in a write' using errcode = '25006';
                end if;
                v_parent := {{schema}}.levee_parent_key(p_parent);
                if p_write then
                  perform {{schema}}.levee_parent_membership_turn(v_parent);
                end if;
                return v_parent;
              end $$;
            create or replace function {{schema}}.levee_parent_membership_admin_list(p_parent text) returns table (subject text, role text) language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                return query select * from {{schema}}.levee_parent_members_of({{schema}}.levee_parent_admin(p_parent, false));
              end $$;
            create or replace function {{schema}}.levee_parent_membership_admin_grant(p_parent text, p_subject text, p_role text, p_top text) returns void language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_parent_membership_set({{schema}}.levee_parent_admin(p_parent, true), p_subject, p_role, p_top);
              end $$;
            create or replace function {{schema}}.levee_parent_membership_admin_revoke(p_parent text, p_subject text, p_top text) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                return {{schema}}.levee_parent_membership_unset({{schema}}.levee_parent_admin(p_parent, true), p_subject, p_top);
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
            create or replace function {{schema}}.levee_parent_invitation_admin_invite(p_parent text, p_id uuid, p_address text, p_canonical text, p_role text, p_expires timestamptz)
              returns table (o_id uuid, o_invited_at timestamptz) language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                return query select * from {{schema}}.levee_parent_invitation_put({{schema}}.levee_parent_admin(p_parent, true), p_id, p_address, p_canonical, p_role, p_expires);
              end $$;
            create or replace function {{schema}}.levee_parent_invitation_admin_revoke(p_parent text, p_id uuid) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                return {{schema}}.levee_parent_invitation_end({{schema}}.levee_parent_admin(p_parent, true), p_id);
              end $$;
            create or replace function {{schema}}.levee_parent_invitation_admin_list(p_parent text)
              returns table (id uuid, address text, role text, invited_by text, invited_at timestamptz, expires_at timestamptz, state text, ended_at timestamptz)
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                return query select * from {{schema}}.levee_parent_invitations_of({{schema}}.levee_parent_admin(p_parent, false));
              end $$;
            -- The caller a member of p_parent by the pending invitation to one of p_addresses it names, of the declared p_roles, the
            -- highest first, after the parent's turn; refused where none does, and where it would leave the parent with no p_top.
            -- A member already keeps their role, and the invitation to them is accepted.
            create or replace function {{schema}}.levee_parent_invitation_accept(p_parent text, p_addresses text[], p_roles text[], p_top text)
              returns table (o_role text, o_joined boolean) language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_subject text := coalesce(current_setting('levee.subject', true), '');
              declare v_parent text;
              declare v_role text;
              declare v_id uuid;
              declare v_invited text;
              begin
                if coalesce(current_setting('levee.membered', true), '') <> 'on' or coalesce(current_setting('levee.joining', true), '') <> 'invited'
                  or {{schema}}.levee_platform() or coalesce(current_setting('levee.scope', true), '') <> '' or v_subject = '' then
                  raise exception 'A parent is joined by a person''s joining write at its level' using errcode = '42501';
                end if;
                if current_setting('transaction_read_only') = 'on' then
                  raise exception 'A parent is joined in a write' using errcode = '25006';
                end if;
                if coalesce(p_top, '') = '' or p_roles is null then
                  raise exception 'A parent is joined as a declared role' using errcode = '22023';
                end if;
                v_parent := {{schema}}.levee_parent_key(p_parent);
                perform {{schema}}.levee_parent_membership_turn(v_parent);
                select g.role into v_role from {{schema}}.{{ParentMembershipTable}} g where g.parent = v_parent and g.subject = v_subject for share;
                if v_role is null then
                  select i.id, i.role into v_id, v_invited from {{schema}}.{{ParentInvitationTable}} i
                    where i.parent = v_parent and i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending'
                      and i.expires_at > clock_timestamp() and i.role = any (p_roles)
                    order by array_position(p_roles, i.role), i.invited_at desc limit 1 for update;
                  if v_id is null then
                    raise exception 'No invitation to the parent % names the caller', v_parent using errcode = '{{UninvitedState}}';
                  end if;
                  insert into {{schema}}.{{ParentMembershipTable}} (parent, subject, role) values (v_parent, v_subject, v_invited);
                  if not exists (select 1 from {{schema}}.{{ParentMembershipTable}} g where g.parent = v_parent and g.role = p_top) then
                    raise exception 'The parent would have no %', p_top using errcode = '{{LastOwnerState}}';
                  end if;
                end if;
                update {{schema}}.{{ParentInvitationTable}} i set state = 'accepted', ended_at = clock_timestamp(), ended_by = v_subject
                  where i.parent = v_parent and i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending' and i.expires_at > clock_timestamp();
                perform set_config('levee.parent', '{{PinnedParent}}' || v_parent, true);
                perform set_config('levee.parent_member', '{{PinnedParent}}' || v_parent, true);
                return query select coalesce(v_role, v_invited), v_role is null;
              end $$;
            -- The pending invitations to p_addresses (the calling person's verified ones, canonical), at every parent.
            create or replace function {{schema}}.levee_parent_invitation_mine(p_addresses text[])
              returns table (id uuid, parent text, role text, expires_at timestamptz) language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_invitation_own(false);
                return query select i.id, i.parent, i.role, i.expires_at from {{schema}}.{{ParentInvitationTable}} i
                  where i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending' and i.expires_at > now()
                  order by i.invited_at desc, i.id;
              end $$;
            create or replace function {{schema}}.levee_parent_invitation_decline(p_id uuid, p_addresses text[]) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_invitation_own(true);
                update {{schema}}.{{ParentInvitationTable}} i set state = 'declined', ended_at = now(), ended_by = current_setting('levee.subject', true)
                  where i.id = p_id and i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending' and i.expires_at > now();
                return found;
              end $$;
            revoke all on function {{schema}}.levee_key_spelled(text, regtype, boolean) from public;
            revoke all on function {{schema}}.levee_parent_key(text) from public;
            revoke all on function {{schema}}.levee_partition_key(text) from public;
            revoke all on function {{schema}}.levee_parent_membership_turn(text) from public;
            revoke all on function {{schema}}.levee_membership_top_held(text, text) from public;
            {{string.Join("\n", ParentMembershipFunctions(schema).Select(f => $"revoke all on function {f} from public;"))}}
            revoke all on function {{schema}}.levee_parent_membership_parent(boolean) from public;
            revoke all on function {{schema}}.levee_parent_members_of(text) from public;
            revoke all on function {{schema}}.levee_parent_membership_set(text, text, text, text) from public;
            revoke all on function {{schema}}.levee_parent_membership_unset(text, text, text) from public;
            revoke all on function {{schema}}.levee_parent_invitation_pending(text, text) from public;
            revoke all on function {{schema}}.levee_parent_invitation_put(text, uuid, text, text, text, timestamptz) from public;
            revoke all on function {{schema}}.levee_parent_invitation_end(text, uuid) from public;
            revoke all on function {{schema}}.levee_parent_invitations_of(text) from public;
            revoke all on function {{schema}}.levee_parent_admin(text, boolean) from public;
            {{string.Join("\n", ParentAdminFunctions(schema).Select(f => $"revoke all on function {f} from public;"))}}
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", ParentMembershipFunctions(schema).Concat(ParentAdminFunctions(schema)))}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>The functions the runtime role reaches a parent's memberships and invitations, and inherited roles, through.</summary>
    internal static string[] ParentMembershipFunctions(string schema) =>
    [
        $"{schema}.levee_membership_pin_inherited()", $"{schema}.levee_parent_membership_pin(text)", $"{schema}.levee_parent_membership_list()",
        $"{schema}.levee_parent_membership_grant(text, text, text)", $"{schema}.levee_parent_membership_revoke(text, text)",
        $"{schema}.levee_parent_membership_mine()", $"{schema}.levee_parent_membership_found(text, text, text)",
        $"{schema}.levee_parent_invitation_slot(text)", $"{schema}.levee_parent_invitation_invite(uuid, text, text, text, timestamptz)",
        $"{schema}.levee_parent_invitation_revoke(uuid)", $"{schema}.levee_parent_invitation_list()",
        $"{schema}.levee_parent_invitation_accept(text, text[], text[], text)", $"{schema}.levee_parent_invitation_mine(text[])",
        $"{schema}.levee_parent_invitation_decline(uuid, text[])",
    ];

    /// <summary>The functions the runtime role reaches a parent's memberships and invitations through, named by the platform (0.12.0).</summary>
    internal static string[] ParentAdminFunctions(string schema) =>
    [
        $"{schema}.levee_parent_membership_admin_list(text)", $"{schema}.levee_parent_membership_admin_grant(text, text, text, text)",
        $"{schema}.levee_parent_membership_admin_revoke(text, text, text)", $"{schema}.levee_parent_invitation_admin_slot(text, text)",
        $"{schema}.levee_parent_invitation_admin_invite(text, uuid, text, text, text, timestamptz)",
        $"{schema}.levee_parent_invitation_admin_revoke(text, uuid)", $"{schema}.levee_parent_invitation_admin_list(text)",
    ];
}
