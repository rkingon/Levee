do $levee_modules$
begin
  perform pg_advisory_xact_lock(hashtextextended('levee_credential_leads', 0));
  perform pg_advisory_xact_lock(5504936297393647460);
  if to_regclass('public.levee_module') is null or to_regclass('public.levee_module_table') is null then
    raise exception 'Levee''s schema in public records no modules (an installation from before 0.17.0, or none)'
      using hint = 'Fix: as the owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration) before Levee''s modules.';
  end if;
    if exists (select from public.levee_module where name = 'api_access' and version > 4) then
      raise exception 'Levee''s module api_access in public is from a newer release than this one (its schema version %, this package''s 4)',
          (select version from public.levee_module where name = 'api_access')
        using hint = 'Fix: run the owner''s deploy step of the release the newer Hosts run, never an older one''s.';
    end if;
    if exists (select from public.levee_module where name = 'events' and version > 3) then
      raise exception 'Levee''s module events in public is from a newer release than this one (its schema version %, this package''s 3)',
          (select version from public.levee_module where name = 'events')
        using hint = 'Fix: run the owner''s deploy step of the release the newer Hosts run, never an older one''s.';
    end if;
    if exists (select from public.levee_module where name = 'identity' and version > 4) then
      raise exception 'Levee''s module identity in public is from a newer release than this one (its schema version %, this package''s 4)',
          (select version from public.levee_module where name = 'identity')
        using hint = 'Fix: run the owner''s deploy step of the release the newer Hosts run, never an older one''s.';
    end if;
    if exists (select from public.levee_module where name = 'inbound' and version > 4) then
      raise exception 'Levee''s module inbound in public is from a newer release than this one (its schema version %, this package''s 4)',
          (select version from public.levee_module where name = 'inbound')
        using hint = 'Fix: run the owner''s deploy step of the release the newer Hosts run, never an older one''s.';
    end if;
    if exists (select from public.levee_module where name = 'invitations' and version > 6) then
      raise exception 'Levee''s module invitations in public is from a newer release than this one (its schema version %, this package''s 6)',
          (select version from public.levee_module where name = 'invitations')
        using hint = 'Fix: run the owner''s deploy step of the release the newer Hosts run, never an older one''s.';
    end if;
    if exists (select from public.levee_module where name = 'webhooks' and version > 3) then
      raise exception 'Levee''s module webhooks in public is from a newer release than this one (its schema version %, this package''s 3)',
          (select version from public.levee_module where name = 'webhooks')
        using hint = 'Fix: run the owner''s deploy step of the release the newer Hosts run, never an older one''s.';
    end if;
do $levee$
begin
  if to_regclass('public.levee_credential_lead') is not null then
    lock table public.levee_credential_lead in exclusive mode;
  end if;
end $levee$;
create table if not exists public.levee_api_key (
  id uuid primary key,
  prefix text not null unique check (prefix <> ''),
  hash bytea not null check (octet_length(hash) = 32),
  scope_key text not null check (scope_key <> ''),
  access text[] not null check (cardinality(access) > 0),
  issued_by text not null check (issued_by <> ''),
  issued_at timestamptz not null default now(),
  expires_at timestamptz,
  revoked_at timestamptz,
  last_used_at timestamptz
);
create index if not exists levee_api_key_scope on public.levee_api_key (scope_key);
-- 0.15.0: the lead a key was issued under, which it's read under alone. Made with the column: a row from before was issued
-- under 0.14.0's, lvk_.
do $levee$
begin
  if not exists (select from pg_catalog.pg_attribute a where a.attrelid = 'public.levee_api_key'::regclass
      and a.attname = 'lead' and not a.attisdropped) then
    alter table public.levee_api_key add column lead text;
    update public.levee_api_key set lead = 'lvk_';
    alter table public.levee_api_key alter column lead set not null;
    alter table public.levee_api_key add constraint levee_api_key_lead check (lead ~ '^[a-z][a-z0-9_]{1,14}_$');
  end if;
end $levee$;
-- 0.17.0: the holder a key was issued for (a source, an agent), its caller then that holder; none for the scope's own key.
alter table public.levee_api_key add column if not exists holder text;
do $levee$
begin
  if not exists (select from pg_catalog.pg_constraint c where c.conrelid = 'public.levee_api_key'::regclass and c.conname = 'levee_api_key_holder') then
    alter table public.levee_api_key add constraint levee_api_key_holder check (holder <> '');
  end if;
end $levee$;
-- 0.14.0's, which read a key by its public id whatever lead it was presented under.
drop function if exists public.levee_api_key_issue(uuid, text, bytea, text[], timestamptz);
drop function if exists public.levee_api_key_resolve(text);
-- 0.16.0's list, without the holder.
do $levee$
begin
  if exists (select from pg_catalog.pg_proc p where p.oid = to_regprocedure('public.levee_api_key_list()')
      and not ('holder' = any(coalesce(p.proargnames, '{}')))) then
    drop function public.levee_api_key_list();
  end if;
end $levee$;
revoke all on table public.levee_api_key from public;
-- The scope a key is issued or revoked in: a write in one scope key, never the platform's across every scope.
create or replace function public.levee_api_key_scope() returns text language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    if public.levee_platform() or public.levee_scope() = '' then
      raise exception 'An API key is issued and revoked in a scope''s write' using errcode = '42501';
    end if;
    if current_setting('transaction_read_only') = 'on' then
      raise exception 'An API key is issued and revoked in a write' using errcode = '25006';
    end if;
    return public.levee_scope();
  end $$;
-- Whether the transaction may manage a key held by p_holder (null: none): its own holder's, or every holder's.
create or replace function public.levee_api_key_reach(p_holder text) returns boolean language sql stable
  set search_path = public, pg_temp
  as $$ select public.levee_holders_any() or p_holder is not distinct from nullif(public.levee_holder(), '') $$;
create or replace function public.levee_api_key_issue(p_id uuid, p_lead text, p_prefix text, p_hash bytea, p_access text[], p_expires timestamptz,
    p_holder text)
  returns void language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_scope text := public.levee_api_key_scope();
  declare v_subject text := coalesce(current_setting('levee.subject', true), '');
  begin
    if v_subject = '' then
      raise exception 'An API key is issued by a caller' using errcode = '42501';
    end if;
    -- A held call issues for its own holder alone: a key for none, or a sibling, would drop the holder its caller is kept to.
    if not public.levee_api_key_reach(p_holder) then
      raise exception 'An API key for a holder is issued by that holder, or by an operation reaching every holder' using errcode = '42501';
    end if;
    -- Under the app's issued lead alone, held until this commits so the owner's change of the leads waits for it.
    perform from public.levee_credential_lead l where l.kind = 'api_key' and l.issued and l.lead = p_lead for share;
    if not found then
      raise exception 'An API key is issued under the lead the app issues keys under' using errcode = '22023',
        hint = 'Fix: the owner writes the app''s leads, LeveeSchema.CredentialLeads, as the Host declares them.';
    end if;
    insert into public.levee_api_key (id, lead, prefix, hash, scope_key, access, issued_by, expires_at, holder)
      values (p_id, p_lead, p_prefix, p_hash, v_scope, p_access, v_subject, p_expires, p_holder);
  end $$;
-- 0.16.0's, kept for an instance of it still running against this database: a key for no holder.
create or replace function public.levee_api_key_issue(p_id uuid, p_lead text, p_prefix text, p_hash bytea, p_access text[], p_expires timestamptz)
  returns void language sql volatile security definer
  set search_path = public, pg_temp
  as $$ select public.levee_api_key_issue(p_id, p_lead, p_prefix, p_hash, p_access, p_expires, null::text) $$;
-- A key of the transaction's scope, within its holder's reach, revoked: false when it isn't one, or was revoked already.
create or replace function public.levee_api_key_revoke(p_id uuid) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_scope text := public.levee_api_key_scope();
  begin
    update public.levee_api_key k set revoked_at = now()
      where k.id = p_id and k.scope_key = v_scope and k.revoked_at is null and public.levee_api_key_reach(k.holder);
    return found;
  end $$;
-- The transaction's scope's keys within its holder's reach, never their hash.
create or replace function public.levee_api_key_list()
  returns table (id uuid, prefix text, access text[], issued_by text, issued_at timestamptz, expires_at timestamptz,
    revoked_at timestamptz, last_used_at timestamptz, holder text)
  language sql stable security definer
  set search_path = public, pg_temp
  as $$ select k.id, k.prefix, k.access, k.issued_by, k.issued_at, k.expires_at, k.revoked_at, k.last_used_at, k.holder
        from public.levee_api_key k
        where not public.levee_platform() and public.levee_scope() <> '' and k.scope_key = public.levee_scope()
          and public.levee_api_key_reach(k.holder)
        order by k.issued_at, k.id $$;
-- Whether the transaction is Levee's own key unit: the platform's, as the system subject that resolves keys.
create or replace function public.levee_api_key_resolver() returns boolean language sql stable
  set search_path = public, pg_temp
  as $$ select public.levee_platform() and coalesce(current_setting('levee.system', true), '') = 'on'
          and coalesce(current_setting('levee.subject', true), '') = 'levee.keys' $$;
-- A live key by its public id, presented under the lead it was issued under: nothing for one revoked, expired, unknown or
-- under another lead, alike.
create or replace function public.levee_api_key_caller(p_lead text, p_prefix text)
  returns table (id uuid, hash bytea, scope_key text, access text[], holder text, last_used_at timestamptz)
  language sql stable security definer
  set search_path = public, pg_temp
  as $$ select k.id, k.hash, k.scope_key, k.access, k.holder, k.last_used_at from public.levee_api_key k
        where public.levee_api_key_resolver() and k.prefix = p_prefix and k.lead = p_lead
          and k.revoked_at is null and (k.expires_at is null or k.expires_at > now()) $$;
-- 0.16.0's, kept for an instance of it still running against this database, which knows no holder: a held key is no one's to it.
create or replace function public.levee_api_key_resolve(p_lead text, p_prefix text)
  returns table (id uuid, hash bytea, scope_key text, access text[], last_used_at timestamptz)
  language sql stable security definer
  set search_path = public, pg_temp
  as $$ select c.id, c.hash, c.scope_key, c.access, c.last_used_at from public.levee_api_key_caller(p_lead, p_prefix) c
        where c.holder is null $$;
-- When a key was last used, to the hour: written only when it's that stale, so a busy key writes once an hour.
create or replace function public.levee_api_key_touch(p_id uuid) returns void language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    if not public.levee_api_key_resolver() then
      raise exception 'A key''s use is recorded by Levee''s key unit' using errcode = '42501';
    end if;
    update public.levee_api_key k set last_used_at = now()
      where k.id = p_id and (k.last_used_at is null or k.last_used_at < now() - interval '1 hour');
  end $$;
revoke all on function public.levee_api_key_scope() from public;
revoke all on function public.levee_api_key_resolver() from public;
revoke all on function public.levee_api_key_reach(text) from public;
revoke all on function public.levee_api_key_issue(uuid, text, text, bytea, text[], timestamptz, text) from public;
revoke all on function public.levee_api_key_issue(uuid, text, text, bytea, text[], timestamptz) from public;
revoke all on function public.levee_api_key_caller(text, text) from public;
revoke all on function public.levee_api_key_revoke(uuid) from public;
revoke all on function public.levee_api_key_list() from public;
revoke all on function public.levee_api_key_resolve(text, text) from public;
revoke all on function public.levee_api_key_touch(uuid) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_api_key_issue(uuid, text, text, bytea, text[], timestamptz, text), public.levee_api_key_issue(uuid, text, text, bytea, text[], timestamptz), public.levee_api_key_revoke(uuid), public.levee_api_key_list(), public.levee_api_key_caller(text, text), public.levee_api_key_resolve(text, text), public.levee_api_key_touch(uuid) to %I', public.levee_runtime());
  end if;
end $levee$;
create table if not exists public.levee_credential_lead (
  lead text primary key check (lead ~ '^[a-z][a-z0-9_]{1,14}_$'),
  kind text not null check (kind in ('api_key', 'registered_client', 'third_party_client')),
  issued boolean not null
);
create unique index if not exists levee_credential_lead_issued on public.levee_credential_lead (kind) where issued;
revoke all on table public.levee_credential_lead from public;
create or replace function public.levee_credential_leads() returns table (kind text, lead text, issued boolean)
  language sql stable security definer
  set search_path = public, pg_temp
  as $$ select l.kind, l.lead, l.issued from public.levee_credential_lead l order by l.kind, l.lead $$;
revoke all on function public.levee_credential_leads() from public;
-- Each lead a credential still read was made under, its kind's, that the table doesn't list: every client Levee made (revoked
-- too), every live key; what the owner's write refuses to drop, and what a Host's start refuses to find.
-- plpgsql, whose body is read as it runs: the registered clients' table is made after this.
create or replace function public.levee_credential_leads_unlisted() returns table (kind text, lead text)
  language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    return query select distinct h.kind, h.lead from (
        select 'registered_client'::text as kind, left(c.client_id, length(c.client_id) - 16) as lead
          from public.levee_registered_client c where not c.adopted
        union all
        select 'api_key'::text, k.lead from public.levee_api_key k
          where k.revoked_at is null and (k.expires_at is null or k.expires_at > now())) h
      where not exists (select from public.levee_credential_lead l where l.kind = h.kind and l.lead = h.lead)
      order by 1, 2;
  end $$;
revoke all on function public.levee_credential_leads_unlisted() from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_credential_leads(), public.levee_credential_leads_unlisted() to %I', public.levee_runtime());
  end if;
end $levee$;
create table if not exists public.levee_registered_client (
  id uuid primary key,
  client_id text not null unique check (client_id <> ''),
  hash bytea not null check (octet_length(hash) = 32),
  scope_key text not null check (scope_key <> ''),
  access text[] not null check (cardinality(access) > 0),
  issued_by text not null check (issued_by <> ''),
  issued_at timestamptz not null default now(),
  activated_at timestamptz,
  revoked_at timestamptz
);
create index if not exists levee_registered_client_scope on public.levee_registered_client (scope_key);
-- 0.12.0: a parent's client, bound to its parent in place of a scope key, never both.
alter table public.levee_registered_client alter column scope_key drop not null;
alter table public.levee_registered_client add column if not exists parent text check (parent <> '');
alter table public.levee_registered_client drop constraint if exists levee_registered_client_bound;
alter table public.levee_registered_client add constraint levee_registered_client_bound check (num_nonnulls(scope_key, parent) = 1);
create index if not exists levee_registered_client_parent on public.levee_registered_client (parent) where parent is not null;
-- 0.12.0: when a client was let in. Made with the column, so a rerun never lets in one still awaiting its hand-over; a
-- row from before was let in as it was issued, and a Host from before still issues clients let in at once.
do $levee$
begin
  if not exists (select from pg_catalog.pg_attribute a where a.attrelid = 'public.levee_registered_client'::regclass
      and a.attname = 'handed_over_at' and not a.attisdropped) then
    alter table public.levee_registered_client add column handed_over_at timestamptz default now();
    update public.levee_registered_client set handed_over_at = issued_at;
  end if;
end $levee$;
-- 0.15.0: whether the owner adopted the client under the app's own id, which is what names its tokens' subject, never its id's
-- spelling. Made with the column: a row from before was adopted unless its id is one 0.14.0 made.
do $levee$
begin
  if not exists (select from pg_catalog.pg_attribute a where a.attrelid = 'public.levee_registered_client'::regclass
      and a.attname = 'adopted' and not a.attisdropped) then
    alter table public.levee_registered_client add column adopted boolean not null default false;
    update public.levee_registered_client set adopted = client_id !~ '^lvs_[abcdefghijkmnpqrstuvwxyz23456789]{16}$';
  end if;
end $levee$;
revoke all on table public.levee_registered_client from public;
-- Where a client is issued, handed over, revoked or listed: a write's (or a read's) one scope key, or the parent a member's
-- transaction at its level is pinned to; never the platform's across every scope.
create or replace function public.levee_registered_client_at(p_write boolean, out o_scope text, out o_parent text)
  language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    if public.levee_platform() then
      raise exception 'A client is registered in a scope''s write, or at a parent''s level by its member' using errcode = '42501';
    end if;
    if public.levee_scope() <> '' then
      o_scope := public.levee_scope();
    elsif coalesce(current_setting('levee.parent_member', true), '') <> '' then
      o_parent := public.levee_parent_membership_parent(p_write);
    else
      raise exception 'A client is registered in a scope''s write, or at a parent''s level by its member' using errcode = '42501';
    end if;
    if p_write and current_setting('transaction_read_only') = 'on' then
      raise exception 'A client is registered and revoked in a write' using errcode = '25006';
    end if;
  end $$;
create or replace function public.levee_registered_client_issue(p_id uuid, p_client_id text, p_hash bytea, p_access text[], p_handed_over boolean)
  returns void language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_at record;
  declare v_subject text := coalesce(current_setting('levee.subject', true), '');
  declare v_lead text;
  begin
    select * into v_at from public.levee_registered_client_at(true);
    if v_subject = '' then
      raise exception 'A client is registered by a caller' using errcode = '42501';
    end if;
    -- An id of the app's own is the owner's to adopt; a write registers only one Levee made, under the app's issued lead,
    -- held until this commits so the owner's change of the leads waits for it.
    select l.lead into v_lead from public.levee_credential_lead l
      where l.kind = 'registered_client' and l.issued and starts_with(p_client_id, l.lead)
      for share;
    if v_lead is null or substr(p_client_id, length(v_lead) + 1) !~ '^[abcdefghijkmnpqrstuvwxyz23456789]{16}$' then
      raise exception 'A client is registered under an id Levee made, under the lead the app issues clients under' using errcode = '22023',
        hint = 'Fix: the owner writes the app''s leads, LeveeSchema.CredentialLeads, as the Host declares them.';
    end if;
    insert into public.levee_registered_client (id, client_id, hash, scope_key, parent, access, issued_by, handed_over_at)
      values (p_id, p_client_id, p_hash, v_at.o_scope, v_at.o_parent, p_access, v_subject, case when p_handed_over then now() end);
  end $$;
-- 0.10.0's, kept for a Host from before: let in as it's issued.
create or replace function public.levee_registered_client_issue(p_id uuid, p_client_id text, p_hash bytea, p_access text[])
  returns void language sql volatile security definer
  set search_path = public, pg_temp
  as $$ select public.levee_registered_client_issue(p_id, p_client_id, p_hash, p_access, true) $$;
-- A client of the write's scope or parent, awaiting its hand-over, let in: false when it isn't one.
create or replace function public.levee_registered_client_hand_over(p_id uuid) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_at record;
  begin
    select * into v_at from public.levee_registered_client_at(true);
    update public.levee_registered_client c set handed_over_at = now()
      where c.id = p_id and c.scope_key is not distinct from v_at.o_scope and c.parent is not distinct from v_at.o_parent
        and c.handed_over_at is null and c.revoked_at is null;
    return found;
  end $$;
-- A client of the write's scope or parent revoked: false when it isn't one, or was revoked already.
create or replace function public.levee_registered_client_revoke(p_id uuid) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_at record;
  begin
    select * into v_at from public.levee_registered_client_at(true);
    update public.levee_registered_client c set revoked_at = now()
      where c.id = p_id and c.scope_key is not distinct from v_at.o_scope and c.parent is not distinct from v_at.o_parent
        and c.revoked_at is null;
    return found;
  end $$;
-- 0.10.0's, kept for a Host from before: the transaction's scope's clients it can issue a token to, never their hash.
create or replace function public.levee_registered_client_list()
  returns table (id uuid, client_id text, access text[], issued_by text, issued_at timestamptz, activated_at timestamptz, revoked_at timestamptz)
  language sql stable security definer
  set search_path = public, pg_temp
  as $$ select c.id, c.client_id, c.access, c.issued_by, c.issued_at, c.activated_at, c.revoked_at
        from public.levee_registered_client c
        where not public.levee_platform() and public.levee_scope() <> '' and c.scope_key = public.levee_scope()
          and not c.adopted and c.handed_over_at is not null
        order by c.issued_at, c.id $$;
-- The write's or read's scope's, or parent's, clients, never their hash.
create or replace function public.levee_registered_client_listed()
  returns table (id uuid, client_id text, access text[], issued_by text, issued_at timestamptz, activated_at timestamptz, revoked_at timestamptz,
    handed_over_at timestamptz)
  language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  declare v_at record;
  begin
    select * into v_at from public.levee_registered_client_at(false);
    return query select c.id, c.client_id, c.access, c.issued_by, c.issued_at, c.activated_at, c.revoked_at, c.handed_over_at
      from public.levee_registered_client c
      where c.scope_key is not distinct from v_at.o_scope and c.parent is not distinct from v_at.o_parent
      order by c.issued_at, c.id;
  end $$;
-- Whether the transaction is Levee's own clients unit: the platform's, as the system subject that reads clients.
create or replace function public.levee_registered_client_reader() returns boolean language sql stable
  set search_path = public, pg_temp
  as $$ select public.levee_platform() and coalesce(current_setting('levee.system', true), '') = 'on'
          and coalesce(current_setting('levee.subject', true), '') = 'levee.clients' $$;
-- 0.10.0's, kept for a Host from before: a live client by its client id, of the rows such a Host can issue a token to
-- (a scope's, let in, under an id Levee made, whose subject is its id); nothing for any other, alike.
create or replace function public.levee_registered_client_resolve(p_client_id text)
  returns table (id uuid, hash bytea, scope_key text, access text[])
  language sql stable security definer
  set search_path = public, pg_temp
  as $$ select c.id, c.hash, c.scope_key, c.access from public.levee_registered_client c
        where public.levee_registered_client_reader() and c.client_id = p_client_id and c.revoked_at is null
          and not c.adopted and c.scope_key is not null and c.handed_over_at is not null $$;
-- 0.15.0's find and take answer whether the client was adopted: made again where they're from before.
do $levee$
begin
  if to_regprocedure('public.levee_registered_client_find(text)') is not null
      and pg_catalog.pg_get_function_result(to_regprocedure('public.levee_registered_client_find(text)')) not like '%adopted%' then
    drop function public.levee_registered_client_find(text);
  end if;
  if to_regprocedure('public.levee_registered_client_take(text)') is not null
      and pg_catalog.pg_get_function_result(to_regprocedure('public.levee_registered_client_take(text)')) not like '%adopted%' then
    drop function public.levee_registered_client_take(text);
  end if;
end $levee$;
-- The row holding a client id, revoked or not, so an id a row has held is never taken for another client.
create or replace function public.levee_registered_client_find(p_client_id text)
  returns table (id uuid, hash bytea, scope_key text, parent text, access text[], handed_over boolean, revoked boolean, adopted boolean)
  language sql stable security definer
  set search_path = public, pg_temp
  as $$ select c.id, c.hash, c.scope_key, c.parent, c.access, c.handed_over_at is not null, c.revoked_at is not null, c.adopted
        from public.levee_registered_client c
        where public.levee_registered_client_reader() and c.client_id = p_client_id $$;
-- Whether a token's client is still live, by the id its token carries.
create or replace function public.levee_registered_client_live(p_id uuid) returns boolean language sql stable security definer
  set search_path = public, pg_temp
  as $$ select public.levee_registered_client_reader()
          and exists (select from public.levee_registered_client c where c.id = p_id and c.revoked_at is null) $$;
-- 0.10.0's, kept for a Host from before: as levee_registered_client_take, of a scope's client alone.
create or replace function public.levee_registered_client_activate(p_client_id text)
  returns table (id uuid, hash bytea, scope_key text, access text[])
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    if not public.levee_registered_client_reader() then
      raise exception 'A client is activated by Levee''s clients unit' using errcode = '42501';
    end if;
    return query update public.levee_registered_client c set activated_at = coalesce(c.activated_at, now())
      where c.client_id = p_client_id and c.revoked_at is null and not c.adopted
        and c.scope_key is not null and c.handed_over_at is not null
      returning c.id, c.hash, c.scope_key, c.access;
  end $$;
-- A live client, let in, recorded active as its token is issued, its row locked until the unit commits: what the token
-- binds. One awaiting its hand-over is found by nothing here.
create or replace function public.levee_registered_client_take(p_client_id text)
  returns table (id uuid, hash bytea, scope_key text, parent text, access text[], handed_over boolean, revoked boolean, adopted boolean)
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    if not public.levee_registered_client_reader() then
      raise exception 'A client is activated by Levee''s clients unit' using errcode = '42501';
    end if;
    return query update public.levee_registered_client c set activated_at = coalesce(c.activated_at, now())
      where c.client_id = p_client_id and c.revoked_at is null and c.handed_over_at is not null
      returning c.id, c.hash, c.scope_key, c.parent, c.access, true, false, c.adopted;
  end $$;
-- 0.10.0's, which levee_registered_client_at took the place of: dropped once nothing calls it.
drop function if exists public.levee_registered_client_scope();
revoke all on function public.levee_registered_client_at(boolean) from public;
revoke all on function public.levee_registered_client_reader() from public;
revoke all on function public.levee_registered_client_issue(uuid, text, bytea, text[]) from public;
revoke all on function public.levee_registered_client_issue(uuid, text, bytea, text[], boolean) from public;
revoke all on function public.levee_registered_client_hand_over(uuid) from public;
revoke all on function public.levee_registered_client_revoke(uuid) from public;
revoke all on function public.levee_registered_client_list() from public;
revoke all on function public.levee_registered_client_resolve(text) from public;
revoke all on function public.levee_registered_client_live(uuid) from public;
revoke all on function public.levee_registered_client_activate(text) from public;
revoke all on function public.levee_registered_client_listed() from public;
revoke all on function public.levee_registered_client_find(text) from public;
revoke all on function public.levee_registered_client_take(text) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_registered_client_issue(uuid, text, bytea, text[]), public.levee_registered_client_revoke(uuid), public.levee_registered_client_list(), public.levee_registered_client_resolve(text), public.levee_registered_client_live(uuid), public.levee_registered_client_activate(text), public.levee_registered_client_issue(uuid, text, bytea, text[], boolean), public.levee_registered_client_hand_over(uuid), public.levee_registered_client_listed(), public.levee_registered_client_find(text), public.levee_registered_client_take(text) to %I', public.levee_runtime());
  end if;
end $levee$;
create table if not exists public.levee_credential_receipt (
  id uuid primary key,
  request uuid not null,
  kind text not null check (kind in ('key', 'client')),
  scope_key text check (scope_key <> ''),
  holder text check (holder <> ''),
  parent text check (parent <> ''),
  access text[] not null check (cardinality(access) > 0),
  expires_at timestamptz,
  issued_by text not null check (issued_by <> ''),
  client text check (client <> ''),
  consent text check (consent <> ''),
  consent_grant uuid,
  consent_resource text check (consent_resource <> ''),
  issued_at timestamptz not null default now(),
  redeem_by timestamptz not null,
  ended text check (ended in ('redeemed', 'cancelled')),
  ended_at timestamptz,
  credential uuid,
  unique (issued_by, request),
  constraint levee_credential_receipt_bound check (num_nonnulls(scope_key, parent) = 1
    and (holder is null or (kind = 'key' and scope_key is not null)) and (parent is null or kind = 'client')
    and (expires_at is null or kind = 'key'))
);
create index if not exists levee_credential_receipt_open on public.levee_credential_receipt (issued_by) where ended is null;
revoke all on table public.levee_credential_receipt from public;
-- The caller naming a credential: the platform's transaction alone, a change in a write.
create or replace function public.levee_credential_named(p_write boolean) returns text language plpgsql stable
  set search_path = public, pg_temp
  as $$
  declare v_subject text := coalesce(current_setting('levee.subject', true), '');
  begin
    if not public.levee_platform() or v_subject = '' then
      raise exception 'A credential is named by the platform''s operation' using errcode = '42501';
    end if;
    if p_write and current_setting('transaction_read_only') = 'on' then
      raise exception 'A credential is issued and revoked in a write' using errcode = '25006';
    end if;
    return v_subject;
  end $$;
-- A key at p_scope_key for p_holder (null: the scope's own), under the app's issued lead, held until this commits.
create or replace function public.levee_api_key_put(p_scope_key text, p_holder text, p_id uuid, p_lead text, p_prefix text, p_hash bytea,
    p_access text[], p_expires timestamptz, p_issued_by text) returns void language plpgsql volatile
  set search_path = public, pg_temp
  as $$
  begin
    if coalesce(p_scope_key, '') = '' or p_holder = '' then
      raise exception 'A key is named by its scope key, and a holder that isn''t blank' using errcode = '22023';
    end if;
    perform from public.levee_credential_lead l where l.kind = 'api_key' and l.issued and l.lead = p_lead for share;
    if not found then
      raise exception 'An API key is issued under the lead the app issues keys under' using errcode = '22023',
        hint = 'Fix: the owner writes the app''s leads, LeveeSchema.CredentialLeads, as the Host declares them.';
    end if;
    insert into public.levee_api_key (id, lead, prefix, hash, scope_key, access, issued_by, expires_at, holder)
      values (p_id, p_lead, p_prefix, p_hash, p_scope_key, p_access, p_issued_by, p_expires, p_holder);
  end $$;
create or replace function public.levee_api_key_admin_issue(p_scope_key text, p_holder text, p_id uuid, p_lead text, p_prefix text, p_hash bytea,
    p_access text[], p_expires timestamptz) returns void language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_api_key_put(p_scope_key, p_holder, p_id, p_lead, p_prefix, p_hash, p_access, p_expires, public.levee_credential_named(true));
  end $$;
create or replace function public.levee_api_key_admin_revoke(p_scope_key text, p_holder text, p_id uuid) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_credential_named(true);
    update public.levee_api_key k set revoked_at = now()
      where k.id = p_id and k.scope_key = p_scope_key and k.holder is not distinct from p_holder and k.revoked_at is null;
    return found;
  end $$;
create or replace function public.levee_api_key_admin_list(p_scope_key text, p_holder text)
  returns table (id uuid, prefix text, access text[], issued_by text, issued_at timestamptz, expires_at timestamptz,
    revoked_at timestamptz, last_used_at timestamptz, holder text)
  language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_credential_named(false);
    return query select k.id, k.prefix, k.access, k.issued_by, k.issued_at, k.expires_at, k.revoked_at, k.last_used_at, k.holder
      from public.levee_api_key k where k.scope_key = p_scope_key and k.holder is not distinct from p_holder
      order by k.issued_at, k.id;
  end $$;
-- A client at p_scope_key or p_parent (spelled as its column), under an id Levee made under the app's issued lead.
create or replace function public.levee_registered_client_put(p_scope_key text, p_parent text, p_id uuid, p_client_id text, p_hash bytea,
    p_access text[], p_issued_by text) returns void language plpgsql volatile
  set search_path = public, pg_temp
  as $$
  declare v_lead text;
  begin
    if num_nonnulls(nullif(p_scope_key, ''), nullif(p_parent, '')) <> 1 then
      raise exception 'A client is named by one scope key or one parent' using errcode = '22023';
    end if;
    select l.lead into v_lead from public.levee_credential_lead l
      where l.kind = 'registered_client' and l.issued and starts_with(p_client_id, l.lead)
      for share;
    if v_lead is null or substr(p_client_id, length(v_lead) + 1) !~ '^[abcdefghijkmnpqrstuvwxyz23456789]{16}$' then
      raise exception 'A client is registered under an id Levee made, under the lead the app issues clients under' using errcode = '22023',
        hint = 'Fix: the owner writes the app''s leads, LeveeSchema.CredentialLeads, as the Host declares them.';
    end if;
    insert into public.levee_registered_client (id, client_id, hash, scope_key, parent, access, issued_by, handed_over_at)
      values (p_id, p_client_id, p_hash, nullif(p_scope_key, ''),
        case when nullif(p_parent, '') is not null then public.levee_parent_key(p_parent) end, p_access, p_issued_by, now());
  end $$;
create or replace function public.levee_registered_client_admin_issue(p_scope_key text, p_parent text, p_id uuid, p_client_id text, p_hash bytea,
    p_access text[]) returns void language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_registered_client_put(p_scope_key, p_parent, p_id, p_client_id, p_hash, p_access, public.levee_credential_named(true));
  end $$;
create or replace function public.levee_registered_client_admin_revoke(p_scope_key text, p_parent text, p_id uuid) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_parent text;
  begin
    perform public.levee_credential_named(true);
    if nullif(p_parent, '') is not null then
      v_parent := public.levee_parent_key(p_parent);
    end if;
    -- The issued leads before the client's row, as an ending takes them: a write revoking, then issuing, at a parent as
    -- it's ended waits for the ending, or the ending for it, never each for the other.
    perform from public.levee_credential_lead l where l.kind = 'registered_client' and l.issued for share;
    update public.levee_registered_client c set revoked_at = now()
      where c.id = p_id and c.scope_key is not distinct from nullif(p_scope_key, '') and c.parent is not distinct from v_parent
        and c.revoked_at is null;
    return found;
  end $$;
create or replace function public.levee_registered_client_admin_list(p_scope_key text, p_parent text)
  returns table (id uuid, client_id text, access text[], issued_by text, issued_at timestamptz, activated_at timestamptz, revoked_at timestamptz,
    handed_over_at timestamptz)
  language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  declare v_parent text;
  begin
    perform public.levee_credential_named(false);
    if nullif(p_parent, '') is not null then
      v_parent := public.levee_parent_key(p_parent);
    end if;
    return query select c.id, c.client_id, c.access, c.issued_by, c.issued_at, c.activated_at, c.revoked_at, c.handed_over_at
      from public.levee_registered_client c
      where c.scope_key is not distinct from nullif(p_scope_key, '') and c.parent is not distinct from v_parent
      order by c.issued_at, c.id;
  end $$;
-- A receipt for the caller's request p_request: its own where it asked the same before, made where it didn't; refused
-- where it asked something else under that request. One request at a time per caller, so two never both make one.
create or replace function public.levee_credential_receipt_issue(p_id uuid, p_request uuid, p_kind text, p_scope_key text, p_holder text,
    p_parent text, p_access text[], p_expires timestamptz, p_client text, p_consent text, p_grant uuid, p_resource text, p_window interval)
  returns table (o_id uuid, o_parent text, o_redeem_by timestamptz) language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_subject text := public.levee_credential_named(true);
  declare v_parent text;
  declare v_was public.levee_credential_receipt;
  begin
    if nullif(p_parent, '') is not null then
      v_parent := public.levee_parent_key(p_parent);
    end if;
    perform pg_advisory_xact_lock(hashtextextended('levee_credential_receipt:' || v_subject || ':' || p_request::text, 0));
    select * into v_was from public.levee_credential_receipt r where r.issued_by = v_subject and r.request = p_request;
    if found then
      if v_was.kind is distinct from p_kind or v_was.scope_key is distinct from nullif(p_scope_key, '') or v_was.holder is distinct from p_holder
          or v_was.parent is distinct from v_parent or v_was.access is distinct from p_access or v_was.expires_at is distinct from p_expires
          or v_was.client is distinct from p_client or v_was.consent is distinct from p_consent then
        raise exception 'The request % asked for another credential', p_request using errcode = 'LV010';
      end if;
      return query select v_was.id, v_was.parent, v_was.redeem_by;
      return;
    end if;
    insert into public.levee_credential_receipt as r (id, request, kind, scope_key, holder, parent, access, expires_at, issued_by,
        client, consent, consent_grant, consent_resource, redeem_by)
      values (p_id, p_request, p_kind, nullif(p_scope_key, ''), p_holder, v_parent, p_access, p_expires, v_subject, p_client, p_consent, p_grant, p_resource,
        now() + p_window)
      returning r.* into v_was;
    return query select v_was.id, v_was.parent, v_was.redeem_by;
  end $$;
-- The caller's own receipts still open: unredeemed, uncancelled, unlapsed.
create or replace function public.levee_credential_receipt_pending()
  returns table (id uuid, kind text, scope_key text, holder text, parent text, access text[], expires_at timestamptz, client text,
    redeem_by timestamptz)
  language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  declare v_subject text := public.levee_credential_named(false);
  begin
    return query select r.id, r.kind, r.scope_key, r.holder, r.parent, r.access, r.expires_at, r.client, r.redeem_by
      from public.levee_credential_receipt r
      where r.issued_by = v_subject and r.ended is null and r.redeem_by > clock_timestamp()
        and (r.expires_at is null or r.expires_at > clock_timestamp())
      order by r.issued_at, r.id;
  end $$;
-- p_subject's receipt p_id, locked until this commits, then judged as the lock left it: nothing (a null id) where it has
-- ended, lapsed, or would make a key already expired. Judged after the lock, never in the locking statement, so a wait
-- on another's redemption or cancellation sees what it committed, and the time as it is once the wait ends.
create or replace function public.levee_credential_receipt_open(p_id uuid, p_subject text) returns public.levee_credential_receipt
  language plpgsql volatile
  set search_path = public, pg_temp
  as $$
  declare v_receipt public.levee_credential_receipt;
  begin
    select * into v_receipt from public.levee_credential_receipt r where r.id = p_id and r.issued_by = p_subject for update;
    if not found or v_receipt.ended is not null or v_receipt.redeem_by <= clock_timestamp()
        or (v_receipt.expires_at is not null and v_receipt.expires_at <= clock_timestamp()) then
      return null;
    end if;
    return v_receipt;
  end $$;
-- The caller's open receipt p_id, locked until this commits: nothing where it isn't one, read after the lock, so a
-- redemption or a cancellation that committed while this waited ended it.
create or replace function public.levee_credential_receipt_take(p_id uuid)
  returns table (kind text, scope_key text, holder text, parent text, access text[], expires_at timestamptz, client text, consent text, consent_grant uuid, consent_resource text)
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_subject text := public.levee_credential_named(true);
  declare v_receipt public.levee_credential_receipt;
  begin
    v_receipt := public.levee_credential_receipt_open(p_id, v_subject);
    if v_receipt.id is not null then
      return query select v_receipt.kind, v_receipt.scope_key, v_receipt.holder, v_receipt.parent, v_receipt.access, v_receipt.expires_at,
        v_receipt.client, v_receipt.consent, v_receipt.consent_grant, v_receipt.consent_resource;
    end if;
  end $$;
-- The credential the caller's taken receipt p_id names, made as p_credential under p_lead and p_public with p_hash, and
-- the receipt ended: false where it's no longer open.
create or replace function public.levee_credential_receipt_redeem(p_id uuid, p_credential uuid, p_lead text, p_public text, p_hash bytea)
  returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_subject text := public.levee_credential_named(true);
  declare v_receipt public.levee_credential_receipt;
  begin
    v_receipt := public.levee_credential_receipt_open(p_id, v_subject);
    if v_receipt.id is null then
      return false;
    end if;
    if v_receipt.kind = 'key' then
      perform public.levee_api_key_put(v_receipt.scope_key, v_receipt.holder, p_credential, p_lead, p_public, p_hash, v_receipt.access,
        v_receipt.expires_at, v_subject);
    else
      perform public.levee_registered_client_put(v_receipt.scope_key, v_receipt.parent, p_credential, p_public, p_hash, v_receipt.access, v_subject);
    end if;
    update public.levee_credential_receipt r set ended = 'redeemed', ended_at = clock_timestamp(), credential = p_credential where r.id = p_id;
    return true;
  end $$;
create or replace function public.levee_credential_receipt_cancel(p_id uuid) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_subject text := public.levee_credential_named(true);
  begin
    update public.levee_credential_receipt r set ended = 'cancelled', ended_at = clock_timestamp()
      where r.id = p_id and r.issued_by = v_subject and r.ended is null;
    return found;
  end $$;
revoke all on function public.levee_credential_named(boolean) from public;
revoke all on function public.levee_api_key_put(text, text, uuid, text, text, bytea, text[], timestamptz, text) from public;
revoke all on function public.levee_registered_client_put(text, text, uuid, text, bytea, text[], text) from public;
revoke all on function public.levee_credential_receipt_open(uuid, text) from public;
revoke all on function public.levee_api_key_admin_issue(text, text, uuid, text, text, bytea, text[], timestamptz) from public;
revoke all on function public.levee_api_key_admin_revoke(text, text, uuid) from public;
revoke all on function public.levee_api_key_admin_list(text, text) from public;
revoke all on function public.levee_registered_client_admin_issue(text, text, uuid, text, bytea, text[]) from public;
revoke all on function public.levee_registered_client_admin_revoke(text, text, uuid) from public;
revoke all on function public.levee_registered_client_admin_list(text, text) from public;
revoke all on function public.levee_credential_receipt_issue(uuid, uuid, text, text, text, text, text[], timestamptz, text, text, uuid, text, interval) from public;
revoke all on function public.levee_credential_receipt_pending() from public;
revoke all on function public.levee_credential_receipt_take(uuid) from public;
revoke all on function public.levee_credential_receipt_redeem(uuid, uuid, text, text, bytea) from public;
revoke all on function public.levee_credential_receipt_cancel(uuid) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_api_key_admin_issue(text, text, uuid, text, text, bytea, text[], timestamptz), public.levee_api_key_admin_revoke(text, text, uuid), public.levee_api_key_admin_list(text, text), public.levee_registered_client_admin_issue(text, text, uuid, text, bytea, text[]), public.levee_registered_client_admin_revoke(text, text, uuid), public.levee_registered_client_admin_list(text, text), public.levee_credential_receipt_issue(uuid, uuid, text, text, text, text, text[], timestamptz, text, text, uuid, text, interval), public.levee_credential_receipt_pending(), public.levee_credential_receipt_take(uuid), public.levee_credential_receipt_redeem(uuid, uuid, text, text, bytea), public.levee_credential_receipt_cancel(uuid) to %I', public.levee_runtime());
  end if;
end $levee$;
create or replace function public.levee_parent_clients_end(p_parent text) returns void language plpgsql volatile
  set search_path = public, pg_temp
  as $$
  declare v_open integer;
  begin
    lock table public.levee_credential_receipt in exclusive mode;
    lock table public.levee_credential_lead in row share mode;
    perform from public.levee_credential_lead l where l.kind = 'registered_client' and l.issued for update;
    update public.levee_registered_client c set revoked_at = clock_timestamp() where c.parent = p_parent and c.revoked_at is null;
    select count(*)::integer into v_open from public.levee_credential_receipt r
      where r.parent = p_parent and r.ended is null and r.redeem_by > clock_timestamp();
    if v_open > 0 then
      raise exception 'receipts' using errcode = 'LVP02', detail = v_open::text;
    end if;
  end $$;
revoke all on function public.levee_parent_clients_end(text) from public;
-- Each drain's own place in the audit: none of the runtime role's, granted to a drain's role alone (LeveeSchema.DrainGrants).
create table if not exists public.levee_event_cursor (
  drain text primary key,
  txid xid8 not null default '0',
  id uuid not null default '00000000-0000-0000-0000-000000000000'
);
-- A drain from now skips what its starting snapshot saw committed; a batch in flight is delivered again, exactly, after a lost answer.
alter table public.levee_event_cursor
  add column if not exists since pg_snapshot,
  add column if not exists phase text not null default 'txid' check (phase in ('before', 'txid')),
  add column if not exists before_at timestamptz not null default '-infinity',
  add column if not exists pending_at timestamptz,
  add column if not exists pending_txid xid8,
  add column if not exists pending_id uuid;
-- A drain's pass (0.11.0): the snapshot it reads up to, the last record it delivered and its batch in flight. What
-- commits past a transaction still running is read without waiting for it, and that transaction's records once it
-- commits. txid, id and since move only as a pass ends, so they stay what a worker from before reads by.
alter table public.levee_event_cursor
  add column if not exists pass pg_snapshot,
  add column if not exists pass_txid xid8,
  add column if not exists pass_id uuid,
  add column if not exists pass_pending_txid xid8,
  add column if not exists pass_pending_id uuid;
-- A pass's place and its batch in flight each a record's (txid, id), and neither without the pass's snapshot: a pass
-- cleared by hand is cleared whole, or not at all.
do $levee$
begin
  if not exists (select 1 from pg_constraint c where c.conrelid = 'public.levee_event_cursor'::regclass and c.conname = 'levee_event_cursor_pass') then
    alter table public.levee_event_cursor add constraint levee_event_cursor_pass
      check ((pass_txid is null) = (pass_id is null) and (pass_pending_txid is null) = (pass_pending_id is null)
        and (pass is not null or (pass_txid is null and pass_pending_txid is null)));
  end if;
end $levee$;
-- The batch in flight's consecutive transient failures (0.22.0), what a drain capping its attempts counts, and whether it
-- was last sent an event at a time: reset by the trigger below as the batch in flight changes, so each is only its batch's.
alter table public.levee_event_cursor
  add column if not exists failures integer not null default 0,
  add column if not exists failure text,
  add column if not exists failed_at timestamptz,
  add column if not exists alone boolean not null default false;
-- What a drain rejected for good (a payload its receiver refuses whatever it's sent): skipped, kept here to read and send again by hand.
create table if not exists public.levee_event_rejected (
  drain text not null,
  event_id text not null,
  source text not null,
  reason text not null,
  at timestamptz not null default now(),
  event jsonb not null,
  primary key (drain, event_id)
);
create table if not exists public.levee_event_replay (
  drain text not null,
  event_id text not null,
  requested_at timestamptz not null default now(),
  pending boolean not null default false,
  primary key (drain, event_id),
  foreign key (drain, event_id) references public.levee_event_rejected (drain, event_id) on delete cascade
);
-- The batch pending for the drain and source, or, with none, the next p_size asked, marked pending first: fresh says
-- which, since only a fresh batch is still to be decided on.
create or replace function public.levee_event_replay_take(p_drain text, p_source text, p_size integer)
  returns table (event_id text, event jsonb, fresh boolean) language plpgsql security definer set search_path = public, pg_temp
  as $$
  #variable_conflict use_column
  declare v_fresh boolean := false;
  begin
    -- An earlier worker is refused here too, since a replay is the first thing its run delivers.
    if exists (select 1 from public.levee_event_cursor c where c.drain = p_drain and c.pass is not null) then
      if coalesce(current_setting('levee.drain_passes', true), '') <> 'on' then
            raise exception 'The drain %''s cursor is in the middle of a pass, and a worker from before Levee 0.11.0 can''t read it', p_drain
              using hint = 'Fix: run every process that works the drains'' queue on Levee 0.11.0 or later. To go back to an earlier '
                || 'Levee, let a 0.11.0 worker end the pass first (events.md, The cursor).';
          end if;
    end if;
    -- A pass's batch in flight is delivered again first, whichever worker runs the drain.
    if exists (select 1 from public.levee_event_cursor c where c.drain = p_drain and c.pass_pending_txid is not null) then
      return;
    end if;
    if not exists (select 1 from public.levee_event_replay q join public.levee_event_rejected r on r.drain = q.drain and r.event_id = q.event_id
                   where q.drain = p_drain and r.source = p_source and q.pending) then
      update public.levee_event_replay q set pending = true
        where q.drain = p_drain and q.event_id in (
          select n.event_id from public.levee_event_replay n
            join public.levee_event_rejected r on r.drain = n.drain and r.event_id = n.event_id
          where n.drain = p_drain and r.source = p_source
          order by n.requested_at, n.event_id limit p_size);
      v_fresh := true;
    end if;
    return query select q.event_id, r.event, v_fresh from public.levee_event_replay q
      join public.levee_event_rejected r on r.drain = q.drain and r.event_id = q.event_id
      where q.drain = p_drain and r.source = p_source and q.pending
      order by q.event_id;
  end $$;
-- Only what was asked is settled. Delivered, or no longer the drain's (no reason): no longer rejected. Rejected again:
-- at rest with its new reason, the event as it was first kept, until the owner asks again.
create or replace function public.levee_event_replay_settle(p_drain text, p_event_ids text[], p_reason text)
  returns void language sql security definer set search_path = public, pg_temp
  as $$
    update public.levee_event_rejected r set reason = p_reason, at = now()
      from public.levee_event_replay q
      where p_reason is not null and q.drain = r.drain and q.event_id = r.event_id and r.drain = p_drain and r.event_id = any (p_event_ids);
    delete from public.levee_event_rejected r
      using public.levee_event_replay q
      where p_reason is null and q.drain = r.drain and q.event_id = r.event_id and r.drain = p_drain and r.event_id = any (p_event_ids);
    delete from public.levee_event_replay where drain = p_drain and event_id = any (p_event_ids);
  $$;
-- Postgres grants a new function to PUBLIC: these run as the owner, so only a drain's role may call them (LeveeSchema.DrainGrants).
revoke all on function public.levee_event_replay_take(text, text, integer) from public;
revoke all on function public.levee_event_replay_settle(text, text[], text) from public;
-- A worker from before 0.11.0 reads below the oldest running transaction and would advance over a pass's place: it's
-- refused while a pass is open, here and at the replay's take, before it delivers anything, and runs again where it may. Made last, in one statement:
-- a drain reads by passes once this trigger exists, so everything a pass needs, the replay's wait included, is in place.
create or replace function public.levee_event_cursor_passes() returns trigger
  language plpgsql set search_path = public, pg_temp
  as $$
  begin
    if NEW.pass is not null then
      if coalesce(current_setting('levee.drain_passes', true), '') <> 'on' then
            raise exception 'The drain %''s cursor is in the middle of a pass, and a worker from before Levee 0.11.0 can''t read it', NEW.drain
              using hint = 'Fix: run every process that works the drains'' queue on Levee 0.11.0 or later. To go back to an earlier '
                || 'Levee, let a 0.11.0 worker end the pass first (events.md, The cursor).';
          end if;
    end if;
    -- A batch's failures are its own, whichever worker moved the batch in flight on (one from before 0.22.0 too).
    if (NEW.pending_txid, NEW.pending_id, NEW.pending_at, NEW.pass_pending_txid, NEW.pass_pending_id)
       is distinct from (OLD.pending_txid, OLD.pending_id, OLD.pending_at, OLD.pass_pending_txid, OLD.pass_pending_id) then
      NEW.failures := 0;
      NEW.failure := null;
      NEW.failed_at := null;
      NEW.alone := false;
    end if;
    return NEW;
  end $$;
revoke all on function public.levee_event_cursor_passes() from public;
create or replace trigger levee_event_cursor_passes before update on public.levee_event_cursor
  for each row execute function public.levee_event_cursor_passes();
create or replace function public.levee_event_admin_guard() returns void
  language plpgsql stable set search_path = public, pg_temp
  as $$
  begin
    if coalesce(current_setting('levee.admin', true), '') <> 'levee' or not coalesce(public.levee_platform(), false) then
      raise exception 'The drains are administered by Levee''s staff operations alone' using errcode = '42501';
    end if;
  end $$;
revoke all on function public.levee_event_admin_guard() from public;
-- Each drain's place as its cursor keeps it, with the time of the record it names where that's a record (never a
-- pass's end, nor a cursor not yet past any), and what it rejected and was asked to deliver again.
create or replace function public.levee_event_admin_drains() returns setof jsonb
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_event_admin_guard();
    return query select jsonb_build_object('drain', c.drain, 'phase', case when c.pass is not null then 'pass' else c.phase end,
        'txid', c.txid::text, 'id', c.id, 'before_at', case when c.before_at = '-infinity' then null else c.before_at end,
        'pass_txid', c.pass_txid::text, 'pass_id', c.pass_id,
        'in_flight', c.pending_txid is not null or c.pending_at is not null or c.pass_pending_txid is not null,
        'at', (select a.at from public.levee_audit a
          where a.id = case when c.pass is not null then c.pass_id else c.id end),
        'rejected', (select count(*) from public.levee_event_rejected r where r.drain = c.drain),
        'asked', (select count(*) from public.levee_event_replay q where q.drain = c.drain))
      from public.levee_event_cursor c
      order by c.drain;
  end $$;
-- What drains rejected, newest first, a page at a time below (p_before_at, p_before_drain, p_before_event), a rejection's
-- whole key: which event, never why.
drop function if exists public.levee_event_admin_rejected(text, timestamptz, text, integer);
create or replace function public.levee_event_admin_rejected(p_drain text, p_before_at timestamptz, p_before_drain text, p_before_event text,
  p_take integer)
  returns setof jsonb
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_event_admin_guard();
    return query select jsonb_build_object('drain', r.drain, 'event_id', r.event_id, 'source', r.source, 'at', r.at,
        'event', r.event ->> 'event', 'kind', r.event ->> 'kind', 'operation', r.event ->> 'operation', 'scope', r.event ->> 'scope',
        'occurred_at', r.event ->> 'at',
        'asked', exists (select 1 from public.levee_event_replay q where q.drain = r.drain and q.event_id = r.event_id))
      from public.levee_event_rejected r
      where (p_drain is null or r.drain = p_drain)
        and (p_before_at is null or (r.at, r.drain, r.event_id) < (p_before_at, p_before_drain, p_before_event))
      order by r.at desc, r.drain desc, r.event_id desc
      limit least(greatest(p_take, 0), 100);
  end $$;
-- A rejected event asked of its drain again, as the owner's LeveeSchema.ReplayRejected asks: requested, asked already, or none such.
create or replace function public.levee_event_admin_replay(p_drain text, p_event_id text) returns text
  language plpgsql volatile security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_event_admin_guard();
    perform 1 from public.levee_event_rejected r where r.drain = p_drain and r.event_id = p_event_id for key share;
    if not found then
      return 'not_found';
    end if;
    insert into public.levee_event_replay (drain, event_id) values (p_drain, p_event_id) on conflict do nothing;
    return case when found then 'requested' else 'asked' end;
  end $$;
create table if not exists public.levee_staff (
  id uuid primary key,
  address text check (address <> ''),
  domain text check (domain <> ''),
  subject text check (subject <> ''),
  granted_by text not null check (granted_by <> ''),
  granted_at timestamptz not null default now(),
  revoked_at timestamptz,
  check ((address is null) <> (domain is null)),
  check (subject is null or address is not null)
);
create unique index if not exists levee_staff_live_address on public.levee_staff (address) where revoked_at is null and address is not null;
create unique index if not exists levee_staff_live_domain on public.levee_staff (domain) where revoked_at is null and domain is not null;
create index if not exists levee_staff_subject on public.levee_staff (subject) where subject is not null;
create table if not exists public.levee_staff_link (
  staff uuid not null references public.levee_staff (id),
  subject text not null check (subject <> ''),
  linked_at timestamptz not null default now(),
  primary key (staff, subject)
);
create index if not exists levee_staff_link_subject on public.levee_staff_link (subject);
revoke all on table public.levee_staff from public;
revoke all on table public.levee_staff_link from public;
-- Staff are the platform's: a tenant's operation, or a read for a grant, reaches none.
create or replace function public.levee_staff_platform(p_write boolean) returns text language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  declare v_subject text := coalesce(current_setting('levee.subject', true), '');
  begin
    if not public.levee_platform() or v_subject = '' then
      raise exception 'Staff are granted, revoked and listed by the platform' using errcode = '42501';
    end if;
    if p_write and current_setting('transaction_read_only') = 'on' then
      raise exception 'Staff are granted and revoked in a write' using errcode = '25006';
    end if;
    return v_subject;
  end $$;
create or replace function public.levee_staff_subjects(p_id uuid, p_subject text) returns text[] language sql stable
  set search_path = public, pg_temp
  as $$ select case when p_subject is not null then array[p_subject]
             else coalesce((select array_agg(l.subject order by l.linked_at, l.subject) from public.levee_staff_link l where l.staff = p_id), '{}') end $$;
-- A grant of p_address (canonical) or p_domain (upper-cased): the live one already there for it, else a new one as p_id.
create or replace function public.levee_staff_grant(p_id uuid, p_address text, p_domain text)
  returns table (id uuid, granted_by text, granted_at timestamptz, subjects text[]) language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  #variable_conflict use_column
  declare v_subject text := public.levee_staff_platform(true);
  begin
    insert into public.levee_staff (id, address, domain, granted_by) values (p_id, p_address, p_domain, v_subject)
      on conflict do nothing;
    return query select s.id, s.granted_by, s.granted_at, public.levee_staff_subjects(s.id, s.subject) from public.levee_staff s
      where s.revoked_at is null and (s.address = p_address or s.domain = p_domain);
  end $$;
-- A live grant revoked, its row locked against a match in flight: false when there's none live by that id.
create or replace function public.levee_staff_revoke(p_id uuid) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_staff_platform(true);
    update public.levee_staff s set revoked_at = now() where s.id = p_id and s.revoked_at is null;
    return found;
  end $$;
-- As levee_staff_revoke, never waiting: null, nothing revoked, where a call in flight holds the grant (3).
create or replace function public.levee_staff_revoke_now(p_id uuid) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_staff_platform(true);
    begin
      perform 1 from public.levee_staff s where s.id = p_id and s.revoked_at is null for update nowait;
    exception when lock_not_available then
      return null;
    end;
    update public.levee_staff s set revoked_at = now() where s.id = p_id and s.revoked_at is null;
    return found;
  end $$;
create or replace function public.levee_staff_list()
  returns table (id uuid, address text, domain text, granted_by text, granted_at timestamptz, revoked_at timestamptz, subjects text[])
  language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  #variable_conflict use_column
  begin
    perform public.levee_staff_platform(false);
    return query select s.id, s.address, s.domain, s.granted_by, s.granted_at, s.revoked_at, public.levee_staff_subjects(s.id, s.subject)
      from public.levee_staff s order by s.granted_at, s.id;
  end $$;
-- Whether the transaction is Levee's own staff unit: the platform's, as the system subject that matches staff.
create or replace function public.levee_staff_reader() returns boolean language sql stable
  set search_path = public, pg_temp
  as $$ select public.levee_platform() and coalesce(current_setting('levee.system', true), '') = 'on'
          and coalesce(current_setting('levee.subject', true), '') = 'levee.staff' $$;
-- Every live grant the sign-in matches recorded first, whatever else p_subject holds: each address grant to one of
-- p_addresses (canonical) no one has taken, taken now, and each grant of an email's domain, linked now. Then the
-- oldest live grant that matched them, null when none, locked as it's read, so a revocation commits before or
-- after, never between.
create or replace function public.levee_staff_match(p_subject text, p_addresses text[]) returns uuid
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_id uuid;
  begin
    if not public.levee_staff_reader() or coalesce(p_subject, '') = '' then
      raise exception 'Staff are matched by Levee''s staff unit' using errcode = '42501';
    end if;
    update public.levee_staff s set subject = p_subject
      where s.revoked_at is null and s.subject is null and s.address = any (coalesce(p_addresses, '{}'));
    insert into public.levee_staff_link (staff, subject)
      select s.id, p_subject from public.levee_staff s
        where s.revoked_at is null
          -- The mailbox's host is after its last @: a quoted local part may hold one too.
          and s.domain = any (array(select substring(a from '@([^@]+)$') from unnest(coalesce(p_addresses, '{}')) a where position('@' in a) > 0))
      on conflict do nothing;
    select s.id into v_id from public.levee_staff s
      where s.revoked_at is null
        and (s.subject = p_subject or exists (select from public.levee_staff_link l where l.staff = s.id and l.subject = p_subject))
      order by s.granted_at, s.id limit 1 for share;
    return v_id;
  end $$;
-- Whether levee_staff_match would match one of p_addresses (canonical) to a live grant, matching nothing: an address
-- grant no one has taken, or a grant of an email's domain. What invite-only admits a new account by (4).
create or replace function public.levee_staff_admits(p_addresses text[]) returns boolean
  language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    if not public.levee_staff_reader() then
      raise exception 'Staff are matched by Levee''s staff unit' using errcode = '42501';
    end if;
    return exists (select from public.levee_staff s
      where s.revoked_at is null
        and (s.subject is null and s.address = any (coalesce(p_addresses, '{}'))
          or s.domain = any (array(select substring(a from '@([^@]+)$') from unnest(coalesce(p_addresses, '{}')) a where position('@' in a) > 0))));
  end $$;
-- Whether grant p_id is live and matched p_subject: what a staff token is held to as it's used.
create or replace function public.levee_staff_live(p_id uuid, p_subject text) returns boolean language sql stable security definer
  set search_path = public, pg_temp
  as $$ select public.levee_staff_reader() and exists (select from public.levee_staff s
          where s.id = p_id and s.revoked_at is null
            and (s.subject = p_subject or exists (select from public.levee_staff_link l where l.staff = s.id and l.subject = p_subject))) $$;
revoke all on function public.levee_staff_platform(boolean) from public;
revoke all on function public.levee_staff_reader() from public;
revoke all on function public.levee_staff_subjects(uuid, text) from public;
revoke all on function public.levee_staff_grant(uuid, text, text) from public;
revoke all on function public.levee_staff_revoke(uuid) from public;
revoke all on function public.levee_staff_revoke_now(uuid) from public;
revoke all on function public.levee_staff_list() from public;
revoke all on function public.levee_staff_match(text, text[]) from public;
revoke all on function public.levee_staff_admits(text[]) from public;
revoke all on function public.levee_staff_live(uuid, text) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_staff_grant(uuid, text, text), public.levee_staff_revoke(uuid), public.levee_staff_revoke_now(uuid), public.levee_staff_list(), public.levee_staff_match(text, text[]), public.levee_staff_admits(text[]), public.levee_staff_live(uuid, text) to %I', public.levee_runtime());
  end if;
end $levee$;create table if not exists public.levee_staff_approval (
  id uuid primary key,
  subject text not null check (subject <> ''),
  client text check (client <> ''),
  consent text check (consent <> ''),
  grant_id uuid,
  operation text not null check (operation <> ''),
  scope text not null,
  hash text not null check (hash <> ''),
  input jsonb not null,
  asked_at timestamptz not null default now(),
  approved_at timestamptz,
  spent_at timestamptz
);
alter table public.levee_staff_approval add column if not exists grant_id uuid;
create index if not exists levee_staff_approval_subject on public.levee_staff_approval (subject, asked_at);
revoke all on table public.levee_staff_approval from public;
drop function if exists public.levee_staff_approval_ask(uuid, text, text, text, text, text, text, jsonb);
drop function if exists public.levee_staff_approval_spend(text, text, text, text, text, text);
-- One call waiting is answered one receipt, however many ask at once: asked again while it waits, the same; once it's
-- approved, a call that found it spent elsewhere (or in flight) is kept anew, for an approval of its own.
create or replace function public.levee_staff_approval_ask(p_id uuid, p_subject text, p_client text, p_consent text, p_grant uuid,
  p_operation text, p_scope text, p_hash text, p_input jsonb) returns uuid language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_id uuid;
  begin
    if not public.levee_staff_reader() then
      raise exception 'Approvals are asked for by Levee''s staff unit' using errcode = '42501';
    end if;
    perform pg_advisory_xact_lock(hashtextextended('levee_staff_approval:' || p_subject || ':' || p_operation || ':' || p_hash, 0));
    delete from public.levee_staff_approval a where a.asked_at < now() - interval '1 day';
    select a.id into v_id from public.levee_staff_approval a
      where a.subject = p_subject and a.client is not distinct from p_client and a.consent is not distinct from p_consent
        and a.grant_id is not distinct from p_grant and a.operation = p_operation and a.scope = p_scope and a.hash = p_hash and a.input = p_input
        and a.approved_at is null and a.spent_at is null and a.asked_at > now() - interval '15 minutes'
      order by a.asked_at desc limit 1;
    if v_id is null then
      insert into public.levee_staff_approval (id, subject, client, consent, grant_id, operation, scope, hash, input)
        values (p_id, p_subject, p_client, p_consent, p_grant, p_operation, p_scope, p_hash, p_input);
      v_id := p_id;
    end if;
    return v_id;
  end $$;
-- As levee_staff_approval_ask (0.18.0's, kept for its Hosts), its lifetimes by the clock as it runs, never as its
-- transaction began, and its sweep never waiting on another's (3).
create or replace function public.levee_staff_approval_keep(p_id uuid, p_subject text, p_client text, p_consent text, p_grant uuid,
  p_operation text, p_scope text, p_hash text, p_input jsonb) returns uuid language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_id uuid;
  begin
    if not public.levee_staff_reader() then
      raise exception 'Approvals are asked for by Levee''s staff unit' using errcode = '42501';
    end if;
    perform pg_advisory_xact_lock(hashtextextended('levee_staff_approval:' || p_subject || ':' || p_operation || ':' || p_hash, 0));
    -- Rows another ask is sweeping are left to it: an ask never waits on another's.
    delete from public.levee_staff_approval a where a.id in
      (select o.id from public.levee_staff_approval o where o.asked_at < clock_timestamp() - interval '1 day' for update skip locked);
    select a.id into v_id from public.levee_staff_approval a
      where a.subject = p_subject and a.client is not distinct from p_client and a.consent is not distinct from p_consent
        and a.grant_id is not distinct from p_grant and a.operation = p_operation and a.scope = p_scope and a.hash = p_hash and a.input = p_input
        and a.approved_at is null and a.spent_at is null and a.asked_at > clock_timestamp() - interval '15 minutes'
      order by a.asked_at desc limit 1;
    if v_id is null then
      insert into public.levee_staff_approval (id, subject, client, consent, grant_id, operation, scope, hash, input, asked_at)
        values (p_id, p_subject, p_client, p_consent, p_grant, p_operation, p_scope, p_hash, p_input, clock_timestamp());
      v_id := p_id;
    end if;
    return v_id;
  end $$;
create or replace function public.levee_staff_approval_pending(p_subject text)
  returns table (id uuid, subject text, client text, consent text, operation text, scope text, hash text, input text, asked_at timestamptz)
  language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  #variable_conflict use_column
  begin
    if not public.levee_staff_reader() then
      raise exception 'Approvals are read by Levee''s staff unit' using errcode = '42501';
    end if;
    -- Shown only to someone staff now: a revoked staff member reads no call's input.
    return query select a.id, a.subject, a.client, a.consent, a.operation, a.scope, a.hash, a.input::text, a.asked_at
      from public.levee_staff_approval a
      where a.subject = p_subject and a.approved_at is null and a.spent_at is null
        and a.asked_at > now() - interval '15 minutes'
        and exists (select from public.levee_staff s where s.revoked_at is null
          and (s.subject = p_subject or exists (select from public.levee_staff_link l where l.staff = s.id and l.subject = p_subject)))
      order by a.asked_at desc;
  end $$;
-- Approved by the staff member it was asked of, while a live grant still holds them.
create or replace function public.levee_staff_approval_approve(p_id uuid, p_subject text) returns boolean
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    if not public.levee_staff_reader() then
      raise exception 'Approvals are given through Levee''s staff unit' using errcode = '42501';
    end if;
    update public.levee_staff_approval a set approved_at = now()
      where a.id = p_id and a.subject = p_subject and a.approved_at is null and a.spent_at is null
        and a.asked_at > now() - interval '15 minutes'
        and exists (select from public.levee_staff s where s.revoked_at is null
          and (s.subject = p_subject or exists (select from public.levee_staff_link l where l.staff = s.id and l.subject = p_subject)));
    return found;
  end $$;
-- A staff member's live grant (p_grant, where a connection names the one it was granted under; any of theirs otherwise),
-- held for share to its transaction's end: a revocation commits before this reads it, which then finds none, or after
-- the transaction's write, never between.
create or replace function public.levee_staff_held(p_grant uuid, p_subject text) returns boolean
  language plpgsql volatile
  set search_path = public, pg_temp
  as $$
  begin
    perform 1 from public.levee_staff s where s.revoked_at is null and (p_grant is null or s.id = p_grant)
      and (s.subject = p_subject or exists (select from public.levee_staff_link l where l.staff = s.id and l.subject = p_subject))
      for share of s;
    return found;
  end $$;
-- What every call spending under staff standing (an approval, a credential's receipt) holds the grant by, as its own
-- caller.
create or replace function public.levee_staff_hold(p_grant uuid, p_subject text) returns boolean
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    if coalesce(current_setting('levee.subject', true), '') is distinct from p_subject then
      raise exception 'A staff grant is held by its staff member''s own call' using errcode = '42501';
    end if;
    return public.levee_staff_held(p_grant, p_subject);
  end $$;
-- A staff member's session asking: one live grant of theirs held, by Levee's staff unit, to the ask's commit, so a
-- revocation commits before (nothing kept) or after the call is kept, never between (3).
create or replace function public.levee_staff_approval_held(p_subject text) returns boolean
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    if not public.levee_staff_reader() then
      raise exception 'Approvals are asked for by Levee''s staff unit' using errcode = '42501';
    end if;
    -- The oldest, as a sign-in matches: the rest are theirs to revoke meanwhile.
    perform 1 from public.levee_staff s where s.revoked_at is null
      and (s.subject = p_subject or exists (select from public.levee_staff_link l where l.staff = s.id and l.subject = p_subject))
      order by s.granted_at, s.id limit 1 for share of s;
    return found;
  end $$;
-- Spent by the call as its own caller, in its own transaction: the transaction's subject must be the one it was asked of,
-- the input the very one (as written, numbers by their exact value), and the staff member's grant held (levee_staff_hold).
create or replace function public.levee_staff_approval_spend(p_subject text, p_client text, p_consent text, p_grant uuid,
  p_operation text, p_scope text, p_hash text, p_input jsonb) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_id uuid;
  begin
    if coalesce(current_setting('levee.subject', true), '') is distinct from p_subject then
      raise exception 'An approval is spent by the call it approves, as its caller' using errcode = '42501';
    end if;
    if not public.levee_staff_hold(p_grant, p_subject) then
      return false;
    end if;
    -- Its lifetime by the clock as it's spent, never as the call's transaction began.
    select a.id into v_id from public.levee_staff_approval a
      where a.subject = p_subject and a.client is not distinct from p_client and a.consent is not distinct from p_consent
        and a.grant_id is not distinct from p_grant and a.operation = p_operation and a.scope = p_scope and a.hash = p_hash and a.input = p_input
        and a.approved_at is not null and a.spent_at is null
        and a.asked_at > clock_timestamp() - interval '15 minutes'
      order by a.approved_at limit 1 for update of a skip locked;
    if v_id is null then
      return false;
    end if;
    update public.levee_staff_approval a set spent_at = now() where a.id = v_id;
    return true;
  end $$;
-- As levee_staff_approval_spend (0.18.0's, kept for its Hosts), its lifetime read again as it's spent (3).
create or replace function public.levee_staff_approval_take(p_subject text, p_client text, p_consent text, p_grant uuid,
  p_operation text, p_scope text, p_hash text, p_input jsonb) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_id uuid;
  begin
    if coalesce(current_setting('levee.subject', true), '') is distinct from p_subject then
      raise exception 'An approval is spent by the call it approves, as its caller' using errcode = '42501';
    end if;
    if not public.levee_staff_hold(p_grant, p_subject) then
      return false;
    end if;
    -- Its lifetime by the clock as it's spent, never as the call's transaction began.
    select a.id into v_id from public.levee_staff_approval a
      where a.subject = p_subject and a.client is not distinct from p_client and a.consent is not distinct from p_consent
        and a.grant_id is not distinct from p_grant and a.operation = p_operation and a.scope = p_scope and a.hash = p_hash and a.input = p_input
        and a.approved_at is not null and a.spent_at is null
        and a.asked_at > clock_timestamp() - interval '15 minutes'
      order by a.approved_at limit 1 for update of a skip locked;
    if v_id is null then
      return false;
    end if;
    -- Its lifetime read again as it's spent: the update may have waited past it.
    update public.levee_staff_approval a set spent_at = clock_timestamp()
      where a.id = v_id and a.asked_at > clock_timestamp() - interval '15 minutes';
    return found;
  end $$;
revoke all on function public.levee_staff_approval_ask(uuid, text, text, text, uuid, text, text, text, jsonb) from public;
revoke all on function public.levee_staff_approval_pending(text) from public;
revoke all on function public.levee_staff_approval_approve(uuid, text) from public;
revoke all on function public.levee_staff_approval_spend(text, text, text, uuid, text, text, text, jsonb) from public;
revoke all on function public.levee_staff_hold(uuid, text) from public;
revoke all on function public.levee_staff_held(uuid, text) from public;
revoke all on function public.levee_staff_approval_held(text) from public;
revoke all on function public.levee_staff_approval_keep(uuid, text, text, text, uuid, text, text, text, jsonb) from public;
revoke all on function public.levee_staff_approval_take(text, text, text, uuid, text, text, text, jsonb) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_staff_approval_ask(uuid, text, text, text, uuid, text, text, text, jsonb), public.levee_staff_approval_pending(text), public.levee_staff_approval_approve(uuid, text), public.levee_staff_approval_spend(text, text, text, uuid, text, text, text, jsonb), public.levee_staff_hold(uuid, text), public.levee_staff_approval_held(text), public.levee_staff_approval_keep(uuid, text, text, text, uuid, text, text, text, jsonb), public.levee_staff_approval_take(text, text, text, uuid, text, text, text, jsonb) to %I', public.levee_runtime());
  end if;
end $levee$;-- A row ended before it was kept (its consent revoked as it was made) keeps nothing but its end, so it's never kept after.
create table if not exists public.levee_staff_connection (
  consent text primary key check (consent <> ''),
  subject text check (subject <> ''),
  client text check (client <> ''),
  grant_id uuid,
  resource text check (resource <> ''),
  signed_in timestamptz,
  deadline timestamptz,
  duration_seconds bigint check (duration_seconds > 0),
  refreshes boolean,
  made_at timestamptz not null default now(),
  revoked_at timestamptz,
  check (revoked_at is not null or num_nulls(subject, client, grant_id, resource, signed_in, deadline, duration_seconds, refreshes) = 0)
);
revoke all on table public.levee_staff_connection from public;
create or replace function public.levee_staff_connection_keep(p_consent text, p_subject text, p_client text, p_grant uuid, p_resource text,
  p_signed_in timestamptz, p_deadline timestamptz, p_duration bigint, p_refreshes boolean) returns void
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    if not public.levee_staff_reader() then
      raise exception 'A staff connection is kept by Levee''s staff unit' using errcode = '42501';
    end if;
    insert into public.levee_staff_connection (consent, subject, client, grant_id, resource, signed_in, deadline, duration_seconds, refreshes)
      values (p_consent, p_subject, p_client, p_grant, p_resource, p_signed_in, p_deadline, p_duration, p_refreshes)
      on conflict (consent) do nothing;
  end $$;
-- The connection p_consent of p_subject's, and the grant it was made under, held for share to the transaction's end;
-- nothing where either has ended. By the staff member's own call, or Levee's staff unit keeping one of its calls.
create or replace function public.levee_staff_connection_hold(p_consent text, p_subject text)
  returns table (client text, grant_id uuid, resource text, signed_in timestamptz, deadline timestamptz, duration_seconds bigint, refreshes boolean)
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  #variable_conflict use_column
  declare v public.levee_staff_connection;
  begin
    if coalesce(current_setting('levee.subject', true), '') is distinct from p_subject and not public.levee_staff_reader() then
      raise exception 'A staff connection is held by its staff member''s own call' using errcode = '42501';
    end if;
    select * into v from public.levee_staff_connection c where c.consent = p_consent and c.subject = p_subject and c.revoked_at is null for share;
    if not found or not public.levee_staff_held(v.grant_id, p_subject) then
      return;
    end if;
    return query select v.client, v.grant_id, v.resource, v.signed_in, v.deadline, v.duration_seconds, v.refreshes;
  end $$;
-- Ended by Levee's staff unit, committed before the authorization is revoked: waits for each call holding it to end.
create or replace function public.levee_staff_connection_end(p_consent text) returns boolean
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    if not public.levee_staff_reader() then
      raise exception 'A staff connection is ended by Levee''s staff unit' using errcode = '42501';
    end if;
    -- Its key taken whether or not it's kept yet: one being kept is waited for, and one kept later finds it ended.
    insert into public.levee_staff_connection as c (consent, revoked_at) values (p_consent, now())
      on conflict (consent) do update set revoked_at = now() where c.revoked_at is null;
    return found;
  end $$;
-- Every connection made through client p_client ended, by Levee's staff unit, as the client is forgotten.
create or replace function public.levee_staff_connection_end_client(p_client text) returns integer
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_ended integer;
  begin
    if not public.levee_staff_reader() then
      raise exception 'A staff connection is ended by Levee''s staff unit' using errcode = '42501';
    end if;
    update public.levee_staff_connection c set revoked_at = now() where c.client = p_client and c.revoked_at is null;
    get diagnostics v_ended = row_count;
    return v_ended;
  end $$;
-- Whether p_subject's connection p_consent, made under grant p_grant, still stands, that grant live: as each of its
-- tokens is used.
create or replace function public.levee_staff_connection_live(p_consent text, p_subject text, p_grant uuid) returns boolean
  language sql stable security definer
  set search_path = public, pg_temp
  as $$ select public.levee_staff_reader()
          and exists (select from public.levee_staff_connection c where c.consent = p_consent and c.subject = p_subject and c.grant_id = p_grant
            and c.revoked_at is null)
          and public.levee_staff_live(p_grant, p_subject) $$;
revoke all on function public.levee_staff_connection_keep(text, text, text, uuid, text, timestamptz, timestamptz, bigint, boolean) from public;
revoke all on function public.levee_staff_connection_hold(text, text) from public;
revoke all on function public.levee_staff_connection_end(text) from public;
revoke all on function public.levee_staff_connection_live(text, text, uuid) from public;
revoke all on function public.levee_staff_connection_end_client(text) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_staff_connection_keep(text, text, text, uuid, text, timestamptz, timestamptz, bigint, boolean), public.levee_staff_connection_hold(text, text), public.levee_staff_connection_end(text), public.levee_staff_connection_live(text, text, uuid), public.levee_staff_connection_end_client(text) to %I', public.levee_runtime());
  end if;
end $levee$;
create table if not exists public.levee_inbound (
  id uuid primary key,
  source text not null,
  namespace text not null,
  key_kind text not null check (key_kind in ('vendor', 'body_hash')),
  event_key text not null,
  connection text not null,
  subject text not null,
  bound_scope text,
  bound_parent text,
  payload text,
  state text not null default 'pending' check (state in ('pending', 'processed', 'failed', 'refused', 'rejected')),
  code text,
  reason text,
  job_table regclass,
  job_id bigint,
  attempts integer not null default 0,
  max_attempts integer not null check (max_attempts > 0),
  last_attempted_at timestamptz,
  received_at timestamptz not null default clock_timestamp(),
  last_received_at timestamptz not null default clock_timestamp(),
  settled_at timestamptz,
  unique (source, namespace, key_kind, event_key),
  constraint levee_inbound_binding check (bound_scope is null or bound_parent is null)
);
-- Before 0.0.1-alpha.6.9 a delivery was bound to a scope or a parent, never neither: that check, found by its exact
-- definition whatever it's named (the new one's name included), gives way to one that admits the platform's.
do $levee$
declare r record;
begin
  for r in select c.conname from pg_constraint c
      where c.conrelid = 'public.levee_inbound'::regclass and c.contype = 'c'
        and pg_get_constraintdef(c.oid) = 'CHECK (((bound_scope IS NULL) <> (bound_parent IS NULL)))' loop
    execute format('alter table public.levee_inbound drop constraint %I', r.conname);
  end loop;
  if not exists (select 1 from pg_constraint c where c.conrelid = 'public.levee_inbound'::regclass and c.conname = 'levee_inbound_binding') then
    alter table public.levee_inbound add constraint levee_inbound_binding check (bound_scope is null or bound_parent is null);
  end if;
end $levee$;
-- The way each came in (0.9.0): a webhook's, or a poll's or a held socket's (0.11.0), whose processing needs its root
-- and where but no key. 0.9.0's check, found by its exact definition whatever it's named, gives way to one with the socket.
alter table public.levee_inbound add column if not exists via text not null default 'webhook';
do $levee$
declare r record;
declare v_quote text := current_setting('quote_all_identifiers');
begin
  -- Deparsed as the definition was printed: quoting every identifier would miss it.
  perform set_config('quote_all_identifiers', 'off', true);
  for r in select c.conname from pg_constraint c
      where c.conrelid = 'public.levee_inbound'::regclass and c.contype = 'c'
        and pg_get_constraintdef(c.oid) = 'CHECK ((via = ANY (ARRAY[''webhook''::text, ''poll''::text])))' loop
    execute format('alter table public.levee_inbound drop constraint %I', r.conname);
  end loop;
  perform set_config('quote_all_identifiers', v_quote, true);
  if not exists (select 1 from pg_constraint c where c.conrelid = 'public.levee_inbound'::regclass and c.conname = 'levee_inbound_via') then
    alter table public.levee_inbound add constraint levee_inbound_via check (via in ('webhook', 'poll', 'socket'));
  end if;
end $levee$;
-- How many times a later copy took the place of the delivery after its record didn't read (0.9.0).
alter table public.levee_inbound add column if not exists reopened integer not null default 0;
-- The partition it's bound to, any of its scopes (0.10.0): a root its table isolates by partition. Bound so, it's
-- bound to nothing else; one kept before is bound to its partition's own key, and stays so.
alter table public.levee_inbound add column if not exists bound_partition text;
do $levee$
begin
  if not exists (select 1 from pg_constraint c where c.conrelid = 'public.levee_inbound'::regclass and c.conname = 'levee_inbound_partition') then
    alter table public.levee_inbound add constraint levee_inbound_partition
      check (bound_partition is null or (bound_scope is null and bound_parent is null));
  end if;
end $levee$;
-- The one partition a platform's delivery was handed to (0.10.0), recorded once by its hook's handoff: every attempt
-- after, and a replay, writes there or nowhere. Only a platform's delivery is handed one.
alter table public.levee_inbound add column if not exists handed_to text;
do $levee$
begin
  if not exists (select 1 from pg_constraint c where c.conrelid = 'public.levee_inbound'::regclass and c.conname = 'levee_inbound_handed') then
    alter table public.levee_inbound add constraint levee_inbound_handed
      check (handed_to is null or (bound_scope is null and bound_parent is null and bound_partition is null));
  end if;
end $levee$;
-- The holder its root's row was held by (0.17.0), inside its scope's binding alone: none for an unheld row, and for
-- every delivery from before, which is processed as it was.
alter table public.levee_inbound add column if not exists bound_holder text;
do $levee$
begin
  -- A nullable text, as every unheld delivery's accept writes null into it: a column changed by hand is put back.
  if exists (select 1 from pg_attribute a where a.attrelid = 'public.levee_inbound'::regclass and a.attname = 'bound_holder'
      and not a.attisdropped and (a.atttypid <> 'text'::regtype or a.attnotnull)) then
    alter table public.levee_inbound alter column bound_holder type text using bound_holder::text,
      alter column bound_holder drop not null;
  end if;
  if not exists (select 1 from pg_constraint c where c.conrelid = 'public.levee_inbound'::regclass and c.conname = 'levee_inbound_holder') then
    alter table public.levee_inbound add constraint levee_inbound_holder check (bound_holder is null or bound_scope is not null);
  end if;
end $levee$;
create index if not exists levee_inbound_job on public.levee_inbound (job_table, job_id) where job_id is not null;
create index if not exists levee_inbound_pending on public.levee_inbound (source) where state = 'pending';
create table if not exists public.levee_inbound_decision (
  receipt uuid not null references public.levee_inbound (id) on delete cascade,
  step text not null,
  result text not null,
  at timestamptz not null default clock_timestamp(),
  primary key (receipt, step)
);
-- Each polled connection's cursor (0.9.0), by its source and its owner's namespace, so a root reassigned starts fresh: where
-- its last page ended, the lease a poll holds it by, and how long it backs off after a refusal.
create table if not exists public.levee_inbound_cursor (
  source text not null,
  namespace text not null,
  connection text not null,
  cursor text,
  claim uuid,
  claimed_until timestamptz,
  failures integer not null default 0,
  next_at timestamptz,
  at timestamptz not null default clock_timestamp(),
  child text not null default '',
  primary key (source, namespace, child)
);
-- A cursor per child of a connection (0.12.0), empty for the connection polled whole: a cursor kept before is the
-- connection's whole, and its key gains the child.
alter table public.levee_inbound_cursor add column if not exists child text not null default '';
-- What a cursor is bound to (0.22.0): '{}' for a root with no grant; its grant and each provider's consent that stood as
-- it was claimed, otherwise. Null for one kept before: adopted for a root with no grant, started afresh under one.
alter table public.levee_inbound_cursor add column if not exists bound jsonb;
do $levee$
declare r record;
begin
  for r in select c.conname from pg_constraint c where c.conrelid = 'public.levee_inbound_cursor'::regclass and c.contype = 'p'
      and cardinality(c.conkey) = 2 loop
    execute format('alter table public.levee_inbound_cursor drop constraint %I', r.conname);
    alter table public.levee_inbound_cursor add primary key (source, namespace, child);
  end loop;
end $levee$;
-- Each held socket's claim (0.11.0), by its source and its owner's namespace: the token its holder accepts under, until
-- when, and the cursor its envelopes committed. Apart from a poll's: a source held open may be polled as a backstop.
create table if not exists public.levee_inbound_socket (
  source text not null,
  namespace text not null,
  connection text not null,
  claim uuid,
  claimed_until timestamptz,
  taken_at timestamptz,
  held_until timestamptz,
  cursor text,
  at timestamptz not null default clock_timestamp(),
  primary key (source, namespace)
);
-- The end of its holder's term, past which no lease is kept live: added for an install of its first shape, whose live
-- claim then ends at its lease, its cursor kept for the next holder.
alter table public.levee_inbound_socket add column if not exists held_until timestamptz;
update public.levee_inbound_socket set held_until = claimed_until where held_until is null and claim is not null;
-- Each transaction a platform's delivery wrote in at the platform's level (0.10.0), kept as long as the delivery, so it's
-- never handed to a partition after. One kept before 0.10.0 left no such trace (a replay resets its attempts, not its
-- committed steps), so every one is taken to have written so.
do $levee$
begin
  if to_regclass('public.levee_inbound_platform_write') is null then
    create table public.levee_inbound_platform_write (
      receipt uuid not null references public.levee_inbound (id) on delete cascade,
      tx bigint not null,
      primary key (receipt, tx)
    );
    insert into public.levee_inbound_platform_write (receipt, tx)
      select i.id, 0 from public.levee_inbound i
        where i.bound_scope is null and i.bound_parent is null and i.bound_partition is null;
  end if;
end $levee$;
-- No policy and no grant: the runtime role reaches them through the functions below alone; their owner reads them whole.
alter table public.levee_inbound_platform_write enable row level security;
revoke all on table public.levee_inbound_platform_write from public;
alter table public.levee_inbound enable row level security;
alter table public.levee_inbound_decision enable row level security;
alter table public.levee_inbound_cursor enable row level security;
alter table public.levee_inbound_socket enable row level security;
revoke all on table public.levee_inbound from public;
revoke all on table public.levee_inbound_decision from public;
revoke all on table public.levee_inbound_cursor from public;
revoke all on table public.levee_inbound_socket from public;

-- The transaction as Levee marked it: its own bookkeeping of deliveries. A platform operation's SQL is no part of it.
create or replace function public.levee_inbound_guard() returns void
  language plpgsql stable set search_path = public, pg_temp
  as $$
  begin
    if coalesce(current_setting('levee.inbound', true), '') <> 'levee' then
      raise exception 'A vendor''s deliveries are written and read by Levee alone' using errcode = '42501';
    end if;
  end $$;
-- A processing job for p_receipt, inserted as the owner: the one way a job of this kind is made.
create or replace function public.levee_inbound_enqueue(p_jobs regclass, p_receipt uuid, p_queue text, p_max_attempts integer)
  returns bigint language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_job bigint;
  begin
    perform public.levee_job_end_hold_of(p_jobs);
    execute format('insert into %s (kind, args, queue, max_attempts) values ($1, $2, $3, $4) returning id', p_jobs)
      into v_job using 'levee_inbound', jsonb_build_object('receipt', p_receipt), p_queue, least(p_max_attempts + 3, 32767)::smallint;
    update public.levee_inbound set job_table = p_jobs, job_id = v_job where id = p_receipt;
    return v_job;
  end $$;
-- A delivery kept with its processing job in this transaction, a webhook's or a poll's alike; a duplicate (the same
-- key in the same namespace, whichever way either came) keeps nothing new but when it was last received, and is
-- answered as the delivery it repeats. A vendor-named delivery rejected because its record didn't read ran no hook,
-- so a later copy, verified as it arrived, takes its place and is processed afresh (0.9.0): what kept the first from
-- reading (the app's mapping, fixed since) needn't lose the event. Its row's lock decides which copy reopens it.
drop function if exists public.levee_inbound_keep(regclass, uuid, text, text, text, text, text, text, text, text, text, text, integer, text);
drop function if exists public.levee_inbound_keep(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer, text);
create or replace function public.levee_inbound_keep(p_jobs regclass, p_id uuid, p_source text, p_namespace text, p_key_kind text,
  p_key text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_payload text, p_queue text, p_max_attempts integer,
  p_via text, p_holder text)
  returns jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_id uuid;
  begin
    insert into public.levee_inbound (id, source, namespace, key_kind, event_key, connection, subject, bound_scope, bound_parent,
      bound_partition, bound_holder, payload, max_attempts, via)
      values (p_id, p_source, p_namespace, p_key_kind, p_key, p_connection, p_subject, p_scope, p_parent, p_partition, p_holder, p_payload, p_max_attempts, p_via)
      on conflict (source, namespace, key_kind, event_key) do nothing
      returning id into v_id;
    if v_id is not null then
      perform public.levee_inbound_enqueue(p_jobs, v_id, p_queue, p_max_attempts);
      return jsonb_build_object('id', v_id, 'duplicate', false, 'reopened', false);
    end if;
    update public.levee_inbound i set payload = p_payload, via = p_via, connection = p_connection, subject = p_subject,
        bound_scope = p_scope, bound_parent = p_parent, bound_partition = p_partition, bound_holder = p_holder, state = 'pending', attempts = 0, max_attempts = p_max_attempts, code = null,
        reason = null, settled_at = null, last_attempted_at = null, last_received_at = clock_timestamp(),
        reopened = i.reopened + 1
      where i.source = p_source and i.namespace = p_namespace and i.key_kind = p_key_kind and i.event_key = p_key
        and i.key_kind = 'vendor' and i.state = 'rejected'
        -- One that was handed to a partition, or wrote at the platform's level, is taken over only by a copy for the
        -- same system, bound to the platform still: any other is its duplicate, the record of where it wrote kept.
        and ((i.handed_to is null and not exists (select 1 from public.levee_inbound_platform_write w where w.receipt = i.id))
          or (p_scope is null and p_parent is null and p_partition is null and i.subject = p_subject))
      returning i.id into v_id;
    if v_id is not null then
      perform public.levee_inbound_enqueue(p_jobs, v_id, p_queue, p_max_attempts);
      return jsonb_build_object('id', v_id, 'duplicate', false, 'reopened', true);
    end if;
    update public.levee_inbound i set last_received_at = clock_timestamp()
      where i.source = p_source and i.namespace = p_namespace and i.key_kind = p_key_kind and i.event_key = p_key
      returning i.id into v_id;
    -- Swept between the insert and here: kept as new after all.
    if v_id is null then
      return public.levee_inbound_keep(p_jobs, p_id, p_source, p_namespace, p_key_kind, p_key, p_connection, p_subject, p_scope, p_parent,
        p_partition, p_payload, p_queue, p_max_attempts, p_via, p_holder);
    end if;
    return jsonb_build_object('id', v_id, 'duplicate', true, 'reopened', false);
  end $$;
-- A webhook's verified delivery, bound to its root's row's holder (0.17.0), or to none.
drop function if exists public.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, integer);
create or replace function public.levee_inbound_accept(p_jobs regclass, p_id uuid, p_source text, p_namespace text, p_key_kind text,
  p_key text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_payload text, p_queue text, p_max_attempts integer,
  p_holder text)
  returns jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_guard();
    return public.levee_inbound_keep(p_jobs, p_id, p_source, p_namespace, p_key_kind, p_key, p_connection, p_subject, p_scope, p_parent,
      p_partition, p_payload, p_queue, p_max_attempts, 'webhook', p_holder);
  end $$;
-- As a Host from before 0.17.0 calls it through a rolling deploy: bound to no holder.
create or replace function public.levee_inbound_accept(p_jobs regclass, p_id uuid, p_source text, p_namespace text, p_key_kind text,
  p_key text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_payload text, p_queue text, p_max_attempts integer)
  returns jsonb language sql security definer set search_path = public, pg_temp
  as $$ select public.levee_inbound_accept(p_jobs, p_id, p_source, p_namespace, p_key_kind, p_key, p_connection, p_subject, p_scope, p_parent,
    p_partition, p_payload, p_queue, p_max_attempts, null) $$;
-- A source's cursors, each its row's version, read in the snapshot its roots are listed in, for its fan-out's sweep.
create or replace function public.levee_inbound_poll_cursors(p_source text) returns setof jsonb
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_poll_guard();
    return query select jsonb_build_object('namespace', c.namespace, 'child', c.child, 'version', c.xmin::text,
        'connection', c.connection)
      from public.levee_inbound_cursor c where c.source = p_source order by c.namespace, c.child;
  end $$;
-- What a poll of a root is bound to now (0.22.0): '{}' where its type has no grant (p_grant null); otherwise its grant (null
-- where the row has none, p_grant empty) and each provider's generation that stands on it, one never consented to left out,
-- and, for a provider whose consent the app confirmed as continuing an earlier one, the generation its line began at.
create or replace function public.levee_inbound_poll_bound(p_grant text) returns jsonb
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  declare v_lines jsonb;
  begin
    if p_grant is null then
      return '{}'::jsonb;
    end if;
    -- Read by name from the row, so a schema whose release migration hasn't run yet (no line kept) binds as before.
    select jsonb_object_agg(r.provider, (to_jsonb(r) ->> 'line')::bigint order by r.provider) into v_lines
      from public.levee_oauth_grant r
      where r.connection = p_grant and r.generation > 0 and (to_jsonb(r) ->> 'line_of')::bigint = r.generation
        and (to_jsonb(r) ->> 'line')::bigint <> r.generation;
    return jsonb_build_object('grant', nullif(p_grant, ''), 'consents', coalesce((select jsonb_object_agg(r.provider, r.generation order by r.provider)
      from public.levee_oauth_grant r where r.connection = p_grant and r.generation > 0), '{}'::jsonb))
      || case when v_lines is null then '{}'::jsonb else jsonb_build_object('lines', v_lines) end;
  end $$;
-- Whether a cursor bound to p_bound may be read for a root bound to p_now: the same binding, or one kept before 0.22.0 for a
-- root with no grant. A page is kept, and a refusal backed off, only so.
create or replace function public.levee_inbound_poll_bound_holds(p_bound jsonb, p_now jsonb) returns boolean
  language sql immutable set search_path = public, pg_temp
  as $$ select p_bound is not distinct from p_now or (p_bound is null and p_now = '{}'::jsonb) $$;
-- Whether a cursor bound to p_bound is the one to claim and keep for a root bound to p_now (0.22.0): it holds, or it's of the
-- same grant and providers, and each provider's consent it was read under is in the line that stands, from where that line
-- began to the generation standing. A generation in between stood only as a continuation: a consent no one continued begins
-- a line of its own, past every earlier one.
create or replace function public.levee_inbound_poll_bound_continues(p_bound jsonb, p_now jsonb) returns boolean
  language sql immutable set search_path = public, pg_temp
  as $$ select public.levee_inbound_poll_bound_holds(p_bound, p_now)
    or (p_now ? 'lines' and p_bound ? 'consents' and p_bound -> 'grant' is not distinct from p_now -> 'grant'
      and (select coalesce(array_agg(k order by k), '{}') from jsonb_object_keys(p_bound -> 'consents') k)
        = (select coalesce(array_agg(k order by k), '{}') from jsonb_object_keys(p_now -> 'consents') k)
      and not exists (select 1 from jsonb_each_text(p_now -> 'consents') n(provider, generation)
        where (p_bound -> 'consents' ->> n.provider)::bigint
          not between coalesce((p_now -> 'lines' ->> n.provider)::bigint, n.generation::bigint) and n.generation::bigint)) $$;
-- A source's fan-out (0.22.0): as 0.12.0's, and each standing cursor of p_bound_* (its namespace, child, version as the
-- listing read it, and its root's grant) whose binding no longer holds swept, unless it changed since or a poll holds
-- it: a cursor is swept only when its row is gone or rebound (p_dead) or the consent it was read under is superseded,
-- never because where left its root out.
create or replace function public.levee_inbound_poll_due(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_children text[],
  p_connections text[], p_roots text[], p_dead text[], p_dead_children text[], p_dead_versions text[], p_bound_namespaces text[], p_bound_children text[],
  p_bound_versions text[], p_bound_grants text[], p_stale interval)
  returns setof jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_poll_guard();
    perform pg_advisory_xact_lock(hashtext('levee_inbound_poll_connection'), hashtext(p_source));
    delete from public.levee_inbound_cursor c using unnest(p_bound_namespaces, p_bound_children, p_bound_versions, p_bound_grants)
        as b(namespace, child, version, grant_connection)
      where c.source = p_source and c.namespace = b.namespace and c.child = b.child and c.xmin::text = b.version
        and coalesce(c.claimed_until <= clock_timestamp(), true)
        and not public.levee_inbound_poll_bound_continues(c.bound, public.levee_inbound_poll_bound(b.grant_connection));
    return query select * from public.levee_inbound_poll_swept(p_jobs, p_source, p_queue, p_namespaces, p_children, p_connections, p_roots,
      p_dead, p_dead_children, p_dead_versions, p_stale);
  end $$;
-- A source's targets due a poll, of those its roots and their children name now (each namespace and child, empty for the
-- connection whole, with its connection and its root's name): a cursor its fan-out names dead in that snapshot, p_dead,
-- is swept unless it changed since, so a fan-out that listed before a target was
-- made never sweeps the cursor a later one's poll made (0.11.0); one leased or backing off isn't due; each due is given
-- a poll job naming its root, namespace and child (0.12.0), inserted as the owner, unless one for the same target is
-- still to run, or running and started within p_stale (its lease): one older holds nothing, its node dead until Oxbow
-- rescues it. One fan-out of a source at a time, so two never both find a target with none. Levee's own, as the platform.
drop function if exists public.levee_inbound_poll_due(regclass, text, text, text[], text[]);
create or replace function public.levee_inbound_poll_swept(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_children text[],
  p_connections text[], p_roots text[], p_dead text[], p_dead_children text[], p_dead_versions text[], p_stale interval)
  returns setof jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r record;
  declare v_queued boolean;
  begin
    perform public.levee_inbound_poll_guard();
    perform public.levee_job_end_hold_of(p_jobs);
    perform pg_advisory_xact_lock(hashtext('levee_inbound_poll_connection'), hashtext(p_source));
    delete from public.levee_inbound_cursor c using unnest(p_dead, p_dead_children, p_dead_versions) as d(namespace, child, version)
      where c.source = p_source and c.namespace = d.namespace and c.child = d.child and c.xmin::text = d.version
        and not exists (select 1 from unnest(p_namespaces, p_children) as n(namespace, child)
          where n.namespace = c.namespace and n.child = c.child);
    for r in select n.namespace, n.child, n.connection, n.root from unnest(p_namespaces, p_children, p_connections, p_roots) as n(namespace, child, connection, root)
        where not exists (select 1 from public.levee_inbound_cursor c where c.source = p_source and c.namespace = n.namespace
          and c.child = n.child and (c.claimed_until > clock_timestamp() or c.next_at > clock_timestamp()))
        order by n.namespace, n.child loop
      execute format('select true from %s where kind = $1 and args ->> ''source'' = $2 and args ->> ''connection'' = $3 '
        || 'and coalesce(args ->> ''root'', '''') = $5 and coalesce(args ->> ''child'', '''') = $6 '
        || 'and (state::text in (''available'', ''pending'', ''scheduled'', ''retryable'') '
        || 'or (state::text = ''running'' and attempted_at > clock_timestamp() - $4)) limit 1', p_jobs)
        into v_queued using 'levee_inbound_poll_connection', p_source, r.connection, p_stale, r.root, r.child;
      if v_queued is null then
        execute format('insert into %s (kind, args, queue, max_attempts) values ($1, $2, $3, 1)', p_jobs)
          using 'levee_inbound_poll_connection', jsonb_strip_nulls(jsonb_build_object('source', p_source, 'connection', r.connection,
            'root', nullif(r.root, ''), 'namespace', r.namespace, 'child', nullif(r.child, ''))), p_queue;
      end if;
      return next jsonb_build_object('namespace', r.namespace, 'child', r.child);
    end loop;
  end $$;
-- 0.12.0's fan-out, as a Host from before 0.22.0 calls it through a rolling deploy: it sweeps what it didn't list, so of
-- what it names dead only a cursor no Host of 0.22.0 has bound, which keeps its cursor through where and is swept by
-- its own fan-out alone.
create or replace function public.levee_inbound_poll_due(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_children text[],
  p_connections text[], p_roots text[], p_dead text[], p_dead_children text[], p_dead_versions text[], p_stale interval)
  returns setof jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_dead text[];
  declare v_children text[];
  declare v_versions text[];
  begin
    perform public.levee_inbound_poll_guard();
    select coalesce(array_agg(d.namespace), '{}'), coalesce(array_agg(d.child), '{}'), coalesce(array_agg(d.version), '{}')
      into v_dead, v_children, v_versions
      from unnest(p_dead, p_dead_children, p_dead_versions) as d(namespace, child, version)
      where not exists (select 1 from public.levee_inbound_cursor c where c.source = p_source and c.namespace = d.namespace
        and c.child = d.child and c.bound is not null);
    return query select * from public.levee_inbound_poll_swept(p_jobs, p_source, p_queue, p_namespaces, p_children, p_connections, p_roots,
      v_dead, v_children, v_versions, p_stale);
  end $$;
-- 0.11.0's fan-out, kept for a Host of 0.11.0 through a rolling upgrade: its connections each polled whole.
create or replace function public.levee_inbound_poll_due(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_connections text[],
  p_dead text[], p_dead_versions text[], p_stale interval)
  returns setof text language sql security definer set search_path = public, pg_temp
  as $$
    select d ->> 'namespace' from public.levee_inbound_poll_due(p_jobs, p_source, p_queue, p_namespaces,
      array_fill(''::text, array[cardinality(p_namespaces)]), p_connections, array_fill(''::text, array[cardinality(p_namespaces)]),
      p_dead, array_fill(''::text, array[cardinality(p_dead)]), p_dead_versions, p_stale) d
  $$;
-- A connection's lease bound to what its root is bound to now (0.22.0), taken in the transaction that holds the root, unless
-- another poll holds it or it's backing off: its row made as it's first polled, then skipped while another transaction
-- holds it. A cursor bound to another grant or consent is read from nothing: its cursor, back-off and failures forgotten.
create or replace function public.levee_inbound_poll_claim(p_source text, p_namespace text, p_child text, p_connection text, p_lease interval,
  p_grant text) returns jsonb
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound_cursor;
  declare v_bound jsonb;
  begin
    perform public.levee_inbound_poll_guard();
    v_bound := public.levee_inbound_poll_bound(p_grant);
    insert into public.levee_inbound_cursor (source, namespace, child, connection, bound)
      values (p_source, p_namespace, p_child, p_connection, v_bound)
      on conflict do nothing;
    select * into r from public.levee_inbound_cursor c where c.source = p_source and c.namespace = p_namespace and c.child = p_child
      for update skip locked;
    if not found or r.claimed_until > clock_timestamp() then
      return null;
    end if;
    -- Read again under the cursor's lock: a claimant that read an older consent before another's poll under the newer one
    -- finds what that poll bound, and forgets none of it. One carried by a continuation is bound to the consent standing,
    -- keeping all it was, so its read is fenced to that one.
    v_bound := public.levee_inbound_poll_bound(p_grant);
    if not public.levee_inbound_poll_bound_continues(r.bound, v_bound) then
      update public.levee_inbound_cursor c set cursor = null, failures = 0, next_at = null, bound = v_bound, at = clock_timestamp()
        where c.source = p_source and c.namespace = p_namespace and c.child = p_child returning * into r;
    elsif r.bound is distinct from v_bound then
      update public.levee_inbound_cursor c set bound = v_bound
        where c.source = p_source and c.namespace = p_namespace and c.child = p_child returning * into r;
    end if;
    if r.next_at > clock_timestamp() then
      return null;
    end if;
    update public.levee_inbound_cursor c set claim = gen_random_uuid(), claimed_until = clock_timestamp() + p_lease
      where c.source = p_source and c.namespace = p_namespace and c.child = p_child returning * into r;
    return jsonb_build_object('claim', r.claim, 'cursor', r.cursor, 'bound', r.bound);
  end $$;
-- 0.12.0's, as a Host from before 0.22.0 calls it through a rolling deploy: never of a cursor a Host of 0.22.0 bound to a
-- grant, which it would read under whatever consent stands.
create or replace function public.levee_inbound_poll_claim(p_source text, p_namespace text, p_child text, p_connection text, p_lease interval) returns jsonb
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound_cursor;
  begin
    perform public.levee_inbound_poll_guard();
    insert into public.levee_inbound_cursor (source, namespace, child, connection) values (p_source, p_namespace, p_child, p_connection)
      on conflict do nothing;
    select * into r from public.levee_inbound_cursor c where c.source = p_source and c.namespace = p_namespace and c.child = p_child
      for update skip locked;
    if not found or r.claimed_until > clock_timestamp() or r.next_at > clock_timestamp()
        or coalesce(r.bound, '{}'::jsonb) <> '{}'::jsonb then
      return null;
    end if;
    update public.levee_inbound_cursor c set claim = gen_random_uuid(), claimed_until = clock_timestamp() + p_lease
      where c.source = p_source and c.namespace = p_namespace and c.child = p_child returning * into r;
    return jsonb_build_object('claim', r.claim, 'cursor', r.cursor);
  end $$;
create or replace function public.levee_inbound_poll_claim(p_source text, p_namespace text, p_connection text, p_lease interval) returns jsonb
  language sql security definer set search_path = public, pg_temp
  as $$ select public.levee_inbound_poll_claim(p_source, p_namespace, '', p_connection, p_lease) $$;
-- The cursor a claim still holds, live, as its poll started from, locked to the end of the transaction; null when it
-- isn't (lost, lapsed, or advanced by another).
drop function if exists public.levee_inbound_poll_held(text, text, uuid, text);
create or replace function public.levee_inbound_poll_held(p_source text, p_namespace text, p_child text, p_claim uuid, p_from text)
  returns public.levee_inbound_cursor language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound_cursor;
  begin
    select * into r from public.levee_inbound_cursor c where c.source = p_source and c.namespace = p_namespace and c.child = p_child
      for update;
    if not found or r.claim is distinct from p_claim or r.claimed_until <= clock_timestamp() or r.cursor is distinct from p_from then
      return null;
    end if;
    return r;
  end $$;
-- The page a claim read, each event kept as a webhook's delivery is, and the cursor advanced to p_next by compare and
-- set, in this transaction, which also holds the root: all of it, or nothing kept and the cursor where it was.
drop function if exists public.levee_inbound_poll_accept(regclass, text, text, uuid, text, text, jsonb, text, text, text, text, text, integer);
create or replace function public.levee_inbound_poll_accept(p_jobs regclass, p_source text, p_namespace text, p_child text, p_claim uuid, p_from text,
  p_next text, p_wait interval, p_events jsonb, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text,
  p_max_attempts integer, p_holder text)
  returns jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare e jsonb;
  declare v_kept jsonb;
  declare v_accepted integer := 0;
  declare v_duplicates integer := 0;
  declare v_reopened jsonb := '[]';
  begin
    perform public.levee_inbound_poll_guard();
    if (public.levee_inbound_poll_held(p_source, p_namespace, p_child, p_claim, p_from)).source is null then
      return jsonb_build_object('held', false, 'accepted', 0, 'duplicates', 0, 'reopened', v_reopened);
    end if;
    for e in select * from jsonb_array_elements(p_events) loop
      v_kept := public.levee_inbound_keep(p_jobs, (e ->> 'id')::uuid, p_source, p_namespace, e ->> 'kind', e ->> 'key', p_connection, p_subject,
        p_scope, p_parent, p_partition, e ->> 'payload', p_queue, p_max_attempts, 'poll', p_holder);
      if (v_kept ->> 'duplicate')::boolean then
        v_duplicates := v_duplicates + 1;
      else
        v_accepted := v_accepted + 1;
      end if;
      if (v_kept ->> 'reopened')::boolean then
        v_reopened := v_reopened || to_jsonb(e ->> 'key');
      end if;
    end loop;
    update public.levee_inbound_cursor c set cursor = p_next, claim = null, claimed_until = null, failures = 0,
        next_at = clock_timestamp() + p_wait, at = clock_timestamp()
      where c.source = p_source and c.namespace = p_namespace and c.child = p_child and c.claim = p_claim;
    return jsonb_build_object('held', true, 'accepted', v_accepted, 'duplicates', v_duplicates, 'reopened', v_reopened);
  end $$;
-- A page kept only while the cursor's binding is what its root is bound to now (0.22.0): one read as the consent changed is
-- kept nowhere, its claim released, and the next poll reads under the consent that stands, from nothing, or from where it
-- was where the app confirmed that consent as continuing the one before. The check is the page's moment: its read was
-- fenced to the claimed consent, so a consent that commits after it finds the cursor bound to the one before, which its
-- next claim forgets or carries.
create or replace function public.levee_inbound_poll_accept(p_jobs regclass, p_source text, p_namespace text, p_child text, p_claim uuid, p_from text,
  p_next text, p_wait interval, p_events jsonb, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text,
  p_max_attempts integer, p_holder text, p_grant text)
  returns jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound_cursor;
  begin
    perform public.levee_inbound_poll_guard();
    r := public.levee_inbound_poll_held(p_source, p_namespace, p_child, p_claim, p_from);
    if r.source is null then
      return jsonb_build_object('held', false, 'accepted', 0, 'duplicates', 0, 'reopened', '[]'::jsonb);
    end if;
    if not public.levee_inbound_poll_bound_holds(r.bound, public.levee_inbound_poll_bound(p_grant)) then
      update public.levee_inbound_cursor c set claim = null, claimed_until = null
        where c.source = p_source and c.namespace = p_namespace and c.child = p_child and c.claim = p_claim;
      return jsonb_build_object('held', false, 'accepted', 0, 'duplicates', 0, 'reopened', '[]'::jsonb);
    end if;
    return public.levee_inbound_poll_accept(p_jobs, p_source, p_namespace, p_child, p_claim, p_from, p_next, p_wait, p_events, p_connection,
      p_subject, p_scope, p_parent, p_partition, p_queue, p_max_attempts, p_holder);
  end $$;
-- 0.12.0's, as a Host from before 0.17.0 calls it through a rolling deploy: bound to no holder.
create or replace function public.levee_inbound_poll_accept(p_jobs regclass, p_source text, p_namespace text, p_child text, p_claim uuid, p_from text,
  p_next text, p_wait interval, p_events jsonb, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text,
  p_max_attempts integer)
  returns jsonb language sql security definer set search_path = public, pg_temp
  as $$ select public.levee_inbound_poll_accept(p_jobs, p_source, p_namespace, p_child, p_claim, p_from, p_next, p_wait, p_events, p_connection,
    p_subject, p_scope, p_parent, p_partition, p_queue, p_max_attempts, null) $$;
create or replace function public.levee_inbound_poll_accept(p_jobs regclass, p_source text, p_namespace text, p_claim uuid, p_from text,
  p_next text, p_events jsonb, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text, p_max_attempts integer)
  returns jsonb language sql security definer set search_path = public, pg_temp
  as $$ select public.levee_inbound_poll_accept(p_jobs, p_source, p_namespace, '', p_claim, p_from, p_next, null, p_events, p_connection, p_subject,
    p_scope, p_parent, p_partition, p_queue, p_max_attempts, null) $$;
-- A refused poll's connection backed off, fenced as an accept is: twice as long after each refusal in a row, from
-- p_every to an hour (or p_every, if longer).
create or replace function public.levee_inbound_poll_refused(p_source text, p_namespace text, p_child text, p_claim uuid, p_from text, p_every interval)
  returns boolean language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound_cursor;
  begin
    perform public.levee_inbound_poll_guard();
    r := public.levee_inbound_poll_held(p_source, p_namespace, p_child, p_claim, p_from);
    if r.source is null then
      return false;
    end if;
    update public.levee_inbound_cursor c set claim = null, claimed_until = null, failures = c.failures + 1,
        next_at = clock_timestamp() + least(p_every * power(2, least(c.failures + 1, 16)), greatest(p_every, interval '1 hour')), at = clock_timestamp()
      where c.source = p_source and c.namespace = p_namespace and c.child = p_child;
    return true;
  end $$;
-- A refusal backed off only while the cursor's binding holds (0.22.0), as an accept is kept: one under a consent since
-- superseded, or continued, releases its claim, and the next poll reads again at once.
create or replace function public.levee_inbound_poll_refused(p_source text, p_namespace text, p_child text, p_claim uuid, p_from text, p_every interval,
  p_grant text)
  returns boolean language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound_cursor;
  begin
    perform public.levee_inbound_poll_guard();
    r := public.levee_inbound_poll_held(p_source, p_namespace, p_child, p_claim, p_from);
    if r.source is null then
      return false;
    end if;
    if not public.levee_inbound_poll_bound_holds(r.bound, public.levee_inbound_poll_bound(p_grant)) then
      update public.levee_inbound_cursor c set claim = null, claimed_until = null
        where c.source = p_source and c.namespace = p_namespace and c.child = p_child and c.claim = p_claim;
      return false;
    end if;
    return public.levee_inbound_poll_refused(p_source, p_namespace, p_child, p_claim, p_from, p_every);
  end $$;
create or replace function public.levee_inbound_poll_refused(p_source text, p_namespace text, p_claim uuid, p_from text, p_every interval)
  returns boolean language sql security definer set search_path = public, pg_temp
  as $$ select public.levee_inbound_poll_refused(p_source, p_namespace, '', p_claim, p_from, p_every) $$;
-- A poll that ended with no page (a failure that may pass): its claim released, so the next fan-out takes it.
create or replace function public.levee_inbound_poll_release(p_source text, p_namespace text, p_child text, p_claim uuid) returns void
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_poll_guard();
    update public.levee_inbound_cursor c set claim = null, claimed_until = null
      where c.source = p_source and c.namespace = p_namespace and c.child = p_child and c.claim = p_claim;
  end $$;
create or replace function public.levee_inbound_poll_release(p_source text, p_namespace text, p_claim uuid) returns void
  language sql security definer set search_path = public, pg_temp
  as $$ select public.levee_inbound_poll_release(p_source, p_namespace, '', p_claim) $$;
-- A poll's bookkeeping: Levee's own transaction, as the platform.
create or replace function public.levee_inbound_poll_guard() returns void
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_guard();
    if not public.levee_platform() then
      raise exception 'A vendor''s polls are kept by Levee alone' using errcode = '42501';
    end if;
  end $$;
-- A held socket's bookkeeping: Levee's own transaction, as the platform.
create or replace function public.levee_inbound_socket_guard() returns void
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_guard();
    if not public.levee_platform() then
      raise exception 'A vendor''s held sockets are kept by Levee alone' using errcode = '42501';
    end if;
  end $$;
-- A connection's socket claimed by its next holder, in the transaction that holds its root: when no one holds it (none
-- yet, released, or lapsed), or when the claim held is p_over, the one its successor was started to take over. It
-- waits on an accept in flight, so all that commits under a claim commits before the next is taken. Its term, p_term,
-- runs from once the row is held: no lease, this one or a renewal, is live past it.
drop function if exists public.levee_inbound_socket_take(text, text, text, uuid, interval);
create or replace function public.levee_inbound_socket_take(p_source text, p_namespace text, p_connection text, p_over uuid, p_lease interval,
  p_term interval)
  returns jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound_socket;
  declare v_until timestamptz;
  begin
    perform public.levee_inbound_socket_guard();
    if p_term is null or not isfinite(p_term) or p_term <= interval '0' then
      raise exception 'A held socket''s claim is taken for a term' using errcode = '22023';
    end if;
    insert into public.levee_inbound_socket (source, namespace, connection) values (p_source, p_namespace, p_connection) on conflict do nothing;
    select * into r from public.levee_inbound_socket c where c.source = p_source and c.namespace = p_namespace for update;
    if r.claim is not null and r.claimed_until > clock_timestamp() and r.claim is distinct from p_over then
      return null;
    end if;
    v_until := clock_timestamp() + p_term;
    update public.levee_inbound_socket c set connection = p_connection, claim = gen_random_uuid(),
        claimed_until = least(clock_timestamp() + p_lease, v_until), taken_at = clock_timestamp(), held_until = v_until,
        at = clock_timestamp()
      where c.source = p_source and c.namespace = p_namespace returning * into r;
    return jsonb_build_object('claim', r.claim, 'cursor', r.cursor);
  end $$;
-- The connection's row, locked to the end of the transaction, while p_claim is the one held and live; null when it
-- isn't. Judged once the lock is held, on the clock then: a wait behind a lock that changed nothing re-reads no row.
create or replace function public.levee_inbound_socket_held(p_source text, p_namespace text, p_claim uuid)
  returns public.levee_inbound_socket language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound_socket;
  begin
    select * into r from public.levee_inbound_socket c where c.source = p_source and c.namespace = p_namespace for update;
    if not found or r.claim is null or r.claim is distinct from p_claim or r.claimed_until <= clock_timestamp() then
      return null;
    end if;
    return r;
  end $$;
-- A holder's claim kept live another p_lease, while it's still the one held and live: null once it isn't.
create or replace function public.levee_inbound_socket_renew(p_source text, p_namespace text, p_claim uuid, p_lease interval)
  returns timestamptz language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_until timestamptz;
  begin
    perform public.levee_inbound_socket_guard();
    if (public.levee_inbound_socket_held(p_source, p_namespace, p_claim)).source is null then
      return null;
    end if;
    -- Capped once the row is held, on the clock then: a renewal that waited on it extends nothing past the term.
    update public.levee_inbound_socket c set claimed_until = least(clock_timestamp() + p_lease, coalesce(c.held_until, 'infinity')), at = clock_timestamp()
      where c.source = p_source and c.namespace = p_namespace
      returning c.claimed_until into v_until;
    return v_until;
  end $$;
-- An envelope the socket brought, kept as a webhook's delivery is, under the vendor's id for it, in this transaction,
-- which also holds the root: only while p_claim is the one held, live, for this connection, and, when it carries a
-- cursor, the cursor its holder last committed is the one kept; held false otherwise, before its key is looked at, so
-- a superseded holder is answered nothing it could acknowledge, its duplicate included.
create or replace function public.levee_inbound_socket_accept(p_jobs regclass, p_source text, p_namespace text, p_claim uuid, p_from text,
  p_next text, p_id uuid, p_key text, p_payload text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text,
  p_max_attempts integer, p_holder text)
  returns jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound_socket;
  declare v_kept jsonb;
  begin
    perform public.levee_inbound_socket_guard();
    if coalesce(p_key, '') = '' then
      raise exception 'A socket''s envelope is named by the vendor''s id for it' using errcode = '22023';
    end if;
    r := public.levee_inbound_socket_held(p_source, p_namespace, p_claim);
    if r.source is null or r.connection is distinct from p_connection or (p_next is not null and r.cursor is distinct from p_from) then
      return jsonb_build_object('held', false);
    end if;
    v_kept := public.levee_inbound_keep(p_jobs, p_id, p_source, p_namespace, 'vendor', p_key, p_connection, p_subject, p_scope, p_parent,
      p_partition, p_payload, p_queue, p_max_attempts, 'socket', p_holder);
    if p_next is not null then
      update public.levee_inbound_socket c set cursor = p_next, at = clock_timestamp() where c.source = p_source and c.namespace = p_namespace;
    end if;
    return v_kept || jsonb_build_object('held', true);
  end $$;
-- As a Host from before 0.17.0 calls it through a rolling deploy: bound to no holder.
create or replace function public.levee_inbound_socket_accept(p_jobs regclass, p_source text, p_namespace text, p_claim uuid, p_from text,
  p_next text, p_id uuid, p_key text, p_payload text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text,
  p_max_attempts integer)
  returns jsonb language sql security definer set search_path = public, pg_temp
  as $$ select public.levee_inbound_socket_accept(p_jobs, p_source, p_namespace, p_claim, p_from, p_next, p_id, p_key, p_payload, p_connection,
    p_subject, p_scope, p_parent, p_partition, p_queue, p_max_attempts, null) $$;
-- A holder's end with no successor: its claim given up, so the next take needn't wait for it to lapse.
create or replace function public.levee_inbound_socket_release(p_source text, p_namespace text, p_claim uuid) returns void
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_socket_guard();
    update public.levee_inbound_socket c set claim = null, claimed_until = null, at = clock_timestamp()
      where c.source = p_source and c.namespace = p_namespace and c.claim = p_claim;
  end $$;
-- A holder's claim held for share to the end of this transaction while it's the one held and live: what its credential
-- is read under, in the connection's own transaction, so a holder superseded or lapsed opens nothing.
create or replace function public.levee_inbound_socket_fence(p_source text, p_namespace text, p_claim uuid) returns void
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound_socket;
  begin
    perform public.levee_inbound_guard();
    select * into r from public.levee_inbound_socket c where c.source = p_source and c.namespace = p_namespace for share;
    if not found or not coalesce(r.claim = p_claim and r.claimed_until > clock_timestamp(), false) then
      raise exception 'The held socket''s claim % is no longer the one held', p_claim using errcode = 'LVJ01';
    end if;
  end $$;
-- A source's held sockets due a holder, of the connections its roots name now (each namespace with its connection),
-- one supervisor of a source at a time. A row is swept only as one its listing saw no root name (p_dead, each at the
-- row version p_dead_versions it saw), unchanged since, once its claim is gone or lapsed: a live holder on a root gone is ended by its own renewal,
-- which holds the root. Each named one with no claim, a lapsed one, or one whose term ends within p_lead is given a
-- holder over that claim (null for none), inserted as the owner, unless one is still to run: a running one counts only
-- for p_stale after its attempt began, since a holder takes its claim first, so one that hasn't by then is dead.
create or replace function public.levee_inbound_socket_due(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_connections text[],
  p_dead text[], p_dead_versions text[], p_lead interval, p_stale interval)
  returns setof text language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r record;
  declare v_queued boolean;
  begin
    perform public.levee_inbound_socket_guard();
    perform public.levee_job_end_hold_of(p_jobs);
    perform pg_advisory_xact_lock(hashtext('levee_inbound_socket_hold'), hashtext(p_source));
    delete from public.levee_inbound_socket c using unnest(p_dead, p_dead_versions) as d(namespace, version)
      where c.source = p_source and c.namespace = d.namespace and c.xmin::text = d.version and not (c.namespace = any(p_namespaces))
        and (c.claim is null or c.claimed_until <= clock_timestamp());
    for r in select n.namespace, n.connection, c.claim, c.claimed_until, c.held_until
        from unnest(p_namespaces, p_connections) as n(namespace, connection)
        left join public.levee_inbound_socket c on c.source = p_source and c.namespace = n.namespace
        order by n.namespace loop
      continue when r.claim is not null and r.claimed_until > clock_timestamp() and r.held_until - p_lead > clock_timestamp();
      execute format('select true from %s where kind = $1 and args ->> ''source'' = $2 and args ->> ''connection'' = $3 '
        || 'and coalesce(args ->> ''over'', '''') = $4 '
        || 'and (state::text in (''available'', ''pending'', ''scheduled'', ''retryable'') '
        || 'or (state::text = ''running'' and attempted_at > clock_timestamp() - $5)) limit 1', p_jobs)
        into v_queued using 'levee_inbound_socket_hold', p_source, r.connection, coalesce(r.claim::text, ''), p_stale;
      if v_queued is null then
        execute format('insert into %s (kind, args, queue, max_attempts) values ($1, $2, $3, 1)', p_jobs)
          using 'levee_inbound_socket_hold', jsonb_build_object('source', p_source, 'connection', r.connection, 'over', r.claim), p_queue;
      end if;
      return next r.namespace;
    end loop;
  end $$;
-- A source's held sockets, each its claim, when it was taken and until when, for whatever starts their holders.
create or replace function public.levee_inbound_socket_holders(p_source text) returns setof jsonb
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_socket_guard();
    return query select jsonb_build_object('namespace', c.namespace, 'connection', c.connection, 'claim', c.claim, 'taken_at', c.taken_at,
        'claimed_until', c.claimed_until, 'version', c.xmin::text)
      from public.levee_inbound_socket c where c.source = p_source order by c.namespace;
  end $$;
-- The job p_job's attempt p_attempted, held for share in this transaction, as the delivery's current job; raises
-- LVJ01 when it isn't the one running.
create or replace function public.levee_inbound_attempt(p_receipt public.levee_inbound, p_jobs regclass, p_job bigint, p_attempted timestamptz)
  returns void language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare v_held boolean;
  begin
    if p_receipt.job_table is distinct from p_jobs or p_receipt.job_id is distinct from p_job then
      raise exception 'Job % isn''t delivery %''s job', p_job, p_receipt.id using errcode = 'LVJ01';
    end if;
    perform public.levee_job_end_hold_of(p_jobs);
    execute format('select true from %s where id = $1 and kind = $2 and state = ''running'' and attempted_at = $3 for share', p_jobs)
      into v_held using p_job, 'levee_inbound', p_attempted;
    if v_held is null then
      raise exception 'Job %''s attempt from % is no longer the one running', p_job, p_attempted using errcode = 'LVJ01';
    end if;
  end $$;
-- A write the delivery's processing sends, held in its own transaction to the job's attempt and to the binding the
-- delivery was accepted under: its subject, and its scope (as its holder, where its root's row was held), a scope of its partition, a partition of its parent, or,
-- bound to the platform, as the system, no tenant's scope and no parent's level until it's handed to a partition,
-- and a scope of that partition after. A platform's write at no tenant's level holds the delivery's row for share
-- until it commits, so no handoff passes it, and leaves its mark, its transaction's own, so none follows it.
create or replace function public.levee_inbound_hold(p_receipt uuid, p_jobs regclass, p_job bigint, p_attempted timestamptz)
  returns void language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound;
  declare v_platform boolean;
  begin
    select * into r from public.levee_inbound i where i.id = p_receipt;
    if not found or r.state <> 'pending' then
      raise exception 'Delivery % isn''t pending', p_receipt using errcode = 'LVJ01';
    end if;
    v_platform := r.bound_scope is null and r.bound_parent is null and r.bound_partition is null;
    if v_platform and public.levee_scope() = '' then
      select * into r from public.levee_inbound i where i.id = p_receipt for share;
    end if;
    perform public.levee_inbound_attempt(r, p_jobs, p_job, p_attempted);
    if r.subject is distinct from current_setting('levee.subject', true)
       or (r.bound_scope is not null and r.bound_scope is distinct from public.levee_scope())
       -- Held, as its holder alone, compared as the holder's policy compares: never a sibling, none, or every holder.
       or (r.bound_holder is not null and (public.levee_holders_any()
           or r.bound_holder is distinct from (nullif(public.levee_holder(), '') collate "C")))
       or (r.bound_parent is not null and r.bound_parent is distinct from public.levee_parent())
       or (r.bound_partition is not null
           and (public.levee_scope() = '' or split_part(public.levee_scope(), ':', 1) <> r.bound_partition))
       or (v_platform and current_setting('levee.system', true) is distinct from 'on')
       or (v_platform and public.levee_scope() = '' and (public.levee_parent() is not null or r.handed_to is not null))
       or (v_platform and public.levee_scope() <> ''
           and (r.handed_to is null or public.levee_platform()
                or split_part(public.levee_scope(), ':', 1) <> r.handed_to)) then
      raise exception 'Delivery %''s write runs outside the binding it was accepted under', p_receipt using errcode = '42501';
    end if;
    if v_platform and public.levee_scope() = '' then
      insert into public.levee_inbound_platform_write (receipt, tx) values (r.id, txid_current()) on conflict do nothing;
    end if;
  end $$;
-- A platform's delivery handed to one partition by its job's running attempt, the first time: answered what's
-- recorded, the partition, or '' where it wrote at the platform's level already. Its row held for update, so a
-- platform write in flight commits first.
create or replace function public.levee_inbound_hand(p_receipt uuid, p_jobs regclass, p_job bigint, p_attempted timestamptz, p_partition text)
  returns text language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound;
  begin
    perform public.levee_inbound_guard();
    if coalesce(p_partition, '') = '' or strpos(p_partition, ':') > 0 then
      raise exception 'A delivery is handed a partition, not %', coalesce(p_partition, 'null') using errcode = '22023';
    end if;
    select * into r from public.levee_inbound i where i.id = p_receipt for update;
    if not found or r.state <> 'pending' then
      raise exception 'Delivery % isn''t pending', p_receipt using errcode = 'LVJ01';
    end if;
    perform public.levee_inbound_attempt(r, p_jobs, p_job, p_attempted);
    if r.bound_scope is not null or r.bound_parent is not null or r.bound_partition is not null then
      raise exception 'Delivery % isn''t the platform''s: only a platform''s delivery is handed a partition', p_receipt using errcode = '42501';
    end if;
    if r.handed_to is not null then
      return r.handed_to;
    end if;
    if exists (select 1 from public.levee_inbound_platform_write w where w.receipt = r.id) then
      return '';
    end if;
    update public.levee_inbound i set handed_to = p_partition where i.id = r.id;
    return p_partition;
  end $$;
-- The delivery its job's attempt processes, as the attempt begins: counted once per attempt, whatever loads it.
create or replace function public.levee_inbound_load(p_jobs regclass, p_job bigint, p_attempted timestamptz)
  returns jsonb language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound;
  begin
    perform public.levee_inbound_guard();
    select * into r from public.levee_inbound i where i.job_table = p_jobs and i.job_id = p_job for update;
    if not found then
      return null;
    end if;
    perform public.levee_inbound_attempt(r, p_jobs, p_job, p_attempted);
    if r.state = 'pending' and r.last_attempted_at is distinct from p_attempted then
      update public.levee_inbound i set attempts = i.attempts + 1, last_attempted_at = p_attempted where i.id = r.id
        returning * into r;
    end if;
    return to_jsonb(r);
  end $$;
-- What a step read and decided on, recorded once: the first recorded is every rerun's.
create or replace function public.levee_inbound_decide(p_receipt uuid, p_step text, p_result text)
  returns text language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_guard();
    insert into public.levee_inbound_decision (receipt, step, result)
      select p_receipt, p_step, p_result where exists (select 1 from public.levee_inbound i where i.id = p_receipt and i.state = 'pending')
      on conflict do nothing;
    return (select d.result from public.levee_inbound_decision d where d.receipt = p_receipt and d.step = p_step);
  end $$;
create or replace function public.levee_inbound_decision(p_receipt uuid, p_step text)
  returns text language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_guard();
    return (select d.result from public.levee_inbound_decision d where d.receipt = p_receipt and d.step = p_step);
  end $$;
-- How the delivery ended, by the attempt still running, under its lock: processed drops its payload and what it
-- decided; any other end keeps them until the replay window passes.
create or replace function public.levee_inbound_settle(p_jobs regclass, p_job bigint, p_attempted timestamptz, p_state text, p_code text,
  p_reason text) returns void language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound;
  begin
    perform public.levee_inbound_guard();
    if p_state not in ('processed', 'failed', 'refused', 'rejected') then
      raise exception 'A delivery doesn''t end %', p_state;
    end if;
    select * into r from public.levee_inbound i where i.job_table = p_jobs and i.job_id = p_job for update;
    if not found or r.state <> 'pending' then
      raise exception 'Job %''s delivery isn''t pending', p_job using errcode = 'LVJ01';
    end if;
    perform public.levee_inbound_attempt(r, p_jobs, p_job, p_attempted);
    update public.levee_inbound i set state = p_state, code = p_code, reason = p_reason, settled_at = clock_timestamp(),
        payload = case when p_state = 'processed' then null else i.payload end
      where i.id = r.id;
    if p_state = 'processed' then
      delete from public.levee_inbound_decision d where d.receipt = r.id;
    end if;
  end $$;
-- Pending deliveries no run of their job will process: its row gone, or final. Levee's own, as the platform.
drop function if exists public.levee_inbound_stranded(regclass);
create or replace function public.levee_inbound_stranded(p_jobs regclass, p_source text) returns setof uuid
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_guard();
    if not public.levee_platform() then
      raise exception 'A vendor''s stranded deliveries are read by Levee alone' using errcode = '42501';
    end if;
    perform public.levee_job_end_hold_of(p_jobs);
    return query execute format('select i.id from public.levee_inbound i where i.state = ''pending'' and i.job_table = $1 and i.source = $2 '
      || 'and not exists (select 1 from %s j where j.id = i.job_id and j.state::text not in (''completed'', ''cancelled'', ''discarded'')) '
      || 'order by i.received_at, i.id', p_jobs) using p_jobs, p_source;
  end $$;
-- A stranded delivery given a job again while it has attempts left, its count carried; failed once they're spent.
create or replace function public.levee_inbound_requeue(p_receipt uuid, p_jobs regclass, p_queue text) returns text
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound;
  declare v_live boolean;
  begin
    perform public.levee_inbound_guard();
    if not public.levee_platform() then
      raise exception 'A vendor''s deliveries are requeued by Levee alone' using errcode = '42501';
    end if;
    select * into r from public.levee_inbound i where i.id = p_receipt and i.state = 'pending' for update;
    if not found then
      return 'settled';
    end if;
    perform public.levee_job_end_hold_of(p_jobs);
    execute format('select true from %s j where j.id = $1 and j.state::text not in (''completed'', ''cancelled'', ''discarded'')', p_jobs)
      into v_live using r.job_id;
    if r.job_table = p_jobs and v_live then
      return 'live';
    end if;
    if r.attempts >= r.max_attempts then
      update public.levee_inbound i set state = 'failed', code = 'inbound.attempts_spent', settled_at = clock_timestamp() where i.id = r.id;
      return 'failed';
    end if;
    perform public.levee_inbound_enqueue(p_jobs, r.id, p_queue, r.max_attempts - r.attempts);
    return 'requeued';
  end $$;
-- A source's settled deliveries swept: a failed one's payload and decisions once its replay window passes, every
-- settled one's row once its retention passes, and the keys its writes were kept under once nothing replays them.
create or replace function public.levee_inbound_sweep(p_source text, p_retain interval, p_replay interval) returns void
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_guard();
    if not public.levee_platform() then
      raise exception 'A vendor''s deliveries are swept by Levee alone' using errcode = '42501';
    end if;
    update public.levee_inbound i set payload = null
      where i.source = p_source and i.state <> 'pending' and i.payload is not null and i.settled_at <= clock_timestamp() - p_replay;
    delete from public.levee_inbound_decision d using public.levee_inbound i
      where d.receipt = i.id and i.source = p_source and i.state <> 'pending' and i.payload is null;
    delete from public.levee_idempotency k using public.levee_inbound i
      where i.source = p_source and i.state <> 'pending' and i.payload is null
        and starts_with(k.key, 'inbound' || chr(31) || i.id::text || chr(31));
    delete from public.levee_inbound i
      where i.source = p_source and i.state <> 'pending' and i.payload is null and i.last_received_at <= clock_timestamp() - p_retain;
  end $$;
-- Whether the transaction holds a delivery's holder: none bound, or exactly its, or every holder's.
create or replace function public.levee_inbound_holds(r public.levee_inbound) returns boolean
  language sql stable security definer set search_path = public, pg_temp
  as $$ select r.bound_holder is null or public.levee_holders_any()
           or r.bound_holder = (nullif(public.levee_holder(), '') collate "C") $$;
-- Whether the transaction may see a delivery: the platform; the delivery's scope, or a scope of its partition; or, at
-- its parent's level, its parent's. A held one only by its holder, or reaching every holder, as a held row is seen.
create or replace function public.levee_inbound_visible(r public.levee_inbound) returns boolean
  language sql stable security definer set search_path = public, pg_temp
  as $$ select (public.levee_platform()
           or (r.bound_scope is not null and r.bound_scope = public.levee_scope())
           or (r.bound_partition is not null and public.levee_scope() <> ''
               and r.bound_partition = split_part(public.levee_scope(), ':', 1))
           or (r.bound_parent is not null and public.levee_parent_level() and r.bound_parent = public.levee_parent()))
         and public.levee_inbound_holds(r) $$;
-- A source's deliveries the transaction may see, received since p_since, oldest first; never a payload.
create or replace function public.levee_inbound_list(p_source text, p_since timestamptz, p_take integer) returns setof jsonb
  language sql stable security definer set search_path = public, pg_temp
  as $$ select to_jsonb(r) - 'payload' || jsonb_build_object('replayable', r.state not in ('pending', 'processed') and r.payload is not null)
        from public.levee_inbound r
        where r.source = p_source and r.last_received_at >= p_since and public.levee_inbound_visible(r)
        order by r.received_at, r.id
        limit greatest(p_take, 0) $$;
-- A delivery processed again, once its caller has found it theirs to replay: a new budget of attempts, its binding,
-- what it decided and where it was handed kept, so it resumes where it was. The owner's alone, behind each entry point.
create or replace function public.levee_inbound_replay_of(p_receipt uuid, p_jobs regclass, p_queue text, p_max_attempts integer) returns void
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  begin
    update public.levee_inbound i set state = 'pending', attempts = 0, code = null, reason = null, settled_at = null, last_attempted_at = null
      where i.id = p_receipt;
    perform public.levee_inbound_enqueue(p_jobs, p_receipt, p_queue, p_max_attempts);
  end $$;
-- A delivery that didn't process, processed again: a new budget of attempts, what its writes committed and what it
-- decided kept, so it resumes where it was. Only in its own scope or a scope of its partition, or by the platform (a
-- parent's delivery, since a parent's level writes nothing), and a held one by its holder; its queue the source's, from p_queues.
create or replace function public.levee_inbound_replay(p_receipt uuid, p_jobs regclass, p_queues jsonb) returns text
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound;
  begin
    -- Held to the caller before anything is locked: another scope's delivery is neither seen nor held up.
    select * into r from public.levee_inbound i
      where i.id = p_receipt and (public.levee_platform() or (i.bound_scope is not null and i.bound_scope = public.levee_scope())
        or (i.bound_partition is not null and public.levee_scope() <> ''
            and i.bound_partition = split_part(public.levee_scope(), ':', 1)))
        and public.levee_inbound_holds(i)
      for update;
    if not found then
      return 'not_found';
    end if;
    if r.state = 'pending' then
      return 'unfinished';
    end if;
    if r.state = 'processed' then
      return 'processed';
    end if;
    if r.payload is null then
      return 'expired';
    end if;
    perform public.levee_inbound_replay_of(r.id, p_jobs, coalesce(p_queues ->> r.source, 'default'), r.max_attempts);
    return 'replayed';
  end $$;
revoke all on function public.levee_inbound_guard() from public;
revoke all on function public.levee_inbound_replay_of(uuid, regclass, text, integer) from public;
revoke all on function public.levee_inbound_enqueue(regclass, uuid, text, integer) from public;
revoke all on function public.levee_inbound_attempt(public.levee_inbound, regclass, bigint, timestamptz) from public;
revoke all on function public.levee_inbound_visible(public.levee_inbound) from public;
revoke all on function public.levee_inbound_holds(public.levee_inbound) from public;
revoke all on function public.levee_inbound_keep(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer, text, text) from public;
revoke all on function public.levee_inbound_poll_held(text, text, text, uuid, text) from public;
revoke all on function public.levee_inbound_poll_bound(text) from public;
revoke all on function public.levee_inbound_poll_bound_holds(jsonb, jsonb) from public;
revoke all on function public.levee_inbound_poll_bound_continues(jsonb, jsonb) from public;
revoke all on function public.levee_inbound_poll_swept(regclass, text, text, text[], text[], text[], text[], text[], text[], text[], interval) from public;
revoke all on function public.levee_inbound_poll_guard() from public;
revoke all on function public.levee_inbound_socket_guard() from public;
revoke all on function public.levee_inbound_socket_held(text, text, uuid) from public;
revoke all on function public.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer, text) from public;
revoke all on function public.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer) from public;
revoke all on function public.levee_inbound_hold(uuid, regclass, bigint, timestamptz) from public;
revoke all on function public.levee_inbound_load(regclass, bigint, timestamptz) from public;
revoke all on function public.levee_inbound_decide(uuid, text, text) from public;
revoke all on function public.levee_inbound_decision(uuid, text) from public;
revoke all on function public.levee_inbound_hand(uuid, regclass, bigint, timestamptz, text) from public;
revoke all on function public.levee_inbound_settle(regclass, bigint, timestamptz, text, text, text) from public;
revoke all on function public.levee_inbound_stranded(regclass, text) from public;
revoke all on function public.levee_inbound_requeue(uuid, regclass, text) from public;
revoke all on function public.levee_inbound_sweep(text, interval, interval) from public;
revoke all on function public.levee_inbound_list(text, timestamptz, integer) from public;
revoke all on function public.levee_inbound_replay(uuid, regclass, jsonb) from public;
revoke all on function public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], text[], text[], text[], text[], text[], text[], text[], interval) from public;
revoke all on function public.levee_inbound_poll_claim(text, text, text, text, interval, text) from public;
revoke all on function public.levee_inbound_poll_accept(regclass, text, text, text, uuid, text, text, interval, jsonb, text, text, text, text, text, text, integer, text, text) from public;
revoke all on function public.levee_inbound_poll_refused(text, text, text, uuid, text, interval, text) from public;
revoke all on function public.levee_inbound_poll_accept(regclass, text, text, text, uuid, text, text, interval, jsonb, text, text, text, text, text, text, integer, text) from public;
revoke all on function public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], text[], text[], text[], interval) from public;
revoke all on function public.levee_inbound_poll_cursors(text) from public;
revoke all on function public.levee_inbound_poll_claim(text, text, text, text, interval) from public;
revoke all on function public.levee_inbound_poll_accept(regclass, text, text, text, uuid, text, text, interval, jsonb, text, text, text, text, text, text, integer) from public;
revoke all on function public.levee_inbound_poll_refused(text, text, text, uuid, text, interval) from public;
revoke all on function public.levee_inbound_poll_release(text, text, text, uuid) from public;
revoke all on function public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], interval) from public;
revoke all on function public.levee_inbound_poll_claim(text, text, text, interval) from public;
revoke all on function public.levee_inbound_poll_accept(regclass, text, text, uuid, text, text, jsonb, text, text, text, text, text, text, integer) from public;
revoke all on function public.levee_inbound_poll_refused(text, text, uuid, text, interval) from public;
revoke all on function public.levee_inbound_poll_release(text, text, uuid) from public;
revoke all on function public.levee_inbound_socket_accept(regclass, text, text, uuid, text, text, uuid, text, text, text, text, text, text, text, text, integer, text) from public;
revoke all on function public.levee_inbound_socket_take(text, text, text, uuid, interval, interval) from public;
revoke all on function public.levee_inbound_socket_renew(text, text, uuid, interval) from public;
revoke all on function public.levee_inbound_socket_accept(regclass, text, text, uuid, text, text, uuid, text, text, text, text, text, text, text, text, integer) from public;
revoke all on function public.levee_inbound_socket_release(text, text, uuid) from public;
revoke all on function public.levee_inbound_socket_holders(text) from public;
revoke all on function public.levee_inbound_socket_fence(text, text, uuid) from public;
revoke all on function public.levee_inbound_socket_due(regclass, text, text, text[], text[], text[], text[], interval, interval) from public;
do $levee$
begin
  if to_regprocedure('public.levee_runtime()') is not null then
    execute format('grant execute on function public.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer, text), public.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer), public.levee_inbound_hold(uuid, regclass, bigint, timestamptz), public.levee_inbound_load(regclass, bigint, timestamptz), public.levee_inbound_decide(uuid, text, text), public.levee_inbound_decision(uuid, text), public.levee_inbound_hand(uuid, regclass, bigint, timestamptz, text), public.levee_inbound_settle(regclass, bigint, timestamptz, text, text, text), public.levee_inbound_stranded(regclass, text), public.levee_inbound_requeue(uuid, regclass, text), public.levee_inbound_sweep(text, interval, interval), public.levee_inbound_list(text, timestamptz, integer), public.levee_inbound_replay(uuid, regclass, jsonb), public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], text[], text[], text[], text[], text[], text[], text[], interval), public.levee_inbound_poll_claim(text, text, text, text, interval, text), public.levee_inbound_poll_accept(regclass, text, text, text, uuid, text, text, interval, jsonb, text, text, text, text, text, text, integer, text, text), public.levee_inbound_poll_refused(text, text, text, uuid, text, interval, text), public.levee_inbound_poll_accept(regclass, text, text, text, uuid, text, text, interval, jsonb, text, text, text, text, text, text, integer, text), public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], text[], text[], text[], interval), public.levee_inbound_poll_cursors(text), public.levee_inbound_poll_claim(text, text, text, text, interval), public.levee_inbound_poll_accept(regclass, text, text, text, uuid, text, text, interval, jsonb, text, text, text, text, text, text, integer), public.levee_inbound_poll_refused(text, text, text, uuid, text, interval), public.levee_inbound_poll_release(text, text, text, uuid), public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], interval), public.levee_inbound_poll_claim(text, text, text, interval), public.levee_inbound_poll_accept(regclass, text, text, uuid, text, text, jsonb, text, text, text, text, text, text, integer), public.levee_inbound_poll_refused(text, text, uuid, text, interval), public.levee_inbound_poll_release(text, text, uuid), public.levee_inbound_socket_accept(regclass, text, text, uuid, text, text, uuid, text, text, text, text, text, text, text, text, integer, text), public.levee_inbound_socket_take(text, text, text, uuid, interval, interval), public.levee_inbound_socket_renew(text, text, uuid, interval), public.levee_inbound_socket_accept(regclass, text, text, uuid, text, text, uuid, text, text, text, text, text, text, text, text, integer), public.levee_inbound_socket_release(text, text, uuid), public.levee_inbound_socket_holders(text), public.levee_inbound_socket_fence(text, text, uuid), public.levee_inbound_socket_due(regclass, text, text, text[], text[], text[], text[], interval, interval) to %I', public.levee_runtime());
  end if;
end $levee$;
create or replace function public.levee_inbound_admin_guard() returns void
  language plpgsql stable set search_path = public, pg_temp
  as $$
  begin
    if coalesce(current_setting('levee.admin', true), '') <> 'levee' or not coalesce(public.levee_platform(), false) then
      raise exception 'Every delivery is administered by Levee''s staff operations alone' using errcode = '42501';
    end if;
  end $$;
-- Replayable: settled other than processed, its payload kept, its source still configured and within its window
-- (p_windows, each source's in seconds), whether or not the sweep has come by yet.
create or replace function public.levee_inbound_admin_replayable(r public.levee_inbound, p_windows jsonb) returns boolean
  language sql stable set search_path = public, pg_temp
  as $$ select r.state not in ('pending', 'processed') and r.payload is not null and coalesce(p_windows ? r.source, false)
           and (r.settled_at is null
             or r.settled_at + make_interval(secs => (p_windows ->> r.source)::double precision) > clock_timestamp()) $$;
-- Newest first, a page at a time below (p_before_at, p_before_id); every scope's, parent's, partition's and holder's.
create or replace function public.levee_inbound_admin_list(p_source text, p_scope text, p_state text, p_before_at timestamptz,
  p_before_id uuid, p_take integer, p_windows jsonb) returns setof jsonb
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_inbound_admin_guard();
    return query select jsonb_build_object('id', r.id, 'source', r.source, 'connection', r.connection, 'key_kind', r.key_kind,
        'state', r.state, 'code', r.code, 'attempts', r.attempts, 'max_attempts', r.max_attempts, 'via', r.via,
        'received_at', r.received_at, 'last_received_at', r.last_received_at, 'settled_at', r.settled_at,
        'reopened', r.reopened, 'scope', r.bound_scope, 'parent', r.bound_parent,
        'partition', r.bound_partition, 'holder', r.bound_holder, 'handed_to', r.handed_to,
        'replayable', public.levee_inbound_admin_replayable(r, p_windows))
      from public.levee_inbound r
      where (p_source is null or r.source = p_source) and (p_scope is null or r.bound_scope = p_scope)
        and (p_state is null or r.state = p_state)
        and (p_before_at is null or (r.received_at, r.id) < (p_before_at, p_before_id))
      order by r.received_at desc, r.id desc
      limit least(greatest(p_take, 0), 100);
  end $$;
-- One delivery, named with its source, processed again under the binding it was accepted with, whoever's it is.
create or replace function public.levee_inbound_admin_replay(p_receipt uuid, p_source text, p_windows jsonb, p_jobs regclass, p_queues jsonb)
  returns text
  language plpgsql security definer set search_path = public, pg_temp
  as $$
  declare r public.levee_inbound;
  begin
    perform public.levee_inbound_admin_guard();
    select * into r from public.levee_inbound i where i.id = p_receipt and i.source = p_source for update;
    if not found then
      return 'not_found';
    end if;
    if r.state = 'pending' then
      return 'unfinished';
    end if;
    if r.state = 'processed' then
      return 'processed';
    end if;
    if not coalesce(p_windows ? r.source, false) or not coalesce(p_queues ? r.source, false) then
      return 'unknown_source';
    end if;
    if not public.levee_inbound_admin_replayable(r, p_windows) then
      return 'expired';
    end if;
    if p_jobs is null then
      return 'no_queue';
    end if;
    perform public.levee_inbound_replay_of(r.id, p_jobs, p_queues ->> r.source, r.max_attempts);
    return 'replayed';
  end $$;
revoke all on function public.levee_inbound_admin_guard() from public;
revoke all on function public.levee_inbound_admin_replayable(public.levee_inbound, jsonb) from public;
create table if not exists public.levee_invitation (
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
  constraint levee_invitation_roles check ((cardinality(declared_roles) > 0 or cardinality(tenant_roles) > 0) and array_position(declared_roles, null) is null and array_position(declared_roles, '') is null and array_position(tenant_roles, null) is null)
);
alter table public.levee_invitation add column if not exists tenant_roles uuid[] not null default '{}';
do $levee$
begin
  if exists (select 1 from pg_catalog.pg_attribute a where a.attrelid = to_regclass('public.levee_invitation') and a.attname = 'role' and not a.attisdropped) then
    alter table public.levee_invitation add column declared_roles text[];
    update public.levee_invitation set declared_roles = array[role];
    alter table public.levee_invitation alter column declared_roles set not null;
    alter table public.levee_invitation drop column role;
    alter table public.levee_invitation add constraint levee_invitation_roles check ((cardinality(declared_roles) > 0 or cardinality(tenant_roles) > 0) and array_position(declared_roles, null) is null and array_position(declared_roles, '') is null and array_position(tenant_roles, null) is null);
  end if;
end $levee$;
-- Version 6's shapes, a set of roles where one was: each dropped while it's still the one before.
do $levee$
begin
  if pg_get_function_result(to_regprocedure('public.levee_invitation_accept(text[], text[], text)')) = 'TABLE(o_role text, o_joined boolean)' then
    execute 'drop function public.levee_invitation_accept(text[], text[], text)';
  end if;
end $levee$;
do $levee$
begin
  if pg_get_function_result(to_regprocedure('public.levee_invitation_list()')) = 'TABLE(id uuid, address text, role text, invited_by text, invited_at timestamp with time zone, expires_at timestamp with time zone, state text, ended_at timestamp with time zone)' then
    execute 'drop function public.levee_invitation_list()';
  end if;
end $levee$;
do $levee$
begin
  if pg_get_function_result(to_regprocedure('public.levee_invitation_mine(text[])')) = 'TABLE(id uuid, partition text, role text, expires_at timestamp with time zone)' then
    execute 'drop function public.levee_invitation_mine(text[])';
  end if;
end $levee$;
drop function if exists public.levee_invitation_invite(uuid, text, text, text, timestamptz);
create unique index if not exists levee_invitation_pending on public.levee_invitation (partition, canonical) where state = 'pending';
create index if not exists levee_invitation_canonical on public.levee_invitation (canonical) where state = 'pending';
create index if not exists levee_invitation_ended on public.levee_invitation ((coalesce(ended_at, expires_at)));
revoke all on table public.levee_invitation from public;
-- The caller a member of the transaction's partition by every pending invitation to one of p_addresses (canonical), after
-- the partition's turn: the declared roles (of p_declared) and the tenant's roles they name together, refused where none
-- does, where one names a tenant's role that grants here no longer (its partition left that parent), and where it would
-- leave the partition with no p_top. The invitations are claimed once, so the ones granted are the ones accepted: one
-- committed after the claim stays pending, and a refusal leaves each pending. A member already (pinned, or made one
-- while it waited) keeps their roles, and the invitations to them are accepted.
create or replace function public.levee_invitation_accept(p_addresses text[], p_declared text[], p_top text)
  returns table (o_roles text[], o_joined boolean) language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text := public.levee_membership_joining('invited');
  declare v_subject text := current_setting('levee.subject', true);
  -- Pinned by their own row: roles their parent's membership alone gives hold no row of the partition's.
  declare v_pinned boolean := coalesce(current_setting('levee.member', true), '') = '=' || v_partition
    and coalesce(current_setting('levee.member_inherited', true), '') <> 'on';
  declare v_at timestamptz;
  declare v_roles text[];
  declare v_tenant uuid[];
  declare v_claimed uuid[];
  begin
    if coalesce(p_top, '') = '' or p_declared is null then
      raise exception 'A partition is joined holding declared roles' using errcode = '22023';
    end if;
    -- A member pinned as the unit of work opened holds their row for share: taking the turn after it could wait on a
    -- revoke that holds the turn and waits for that row.
    if not v_pinned then
      perform public.levee_membership_turn(v_partition);
    end if;
    select m.declared_roles into v_roles from public.levee_membership m where m.partition = v_partition and m.subject = v_subject for share;
    -- Expiry read by the clock once the turn and each row's lock are had: one that lapsed while this waited stays pending.
    select coalesce(array_agg(c.id), '{}') into v_claimed from (
      select i.id from public.levee_invitation i
        where i.partition = v_partition and i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending' and i.expires_at > clock_timestamp()
        for update) c;
    v_at := clock_timestamp();
    v_tenant := array(select distinct t from public.levee_invitation i cross join lateral unnest(i.tenant_roles) t where i.id = any (v_claimed) order by t);
    if not public.levee_tenant_roles_hold(v_partition, null, v_tenant) then
      raise exception 'An invitation to the partition % names a role that grants there no longer', v_partition using errcode = 'LV011';
    end if;
    if v_roles is null then
      v_roles := array(select distinct r from public.levee_invitation i cross join lateral unnest(i.declared_roles) r
        where i.id = any (v_claimed) and r = any (p_declared) order by r);
      if cardinality(v_roles) + cardinality(v_tenant) = 0 then
        raise exception 'No invitation to the partition % names the caller', v_partition using errcode = 'LV003';
      end if;
      insert into public.levee_membership (partition, subject, declared_roles, tenant_roles) values (v_partition, v_subject, v_roles, v_tenant);
      if not public.levee_membership_top_held(v_partition, p_top) then
        raise exception 'The partition would have no %', p_top using errcode = 'LV001';
      end if;
      o_joined := true;
    else
      o_joined := false;
    end if;
    update public.levee_invitation i set state = 'accepted', ended_at = v_at, ended_by = v_subject where i.id = any (v_claimed);
    perform set_config('levee.member', '=' || v_partition, true);
    return query select v_roles, o_joined;
  end $$;
-- The address the joining partition's pending invitation p_id is to, where it's none of p_addresses (the person's
-- verified ones, canonical): an accepting write that named it is told it's another account's. Null for any other.
create or replace function public.levee_invitation_addressed(p_id uuid, p_addresses text[]) returns text language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text := public.levee_membership_joining('invited');
  begin
    return (select i.address from public.levee_invitation i
      where i.id = p_id and i.partition = v_partition and i.state = 'pending' and i.expires_at > clock_timestamp()
        and not (i.canonical = any (coalesce(p_addresses, '{}'))));
  end $$;
-- Who may change a partition's invitations: a write in that partition, never the platform's across every scope.
create or replace function public.levee_invitation_partition(p_write boolean) returns text language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    if public.levee_platform() or public.levee_scope() = '' then
      raise exception 'An invitation is a partition''s' using errcode = '42501';
    end if;
    if p_write and current_setting('transaction_read_only') = 'on' then
      raise exception 'An invitation is changed in a write' using errcode = '25006';
    end if;
    return split_part(public.levee_scope(), ':', 1);
  end $$;
-- The pending invitation to p_canonical in the transaction's partition, if there's one, its address's turn held until
-- the transaction ends: so the id a delivery is made with is the one the invitation keeps.
create or replace function public.levee_invitation_slot(p_canonical text) returns uuid language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text := public.levee_invitation_partition(true);
  declare v_id uuid;
  begin
    perform pg_advisory_xact_lock(hashtextextended('levee_invitation:' || v_partition || ':' || coalesce(p_canonical, ''), 0));
    -- Held until the transaction ends, so no accept, revoke or decline ends it before it's refreshed.
    select i.id into v_id from public.levee_invitation i where i.partition = v_partition and i.canonical = p_canonical and i.state = 'pending'
      for update;
    return v_id;
  end $$;
-- p_address invited to the transaction's partition holding p_roles and p_tenant (each a role granting there, held from
-- change until this commits), the pending invitation to it refreshed if there's one, by the transaction's subject; and
-- a few invitations long ended, anyone's, removed.
create or replace function public.levee_invitation_invite(p_id uuid, p_address text, p_canonical text, p_roles text[], p_tenant uuid[], p_expires timestamptz)
  returns table (o_id uuid, o_invited_at timestamptz) language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text := public.levee_invitation_partition(true);
  declare v_subject text := coalesce(current_setting('levee.subject', true), '');
  declare v_roles text[] := public.levee_roles(p_roles, p_tenant);
  declare v_tenant uuid[] := public.levee_tenant_ids(p_tenant);
  begin
    if v_subject = '' or coalesce(p_canonical, '') = '' or p_expires is null then
      raise exception 'An invitation names its caller, an address, its roles and its expiry' using errcode = '22023';
    end if;
    if not public.levee_tenant_roles_hold(v_partition, null, v_tenant) then
      raise exception 'A role invited to % isn''t one defined there or at its parent', v_partition using errcode = 'LV011';
    end if;
    delete from public.levee_invitation i where i.ctid = any (array(
      select o.ctid from public.levee_invitation o
      where coalesce(o.ended_at, o.expires_at) < now() - interval '30 days' limit 100 for update skip locked));
    return query
      with invited as (
        insert into public.levee_invitation as i (id, partition, address, canonical, declared_roles, tenant_roles, invited_by, expires_at)
          values (p_id, v_partition, p_address, p_canonical, v_roles, v_tenant, v_subject, p_expires)
          on conflict (partition, canonical) where state = 'pending' do update
            set address = excluded.address, declared_roles = excluded.declared_roles, tenant_roles = excluded.tenant_roles, invited_by = excluded.invited_by, invited_at = now(),
              expires_at = excluded.expires_at
          returning i.id, i.invited_at)
      select invited.id, invited.invited_at from invited;
  end $$;
-- A pending invitation of the transaction's partition revoked: false when it has none by that id.
create or replace function public.levee_invitation_revoke(p_id uuid) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text := public.levee_invitation_partition(true);
  begin
    update public.levee_invitation i set state = 'revoked', ended_at = now(), ended_by = coalesce(current_setting('levee.subject', true), '')
      where i.id = p_id and i.partition = v_partition and i.state = 'pending';
    return found;
  end $$;
-- The transaction's partition's invitations, one past its expiry as expired.
create or replace function public.levee_invitation_list()
  returns table (id uuid, address text, declared_roles text[], tenant_roles uuid[], invited_by text, invited_at timestamptz, expires_at timestamptz, state text, ended_at timestamptz)
  language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  declare v_partition text := public.levee_invitation_partition(false);
  begin
    return query select i.id, i.address, i.declared_roles, i.tenant_roles, i.invited_by, i.invited_at, i.expires_at,
        case when i.state = 'pending' and i.expires_at <= now() then 'expired' else i.state end, i.ended_at
      from public.levee_invitation i where i.partition = v_partition
      order by i.invited_at desc, i.id;
  end $$;
-- Whether the transaction is a person's own, in no partition: where they read and decline invitations to them.
create or replace function public.levee_invitation_own(p_write boolean) returns void language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    if coalesce(current_setting('levee.membered', true), '') <> 'on' or coalesce(current_setting('levee.scope', true), '') <> ''
      or public.levee_platform() or coalesce(current_setting('levee.subject', true), '') = ''
      or coalesce(current_setting('levee.parent_member', true), '') <> '' then
      raise exception 'A person''s own invitations are theirs to read and decline' using errcode = '42501';
    end if;
    if p_write and current_setting('transaction_read_only') = 'on' then
      raise exception 'An invitation is declined in a write' using errcode = '25006';
    end if;
  end $$;
-- The pending invitations to p_addresses (the calling person's verified ones, canonical), across every partition.
create or replace function public.levee_invitation_mine(p_addresses text[])
  returns table (id uuid, partition text, declared_roles text[], tenant_roles uuid[], expires_at timestamptz) language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_invitation_own(false);
    return query select i.id, i.partition, i.declared_roles, i.tenant_roles, i.expires_at from public.levee_invitation i
      where i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending' and i.expires_at > now()
      order by i.invited_at desc, i.id;
  end $$;
-- A pending invitation to one of p_addresses declined by the calling person: false when none of theirs is by that id.
create or replace function public.levee_invitation_decline(p_id uuid, p_addresses text[]) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_invitation_own(true);
    update public.levee_invitation i set state = 'declined', ended_at = now(), ended_by = current_setting('levee.subject', true)
      where i.id = p_id and i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending' and i.expires_at > now();
    return found;
  end $$;
-- Invitations long ended or expired, removed a batch at a time: the jobs' sweep's, and each invitation's.
create or replace function public.levee_invitation_sweep() returns integer language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_removed integer;
  declare v_parents integer;
  begin
    delete from public.levee_invitation i where i.ctid = any (array(
      select o.ctid from public.levee_invitation o
      where coalesce(o.ended_at, o.expires_at) < now() - interval '30 days' limit 1000 for update skip locked));
    get diagnostics v_removed = row_count;
    if to_regclass('public.levee_parent_invitation') is not null then
      delete from public.levee_parent_invitation i where i.ctid = any (array(
        select o.ctid from public.levee_parent_invitation o
        where coalesce(o.ended_at, o.expires_at) < now() - interval '30 days' limit 1000 for update skip locked));
      get diagnostics v_parents = row_count;
      v_removed := v_removed + v_parents;
    end if;
    return v_removed;
  end $$;
revoke all on function public.levee_invitation_accept(text[], text[], text) from public;
revoke all on function public.levee_invitation_addressed(uuid, text[]) from public;
revoke all on function public.levee_invitation_partition(boolean) from public;
revoke all on function public.levee_invitation_slot(text) from public;
revoke all on function public.levee_invitation_invite(uuid, text, text, text[], uuid[], timestamptz) from public;
revoke all on function public.levee_invitation_revoke(uuid) from public;
revoke all on function public.levee_invitation_list() from public;
revoke all on function public.levee_invitation_own(boolean) from public;
revoke all on function public.levee_invitation_mine(text[]) from public;
revoke all on function public.levee_invitation_decline(uuid, text[]) from public;
revoke all on function public.levee_invitation_sweep() from public;
create table if not exists public.levee_parent_invitation (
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
  constraint levee_parent_invitation_roles check ((cardinality(declared_roles) > 0 or cardinality(tenant_roles) > 0) and array_position(declared_roles, null) is null and array_position(declared_roles, '') is null and array_position(tenant_roles, null) is null)
);
alter table public.levee_parent_invitation add column if not exists tenant_roles uuid[] not null default '{}';
do $levee$
begin
  if exists (select 1 from pg_catalog.pg_attribute a where a.attrelid = to_regclass('public.levee_parent_invitation') and a.attname = 'role' and not a.attisdropped) then
    alter table public.levee_parent_invitation add column declared_roles text[];
    update public.levee_parent_invitation set declared_roles = array[role];
    alter table public.levee_parent_invitation alter column declared_roles set not null;
    alter table public.levee_parent_invitation drop column role;
    alter table public.levee_parent_invitation add constraint levee_parent_invitation_roles check ((cardinality(declared_roles) > 0 or cardinality(tenant_roles) > 0) and array_position(declared_roles, null) is null and array_position(declared_roles, '') is null and array_position(tenant_roles, null) is null);
  end if;
end $levee$;
-- Version 6's shapes, a set of roles where one was: each dropped while it's still the one before.
do $levee$
begin
  if pg_get_function_result(to_regprocedure('public.levee_parent_invitation_accept(text, text[], text[], text)')) = 'TABLE(o_role text, o_joined boolean)' then
    execute 'drop function public.levee_parent_invitation_accept(text, text[], text[], text)';
  end if;
end $levee$;
do $levee$
begin
  if pg_get_function_result(to_regprocedure('public.levee_parent_invitations_of(text)')) = 'TABLE(id uuid, address text, role text, invited_by text, invited_at timestamp with time zone, expires_at timestamp with time zone, state text, ended_at timestamp with time zone)' then
    execute 'drop function public.levee_parent_invitations_of(text)';
  end if;
end $levee$;
do $levee$
begin
  if pg_get_function_result(to_regprocedure('public.levee_parent_invitation_list()')) = 'TABLE(id uuid, address text, role text, invited_by text, invited_at timestamp with time zone, expires_at timestamp with time zone, state text, ended_at timestamp with time zone)' then
    execute 'drop function public.levee_parent_invitation_list()';
  end if;
end $levee$;
do $levee$
begin
  if pg_get_function_result(to_regprocedure('public.levee_parent_invitation_admin_list(text)')) = 'TABLE(id uuid, address text, role text, invited_by text, invited_at timestamp with time zone, expires_at timestamp with time zone, state text, ended_at timestamp with time zone)' then
    execute 'drop function public.levee_parent_invitation_admin_list(text)';
  end if;
end $levee$;
do $levee$
begin
  if pg_get_function_result(to_regprocedure('public.levee_parent_invitation_mine(text[])')) = 'TABLE(id uuid, parent text, role text, expires_at timestamp with time zone)' then
    execute 'drop function public.levee_parent_invitation_mine(text[])';
  end if;
end $levee$;
drop function if exists public.levee_parent_invitation_put(text, uuid, text, text, text, timestamptz);
drop function if exists public.levee_parent_invitation_invite(uuid, text, text, text, timestamptz);
drop function if exists public.levee_parent_invitation_admin_invite(text, uuid, text, text, text, timestamptz);
create unique index if not exists levee_parent_invitation_pending on public.levee_parent_invitation (parent, canonical) where state = 'pending';
create index if not exists levee_parent_invitation_canonical on public.levee_parent_invitation (canonical) where state = 'pending';
create index if not exists levee_parent_invitation_ended on public.levee_parent_invitation ((coalesce(ended_at, expires_at)));
revoke all on table public.levee_parent_invitation from public;
-- The pending invitation to p_canonical at p_parent, its address's turn held until the transaction ends.
create or replace function public.levee_parent_invitation_pending(p_parent text, p_canonical text) returns uuid language plpgsql volatile
  set search_path = public, pg_temp
  as $$
  declare v_id uuid;
  begin
    perform pg_advisory_xact_lock(hashtextextended('levee_parent_invitation:' || p_parent || ':' || coalesce(p_canonical, ''), 0));
    select i.id into v_id from public.levee_parent_invitation i where i.parent = p_parent and i.canonical = p_canonical and i.state = 'pending'
      for update;
    return v_id;
  end $$;
create or replace function public.levee_parent_invitation_put(p_parent text, p_id uuid, p_address text, p_canonical text, p_roles text[], p_tenant uuid[], p_expires timestamptz)
  returns table (o_id uuid, o_invited_at timestamptz) language plpgsql volatile
  set search_path = public, pg_temp
  as $$
  declare v_subject text := coalesce(current_setting('levee.subject', true), '');
  declare v_roles text[] := public.levee_roles(p_roles, p_tenant);
  declare v_tenant uuid[] := public.levee_tenant_ids(p_tenant);
  begin
    if v_subject = '' or coalesce(p_canonical, '') = '' or p_expires is null then
      raise exception 'An invitation names its caller, an address, its roles and its expiry' using errcode = '22023';
    end if;
    if not public.levee_tenant_roles_hold(null, p_parent, v_tenant) then
      raise exception 'A role invited to % isn''t one it defined', p_parent using errcode = 'LV011';
    end if;
    return query
      with invited as (
        insert into public.levee_parent_invitation as i (id, parent, address, canonical, declared_roles, tenant_roles, invited_by, expires_at)
          values (p_id, p_parent, p_address, p_canonical, v_roles, v_tenant, v_subject, p_expires)
          on conflict (parent, canonical) where state = 'pending' do update
            set address = excluded.address, declared_roles = excluded.declared_roles, tenant_roles = excluded.tenant_roles, invited_by = excluded.invited_by, invited_at = now(),
              expires_at = excluded.expires_at
          returning i.id, i.invited_at)
      select invited.id, invited.invited_at from invited;
  end $$;
create or replace function public.levee_parent_invitation_end(p_parent text, p_id uuid) returns boolean language plpgsql volatile
  set search_path = public, pg_temp
  as $$
  begin
    update public.levee_parent_invitation i set state = 'revoked', ended_at = now(), ended_by = coalesce(current_setting('levee.subject', true), '')
      where i.id = p_id and i.parent = p_parent and i.state = 'pending';
    return found;
  end $$;
create or replace function public.levee_parent_invitations_of(p_parent text)
  returns table (id uuid, address text, declared_roles text[], tenant_roles uuid[], invited_by text, invited_at timestamptz, expires_at timestamptz, state text, ended_at timestamptz)
  language sql stable
  set search_path = public, pg_temp
  as $$ select i.id, i.address, i.declared_roles, i.tenant_roles, i.invited_by, i.invited_at, i.expires_at,
        case when i.state = 'pending' and i.expires_at <= now() then 'expired' else i.state end, i.ended_at
      from public.levee_parent_invitation i where i.parent = p_parent
      order by i.invited_at desc, i.id $$;
-- The pending invitation to p_canonical at the pinned parent, its address's turn held until the transaction ends.
create or replace function public.levee_parent_invitation_slot(p_canonical text) returns uuid language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    return public.levee_parent_invitation_pending(public.levee_parent_membership_parent(true), p_canonical);
  end $$;
create or replace function public.levee_parent_invitation_invite(p_id uuid, p_address text, p_canonical text, p_roles text[], p_tenant uuid[], p_expires timestamptz)
  returns table (o_id uuid, o_invited_at timestamptz) language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    return query select * from public.levee_parent_invitation_put(public.levee_parent_membership_parent(true), p_id, p_address, p_canonical, p_roles, p_tenant, p_expires);
  end $$;
create or replace function public.levee_parent_invitation_revoke(p_id uuid) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    return public.levee_parent_invitation_end(public.levee_parent_membership_parent(true), p_id);
  end $$;
create or replace function public.levee_parent_invitation_list()
  returns table (id uuid, address text, declared_roles text[], tenant_roles uuid[], invited_by text, invited_at timestamptz, expires_at timestamptz, state text, ended_at timestamptz)
  language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    return query select * from public.levee_parent_invitations_of(public.levee_parent_membership_parent(false));
  end $$;
-- The parent as its column spells it, which its delivery names, and its pending invitation to p_canonical.
create or replace function public.levee_parent_invitation_admin_slot(p_parent text, p_canonical text) returns table (o_parent text, o_id uuid)
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_parent text := public.levee_parent_admin(p_parent, true);
  begin
    return query select v_parent, public.levee_parent_invitation_pending(v_parent, p_canonical);
  end $$;
create or replace function public.levee_parent_invitation_admin_invite(p_parent text, p_id uuid, p_address text, p_canonical text, p_roles text[], p_tenant uuid[], p_expires timestamptz)
  returns table (o_id uuid, o_invited_at timestamptz) language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    return query select * from public.levee_parent_invitation_put(public.levee_parent_admin(p_parent, true), p_id, p_address, p_canonical, p_roles, p_tenant, p_expires);
  end $$;
create or replace function public.levee_parent_invitation_admin_revoke(p_parent text, p_id uuid) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    return public.levee_parent_invitation_end(public.levee_parent_admin(p_parent, true), p_id);
  end $$;
create or replace function public.levee_parent_invitation_admin_list(p_parent text)
  returns table (id uuid, address text, declared_roles text[], tenant_roles uuid[], invited_by text, invited_at timestamptz, expires_at timestamptz, state text, ended_at timestamptz)
  language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    return query select * from public.levee_parent_invitations_of(public.levee_parent_admin(p_parent, false));
  end $$;
-- The caller a member of p_parent by every pending invitation to one of p_addresses, after the parent's turn: the
-- declared roles (of p_declared) they name together, claimed once as a partition's are; refused where none does, and
-- where it would leave the parent with no p_top. A member already keeps their roles, and the invitations to them are accepted.
create or replace function public.levee_parent_invitation_accept(p_parent text, p_addresses text[], p_declared text[], p_top text)
  returns table (o_roles text[], o_joined boolean) language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  declare v_subject text := coalesce(current_setting('levee.subject', true), '');
  declare v_at timestamptz;
  declare v_parent text;
  declare v_roles text[];
  declare v_tenant uuid[];
  declare v_claimed uuid[];
  begin
    if coalesce(current_setting('levee.membered', true), '') <> 'on' or coalesce(current_setting('levee.joining', true), '') <> 'invited'
      or public.levee_platform() or coalesce(current_setting('levee.scope', true), '') <> '' or v_subject = '' then
      raise exception 'A parent is joined by a person''s joining write at its level' using errcode = '42501';
    end if;
    if current_setting('transaction_read_only') = 'on' then
      raise exception 'A parent is joined in a write' using errcode = '25006';
    end if;
    if coalesce(p_top, '') = '' or p_declared is null then
      raise exception 'A parent is joined holding declared roles' using errcode = '22023';
    end if;
    v_parent := public.levee_parent_key(p_parent);
    perform public.levee_parent_membership_turn(v_parent);
    select g.declared_roles into v_roles from public.levee_parent_membership g where g.parent = v_parent and g.subject = v_subject for share;
    -- Expiry read by the clock once the turn and each row's lock are had: one that lapsed while this waited stays pending.
    select coalesce(array_agg(c.id), '{}') into v_claimed from (
      select i.id from public.levee_parent_invitation i
        where i.parent = v_parent and i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending' and i.expires_at > clock_timestamp()
        for update) c;
    v_at := clock_timestamp();
    v_tenant := array(select distinct t from public.levee_parent_invitation i cross join lateral unnest(i.tenant_roles) t where i.id = any (v_claimed) order by t);
    if not public.levee_tenant_roles_hold(null, v_parent, v_tenant) then
      raise exception 'An invitation to the parent % names a role it defines no longer', v_parent using errcode = 'LV011';
    end if;
    if v_roles is null then
      v_roles := array(select distinct r from public.levee_parent_invitation i cross join lateral unnest(i.declared_roles) r
        where i.id = any (v_claimed) and r = any (p_declared) order by r);
      if cardinality(v_roles) + cardinality(v_tenant) = 0 then
        raise exception 'No invitation to the parent % names the caller', v_parent using errcode = 'LV003';
      end if;
      insert into public.levee_parent_membership (parent, subject, declared_roles, tenant_roles) values (v_parent, v_subject, v_roles, v_tenant);
      if not exists (select 1 from public.levee_parent_membership g where g.parent = v_parent and p_top = any (g.declared_roles)) then
        raise exception 'The parent would have no %', p_top using errcode = 'LV001';
      end if;
      o_joined := true;
    else
      o_joined := false;
    end if;
    update public.levee_parent_invitation i set state = 'accepted', ended_at = v_at, ended_by = v_subject where i.id = any (v_claimed);
    perform set_config('levee.parent', '=' || v_parent, true);
    perform set_config('levee.parent_member', '=' || v_parent, true);
    return query select v_roles, o_joined;
  end $$;
-- The pending invitations to p_addresses (the calling person's verified ones, canonical), at every parent.
create or replace function public.levee_parent_invitation_mine(p_addresses text[])
  returns table (id uuid, parent text, declared_roles text[], tenant_roles uuid[], expires_at timestamptz) language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_invitation_own(false);
    return query select i.id, i.parent, i.declared_roles, i.tenant_roles, i.expires_at from public.levee_parent_invitation i
      where i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending' and i.expires_at > now()
      order by i.invited_at desc, i.id;
  end $$;
create or replace function public.levee_parent_invitation_decline(p_id uuid, p_addresses text[]) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_invitation_own(true);
    update public.levee_parent_invitation i set state = 'declined', ended_at = now(), ended_by = current_setting('levee.subject', true)
      where i.id = p_id and i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending' and i.expires_at > now();
    return found;
  end $$;
revoke all on function public.levee_parent_invitation_pending(text, text) from public;
revoke all on function public.levee_parent_invitation_put(text, uuid, text, text, text[], uuid[], timestamptz) from public;
revoke all on function public.levee_parent_invitation_end(text, uuid) from public;
revoke all on function public.levee_parent_invitations_of(text) from public;
revoke all on function public.levee_parent_invitation_slot(text) from public;
revoke all on function public.levee_parent_invitation_invite(uuid, text, text, text[], uuid[], timestamptz) from public;
revoke all on function public.levee_parent_invitation_revoke(uuid) from public;
revoke all on function public.levee_parent_invitation_list() from public;
revoke all on function public.levee_parent_invitation_accept(text, text[], text[], text) from public;
revoke all on function public.levee_parent_invitation_mine(text[]) from public;
revoke all on function public.levee_parent_invitation_decline(uuid, text[]) from public;
revoke all on function public.levee_parent_invitation_admin_slot(text, text) from public;
revoke all on function public.levee_parent_invitation_admin_invite(text, uuid, text, text, text[], uuid[], timestamptz) from public;
revoke all on function public.levee_parent_invitation_admin_revoke(text, uuid) from public;
revoke all on function public.levee_parent_invitation_admin_list(text) from public;
-- The parents a pending, unexpired invitation names, past p_after in key order, p_limit of them; and each named parent's
-- count of them: the platform's directory, beside core's (an organization invited its first owner has no member yet).
create or replace function public.levee_parent_invitation_directory_keys(p_after text, p_limit integer) returns table (parent text)
  language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    if not public.levee_platform() then
      raise exception 'The parents are listed by the platform''s operation' using errcode = '42501';
    end if;
    return query select distinct i.parent from public.levee_parent_invitation i
      where i.state = 'pending' and i.expires_at > now() and (p_after is null or i.parent > p_after)
      order by i.parent limit p_limit;
  end $$;
create or replace function public.levee_parent_invitation_directory(p_parents text[]) returns table (parent text, pending integer)
  language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    if not public.levee_platform() then
      raise exception 'The parents are listed by the platform''s operation' using errcode = '42501';
    end if;
    return query select k.parent, (select count(*)::integer from public.levee_parent_invitation i
        where i.parent = k.parent and i.state = 'pending' and i.expires_at > now())
      from unnest(p_parents) k(parent);
  end $$;
-- Whether a pending, unexpired invitation where a tenant's role reaches names p_id: at p_partition, its home, or at
-- p_parent and every partition under it now. Core's levee_tenant_role_delete alone calls it, so granted to no one.
create or replace function public.levee_tenant_role_invited(p_id uuid, p_parent text, p_partition text) returns boolean language sql stable
  set search_path = public, pg_temp
  as $$ select exists (select 1 from public.levee_invitation i where i.state = 'pending' and i.expires_at > now() and p_id = any (i.tenant_roles)
          and (i.partition = p_partition or i.partition in (select s.partition from public.levee_scope_parent s where s.parent = p_parent)))
        or exists (select 1 from public.levee_parent_invitation i where i.state = 'pending' and i.expires_at > now() and p_id = any (i.tenant_roles) and i.parent = p_parent) $$;
revoke all on function public.levee_tenant_role_invited(uuid, text, text) from public;
-- A parent's pending invitations ended as it's ended (version 4), by core's levee_parent_end alone, so granted to no one.
-- One already expired stays as it's listed, expired.
create or replace function public.levee_parent_invitations_end(p_parent text) returns void language sql volatile
  set search_path = public, pg_temp
  as $$ update public.levee_parent_invitation i set state = 'revoked', ended_at = clock_timestamp(), ended_by = coalesce(current_setting('levee.subject', true), '')
        where i.parent = p_parent and i.state = 'pending' and i.expires_at > clock_timestamp() $$;
revoke all on function public.levee_parent_invitations_end(text) from public;
revoke all on function public.levee_parent_invitation_directory_keys(text, integer) from public;
revoke all on function public.levee_parent_invitation_directory(text[]) from public;
do $levee$
begin
  if pg_get_function_result(to_regprocedure('public.levee_invitation_standing(text[])')) = 'TABLE(parent boolean, id uuid, scope text, role text, expires_at timestamp with time zone)' then
    execute 'drop function public.levee_invitation_standing(text[])';
  end if;
end $levee$;
create or replace function public.levee_invitation_standing(p_addresses text[])
  returns table (parent boolean, id uuid, scope text, declared_roles text[], tenant_roles uuid[], expires_at timestamptz) language plpgsql stable
  set search_path = public, pg_temp
  as $$
  begin
    return query select false, m.id, m.partition, m.declared_roles, m.tenant_roles, m.expires_at from public.levee_invitation_mine(p_addresses) m;
    if coalesce(has_function_privilege(to_regprocedure('public.levee_parent_membership_mine()'), 'execute'), false) then
      return query select true, m.id, m.parent, m.declared_roles, m.tenant_roles, m.expires_at from public.levee_parent_invitation_mine(p_addresses) m;
    end if;
  end $$;
revoke all on function public.levee_invitation_standing(text[]) from public;
create table if not exists public.levee_webhook_endpoint (
  id uuid primary key,
  scope text not null check (scope <> ''),
  endpoint text not null,
  secret_a bytea,
  secret_b bytea,
  newest_b boolean not null default false,
  older_until timestamptz,
  names text[] not null,
  subscribed_at timestamptz not null default now(),
  subscribed_by text not null,
  retired_at timestamptz,
  off_at timestamptz,
  off_reason text,
  failures integer not null default 0
);
create index if not exists levee_webhook_endpoint_scope on public.levee_webhook_endpoint (scope) where retired_at is null;
revoke all on table public.levee_webhook_endpoint from public;
create table if not exists public.levee_webhook_delivery (
  id uuid primary key,
  endpoint uuid not null references public.levee_webhook_endpoint (id),
  scope text not null,
  message text not null,
  event text not null,
  body jsonb not null,
  recorded_at timestamptz not null,
  state text not null default 'pending' check (state in ('pending', 'sent', 'failed')),
  attempts integer not null default 0,
  budget integer not null default 0,
  next_at timestamptz not null default now(),
  claim uuid,
  claimed_until timestamptz,
  last_outcome text,
  sent_at timestamptz,
  ended_at timestamptz,
  replay_pending boolean not null default false,
  unique (endpoint, message)
);
alter table public.levee_webhook_delivery add column if not exists replay_pending boolean not null default false;
create index if not exists levee_webhook_delivery_due on public.levee_webhook_delivery (next_at) where state = 'pending';
create index if not exists levee_webhook_delivery_recorded on public.levee_webhook_delivery (endpoint, recorded_at desc);
revoke all on table public.levee_webhook_delivery from public;
create table if not exists public.levee_webhook_attempt (
  delivery uuid not null references public.levee_webhook_delivery (id) on delete cascade,
  n integer not null,
  at timestamptz not null default now(),
  outcome text not null,
  receiver boolean not null,
  primary key (delivery, n)
);
revoke all on table public.levee_webhook_attempt from public;
create or replace function public.levee_webhook_recorded() returns trigger language plpgsql security definer
  set search_path = public, pg_temp
  as $$
  declare v_event text := nullif(current_setting('levee.audit_event', true), '');
  declare v_at text := to_char(new.at at time zone 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"');
  begin
    -- A holder's write, or one reaching every holder's rows, may carry what the scope's own callers can't read: a tenant's
    -- endpoints, the scope's, are sent none of it.
    if new.scope is null or public.levee_holder() <> '' or public.levee_holders_any() then
      return null;
    end if;
    if v_event is not null then
      insert into public.levee_webhook_delivery (id, endpoint, scope, message, event, body, recorded_at)
        select gen_random_uuid(), e.id, new.scope, new.id::text, v_event,
            jsonb_build_object('type', v_event, 'timestamp', v_at, 'data', jsonb_build_object('input', new.input, 'result', new.result)), new.at
          from public.levee_webhook_endpoint e
          where e.scope = new.scope and e.retired_at is null and v_event = any (e.names)
        on conflict do nothing;
    end if;
    if jsonb_typeof(new.events) = 'array' then
      insert into public.levee_webhook_delivery (id, endpoint, scope, message, event, body, recorded_at)
        select gen_random_uuid(), e.id, new.scope, new.id::text || ':' || t.n, t.ev ->> 'event',
            jsonb_build_object('type', t.ev ->> 'event', 'timestamp', v_at, 'data', t.ev -> 'properties'), new.at
          from jsonb_array_elements(new.events) with ordinality as t(ev, n)
          join public.levee_webhook_endpoint e on e.scope = new.scope and e.retired_at is null and (t.ev ->> 'event') = any (e.names)
        on conflict do nothing;
    end if;
    return null;
  end $$;
revoke all on function public.levee_webhook_recorded() from public;
drop trigger if exists levee_webhook_record on public.levee_audit;
create trigger levee_webhook_record after insert on public.levee_audit for each row execute function public.levee_webhook_recorded();
-- The transaction's whole scope key, mode and all: a webhook is one scope's, never the platform's, no one's, or a holder's
-- inside it.
create or replace function public.levee_webhook_scope(p_write boolean) returns text language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    if public.levee_platform() or public.levee_scope() = '' or public.levee_holder() <> '' or public.levee_holders_any() then
      raise exception 'A webhook is a scope''s' using errcode = '42501';
    end if;
    if p_write and current_setting('transaction_read_only') = 'on' then
      raise exception 'A webhook is changed in a write' using errcode = '25006';
    end if;
    return public.levee_scope();
  end $$;
revoke all on function public.levee_webhook_scope(boolean) from public;
-- p_endpoint (its origin, then its path and query sealed) subscribed to p_names in the transaction's scope, as p_id,
-- its first secret in slot a: false where p_id is taken, anyone's.
create or replace function public.levee_webhook_subscribe(p_id uuid, p_endpoint text, p_secret bytea, p_names text[]) returns boolean
  language plpgsql volatile security definer set search_path = public, pg_temp
  as $$
  declare v_scope text := public.levee_webhook_scope(true);
  begin
    if p_id is null or coalesce(p_endpoint, '') = '' or p_secret is null or coalesce(cardinality(p_names), 0) = 0 then
      raise exception 'An endpoint is subscribed with its id, its address, its secret and an event' using errcode = '22023';
    end if;
    insert into public.levee_webhook_endpoint (id, scope, endpoint, secret_a, names, subscribed_by)
      values (p_id, v_scope, p_endpoint, p_secret, p_names, coalesce(current_setting('levee.subject', true), ''))
      on conflict (id) do nothing;
    return found;
  end $$;
create or replace function public.levee_webhook_unsubscribe(p_id uuid) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    update public.levee_webhook_endpoint e set retired_at = now()
      where e.id = p_id and e.scope = public.levee_webhook_scope(true) and e.retired_at is null;
    return found;
  end $$;
-- The slot a rotation writes (the one that isn't newest), its endpoint, and its row held until the transaction ends, so
-- two rotations take turns: null where the scope has no such endpoint subscribed.
create or replace function public.levee_webhook_rotating(p_id uuid) returns table (o_slot text, o_endpoint text)
  language plpgsql volatile security definer set search_path = public, pg_temp
  as $$
  begin
    return query select case when e.newest_b then 'secret_a' else 'secret_b' end, e.endpoint from public.levee_webhook_endpoint e
      where e.id = p_id and e.scope = public.levee_webhook_scope(true) and e.retired_at is null
      for update;
  end $$;
-- p_secret into p_slot, now the newest: the other signs too until p_overlap has passed.
create or replace function public.levee_webhook_rotate(p_id uuid, p_slot text, p_secret bytea, p_overlap interval) returns boolean
  language plpgsql volatile security definer set search_path = public, pg_temp
  as $$
  begin
    update public.levee_webhook_endpoint e
      set secret_a = case when p_slot = 'secret_a' then p_secret else e.secret_a end,
          secret_b = case when p_slot = 'secret_b' then p_secret else e.secret_b end,
          newest_b = p_slot = 'secret_b', older_until = now() + p_overlap
      where e.id = p_id and e.scope = public.levee_webhook_scope(true) and e.retired_at is null
        and p_slot = case when e.newest_b then 'secret_a' else 'secret_b' end;
    return found;
  end $$;
create or replace function public.levee_webhook_turn_on(p_id uuid) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    update public.levee_webhook_endpoint e set off_at = null, off_reason = null, failures = 0
      where e.id = p_id and e.scope = public.levee_webhook_scope(true) and e.off_at is not null;
    return found;
  end $$;
create or replace function public.levee_webhook_list()
  returns table (id uuid, endpoint text, names text[], subscribed_at timestamptz, off_at timestamptz, off_reason text)
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  begin
    return query select e.id, e.endpoint, e.names, e.subscribed_at, e.off_at, e.off_reason from public.levee_webhook_endpoint e
      where e.scope = public.levee_webhook_scope(false) and e.retired_at is null
      order by e.subscribed_at, e.id;
  end $$;
-- What was recorded for the scope's endpoint, the latest hundred first.
create or replace function public.levee_webhook_deliveries(p_endpoint uuid)
  returns table (id uuid, event text, message text, recorded_at timestamptz, state text, attempts integer, next_at timestamptz,
    last_outcome text, sent_at timestamptz)
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  begin
    return query select d.id, d.event, d.message, d.recorded_at, d.state, d.attempts, case when d.state = 'pending' then d.next_at end,
        d.last_outcome, d.sent_at
      from public.levee_webhook_delivery d
      where d.endpoint = p_endpoint and d.scope = public.levee_webhook_scope(false)
      order by d.recorded_at desc, d.message desc limit 100;
  end $$;
-- The scope's delivery sent again, as it was recorded, its attempts renewed: at once where no attempt holds it, else once
-- the attempt holding it has settled, been given back or lost its claim, so the attempt already on the wire is recorded.
-- One statement: a claim taken as it runs is the one it reads. A claimed delivery is always pending, never sent or ended.
-- The owner's alone, behind each entry point that found the delivery its caller's: p_scope is the one the update holds it to.
create or replace function public.levee_webhook_replay_of(p_delivery uuid, p_scope text) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    update public.levee_webhook_delivery d set state = 'pending', sent_at = null, ended_at = null, replay_pending = d.claim is not null,
        budget = case when d.claim is null then 0 else d.budget end, next_at = case when d.claim is null then now() else d.next_at end
      where d.id = p_delivery and d.scope = p_scope;
    return found;
  end $$;
revoke all on function public.levee_webhook_replay_of(uuid, text) from public;
create or replace function public.levee_webhook_replay(p_delivery uuid) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    return public.levee_webhook_replay_of(p_delivery, public.levee_webhook_scope(true));
  end $$;
revoke all on function public.levee_webhook_subscribe(uuid, text, bytea, text[]) from public;
revoke all on function public.levee_webhook_unsubscribe(uuid) from public;
revoke all on function public.levee_webhook_rotating(uuid) from public;
revoke all on function public.levee_webhook_rotate(uuid, text, bytea, interval) from public;
revoke all on function public.levee_webhook_turn_on(uuid) from public;
revoke all on function public.levee_webhook_list() from public;
revoke all on function public.levee_webhook_deliveries(uuid) from public;
revoke all on function public.levee_webhook_replay(uuid) from public;
-- The transaction Levee's job runs as: its sender, at the platform's scope or a delivery's.
create or replace function public.levee_webhook_sender(p_platform boolean) returns void language plpgsql stable security definer
  set search_path = public, pg_temp
  as $$
  begin
    if coalesce(current_setting('levee.system', true), '') <> 'on' or coalesce(current_setting('levee.subject', true), '') <> 'levee.webhooks'
       or public.levee_platform() is distinct from p_platform then
      raise exception 'Webhooks are sent by Levee''s job alone' using errcode = '42501';
    end if;
  end $$;
revoke all on function public.levee_webhook_sender(boolean) from public;
-- The claimed delivery, in its own scope, while its claim is live and its endpoint on: where it's sent, the secrets that
-- sign it (the newest, and the other while its overlap lasts), and what was recorded.
create or replace function public.levee_webhook_open(p_delivery uuid, p_claim uuid)
  returns table (endpoint_id uuid, endpoint text, newest_slot text, newest bytea, older_slot text, older bytea, message text, body text)
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  declare v_scope text := public.levee_webhook_scope(false);
  begin
    perform public.levee_webhook_sender(false);
    return query select e.id, e.endpoint,
        case when e.newest_b then 'secret_b' else 'secret_a' end, case when e.newest_b then e.secret_b else e.secret_a end,
        case when e.newest_b then 'secret_a' else 'secret_b' end,
        case when e.older_until > now() then case when e.newest_b then e.secret_a else e.secret_b end end,
        d.message, d.body::text
      from public.levee_webhook_delivery d join public.levee_webhook_endpoint e on e.id = d.endpoint
      where d.id = p_delivery and d.scope = v_scope and e.scope = v_scope and d.state = 'pending' and d.claim = p_claim
        and d.claimed_until > now() and e.off_at is null;
  end $$;
-- Up to p_limit deliveries due, each claimed for p_lease under a claim of its own (one whose lease lapsed with a replay
-- pending starts that replay); and what's long ended swept.
create or replace function public.levee_webhook_due(p_limit integer, p_lease interval)
  returns table (o_id uuid, o_scope text, o_claim uuid) language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_webhook_sender(true);
    delete from public.levee_webhook_delivery d where d.ctid = any (array(
      select o.ctid from public.levee_webhook_delivery o
      where o.state <> 'pending' and o.ended_at < now() - interval '30 days' limit 1000 for update skip locked));
    delete from public.levee_webhook_endpoint e where e.retired_at is not null
      and not exists (select 1 from public.levee_webhook_delivery d where d.endpoint = e.id);
    return query
      update public.levee_webhook_delivery d set claim = gen_random_uuid(), claimed_until = now() + p_lease,
          budget = case when d.replay_pending then 0 else d.budget end, replay_pending = false
        where d.id in (
          select o.id from public.levee_webhook_delivery o join public.levee_webhook_endpoint e on e.id = o.endpoint
            where o.state = 'pending' and o.next_at <= now() and (o.claimed_until is null or o.claimed_until <= now()) and e.off_at is null
            order by o.next_at, o.id limit p_limit for update of o skip locked)
        returning d.id, d.scope, d.claim;
  end $$;
-- A claimed attempt's end, once, under its claim: false for a claim no longer the delivery's. A receiver's failure counts
-- toward turning its endpoint off; the platform's (refused, unsent) doesn't. Past p_attempts since its write or its replay,
-- the delivery has failed. A replay asked for while it was on the wire starts once it's recorded, its budget fresh.
create or replace function public.levee_webhook_attempted(p_delivery uuid, p_claim uuid, p_outcome text, p_ok boolean, p_receiver boolean,
  p_attempts integer, p_retry interval, p_off_after integer)
  returns boolean language plpgsql volatile security definer set search_path = public, pg_temp
  as $$
  declare v_endpoint uuid;
  declare v_n integer;
  declare v_budget integer;
  declare v_failures integer;
  begin
    perform public.levee_webhook_sender(true);
    update public.levee_webhook_delivery d set attempts = d.attempts + 1, budget = d.budget + case when p_ok then 0 else 1 end,
        last_outcome = p_outcome, claim = null, claimed_until = null
      where d.id = p_delivery and d.claim = p_claim and d.state = 'pending'
      returning d.endpoint, d.attempts, d.budget into v_endpoint, v_n, v_budget;
    if v_endpoint is null then
      return false;
    end if;
    insert into public.levee_webhook_attempt (delivery, n, outcome, receiver) values (p_delivery, v_n, p_outcome, p_receiver and not p_ok);
    if p_ok then
      update public.levee_webhook_delivery set state = 'sent', sent_at = now(), ended_at = now() where id = p_delivery;
      update public.levee_webhook_endpoint set failures = 0 where id = v_endpoint;
    else
      update public.levee_webhook_delivery set state = case when v_budget >= p_attempts then 'failed' else 'pending' end,
          ended_at = case when v_budget >= p_attempts then now() end,
          next_at = now() + least(p_retry * power(2, greatest(v_budget - 1, 0)), interval '6 hours')
        where id = p_delivery;
      if p_receiver then
        update public.levee_webhook_endpoint e set failures = e.failures + 1 where e.id = v_endpoint returning e.failures into v_failures;
        update public.levee_webhook_endpoint e set off_at = now(),
            off_reason = 'turned off after ' || v_failures || ' failed attempts in a row, the last ' || p_outcome
          where e.id = v_endpoint and e.off_at is null and v_failures >= p_off_after;
      end if;
    end if;
    update public.levee_webhook_delivery set state = 'pending', budget = 0, next_at = now(), sent_at = null, ended_at = null, replay_pending = false
      where id = p_delivery and replay_pending;
    return true;
  end $$;
revoke all on function public.levee_webhook_open(uuid, uuid) from public;
revoke all on function public.levee_webhook_due(integer, interval) from public;
-- A claim given back unattempted (its endpoint turned off since, its claim lapsed): its budget untouched, due again; a
-- replay asked for meanwhile starts, its budget fresh.
create or replace function public.levee_webhook_release(p_delivery uuid, p_claim uuid) returns boolean language plpgsql volatile security definer
  set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_webhook_sender(true);
    update public.levee_webhook_delivery d set claim = null, claimed_until = null, replay_pending = false,
        budget = case when d.replay_pending then 0 else d.budget end, next_at = case when d.replay_pending then now() else d.next_at end
      where d.id = p_delivery and d.claim = p_claim;
    return found;
  end $$;
revoke all on function public.levee_webhook_attempted(uuid, uuid, text, boolean, boolean, integer, interval, integer) from public;
revoke all on function public.levee_webhook_release(uuid, uuid) from public;
create or replace function public.levee_webhook_admin_guard() returns void
  language plpgsql stable set search_path = public, pg_temp
  as $$
  begin
    if coalesce(current_setting('levee.admin', true), '') <> 'levee' or not coalesce(public.levee_platform(), false) then
      raise exception 'Every scope''s webhooks are administered by Levee''s staff operations alone' using errcode = '42501';
    end if;
  end $$;
revoke all on function public.levee_webhook_admin_guard() from public;
-- Newest first, a page at a time below (p_before_at, p_before_id).
create or replace function public.levee_webhook_admin_deliveries(p_scope text, p_endpoint uuid, p_state text, p_before_at timestamptz,
  p_before_id uuid, p_take integer) returns setof jsonb
  language plpgsql stable security definer set search_path = public, pg_temp
  as $$
  begin
    perform public.levee_webhook_admin_guard();
    return query select jsonb_build_object('id', d.id, 'endpoint', d.endpoint, 'stored', e.endpoint, 'scope', d.scope,
        'message', d.message, 'event', d.event, 'recorded_at', d.recorded_at, 'state', d.state, 'attempts', d.attempts,
        'next_at', case when d.state = 'pending' then d.next_at end, 'last_outcome', d.last_outcome, 'sent_at', d.sent_at,
        'replay_pending', d.replay_pending, 'endpoint_off', e.off_at is not null, 'endpoint_retired', e.retired_at is not null)
      from public.levee_webhook_delivery d join public.levee_webhook_endpoint e on e.id = d.endpoint
      where (p_scope is null or d.scope = p_scope) and (p_endpoint is null or d.endpoint = p_endpoint)
        and (p_state is null or d.state = p_state)
        and (p_before_at is null or (d.recorded_at, d.id) < (p_before_at, p_before_id))
      order by d.recorded_at desc, d.id desc
      limit least(greatest(p_take, 0), 100);
  end $$;
-- One delivery, named with its tenant: an unsubscribed endpoint's is left as it is, an endpoint turned off is sent once
-- the tenant turns it on, and one on the wire is sent again once that attempt has settled.
create or replace function public.levee_webhook_admin_replay(p_scope text, p_delivery uuid) returns text
  language plpgsql volatile security definer set search_path = public, pg_temp
  as $$
  declare
    v_off boolean;
    v_retired boolean;
  begin
    perform public.levee_webhook_admin_guard();
    if current_setting('transaction_read_only') = 'on' then
      raise exception 'A webhook is replayed in a write' using errcode = '25006';
    end if;
    select e.off_at is not null, e.retired_at is not null into v_off, v_retired
      from public.levee_webhook_delivery d join public.levee_webhook_endpoint e on e.id = d.endpoint
      where d.id = p_delivery and d.scope = p_scope
      for update of d;
    if not found then
      return 'not_found';
    end if;
    if v_retired then
      return 'retired';
    end if;
    perform public.levee_webhook_replay_of(p_delivery, p_scope);
    return case when v_off then 'held_off' else 'replayed' end;
  end $$;
insert into public.levee_module (name, version) values ('api_access', 4)
  on conflict (name) do update set version = excluded.version, installed_at = now();
delete from public.levee_module_function where module = 'api_access';
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_api_key_issue(uuid, text, text, bytea, text[], timestamptz, text)');
revoke all on function public.levee_api_key_issue(uuid, text, text, bytea, text[], timestamptz, text) from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_api_key_issue(uuid, text, text, bytea, text[], timestamptz)');
revoke all on function public.levee_api_key_issue(uuid, text, text, bytea, text[], timestamptz) from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_api_key_revoke(uuid)');
revoke all on function public.levee_api_key_revoke(uuid) from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_api_key_list()');
revoke all on function public.levee_api_key_list() from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_api_key_caller(text, text)');
revoke all on function public.levee_api_key_caller(text, text) from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_api_key_resolve(text, text)');
revoke all on function public.levee_api_key_resolve(text, text) from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_api_key_touch(uuid)');
revoke all on function public.levee_api_key_touch(uuid) from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_registered_client_issue(uuid, text, bytea, text[])');
revoke all on function public.levee_registered_client_issue(uuid, text, bytea, text[]) from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_registered_client_revoke(uuid)');
revoke all on function public.levee_registered_client_revoke(uuid) from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_registered_client_list()');
revoke all on function public.levee_registered_client_list() from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_registered_client_resolve(text)');
revoke all on function public.levee_registered_client_resolve(text) from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_registered_client_live(uuid)');
revoke all on function public.levee_registered_client_live(uuid) from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_registered_client_activate(text)');
revoke all on function public.levee_registered_client_activate(text) from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_registered_client_issue(uuid, text, bytea, text[], boolean)');
revoke all on function public.levee_registered_client_issue(uuid, text, bytea, text[], boolean) from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_registered_client_hand_over(uuid)');
revoke all on function public.levee_registered_client_hand_over(uuid) from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_registered_client_listed()');
revoke all on function public.levee_registered_client_listed() from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_registered_client_find(text)');
revoke all on function public.levee_registered_client_find(text) from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_registered_client_take(text)');
revoke all on function public.levee_registered_client_take(text) from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_credential_leads()');
revoke all on function public.levee_credential_leads() from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_credential_leads_unlisted()');
revoke all on function public.levee_credential_leads_unlisted() from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_api_key_admin_issue(text, text, uuid, text, text, bytea, text[], timestamptz)');
revoke all on function public.levee_api_key_admin_issue(text, text, uuid, text, text, bytea, text[], timestamptz) from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_api_key_admin_revoke(text, text, uuid)');
revoke all on function public.levee_api_key_admin_revoke(text, text, uuid) from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_api_key_admin_list(text, text)');
revoke all on function public.levee_api_key_admin_list(text, text) from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_registered_client_admin_issue(text, text, uuid, text, bytea, text[])');
revoke all on function public.levee_registered_client_admin_issue(text, text, uuid, text, bytea, text[]) from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_registered_client_admin_revoke(text, text, uuid)');
revoke all on function public.levee_registered_client_admin_revoke(text, text, uuid) from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_registered_client_admin_list(text, text)');
revoke all on function public.levee_registered_client_admin_list(text, text) from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_credential_receipt_issue(uuid, uuid, text, text, text, text, text[], timestamptz, text, text, uuid, text, interval)');
revoke all on function public.levee_credential_receipt_issue(uuid, uuid, text, text, text, text, text[], timestamptz, text, text, uuid, text, interval) from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_credential_receipt_pending()');
revoke all on function public.levee_credential_receipt_pending() from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_credential_receipt_take(uuid)');
revoke all on function public.levee_credential_receipt_take(uuid) from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_credential_receipt_redeem(uuid, uuid, text, text, bytea)');
revoke all on function public.levee_credential_receipt_redeem(uuid, uuid, text, text, bytea) from public;
insert into public.levee_module_function (module, role, function) values ('api_access', 'runtime', 'public.levee_credential_receipt_cancel(uuid)');
revoke all on function public.levee_credential_receipt_cancel(uuid) from public;

delete from public.levee_module_table where module = 'api_access';
insert into public.levee_module (name, version) values ('events', 3)
  on conflict (name) do update set version = excluded.version, installed_at = now();
delete from public.levee_module_function where module = 'events';
insert into public.levee_module_function (module, role, function) values ('events', 'drain', 'public.levee_event_replay_take(text, text, integer)');
revoke all on function public.levee_event_replay_take(text, text, integer) from public;
insert into public.levee_module_function (module, role, function) values ('events', 'drain', 'public.levee_event_replay_settle(text, text[], text)');
revoke all on function public.levee_event_replay_settle(text, text[], text) from public;
insert into public.levee_module_function (module, role, function) values ('events', 'runtime', 'public.levee_event_admin_drains()');
revoke all on function public.levee_event_admin_drains() from public;
insert into public.levee_module_function (module, role, function) values ('events', 'runtime', 'public.levee_event_admin_rejected(text, timestamptz, text, text, integer)');
revoke all on function public.levee_event_admin_rejected(text, timestamptz, text, text, integer) from public;
insert into public.levee_module_function (module, role, function) values ('events', 'runtime', 'public.levee_event_admin_replay(text, text)');
revoke all on function public.levee_event_admin_replay(text, text) from public;

delete from public.levee_module_table where module = 'events';
insert into public.levee_module_table (module, role, relation, privileges) values ('events', 'drain', 'public.levee_event_cursor', array['SELECT', 'INSERT', 'UPDATE']);
insert into public.levee_module_table (module, role, relation, privileges) values ('events', 'drain', 'public.levee_event_rejected', array['SELECT', 'INSERT']);
insert into public.levee_module (name, version) values ('identity', 4)
  on conflict (name) do update set version = excluded.version, installed_at = now();
delete from public.levee_module_function where module = 'identity';
insert into public.levee_module_function (module, role, function) values ('identity', 'runtime', 'public.levee_staff_grant(uuid, text, text)');
revoke all on function public.levee_staff_grant(uuid, text, text) from public;
insert into public.levee_module_function (module, role, function) values ('identity', 'runtime', 'public.levee_staff_revoke(uuid)');
revoke all on function public.levee_staff_revoke(uuid) from public;
insert into public.levee_module_function (module, role, function) values ('identity', 'runtime', 'public.levee_staff_revoke_now(uuid)');
revoke all on function public.levee_staff_revoke_now(uuid) from public;
insert into public.levee_module_function (module, role, function) values ('identity', 'runtime', 'public.levee_staff_list()');
revoke all on function public.levee_staff_list() from public;
insert into public.levee_module_function (module, role, function) values ('identity', 'runtime', 'public.levee_staff_match(text, text[])');
revoke all on function public.levee_staff_match(text, text[]) from public;
insert into public.levee_module_function (module, role, function) values ('identity', 'runtime', 'public.levee_staff_admits(text[])');
revoke all on function public.levee_staff_admits(text[]) from public;
insert into public.levee_module_function (module, role, function) values ('identity', 'runtime', 'public.levee_staff_live(uuid, text)');
revoke all on function public.levee_staff_live(uuid, text) from public;
insert into public.levee_module_function (module, role, function) values ('identity', 'runtime', 'public.levee_staff_approval_ask(uuid, text, text, text, uuid, text, text, text, jsonb)');
revoke all on function public.levee_staff_approval_ask(uuid, text, text, text, uuid, text, text, text, jsonb) from public;
insert into public.levee_module_function (module, role, function) values ('identity', 'runtime', 'public.levee_staff_approval_pending(text)');
revoke all on function public.levee_staff_approval_pending(text) from public;
insert into public.levee_module_function (module, role, function) values ('identity', 'runtime', 'public.levee_staff_approval_approve(uuid, text)');
revoke all on function public.levee_staff_approval_approve(uuid, text) from public;
insert into public.levee_module_function (module, role, function) values ('identity', 'runtime', 'public.levee_staff_approval_spend(text, text, text, uuid, text, text, text, jsonb)');
revoke all on function public.levee_staff_approval_spend(text, text, text, uuid, text, text, text, jsonb) from public;
insert into public.levee_module_function (module, role, function) values ('identity', 'runtime', 'public.levee_staff_hold(uuid, text)');
revoke all on function public.levee_staff_hold(uuid, text) from public;
insert into public.levee_module_function (module, role, function) values ('identity', 'runtime', 'public.levee_staff_approval_held(text)');
revoke all on function public.levee_staff_approval_held(text) from public;
insert into public.levee_module_function (module, role, function) values ('identity', 'runtime', 'public.levee_staff_approval_keep(uuid, text, text, text, uuid, text, text, text, jsonb)');
revoke all on function public.levee_staff_approval_keep(uuid, text, text, text, uuid, text, text, text, jsonb) from public;
insert into public.levee_module_function (module, role, function) values ('identity', 'runtime', 'public.levee_staff_approval_take(text, text, text, uuid, text, text, text, jsonb)');
revoke all on function public.levee_staff_approval_take(text, text, text, uuid, text, text, text, jsonb) from public;
insert into public.levee_module_function (module, role, function) values ('identity', 'runtime', 'public.levee_staff_connection_keep(text, text, text, uuid, text, timestamptz, timestamptz, bigint, boolean)');
revoke all on function public.levee_staff_connection_keep(text, text, text, uuid, text, timestamptz, timestamptz, bigint, boolean) from public;
insert into public.levee_module_function (module, role, function) values ('identity', 'runtime', 'public.levee_staff_connection_hold(text, text)');
revoke all on function public.levee_staff_connection_hold(text, text) from public;
insert into public.levee_module_function (module, role, function) values ('identity', 'runtime', 'public.levee_staff_connection_end(text)');
revoke all on function public.levee_staff_connection_end(text) from public;
insert into public.levee_module_function (module, role, function) values ('identity', 'runtime', 'public.levee_staff_connection_live(text, text, uuid)');
revoke all on function public.levee_staff_connection_live(text, text, uuid) from public;
insert into public.levee_module_function (module, role, function) values ('identity', 'runtime', 'public.levee_staff_connection_end_client(text)');
revoke all on function public.levee_staff_connection_end_client(text) from public;

delete from public.levee_module_table where module = 'identity';
insert into public.levee_module (name, version) values ('inbound', 4)
  on conflict (name) do update set version = excluded.version, installed_at = now();
delete from public.levee_module_function where module = 'inbound';
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer, text)');
revoke all on function public.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer, text) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer)');
revoke all on function public.levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_hold(uuid, regclass, bigint, timestamptz)');
revoke all on function public.levee_inbound_hold(uuid, regclass, bigint, timestamptz) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_load(regclass, bigint, timestamptz)');
revoke all on function public.levee_inbound_load(regclass, bigint, timestamptz) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_decide(uuid, text, text)');
revoke all on function public.levee_inbound_decide(uuid, text, text) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_decision(uuid, text)');
revoke all on function public.levee_inbound_decision(uuid, text) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_hand(uuid, regclass, bigint, timestamptz, text)');
revoke all on function public.levee_inbound_hand(uuid, regclass, bigint, timestamptz, text) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_settle(regclass, bigint, timestamptz, text, text, text)');
revoke all on function public.levee_inbound_settle(regclass, bigint, timestamptz, text, text, text) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_stranded(regclass, text)');
revoke all on function public.levee_inbound_stranded(regclass, text) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_requeue(uuid, regclass, text)');
revoke all on function public.levee_inbound_requeue(uuid, regclass, text) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_sweep(text, interval, interval)');
revoke all on function public.levee_inbound_sweep(text, interval, interval) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_list(text, timestamptz, integer)');
revoke all on function public.levee_inbound_list(text, timestamptz, integer) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_replay(uuid, regclass, jsonb)');
revoke all on function public.levee_inbound_replay(uuid, regclass, jsonb) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], text[], text[], text[], text[], text[], text[], text[], interval)');
revoke all on function public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], text[], text[], text[], text[], text[], text[], text[], interval) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_claim(text, text, text, text, interval, text)');
revoke all on function public.levee_inbound_poll_claim(text, text, text, text, interval, text) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_accept(regclass, text, text, text, uuid, text, text, interval, jsonb, text, text, text, text, text, text, integer, text, text)');
revoke all on function public.levee_inbound_poll_accept(regclass, text, text, text, uuid, text, text, interval, jsonb, text, text, text, text, text, text, integer, text, text) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_refused(text, text, text, uuid, text, interval, text)');
revoke all on function public.levee_inbound_poll_refused(text, text, text, uuid, text, interval, text) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_accept(regclass, text, text, text, uuid, text, text, interval, jsonb, text, text, text, text, text, text, integer, text)');
revoke all on function public.levee_inbound_poll_accept(regclass, text, text, text, uuid, text, text, interval, jsonb, text, text, text, text, text, text, integer, text) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], text[], text[], text[], interval)');
revoke all on function public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], text[], text[], text[], interval) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_cursors(text)');
revoke all on function public.levee_inbound_poll_cursors(text) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_claim(text, text, text, text, interval)');
revoke all on function public.levee_inbound_poll_claim(text, text, text, text, interval) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_accept(regclass, text, text, text, uuid, text, text, interval, jsonb, text, text, text, text, text, text, integer)');
revoke all on function public.levee_inbound_poll_accept(regclass, text, text, text, uuid, text, text, interval, jsonb, text, text, text, text, text, text, integer) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_refused(text, text, text, uuid, text, interval)');
revoke all on function public.levee_inbound_poll_refused(text, text, text, uuid, text, interval) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_release(text, text, text, uuid)');
revoke all on function public.levee_inbound_poll_release(text, text, text, uuid) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], interval)');
revoke all on function public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], interval) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_claim(text, text, text, interval)');
revoke all on function public.levee_inbound_poll_claim(text, text, text, interval) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_accept(regclass, text, text, uuid, text, text, jsonb, text, text, text, text, text, text, integer)');
revoke all on function public.levee_inbound_poll_accept(regclass, text, text, uuid, text, text, jsonb, text, text, text, text, text, text, integer) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_refused(text, text, uuid, text, interval)');
revoke all on function public.levee_inbound_poll_refused(text, text, uuid, text, interval) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_poll_release(text, text, uuid)');
revoke all on function public.levee_inbound_poll_release(text, text, uuid) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_socket_accept(regclass, text, text, uuid, text, text, uuid, text, text, text, text, text, text, text, text, integer, text)');
revoke all on function public.levee_inbound_socket_accept(regclass, text, text, uuid, text, text, uuid, text, text, text, text, text, text, text, text, integer, text) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_socket_take(text, text, text, uuid, interval, interval)');
revoke all on function public.levee_inbound_socket_take(text, text, text, uuid, interval, interval) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_socket_renew(text, text, uuid, interval)');
revoke all on function public.levee_inbound_socket_renew(text, text, uuid, interval) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_socket_accept(regclass, text, text, uuid, text, text, uuid, text, text, text, text, text, text, text, text, integer)');
revoke all on function public.levee_inbound_socket_accept(regclass, text, text, uuid, text, text, uuid, text, text, text, text, text, text, text, text, integer) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_socket_release(text, text, uuid)');
revoke all on function public.levee_inbound_socket_release(text, text, uuid) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_socket_holders(text)');
revoke all on function public.levee_inbound_socket_holders(text) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_socket_fence(text, text, uuid)');
revoke all on function public.levee_inbound_socket_fence(text, text, uuid) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_socket_due(regclass, text, text, text[], text[], text[], text[], interval, interval)');
revoke all on function public.levee_inbound_socket_due(regclass, text, text, text[], text[], text[], text[], interval, interval) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_admin_list(text, text, text, timestamptz, uuid, integer, jsonb)');
revoke all on function public.levee_inbound_admin_list(text, text, text, timestamptz, uuid, integer, jsonb) from public;
insert into public.levee_module_function (module, role, function) values ('inbound', 'runtime', 'public.levee_inbound_admin_replay(uuid, text, jsonb, regclass, jsonb)');
revoke all on function public.levee_inbound_admin_replay(uuid, text, jsonb, regclass, jsonb) from public;

delete from public.levee_module_table where module = 'inbound';
insert into public.levee_module (name, version) values ('invitations', 6)
  on conflict (name) do update set version = excluded.version, installed_at = now();
delete from public.levee_module_function where module = 'invitations';
insert into public.levee_module_function (module, role, function) values ('invitations', 'runtime', 'public.levee_invitation_accept(text[], text[], text)');
revoke all on function public.levee_invitation_accept(text[], text[], text) from public;
insert into public.levee_module_function (module, role, function) values ('invitations', 'runtime', 'public.levee_invitation_addressed(uuid, text[])');
revoke all on function public.levee_invitation_addressed(uuid, text[]) from public;
insert into public.levee_module_function (module, role, function) values ('invitations', 'runtime', 'public.levee_invitation_slot(text)');
revoke all on function public.levee_invitation_slot(text) from public;
insert into public.levee_module_function (module, role, function) values ('invitations', 'runtime', 'public.levee_invitation_invite(uuid, text, text, text[], uuid[], timestamptz)');
revoke all on function public.levee_invitation_invite(uuid, text, text, text[], uuid[], timestamptz) from public;
insert into public.levee_module_function (module, role, function) values ('invitations', 'runtime', 'public.levee_invitation_revoke(uuid)');
revoke all on function public.levee_invitation_revoke(uuid) from public;
insert into public.levee_module_function (module, role, function) values ('invitations', 'runtime', 'public.levee_invitation_list()');
revoke all on function public.levee_invitation_list() from public;
insert into public.levee_module_function (module, role, function) values ('invitations', 'runtime', 'public.levee_invitation_mine(text[])');
revoke all on function public.levee_invitation_mine(text[]) from public;
insert into public.levee_module_function (module, role, function) values ('invitations', 'runtime', 'public.levee_invitation_decline(uuid, text[])');
revoke all on function public.levee_invitation_decline(uuid, text[]) from public;
insert into public.levee_module_function (module, role, function) values ('invitations', 'runtime', 'public.levee_parent_invitation_slot(text)');
revoke all on function public.levee_parent_invitation_slot(text) from public;
insert into public.levee_module_function (module, role, function) values ('invitations', 'runtime', 'public.levee_parent_invitation_invite(uuid, text, text, text[], uuid[], timestamptz)');
revoke all on function public.levee_parent_invitation_invite(uuid, text, text, text[], uuid[], timestamptz) from public;
insert into public.levee_module_function (module, role, function) values ('invitations', 'runtime', 'public.levee_parent_invitation_revoke(uuid)');
revoke all on function public.levee_parent_invitation_revoke(uuid) from public;
insert into public.levee_module_function (module, role, function) values ('invitations', 'runtime', 'public.levee_parent_invitation_list()');
revoke all on function public.levee_parent_invitation_list() from public;
insert into public.levee_module_function (module, role, function) values ('invitations', 'runtime', 'public.levee_parent_invitation_accept(text, text[], text[], text)');
revoke all on function public.levee_parent_invitation_accept(text, text[], text[], text) from public;
insert into public.levee_module_function (module, role, function) values ('invitations', 'runtime', 'public.levee_parent_invitation_mine(text[])');
revoke all on function public.levee_parent_invitation_mine(text[]) from public;
insert into public.levee_module_function (module, role, function) values ('invitations', 'runtime', 'public.levee_parent_invitation_decline(uuid, text[])');
revoke all on function public.levee_parent_invitation_decline(uuid, text[]) from public;
insert into public.levee_module_function (module, role, function) values ('invitations', 'runtime', 'public.levee_invitation_standing(text[])');
revoke all on function public.levee_invitation_standing(text[]) from public;
insert into public.levee_module_function (module, role, function) values ('invitations', 'runtime', 'public.levee_parent_invitation_admin_slot(text, text)');
revoke all on function public.levee_parent_invitation_admin_slot(text, text) from public;
insert into public.levee_module_function (module, role, function) values ('invitations', 'runtime', 'public.levee_parent_invitation_admin_invite(text, uuid, text, text, text[], uuid[], timestamptz)');
revoke all on function public.levee_parent_invitation_admin_invite(text, uuid, text, text, text[], uuid[], timestamptz) from public;
insert into public.levee_module_function (module, role, function) values ('invitations', 'runtime', 'public.levee_parent_invitation_admin_revoke(text, uuid)');
revoke all on function public.levee_parent_invitation_admin_revoke(text, uuid) from public;
insert into public.levee_module_function (module, role, function) values ('invitations', 'runtime', 'public.levee_parent_invitation_admin_list(text)');
revoke all on function public.levee_parent_invitation_admin_list(text) from public;
insert into public.levee_module_function (module, role, function) values ('invitations', 'runtime', 'public.levee_parent_invitation_directory_keys(text, integer)');
revoke all on function public.levee_parent_invitation_directory_keys(text, integer) from public;
insert into public.levee_module_function (module, role, function) values ('invitations', 'runtime', 'public.levee_parent_invitation_directory(text[])');
revoke all on function public.levee_parent_invitation_directory(text[]) from public;

delete from public.levee_module_table where module = 'invitations';
insert into public.levee_module (name, version) values ('webhooks', 3)
  on conflict (name) do update set version = excluded.version, installed_at = now();
delete from public.levee_module_function where module = 'webhooks';
insert into public.levee_module_function (module, role, function) values ('webhooks', 'runtime', 'public.levee_webhook_subscribe(uuid, text, bytea, text[])');
revoke all on function public.levee_webhook_subscribe(uuid, text, bytea, text[]) from public;
insert into public.levee_module_function (module, role, function) values ('webhooks', 'runtime', 'public.levee_webhook_unsubscribe(uuid)');
revoke all on function public.levee_webhook_unsubscribe(uuid) from public;
insert into public.levee_module_function (module, role, function) values ('webhooks', 'runtime', 'public.levee_webhook_rotating(uuid)');
revoke all on function public.levee_webhook_rotating(uuid) from public;
insert into public.levee_module_function (module, role, function) values ('webhooks', 'runtime', 'public.levee_webhook_rotate(uuid, text, bytea, interval)');
revoke all on function public.levee_webhook_rotate(uuid, text, bytea, interval) from public;
insert into public.levee_module_function (module, role, function) values ('webhooks', 'runtime', 'public.levee_webhook_turn_on(uuid)');
revoke all on function public.levee_webhook_turn_on(uuid) from public;
insert into public.levee_module_function (module, role, function) values ('webhooks', 'runtime', 'public.levee_webhook_list()');
revoke all on function public.levee_webhook_list() from public;
insert into public.levee_module_function (module, role, function) values ('webhooks', 'runtime', 'public.levee_webhook_deliveries(uuid)');
revoke all on function public.levee_webhook_deliveries(uuid) from public;
insert into public.levee_module_function (module, role, function) values ('webhooks', 'runtime', 'public.levee_webhook_replay(uuid)');
revoke all on function public.levee_webhook_replay(uuid) from public;
insert into public.levee_module_function (module, role, function) values ('webhooks', 'runtime', 'public.levee_webhook_open(uuid, uuid)');
revoke all on function public.levee_webhook_open(uuid, uuid) from public;
insert into public.levee_module_function (module, role, function) values ('webhooks', 'runtime', 'public.levee_webhook_due(integer, interval)');
revoke all on function public.levee_webhook_due(integer, interval) from public;
insert into public.levee_module_function (module, role, function) values ('webhooks', 'runtime', 'public.levee_webhook_attempted(uuid, uuid, text, boolean, boolean, integer, interval, integer)');
revoke all on function public.levee_webhook_attempted(uuid, uuid, text, boolean, boolean, integer, interval, integer) from public;
insert into public.levee_module_function (module, role, function) values ('webhooks', 'runtime', 'public.levee_webhook_release(uuid, uuid)');
revoke all on function public.levee_webhook_release(uuid, uuid) from public;
insert into public.levee_module_function (module, role, function) values ('webhooks', 'runtime', 'public.levee_webhook_admin_deliveries(text, uuid, text, timestamptz, uuid, integer)');
revoke all on function public.levee_webhook_admin_deliveries(text, uuid, text, timestamptz, uuid, integer) from public;
insert into public.levee_module_function (module, role, function) values ('webhooks', 'runtime', 'public.levee_webhook_admin_replay(text, uuid)');
revoke all on function public.levee_webhook_admin_replay(text, uuid) from public;

delete from public.levee_module_table where module = 'webhooks';

end $levee_modules$;
