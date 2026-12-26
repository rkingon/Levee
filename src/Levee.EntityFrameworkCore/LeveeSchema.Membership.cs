namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>Who belongs to each partition, with which role (<see cref="IMemberships"/>).</summary>
    internal const string MembershipTable = "levee_membership";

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
    /// in <c>declared_roles</c>), a row per subject and partition, reached by the runtime role through Levee's functions alone.
    /// The unit of work pins a member's transaction to their membership as it opens (<c>levee_membership_pin_inherited</c>),
    /// a write holding the row for share so a revoke, or a change of their roles, waits for it; a change is made in a
    /// partition's write, so it commits with it, and never leaves the partition without a holder of its top role.
    /// </summary>
    private static string Membership(string schema) => $$"""
            create table if not exists {{schema}}.{{MembershipTable}} (
              partition text not null check (partition <> ''),
              subject text not null check (subject <> ''),
              declared_roles text[] not null,
              granted_at timestamptz not null default now(),
              primary key (partition, subject),
              constraint {{MembershipTable}}_roles check ({{RolesHeld}})
            );
            {{RolesFromRole($"{schema}.{MembershipTable}", $"{MembershipTable}_roles")}}
            create index if not exists {{MembershipTable}}_subject on {{schema}}.{{MembershipTable}} (subject);
            revoke all on table {{schema}}.{{MembershipTable}} from public;
            {{ScopeFunction(schema)}}
            -- 0.25.0's shapes, a set of roles where one was: each dropped while it's still the one before, so the next makes it anew.
            drop function if exists {{schema}}.levee_membership_pin();
            {{DroppedWhile($"{schema}.levee_membership_list()", "TABLE(subject text, role text)")}}
            {{DroppedWhile($"{schema}.levee_membership_mine()", "TABLE(partition text, role text)")}}
            drop function if exists {{schema}}.levee_membership_grant(text, text, text);
            -- The members of the transaction's partition.
            create or replace function {{schema}}.levee_membership_list() returns table (subject text, declared_roles text[]) language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select m.subject, m.declared_roles from {{schema}}.{{MembershipTable}} m
                    where not {{schema}}.levee_platform() and {{schema}}.levee_scope() <> ''
                      and m.partition = split_part({{schema}}.levee_scope(), '{{WorkScope.PartitionSeparator}}', 1)
                    order by m.subject $$;
            -- The calling member's own partitions: only in a member's transaction, only its own subject's rows.
            create or replace function {{schema}}.levee_membership_mine() returns table (partition text, declared_roles text[]) language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select m.partition, m.declared_roles from {{schema}}.{{MembershipTable}} m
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
                return split_part({{schema}}.levee_scope(), '{{WorkScope.PartitionSeparator}}', 1);
              end $$;
            {{RolesFunction(schema)}}
            -- p_subject a member of the transaction's partition holding p_roles, the whole set in place of any they held, after the
            -- partition's turn, leaving it a holder of p_top, its own or through its parent.
            create or replace function {{schema}}.levee_membership_grant(p_subject text, p_roles text[], p_top text) returns void language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text := {{schema}}.levee_membership_partition();
              declare v_roles text[] := {{schema}}.levee_roles(p_roles);
              begin
                if coalesce(p_subject, '') = '' or coalesce(p_top, '') = '' then
                  raise exception 'A membership names a subject and its roles' using errcode = '22023';
                end if;
                perform {{schema}}.levee_membership_turn(v_partition);
                insert into {{schema}}.{{MembershipTable}} as m (partition, subject, declared_roles) values (v_partition, p_subject, v_roles)
                  on conflict (partition, subject) do update set declared_roles = excluded.declared_roles,
                    granted_at = case when m.declared_roles = excluded.declared_roles then m.granted_at else now() end;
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
            revoke all on function {{schema}}.levee_membership_grant(text, text[], text) from public;
            revoke all on function {{schema}}.levee_membership_revoke(text, text) from public;
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", MembershipFunctions(schema))}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>What a row's set of declared roles holds: at least one, none blank, no null.</summary>
    internal const string RolesHeld = "cardinality(declared_roles) > 0 and array_position(declared_roles, null) is null and array_position(declared_roles, '') is null";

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
    /// one value; refused where it's none, or holds a blank or a null. Granted to no one.
    /// </summary>
    private static string RolesFunction(string schema) => $$"""
            create or replace function {{schema}}.levee_roles(p_roles text[]) returns text[] language plpgsql immutable
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if coalesce(cardinality(p_roles), 0) = 0 or array_position(p_roles, null) is not null or array_position(p_roles, '') is not null then
                  raise exception 'A membership holds at least one role, none blank' using errcode = '22023';
                end if;
                return array(select distinct r from unnest(p_roles) r order by r);
              end $$;
            revoke all on function {{schema}}.levee_roles(text[]) from public;
            """;

    /// <summary>The functions the runtime role reaches memberships through.</summary>
    internal static string[] MembershipFunctions(string schema) =>
    [
        $"{schema}.levee_membership_list()", $"{schema}.levee_membership_mine()",
        $"{schema}.levee_membership_grant(text, text[], text)", $"{schema}.levee_membership_revoke(text, text)",
    ];
}
