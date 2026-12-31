namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>Who belongs to each parent (an organization), with which roles, reaching every partition under it.</summary>
    internal const string ParentMembershipTable = "levee_parent_membership";

    /// <summary>
    /// Membership at a parent's level (0.10.0): a parent's members, each reaching every partition under it with their roles
    /// there (a set since 0.25.0; its invitations are Levee.Invitations'). A member's operation at the parent's level, naming it, is pinned to their membership of it
    /// (<c>levee.parent_member</c>), a write after the parent's turn, so its changes take turns and a revoke waits for it; a
    /// partition's member transaction is pinned to its own roles and those its parent's membership gives, kept apart
    /// (<c>levee_membership_pin_inherited</c>), the mapping row and the parent's membership row held for share in a write, so
    /// a move and a revoke wait for its commit. Every parent key is compared as the declared parent column spells it.
    /// </summary>
    private static string ParentMembership(string schema) => $$"""
            create table if not exists {{schema}}.{{ParentMembershipTable}} (
              parent text not null check (parent <> ''),
              subject text not null check (subject <> ''),
              declared_roles text[] not null,
              tenant_roles uuid[] not null default '{}',
              granted_at timestamptz not null default now(),
              primary key (parent, subject),
              constraint {{ParentMembershipTable}}_roles check ({{RolesHeld}})
            );
            {{TenantRolesColumn($"{schema}.{ParentMembershipTable}")}}
            {{RolesFromRole($"{schema}.{ParentMembershipTable}", $"{ParentMembershipTable}_roles")}}
            create index if not exists {{ParentMembershipTable}}_subject on {{schema}}.{{ParentMembershipTable}} (subject);
            revoke all on table {{schema}}.{{ParentMembershipTable}} from public;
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
            -- A partition is the transaction's key as it's spelled, as every policy compares it (0.15.0): none is respelled.
            drop function if exists {{schema}}.levee_partition_key(text);
            -- One change to a parent's memberships at a time, until its transaction ends.
            create or replace function {{schema}}.levee_parent_membership_turn(p_parent text) returns void language sql volatile
              set search_path = {{schema}}, pg_temp
              as $$ select pg_advisory_xact_lock(hashtextextended('{{ParentMembershipTable}}:' || p_parent, 0)) $$;
            -- Whether p_partition has a holder of p_top, its own or through its parent's membership.
            create or replace function {{schema}}.levee_membership_top_held(p_partition text, p_top text) returns boolean language sql stable
              set search_path = {{schema}}, pg_temp
              as $$ select exists (select 1 from {{schema}}.{{MembershipTable}} m where m.partition = p_partition and p_top = any (m.declared_roles))
                or exists (select 1 from {{schema}}.{{ScopeParentTable}} p join {{schema}}.{{ParentMembershipTable}} g on g.parent = p.parent
                           where p.partition = p_partition and p_top = any (g.declared_roles)) $$;
            -- 0.25.0's shapes, a set of roles where one was: each dropped while it's still the one before, so the next makes it anew.
            {{DroppedWhile($"{schema}.levee_membership_pin_inherited()", "TABLE(o_role text, o_parent_role text)")}}
            {{DroppedWhile($"{schema}.levee_parent_membership_pin(text)", "text")}}
            {{DroppedWhile($"{schema}.levee_parent_members_of(text)", "TABLE(subject text, role text)")}}
            {{DroppedWhile($"{schema}.levee_parent_membership_list()", "TABLE(subject text, role text)")}}
            {{DroppedWhile($"{schema}.levee_parent_membership_mine()", "TABLE(parent text, role text)")}}
            {{DroppedWhile($"{schema}.levee_parent_membership_admin_list(text)", "TABLE(subject text, role text)")}}
            drop function if exists {{schema}}.levee_parent_membership_set(text, text, text, text);
            drop function if exists {{schema}}.levee_parent_membership_grant(text, text, text);
            drop function if exists {{schema}}.levee_parent_membership_admin_grant(text, text, text, text);
            -- A member's roles in the transaction's partition, their own and those their parent's membership gives, kept apart,
            -- pinning the transaction to the partition where either is found, and its parent (none included), in one look at the
            -- mapping: a write holds its own row, the mapping's and the parent's membership row for share, so a revoke, a change of
            -- roles or a move waits for its commit. Of their tenant roles, those granting here (their own homed at the partition or
            -- its parent, their parent's homed at the parent), and the words those grant, each role's row held for share in a write
            -- too, so an edit or a removal waits for it. levee.member_inherited says the roles are the parent's alone.
            create or replace function {{schema}}.levee_membership_pin_inherited()
              returns table (o_roles text[], o_parent_roles text[], o_tenant_roles uuid[], o_parent_tenant_roles uuid[], o_tenant_access text[])
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text := split_part(coalesce(current_setting('levee.scope', true), ''), '{{WorkScope.PartitionSeparator}}', 1);
              declare v_subject text := coalesce(current_setting('levee.subject', true), '');
              declare v_write boolean := current_setting('transaction_read_only') <> 'on';
              declare v_roles text[];
              declare v_tenant uuid[];
              declare v_parent text;
              declare v_parent_roles text[];
              declare v_parent_tenant uuid[];
              begin
                if coalesce(current_setting('levee.membered', true), '') <> 'on' or {{schema}}.levee_platform() or v_partition = '' or v_subject = '' then
                  return query select null::text[], null::text[], '{}'::uuid[], '{}'::uuid[], '{}'::text[];
                  return;
                end if;
                if v_write then
                  select m.declared_roles, m.tenant_roles into v_roles, v_tenant from {{schema}}.{{MembershipTable}} m where m.partition = v_partition and m.subject = v_subject for share;
                else
                  select m.declared_roles, m.tenant_roles into v_roles, v_tenant from {{schema}}.{{MembershipTable}} m where m.partition = v_partition and m.subject = v_subject;
                end if;
                -- A founding takes the mapping's lock before it reads the mapping, as levee_membership_found does again.
                if coalesce(current_setting('levee.joining', true), '') = 'found' then
                  perform pg_advisory_xact_lock_shared(hashtextextended('{{ScopeParentTable}}:' || v_partition, 0));
                end if;
                if v_write then
                  select p.parent into v_parent from {{schema}}.{{ScopeParentTable}} p where p.partition = v_partition for share;
                else
                  select p.parent into v_parent from {{schema}}.{{ScopeParentTable}} p where p.partition = v_partition;
                end if;
                if v_parent is not null then
                  if v_write then
                    select g.declared_roles, g.tenant_roles into v_parent_roles, v_parent_tenant from {{schema}}.{{ParentMembershipTable}} g where g.parent = v_parent and g.subject = v_subject for share;
                  else
                    select g.declared_roles, g.tenant_roles into v_parent_roles, v_parent_tenant from {{schema}}.{{ParentMembershipTable}} g where g.parent = v_parent and g.subject = v_subject;
                  end if;
                end if;
                v_tenant := coalesce(v_tenant, '{}');
                v_parent_tenant := coalesce(v_parent_tenant, '{}');
                if cardinality(v_tenant) + cardinality(v_parent_tenant) > 0 then
                  if v_write then
                    perform 1 from {{schema}}.{{TenantRoleTable}} r
                      where (r.id = any (v_tenant) and (r.partition = v_partition or r.parent = v_parent)) or (r.id = any (v_parent_tenant) and r.parent = v_parent)
                      order by r.id for share;
                  end if;
                  v_tenant := array(select r.id from {{schema}}.{{TenantRoleTable}} r
                    where r.id = any (v_tenant) and (r.partition = v_partition or r.parent = v_parent) order by r.id);
                  v_parent_tenant := array(select r.id from {{schema}}.{{TenantRoleTable}} r where r.id = any (v_parent_tenant) and r.parent = v_parent order by r.id);
                end if;
                perform set_config('levee.parent', '{{PinnedParent}}' || coalesce(v_parent, ''), true);
                if v_roles is not null or v_parent_roles is not null then
                  perform set_config('levee.member', '{{PinnedMember}}' || v_partition, true);
                  perform set_config('levee.member_inherited', case when v_roles is null then 'on' else '' end, true);
                end if;
                return query select v_roles, v_parent_roles, v_tenant, v_parent_tenant, case when cardinality(v_tenant) + cardinality(v_parent_tenant) = 0 then '{}'::text[]
                  else array(select distinct a from {{schema}}.{{TenantRoleTable}} r cross join lateral unnest(r.access) a where r.id = any (v_tenant || v_parent_tenant) order by a) end;
              end $$;
            -- A member's roles at p_parent's level, pinning the transaction to that parent: a write after the parent's turn, its row
            -- held for share; null, pinning nothing, where they hold none or the transaction isn't a member's at no partition. Of
            -- their tenant roles, the parent's, and the words those grant, each role's row held for share in a write.
            create or replace function {{schema}}.levee_parent_membership_pin(p_parent text)
              returns table (o_roles text[], o_tenant_roles uuid[], o_tenant_access text[])
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_subject text := coalesce(current_setting('levee.subject', true), '');
              declare v_parent text;
              declare v_roles text[];
              declare v_tenant uuid[];
              begin
                if coalesce(current_setting('levee.membered', true), '') <> 'on' or {{schema}}.levee_platform()
                  or coalesce(current_setting('levee.scope', true), '') <> '' or v_subject = '' then
                  return query select null::text[], '{}'::uuid[], '{}'::text[];
                  return;
                end if;
                v_parent := {{schema}}.levee_parent_key(p_parent);
                if current_setting('transaction_read_only') = 'on' then
                  select g.declared_roles, g.tenant_roles into v_roles, v_tenant from {{schema}}.{{ParentMembershipTable}} g where g.parent = v_parent and g.subject = v_subject;
                else
                  perform {{schema}}.levee_parent_membership_turn(v_parent);
                  select g.declared_roles, g.tenant_roles into v_roles, v_tenant from {{schema}}.{{ParentMembershipTable}} g where g.parent = v_parent and g.subject = v_subject for share;
                  perform 1 from {{schema}}.{{TenantRoleTable}} r where r.id = any (coalesce(v_tenant, '{}')) and r.parent = v_parent order by r.id for share;
                end if;
                v_tenant := array(select r.id from {{schema}}.{{TenantRoleTable}} r where r.id = any (coalesce(v_tenant, '{}')) and r.parent = v_parent order by r.id);
                if v_roles is not null then
                  perform set_config('levee.parent', '{{PinnedParent}}' || v_parent, true);
                  perform set_config('levee.parent_member', '{{PinnedParent}}' || v_parent, true);
                end if;
                return query select v_roles, v_tenant,
                  array(select distinct a from {{schema}}.{{TenantRoleTable}} r cross join lateral unnest(r.access) a where r.id = any (v_tenant) order by a);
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
            -- A parent's members and its memberships changed, by the parent's spelled key:
            -- what a member's call at its level and the platform's naming the parent both do, so they hold one rule. Neither
            -- checks who calls nor takes the parent's turn, so they're granted to no one.
            create or replace function {{schema}}.levee_parent_members_of(p_parent text) returns table (subject text, declared_roles text[], tenant_roles uuid[]) language sql stable
              set search_path = {{schema}}, pg_temp
              as $$ select g.subject, g.declared_roles, {{schema}}.levee_tenant_roles_at(p_parent, g.tenant_roles)
                    from {{schema}}.{{ParentMembershipTable}} g where g.parent = p_parent order by g.subject $$;
            -- p_subject a member of p_parent holding p_roles and p_tenant (each a role p_parent defined, held from change until this
            -- commits), the whole set in place of any they held, leaving it a holder of p_top.
            create or replace function {{schema}}.levee_parent_membership_set(p_parent text, p_subject text, p_roles text[], p_tenant uuid[], p_top text) returns void language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_roles text[] := {{schema}}.levee_roles(p_roles, p_tenant);
              declare v_tenant uuid[] := {{schema}}.levee_tenant_ids(p_tenant);
              begin
                if coalesce(p_subject, '') = '' or coalesce(p_top, '') = '' then
                  raise exception 'A membership names a subject and its roles' using errcode = '22023';
                end if;
                if not {{schema}}.levee_tenant_roles_hold(null, p_parent, v_tenant) then
                  raise exception 'A role granted at % isn''t one it defined', p_parent using errcode = '{{RoleUnknownState}}';
                end if;
                insert into {{schema}}.{{ParentMembershipTable}} as g (parent, subject, declared_roles, tenant_roles) values (p_parent, p_subject, v_roles, v_tenant)
                  on conflict (parent, subject) do update set declared_roles = excluded.declared_roles, tenant_roles = excluded.tenant_roles,
                    granted_at = case when g.declared_roles = excluded.declared_roles and g.tenant_roles = excluded.tenant_roles then g.granted_at else now() end;
                if not exists (select 1 from {{schema}}.{{ParentMembershipTable}} g where g.parent = p_parent and p_top = any (g.declared_roles)) then
                  raise exception 'The parent would have no %', p_top using errcode = '{{LastOwnerState}}';
                end if;
              end $$;
            -- p_subject no longer a member of p_parent: false when it wasn't one; refused where it was the last holder of p_top.
            create or replace function {{schema}}.levee_parent_membership_unset(p_parent text, p_subject text, p_top text) returns boolean language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_was text[];
              begin
                if coalesce(p_subject, '') = '' or coalesce(p_top, '') = '' then
                  raise exception 'A membership names a subject' using errcode = '22023';
                end if;
                delete from {{schema}}.{{ParentMembershipTable}} g where g.parent = p_parent and g.subject = p_subject returning g.declared_roles into v_was;
                if p_top = any (v_was) and not exists (select 1 from {{schema}}.{{ParentMembershipTable}} g where g.parent = p_parent and p_top = any (g.declared_roles)) then
                  raise exception 'The parent would have no %', p_top using errcode = '{{LastOwnerState}}';
                end if;
                return v_was is not null;
              end $$;
            create or replace function {{schema}}.levee_parent_membership_list() returns table (subject text, declared_roles text[], tenant_roles uuid[]) language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                return query select * from {{schema}}.levee_parent_members_of({{schema}}.levee_parent_membership_parent(false));
              end $$;
            -- p_subject a member of the pinned parent holding p_roles, leaving it a holder of p_top. Its turn was taken as the write was pinned.
            create or replace function {{schema}}.levee_parent_membership_grant(p_subject text, p_roles text[], p_tenant uuid[], p_top text) returns void language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_parent_membership_set({{schema}}.levee_parent_membership_parent(true), p_subject, p_roles, p_tenant, p_top);
              end $$;
            -- p_subject no longer a member of the pinned parent, its turn taken as it was pinned: false when it wasn't one.
            create or replace function {{schema}}.levee_parent_membership_revoke(p_subject text, p_top text) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                return {{schema}}.levee_parent_membership_unset({{schema}}.levee_parent_membership_parent(true), p_subject, p_top);
              end $$;
            -- The calling member's own parents: only in a member's transaction at no partition and no parent.
            create or replace function {{schema}}.levee_parent_membership_mine() returns table (parent text, declared_roles text[], tenant_roles uuid[]) language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select g.parent, g.declared_roles, {{schema}}.levee_tenant_roles_at(g.parent, g.tenant_roles) from {{schema}}.{{ParentMembershipTable}} g
                    where coalesce(current_setting('levee.membered', true), '') = 'on'
                      and coalesce(current_setting('levee.scope', true), '') = '' and not {{schema}}.levee_platform()
                      and coalesce(current_setting('levee.parent_member', true), '') = ''
                      and g.subject = coalesce(current_setting('levee.subject', true), '')
                    order by g.parent $$;
            -- Every partition the calling member reaches, by a membership of their own (direct) or through a parent they're a
            -- member of, once each, parent named only where it's theirs: only in a member's transaction at no partition and no
            -- parent. A blank key, or one holding the sub-scope separator, is no partition a transaction can be in, so never one. p_partitions
            -- names the ones asked after; otherwise those after the cursor, in one order (their own first, by partition; then by
            -- parent and partition, as "C" compares them) for a page to continue from. Never more than p_limit rows.
            create or replace function {{schema}}.levee_membership_reach(p_partitions text[], p_after_direct boolean, p_after_parent text, p_after_partition text, p_limit integer)
              returns table (partition text, parent text, direct boolean) language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              with me as (
                select coalesce(current_setting('levee.subject', true), '') as subject
                where coalesce(current_setting('levee.membered', true), '') = 'on'
                  and coalesce(current_setting('levee.scope', true), '') = '' and not {{schema}}.levee_platform()
                  and coalesce(current_setting('levee.parent_member', true), '') = '' and not {{schema}}.levee_parent_level()
                  and coalesce(current_setting('levee.subject', true), '') <> ''
              ), reach as (
                select m.partition, g.parent, true as direct
                  from me join {{schema}}.{{MembershipTable}} m on m.subject = me.subject
                  left join {{schema}}.{{ScopeParentTable}} p on p.partition = m.partition
                  left join {{schema}}.{{ParentMembershipTable}} g on g.parent = p.parent and g.subject = me.subject
                union all
                select p.partition, p.parent, false
                  from me join {{schema}}.{{ParentMembershipTable}} g on g.subject = me.subject
                  join {{schema}}.{{ScopeParentTable}} p on p.parent = g.parent
                  where not exists (select 1 from {{schema}}.{{MembershipTable}} m where m.partition = p.partition and m.subject = me.subject)
              ), keyed as (
                select r.partition, r.parent, r.direct, case when r.direct then '' else r.parent end as sort_parent from reach r
                where strpos(r.partition, '{{WorkScope.PartitionSeparator}}') = 0 and r.partition ~ '\S'
              )
              select k.partition, k.parent, k.direct from keyed k
                where case when p_partitions is not null then k.partition = any (p_partitions)
                           when p_after_partition is null then true
                           else (not k.direct, k.sort_parent collate "C", k.partition collate "C")
                                > (not coalesce(p_after_direct, false), coalesce(p_after_parent, '') collate "C", p_after_partition collate "C") end
                order by not k.direct, k.sort_parent collate "C", k.partition collate "C"
                limit greatest(coalesce(p_limit, 0), 0) $$;
            -- p_subject the first member of p_parent, holding p_top: from a platform write (the one that makes the parent's row), after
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
                insert into {{schema}}.{{ParentMembershipTable}} (parent, subject, declared_roles) values (v_parent, p_subject, array[p_top]);
                return v_parent;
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
            create or replace function {{schema}}.levee_parent_membership_admin_list(p_parent text) returns table (subject text, declared_roles text[], tenant_roles uuid[]) language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                return query select * from {{schema}}.levee_parent_members_of({{schema}}.levee_parent_admin(p_parent, false));
              end $$;
            create or replace function {{schema}}.levee_parent_membership_admin_grant(p_parent text, p_subject text, p_roles text[], p_tenant uuid[], p_top text) returns void language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform {{schema}}.levee_parent_membership_set({{schema}}.levee_parent_admin(p_parent, true), p_subject, p_roles, p_tenant, p_top);
              end $$;
            create or replace function {{schema}}.levee_parent_membership_admin_revoke(p_parent text, p_subject text, p_top text) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                return {{schema}}.levee_parent_membership_unset({{schema}}.levee_parent_admin(p_parent, true), p_subject, p_top);
              end $$;
            -- p_parent ended by the platform's write naming it (0.20.0): every member removed, the top role's last holder included,
            -- then its clients revoked and its pending invitations ended where the modules keeping them are installed. Refused,
            -- changing nothing, with what refused it: 'receipts', a credential receipt for a client at it still open; 'partitions',
            -- a partition under it whose only holders of p_top were the parent's. The members go first, waiting for each write a
            -- member of it is pinned to (which holds their row for share, then may change its partition's members): nothing it
            -- takes after could be what such a write waits on. Then the mapping and every partition's members are held from
            -- change (share mode, which a pin's own lock passes), so what's looked at stays as committed until this commits: a
            -- partition moved, or its last direct owner removed counting the parent's, either committed before or waits.
            create or replace function {{schema}}.levee_parent_end(p_parent text, p_top text) returns table (o_refused text, o_detail text)
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_parent text := {{schema}}.levee_parent_admin(p_parent, true);
              declare v_owners integer;
              declare v_unowned text;
              declare v_refused text;
              declare v_detail text;
              declare v_stale text;
              begin
                if coalesce(p_top, '') = '' then
                  raise exception 'A parent is ended naming the top role' using errcode = '22023';
                end if;
                -- Each look after a lock reads what committed while it waited, which a transaction's one snapshot wouldn't.
                if current_setting('transaction_isolation') <> 'read committed' then
                  raise exception 'A parent is ended in a transaction at read committed' using errcode = '25001';
                end if;
                -- By what's installed, never by what a Host composes: a module's rows of the parent outlive it where its part isn't.
                -- levee_parent_invitation is Levee.Invitations' table of a parent's invitations.
                select string_agg(m.module, ' and ') into v_stale from (values
                    ('api_access', to_regclass('{{schema}}.{{RegisteredClientTable}}') is not null and to_regprocedure('{{schema}}.levee_parent_clients_end(text)') is null),
                    ('invitations', to_regclass('{{schema}}.levee_parent_invitation') is not null and to_regprocedure('{{schema}}.levee_parent_invitations_end(text)') is null)
                  ) m(module, stale) where m.stale;
                if v_stale is not null then
                  raise exception 'Levee''s module % keeps rows of the parent % and is installed from before its version 4, so they would outlive it', v_stale, v_parent
                    using errcode = '0A000', hint = 'Fix: as the schema''s owner, run this release''s LeveeSchema.Modules with ' || v_stale
                      || ' among the modules (the Tool of a Host that composes it), then the runtime role''s grants (LeveeSchema.Grants).';
                end if;
                -- A block of its own, so a refusal takes back everything it changed and leaves the write's transaction usable.
                begin
                  with ended as (delete from {{schema}}.{{ParentMembershipTable}} g where g.parent = v_parent returning g.declared_roles)
                    select count(*) filter (where p_top = any (e.declared_roles)) into v_owners from ended e;
                  -- Its roles go with it, before the tables are held, waiting for each write that holds one: a parent founded again
                  -- under the key starts with none, and an id a partition's member still holds grants nothing anywhere.
                  delete from {{schema}}.{{TenantRoleTable}} r where r.parent = v_parent;
                  lock table {{schema}}.{{ScopeParentTable}}, {{schema}}.{{MembershipTable}} in share mode;
                  if to_regprocedure('{{schema}}.levee_parent_clients_end(text)') is not null then
                    perform {{schema}}.levee_parent_clients_end(v_parent);
                  end if;
                  if to_regprocedure('{{schema}}.levee_parent_invitations_end(text)') is not null then
                    perform {{schema}}.levee_parent_invitations_end(v_parent);
                  end if;
                  -- A partition already without a holder through the parent loses none to this.
                  if v_owners > 0 then
                    select string_agg(t.partition, ', ' order by t.partition) into v_unowned from (
                      select p.partition from {{schema}}.{{ScopeParentTable}} p
                        where p.parent = v_parent
                          and not exists (select 1 from {{schema}}.{{MembershipTable}} m where m.partition = p.partition and p_top = any (m.declared_roles))
                        order by p.partition limit {{EndedUnowned}}) t;
                    if v_unowned is not null then
                      raise exception 'partitions' using errcode = '{{ParentHeldState}}', detail = v_unowned;
                    end if;
                  end if;
                exception when sqlstate '{{ParentHeldState}}' then
                  get stacked diagnostics v_refused = message_text, v_detail = pg_exception_detail;
                  return query select v_refused, v_detail;
                  return;
                end;
                return query select null::text, null::text;
              end $$;
            -- The directory (0.18.0): the parents Levee holds a member or a partition of, past p_after in key order, p_limit of them;
            -- and each named parent's members, its first holders of p_top, and its partitions. The platform's to read alone.
            create index if not exists {{ScopeParentTable}}_parent on {{schema}}.{{ScopeParentTable}} (parent);
            create or replace function {{schema}}.levee_parent_directory_keys(p_after text, p_limit integer) returns table (parent text)
              language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if not {{schema}}.levee_platform() then
                  raise exception 'The parents are listed by the platform''s operation' using errcode = '42501';
                end if;
                return query select k.parent from (
                    (select distinct g.parent from {{schema}}.{{ParentMembershipTable}} g where p_after is null or g.parent > p_after order by g.parent limit p_limit)
                    union
                    (select distinct m.parent from {{schema}}.{{ScopeParentTable}} m where p_after is null or m.parent > p_after order by m.parent limit p_limit)
                  ) k order by k.parent limit p_limit;
              end $$;
            create or replace function {{schema}}.levee_parent_directory(p_parents text[], p_top text)
              returns table (parent text, members integer, owners text[], partitions integer)
              language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if not {{schema}}.levee_platform() then
                  raise exception 'The parents are listed by the platform''s operation' using errcode = '42501';
                end if;
                return query select k.parent,
                    (select count(*)::integer from {{schema}}.{{ParentMembershipTable}} g where g.parent = k.parent),
                    array(select g.subject from {{schema}}.{{ParentMembershipTable}} g where g.parent = k.parent and p_top = any (g.declared_roles) order by g.subject limit {{DirectoryOwners}}),
                    (select count(*)::integer from {{schema}}.{{ScopeParentTable}} m where m.parent = k.parent)
                  from unnest(p_parents) k(parent);
              end $$;
            revoke all on function {{schema}}.levee_key_spelled(text, regtype, boolean) from public;
            revoke all on function {{schema}}.levee_parent_key(text) from public;
            revoke all on function {{schema}}.levee_parent_membership_turn(text) from public;
            revoke all on function {{schema}}.levee_membership_top_held(text, text) from public;
            {{string.Join("\n", ParentMembershipFunctions(schema).Select(f => $"revoke all on function {f} from public;"))}}
            revoke all on function {{MembershipReach(schema)}} from public;
            revoke all on function {{schema}}.levee_parent_membership_parent(boolean) from public;
            revoke all on function {{schema}}.levee_parent_members_of(text) from public;
            revoke all on function {{schema}}.levee_parent_membership_set(text, text, text[], uuid[], text) from public;
            revoke all on function {{schema}}.levee_parent_membership_unset(text, text, text) from public;
            revoke all on function {{schema}}.levee_parent_admin(text, boolean) from public;
            {{string.Join("\n", ParentAdminFunctions(schema).Concat(ParentDirectoryFunctions(schema)).Concat(ParentEndFunctions(schema)).Select(f => $"revoke all on function {f} from public;"))}}
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", ParentMembershipFunctions(schema).Concat(ParentAdminFunctions(schema)).Concat(ParentDirectoryFunctions(schema)).Concat(ParentEndFunctions(schema)).Append(MembershipReach(schema)))}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>The functions the runtime role reaches a parent's memberships, and inherited roles, through.</summary>
    internal static string[] ParentMembershipFunctions(string schema) =>
    [
        $"{schema}.levee_membership_pin_inherited()", $"{schema}.levee_parent_membership_pin(text)", $"{schema}.levee_parent_membership_list()",
        $"{schema}.levee_parent_membership_grant(text, text[], uuid[], text)", $"{schema}.levee_parent_membership_revoke(text, text)",
        $"{schema}.levee_parent_membership_mine()", $"{schema}.levee_parent_membership_found(text, text, text)",
    ];

    /// <summary>The function a member's reach is read through, for Levee.Identity's consent page (0.33.0).</summary>
    internal static string MembershipReach(string schema) => $"{schema}.levee_membership_reach(text[], boolean, text, text, integer)";

    /// <summary>The functions the runtime role reaches a parent's memberships through, named by the platform (0.12.0).</summary>
    internal static string[] ParentAdminFunctions(string schema) =>
    [
        $"{schema}.levee_parent_membership_admin_list(text)", $"{schema}.levee_parent_membership_admin_grant(text, text, text[], uuid[], text)",
        $"{schema}.levee_parent_membership_admin_revoke(text, text, text)",
    ];

    /// <summary>The functions the runtime role lists the parents through, from the platform's operation (0.18.0).</summary>
    internal static string[] ParentDirectoryFunctions(string schema) =>
    [
        $"{schema}.levee_parent_directory_keys(text, integer)", $"{schema}.levee_parent_directory(text[], text)",
    ];

    /// <summary>The function the runtime role ends a parent through, named by the platform (0.20.0).</summary>
    internal static string[] ParentEndFunctions(string schema) => [$"{schema}.levee_parent_end(text, text)"];

    /// <summary>
    /// What raises a parent's ending refused while something it can't end holds the parent, classified as
    /// <see cref="LeveeErrors.ParentHeld"/>: raised and caught inside <c>levee_parent_end</c>, which answers it.
    /// </summary>
    internal const string ParentHeldState = "LVP02";

    /// <summary>The most partitions a refused ending names.</summary>
    internal const int EndedUnowned = 10;

    /// <summary>The functions Levee.Invitations (its schema's version 3) lists the parents with a pending invitation through.</summary>
    internal static string[] InvitationDirectoryFunctions(string schema) =>
    [
        $"{schema}.levee_parent_invitation_directory_keys(text, integer)", $"{schema}.levee_parent_invitation_directory(text[])",
    ];

    /// <summary>The most holders of the top role a parent's directory entry names.</summary>
    internal const int DirectoryOwners = 10;
}
