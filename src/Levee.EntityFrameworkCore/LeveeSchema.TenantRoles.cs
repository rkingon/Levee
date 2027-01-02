namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>
    /// The roles a tenant defines (0.25.0), reached by the runtime role through these functions alone (<see cref="ITenantRoles"/>):
    /// a partition's transaction reaches those homed at the partition and at the parent its unit of work pinned, a member's at a
    /// parent's level the parent's, and the platform a parent it names. A role is defined, edited and removed at its home's
    /// level: a partition's write while it has no parent, or a member's write at the parent's level. Each answers a refusal it
    /// expects as data (<c>at_parent</c>, <c>taken</c>, <c>unknown</c>, <c>held</c>), so the operation's transaction stays usable.
    /// </summary>
    private static string TenantRoles(string schema) => $$"""
            -- Where the transaction's roles are homed: a partition's (and the parent its unit of work pinned, which its roles reach
            -- too), or a member's at a parent's level, the parent's. Refused for the platform and every other transaction.
            create or replace function {{schema}}.levee_tenant_role_home(p_write boolean) returns table (o_partition text, o_parent text)
              language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if {{schema}}.levee_platform() then
                  raise exception 'A tenant''s role is a partition''s or a parent''s, never every scope''s' using errcode = '42501';
                end if;
                if {{schema}}.levee_scope() <> '' then
                  if p_write and current_setting('transaction_read_only') = 'on' then
                    raise exception 'A tenant''s role is changed in a write' using errcode = '25006';
                  end if;
                  if p_write and to_regclass('{{schema}}.{{PartitionEndedTable}}') is not null and exists (select 1 from {{schema}}.{{PartitionEndedTable}} e
                      where e.partition = split_part({{schema}}.levee_scope(), '{{WorkScope.PartitionSeparator}}', 1)) then
                    raise exception 'The partition % was ended', split_part({{schema}}.levee_scope(), '{{WorkScope.PartitionSeparator}}', 1) using errcode = '{{PartitionEndedState}}';
                  end if;
                  return query select split_part({{schema}}.levee_scope(), '{{WorkScope.PartitionSeparator}}', 1), {{schema}}.levee_parent();
                  return;
                end if;
                return query select null::text, {{schema}}.levee_parent_membership_parent(p_write);
              end $$;
            -- The roles that may be granted here: at a partition, those homed there and at its parent; at a parent's level, its own.
            create or replace function {{schema}}.levee_tenant_role_list() returns table (id uuid, name text, access text[], parent boolean)
              language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text;
              declare v_parent text;
              begin
                select h.o_partition, h.o_parent into v_partition, v_parent from {{schema}}.levee_tenant_role_home(false) h;
                return query select r.id, r.name, r.access, r.parent is not null from {{schema}}.{{TenantRoleTable}} r
                  where (v_partition is not null and r.partition = v_partition) or r.parent = v_parent
                  order by r.parent is null, r.name, r.id;
              end $$;
            -- Of p_ids, the roles that may be granted here (p_own false), or that are homed here, at this level (p_own true): held
            -- for share in a write, or for update where they're homed here, so the words read are the ones a change would replace.
            create or replace function {{schema}}.levee_tenant_role_resolve(p_ids uuid[], p_own boolean) returns table (id uuid, name text, access text[], parent boolean)
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text;
              declare v_parent text;
              begin
                select h.o_partition, h.o_parent into v_partition, v_parent from {{schema}}.levee_tenant_role_home(false) h;
                if p_own and v_partition is not null then
                  v_parent := null;
                end if;
                if current_setting('transaction_read_only') = 'on' then
                  return query select r.id, r.name, r.access, r.parent is not null from {{schema}}.{{TenantRoleTable}} r
                    where r.id = any (coalesce(p_ids, '{}')) and ((v_partition is not null and r.partition = v_partition) or r.parent = v_parent);
                elsif p_own then
                  return query select r.id, r.name, r.access, r.parent is not null from {{schema}}.{{TenantRoleTable}} r
                    where r.id = any (coalesce(p_ids, '{}')) and ((v_partition is not null and r.partition = v_partition) or r.parent = v_parent)
                    order by r.id for update;
                else
                  return query select r.id, r.name, r.access, r.parent is not null from {{schema}}.{{TenantRoleTable}} r
                    where r.id = any (coalesce(p_ids, '{}')) and ((v_partition is not null and r.partition = v_partition) or r.parent = v_parent)
                    order by r.id for share;
                end if;
              end $$;
            -- A role named p_name granting p_access, homed at the transaction's partition while it has no parent ('at_parent' where it
            -- has one), or at the parent a member's write at its level is pinned to; 'taken' where its home has the name already.
            -- A partition the unit of work found standalone takes the mapping's lock, shared, as the mapping's own change takes it
            -- before any of its rows, and looks again: a first parent attached meanwhile either committed before or waits for this.
            create or replace function {{schema}}.levee_tenant_role_define(p_id uuid, p_name text, p_access text[]) returns text
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text;
              declare v_parent text;
              begin
                select h.o_partition, h.o_parent into v_partition, v_parent from {{schema}}.levee_tenant_role_home(true) h;
                if p_id is null or coalesce(btrim(p_name), '') = '' or coalesce(cardinality(p_access), 0) = 0 then
                  raise exception 'A tenant''s role is defined with an id, a name and its access' using errcode = '22023';
                end if;
                if v_partition is not null then
                  if v_parent is not null then
                    return 'at_parent';
                  end if;
                  perform pg_advisory_xact_lock_shared(hashtextextended('{{ScopeParentTable}}:' || v_partition, 0));
                  if exists (select 1 from {{schema}}.{{ScopeParentTable}} p where p.partition = v_partition) then
                    return 'at_parent';
                  end if;
                  v_parent := null;
                end if;
                if {{schema}}.levee_tenant_role_named(v_partition, v_parent, p_name, null) then
                  return 'taken';
                end if;
                insert into {{schema}}.{{TenantRoleTable}} (id, parent, partition, name, access)
                  values (p_id, v_parent, v_partition, p_name, array(select distinct a from unnest(p_access) a order by a));
                perform {{schema}}.levee_tenant_role_changed(v_parent);
                return null;
              end $$;
            -- p_id renamed p_name and granting p_access, where it's homed at this level ('unknown' where it isn't; 'taken' where
            -- another role there has the name).
            create or replace function {{schema}}.levee_tenant_role_edit(p_id uuid, p_name text, p_access text[]) returns text
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text;
              declare v_parent text;
              begin
                select h.o_partition, h.o_parent into v_partition, v_parent from {{schema}}.levee_tenant_role_home(true) h;
                if coalesce(btrim(p_name), '') = '' or coalesce(cardinality(p_access), 0) = 0 then
                  raise exception 'A tenant''s role is given a name and its access' using errcode = '22023';
                end if;
                if v_partition is not null then
                  v_parent := null;
                end if;
                perform 1 from {{schema}}.{{TenantRoleTable}} r where r.id = p_id and (r.partition = v_partition or r.parent = v_parent) for update;
                if not found then
                  return 'unknown';
                end if;
                if {{schema}}.levee_tenant_role_named(v_partition, v_parent, p_name, p_id) then
                  return 'taken';
                end if;
                update {{schema}}.{{TenantRoleTable}} r set name = p_name, access = array(select distinct a from unnest(p_access) a order by a) where r.id = p_id;
                perform {{schema}}.levee_tenant_role_changed(v_parent);
                return null;
              end $$;
            -- p_id removed, where it's homed at this level ('unknown' where it isn't): refused ('held') while a member it reaches
            -- holds it, or a pending invitation there names it. Its row held first, so a grant of it either committed before (and
            -- is seen) or waits, and then finds it gone.
            create or replace function {{schema}}.levee_tenant_role_delete(p_id uuid) returns text
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text;
              declare v_parent text;
              begin
                select h.o_partition, h.o_parent into v_partition, v_parent from {{schema}}.levee_tenant_role_home(true) h;
                if v_partition is not null then
                  v_parent := null;
                end if;
                perform 1 from {{schema}}.{{TenantRoleTable}} r where r.id = p_id and (r.partition = v_partition or r.parent = v_parent) for update;
                if not found then
                  return 'unknown';
                end if;
                if exists (select 1 from {{schema}}.{{MembershipTable}} m where m.partition = v_partition and p_id = any (m.tenant_roles))
                  or exists (select 1 from {{schema}}.{{ParentMembershipTable}} g where g.parent = v_parent and p_id = any (g.tenant_roles))
                  or exists (select 1 from {{schema}}.{{ScopeParentTable}} s join {{schema}}.{{MembershipTable}} m on m.partition = s.partition
                             where s.parent = v_parent and p_id = any (m.tenant_roles)) then
                  return 'held';
                end if;
                -- A branch of its own: a call naming a function that isn't there fails as it's planned, whatever guards it in one expression.
                if to_regprocedure('{{schema}}.levee_tenant_role_invited(uuid, text, text)') is not null then
                  if {{schema}}.levee_tenant_role_invited(p_id, v_parent, v_partition) then
                    return 'held';
                  end if;
                end if;
                delete from {{schema}}.{{TenantRoleTable}} r where r.id = p_id;
                perform {{schema}}.levee_tenant_role_changed(v_parent);
                return null;
              end $$;
            -- p_parent's roles, named by the platform's transaction.
            create or replace function {{schema}}.levee_tenant_role_admin_list(p_parent text) returns table (id uuid, name text, access text[], parent boolean)
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_parent text := {{schema}}.levee_parent_admin(p_parent, false);
              begin
                return query select r.id, r.name, r.access, true from {{schema}}.{{TenantRoleTable}} r where r.parent = v_parent order by r.name, r.id;
              end $$;
            -- Of p_ids, p_parent's roles, named by the platform's transaction: a write takes the parent's turn and holds each for share.
            create or replace function {{schema}}.levee_tenant_role_admin_resolve(p_parent text, p_ids uuid[]) returns table (id uuid, name text, access text[], parent boolean)
              language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_write boolean := current_setting('transaction_read_only') <> 'on';
              declare v_parent text := {{schema}}.levee_parent_admin(p_parent, v_write);
              begin
                if v_write then
                  return query select r.id, r.name, r.access, true from {{schema}}.{{TenantRoleTable}} r
                    where r.id = any (coalesce(p_ids, '{}')) and r.parent = v_parent order by r.id for share;
                else
                  return query select r.id, r.name, r.access, true from {{schema}}.{{TenantRoleTable}} r where r.id = any (coalesce(p_ids, '{}')) and r.parent = v_parent;
                end if;
              end $$;
            -- Whether a role other than p_except at the home has p_name, one change of the home's names at a time until the
            -- transaction ends.
            create or replace function {{schema}}.levee_tenant_role_named(p_partition text, p_parent text, p_name text, p_except uuid) returns boolean
              language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                perform pg_advisory_xact_lock(hashtextextended('{{TenantRoleTable}}:' || coalesce(p_parent, '') || ':' || coalesce(p_partition, ''), 0));
                return exists (select 1 from {{schema}}.{{TenantRoleTable}} r
                  where r.name = p_name and r.id is distinct from p_except and (r.partition = p_partition or r.parent = p_parent));
              end $$;
            -- A parent's role reaches every partition under it, so every kept read moves on, as a parent's grant moves it; a
            -- partition's is its own write's.
            create or replace function {{schema}}.levee_tenant_role_changed(p_parent text) returns void
              language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if p_parent is not null and to_regprocedure('{{schema}}.levee_read_generation_count(text)') is not null then
                  perform {{schema}}.levee_read_generation_count('');
                end if;
              end $$;
            revoke all on function {{schema}}.levee_tenant_role_home(boolean) from public;
            revoke all on function {{schema}}.levee_tenant_role_named(text, text, text, uuid) from public;
            revoke all on function {{schema}}.levee_tenant_role_changed(text) from public;
            {{string.Join("\n", TenantRoleFunctions(schema).Select(f => $"revoke all on function {f} from public;"))}}
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", TenantRoleFunctions(schema))}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>The functions the runtime role reaches the roles tenants define through (0.25.0).</summary>
    internal static string[] TenantRoleFunctions(string schema) =>
    [
        $"{schema}.levee_tenant_role_list()", $"{schema}.levee_tenant_role_resolve(uuid[], boolean)",
        $"{schema}.levee_tenant_role_define(uuid, text, text[])", $"{schema}.levee_tenant_role_edit(uuid, text, text[])",
        $"{schema}.levee_tenant_role_delete(uuid)", $"{schema}.levee_tenant_role_admin_list(text)",
        $"{schema}.levee_tenant_role_admin_resolve(text, uuid[])",
    ];
}
