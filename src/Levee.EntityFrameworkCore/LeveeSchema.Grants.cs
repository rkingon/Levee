using System.Globalization;

namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>
    /// The runtime role's grant on a table Levee has just put a policy on, once <see cref="Grants(string, string)"/> has named the role: a
    /// table is reachable by the app only once row-level security holds it, so one without a policy is never reachable.
    /// <paramref name="table"/> is as SQL names it, already checked: it's written into a string literal.
    /// </summary>
    private static string Admit(string table, string schema, string privileges) => $"""
        do $levee$
        declare runtime text;
        begin
          if to_regprocedure('{schema}.levee_runtime()') is null then return; end if;
          runtime := {schema}.levee_runtime();
          execute format('grant usage on schema %I to %I', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = '{table}'::regclass), runtime);
          execute format('grant {privileges} on %s to %I', '{table}'::regclass, runtime);
          perform {schema}.levee_runtime_sequences('{table}'::regclass);
        end $levee$;
        """;

    /// <summary>
    /// What the app's runtime role may reach, run by the owner: exactly the tables row-level security holds, a policy of this
    /// installation's on each (<see cref="Isolation"/>, <see cref="Shared"/>), and nothing else. A table without one is unreachable, not
    /// refused later: whatever names it (an unmapped table, raw SQL, another schema) is denied by Postgres. It resets the
    /// role to that list (a grant of the role's from before, in any schema, is revoked) and names the role, so a table isolated afterwards,
    /// by a later migration, is granted as its policy is made. The audit it reads, and adds to only through
    /// <c>levee_audit_write</c>, at the transaction's time. Run before any grant of the app's own (Oxbow's, a table with a
    /// policy of its own), which it would revoke.
    /// </summary>
    public static string Grants(string role, string schema = "public") => Grants(role, schema, then: null);

    /// <param name="then">The grants of a package beside Levee (Oxbow's queue), run in the same statement after the tables'
    /// allow-list is checked and before what PUBLIC reaches is: both hold or neither does, standalone or inside a caller's
    /// transaction.</param>
    internal static string Grants(string role, string schema, string? then)
    {
        Identifier(role, nameof(role));
        Identifier(schema, nameof(schema));
        if (then?.Contains("$levee_then$", StringComparison.Ordinal) == true)
        {
            throw new ArgumentException("The grants to run after Levee's can't contain $levee_then$.", nameof(then));
        }
        // One statement, so all or nothing under any client: a refusal leaves the role, and its registration, as they were.
        return $"""
            do $levee$
            declare r record;
            declare t regclass;
            declare residue text;
            declare reached text;
            declare belongs text;
            begin
            {Unupgraded(schema)}
            {Reset(role, "the runtime role holds Levee's grants", "Levee's grants")}
              execute 'grant usage on schema {schema} to {role}';
              -- Here too, for an installation whose schema an app's migration made once and never upgrades.
            {ScopeFunctionsClosed(schema)}
              execute 'grant execute on function {schema}.levee_scope(), {schema}.levee_platform() to {role}';
              if to_regprocedure('{schema}.levee_holder()') is not null then
                execute 'grant execute on function {schema}.levee_holder(), {schema}.levee_holders_any() to {role}';
              end if;
              execute 'grant execute on function {schema}.levee_audit_write(uuid, text, text, text, jsonb) to {role}';
              -- An installation from before alpha.5 audits no aggregates until the owner upgrades it (LeveeSchema.Upgrade).
              if to_regprocedure('{schema}.levee_audit_write(uuid, text, text, text, jsonb, jsonb)') is not null then
                execute 'grant execute on function {schema}.levee_audit_write(uuid, text, text, text, jsonb, jsonb) to {role}';
              end if;
              if to_regprocedure('{schema}.levee_audit_write(uuid, text, text, text, jsonb, jsonb, jsonb)') is not null then
                execute 'grant execute on function {schema}.levee_audit_write(uuid, text, text, text, jsonb, jsonb, jsonb) to {role}';
              end if;
              -- An installation from before alpha.3 has no idempotency keys until the owner adds them (LeveeSchema.Upgrade).
              if to_regprocedure('{schema}.levee_idempotency_claim(text, text, text, bytea, boolean)') is not null then
                execute 'grant execute on function {schema}.levee_idempotency_claim(text, text, text, bytea, boolean), '
                  || '{schema}.levee_idempotency_complete(text, text, text, text, interval) to {role}';
              end if;
              -- An installation from before alpha.5 keeps no process's keys until the owner upgrades it.
              if to_regprocedure('{schema}.levee_idempotency_sweep_processes(regclass)') is not null then
                execute 'grant execute on function {schema}.levee_idempotency_complete(text, text, text, text), '
                  || '{schema}.levee_idempotency_sweep_processes(regclass) to {role}';
              end if;
              -- An installation from before 0.9.0 counts no quota until the owner upgrades it, and a quota's operation is refused.
              if to_regprocedure('{schema}.levee_quota_take(text, text, text, integer, integer)') is not null then
                execute 'grant execute on function {schema}.levee_quota_take(text, text, text, integer, integer) to {role}';
              end if;
              -- An installation from before 0.11.0 has no secret to make a vendor's key under until the owner upgrades it, and a keyed
              -- action's Host doesn't start. The table isn't the role's: it reads the secret through the function alone.
              if to_regprocedure('{VendorKeySecretFunction(schema)}') is not null then
                execute 'grant execute on function {VendorKeySecretFunction(schema)} to {role}';
              end if;
              -- An installation from before 0.29.0 keeps no provider action's answer until the owner upgrades it, and a kept action's
              -- Host doesn't start. The table isn't the role's: it reads and forgets through the functions alone.
              if to_regprocedure('{KeptTokensFunction(schema)}') is not null then
                execute 'grant execute on function {KeptTokensFunction(schema)}, {KeptForgetFunction(schema)}, {KeptRefreshFunction(schema)} to {role}';
              end if;
              -- An installation from before 0.10.0 counts no member's value until the owner upgrades it, and such a quota's operation is refused.
              if to_regprocedure('{schema}.levee_quota_take_value(text, text, bytea, integer, integer)') is not null then
                execute 'grant execute on function {schema}.levee_quota_take_value(text, text, bytea, integer, integer) to {role}';
              end if;
              -- An installation from before 0.12.0 counts nothing across a parent or the platform until the owner upgrades it, and
              -- such a quota's Host doesn't start.
              if to_regprocedure('{schema}.levee_quota_take_across(text, text, integer, integer)') is not null then
                execute 'grant execute on function {schema}.levee_quota_take_across(text, text, integer, integer) to {role}';
              end if;
              -- An installation from before alpha.5.1 records no billed send until the owner upgrades it, and refuses one. Its
              -- record is read by the role and written only through the writers: its policies are its own, not an app table's.
              if to_regclass('{schema}.{BilledSendTable}') is not null then
                execute 'grant select on {schema}.{BilledSendTable} to {role}';
              end if;
              -- A held call's records, read as its rows are (0.17.0): its holder's alone, or every holder's to an operation reaching them.
            {HolderReads(schema, role)}
              -- An installation from before 0.10.0 names no billed send's endpoint origin until the owner upgrades it.
              if to_regprocedure('{schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text)') is not null then
                execute 'grant execute on function {schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text), '
                  || '{schema}.levee_billed_send_end(uuid, text, integer, text, boolean, integer) to {role}';
              end if;
              if to_regprocedure('{JobBilledSendFunctions(schema)[0]}') is not null then
                execute 'grant execute on function {JobBilledSendFunctions(schema)[0]} to {role}';
              end if;
              -- 0.9.x's writer, which forwards to this release's: granted where it's there, so an instance of 0.9.x still records.
              if to_regprocedure('{schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid)') is not null then
                execute 'grant execute on function {schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid), '
                  || '{schema}.levee_billed_send_end(uuid, text, integer, text, boolean, integer) to {role}';
              end if;
              -- alpha.6.1's writer, which forwards to this release's: granted where it's there, so an instance of alpha.6.1 still records.
              if to_regprocedure('{schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text)') is not null then
                execute 'grant execute on function {schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text), '
                  || '{schema}.levee_billed_send_end(uuid, text, integer, text, boolean, integer) to {role}';
              end if;
              -- An installation from before 0.23.0 records no usage until the owner upgrades it, and a Host declaring a recorded meter
              -- doesn't start. Read as the billed sends are, after the holder's reads above, and written only through its writer.
              if to_regclass('{schema}.{UsageTable}') is not null then
                execute 'grant select on {schema}.{UsageTable} to {role}';
                execute 'grant execute on function {UsageWriter(schema)} to {role}';
              end if;
              -- An installation from before 0.9.0 keeps no once marker until the owner upgrades it. Read as the billed sends are,
              -- and written only through its writers.
              if to_regclass('{schema}.{OnceTable}') is not null then
                execute 'grant select on {schema}.{OnceTable} to {role}';
                execute 'grant execute on function {string.Join(", ", OnceFunctions(schema))} to {role}';
              end if;
              -- An installation from before 0.11.0 keeps no connection's OAuth grant until the owner upgrades it. Neither table is the
              -- role's: it reaches a grant through the writers alone.
              if to_regprocedure('{OAuthGrantFunctions(schema)[0]}') is not null then
                execute 'grant execute on function {string.Join(", ", OAuthGrantFunctions(schema))} to {role}';
              end if;
              -- An installation from before 0.17.0 keeps no consent's attempt until the owner upgrades it.
              if to_regprocedure('{OAuthAttemptFunctions(schema)[0]}') is not null then
                execute 'grant execute on function {string.Join(", ", OAuthAttemptFunctions(schema))} to {role}';
              end if;
              -- An installation from before 0.21.0 stages no consent and begins none for a holder until the owner upgrades it.
              if to_regprocedure('{OAuthConsentFunctions(schema)[0]}') is not null then
                execute 'grant execute on function {string.Join(", ", OAuthConsentFunctions(schema))} to {role}';
              end if;
              -- An installation from before 0.22.0 confirms no consent as continuing another until the owner upgrades it.
              if to_regprocedure('{OAuthContinueFunctions(schema)[0]}') is not null then
                execute 'grant execute on function {string.Join(", ", OAuthContinueFunctions(schema))} to {role}';
              end if;
              -- An installation from before alpha.6.1 keeps no read until the owner upgrades it.
              if to_regprocedure('{schema}.levee_read_generations()') is not null then
                execute 'grant execute on function {schema}.levee_read_generations() to {role}';
              end if;
              -- An installation from before alpha.6.3 has no parents until the owner upgrades it.
              if to_regprocedure('{schema}.levee_parent()') is not null then
                execute 'grant execute on function {schema}.levee_parent(), {schema}.levee_scope_parent_pin(), '
                  || '{schema}.levee_scope_parents_declared(), {schema}.levee_scope_parents_problems() to {role}';
              end if;
              -- An installation from before alpha.6.6 holds no caller to a parent until the owner upgrades it.
              if to_regprocedure('{schema}.levee_scope_parent_hold(text)') is not null then
                execute 'grant execute on function {schema}.levee_scope_parent_hold(text), {schema}.levee_scope_parent_pin_level(text), '
                  || '{schema}.levee_partition_claim(text, text), {schema}.levee_partition_route(text) to {role}';
              end if;
              -- An installation from before alpha.6.6 records no job's end until the owner upgrades it.
              if to_regprocedure('{schema}.levee_job_end_succeed(regclass, bigint, timestamptz)') is not null then
                execute 'grant execute on function {string.Join(", ", JobEndFunctions(schema))} to {role}';
              end if;
              -- An installation from before 0.9.0 marks no job whose run reached a vendor unbilled until the owner upgrades it.
              if to_regprocedure('{schema}.levee_job_end_reach(regclass, bigint, timestamptz)') is not null then
                execute 'grant execute on function {string.Join(", ", JobReachFunctions(schema))} to {role}';
              end if;
              -- An installation from before 0.8.0 holds no memberships until the owner upgrades it (and one from before 0.25.0 is
              -- refused above, or at the start before 0.15.0).
              if to_regprocedure('{schema}.levee_membership_grant(text, text[], uuid[], text)') is not null then
                execute 'grant execute on function {string.Join(", ", MembershipFunctions(schema))} to {role}';
              end if;
              -- An installation from before 0.8.0 founds no partition until the owner upgrades it; an invitation's acceptance is
              -- Levee.Invitations', granted below with its module's functions.
              if to_regprocedure('{schema}.levee_membership_found(text)') is not null then
                execute 'grant execute on function {string.Join(", ", FoundingFunctions(schema))} to {role}';
              end if;
              -- An installation from before 0.10.0 holds no membership at a parent until the owner upgrades it (and one from before
              -- 0.25.0 is refused above, or at the start before 0.15.0).
              if to_regprocedure('{schema}.levee_parent_membership_grant(text, text[], uuid[], text)') is not null then
                execute 'grant execute on function {string.Join(", ", ParentMembershipFunctions(schema))} to {role}';
              end if;
              -- An installation from before 0.33.0 lists no partition a parent's membership reaches until the owner upgrades it: the
              -- consent page offers a member's own partitions alone meanwhile.
              if to_regprocedure('{MembershipReach(schema)}') is not null then
                execute 'grant execute on function {MembershipReach(schema)} to {role}';
              end if;
              -- An installation from before 0.25.0 holds no tenant's roles (and is refused above).
              if to_regprocedure('{TenantRoleFunctions(schema)[0]}') is not null then
                execute 'grant execute on function {string.Join(", ", TenantRoleFunctions(schema))} to {role}';
              end if;
              -- An installation from before 0.12.0 lets the platform administer no parent's membership until the owner upgrades it.
              if to_regprocedure('{ParentAdminFunctions(schema)[1]}') is not null then
                execute 'grant execute on function {string.Join(", ", ParentAdminFunctions(schema))} to {role}';
              end if;
              -- An installation from before 0.18.0 lists no parents until the owner upgrades it.
              if to_regprocedure('{ParentDirectoryFunctions(schema)[0]}') is not null then
                execute 'grant execute on function {string.Join(", ", ParentDirectoryFunctions(schema))} to {role}';
              end if;
              -- An installation from before 0.20.0 ends no parent until the owner upgrades it.
              if to_regprocedure('{ParentEndFunctions(schema)[0]}') is not null then
                execute 'grant execute on function {string.Join(", ", ParentEndFunctions(schema))} to {role}';
              end if;
              -- An installation from before 0.37.0 ends no partition, and holds none from its ending, until the owner upgrades it; one
              -- upgraded by a prerelease of it lacks what answers an ending without raising, and keeps the rest.
            {string.Join("\n", EndingFunctions(schema).Select(f => $"  if to_regprocedure('{f}') is not null then execute 'grant execute on function {f} to {role}'; end if;"))}
              if to_regprocedure('{KeptSweepFunction(schema)}') is not null then
                execute 'grant execute on function {KeptSweepFunction(schema)} to {role}';
              end if;
              -- An installation from before 0.37.0 ends no person's account until the owner upgrades it.
              if to_regprocedure('{AccountEndingFunctions(schema)[0]}') is not null then
                execute 'grant execute on function {string.Join(", ", AccountEndingFunctions(schema))} to {role}';
              end if;
              -- An installation from before 0.8.0 keeps no API keys, and one from before 0.15.0 none by its lead, until the owner upgrades it.
              if to_regprocedure('{schema}.levee_api_key_resolve(text, text)') is not null then
                execute 'grant execute on function {string.Join(", ", ApiKeyFunctions(schema))} to {role}';
              end if;
              -- An installation from before 0.10.0 registers no clients until the owner upgrades it.
              if to_regprocedure('{schema}.levee_registered_client_resolve(text)') is not null then
                execute 'grant execute on function {string.Join(", ", RegisteredClientFunctions(schema))} to {role}';
              end if;
              -- An installation from before 0.17.0 records no modules until the owner upgrades it; then each module's functions,
              -- as its install recorded them, since the reset above took them back.
              if to_regprocedure('{schema}.levee_module_version(text)') is not null then
                execute 'grant execute on function {schema}.levee_module_version(text) to {role}';
              end if;
            {ModuleFunctionGrants(schema, role, ModuleRole.Runtime)}
              -- Record search, where a migration installed it: the search and what a Host's start asks of it, never its tables.
              if to_regprocedure('{schema}.levee_search(regclass, text, integer, text)') is not null then
                execute 'grant execute on function {schema}.levee_search(regclass, text, integer, text), {schema}.levee_search_problems(text[], text[]) to {role}';
              end if;
              -- An installation from before 0.15.0 lists no credential leads until the owner upgrades it.
              if {string.Join(" and ", CredentialLeadFunctions(schema).Select(f => $"to_regprocedure('{f}') is not null"))} then
                execute 'grant execute on function {string.Join(", ", CredentialLeadFunctions(schema))} to {role}';
              end if;
              -- An installation from before 0.12.0 hands over no client, and registers none at a parent, until the owner upgrades it.
              if to_regprocedure('{schema}.levee_registered_client_take(text)') is not null then
                execute 'grant execute on function {string.Join(", ", HandedOverClientFunctions(schema))} to {role}';
              end if;
              -- alpha.6's writer, which forwards to this release's: granted where it's there, so an instance of alpha.6 still records.
              if to_regprocedure('{schema}.levee_billed_send_begin(uuid, text, text, text, text, text)') is not null then
                execute 'grant execute on function {schema}.levee_billed_send_begin(uuid, text, text, text, text, text), '
                  || '{schema}.levee_billed_send_end(uuid, text, integer, text, boolean, integer) to {role}';
              end if;
              execute $ddl$create or replace function {schema}.levee_runtime() returns text language sql immutable as $body$ select '{role}' $body$$ddl$;
              execute $ddl$create or replace function {schema}.levee_runtime_sequences(t regclass) returns void language plpgsql as $body$
                declare s regclass;
                begin
                  for s in select d.objid::regclass from pg_depend d join pg_class c on c.oid = d.objid
                           where c.relkind = 'S' and d.refobjid = t and d.deptype in ('a', 'i') loop
                    execute format('grant usage, select on sequence %s to %I', s, {schema}.levee_runtime());
                  end loop;
                end $body$$ddl$;
              -- This installation's policies only: each reads this schema's functions, so another installation's tables (and its
              -- audit) stay its own role's.
              for t in select distinct p.polrelid::regclass from pg_policy p
                       join pg_depend d on d.classid = 'pg_policy'::regclass and d.objid = p.oid and d.refclassid = 'pg_proc'::regclass
                       where p.polname in ({LeveePolicyList})
                         and d.refobjid in ('{schema}.levee_scope()'::regprocedure, '{schema}.levee_platform()'::regprocedure) loop
                execute format('grant usage on schema %I to {role}', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = t));
                execute format(case when t in ('{schema}.{AuditTable}'::regclass, to_regclass('{schema}.{AuditAggregateTable}'), to_regclass('{schema}.{AuditPartTable}'),
                                              to_regclass('{schema}.{BilledSendTable}'), to_regclass('{schema}.{OnceTable}'), to_regclass('{schema}.{UsageTable}')) then 'grant select on %s to {role}'
                                    else 'grant select, insert, update, delete on %s to {role}' end, t);
                perform {schema}.levee_runtime_sequences(t);
              end loop;
              -- What the role holds in effect, through itself, a role it belongs to, PUBLIC or ownership, against what each
              -- relation allows: an allow-list over the ACLs, so a privilege a later Postgres adds is refused, not missed.
              with held as (
                select c.oid, x.grantee, x.privilege_type from pg_class c cross join lateral aclexplode(c.relacl) x where c.relacl is not null
                union all
                select a.attrelid, x.grantee, x.privilege_type from pg_attribute a cross join lateral aclexplode(a.attacl) x where a.attacl is not null
              ), ours as (
                select distinct p.polrelid as oid from pg_policy p
                join pg_depend d on d.classid = 'pg_policy'::regclass and d.objid = p.oid and d.refclassid = 'pg_proc'::regclass
                where p.polname in ({LeveePolicyList})
                  and d.refobjid in ('{schema}.levee_scope()'::regprocedure, '{schema}.levee_platform()'::regprocedure)
              )
              select string_agg(distinct c.oid::regclass::text, ', ') into reached from pg_class c
              join pg_namespace s on s.oid = c.relnamespace
              where c.relkind in ('r', 'p', 'v', 'm', 'f', 'S') and s.nspname <> 'information_schema' and s.nspname not like E'pg\\_%'
                -- An extension's own relations (PostGIS's spatial_ref_sys, granted to PUBLIC) are the extension's, not the app's.
                and not exists (select 1 from pg_depend e where e.classid = 'pg_class'::regclass and e.objid = c.oid and e.deptype = 'e')
                and (pg_has_role('{role}', c.relowner, 'member')
                  or exists (select 1 from held h
                    where h.oid = c.oid and (h.grantee = 0 or pg_has_role('{role}', h.grantee, 'member'))
                      and h.privilege_type <> all (case
                        -- Its audit, its billed sends, its once markers and its usage: read, and added to through Levee's writers alone.
                        when c.oid in ('{schema}.{AuditTable}'::regclass, to_regclass('{schema}.{AuditAggregateTable}'), to_regclass('{schema}.{AuditPartTable}'),
                          to_regclass('{schema}.{BilledSendTable}'), to_regclass('{schema}.{OnceTable}'), to_regclass('{schema}.{UsageTable}')) then array['SELECT']
                        -- Its own tables: what row-level security holds (truncate, say, empties every scope's rows).
                        when c.oid in (select oid from ours) then array['SELECT', 'INSERT', 'UPDATE', 'DELETE']
                        -- Their sequences: what an insert draws from.
                        when c.relkind = 'S' and exists (select 1 from pg_depend q where q.classid = 'pg_class'::regclass and q.objid = c.oid
                          and q.deptype in ('a', 'i') and q.refobjid in (select oid from ours)) then array['USAGE', 'SELECT']
                        -- Another's: nothing.
                        else array[]::text[] end)));
              if reached is not null then
                raise exception '{role} reaches more than this installation''s tables allow: %', reached
                  using hint = 'Fix: it reaches them through PUBLIC: as the owner of each, revoke the grant from PUBLIC, and grant what needs it to its role alone. Then run Levee''s grants again.';
              end if;
            {(then is null ? "" : $"  execute $levee_then${then}$levee_then$;")}
              -- After the package's grants, which can give the role a schema it couldn't use before (Oxbow's, public).
            {Beyond(role, "Levee's grants")}
            end $levee$;
            """;
    }

    /// <summary>
    /// Resets <paramref name="role"/> to nothing before its grants are made, every kind of object Postgres keeps privileges on:
    /// what <c>pg_shdepend</c> records the role in an ACL of (tables and their columns, sequences, functions and procedures,
    /// schemas, the database, large objects, types, languages, foreign data, tablespaces, settings) is revoked, and the
    /// defaults that would grant it more. Refused, by name, with what fixes each: a role that rises above row-level security,
    /// makes roles or databases or streams the cluster, one it belongs to (which lends it everything that role holds), anything it owns (which no
    /// revoke takes back), and whatever another role granted it (which only that role can revoke). <paramref name="holds"/>
    /// and <paramref name="again"/> word the refusals: what the role holds, and what to run once it's fixed. Part of a
    /// <c>do</c> block that declares <c>r record</c>, <c>residue text</c> and <c>belongs text</c>.
    /// </summary>
    private static string Reset(string role, string holds, string again)
    {
        var then = $"Then run {again.Replace("'", "''", StringComparison.Ordinal)} again.";
        var and = $"{holds.Replace("'", "''", StringComparison.Ordinal)} and nothing else";
        return $"""
              -- What no grant gives and no revoke takes: a role above row-level security, one that makes roles or databases, or
              -- one that streams the whole cluster (pg_basebackup reads every table, past any policy).
              select string_agg(attribute, ', ') into residue from pg_roles x
                cross join lateral unnest(array[case when x.rolsuper then 'superuser' end, case when x.rolbypassrls then 'bypassrls' end,
                  case when x.rolcreaterole then 'createrole' end, case when x.rolcreatedb then 'createdb' end,
                  case when x.rolreplication then 'replication' end]) attribute
                where x.oid = '{role}'::regrole and attribute is not null;
              if residue is not null then
                raise exception '{role} is %, which no grant gives and no revoke takes back', residue
                  using hint = 'Fix: alter role {role} nosuperuser nobypassrls nocreaterole nocreatedb noreplication: {and}. {then}';
              end if;
              -- A role it belongs to lends it everything that role holds, a predefined one (pg_read_all_data) included, none of it
              -- in any ACL: the role belongs to none.
              select string_agg(granted.rolname, ', ') into belongs from pg_auth_members m join pg_roles granted on granted.oid = m.roleid
              where m.member = '{role}'::regrole;
              if belongs is not null then
                raise exception '{role} belongs to %, and holds whatever that holds', belongs
                  using hint = 'Fix: revoke each from {role}: {and}. {then}';
              end if;
              -- What it owns, it may do anything with, granted or not: given to someone else, never revoked.
              select string_agg(pg_describe_object(d.classid, d.objid, d.objsubid), ', ') into residue from pg_shdepend d
              where d.refclassid = 'pg_authid'::regclass and d.refobjid = '{role}'::regrole and d.deptype = 'o'
                and d.dbid in (0, (select oid from pg_database where datname = current_database()));
              if residue is not null then
                raise exception '{role} owns %, and an owner does anything with what it owns, granted or not', residue
                  using hint = 'Fix: give what it owns to the role that owns the schema, as a superuser or a member of both: reassign owned by {role} to <owner>; {and}. {then}';
              end if;
              -- Everything granted to it, on every kind of object, as Postgres records it: each revoked, as the one granting runs it.
              for r in select d.classid, d.objid from pg_shdepend d
                       where d.refclassid = 'pg_authid'::regclass and d.refobjid = '{role}'::regrole and d.deptype = 'a'
                         and d.dbid in (0, (select oid from pg_database where datname = current_database())) loop
                begin
                  if r.classid = 'pg_class'::regclass then
                    -- A table's columns go with it.
                    execute format('revoke all on %s from {role}', r.objid::regclass);
                  elsif r.classid = 'pg_proc'::regclass then
                    execute format('revoke all on routine %s from {role}', r.objid::regprocedure);
                  elsif r.classid = 'pg_namespace'::regclass then
                    execute format('revoke all on schema %I from {role}', (select nspname from pg_namespace where oid = r.objid));
                  elsif r.classid = 'pg_database'::regclass then
                    -- Connecting is the database's to allow, as it does for every role: only what makes things in it goes.
                    execute format('revoke create, temporary on database %I from {role}', (select datname from pg_database where oid = r.objid));
                  elsif r.classid = 'pg_largeobject'::regclass then
                    execute format('revoke all on large object %s from {role}', r.objid);
                  elsif r.classid = 'pg_type'::regclass then
                    execute format('revoke all on type %s from {role}', r.objid::regtype);
                  elsif r.classid = 'pg_language'::regclass then
                    execute format('revoke all on language %I from {role}', (select lanname from pg_language where oid = r.objid));
                  elsif r.classid = 'pg_foreign_data_wrapper'::regclass then
                    execute format('revoke all on foreign data wrapper %I from {role}', (select fdwname from pg_foreign_data_wrapper where oid = r.objid));
                  elsif r.classid = 'pg_foreign_server'::regclass then
                    execute format('revoke all on foreign server %I from {role}', (select srvname from pg_foreign_server where oid = r.objid));
                  elsif r.classid = 'pg_tablespace'::regclass then
                    execute format('revoke all on tablespace %I from {role}', (select spcname from pg_tablespace where oid = r.objid));
                  elsif r.classid = to_regclass('pg_catalog.pg_parameter_acl') then
                    execute format('revoke all on parameter %s from {role}', (select parname from pg_parameter_acl where oid = r.objid));
                  end if;
                exception when insufficient_privilege then null;
                end;
              end loop;
              for r in select distinct o.rolname as grantor, n.nspname, d.defaclobjtype from pg_default_acl d
                       join pg_roles o on o.oid = d.defaclrole
                       left join pg_namespace n on n.oid = d.defaclnamespace
                       cross join lateral aclexplode(d.defaclacl) g
                       where g.grantee = '{role}'::regrole and pg_has_role(d.defaclrole, 'member') loop
                execute format('alter default privileges for role %I %s revoke all on %s from {role}', r.grantor,
                  case when r.nspname is null then '' else format('in schema %I', r.nspname) end,
                  case r.defaclobjtype when 'r' then 'tables' when 'S' then 'sequences' when 'f' then 'functions' when 'T' then 'types' else 'schemas' end);
              end loop;
              -- What's left another role granted, which this one can't take back: named, so whoever granted it does. Connecting
              -- to the database, which every role needs, is left.
              select string_agg(pg_describe_object(d.classid, d.objid, d.objsubid), ', ') into residue from pg_shdepend d
              where d.refclassid = 'pg_authid'::regclass and d.refobjid = '{role}'::regrole and d.deptype = 'a'
                and d.dbid in (0, (select oid from pg_database where datname = current_database()))
                and not (d.classid = 'pg_database'::regclass and not exists (select 1 from pg_database b cross join lateral aclexplode(b.datacl) x
                  where b.oid = d.objid and x.grantee = '{role}'::regrole and x.privilege_type <> 'CONNECT'));
              if residue is not null then
                raise exception 'Levee can''t reset {role} to its allow-list: it still holds what another role granted on %', residue
                  using hint = 'Fix: as the role that granted each (its owner, or one granted it with grant option), revoke it from {role}; or alter default privileges ... revoke ... from {role}. {then}';
              end if;
            """;
    }

    /// <summary>
    /// What <paramref name="role"/> could still reach once its grants are made, through PUBLIC, apart from the tables each
    /// caller checks against its own list: a schema or the database it could make things in, a large object it could read,
    /// a setting it could change, or a function that runs as its owner in a schema it can use, any one a way past the role's
    /// allow-list. Postgres's
    /// default EXECUTE on an ordinary function, USAGE on a type or language, and CONNECT and TEMPORARY on the database are
    /// left: none reads or changes what the role isn't granted. Fails closed: anything else is refused, with its fix.
    /// </summary>
    private static string Beyond(string role, string again)
    {
        var then = $"Then run {again.Replace("'", "''", StringComparison.Ordinal)} again.";
        return $"""
              select string_agg(what, ', ') into reached from (
                select format('schema %I (create)', n.nspname) as what from pg_namespace n
                  where n.nspname <> 'information_schema' and n.nspname not like E'pg\\_%' and has_schema_privilege('{role}', n.oid, 'CREATE')
                union all
                select format('database %I (create)', current_database()) where has_database_privilege('{role}', current_database(), 'CREATE')
                union all
                select format('large object %s', m.oid) from pg_largeobject_metadata m
                  where current_setting('lo_compat_privileges') = 'on' or exists (select 1 from aclexplode(m.lomacl) x where x.grantee = 0)
                union all
                -- A function that runs as its owner, which the role may call through PUBLIC: Levee's own are revoked from PUBLIC, and
                -- granted. One in a schema the role can't use it can't call, so an app's private schema is left.
                select format('function %s (security definer)', p.oid::regprocedure) from pg_proc p join pg_namespace n on n.oid = p.pronamespace
                  where p.prosecdef and n.nspname <> 'information_schema' and n.nspname not like E'pg\\_%'
                    and has_schema_privilege('{role}', n.oid, 'USAGE')
                    and not exists (select 1 from pg_depend e where e.classid = 'pg_proc'::regclass and e.objid = p.oid and e.deptype = 'e')
                    and (p.proacl is null or exists (select 1 from aclexplode(p.proacl) x where x.grantee = 0 and x.privilege_type = 'EXECUTE'))
              ) beyond;
              if reached is null and to_regclass('pg_catalog.pg_parameter_acl') is not null then
                execute 'select string_agg(format(''setting %s'', a.parname), '', '') from pg_parameter_acl a cross join lateral aclexplode(a.paracl) x where x.grantee = 0'
                  into reached;
              end if;
              if reached is not null then
                raise exception '{role} reaches more than its grants allow, through PUBLIC: %', reached
                  using hint = 'Fix: as the owner of each, revoke it from PUBLIC (revoke create on schema public from public; revoke execute on function f() from public; revoke select on large object n from public), and grant what needs it to its role alone. {then}';
              end if;
            """;
    }

    /// <summary>
    /// The Host's refusal of a schema 0.18.0's or 0.25.0's upgrade didn't reach, made by the deploy that runs these grants,
    /// before any Host rolls. A schema from before 0.15.0 is left to its own refusal at the start, which names the upgrade too.
    /// </summary>
    private static string Unupgraded(string schema)
    {
        var named = schema == "public" ? "" : $"\"{schema}\"";
        var refusal = string.Format(CultureInfo.InvariantCulture, PostgresChecks.ReadOnceNotInstalled.Message, schema, named);
        var single = string.Format(CultureInfo.InvariantCulture, PostgresChecks.RoleSetsNotInstalled.Message, schema, named);
        // Its Fix in the message, not a hint: a Tool that lets the exception go is read by its first line.
        return $"""
              if to_regprocedure('{schema}.levee_keys_exact()') is not null and to_regprocedure('{schema}.levee_policies_read_once()') is null then
                raise exception using message = '{refusal.Replace("'", "''", StringComparison.Ordinal)}';
              end if;
              if to_regprocedure('{schema}.levee_keys_exact()') is not null and {SingleRoled(schema)} then
                raise exception using message = '{single.Replace("'", "''", StringComparison.Ordinal)}';
              end if;
            """;
    }

    /// <summary>
    /// Whether <paramref name="schema"/>'s memberships still hold one role each, as before 0.25.0's upgrade: read from the
    /// catalog, which any role reads, so the Host's start asks it as the runtime role and the Tool's grants as the owner.
    /// </summary>
    internal static string SingleRoled(string schema) =>
        $"exists (select 1 from pg_catalog.pg_attribute a where a.attrelid = to_regclass('{schema}.{MembershipTable}') and a.attname = 'role' and not a.attisdropped)";

    private static string EventsUninstalled(string schema, string role) => $"""
        raise exception '{role}''s grants would leave out the drains'' cursors and rejections in {schema}: Levee''s events module keeps them from 0.17.0, and it isn''t installed there'
                    using hint = 'Fix: reference Levee.Events from the project that declares the app''s context, and run LeveeSchema.Modules(LeveeComposition.Modules) as the owner before the drains'' grants, every deploy.';
        """;

    /// <summary>The drains' roles the owner granted, by the role itself (its oid, which a rename keeps), so a drain the app no longer declares loses what it was granted.</summary>
    internal const string DrainRoleTable = "levee_drain_role";

    /// <summary>
    /// Every drain's role the app declares (<c>LeveeOwnerPlan.DrainLogins</c>, each login's role), granted as
    /// <see cref="DrainGrants(string, string)"/> grants one, and every role granted as a drain's before and named no longer
    /// stripped of what that granted (the audit's drain policies for it, its select on the audit, the privileges each module
    /// declares on its drain tables and functions, its use of the schema), nothing else of it touched. The roles are kept by
    /// oid in <c>levee_drain_role</c>, so a renamed role is still the one granted; the first run reads a database an earlier
    /// release granted for the roles its audit's drain policies name, and later runs take only what they recorded, so a drain
    /// the owner grants by hand stays. Run by the owner after <see cref="Grants(string, string)"/>, in the grants' transaction,
    /// every deploy.
    /// </summary>
    public static string Drains(IReadOnlyList<string> roles, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(roles);
        Identifier(schema, nameof(schema));
        foreach (var role in roles)
        {
            Identifier(role, nameof(roles));
        }
        var distinct = roles.Distinct(StringComparer.Ordinal).ToList();
        var named = distinct.Count == 0 ? "array[]::text[]" : $"array[{string.Join(", ", distinct.Select(r => $"'{r}'"))}]";
        var audits = $"to_regclass('{schema}.{AuditTable}'), to_regclass('{schema}.{AuditAggregateTable}')";
        return $$"""
            do $levee$
            declare r record;
            declare f record;
            declare first boolean := to_regclass('{{schema}}.{{DrainRoleTable}}') is null;
            begin
              create table if not exists {{schema}}.{{DrainRoleTable}} (role oid primary key);
              revoke all on table {{schema}}.{{DrainRoleTable}} from public;
              -- Once, where an earlier release granted drains and kept no record: the roles its audit's drain policies name.
              if first then
                insert into {{schema}}.{{DrainRoleTable}} (role)
                  select distinct o.oid from pg_policy p cross join lateral unnest(p.polroles) as o(oid)
                  where p.polrelid in ({{audits}}) and p.polname like 'levee\_drain\_%' and o.oid <> 0
                  on conflict do nothing;
              end if;
              for r in select d.role, g.rolname from {{schema}}.{{DrainRoleTable}} d left join pg_roles g on g.oid = d.role
                       where g.rolname is null or g.rolname <> all ({{named}}) order by d.role loop
                if r.rolname is not null then
                  for f in select p.polname, p.polrelid from pg_policy p
                           where p.polrelid in ({{audits}}) and p.polname like 'levee\_drain\_%' and r.role = any (p.polroles) loop
                    execute format('drop policy %I on %s', f.polname, f.polrelid::regclass);
                  end loop;
                  execute format('revoke select on {{schema}}.{{AuditTable}}, {{schema}}.{{AuditAggregateTable}} from %I', r.rolname);
                  if to_regclass('{{schema}}.{{ModuleTableTable}}') is not null then
                    for f in select t.relation, t.privileges from {{schema}}.{{ModuleTableTable}} t where t.role = 'drain' loop
                      if to_regclass(f.relation) is not null then
                        execute format('revoke %s on %s from %I', array_to_string(f.privileges, ', '), to_regclass(f.relation), r.rolname);
                      end if;
                    end loop;
                  end if;
                  if to_regclass('{{schema}}.{{ModuleFunctionTable}}') is not null then
                    for f in select m.function from {{schema}}.{{ModuleFunctionTable}} m where m.role = 'drain' loop
                      if to_regprocedure(f.function) is not null then
                        execute format('revoke execute on function %s from %I', to_regprocedure(f.function), r.rolname);
                      end if;
                    end loop;
                  end if;
                  execute format('revoke usage on schema {{schema}} from %I', r.rolname);
                end if;
                delete from {{schema}}.{{DrainRoleTable}} d where d.role = r.role;
              end loop;
              insert into {{schema}}.{{DrainRoleTable}} (role) select g.oid from pg_roles g where g.rolname = any ({{named}}) on conflict do nothing;
            end $levee$;
            {{string.Join(Environment.NewLine, distinct.Select(role => DrainGrants(role, schema)))}}
            """;
    }

    /// <summary>
    /// What a drain's role may reach, run by the owner after <see cref="Grants(string, string)"/>: the audit and the aggregates it names, every
    /// scope's (a policy of their own, for this role alone), and the tables and functions each Levee module installed here
    /// declares for a drain (the events module's: each drain's cursor, what it rejected for good, and the owner's replay of those
    /// taken and settled through two functions), each table with only the privileges declared, and nothing else. Like <see cref="Grants(string, string)"/>, it resets the role to that list
    /// (whatever it held from before, in any schema, is revoked), and refuses one that would still reach more, so it's run
    /// again on a role reused from an earlier setup. A role of its own, never the app's runtime role, which reads one scope at a
    /// time, nor the jobs role, which reaches none of the app's tables: a drain reads every scope's audit. It writes nothing of
    /// the app's and reads none of its tables.
    /// </summary>
    public static string DrainGrants(string role, string schema = "public")
    {
        Identifier(role, nameof(role));
        Identifier(schema, nameof(schema));
        // One statement, so all or nothing under any client: a refusal leaves the role as it was.
        return $"""
            do $levee$
            declare r record;
            declare residue text;
            declare reached text;
            declare belongs text;
            declare allowed text[];
            begin
              -- Asked only once the function exists: the expression is planned whole, so a missing function would fail it either way.
              if to_regprocedure('{schema}.levee_runtime()') is not null then
                if {schema}.levee_runtime() = '{role}' then
                  raise exception '{role} is the app''s runtime role, which reads one scope at a time: a drain reads every scope''s audit'
                    using hint = 'Fix: create a role of its own for the drain (create role levee_drain login ...), and grant it this.';
                end if;
              end if;
              -- The jobs role is the one the worker policy on Oxbow's own job table (the one Levee's enqueue trigger guards) names: it reaches
              -- the queue and none of the app's tables.
              if exists (select 1 from pg_policy p join pg_trigger t on t.tgrelid = p.polrelid and t.tgname = 'levee_oxbow_enqueue'
                         where p.polname = 'levee_oxbow_worker' and '{role}'::regrole = any(p.polroles)) then
                raise exception '{role} is the jobs role, which works the queue and reaches none of the app''s tables: a drain reads every scope''s audit'
                  using hint = 'Fix: create a role of its own for the drain (create role levee_drain login ...), and grant it this.';
              end if;
              -- The drains' tables from before 0.17.0, which the events module installs and declares now: a role that reaches them
              -- (a drain still working) is granted again only once it has, or it would lose its cursor here; refused before anything
              -- changes. A role that doesn't reach them loses nothing.
              if to_regclass('{schema}.{EventCursorTable}') is not null
                 and (has_table_privilege('{role}', '{schema}.{EventCursorTable}', 'SELECT, INSERT, UPDATE, DELETE')
                   or (to_regclass('{schema}.{EventRejectedTable}') is not null
                     and has_table_privilege('{role}', '{schema}.{EventRejectedTable}', 'SELECT, INSERT, UPDATE, DELETE'))) then
                if to_regclass('{schema}.{ModuleTableTable}') is null then
                  {EventsUninstalled(schema, role)}
                end if;
                if not exists (select 1 from {schema}.{ModuleTableTable} t where t.role = 'drain' and to_regclass(t.relation) = '{schema}.{EventCursorTable}'::regclass) then
                  {EventsUninstalled(schema, role)}
                end if;
              end if;
            {Reset(role, "the drain's role holds the drain's grants", "the drain's grants")}
              execute 'grant usage on schema {schema} to {role}';
              execute 'grant select on {schema}.{AuditTable}, {schema}.{AuditAggregateTable} to {role}';
            {ModuleTableGrants(schema, role)}
            {ModuleFunctionGrants(schema, role, ModuleRole.Drain)}
              execute 'drop policy if exists levee_drain_{role} on {schema}.{AuditTable}';
              execute 'create policy levee_drain_{role} on {schema}.{AuditTable} for select to {role} using (true)';
              execute 'drop policy if exists levee_drain_{role} on {schema}.{AuditAggregateTable}';
              execute 'create policy levee_drain_{role} on {schema}.{AuditAggregateTable} for select to {role} using (true)';
              -- What the role holds in effect, through itself, a role it belongs to, PUBLIC or ownership, against the drain's list:
              -- an allow-list over the ACLs, as the runtime role's is, each module's tables from what it recorded, as they were granted.
            {ModuleTablesAllowed(schema)}
              with held as (
                select c.oid, x.grantee, x.privilege_type from pg_class c cross join lateral aclexplode(c.relacl) x where c.relacl is not null
                union all
                select a.attrelid, x.grantee, x.privilege_type from pg_attribute a cross join lateral aclexplode(a.attacl) x where a.attacl is not null
              )
              select string_agg(distinct c.oid::regclass::text, ', ') into reached from pg_class c
              join pg_namespace s on s.oid = c.relnamespace
              where c.relkind in ('r', 'p', 'v', 'm', 'f', 'S') and s.nspname <> 'information_schema' and s.nspname not like E'pg\\_%'
                and not exists (select 1 from pg_depend e where e.classid = 'pg_class'::regclass and e.objid = c.oid and e.deptype = 'e')
                and (pg_has_role('{role}', c.relowner, 'member')
                  or exists (select 1 from held h
                    where h.oid = c.oid and (h.grantee = 0 or pg_has_role('{role}', h.grantee, 'member'))
                      and not (c.oid in ('{schema}.{AuditTable}'::regclass, '{schema}.{AuditAggregateTable}'::regclass) and h.privilege_type = 'SELECT')
                      and (c.oid::text || ':' || h.privilege_type) <> all (allowed)));
              if reached is not null then
                raise exception '{role} reaches more than the drain''s tables allow: %', reached
                  using hint = 'Fix: it reaches them through PUBLIC: as the owner of each, revoke the grant from PUBLIC, and grant what needs it to its role alone. Then run the drain''s grants again.';
              end if;
            {Beyond(role, "the drain's grants")}
            end $levee$;
            """;
    }
}

public static partial class LeveeSchema
{
    /// <summary>
    /// What a separate context's role may reach (a library's store: sign-in's users and tokens), run by the owner after the
    /// library's migrations: every table and sequence in <paramref name="store"/> but <paramref name="ownerOnly"/> (its
    /// migrations' history), and nothing else. Like <see cref="Grants(string, string)"/> it resets the role to that list and
    /// refuses one that would still reach more, so it's run again every deploy; a role of its own, never the app's runtime
    /// role nor the jobs role, so no connection of the app's reads the store, and the store's reads none of the app's.
    /// </summary>
    internal static string StoreGrants(string role, string store, IReadOnlyList<string> ownerOnly, string what, string schema = "public")
    {
        Identifier(role, nameof(role));
        Identifier(store, nameof(store));
        Identifier(schema, nameof(schema));
        foreach (var table in ownerOnly)
        {
            Identifier(table, nameof(ownerOnly));
        }
        var kept = ownerOnly.Count == 0 ? "''" : string.Join(", ", ownerOnly.Select(t => $"'{t}'"));
        return $"""
            do $levee$
            declare r record;
            declare residue text;
            declare reached text;
            declare belongs text;
            begin
              if to_regprocedure('{schema}.levee_runtime()') is not null then
                if {schema}.levee_runtime() = '{role}' then
                  raise exception '{role} is the app''s runtime role, and {what} is a store no connection of the app''s reads'
                    using hint = 'Fix: a role of its own for the store (create role {store} login ...), its login the Host''s Postgres:Logins:{store}.';
                end if;
              end if;
              if exists (select 1 from pg_policy p join pg_trigger t on t.tgrelid = p.polrelid and t.tgname = 'levee_oxbow_enqueue'
                         where p.polname = 'levee_oxbow_worker' and '{role}'::regrole = any(p.polroles)) then
                raise exception '{role} is the jobs role, which works the queue alone, and {what} is a store of its own'
                  using hint = 'Fix: a role of its own for the store (create role {store} login ...), its login the Host''s Postgres:Logins:{store}.';
              end if;
            {Reset(role, $"the store's role holds {what}", $"the grants of {what}")}
              execute 'grant usage on schema {store} to {role}';
              for r in select c.oid::regclass::text as name, c.relkind from pg_class c join pg_namespace n on n.oid = c.relnamespace
                       where n.nspname = '{store}' and c.relkind in ('r', 'p', 'S') and c.relname not in ({kept}) loop
                if r.relkind = 'S' then
                  execute format('grant usage, select on sequence %s to {role}', r.name);
                else
                  execute format('grant select, insert, update, delete on %s to {role}', r.name);
                end if;
              end loop;
              with held as (
                select c.oid, x.grantee, x.privilege_type from pg_class c cross join lateral aclexplode(c.relacl) x where c.relacl is not null
                union all
                select a.attrelid, x.grantee, x.privilege_type from pg_attribute a cross join lateral aclexplode(a.attacl) x where a.attacl is not null
              )
              select string_agg(distinct c.oid::regclass::text, ', ') into reached from pg_class c
              join pg_namespace s on s.oid = c.relnamespace
              where c.relkind in ('r', 'p', 'v', 'm', 'f', 'S') and s.nspname <> 'information_schema' and s.nspname not like E'pg\\_%'
                and not exists (select 1 from pg_depend e where e.classid = 'pg_class'::regclass and e.objid = c.oid and e.deptype = 'e')
                and (pg_has_role('{role}', c.relowner, 'member')
                  or exists (select 1 from held h
                    where h.oid = c.oid and (h.grantee = 0 or pg_has_role('{role}', h.grantee, 'member'))
                      and h.privilege_type <> all (case
                        when s.nspname = '{store}' and c.relname not in ({kept}) and c.relkind = 'S' then array['USAGE', 'SELECT']
                        when s.nspname = '{store}' and c.relname not in ({kept}) then array['SELECT', 'INSERT', 'UPDATE', 'DELETE']
                        else array[]::text[] end)));
              if reached is not null then
                raise exception '{role} reaches more than {what} allows: %', reached
                  using hint = 'Fix: it reaches them through PUBLIC: as the owner of each, revoke the grant from PUBLIC, and grant what needs it to its role alone. Then run these grants again.';
              end if;
            {Beyond(role, $"the grants of {what}")}
            end $levee$;
            """;
    }
}
