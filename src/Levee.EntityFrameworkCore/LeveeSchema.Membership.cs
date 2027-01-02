namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>Who belongs to each partition, with which role (<see cref="IMemberships"/>).</summary>
    internal const string MembershipTable = "levee_membership";

    /// <summary>The roles tenants define (<see cref="ITenantRoles"/>), each homed at a parent or a partition.</summary>
    internal const string TenantRoleTable = "levee_tenant_role";

    /// <summary>What raises a role a tenant defined asked for where it isn't one, classified as <see cref="LeveeErrors.RoleUnknown"/>.</summary>
    internal const string RoleUnknownState = "LV011";

    /// <summary>
    /// What a member's transaction's <c>levee.member</c> holds once the unit of work pins it: this, then the partition its
    /// membership was found in. Never the empty value a setting falls back to once a transaction that set it ends.
    /// </summary>
    internal const string PinnedMember = "=";

    /// <summary>
    /// What raises a change that would leave a partition with no holder of its top role, classified as
    /// <see cref="LeveeErrors.LastOwner"/>.
    /// </summary>
    internal const string LastOwnerState = "LV001";

    /// <summary>
    /// The transaction's scope, as every policy reads it: none at all for a member's transaction (<c>levee.membered</c>) that
    /// wasn't pinned to a membership of the scope's partition, so a member is held out of a partition by the database even
    /// where nothing asked whether they belong to it; and never every scope, since a member reaches only its partitions.
    /// </summary>
    private static string ScopeFunction(string schema) => $$"""
            create or replace function {{schema}}.levee_scope() returns text language sql stable
              as $$ select case
                when coalesce(current_setting('levee.membered', true), '') = 'on'
                  and coalesce(current_setting('levee.member', true), '')
                    is distinct from '{{PinnedMember}}' || split_part(coalesce(current_setting('levee.scope', true), ''), '{{WorkScope.PartitionSeparator}}', 1)
                  then ''
                else coalesce(current_setting('levee.scope', true), '') end $$;
            create or replace function {{schema}}.levee_platform() returns boolean language sql stable
              as $$ select coalesce(current_setting('levee.platform', true), '') = 'on'
                and coalesce(current_setting('levee.membered', true), '') <> 'on' $$;
            do $levee$ begin
            {{ScopeFunctionsClosed(schema)}}
            end $levee$;
            """;

    /// <summary>
    /// The scope functions kept from PUBLIC, as plpgsql statements, and refused where PUBLIC can still run either. Every policy
    /// reads the scope through them, from settings any session may set: a login granted a table and not them (a reporting
    /// reader) is refused an isolated row, never handed every scope's. Another grantor's grant to PUBLIC only it can take back;
    /// run by a role that isn't their owner, the revoke takes nothing back from Postgres's default.
    /// </summary>
    private static string ScopeFunctionsClosed(string schema) => $"""
              execute 'revoke all on function {schema}.levee_scope(), {schema}.levee_platform() from public';
              if exists (select 1 from pg_proc p cross join lateral aclexplode(coalesce(p.proacl, acldefault('f', p.proowner))) x
                         where p.oid in ('{schema}.levee_scope()'::regprocedure, '{schema}.levee_platform()'::regprocedure)
                           and x.grantee = 0 and x.privilege_type = 'EXECUTE') then
                raise exception 'PUBLIC may still run {schema}.levee_scope() or {schema}.levee_platform(), which every policy reads the scope through, so a login granted a table could read every scope''s rows'
                  using hint = 'Fix: as the role that granted it, revoke execute on function {schema}.levee_scope(), {schema}.levee_platform() from public; as their owner, run this again.';
              end if;
            """;

    /// <summary>
    /// Membership (0.8.0): who belongs to each partition and the roles they hold (a set since 0.25.0, the declared ones by name
    /// in <c>declared_roles</c>, a tenant's by id in <c>tenant_roles</c>), a row per subject and partition, reached by the
    /// runtime role through Levee's functions alone.
    /// The unit of work pins a member's transaction to their membership as it opens (<c>levee_membership_pin_inherited</c>),
    /// a write holding the row for share so a revoke, or a change of their roles, waits for it; a change is made in a
    /// partition's write, so it commits with it, and never leaves the partition without a holder of its top role.
    /// </summary>
    private static string Membership(string schema) => $$"""
            create table if not exists {{schema}}.{{MembershipTable}} (
              partition text not null check (partition <> ''),
              subject text not null check (subject <> ''),
              declared_roles text[] not null,
              tenant_roles uuid[] not null default '{}',
              granted_at timestamptz not null default now(),
              primary key (partition, subject),
              constraint {{MembershipTable}}_roles check ({{RolesHeld}})
            );
            {{TenantRolesColumn($"{schema}.{MembershipTable}")}}
            {{RolesFromRole($"{schema}.{MembershipTable}", $"{MembershipTable}_roles")}}
            create index if not exists {{MembershipTable}}_subject on {{schema}}.{{MembershipTable}} (subject);
            revoke all on table {{schema}}.{{MembershipTable}} from public;
            {{TenantRoleTableSql(schema)}}
            {{ScopeFunction(schema)}}
            -- 0.25.0's shapes, a set of roles where one was: each dropped while it's still the one before, so the next makes it anew.
            drop function if exists {{schema}}.levee_membership_pin();
            {{DroppedWhile($"{schema}.levee_membership_list()", "TABLE(subject text, role text)")}}
            {{DroppedWhile($"{schema}.levee_membership_mine()", "TABLE(partition text, role text)")}}
            drop function if exists {{schema}}.levee_membership_grant(text, text, text);
            -- The members of the transaction's partition.
            {{TenantRoleHelpers(schema)}}
            create or replace function {{schema}}.levee_membership_list() returns table (subject text, declared_roles text[], tenant_roles uuid[]) language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select m.subject, m.declared_roles, {{schema}}.levee_tenant_roles_here(m.partition, m.tenant_roles) from {{schema}}.{{MembershipTable}} m
                    where not {{schema}}.levee_platform() and {{schema}}.levee_scope() <> ''
                      and m.partition = split_part({{schema}}.levee_scope(), '{{WorkScope.PartitionSeparator}}', 1)
                    order by m.subject $$;
            -- The calling member's own partitions: only in a member's transaction, only its own subject's rows.
            create or replace function {{schema}}.levee_membership_mine() returns table (partition text, declared_roles text[], tenant_roles uuid[]) language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select m.partition, m.declared_roles, {{schema}}.levee_tenant_roles_here(m.partition, m.tenant_roles) from {{schema}}.{{MembershipTable}} m
                    where coalesce(current_setting('levee.membered', true), '') = 'on'
                      and coalesce(current_setting('levee.scope', true), '') = '' and not {{schema}}.levee_platform()
                      and coalesce(current_setting('levee.parent_member', true), '') = ''
                      and m.subject = coalesce(current_setting('levee.subject', true), '')
                    order by m.partition $$;
            -- One change to a partition's memberships at a time, until its transaction ends: each then counts the top role's
            -- holders as every change before it committed them, a row a change inserted included.
            create or replace function {{schema}}.levee_membership_turn(p_partition text) returns void language sql volatile
              set search_path = {{schema}}, pg_temp
              as $$ select pg_advisory_xact_lock(hashtextextended('{{MembershipTable}}:' || p_partition, 0)) $$;
            -- Who may change a partition's memberships: a write in that partition, never the platform's across every scope.
            create or replace function {{schema}}.levee_membership_partition() returns text language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if {{schema}}.levee_platform() or {{schema}}.levee_scope() = '' then
                  raise exception 'A membership is changed in a partition''s write' using errcode = '42501';
                end if;
                if current_setting('transaction_read_only') = 'on' then
                  raise exception 'A membership is changed in a write' using errcode = '25006';
                end if;
                -- An ended partition's write grants nothing after the ending, its own unit's included.
                if to_regclass('{{schema}}.{{PartitionEndedTable}}') is not null and exists (select 1 from {{schema}}.{{PartitionEndedTable}} e
                    where e.partition = split_part({{schema}}.levee_scope(), '{{WorkScope.PartitionSeparator}}', 1)) then
                  raise exception 'The partition % was ended', split_part({{schema}}.levee_scope(), '{{WorkScope.PartitionSeparator}}', 1) using errcode = '{{PartitionEndedState}}';
                end if;
                return split_part({{schema}}.levee_scope(), '{{WorkScope.PartitionSeparator}}', 1);
              end $$;
            {{RolesFunction(schema)}}
            -- p_subject a member of the transaction's partition holding p_roles and p_tenant, the whole set in place of any they held,
            -- after the partition's turn, leaving it a holder of p_top, its own or through its parent. Each tenant role is one homed
            -- at the partition or at its parent, held from change until this commits.
            create or replace function {{schema}}.levee_membership_grant(p_subject text, p_roles text[], p_tenant uuid[], p_top text) returns void language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text := {{schema}}.levee_membership_partition();
              declare v_roles text[] := {{schema}}.levee_roles(p_roles, p_tenant);
              declare v_tenant uuid[] := {{schema}}.levee_tenant_ids(p_tenant);
              begin
                if coalesce(p_subject, '') = '' or coalesce(p_top, '') = '' then
                  raise exception 'A membership names a subject and its roles' using errcode = '22023';
                end if;
                perform {{schema}}.levee_membership_turn(v_partition);
                if not {{schema}}.levee_tenant_roles_hold(v_partition, null, v_tenant) then
                  raise exception 'A role granted in % isn''t one defined there or at its parent', v_partition using errcode = '{{RoleUnknownState}}';
                end if;
                insert into {{schema}}.{{MembershipTable}} as m (partition, subject, declared_roles, tenant_roles) values (v_partition, p_subject, v_roles, v_tenant)
                  on conflict (partition, subject) do update set declared_roles = excluded.declared_roles, tenant_roles = excluded.tenant_roles,
                    granted_at = case when m.declared_roles = excluded.declared_roles and m.tenant_roles = excluded.tenant_roles then m.granted_at else now() end;
                if not {{schema}}.levee_membership_top_held(v_partition, p_top) then
                  raise exception 'The partition would have no %', p_top using errcode = '{{LastOwnerState}}';
                end if;
              end $$;
            -- p_subject no longer a member of the transaction's partition: false when it wasn't one.
            create or replace function {{schema}}.levee_membership_revoke(p_subject text, p_top text) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text := {{schema}}.levee_membership_partition();
              declare v_was text[];
              begin
                if coalesce(p_subject, '') = '' or coalesce(p_top, '') = '' then
                  raise exception 'A membership names a subject' using errcode = '22023';
                end if;
                perform {{schema}}.levee_membership_turn(v_partition);
                delete from {{schema}}.{{MembershipTable}} m where m.partition = v_partition and m.subject = p_subject returning m.declared_roles into v_was;
                if p_top = any (v_was) and not {{schema}}.levee_membership_top_held(v_partition, p_top) then
                  raise exception 'The partition would have no %', p_top using errcode = '{{LastOwnerState}}';
                end if;
                return v_was is not null;
              end $$;
            revoke all on function {{schema}}.levee_membership_list() from public;
            revoke all on function {{schema}}.levee_membership_mine() from public;
            revoke all on function {{schema}}.levee_membership_partition() from public;
            revoke all on function {{schema}}.levee_membership_turn(text) from public;
            revoke all on function {{schema}}.levee_membership_grant(text, text[], uuid[], text) from public;
            revoke all on function {{schema}}.levee_membership_revoke(text, text) from public;
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", MembershipFunctions(schema))}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>What a row's set of roles holds: at least one, declared or a tenant's, none blank, no null.</summary>
    internal const string RolesHeld = "(cardinality(declared_roles) > 0 or cardinality(tenant_roles) > 0) and array_position(declared_roles, null) is null "
        + "and array_position(declared_roles, '') is null and array_position(tenant_roles, null) is null";

    /// <summary>
    /// A table's set of a tenant's roles, by id, beside its declared ones (0.25.0): added before its declared roles are moved
    /// from a release before's one role, whose check reads both.
    /// </summary>
    internal static string TenantRolesColumn(string table) => $"alter table {table} add column if not exists tenant_roles uuid[] not null default '{{}}';";

    /// <summary>
    /// A table's one <c>role</c> column, as every release before 0.25.0 kept it, made its set of declared roles, each row's role
    /// its one element: once, so a rerun finds nothing to move.
    /// </summary>
    internal static string RolesFromRole(string table, string constraint) => $"""
            do $levee$
            begin
              if exists (select 1 from pg_catalog.pg_attribute a where a.attrelid = to_regclass('{table}') and a.attname = 'role' and not a.attisdropped) then
                alter table {table} add column declared_roles text[];
                update {table} set declared_roles = array[role];
                alter table {table} alter column declared_roles set not null;
                alter table {table} drop column role;
                alter table {table} add constraint {constraint} check ({RolesHeld});
              end if;
            end $levee$;
            """;

    /// <summary>
    /// Drops <paramref name="function"/> while it answers <paramref name="was"/>, the shape a release before kept, so a
    /// <c>create or replace</c> after it makes the new one: a rerun finds it changed and keeps it, and what it's granted.
    /// </summary>
    internal static string DroppedWhile(string function, string was) => $"""
            do $levee$
            begin
              if pg_get_function_result(to_regprocedure('{function}')) = '{was}' then
                execute 'drop function {function}';
              end if;
            end $levee$;
            """;

    /// <summary>
    /// <c>levee_roles</c>: a set of declared roles as a row keeps it, each once, in one order, so two spellings of a set are
    /// one value; refused where neither it nor the tenant roles beside it hold one, or either holds a blank or a null. And
    /// <c>levee_tenant_ids</c>, a set of tenant roles likewise. Granted to no one.
    /// </summary>
    private static string RolesFunction(string schema) => $$"""
            create or replace function {{schema}}.levee_roles(p_roles text[], p_tenant uuid[]) returns text[] language plpgsql immutable
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if p_roles is null or p_tenant is null or cardinality(p_roles) + cardinality(p_tenant) = 0
                  or array_position(p_roles, null) is not null or array_position(p_roles, '') is not null or array_position(p_tenant, null) is not null then
                  raise exception 'A membership holds at least one role, none blank' using errcode = '22023';
                end if;
                return array(select distinct r from unnest(p_roles) r order by r);
              end $$;
            create or replace function {{schema}}.levee_tenant_ids(p_tenant uuid[]) returns uuid[] language sql immutable
              set search_path = {{schema}}, pg_temp
              as $$ select array(select distinct t from unnest(p_tenant) t order by t) $$;
            revoke all on function {{schema}}.levee_roles(text[], uuid[]) from public;
            revoke all on function {{schema}}.levee_tenant_ids(uuid[]) from public;
            """;

    /// <summary>
    /// The roles tenants define (0.25.0): each homed at a parent or a partition, fixed there once defined, owner-private and
    /// reached by the runtime role through Levee's functions alone; row-level security on and no policy, so a role granted it
    /// by mistake reads none of it, while the functions, its owner's, read it whole and hold each to its home.
    /// </summary>
    private static string TenantRoleTableSql(string schema) => $$"""
            create table if not exists {{schema}}.{{TenantRoleTable}} (
              id uuid primary key,
              parent text check (parent <> ''),
              partition text check (partition <> ''),
              name text not null check (btrim(name) <> '' and length(name) <= {{TenantRoleNameLongest}}),
              access text[] not null check (cardinality(access) > 0 and array_position(access, null) is null and array_position(access, '') is null),
              defined_at timestamptz not null default now(),
              constraint {{TenantRoleTable}}_home check (num_nonnulls(parent, partition) = 1)
            );
            create unique index if not exists {{TenantRoleTable}}_parent_name on {{schema}}.{{TenantRoleTable}} (parent, name) where parent is not null;
            create unique index if not exists {{TenantRoleTable}}_partition_name on {{schema}}.{{TenantRoleTable}} (partition, name) where partition is not null;
            alter table {{schema}}.{{TenantRoleTable}} enable row level security;
            revoke all on table {{schema}}.{{TenantRoleTable}} from public;
            """;

    /// <summary>The longest name a tenant's role is given.</summary>
    internal const int TenantRoleNameLongest = 100;

    /// <summary>
    /// What a tenant's role ids grant at a place, read where they're listed and held where they're granted: at a partition, those
    /// homed there or at its parent now; at a parent, its own. Each reads the mapping as it runs (plpgsql, so a fresh install
    /// makes them before the mapping exists), granted to no one.
    /// </summary>
    private static string TenantRoleHelpers(string schema) => $$"""
            create or replace function {{schema}}.levee_tenant_roles_here(p_partition text, p_ids uuid[]) returns uuid[] language plpgsql stable
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if coalesce(cardinality(p_ids), 0) = 0 then
                  return '{}';
                end if;
                return array(select r.id from {{schema}}.{{TenantRoleTable}} r where r.id = any (p_ids)
                  and (r.partition = p_partition or r.parent = (select p.parent from {{schema}}.levee_scope_parent p where p.partition = p_partition))
                  order by r.id);
              end $$;
            create or replace function {{schema}}.levee_tenant_roles_at(p_parent text, p_ids uuid[]) returns uuid[] language plpgsql stable
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if coalesce(cardinality(p_ids), 0) = 0 then
                  return '{}';
                end if;
                return array(select r.id from {{schema}}.{{TenantRoleTable}} r where r.id = any (p_ids) and r.parent = p_parent order by r.id);
              end $$;
            -- Whether every one of p_ids is a role granting at p_partition (homed there or at its parent, the mapping's row held for
            -- share) or, p_partition null, at p_parent, each role's row held for share, so an edit, a removal or a move waits for
            -- this transaction.
            create or replace function {{schema}}.levee_tenant_roles_hold(p_partition text, p_parent text, p_ids uuid[]) returns boolean language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_parent text := p_parent;
              declare v_held integer;
              begin
                if coalesce(cardinality(p_ids), 0) = 0 then
                  return true;
                end if;
                if p_partition is not null then
                  select p.parent into v_parent from {{schema}}.levee_scope_parent p where p.partition = p_partition for share;
                end if;
                select count(*) into v_held from (select r.id from {{schema}}.{{TenantRoleTable}} r
                  where r.id = any (p_ids) and ((p_partition is not null and r.partition = p_partition) or r.parent = v_parent) for share) h;
                return v_held = cardinality(p_ids);
              end $$;
            revoke all on function {{schema}}.levee_tenant_roles_here(text, uuid[]) from public;
            revoke all on function {{schema}}.levee_tenant_roles_at(text, uuid[]) from public;
            revoke all on function {{schema}}.levee_tenant_roles_hold(text, text, uuid[]) from public;
            """;

    /// <summary>The functions the runtime role reaches memberships through.</summary>
    internal static string[] MembershipFunctions(string schema) =>
    [
        $"{schema}.levee_membership_list()", $"{schema}.levee_membership_mine()",
        $"{schema}.levee_membership_grant(text, text[], uuid[], text)", $"{schema}.levee_membership_revoke(text, text)",
    ];
}
