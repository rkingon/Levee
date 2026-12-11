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
    /// Membership (0.8.0): who belongs to each partition and their role, a row per subject and partition, reached by the
    /// runtime role through Levee's functions alone. The unit of work pins a member's transaction to their membership as it
    /// opens (<c>levee_membership_pin</c>), a write holding the row for share so a revoke waits for it; a change is made in
    /// a partition's write, so it commits with it, and never leaves the partition without a holder of its top role.
    /// </summary>
    private static string Membership(string schema) => $$"""
            create table if not exists {{schema}}.{{MembershipTable}} (
              partition text not null check (partition <> ''),
              subject text not null check (subject <> ''),
              role text not null check (role <> ''),
              granted_at timestamptz not null default now(),
              primary key (partition, subject)
            );
            create index if not exists {{MembershipTable}}_subject on {{schema}}.{{MembershipTable}} (subject);
            revoke all on table {{schema}}.{{MembershipTable}} from public;
            {{ScopeFunction(schema)}}
            -- A member's role in the transaction's partition, pinning the transaction to it; null, pinning nothing, when they hold
            -- none or the transaction isn't a member's in a partition. Read from levee.scope itself: levee_scope() answers none
            -- until this pins it.
            create or replace function {{schema}}.levee_membership_pin() returns text language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text := split_part(coalesce(current_setting('levee.scope', true), ''), '{{WorkScope.PartitionSeparator}}', 1);
              declare v_subject text := coalesce(current_setting('levee.subject', true), '');
              declare v_role text;
              begin
                if coalesce(current_setting('levee.membered', true), '') <> 'on' or {{schema}}.levee_platform() or v_partition = '' or v_subject = '' then
                  return null;
                end if;
                if current_setting('transaction_read_only') = 'on' then
                  select m.role into v_role from {{schema}}.{{MembershipTable}} m where m.partition = v_partition and m.subject = v_subject;
                else
                  select m.role into v_role from {{schema}}.{{MembershipTable}} m where m.partition = v_partition and m.subject = v_subject for share;
                end if;
                if v_role is not null then
                  perform set_config('levee.member', '{{PinnedMember}}' || v_partition, true);
                end if;
                return v_role;
              end $$;
            -- The members of the transaction's partition.
            create or replace function {{schema}}.levee_membership_list() returns table (subject text, role text) language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select m.subject, m.role from {{schema}}.{{MembershipTable}} m
                    where not {{schema}}.levee_platform() and {{schema}}.levee_scope() <> ''
                      and m.partition = split_part({{schema}}.levee_scope(), '{{WorkScope.PartitionSeparator}}', 1)
                    order by m.subject $$;
            -- The calling member's own partitions: only in a member's transaction, only its own subject's rows.
            create or replace function {{schema}}.levee_membership_mine() returns table (partition text, role text) language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select m.partition, m.role from {{schema}}.{{MembershipTable}} m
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
            -- p_subject a member of the transaction's partition as p_role, after the partition's turn, leaving it a holder of p_top,
            -- its own or through its parent.
            create or replace function {{schema}}.levee_membership_grant(p_subject text, p_role text, p_top text) returns void language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text := {{schema}}.levee_membership_partition();
              begin
                if coalesce(p_subject, '') = '' or coalesce(p_role, '') = '' or coalesce(p_top, '') = '' then
                  raise exception 'A membership names a subject and a role' using errcode = '22023';
                end if;
                perform {{schema}}.levee_membership_turn(v_partition);
                insert into {{schema}}.{{MembershipTable}} as m (partition, subject, role) values (v_partition, p_subject, p_role)
                  on conflict (partition, subject) do update set role = excluded.role,
                    granted_at = case when m.role = excluded.role then m.granted_at else now() end;
                if not {{schema}}.levee_membership_top_held(v_partition, p_top) then
                  raise exception 'The partition would have no %', p_top using errcode = '{{LastOwnerState}}';
                end if;
              end $$;
            -- p_subject no longer a member of the transaction's partition: false when it wasn't one.
            create or replace function {{schema}}.levee_membership_revoke(p_subject text, p_top text) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_partition text := {{schema}}.levee_membership_partition();
              declare v_was text;
              begin
                if coalesce(p_subject, '') = '' or coalesce(p_top, '') = '' then
                  raise exception 'A membership names a subject' using errcode = '22023';
                end if;
                perform {{schema}}.levee_membership_turn(v_partition);
                delete from {{schema}}.{{MembershipTable}} m where m.partition = v_partition and m.subject = p_subject returning m.role into v_was;
                if v_was = p_top and not {{schema}}.levee_membership_top_held(v_partition, p_top) then
                  raise exception 'The partition would have no %', p_top using errcode = '{{LastOwnerState}}';
                end if;
                return v_was is not null;
              end $$;
            revoke all on function {{schema}}.levee_membership_pin() from public;
            revoke all on function {{schema}}.levee_membership_list() from public;
            revoke all on function {{schema}}.levee_membership_mine() from public;
            revoke all on function {{schema}}.levee_membership_partition() from public;
            revoke all on function {{schema}}.levee_membership_turn(text) from public;
            revoke all on function {{schema}}.levee_membership_grant(text, text, text) from public;
            revoke all on function {{schema}}.levee_membership_revoke(text, text) from public;
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", MembershipFunctions(schema))}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>The functions the runtime role reaches memberships through.</summary>
    internal static string[] MembershipFunctions(string schema) =>
    [
        $"{schema}.levee_membership_pin()", $"{schema}.levee_membership_list()", $"{schema}.levee_membership_mine()",
        $"{schema}.levee_membership_grant(text, text, text)", $"{schema}.levee_membership_revoke(text, text)",
    ];
}
