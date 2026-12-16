do $levee$
declare r record;
declare t regclass;
declare residue text;
declare reached text;
declare belongs text;
begin
  -- What no grant gives and no revoke takes: a role above row-level security, one that makes roles or databases, or
  -- one that streams the whole cluster (pg_basebackup reads every table, past any policy).
  select string_agg(attribute, ', ') into residue from pg_roles x
    cross join lateral unnest(array[case when x.rolsuper then 'superuser' end, case when x.rolbypassrls then 'bypassrls' end,
      case when x.rolcreaterole then 'createrole' end, case when x.rolcreatedb then 'createdb' end,
      case when x.rolreplication then 'replication' end]) attribute
    where x.oid = 'app'::regrole and attribute is not null;
  if residue is not null then
    raise exception 'app is %, which no grant gives and no revoke takes back', residue
      using hint = 'Fix: alter role app nosuperuser nobypassrls nocreaterole nocreatedb noreplication: the runtime role holds Levee''s grants and nothing else. Then run Levee''s grants again.';
  end if;
  -- A role it belongs to lends it everything that role holds, a predefined one (pg_read_all_data) included, none of it
  -- in any ACL: the role belongs to none.
  select string_agg(granted.rolname, ', ') into belongs from pg_auth_members m join pg_roles granted on granted.oid = m.roleid
  where m.member = 'app'::regrole;
  if belongs is not null then
    raise exception 'app belongs to %, and holds whatever that holds', belongs
      using hint = 'Fix: revoke each from app: the runtime role holds Levee''s grants and nothing else. Then run Levee''s grants again.';
  end if;
  -- What it owns, it may do anything with, granted or not: given to someone else, never revoked.
  select string_agg(pg_describe_object(d.classid, d.objid, d.objsubid), ', ') into residue from pg_shdepend d
  where d.refclassid = 'pg_authid'::regclass and d.refobjid = 'app'::regrole and d.deptype = 'o'
    and d.dbid in (0, (select oid from pg_database where datname = current_database()));
  if residue is not null then
    raise exception 'app owns %, and an owner does anything with what it owns, granted or not', residue
      using hint = 'Fix: give what it owns to the role that owns the schema, as a superuser or a member of both: reassign owned by app to <owner>; the runtime role holds Levee''s grants and nothing else. Then run Levee''s grants again.';
  end if;
  -- Everything granted to it, on every kind of object, as Postgres records it: each revoked, as the one granting runs it.
  for r in select d.classid, d.objid from pg_shdepend d
           where d.refclassid = 'pg_authid'::regclass and d.refobjid = 'app'::regrole and d.deptype = 'a'
             and d.dbid in (0, (select oid from pg_database where datname = current_database())) loop
    begin
      if r.classid = 'pg_class'::regclass then
        -- A table's columns go with it.
        execute format('revoke all on %s from app', r.objid::regclass);
      elsif r.classid = 'pg_proc'::regclass then
        execute format('revoke all on routine %s from app', r.objid::regprocedure);
      elsif r.classid = 'pg_namespace'::regclass then
        execute format('revoke all on schema %I from app', (select nspname from pg_namespace where oid = r.objid));
      elsif r.classid = 'pg_database'::regclass then
        -- Connecting is the database's to allow, as it does for every role: only what makes things in it goes.
        execute format('revoke create, temporary on database %I from app', (select datname from pg_database where oid = r.objid));
      elsif r.classid = 'pg_largeobject'::regclass then
        execute format('revoke all on large object %s from app', r.objid);
      elsif r.classid = 'pg_type'::regclass then
        execute format('revoke all on type %s from app', r.objid::regtype);
      elsif r.classid = 'pg_language'::regclass then
        execute format('revoke all on language %I from app', (select lanname from pg_language where oid = r.objid));
      elsif r.classid = 'pg_foreign_data_wrapper'::regclass then
        execute format('revoke all on foreign data wrapper %I from app', (select fdwname from pg_foreign_data_wrapper where oid = r.objid));
      elsif r.classid = 'pg_foreign_server'::regclass then
        execute format('revoke all on foreign server %I from app', (select srvname from pg_foreign_server where oid = r.objid));
      elsif r.classid = 'pg_tablespace'::regclass then
        execute format('revoke all on tablespace %I from app', (select spcname from pg_tablespace where oid = r.objid));
      elsif r.classid = to_regclass('pg_catalog.pg_parameter_acl') then
        execute format('revoke all on parameter %s from app', (select parname from pg_parameter_acl where oid = r.objid));
      end if;
    exception when insufficient_privilege then null;
    end;
  end loop;
  for r in select distinct o.rolname as grantor, n.nspname, d.defaclobjtype from pg_default_acl d
           join pg_roles o on o.oid = d.defaclrole
           left join pg_namespace n on n.oid = d.defaclnamespace
           cross join lateral aclexplode(d.defaclacl) g
           where g.grantee = 'app'::regrole and pg_has_role(d.defaclrole, 'member') loop
    execute format('alter default privileges for role %I %s revoke all on %s from app', r.grantor,
      case when r.nspname is null then '' else format('in schema %I', r.nspname) end,
      case r.defaclobjtype when 'r' then 'tables' when 'S' then 'sequences' when 'f' then 'functions' when 'T' then 'types' else 'schemas' end);
  end loop;
  -- What's left another role granted, which this one can't take back: named, so whoever granted it does. Connecting
  -- to the database, which every role needs, is left.
  select string_agg(pg_describe_object(d.classid, d.objid, d.objsubid), ', ') into residue from pg_shdepend d
  where d.refclassid = 'pg_authid'::regclass and d.refobjid = 'app'::regrole and d.deptype = 'a'
    and d.dbid in (0, (select oid from pg_database where datname = current_database()))
    and not (d.classid = 'pg_database'::regclass and not exists (select 1 from pg_database b cross join lateral aclexplode(b.datacl) x
      where b.oid = d.objid and x.grantee = 'app'::regrole and x.privilege_type <> 'CONNECT'));
  if residue is not null then
    raise exception 'Levee can''t reset app to its allow-list: it still holds what another role granted on %', residue
      using hint = 'Fix: as the role that granted each (its owner, or one granted it with grant option), revoke it from app; or alter default privileges ... revoke ... from app. Then run Levee''s grants again.';
  end if;
  execute 'grant usage on schema public to app';
  -- Here too, for an installation whose schema an app's migration made once and never upgrades.
  execute 'revoke all on function public.levee_scope(), public.levee_platform() from public';
  if exists (select 1 from pg_proc p cross join lateral aclexplode(coalesce(p.proacl, acldefault('f', p.proowner))) x
             where p.oid in ('public.levee_scope()'::regprocedure, 'public.levee_platform()'::regprocedure)
               and x.grantee = 0 and x.privilege_type = 'EXECUTE') then
    raise exception 'PUBLIC may still run public.levee_scope() or public.levee_platform(), which every policy reads the scope through, so a login granted a table could read every scope''s rows'
      using hint = 'Fix: as the role that granted it, revoke execute on function public.levee_scope(), public.levee_platform() from public; as their owner, run this again.';
  end if;
  execute 'grant execute on function public.levee_scope(), public.levee_platform() to app';
  execute 'grant execute on function public.levee_audit_write(uuid, text, text, text, jsonb) to app';
  -- An installation from before alpha.5 audits no aggregates until the owner upgrades it (LeveeSchema.Upgrade).
  if to_regprocedure('public.levee_audit_write(uuid, text, text, text, jsonb, jsonb)') is not null then
    execute 'grant execute on function public.levee_audit_write(uuid, text, text, text, jsonb, jsonb) to app';
  end if;
  if to_regprocedure('public.levee_audit_write(uuid, text, text, text, jsonb, jsonb, jsonb)') is not null then
    execute 'grant execute on function public.levee_audit_write(uuid, text, text, text, jsonb, jsonb, jsonb) to app';
  end if;
  -- An installation from before alpha.3 has no idempotency keys until the owner adds them (LeveeSchema.Upgrade).
  if to_regprocedure('public.levee_idempotency_claim(text, text, text, bytea, boolean)') is not null then
    execute 'grant execute on function public.levee_idempotency_claim(text, text, text, bytea, boolean), '
      || 'public.levee_idempotency_complete(text, text, text, text, interval) to app';
  end if;
  -- An installation from before alpha.5 keeps no process's keys until the owner upgrades it.
  if to_regprocedure('public.levee_idempotency_sweep_processes(regclass)') is not null then
    execute 'grant execute on function public.levee_idempotency_complete(text, text, text, text), '
      || 'public.levee_idempotency_sweep_processes(regclass) to app';
  end if;
  -- An installation from before 0.9.0 counts no quota until the owner upgrades it, and a quota's operation is refused.
  if to_regprocedure('public.levee_quota_take(text, text, text, integer, integer)') is not null then
    execute 'grant execute on function public.levee_quota_take(text, text, text, integer, integer) to app';
  end if;
  -- An installation from before 0.11.0 has no secret to make a vendor's key under until the owner upgrades it, and a keyed
  -- action's Host doesn't start. The table isn't the role's: it reads the secret through the function alone.
  if to_regprocedure('public.levee_vendor_key_secret()') is not null then
    execute 'grant execute on function public.levee_vendor_key_secret() to app';
  end if;
  -- An installation from before 0.10.0 counts no member's value until the owner upgrades it, and such a quota's operation is refused.
  if to_regprocedure('public.levee_quota_take_value(text, text, bytea, integer, integer)') is not null then
    execute 'grant execute on function public.levee_quota_take_value(text, text, bytea, integer, integer) to app';
  end if;
  -- An installation from before 0.12.0 counts nothing across a parent or the platform until the owner upgrades it, and
  -- such a quota's Host doesn't start.
  if to_regprocedure('public.levee_quota_take_across(text, text, integer, integer)') is not null then
    execute 'grant execute on function public.levee_quota_take_across(text, text, integer, integer) to app';
  end if;
  -- An installation from before alpha.5.1 records no billed send until the owner upgrades it, and refuses one. Its
  -- record is read by the role and written only through the writers: its policies are its own, not an app table's.
  if to_regclass('public.levee_billed_send') is not null then
    execute 'grant select on public.levee_billed_send to app';
  end if;
  -- An installation from before 0.10.0 names no billed send's endpoint origin until the owner upgrades it.
  if to_regprocedure('public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text)') is not null then
    execute 'grant execute on function public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text), '
      || 'public.levee_billed_send_end(uuid, text, integer, text, boolean, integer) to app';
  end if;
  if to_regprocedure('public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text, regclass, bigint)') is not null then
    execute 'grant execute on function public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text, regclass, bigint) to app';
  end if;
  -- 0.9.x's writer, which forwards to this release's: granted where it's there, so an instance of 0.9.x still records.
  if to_regprocedure('public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid)') is not null then
    execute 'grant execute on function public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid), '
      || 'public.levee_billed_send_end(uuid, text, integer, text, boolean, integer) to app';
  end if;
  -- alpha.6.1's writer, which forwards to this release's: granted where it's there, so an instance of alpha.6.1 still records.
  if to_regprocedure('public.levee_billed_send_begin(uuid, text, text, text, text, text, text)') is not null then
    execute 'grant execute on function public.levee_billed_send_begin(uuid, text, text, text, text, text, text), '
      || 'public.levee_billed_send_end(uuid, text, integer, text, boolean, integer) to app';
  end if;
  -- An installation from before 0.9.0 keeps no once marker until the owner upgrades it. Read as the billed sends are,
  -- and written only through its writers.
  if to_regclass('public.levee_once') is not null then
    execute 'grant select on public.levee_once to app';
    execute 'grant execute on function public.levee_once_claim(text, text, text, text, text, interval, regclass, bigint), public.levee_once_hand(uuid, uuid, interval, interval), public.levee_once_reclaim(uuid, bigint, interval, regclass, bigint), public.levee_once_end(uuid, uuid, text), public.levee_once_settle(uuid, boolean) to app';
  end if;
  -- An installation from before 0.11.0 keeps no connection's OAuth grant until the owner upgrades it. Neither table is the
  -- role's: it reaches a grant through the writers alone.
  if to_regprocedure('public.levee_oauth_grant_decide(text, text, text, text, uuid, uuid, public.levee_oauth_ask, bigint, bigint, uuid, public.levee_oauth_refresh_outcome, bytea, interval, bytea, interval, interval)') is not null then
    execute 'grant execute on function public.levee_oauth_grant_decide(text, text, text, text, uuid, uuid, public.levee_oauth_ask, bigint, bigint, uuid, public.levee_oauth_refresh_outcome, bytea, interval, bytea, interval, interval), public.levee_oauth_consent_begin(text, text, text, text, uuid, uuid, bytea), public.levee_oauth_consent_end(text, text, text, text, uuid, uuid, bigint, bytea, interval, bytea), public.levee_oauth_disconnect(text, text, text, text, uuid, uuid) to app';
  end if;
  -- An installation from before alpha.6.1 keeps no read until the owner upgrades it.
  if to_regprocedure('public.levee_read_generations()') is not null then
    execute 'grant execute on function public.levee_read_generations() to app';
  end if;
  -- An installation from before alpha.6.3 has no parents until the owner upgrades it.
  if to_regprocedure('public.levee_parent()') is not null then
    execute 'grant execute on function public.levee_parent(), public.levee_scope_parent_pin(), '
      || 'public.levee_scope_parents_declared(), public.levee_scope_parents_problems() to app';
  end if;
  -- An installation from before alpha.6.6 holds no caller to a parent until the owner upgrades it.
  if to_regprocedure('public.levee_scope_parent_hold(text)') is not null then
    execute 'grant execute on function public.levee_scope_parent_hold(text), public.levee_scope_parent_pin_level(text), '
      || 'public.levee_partition_claim(text, text), public.levee_partition_route(text) to app';
  end if;
  -- An installation from before alpha.6.6 records no job's end until the owner upgrades it.
  if to_regprocedure('public.levee_job_end_succeed(regclass, bigint, timestamptz)') is not null then
    execute 'grant execute on function public.levee_job_end_hold(regclass, bigint, timestamptz), public.levee_job_end_succeed(regclass, bigint, timestamptz), public.levee_job_end_reached(regclass, bigint, timestamptz), public.levee_job_end_decide(regclass, bigint, timestamptz, text, text, text, integer, boolean, text, text, boolean, text, text), public.levee_job_end_find(regclass, bigint), public.levee_job_end_take(regclass, bigint), public.levee_job_end_delivered(regclass, bigint), public.levee_job_end_refuse(regclass, bigint, timestamptz, text, text, boolean, text, boolean, text, text, text, text, text, integer), public.levee_job_end_stranded(regclass), public.levee_job_end_sweep(regclass), public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, regclass, bigint) to app';
  end if;
  -- An installation from before 0.9.0 marks no job whose run reached a vendor unbilled until the owner upgrades it.
  if to_regprocedure('public.levee_job_end_reach(regclass, bigint, timestamptz)') is not null then
    execute 'grant execute on function public.levee_job_end_reach(regclass, bigint, timestamptz) to app';
  end if;
  -- An installation from before 0.10.0 (alpha.6.7, for any) keeps no vendor's deliveries until the owner upgrades it.
  if to_regprocedure('public.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer)') is not null then
    execute 'grant execute on function public.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer), public.levee_inbound_hold(uuid, regclass, bigint, timestamptz), public.levee_inbound_load(regclass, bigint, timestamptz), public.levee_inbound_decide(uuid, text, text), public.levee_inbound_decision(uuid, text), public.levee_inbound_hand(uuid, regclass, bigint, timestamptz, text), public.levee_inbound_settle(regclass, bigint, timestamptz, text, text, text), public.levee_inbound_stranded(regclass, text), public.levee_inbound_requeue(uuid, regclass, text), public.levee_inbound_sweep(text, interval, interval), public.levee_inbound_list(text, timestamptz, integer), public.levee_inbound_replay(uuid, regclass, jsonb) to app';
  end if;
  -- An installation from before 0.12.0 (0.9.0, for any) polls no vendor until the owner upgrades it.
  if to_regprocedure('public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], text[], text[], text[], interval)') is not null then
    execute 'grant execute on function public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], text[], text[], text[], interval), public.levee_inbound_poll_cursors(text), public.levee_inbound_poll_claim(text, text, text, text, interval), public.levee_inbound_poll_accept(regclass, text, text, text, uuid, text, text, interval, jsonb, text, text, text, text, text, text, integer), public.levee_inbound_poll_refused(text, text, text, uuid, text, interval), public.levee_inbound_poll_release(text, text, text, uuid), public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], interval), public.levee_inbound_poll_claim(text, text, text, interval), public.levee_inbound_poll_accept(regclass, text, text, uuid, text, text, jsonb, text, text, text, text, text, text, integer), public.levee_inbound_poll_refused(text, text, uuid, text, interval), public.levee_inbound_poll_release(text, text, uuid) to app';
  end if;
  -- An installation from before 0.11.0 holds no vendor's socket until the owner upgrades it.
  if to_regprocedure('public.levee_inbound_socket_due(regclass, text, text, text[], text[], text[], text[], interval, interval)') is not null then
    execute 'grant execute on function public.levee_inbound_socket_take(text, text, text, uuid, interval, interval), public.levee_inbound_socket_renew(text, text, uuid, interval), public.levee_inbound_socket_accept(regclass, text, text, uuid, text, text, uuid, text, text, text, text, text, text, text, text, integer), public.levee_inbound_socket_release(text, text, uuid), public.levee_inbound_socket_holders(text), public.levee_inbound_socket_fence(text, text, uuid), public.levee_inbound_socket_due(regclass, text, text, text[], text[], text[], text[], interval, interval) to app';
  end if;
  -- An installation from before 0.8.0 holds no memberships until the owner upgrades it.
  if to_regprocedure('public.levee_membership_pin()') is not null then
    execute 'grant execute on function public.levee_membership_pin(), public.levee_membership_list(), public.levee_membership_mine(), public.levee_membership_grant(text, text, text), public.levee_membership_revoke(text, text) to app';
  end if;
  -- An installation from before invitations joins no one to a partition until the owner upgrades it.
  if to_regprocedure('public.levee_membership_found(text)') is not null then
    execute 'grant execute on function public.levee_membership_found(text), public.levee_invitation_accept(text[], text[], text), public.levee_invitation_slot(text), public.levee_invitation_invite(uuid, text, text, text, timestamptz), public.levee_invitation_revoke(uuid), public.levee_invitation_list(), public.levee_invitation_mine(text[]), public.levee_invitation_decline(uuid, text[]) to app';
  end if;
  -- An installation from before 0.10.0 holds no membership at a parent until the owner upgrades it.
  if to_regprocedure('public.levee_parent_membership_pin(text)') is not null then
    execute 'grant execute on function public.levee_membership_pin_inherited(), public.levee_parent_membership_pin(text), public.levee_parent_membership_list(), public.levee_parent_membership_grant(text, text, text), public.levee_parent_membership_revoke(text, text), public.levee_parent_membership_mine(), public.levee_parent_membership_found(text, text, text), public.levee_parent_invitation_slot(text), public.levee_parent_invitation_invite(uuid, text, text, text, timestamptz), public.levee_parent_invitation_revoke(uuid), public.levee_parent_invitation_list(), public.levee_parent_invitation_accept(text, text[], text[], text), public.levee_parent_invitation_mine(text[]), public.levee_parent_invitation_decline(uuid, text[]) to app';
  end if;
  -- An installation from before 0.12.0 lets the platform administer no parent's membership until the owner upgrades it.
  if to_regprocedure('public.levee_parent_membership_admin_list(text)') is not null then
    execute 'grant execute on function public.levee_parent_membership_admin_list(text), public.levee_parent_membership_admin_grant(text, text, text, text), public.levee_parent_membership_admin_revoke(text, text, text), public.levee_parent_invitation_admin_slot(text, text), public.levee_parent_invitation_admin_invite(text, uuid, text, text, text, timestamptz), public.levee_parent_invitation_admin_revoke(text, uuid), public.levee_parent_invitation_admin_list(text) to app';
  end if;
  -- An installation from before 0.8.0 keeps no API keys, and one from before 0.15.0 none by its lead, until the owner upgrades it.
  if to_regprocedure('public.levee_api_key_resolve(text, text)') is not null then
    execute 'grant execute on function public.levee_api_key_issue(uuid, text, text, bytea, text[], timestamptz), public.levee_api_key_revoke(uuid), public.levee_api_key_list(), public.levee_api_key_resolve(text, text), public.levee_api_key_touch(uuid) to app';
  end if;
  -- An installation from before 0.10.0 registers no clients until the owner upgrades it.
  if to_regprocedure('public.levee_registered_client_resolve(text)') is not null then
    execute 'grant execute on function public.levee_registered_client_issue(uuid, text, bytea, text[]), public.levee_registered_client_revoke(uuid), public.levee_registered_client_list(), public.levee_registered_client_resolve(text), public.levee_registered_client_live(uuid), public.levee_registered_client_activate(text) to app';
  end if;
  -- An installation from before 0.12.0 keeps no staff until the owner upgrades it.
  if to_regprocedure('public.levee_staff_match(text, text[])') is not null then
    execute 'grant execute on function public.levee_staff_grant(uuid, text, text), public.levee_staff_revoke(uuid), public.levee_staff_list(), public.levee_staff_match(text, text[]), public.levee_staff_live(uuid, text) to app';
  end if;
  -- An installation from before 0.15.0 lists no credential leads until the owner upgrades it.
  if to_regprocedure('public.levee_credential_leads()') is not null and to_regprocedure('public.levee_credential_leads_unlisted()') is not null then
    execute 'grant execute on function public.levee_credential_leads(), public.levee_credential_leads_unlisted() to app';
  end if;
  -- An installation from before 0.12.0 hands over no client, and registers none at a parent, until the owner upgrades it.
  if to_regprocedure('public.levee_registered_client_take(text)') is not null then
    execute 'grant execute on function public.levee_registered_client_issue(uuid, text, bytea, text[], boolean), public.levee_registered_client_hand_over(uuid), public.levee_registered_client_listed(), public.levee_registered_client_find(text), public.levee_registered_client_take(text) to app';
  end if;
  -- alpha.6's writer, which forwards to this release's: granted where it's there, so an instance of alpha.6 still records.
  if to_regprocedure('public.levee_billed_send_begin(uuid, text, text, text, text, text)') is not null then
    execute 'grant execute on function public.levee_billed_send_begin(uuid, text, text, text, text, text), '
      || 'public.levee_billed_send_end(uuid, text, integer, text, boolean, integer) to app';
  end if;
  execute $ddl$create or replace function public.levee_runtime() returns text language sql immutable as $body$ select 'app' $body$$ddl$;
  execute $ddl$create or replace function public.levee_runtime_sequences(t regclass) returns void language plpgsql as $body$
    declare s regclass;
    begin
      for s in select d.objid::regclass from pg_depend d join pg_class c on c.oid = d.objid
               where c.relkind = 'S' and d.refobjid = t and d.deptype in ('a', 'i') loop
        execute format('grant usage, select on sequence %s to %I', s, public.levee_runtime());
      end loop;
    end $body$$ddl$;
  -- This installation's policies only: each reads this schema's functions, so another installation's tables (and its
  -- audit) stay its own role's.
  for t in select distinct p.polrelid::regclass from pg_policy p
           join pg_depend d on d.classid = 'pg_policy'::regclass and d.objid = p.oid and d.refclassid = 'pg_proc'::regclass
           where p.polname in ('levee_scope', 'levee_shared_read', 'levee_shared_write', 'levee_parent_read', 'levee_parent_write', 'levee_platform_only', 'levee_partition_read', 'levee_partition_write')
             and d.refobjid in ('public.levee_scope()'::regprocedure, 'public.levee_platform()'::regprocedure) loop
    execute format('grant usage on schema %I to app', (select n.nspname from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = t));
    execute format(case when t in ('public.levee_audit'::regclass, to_regclass('public.levee_audit_aggregate'), to_regclass('public.levee_audit_part'),
                                  to_regclass('public.levee_billed_send'), to_regclass('public.levee_once')) then 'grant select on %s to app'
                        else 'grant select, insert, update, delete on %s to app' end, t);
    perform public.levee_runtime_sequences(t);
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
    where p.polname in ('levee_scope', 'levee_shared_read', 'levee_shared_write', 'levee_parent_read', 'levee_parent_write', 'levee_platform_only', 'levee_partition_read', 'levee_partition_write')
      and d.refobjid in ('public.levee_scope()'::regprocedure, 'public.levee_platform()'::regprocedure)
  )
  select string_agg(distinct c.oid::regclass::text, ', ') into reached from pg_class c
  join pg_namespace s on s.oid = c.relnamespace
  where c.relkind in ('r', 'p', 'v', 'm', 'f', 'S') and s.nspname <> 'information_schema' and s.nspname not like 'pg\_%'
    -- An extension's own relations (PostGIS's spatial_ref_sys, granted to PUBLIC) are the extension's, not the app's.
    and not exists (select 1 from pg_depend e where e.classid = 'pg_class'::regclass and e.objid = c.oid and e.deptype = 'e')
    and (pg_has_role('app', c.relowner, 'member')
      or exists (select 1 from held h
        where h.oid = c.oid and (h.grantee = 0 or pg_has_role('app', h.grantee, 'member'))
          and h.privilege_type <> all (case
            -- Its audit, its billed sends and its once markers: read, and added to through Levee's writers alone.
            when c.oid in ('public.levee_audit'::regclass, to_regclass('public.levee_audit_aggregate'), to_regclass('public.levee_audit_part'),
              to_regclass('public.levee_billed_send'), to_regclass('public.levee_once')) then array['SELECT']
            -- Its own tables: what row-level security holds (truncate, say, empties every scope's rows).
            when c.oid in (select oid from ours) then array['SELECT', 'INSERT', 'UPDATE', 'DELETE']
            -- Their sequences: what an insert draws from.
            when c.relkind = 'S' and exists (select 1 from pg_depend q where q.classid = 'pg_class'::regclass and q.objid = c.oid
              and q.deptype in ('a', 'i') and q.refobjid in (select oid from ours)) then array['USAGE', 'SELECT']
            -- Another's: nothing.
            else array[]::text[] end)));
  if reached is not null then
    raise exception 'app reaches more than this installation''s tables allow: %', reached
      using hint = 'Fix: it reaches them through PUBLIC: as the owner of each, revoke the grant from PUBLIC, and grant what needs it to its role alone. Then run Levee''s grants again.';
  end if;
  execute $levee_then$do $levee_roles$
begin
  if not exists (select 1 from pg_catalog.pg_roles where rolname = 'app' and rolcanlogin) then
    raise exception 'The app''s role app isn''t a login role here'
      using hint = 'Fix: create role app login, a role of its own that owns nothing, then run the grants again.';
  end if;
  if not exists (select 1 from pg_catalog.pg_roles where rolname = 'jobs' and rolcanlogin) then
    raise exception 'The jobs role jobs isn''t a login role here'
      using hint = 'Fix: create role jobs login, a role of its own apart from the app''s, then run the grants again.';
  end if;
end $levee_roles$;
-- Whether the caller this transaction's unit of work runs as is the one a job names, where it may act: a job enqueued
-- in a scope that caller may run in (any, for a platform operation); a process's write in its own scope, whatever the
-- writing transaction's own flag (any scope only for a process the platform started).
create or replace function public.levee_oxbow_runs_as(kind text, caller jsonb, holding boolean) returns boolean
  language sql stable set search_path = pg_catalog, public as $$
  select caller ->> 0 = current_setting('levee.subject', true)
    and caller -> 1 = to_jsonb(coalesce(current_setting('levee.system', true), '') = 'on')
    and case
      when holding and kind in ('levee_process', 'levee_process_sealed') then
        (caller -> 2 = 'null' and caller -> 3 = 'false')
          or (coalesce(caller ->> 2, '') = public.levee_scope() and caller -> 3 = to_jsonb(public.levee_scope() = ''))
      -- An operation's job holds its attempt as its run's own unit of work, where its caller may act, as it enqueued it.
      when holding then kind in ('levee_operation', 'levee_operation_sealed')
        and (public.levee_platform() or caller -> 2 = 'null'
          or caller ->> 2 in (public.levee_scope(), current_setting('levee.caller_scope', true)))
      when kind in ('levee_process', 'levee_process_sealed') then public.levee_platform()
        or (coalesce(caller ->> 2, '') = public.levee_scope() and caller -> 3 = to_jsonb(public.levee_scope() = ''))
      else public.levee_platform() or caller -> 2 = 'null'
        or caller ->> 2 in (public.levee_scope(), current_setting('levee.caller_scope', true))
      end
  $$;
revoke all on function public.levee_oxbow_runs_as(text, jsonb, boolean) from public;

-- What the app's role may enqueue, whole: a row of its own transaction's, waiting to run in no batch, sequence or
-- partition (what Oxbow shares across tenants is its own to set), one of Levee's kinds stamped with the caller this
-- transaction runs as. An envelope Postgres can read names the same caller; a sealed one is held to it by the worker.
drop policy if exists levee_oxbow_enqueue on public.oxbow_job;
drop policy if exists levee_oxbow_enqueued on public.oxbow_job;
drop policy if exists levee_oxbow_enqueued_again on public.oxbow_job;
drop function if exists public.levee_oxbow_enqueues(text, jsonb, jsonb);
create or replace function public.levee_oxbow_admits(enqueued_in xid8, state text, batch_id bigint, sequence_key text,
  sequence_continue_on smallint, partition_key text, kind text, args jsonb, metadata jsonb) returns boolean
  language sql stable set search_path = pg_catalog, public as $$
  select enqueued_in = pg_current_xact_id() and state in ('available', 'scheduled') and batch_id is null
    and sequence_key is null and sequence_continue_on is null and partition_key is null
    and metadata ? 'levee:by'
    and public.levee_oxbow_runs_as(kind, public.levee_oxbow_caller(kind, args, metadata), holding => false)
    and case
      when kind in ('levee_operation', 'levee_process') then public.levee_oxbow_caller(kind, args, '{}') = public.levee_oxbow_caller(kind, args, metadata)
      else kind in ('levee_operation_sealed', 'levee_process_sealed')
      end
  $$;
revoke all on function public.levee_oxbow_admits(xid8, text, bigint, text, smallint, text, text, jsonb, jsonb) from public;

grant usage on schema public to app;
grant select on public.oxbow_job to app;
-- The columns Oxbow's insert names, no others: an id, an attempt, an outcome are the queue's own.
grant insert (args, kind, max_attempts, metadata, priority, queue, scheduled_at, state, tags, unique_key, unique_states, batch_id, sequence_key, sequence_continue_on, partition_key) on public.oxbow_job to app;
-- Oxbow's ON CONFLICT names the duplicate by updating it to itself; only one this transaction inserted is reached.
grant update (kind) on public.oxbow_job to app;
grant usage on sequence public.oxbow_job_id_seq to app;
-- Oxbow reads its schema's version as it starts, in a process that only enqueues too.
grant select on public.oxbow_migration to app;
grant execute on function public.oxbow_job_state_in_bitmask(bit(8), public.oxbow_job_state) to app;
grant execute on function public.levee_oxbow_admits(xid8, text, bigint, text, smallint, text, text, jsonb, jsonb),
  public.levee_oxbow_runs_as(text, jsonb, boolean), public.levee_oxbow_caller(text, jsonb, jsonb), public.levee_oxbow_field(jsonb, text) to app;
grant execute on function public.levee_oxbow_hold_attempt(bigint, timestamptz) to app;

-- A job of Levee's cancelled by the write that runs, committed with it: Oxbow's own cancel, as its client writes it, so its
-- notification and its mark land only if that write commits. Held to the jobs of the write's scope as each was
-- authorized (the platform's reach any); one of no one's or the platform's, or authorized where its row doesn't say,
-- is the platform's to cancel. Another scope's job is looked at, never locked, and answered as none.
create or replace function public.levee_oxbow_cancel_job(job bigint) returns text
  language plpgsql security definer set search_path = pg_catalog, public as $$
  declare
    found_job record;
    target text;
  begin
    select j.kind, j.args, j.metadata into found_job from public.oxbow_job j
      where j.id = job and j.kind in ('levee_operation', 'levee_operation_sealed', 'levee_process', 'levee_process_sealed');
    if not found then
      return null;
    end if;
    -- As recorded; for a job queued before it was, a process's scope (where it runs, as its stamp names it), or an
    -- operation's discard's, which keeps the scope it was authorized in.
    target := case
      when found_job.metadata ? 'levee:target' then
        case when jsonb_typeof(found_job.metadata -> 'levee:target') = 'string' then found_job.metadata ->> 'levee:target' end
      when found_job.kind in ('levee_process', 'levee_process_sealed') then
        public.levee_oxbow_caller(found_job.kind, found_job.args, found_job.metadata) ->> 2
      when found_job.kind = 'levee_operation' then
        public.levee_oxbow_field(public.levee_oxbow_field(found_job.args, 'ending'), 'target') #>> '{}'
      end;
    if not coalesce(public.levee_platform() or (target <> '' and target = public.levee_scope()), false) then
      return null;
    end if;
    -- Waits, as Oxbow's completer does, for a write its run has open (that write holds its row), and for a fetch
    -- claiming it: what's read is the row as committed.
    select j.id, j.queue, j.state::text as state, j.finalized_at into found_job from public.oxbow_job j where j.id = job for no key update;
    if not found or found_job.state in ('cancelled', 'completed', 'discarded') or found_job.finalized_at is not null then
      return null;
    end if;
    perform pg_notify('public.oxbow_control', json_build_object('action', 'cancel', 'job_id', job, 'queue', found_job.queue)::text);
    update public.oxbow_job j set
      state = case when j.state = 'running' then j.state else 'cancelled' end,
      finalized_at = case when j.state = 'running' then j.finalized_at else now() end,
      metadata = jsonb_set(j.metadata, '{cancel_attempted_at}', to_jsonb(now()), true)
      where j.id = job;
    return case when found_job.state = 'running' then 'running' else 'waiting' end;
  end $$;
revoke all on function public.levee_oxbow_cancel_job(bigint) from public;
grant execute on function public.levee_oxbow_cancel_job(bigint) to app;
create policy levee_oxbow_enqueue on public.oxbow_job for insert to app
  with check (public.levee_oxbow_admits(levee_enqueued_in, state::text, batch_id, sequence_key, sequence_continue_on, partition_key,
    kind, args, metadata));
create policy levee_oxbow_enqueued on public.oxbow_job for select to app using (levee_enqueued_in = pg_current_xact_id());
create policy levee_oxbow_enqueued_again on public.oxbow_job for update to app using (levee_enqueued_in = pg_current_xact_id())
  with check (public.levee_oxbow_admits(levee_enqueued_in, state::text, batch_id, sequence_key, sequence_continue_on, partition_key,
    kind, args, metadata));
GRANT USAGE ON SCHEMA public TO "jobs";
GRANT SELECT, INSERT, UPDATE, DELETE ON public.oxbow_job, public.oxbow_queue, public.oxbow_leader TO "jobs";
GRANT SELECT ON public.oxbow_migration TO "jobs";
GRANT USAGE ON SEQUENCE public.oxbow_job_id_seq TO "jobs";
GRANT EXECUTE ON FUNCTION public.oxbow_job_state_in_bitmask(bit(8), public.oxbow_job_state) TO "jobs";
GRANT SELECT, INSERT, UPDATE, DELETE ON public.oxbow_batch TO "jobs";
GRANT USAGE ON SEQUENCE public.oxbow_batch_id_seq TO "jobs";

-- durable periodic jobs
GRANT SELECT, INSERT, UPDATE, DELETE ON public.oxbow_periodic_job TO "jobs";

-- rate limiting
GRANT SELECT, INSERT, UPDATE, DELETE ON public.oxbow_rate_limit TO "jobs";
-- job steps
GRANT SELECT, INSERT ON public.oxbow_job_step TO "jobs";

-- Only the owner migrates, whatever a release of Oxbow grants on its migration table.
revoke insert, update, delete on public.oxbow_migration from jobs;
drop policy if exists levee_oxbow_worker on public.oxbow_job;
create policy levee_oxbow_worker on public.oxbow_job to jobs using (true) with check (true);$levee_then$;
  -- After the package's grants, which can give the role a schema it couldn't use before (Oxbow's, public).
  select string_agg(what, ', ') into reached from (
    select format('schema %I (create)', n.nspname) as what from pg_namespace n
      where n.nspname <> 'information_schema' and n.nspname not like 'pg\_%' and has_schema_privilege('app', n.oid, 'CREATE')
    union all
    select format('database %I (create)', current_database()) where has_database_privilege('app', current_database(), 'CREATE')
    union all
    select format('large object %s', m.oid) from pg_largeobject_metadata m
      where current_setting('lo_compat_privileges') = 'on' or exists (select 1 from aclexplode(m.lomacl) x where x.grantee = 0)
    union all
    -- A function that runs as its owner, which the role may call through PUBLIC: Levee's own are revoked from PUBLIC, and
    -- granted. One in a schema the role can't use it can't call, so an app's private schema is left.
    select format('function %s (security definer)', p.oid::regprocedure) from pg_proc p join pg_namespace n on n.oid = p.pronamespace
      where p.prosecdef and n.nspname <> 'information_schema' and n.nspname not like 'pg\_%'
        and has_schema_privilege('app', n.oid, 'USAGE')
        and not exists (select 1 from pg_depend e where e.classid = 'pg_proc'::regclass and e.objid = p.oid and e.deptype = 'e')
        and (p.proacl is null or exists (select 1 from aclexplode(p.proacl) x where x.grantee = 0 and x.privilege_type = 'EXECUTE'))
  ) beyond;
  if reached is null and to_regclass('pg_catalog.pg_parameter_acl') is not null then
    execute 'select string_agg(format(''setting %s'', a.parname), '', '') from pg_parameter_acl a cross join lateral aclexplode(a.paracl) x where x.grantee = 0'
      into reached;
  end if;
  if reached is not null then
    raise exception 'app reaches more than its grants allow, through PUBLIC: %', reached
      using hint = 'Fix: as the owner of each, revoke it from PUBLIC (revoke create on schema public from public; revoke execute on function f() from public; revoke select on large object n from public), and grant what needs it to its role alone. Then run Levee''s grants again.';
  end if;
end $levee$;
