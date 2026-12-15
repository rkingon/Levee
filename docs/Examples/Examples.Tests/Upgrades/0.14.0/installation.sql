-- An installation Examples' Tool at v0.14.0 made (first-member acme ada, its web and platform clients registered) on postgres:17,
-- as pg_dump --no-owner --inserts --no-comments printed it: the app's and Identity's migration histories, Levee's and Oxbow's
-- schema and grants as 0.14.0 left them. Its two keys are replaced by fixed bytes.
--
-- PostgreSQL database dump
--


-- Dumped from database version 17.12
-- Dumped by pg_dump version 17.12

SET statement_timeout = 0;
SET lock_timeout = 0;
SET idle_in_transaction_session_timeout = 0;
SET client_encoding = 'UTF8';
SET standard_conforming_strings = on;
SELECT pg_catalog.set_config('search_path', '', false);
SET check_function_bodies = false;
SET xmloption = content;
SET client_min_messages = warning;
SET row_security = off;

--
-- Name: identity; Type: SCHEMA; Schema: -; Owner: -
--

CREATE SCHEMA identity;


--
-- Name: levee_oauth_ask; Type: TYPE; Schema: public; Owner: -
--

CREATE TYPE public.levee_oauth_ask AS ENUM (
    'send',
    'hand',
    'end'
);


--
-- Name: levee_oauth_refresh_outcome; Type: TYPE; Schema: public; Owner: -
--

CREATE TYPE public.levee_oauth_refresh_outcome AS ENUM (
    'refreshed',
    'unsent',
    'spent'
);


--
-- Name: levee_oauth_verdict; Type: TYPE; Schema: public; Owner: -
--

CREATE TYPE public.levee_oauth_verdict AS ENUM (
    'send',
    'claimed',
    'wait',
    'released',
    'superseded',
    'required'
);


--
-- Name: oxbow_job_state; Type: TYPE; Schema: public; Owner: -
--

CREATE TYPE public.oxbow_job_state AS ENUM (
    'available',
    'cancelled',
    'completed',
    'discarded',
    'pending',
    'retryable',
    'running',
    'scheduled'
);


--
-- Name: levee_external_schemes_kept(); Type: FUNCTION; Schema: identity; Owner: -
--

CREATE FUNCTION identity.levee_external_schemes_kept() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
begin
  raise exception 'a scheme''s name is its issuer''s for good: % is never moved or freed', old.name;
end;
$$;


--
-- Name: levee_aggregate_key(jsonb, text[]); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_aggregate_key(p_row jsonb, p_columns text[]) RETURNS text
    LANGUAGE sql IMMUTABLE
    AS $$ select string_agg(p_row ->> c, chr(31) order by o) from unnest(p_columns) with ordinality u(c, o) $$;


--
-- Name: levee_aggregate_part_written(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_aggregate_part_written() RETURNS trigger
    LANGUAGE plpgsql
    SET search_path TO 'public', 'pg_temp'
    AS $_$
  declare v_root regclass := tg_argv[0]::regclass;
  declare v_root_key text := tg_argv[1];
  declare v_parent text := tg_argv[2];
  declare v_own text := tg_argv[3];
  declare v_touch text := tg_argv[4];
  declare v_saving text := coalesce(current_setting('levee.saving', true), '');
  declare v_moved boolean;
  declare v_keys text[];
  declare v_type text;
  declare v_there bigint;
  declare v_touched bigint;
  begin
    if tg_op = 'UPDATE' then
      -- A row's key changed too reads as one row gone and another come: a child's key is kept as written.
      execute format('select exists (select 1 from old_rows o left join new_rows n on o.%1$I = n.%1$I where n.%1$I is null or o.%2$I is distinct from n.%2$I)',
        v_own, v_parent) into v_moved;
      if v_moved then
        raise exception 'A row of % was moved from one % to another, or given another key, which no one root''s version covers.', tg_table_name, v_root
          using errcode = 'LVA02',
            hint = 'Fix: remove it from the root it''s in (which deletes it) and add a new one to the other, each through the root''s own method.';
      end if;
    end if;
    execute format('select array_agg(distinct r.k) from (%s) r(k) where r.k is not null',
      case tg_op when 'INSERT' then format('select %I::text from new_rows', v_parent)
                 when 'DELETE' then format('select %I::text from old_rows', v_parent)
                 else format('select %1$I::text from new_rows union all select %1$I::text from old_rows', v_parent) end)
      into v_keys;
    select array_agg(k) into v_keys from unnest(v_keys) k where position(',' || v_root::oid::text || '/' || k || ',' in v_saving) = 0;
    if v_keys is null then
      return null;
    end if;
    select format_type(a.atttypid, a.atttypmod) into v_type from pg_catalog.pg_attribute a where a.attrelid = v_root and a.attname = v_root_key;
    execute format('select count(*) from %s where %I = any($1::%s[])', v_root, v_root_key, v_type) into v_there using v_keys;
    execute format('with t as (update %s set %I = %I where %I = any($1::%s[]) returning 1) select count(*) from t', v_root, v_touch, v_touch, v_root_key, v_type)
      into v_touched using v_keys;
    if v_touched < v_there then
      raise exception 'A row of % changed, but the write of its root in % was dropped, so the aggregate''s version didn''t move.', tg_table_name, v_root
        using errcode = 'LVA02',
          hint = 'Fix: drop the trigger that drops the root''s write, or have it pass on an update of ' || v_touch || '.';
    end if;
    return null;
  end $_$;


--
-- Name: levee_aggregate_root_written(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_aggregate_root_written() RETURNS trigger
    LANGUAGE plpgsql
    SET search_path TO 'public', 'pg_temp'
    AS $_$
  declare v_named text := nullif(current_setting('levee.aggregate', true), '');
  declare v_old text;
  declare v_new text;
  declare v_version text;
  declare v_where text;
  begin
    if v_named is null then
      return case when tg_op = 'DELETE' then old else new end;
    end if;
    if tg_op = 'INSERT' then
      raise exception 'A versioned operation inserted a row of %, a new aggregate its caller''s version doesn''t cover.', tg_table_name
        using errcode = 'LVA02',
          hint = 'Fix: an IVersionedOperation changes the one root it names; one that creates is an operation of its own.';
    end if;
    v_old := tg_relid::oid::text || '/' || public.levee_aggregate_key(to_jsonb(old), tg_argv);
    v_new := case when tg_op = 'UPDATE' then tg_relid::oid::text || '/' || public.levee_aggregate_key(to_jsonb(new), tg_argv) else v_old end;
    if v_old <> v_named or v_new <> v_named then
      raise exception 'A versioned operation wrote a row of % besides the one aggregate its caller''s version covers.', tg_table_name
        using errcode = 'LVA02',
          hint = 'Fix: an IVersionedOperation changes the one root it names; what follows in another aggregate is an operation of its own, enqueued as a job in this one.';
    end if;
    if coalesce(current_setting('levee.aggregate_held', true), '') <> 'on' then
      select string_agg(format('t.%1$I = ($1).%1$I', c), ' and ') into v_where from unnest(tg_argv) c;
      execute format('select t.xmin::text from %s t where %s', tg_relid::regclass, v_where) into v_version using old;
      if v_version is distinct from current_setting('levee.expected', true) then
        raise exception '% changed since the operation''s caller read it.', tg_table_name using errcode = 'LVA01';
      end if;
      perform set_config('levee.aggregate_held', 'on', true);
    end if;
    return case when tg_op = 'DELETE' then old else new end;
  end $_$;


--
-- Name: levee_api_key_issue(uuid, text, bytea, text[], timestamp with time zone); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_api_key_issue(p_id uuid, p_prefix text, p_hash bytea, p_access text[], p_expires timestamp with time zone) RETURNS void
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_scope text := public.levee_api_key_scope();
  declare v_subject text := coalesce(current_setting('levee.subject', true), '');
  begin
    if v_subject = '' then
      raise exception 'An API key is issued by a caller' using errcode = '42501';
    end if;
    insert into public.levee_api_key (id, prefix, hash, scope_key, access, issued_by, expires_at)
      values (p_id, p_prefix, p_hash, v_scope, p_access, v_subject, p_expires);
  end $$;


--
-- Name: levee_api_key_list(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_api_key_list() RETURNS TABLE(id uuid, prefix text, access text[], issued_by text, issued_at timestamp with time zone, expires_at timestamp with time zone, revoked_at timestamp with time zone, last_used_at timestamp with time zone)
    LANGUAGE sql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ select k.id, k.prefix, k.access, k.issued_by, k.issued_at, k.expires_at, k.revoked_at, k.last_used_at
        from public.levee_api_key k
        where not public.levee_platform() and public.levee_scope() <> '' and k.scope_key = public.levee_scope()
        order by k.issued_at, k.id $$;


--
-- Name: levee_api_key_resolve(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_api_key_resolve(p_prefix text) RETURNS TABLE(id uuid, hash bytea, scope_key text, access text[], last_used_at timestamp with time zone)
    LANGUAGE sql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ select k.id, k.hash, k.scope_key, k.access, k.last_used_at from public.levee_api_key k
        where public.levee_api_key_resolver() and k.prefix = p_prefix
          and k.revoked_at is null and (k.expires_at is null or k.expires_at > now()) $$;


--
-- Name: levee_api_key_resolver(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_api_key_resolver() RETURNS boolean
    LANGUAGE sql STABLE
    SET search_path TO 'public', 'pg_temp'
    AS $$ select public.levee_platform() and coalesce(current_setting('levee.system', true), '') = 'on'
          and coalesce(current_setting('levee.subject', true), '') = 'levee.keys' $$;


--
-- Name: levee_api_key_revoke(uuid); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_api_key_revoke(p_id uuid) RETURNS boolean
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_scope text := public.levee_api_key_scope();
  begin
    update public.levee_api_key k set revoked_at = now() where k.id = p_id and k.scope_key = v_scope and k.revoked_at is null;
    return found;
  end $$;


--
-- Name: levee_api_key_scope(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_api_key_scope() RETURNS text
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    if public.levee_platform() or public.levee_scope() = '' then
      raise exception 'An API key is issued and revoked in a scope''s write' using errcode = '42501';
    end if;
    if current_setting('transaction_read_only') = 'on' then
      raise exception 'An API key is issued and revoked in a write' using errcode = '25006';
    end if;
    return public.levee_scope();
  end $$;


--
-- Name: levee_api_key_touch(uuid); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_api_key_touch(p_id uuid) RETURNS void
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    if not public.levee_api_key_resolver() then
      raise exception 'A key''s use is recorded by Levee''s key unit' using errcode = '42501';
    end if;
    update public.levee_api_key k set last_used_at = now()
      where k.id = p_id and (k.last_used_at is null or k.last_used_at < now() - interval '1 hour');
  end $$;


--
-- Name: levee_append_only(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_append_only() RETURNS trigger
    LANGUAGE plpgsql
    AS $$ begin raise exception '% is append-only', tg_table_name; end $$;


--
-- Name: levee_audit_write(uuid, text, text, text, jsonb); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_audit_write(p_id uuid, p_scope text, p_subject text, p_operation text, p_input jsonb) RETURNS void
    LANGUAGE sql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ select public.levee_audit_write(p_id, p_scope, p_subject, p_operation, p_input, '[]'::jsonb) $$;


--
-- Name: levee_audit_write(uuid, text, text, text, jsonb, jsonb); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_audit_write(p_id uuid, p_scope text, p_subject text, p_operation text, p_input jsonb, p_aggregates jsonb) RETURNS void
    LANGUAGE sql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ select public.levee_audit_write(p_id, p_scope, p_subject, p_operation, p_input, p_aggregates, jsonb_build_object()) $$;


--
-- Name: levee_audit_write(uuid, text, text, text, jsonb, jsonb, jsonb); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_audit_write(p_id uuid, p_scope text, p_subject text, p_operation text, p_input jsonb, p_aggregates jsonb, p_facts jsonb) RETURNS void
    LANGUAGE sql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
    insert into public.levee_audit (id, at, scope, subject, operation, input, result, subject_kind, entry, credential, trace_id, app_version, events, http,
        ui, parent, client)
      values (p_id, now(), p_scope, p_subject, p_operation, p_input, p_facts->'result', p_facts->>'subject_kind', p_facts->>'entry',
        p_facts->>'credential', p_facts->>'trace_id', p_facts->>'app_version', p_facts->'events', p_facts->'http', p_facts->'ui',
        nullif(substr(coalesce(current_setting('levee.parent_member', true), ''), 2), ''), p_facts->>'client');
    insert into public.levee_audit_aggregate (audit_id, scope, root_schema, root_table, root_id, version_from, version_to)
      select p_id, p_scope, a.root_schema, a.root_table, a.root_id, a.version_from, a.version_to
      from jsonb_to_recordset(p_aggregates) as a(root_schema text, root_table text, root_id text, version_from bigint, version_to bigint);
    insert into public.levee_audit_part (audit_id, seq, scope, root_schema, root_table, root_id, part_schema, part_table, part_id, change, changes)
      select p_id, p.seq, p_scope, a.root_schema, a.root_table, a.root_id, p.part_schema, p.part_table, p.part_id, p.change, p.changes
      from jsonb_to_recordset(p_aggregates) as a(root_schema text, root_table text, root_id text, parts jsonb)
      cross join lateral jsonb_to_recordset(coalesce(a.parts, '[]'::jsonb))
        as p(seq integer, part_schema text, part_table text, part_id text, change text, changes jsonb);
  $$;


--
-- Name: levee_billed_send_begin(uuid, text, text, text, text, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text) RETURNS uuid
    LANGUAGE sql
    AS $$ select public.levee_billed_send_begin(p_id, p_scope, p_subject, p_operation, p_provider, p_action, null, null, null) $$;


--
-- Name: levee_billed_send_begin(uuid, text, text, text, text, text, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text, p_connection text) RETURNS uuid
    LANGUAGE sql
    AS $$ select public.levee_billed_send_begin(p_id, p_scope, p_subject, p_operation, p_provider, p_action, p_connection, null, null) $$;


--
-- Name: levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text, p_connection text, p_retry_of uuid) RETURNS uuid
    LANGUAGE sql
    AS $$ select public.levee_billed_send_begin(p_id, p_scope, p_subject, p_operation, p_provider, p_action, p_connection, p_retry_of, null) $$;


--
-- Name: levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text, p_connection text, p_retry_of uuid, p_origin text) RETURNS uuid
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_scope text := public.levee_billed_send_scope();
  declare v_id uuid;
  begin
    if p_scope is distinct from v_scope then
      raise exception 'A billed send is recorded in its own transaction''s scope, not %', coalesce(p_scope, 'every scope''s') using errcode = '42501';
    end if;
    -- The id of the row the insert made, none when something skipped it (a trigger of anyone's): the send isn't made then.
    insert into public.levee_billed_send (id, at, scope, subject, operation, provider, action, connection, retry_of, origin)
      values (p_id, now(), v_scope, p_subject, p_operation, p_provider, p_action, p_connection, p_retry_of, p_origin)
      returning id into v_id;
    -- Counted in no read's generation: a read of the record (IBilledSends) keeps nothing, and a kept read that
    -- made the send isn't dropped by its own record.
    return v_id;
  end $$;


--
-- Name: levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, regclass, bigint); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text, p_connection text, p_retry_of uuid, p_job_table regclass, p_job bigint) RETURNS uuid
    LANGUAGE sql
    AS $$ select public.levee_billed_send_begin(p_id, p_scope, p_subject, p_operation, p_provider, p_action, p_connection, p_retry_of, null, p_job_table, p_job) $$;


--
-- Name: levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text, regclass, bigint); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text, p_connection text, p_retry_of uuid, p_origin text, p_job_table regclass, p_job bigint) RETURNS uuid
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_id uuid := public.levee_billed_send_begin(p_id, p_scope, p_subject, p_operation, p_provider, p_action, p_connection, p_retry_of, p_origin);
  begin
    update public.levee_billed_send set job_table = p_job_table, job_id = p_job where id = v_id;
    return v_id;
  end $$;


--
-- Name: levee_billed_send_end(uuid, text, integer, text, boolean, integer); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_billed_send_end(p_id uuid, p_outcome text, p_status integer, p_failure text, p_may_have_reached boolean, p_attempts integer) RETURNS boolean
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    update public.levee_billed_send
      set outcome = p_outcome, status = p_status, failure = p_failure, may_have_reached = p_may_have_reached, attempts = p_attempts,
        ended_at = clock_timestamp()
      where id = p_id and outcome is null and scope is not distinct from public.levee_billed_send_scope();
    return found;
  end $$;


--
-- Name: levee_billed_send_scope(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_billed_send_scope() RETURNS text
    LANGUAGE sql STABLE
    AS $$ select case when public.levee_platform() then null else public.levee_scope() end $$;


--
-- Name: levee_event_cursor_passes(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_event_cursor_passes() RETURNS trigger
    LANGUAGE plpgsql
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    if NEW.pass is not null then
      if coalesce(current_setting('levee.drain_passes', true), '') <> 'on' then
            raise exception 'The drain %''s cursor is in the middle of a pass, and a worker from before Levee 0.11.0 can''t read it', NEW.drain
              using hint = 'Fix: run every process that works the drains'' queue on Levee 0.11.0 or later. To go back to an earlier '
                || 'Levee, let a 0.11.0 worker end the pass first (events.md, The cursor).';
          end if;
    end if;
    return NEW;
  end $$;


--
-- Name: levee_event_replay_settle(text, text[], text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_event_replay_settle(p_drain text, p_event_ids text[], p_reason text) RETURNS void
    LANGUAGE sql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
    update public.levee_event_rejected r set reason = p_reason, at = now()
      from public.levee_event_replay q
      where p_reason is not null and q.drain = r.drain and q.event_id = r.event_id and r.drain = p_drain and r.event_id = any (p_event_ids);
    delete from public.levee_event_rejected r
      using public.levee_event_replay q
      where p_reason is null and q.drain = r.drain and q.event_id = r.event_id and r.drain = p_drain and r.event_id = any (p_event_ids);
    delete from public.levee_event_replay where drain = p_drain and event_id = any (p_event_ids);
  $$;


--
-- Name: levee_event_replay_take(text, text, integer); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_event_replay_take(p_drain text, p_source text, p_size integer) RETURNS TABLE(event_id text, event jsonb, fresh boolean)
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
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


--
-- Name: levee_feed_insert(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_feed_insert() RETURNS trigger
    LANGUAGE plpgsql
    AS $$ begin NEW.levee_txid := pg_catalog.pg_current_xact_id(); return NEW; end $$;


--
-- Name: levee_feed_kept(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_feed_kept() RETURNS trigger
    LANGUAGE plpgsql
    AS $$ begin raise exception '%''s levee_txid and key are kept as inserted: a row moved in the feed could sit behind a cursor', tg_table_name; end $$;


--
-- Name: levee_idempotency_claim(text, text, text, bytea, boolean); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_idempotency_claim(p_subject text, p_operation text, p_key text, p_hash bytea, p_replayable boolean) RETURNS jsonb
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_scope text := public.levee_scope();
  declare r record;
  begin
    loop
      delete from public.levee_idempotency i
        where i.scope = v_scope and i.subject = p_subject and i.operation = p_operation and i.key = p_key
          and i.expires_at <= clock_timestamp();
      -- Until it commits it holds no lifetime: one counts from when its result is kept.
      insert into public.levee_idempotency (scope, subject, operation, key, input_hash, expires_at, parent)
        values (v_scope, p_subject, p_operation, p_key, p_hash, 'infinity', public.levee_parent())
        on conflict do nothing;
      if found then
        return jsonb_build_object('state', 'claimed');
      end if;
      -- One read of the row: its result only when it may be replayed.
      select i.input_hash, case when p_replayable and i.parent is not distinct from public.levee_parent() then i.result end as result
        into r from public.levee_idempotency i
        where i.scope = v_scope and i.subject = p_subject and i.operation = p_operation and i.key = p_key;
      if found then
        return case when r.input_hash <> p_hash then jsonb_build_object('state', 'mismatch')
                    when r.result is null then jsonb_build_object('state', 'replayed')
                    else jsonb_build_object('state', 'kept', 'result', r.result) end;
      end if;
    end loop;
  end $$;


--
-- Name: levee_idempotency_complete(text, text, text, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_idempotency_complete(p_subject text, p_operation text, p_key text, p_result text) RETURNS void
    LANGUAGE sql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ update public.levee_idempotency set result = p_result, expires_at = 'infinity'
        where scope = public.levee_scope() and subject = p_subject and operation = p_operation and key = p_key $$;


--
-- Name: levee_idempotency_complete(text, text, text, text, interval); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_idempotency_complete(p_subject text, p_operation text, p_key text, p_result text, p_lifetime interval) RETURNS void
    LANGUAGE sql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ update public.levee_idempotency set result = p_result, expires_at = clock_timestamp() + p_lifetime
        where scope = public.levee_scope() and subject = p_subject and operation = p_operation and key = p_key $$;


--
-- Name: levee_idempotency_sweep_processes(regclass); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_idempotency_sweep_processes(p_jobs regclass) RETURNS void
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $_$
  declare v_table text;
  declare v_now timestamptz := clock_timestamp();
  begin
    select n.nspname || '.' || c.relname into v_table from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace
      where c.oid = p_jobs;
    if not exists (select 1 from public.levee_process_job_table t where t.job_table = p_jobs) then
      raise exception '% isn''t a job table the schema''s owner named for processes'' keys', v_table
        using hint = 'Run LeveeSchema.ProcessJobTable(''' || v_table || ''') as the owner, after Oxbow''s tables.';
    end if;
    if pg_catalog.row_security_active(p_jobs) then
      raise exception 'Row-level security hides rows of % from %, so a job it hides would read as gone', v_table, current_user
        using hint = 'Own the job table with the role that owns Levee''s functions, without forcing row-level security on it.';
    end if;
    execute format('delete from public.levee_idempotency i where (public.levee_platform() or i.scope = public.levee_scope()) '
      || 'and starts_with(i.key, $1) and not exists (select 1 from %s j where j.id = split_part(i.key, chr(31), 3)::bigint)', p_jobs)
      using 'process' || chr(31) || v_table || chr(31);
    delete from public.levee_idempotency i
      where (public.levee_platform() or i.scope = public.levee_scope()) and i.expires_at <= v_now;
    -- Quotas' windows long ended (0.9.0), where the schema keeps any and this function's owner may remove them.
    if to_regclass('public.levee_quota') is not null and has_table_privilege('public.levee_quota', 'delete') then
      delete from public.levee_quota q where q.expires_at <= v_now;
    end if;
    -- Invitations long ended go with them, where the schema keeps any, and once markers past their keeping.
    if public.levee_platform() and to_regprocedure('public.levee_invitation_sweep()') is not null then
      perform public.levee_invitation_sweep();
    end if;
    if public.levee_platform() and to_regprocedure('public.levee_once_sweep(regclass)') is not null then
      perform public.levee_once_sweep(p_jobs);
    end if;
  end $_$;


--
-- Name: levee_inbound_accept(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_accept(p_jobs regclass, p_id uuid, p_source text, p_namespace text, p_key_kind text, p_key text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_payload text, p_queue text, p_max_attempts integer) RETURNS jsonb
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    perform public.levee_inbound_guard();
    return public.levee_inbound_keep(p_jobs, p_id, p_source, p_namespace, p_key_kind, p_key, p_connection, p_subject, p_scope, p_parent,
      p_partition, p_payload, p_queue, p_max_attempts, 'webhook');
  end $$;


SET default_tablespace = '';

SET default_table_access_method = heap;

--
-- Name: levee_inbound; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_inbound (
    id uuid NOT NULL,
    source text NOT NULL,
    namespace text NOT NULL,
    key_kind text NOT NULL,
    event_key text NOT NULL,
    connection text NOT NULL,
    subject text NOT NULL,
    bound_scope text,
    bound_parent text,
    payload text,
    state text DEFAULT 'pending'::text NOT NULL,
    code text,
    reason text,
    job_table regclass,
    job_id bigint,
    attempts integer DEFAULT 0 NOT NULL,
    max_attempts integer NOT NULL,
    last_attempted_at timestamp with time zone,
    received_at timestamp with time zone DEFAULT clock_timestamp() NOT NULL,
    last_received_at timestamp with time zone DEFAULT clock_timestamp() NOT NULL,
    settled_at timestamp with time zone,
    via text DEFAULT 'webhook'::text NOT NULL,
    reopened integer DEFAULT 0 NOT NULL,
    bound_partition text,
    handed_to text,
    CONSTRAINT levee_inbound_binding CHECK (((bound_scope IS NULL) OR (bound_parent IS NULL))),
    CONSTRAINT levee_inbound_handed CHECK (((handed_to IS NULL) OR ((bound_scope IS NULL) AND (bound_parent IS NULL) AND (bound_partition IS NULL)))),
    CONSTRAINT levee_inbound_key_kind_check CHECK ((key_kind = ANY (ARRAY['vendor'::text, 'body_hash'::text]))),
    CONSTRAINT levee_inbound_max_attempts_check CHECK ((max_attempts > 0)),
    CONSTRAINT levee_inbound_partition CHECK (((bound_partition IS NULL) OR ((bound_scope IS NULL) AND (bound_parent IS NULL)))),
    CONSTRAINT levee_inbound_state_check CHECK ((state = ANY (ARRAY['pending'::text, 'processed'::text, 'failed'::text, 'refused'::text, 'rejected'::text]))),
    CONSTRAINT levee_inbound_via CHECK ((via = ANY (ARRAY['webhook'::text, 'poll'::text, 'socket'::text])))
);


--
-- Name: levee_inbound_attempt(public.levee_inbound, regclass, bigint, timestamp with time zone); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_attempt(p_receipt public.levee_inbound, p_jobs regclass, p_job bigint, p_attempted timestamp with time zone) RETURNS void
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $_$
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
  end $_$;


--
-- Name: levee_inbound_decide(uuid, text, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_decide(p_receipt uuid, p_step text, p_result text) RETURNS text
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    perform public.levee_inbound_guard();
    insert into public.levee_inbound_decision (receipt, step, result)
      select p_receipt, p_step, p_result where exists (select 1 from public.levee_inbound i where i.id = p_receipt and i.state = 'pending')
      on conflict do nothing;
    return (select d.result from public.levee_inbound_decision d where d.receipt = p_receipt and d.step = p_step);
  end $$;


--
-- Name: levee_inbound_decision(uuid, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_decision(p_receipt uuid, p_step text) RETURNS text
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    perform public.levee_inbound_guard();
    return (select d.result from public.levee_inbound_decision d where d.receipt = p_receipt and d.step = p_step);
  end $$;


--
-- Name: levee_inbound_enqueue(regclass, uuid, text, integer); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_enqueue(p_jobs regclass, p_receipt uuid, p_queue text, p_max_attempts integer) RETURNS bigint
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $_$
  declare v_job bigint;
  begin
    perform public.levee_job_end_hold_of(p_jobs);
    execute format('insert into %s (kind, args, queue, max_attempts) values ($1, $2, $3, $4) returning id', p_jobs)
      into v_job using 'levee_inbound', jsonb_build_object('receipt', p_receipt), p_queue, least(p_max_attempts + 3, 32767)::smallint;
    update public.levee_inbound set job_table = p_jobs, job_id = v_job where id = p_receipt;
    return v_job;
  end $_$;


--
-- Name: levee_inbound_guard(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_guard() RETURNS void
    LANGUAGE plpgsql STABLE
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    if coalesce(current_setting('levee.inbound', true), '') <> 'levee' then
      raise exception 'A vendor''s deliveries are written and read by Levee alone' using errcode = '42501';
    end if;
  end $$;


--
-- Name: levee_inbound_hand(uuid, regclass, bigint, timestamp with time zone, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_hand(p_receipt uuid, p_jobs regclass, p_job bigint, p_attempted timestamp with time zone, p_partition text) RETURNS text
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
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


--
-- Name: levee_inbound_hold(uuid, regclass, bigint, timestamp with time zone); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_hold(p_receipt uuid, p_jobs regclass, p_job bigint, p_attempted timestamp with time zone) RETURNS void
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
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


--
-- Name: levee_inbound_keep(regclass, uuid, text, text, text, text, text, text, text, text, text, text, text, integer, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_keep(p_jobs regclass, p_id uuid, p_source text, p_namespace text, p_key_kind text, p_key text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_payload text, p_queue text, p_max_attempts integer, p_via text) RETURNS jsonb
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_id uuid;
  begin
    insert into public.levee_inbound (id, source, namespace, key_kind, event_key, connection, subject, bound_scope, bound_parent,
      bound_partition, payload, max_attempts, via)
      values (p_id, p_source, p_namespace, p_key_kind, p_key, p_connection, p_subject, p_scope, p_parent, p_partition, p_payload, p_max_attempts, p_via)
      on conflict (source, namespace, key_kind, event_key) do nothing
      returning id into v_id;
    if v_id is not null then
      perform public.levee_inbound_enqueue(p_jobs, v_id, p_queue, p_max_attempts);
      return jsonb_build_object('id', v_id, 'duplicate', false, 'reopened', false);
    end if;
    update public.levee_inbound i set payload = p_payload, via = p_via, connection = p_connection, subject = p_subject,
        bound_scope = p_scope, bound_parent = p_parent, bound_partition = p_partition, state = 'pending', attempts = 0, max_attempts = p_max_attempts, code = null,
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
        p_partition, p_payload, p_queue, p_max_attempts, p_via);
    end if;
    return jsonb_build_object('id', v_id, 'duplicate', true, 'reopened', false);
  end $$;


--
-- Name: levee_inbound_list(text, timestamp with time zone, integer); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_list(p_source text, p_since timestamp with time zone, p_take integer) RETURNS SETOF jsonb
    LANGUAGE sql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ select to_jsonb(r) - 'payload' || jsonb_build_object('replayable', r.state not in ('pending', 'processed') and r.payload is not null)
        from public.levee_inbound r
        where r.source = p_source and r.last_received_at >= p_since and public.levee_inbound_visible(r)
        order by r.received_at, r.id
        limit greatest(p_take, 0) $$;


--
-- Name: levee_inbound_load(regclass, bigint, timestamp with time zone); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_load(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone) RETURNS jsonb
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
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


--
-- Name: levee_inbound_poll_accept(regclass, text, text, uuid, text, text, jsonb, text, text, text, text, text, text, integer); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_poll_accept(p_jobs regclass, p_source text, p_namespace text, p_claim uuid, p_from text, p_next text, p_events jsonb, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text, p_max_attempts integer) RETURNS jsonb
    LANGUAGE sql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ select public.levee_inbound_poll_accept(p_jobs, p_source, p_namespace, '', p_claim, p_from, p_next, null, p_events, p_connection, p_subject,
    p_scope, p_parent, p_partition, p_queue, p_max_attempts) $$;


--
-- Name: levee_inbound_poll_accept(regclass, text, text, text, uuid, text, text, interval, jsonb, text, text, text, text, text, text, integer); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_poll_accept(p_jobs regclass, p_source text, p_namespace text, p_child text, p_claim uuid, p_from text, p_next text, p_wait interval, p_events jsonb, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text, p_max_attempts integer) RETURNS jsonb
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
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
        p_scope, p_parent, p_partition, e ->> 'payload', p_queue, p_max_attempts, 'poll');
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


--
-- Name: levee_inbound_poll_claim(text, text, text, interval); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_poll_claim(p_source text, p_namespace text, p_connection text, p_lease interval) RETURNS jsonb
    LANGUAGE sql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ select public.levee_inbound_poll_claim(p_source, p_namespace, '', p_connection, p_lease) $$;


--
-- Name: levee_inbound_poll_claim(text, text, text, text, interval); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_poll_claim(p_source text, p_namespace text, p_child text, p_connection text, p_lease interval) RETURNS jsonb
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare r public.levee_inbound_cursor;
  begin
    perform public.levee_inbound_poll_guard();
    insert into public.levee_inbound_cursor (source, namespace, child, connection) values (p_source, p_namespace, p_child, p_connection)
      on conflict do nothing;
    select * into r from public.levee_inbound_cursor c where c.source = p_source and c.namespace = p_namespace and c.child = p_child
      for update skip locked;
    if not found or r.claimed_until > clock_timestamp() or r.next_at > clock_timestamp() then
      return null;
    end if;
    update public.levee_inbound_cursor c set claim = gen_random_uuid(), claimed_until = clock_timestamp() + p_lease
      where c.source = p_source and c.namespace = p_namespace and c.child = p_child returning * into r;
    return jsonb_build_object('claim', r.claim, 'cursor', r.cursor);
  end $$;


--
-- Name: levee_inbound_poll_cursors(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_poll_cursors(p_source text) RETURNS SETOF jsonb
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    perform public.levee_inbound_poll_guard();
    return query select jsonb_build_object('namespace', c.namespace, 'child', c.child, 'version', c.xmin::text)
      from public.levee_inbound_cursor c where c.source = p_source order by c.namespace, c.child;
  end $$;


--
-- Name: levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], interval); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_poll_due(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_connections text[], p_dead text[], p_dead_versions text[], p_stale interval) RETURNS SETOF text
    LANGUAGE sql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
    select d ->> 'namespace' from public.levee_inbound_poll_due(p_jobs, p_source, p_queue, p_namespaces,
      array_fill(''::text, array[cardinality(p_namespaces)]), p_connections, array_fill(''::text, array[cardinality(p_namespaces)]),
      p_dead, array_fill(''::text, array[cardinality(p_dead)]), p_dead_versions, p_stale) d
  $$;


--
-- Name: levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], text[], text[], text[], interval); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_poll_due(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_children text[], p_connections text[], p_roots text[], p_dead text[], p_dead_children text[], p_dead_versions text[], p_stale interval) RETURNS SETOF jsonb
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $_$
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
  end $_$;


--
-- Name: levee_inbound_poll_guard(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_poll_guard() RETURNS void
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    perform public.levee_inbound_guard();
    if not public.levee_platform() then
      raise exception 'A vendor''s polls are kept by Levee alone' using errcode = '42501';
    end if;
  end $$;


--
-- Name: levee_inbound_cursor; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_inbound_cursor (
    source text NOT NULL,
    namespace text NOT NULL,
    connection text NOT NULL,
    cursor text,
    claim uuid,
    claimed_until timestamp with time zone,
    failures integer DEFAULT 0 NOT NULL,
    next_at timestamp with time zone,
    at timestamp with time zone DEFAULT clock_timestamp() NOT NULL,
    child text DEFAULT ''::text NOT NULL
);


--
-- Name: levee_inbound_poll_held(text, text, text, uuid, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_poll_held(p_source text, p_namespace text, p_child text, p_claim uuid, p_from text) RETURNS public.levee_inbound_cursor
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare r public.levee_inbound_cursor;
  begin
    select * into r from public.levee_inbound_cursor c where c.source = p_source and c.namespace = p_namespace and c.child = p_child
      for update;
    if not found or r.claim is distinct from p_claim or r.claimed_until <= clock_timestamp() or r.cursor is distinct from p_from then
      return null;
    end if;
    return r;
  end $$;


--
-- Name: levee_inbound_poll_refused(text, text, uuid, text, interval); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_poll_refused(p_source text, p_namespace text, p_claim uuid, p_from text, p_every interval) RETURNS boolean
    LANGUAGE sql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ select public.levee_inbound_poll_refused(p_source, p_namespace, '', p_claim, p_from, p_every) $$;


--
-- Name: levee_inbound_poll_refused(text, text, text, uuid, text, interval); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_poll_refused(p_source text, p_namespace text, p_child text, p_claim uuid, p_from text, p_every interval) RETURNS boolean
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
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


--
-- Name: levee_inbound_poll_release(text, text, uuid); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_poll_release(p_source text, p_namespace text, p_claim uuid) RETURNS void
    LANGUAGE sql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ select public.levee_inbound_poll_release(p_source, p_namespace, '', p_claim) $$;


--
-- Name: levee_inbound_poll_release(text, text, text, uuid); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_poll_release(p_source text, p_namespace text, p_child text, p_claim uuid) RETURNS void
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    perform public.levee_inbound_poll_guard();
    update public.levee_inbound_cursor c set claim = null, claimed_until = null
      where c.source = p_source and c.namespace = p_namespace and c.child = p_child and c.claim = p_claim;
  end $$;


--
-- Name: levee_inbound_replay(uuid, regclass, jsonb); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_replay(p_receipt uuid, p_jobs regclass, p_queues jsonb) RETURNS text
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare r public.levee_inbound;
  begin
    -- Held to the caller before anything is locked: another scope's delivery is neither seen nor held up.
    select * into r from public.levee_inbound i
      where i.id = p_receipt and (public.levee_platform() or (i.bound_scope is not null and i.bound_scope = public.levee_scope())
        or (i.bound_partition is not null and public.levee_scope() <> ''
            and i.bound_partition = split_part(public.levee_scope(), ':', 1)))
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
    update public.levee_inbound i set state = 'pending', attempts = 0, code = null, reason = null, settled_at = null, last_attempted_at = null
      where i.id = r.id;
    perform public.levee_inbound_enqueue(p_jobs, r.id, coalesce(p_queues ->> r.source, 'default'), r.max_attempts);
    return 'replayed';
  end $$;


--
-- Name: levee_inbound_requeue(uuid, regclass, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_requeue(p_receipt uuid, p_jobs regclass, p_queue text) RETURNS text
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $_$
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
  end $_$;


--
-- Name: levee_inbound_settle(regclass, bigint, timestamp with time zone, text, text, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_settle(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone, p_state text, p_code text, p_reason text) RETURNS void
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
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


--
-- Name: levee_inbound_socket_accept(regclass, text, text, uuid, text, text, uuid, text, text, text, text, text, text, text, text, integer); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_socket_accept(p_jobs regclass, p_source text, p_namespace text, p_claim uuid, p_from text, p_next text, p_id uuid, p_key text, p_payload text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text, p_max_attempts integer) RETURNS jsonb
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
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
      p_partition, p_payload, p_queue, p_max_attempts, 'socket');
    if p_next is not null then
      update public.levee_inbound_socket c set cursor = p_next, at = clock_timestamp() where c.source = p_source and c.namespace = p_namespace;
    end if;
    return v_kept || jsonb_build_object('held', true);
  end $$;


--
-- Name: levee_inbound_socket_due(regclass, text, text, text[], text[], text[], text[], interval, interval); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_socket_due(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_connections text[], p_dead text[], p_dead_versions text[], p_lead interval, p_stale interval) RETURNS SETOF text
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $_$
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
  end $_$;


--
-- Name: levee_inbound_socket_fence(text, text, uuid); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_socket_fence(p_source text, p_namespace text, p_claim uuid) RETURNS void
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare r public.levee_inbound_socket;
  begin
    perform public.levee_inbound_guard();
    select * into r from public.levee_inbound_socket c where c.source = p_source and c.namespace = p_namespace for share;
    if not found or not coalesce(r.claim = p_claim and r.claimed_until > clock_timestamp(), false) then
      raise exception 'The held socket''s claim % is no longer the one held', p_claim using errcode = 'LVJ01';
    end if;
  end $$;


--
-- Name: levee_inbound_socket_guard(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_socket_guard() RETURNS void
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    perform public.levee_inbound_guard();
    if not public.levee_platform() then
      raise exception 'A vendor''s held sockets are kept by Levee alone' using errcode = '42501';
    end if;
  end $$;


--
-- Name: levee_inbound_socket; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_inbound_socket (
    source text NOT NULL,
    namespace text NOT NULL,
    connection text NOT NULL,
    claim uuid,
    claimed_until timestamp with time zone,
    taken_at timestamp with time zone,
    held_until timestamp with time zone,
    cursor text,
    at timestamp with time zone DEFAULT clock_timestamp() NOT NULL
);


--
-- Name: levee_inbound_socket_held(text, text, uuid); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_socket_held(p_source text, p_namespace text, p_claim uuid) RETURNS public.levee_inbound_socket
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare r public.levee_inbound_socket;
  begin
    select * into r from public.levee_inbound_socket c where c.source = p_source and c.namespace = p_namespace for update;
    if not found or r.claim is null or r.claim is distinct from p_claim or r.claimed_until <= clock_timestamp() then
      return null;
    end if;
    return r;
  end $$;


--
-- Name: levee_inbound_socket_holders(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_socket_holders(p_source text) RETURNS SETOF jsonb
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    perform public.levee_inbound_socket_guard();
    return query select jsonb_build_object('namespace', c.namespace, 'connection', c.connection, 'claim', c.claim, 'taken_at', c.taken_at,
        'claimed_until', c.claimed_until, 'version', c.xmin::text)
      from public.levee_inbound_socket c where c.source = p_source order by c.namespace;
  end $$;


--
-- Name: levee_inbound_socket_release(text, text, uuid); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_socket_release(p_source text, p_namespace text, p_claim uuid) RETURNS void
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    perform public.levee_inbound_socket_guard();
    update public.levee_inbound_socket c set claim = null, claimed_until = null, at = clock_timestamp()
      where c.source = p_source and c.namespace = p_namespace and c.claim = p_claim;
  end $$;


--
-- Name: levee_inbound_socket_renew(text, text, uuid, interval); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_socket_renew(p_source text, p_namespace text, p_claim uuid, p_lease interval) RETURNS timestamp with time zone
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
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


--
-- Name: levee_inbound_socket_take(text, text, text, uuid, interval, interval); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_socket_take(p_source text, p_namespace text, p_connection text, p_over uuid, p_lease interval, p_term interval) RETURNS jsonb
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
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


--
-- Name: levee_inbound_stranded(regclass, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_stranded(p_jobs regclass, p_source text) RETURNS SETOF uuid
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $_$
  begin
    perform public.levee_inbound_guard();
    if not public.levee_platform() then
      raise exception 'A vendor''s stranded deliveries are read by Levee alone' using errcode = '42501';
    end if;
    perform public.levee_job_end_hold_of(p_jobs);
    return query execute format('select i.id from public.levee_inbound i where i.state = ''pending'' and i.job_table = $1 and i.source = $2 '
      || 'and not exists (select 1 from %s j where j.id = i.job_id and j.state::text not in (''completed'', ''cancelled'', ''discarded'')) '
      || 'order by i.received_at, i.id', p_jobs) using p_jobs, p_source;
  end $_$;


--
-- Name: levee_inbound_sweep(text, interval, interval); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_sweep(p_source text, p_retain interval, p_replay interval) RETURNS void
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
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


--
-- Name: levee_inbound_visible(public.levee_inbound); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_inbound_visible(r public.levee_inbound) RETURNS boolean
    LANGUAGE sql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ select public.levee_platform()
           or (r.bound_scope is not null and r.bound_scope = public.levee_scope())
           or (r.bound_partition is not null and public.levee_scope() <> ''
               and r.bound_partition = split_part(public.levee_scope(), ':', 1))
           or (r.bound_parent is not null and public.levee_parent_level() and r.bound_parent = public.levee_parent()) $$;


--
-- Name: levee_invitation_accept(text[], text[], text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_invitation_accept(p_addresses text[], p_roles text[], p_top text) RETURNS TABLE(o_role text, o_joined boolean)
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_partition text := public.levee_membership_joining('invited');
  declare v_subject text := current_setting('levee.subject', true);
  -- Pinned by their own row: a role their parent's membership alone gives holds no row of the partition's.
  declare v_pinned boolean := coalesce(current_setting('levee.member', true), '') = '=' || v_partition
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
      perform public.levee_membership_turn(v_partition);
    end if;
    select m.role into v_role from public.levee_membership m where m.partition = v_partition and m.subject = v_subject for share;
    if v_role is not null then
      update public.levee_invitation i set state = 'accepted', ended_at = clock_timestamp(), ended_by = v_subject
        where i.partition = v_partition and i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending'
          and i.expires_at > clock_timestamp();
      perform set_config('levee.member', '=' || v_partition, true);
      return query select v_role, false;
      return;
    end if;
    select i.id, i.role into v_id, v_invited from public.levee_invitation i
      where i.partition = v_partition and i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending'
        and i.expires_at > clock_timestamp() and i.role = any (p_roles)
      order by array_position(p_roles, i.role), i.invited_at desc limit 1 for update;
    if v_id is null then
      raise exception 'No invitation to the partition % names the caller', v_partition using errcode = 'LV003';
    end if;
    insert into public.levee_membership (partition, subject, role) values (v_partition, v_subject, v_invited);
    if not public.levee_membership_top_held(v_partition, p_top) then
      raise exception 'The partition would have no %', p_top using errcode = 'LV001';
    end if;
    update public.levee_invitation i set state = 'accepted', ended_at = clock_timestamp(), ended_by = v_subject
      where i.partition = v_partition and i.canonical = any (p_addresses) and i.state = 'pending' and i.expires_at > clock_timestamp();
    perform set_config('levee.member', '=' || v_partition, true);
    return query select v_invited, true;
  end $$;


--
-- Name: levee_invitation_decline(uuid, text[]); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_invitation_decline(p_id uuid, p_addresses text[]) RETURNS boolean
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    perform public.levee_invitation_own(true);
    update public.levee_invitation i set state = 'declined', ended_at = now(), ended_by = current_setting('levee.subject', true)
      where i.id = p_id and i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending' and i.expires_at > now();
    return found;
  end $$;


--
-- Name: levee_invitation_invite(uuid, text, text, text, timestamp with time zone); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_invitation_invite(p_id uuid, p_address text, p_canonical text, p_role text, p_expires timestamp with time zone) RETURNS TABLE(o_id uuid, o_invited_at timestamp with time zone)
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_partition text := public.levee_invitation_partition(true);
  declare v_subject text := coalesce(current_setting('levee.subject', true), '');
  begin
    if v_subject = '' or coalesce(p_role, '') = '' or coalesce(p_canonical, '') = '' or p_expires is null then
      raise exception 'An invitation names its caller, an address, a role and its expiry' using errcode = '22023';
    end if;
    delete from public.levee_invitation i where i.ctid = any (array(
      select o.ctid from public.levee_invitation o
      where coalesce(o.ended_at, o.expires_at) < now() - interval '30 days' limit 100 for update skip locked));
    return query
      with invited as (
        insert into public.levee_invitation as i (id, partition, address, canonical, role, invited_by, expires_at)
          values (p_id, v_partition, p_address, p_canonical, p_role, v_subject, p_expires)
          on conflict (partition, canonical) where state = 'pending' do update
            set address = excluded.address, role = excluded.role, invited_by = excluded.invited_by, invited_at = now(),
              expires_at = excluded.expires_at
          returning i.id, i.invited_at)
      select invited.id, invited.invited_at from invited;
  end $$;


--
-- Name: levee_invitation_list(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_invitation_list() RETURNS TABLE(id uuid, address text, role text, invited_by text, invited_at timestamp with time zone, expires_at timestamp with time zone, state text, ended_at timestamp with time zone)
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_partition text := public.levee_invitation_partition(false);
  begin
    return query select i.id, i.address, i.role, i.invited_by, i.invited_at, i.expires_at,
        case when i.state = 'pending' and i.expires_at <= now() then 'expired' else i.state end, i.ended_at
      from public.levee_invitation i where i.partition = v_partition
      order by i.invited_at desc, i.id;
  end $$;


--
-- Name: levee_invitation_mine(text[]); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_invitation_mine(p_addresses text[]) RETURNS TABLE(id uuid, partition text, role text, expires_at timestamp with time zone)
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    perform public.levee_invitation_own(false);
    return query select i.id, i.partition, i.role, i.expires_at from public.levee_invitation i
      where i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending' and i.expires_at > now()
      order by i.invited_at desc, i.id;
  end $$;


--
-- Name: levee_invitation_own(boolean); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_invitation_own(p_write boolean) RETURNS void
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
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


--
-- Name: levee_invitation_partition(boolean); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_invitation_partition(p_write boolean) RETURNS text
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    if public.levee_platform() or public.levee_scope() = '' then
      raise exception 'An invitation is a partition''s' using errcode = '42501';
    end if;
    if p_write and current_setting('transaction_read_only') = 'on' then
      raise exception 'An invitation is changed in a write' using errcode = '25006';
    end if;
    return split_part(public.levee_scope(), ':', 1);
  end $$;


--
-- Name: levee_invitation_revoke(uuid); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_invitation_revoke(p_id uuid) RETURNS boolean
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_partition text := public.levee_invitation_partition(true);
  begin
    update public.levee_invitation i set state = 'revoked', ended_at = now(), ended_by = coalesce(current_setting('levee.subject', true), '')
      where i.id = p_id and i.partition = v_partition and i.state = 'pending';
    return found;
  end $$;


--
-- Name: levee_invitation_slot(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_invitation_slot(p_canonical text) RETURNS uuid
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_partition text := public.levee_invitation_partition(true);
  declare v_id uuid;
  begin
    perform pg_advisory_xact_lock(hashtextextended('levee_invitation:' || v_partition || ':' || coalesce(p_canonical, ''), 0));
    -- Held until the transaction ends, so no accept, revoke or decline ends it before it's refreshed.
    select i.id into v_id from public.levee_invitation i where i.partition = v_partition and i.canonical = p_canonical and i.state = 'pending'
      for update;
    return v_id;
  end $$;


--
-- Name: levee_invitation_sweep(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_invitation_sweep() RETURNS integer
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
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


--
-- Name: levee_job_end; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_job_end (
    job_table regclass NOT NULL,
    job_id bigint NOT NULL,
    state text NOT NULL,
    scope text NOT NULL,
    platform boolean NOT NULL,
    subject text NOT NULL,
    system boolean NOT NULL,
    caller_scope text,
    credential text,
    ended text,
    error_code text,
    error_kind text,
    attempts integer,
    may_have_reached boolean,
    discard text,
    discard_input text,
    sealed boolean DEFAULT false NOT NULL,
    refused text,
    at timestamp with time zone DEFAULT clock_timestamp() NOT NULL,
    settled_at timestamp with time zone,
    member boolean DEFAULT false NOT NULL,
    access jsonb,
    guest boolean DEFAULT false NOT NULL,
    bound jsonb,
    CONSTRAINT levee_job_end_state_check CHECK ((state = ANY (ARRAY['succeeded'::text, 'pending_discard'::text, 'discarded'::text, 'discard_refused'::text])))
);


--
-- Name: levee_job_end_caller(public.levee_job_end); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_job_end_caller(e public.levee_job_end) RETURNS boolean
    LANGUAGE sql STABLE
    SET search_path TO 'public', 'pg_temp'
    AS $$ select e.subject = current_setting('levee.subject', true) and e.system = (coalesce(current_setting('levee.system', true), '') = 'on')
           and e.scope = public.levee_scope() and e.platform = public.levee_platform() $$;


--
-- Name: levee_job_end_decide(regclass, bigint, timestamp with time zone, text, text, text, integer, boolean, text, text, boolean, text, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_job_end_decide(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone, p_ended text, p_code text, p_kind text, p_attempts integer, p_reached boolean, p_discard text, p_input text, p_sealed boolean, p_caller_scope text, p_credential text) RETURNS jsonb
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_reached boolean;
  begin
    perform public.levee_job_end_guard('levee');
    perform public.levee_job_end_held(p_jobs, p_job, p_attempted);
    v_reached := public.levee_job_end_reached_of(p_jobs, p_job);
    if v_reached is distinct from p_reached then
      raise exception 'Job %''s sends changed while its end was decided', p_job using errcode = '40001';
    end if;
    insert into public.levee_job_end (job_table, job_id, state, scope, platform, subject, system, caller_scope, credential, ended, error_code,
      error_kind, attempts, may_have_reached, discard, discard_input, sealed, member, access, guest, bound)
      values (p_jobs, p_job, 'pending_discard', public.levee_scope(), public.levee_platform(), current_setting('levee.subject', true),
        coalesce(current_setting('levee.system', true), '') = 'on', p_caller_scope, p_credential, p_ended, p_code, p_kind, p_attempts, v_reached,
        p_discard, p_input, p_sealed, coalesce(current_setting('levee.membered', true), '') = 'on',
        nullif(coalesce(current_setting('levee.access', true), ''), '')::jsonb, coalesce(current_setting('levee.guest', true), '') = 'on',
        nullif(coalesce(current_setting('levee.job_bound', true), ''), '')::jsonb)
      on conflict do nothing;
    return (select to_jsonb(e) from public.levee_job_end e where e.job_table = p_jobs and e.job_id = p_job);
  end $$;


--
-- Name: levee_job_end_delivered(regclass, bigint); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_job_end_delivered(p_jobs regclass, p_job bigint) RETURNS void
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    perform public.levee_job_end_guard(p_job || '@' || p_jobs::oid);
    update public.levee_job_end e set state = 'discarded', settled_at = clock_timestamp()
      where e.job_table = p_jobs and e.job_id = p_job and e.state = 'pending_discard' and public.levee_job_end_caller(e);
    if not found then
      raise exception 'Job %''s discard isn''t pending for this caller', p_job using errcode = 'LVJ01';
    end if;
  end $$;


--
-- Name: levee_job_end_find(regclass, bigint); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_job_end_find(p_jobs regclass, p_job bigint) RETURNS jsonb
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    perform public.levee_job_end_guard('levee');
    return (select to_jsonb(e) from public.levee_job_end e where e.job_table = p_jobs and e.job_id = p_job);
  end $$;


--
-- Name: levee_job_end_guard(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_job_end_guard(p_mark text) RETURNS void
    LANGUAGE plpgsql STABLE
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    if coalesce(current_setting('levee.job_end', true), '') <> p_mark then
      raise exception 'A job''s end is written and read by Levee alone' using errcode = '42501';
    end if;
  end $$;


--
-- Name: levee_job_end_held(regclass, bigint, timestamp with time zone); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_job_end_held(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone) RETURNS void
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $_$
  declare v_final boolean;
  begin
    if p_attempted is not null then
      perform public.levee_job_end_hold(p_jobs, p_job, p_attempted);
      return;
    end if;
    perform public.levee_job_end_hold_of(p_jobs);
    execute format('select state::text in (''cancelled'', ''discarded'') and public.levee_oxbow_runs_as(kind, '
      || 'public.levee_oxbow_caller(kind, args, metadata), false) from %s where id = $1', p_jobs) into v_final using p_job;
    if not coalesce(v_final, false) then
      raise exception 'Job % isn''t one of this caller''s Oxbow ended: its end is its run''s', p_job using errcode = 'LVJ01';
    end if;
  end $_$;


--
-- Name: levee_job_end_hold(regclass, bigint, timestamp with time zone); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_job_end_hold(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone) RETURNS void
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $_$ begin execute format('select public.%I($1, $2)', public.levee_job_end_hold_of(p_jobs)) using p_job, p_attempted; end $_$;


--
-- Name: levee_job_end_hold_of(regclass); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_job_end_hold_of(p_jobs regclass) RETURNS text
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_schema text;
  declare v_name text;
  begin
    select n.nspname, c.relname into v_schema, v_name from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace
      where c.oid = p_jobs;
    if v_schema is distinct from 'public' or right(v_name, 3) <> 'job'
       or not exists (select 1 from public.levee_process_job_table t where t.job_table = p_jobs) then
      raise exception '% isn''t a job table the schema''s owner named', p_jobs
        using hint = 'Run LeveeSchema.ProcessJobTable(''' || p_jobs::text || ''') as the owner, after Oxbow''s tables.';
    end if;
    if pg_catalog.row_security_active(p_jobs) then
      raise exception 'Row-level security hides rows of % from %, so a job it hides would read as gone', p_jobs, current_user
        using hint = 'Own the job table with the role that owns Levee''s functions, without forcing row-level security on it.';
    end if;
    return 'levee_' || left(v_name, -3) || 'hold_attempt';
  end $$;


--
-- Name: levee_job_end_reach(regclass, bigint, timestamp with time zone); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_job_end_reach(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone) RETURNS void
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    perform public.levee_job_end_guard('levee');
    perform public.levee_job_end_hold(p_jobs, p_job, p_attempted);
    insert into public.levee_job_reached (job_table, job_id) values (p_jobs, p_job) on conflict do nothing;
  end $$;


--
-- Name: levee_job_end_reached(regclass, bigint, timestamp with time zone); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_job_end_reached(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone) RETURNS boolean
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    perform public.levee_job_end_guard('levee');
    perform public.levee_job_end_held(p_jobs, p_job, p_attempted);
    return public.levee_job_end_reached_of(p_jobs, p_job);
  end $$;


--
-- Name: levee_job_end_reached_of(regclass, bigint); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_job_end_reached_of(p_jobs regclass, p_job bigint) RETURNS boolean
    LANGUAGE sql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ select coalesce((select bool_or(b.outcome is null or (b.may_have_reached and b.failure is distinct from 'provider.credential_refused'))
        from public.levee_billed_send b where b.job_table = p_jobs and b.job_id = p_job), false)
        or exists (select 1 from public.levee_once o where o.job_table = p_jobs and o.job_id = p_job
          and (o.state = 'landed' or (o.state = 'pending' and o.handed_at is not null)))
        or exists (select 1 from public.levee_job_reached r where r.job_table = p_jobs and r.job_id = p_job) $$;


--
-- Name: levee_job_end_refuse(regclass, bigint, timestamp with time zone, text, text, boolean, text, boolean, text, text, text, text, text, integer); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_job_end_refuse(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone, p_refused text, p_scope text, p_platform boolean, p_subject text, p_system boolean, p_caller_scope text, p_credential text, p_ended text, p_code text, p_kind text, p_attempts integer) RETURNS void
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $_$
  declare v_held boolean;
  begin
    perform public.levee_job_end_guard('levee');
    if not public.levee_platform() then
      raise exception 'A job''s discard is refused by Levee alone' using errcode = '42501';
    end if;
    if p_attempted is not null then
      perform public.levee_job_end_hold_of(p_jobs);
      execute format('select true from %s where id = $1 and state = ''running'' and attempted_at = $2 for share', p_jobs)
        into v_held using p_job, p_attempted;
      if v_held is null then
        raise exception 'Job %''s attempt from % is no longer the one running', p_job, p_attempted using errcode = 'LVJ01';
      end if;
    end if;
    update public.levee_job_end e set state = 'discard_refused', refused = p_refused, settled_at = clock_timestamp()
      where e.job_table = p_jobs and e.job_id = p_job and e.state = 'pending_discard';
    if not found then
      insert into public.levee_job_end (job_table, job_id, state, scope, platform, subject, system, caller_scope, credential, ended,
        error_code, error_kind, attempts, refused, settled_at)
        values (p_jobs, p_job, 'discard_refused', p_scope, p_platform, p_subject, p_system, p_caller_scope, p_credential, p_ended, p_code,
          p_kind, p_attempts, p_refused, clock_timestamp())
        on conflict do nothing;
    end if;
  end $_$;


--
-- Name: levee_job_end_stranded(regclass); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_job_end_stranded(p_jobs regclass) RETURNS SETOF jsonb
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $_$
  begin
    perform public.levee_job_end_guard('levee');
    if not public.levee_platform() then
      raise exception 'A job''s stranded ends are read by Levee alone' using errcode = '42501';
    end if;
    perform public.levee_job_end_hold_of(p_jobs);
    return query execute format('select to_jsonb(e) from public.levee_job_end e where e.job_table = $1 and e.state = ''pending_discard'' '
      || 'and not exists (select 1 from %s j where j.id = e.job_id and j.state::text not in (''completed'', ''cancelled'', ''discarded'')) '
      || 'order by e.at, e.job_id', p_jobs) using p_jobs;
  end $_$;


--
-- Name: levee_job_end_succeed(regclass, bigint, timestamp with time zone); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_job_end_succeed(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone) RETURNS void
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_state text;
  begin
    perform public.levee_job_end_hold(p_jobs, p_job, p_attempted);
    insert into public.levee_job_end (job_table, job_id, state, scope, platform, subject, system, settled_at)
      values (p_jobs, p_job, 'succeeded', public.levee_scope(), public.levee_platform(), current_setting('levee.subject', true),
        coalesce(current_setting('levee.system', true), '') = 'on', clock_timestamp())
      on conflict do nothing;
    if not found then
      select e.state into v_state from public.levee_job_end e where e.job_table = p_jobs and e.job_id = p_job;
      if v_state <> 'succeeded' then
        raise exception 'Job %''s end was decided already (%)', p_job, v_state using errcode = 'LVJ01';
      end if;
    end if;
  end $$;


--
-- Name: levee_job_end_sweep(regclass); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_job_end_sweep(p_jobs regclass) RETURNS void
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $_$
  begin
    perform public.levee_job_end_guard('levee');
    if not public.levee_platform() then
      raise exception 'A job''s ends are swept by Levee alone' using errcode = '42501';
    end if;
    perform public.levee_job_end_hold_of(p_jobs);
    execute format('delete from public.levee_job_end e where e.job_table = $1 and e.state <> ''pending_discard'' '
      || 'and not exists (select 1 from %s j where j.id = e.job_id)', p_jobs) using p_jobs;
    -- A mark is read as long as the job may run or end: kept until its row is gone and no end of it waits to be sent.
    execute format('delete from public.levee_job_reached r where r.job_table = $1 '
      || 'and not exists (select 1 from %s j where j.id = r.job_id) '
      || 'and not exists (select 1 from public.levee_job_end e where e.job_table = r.job_table and e.job_id = r.job_id and e.state = ''pending_discard'')',
      p_jobs) using p_jobs;
  end $_$;


--
-- Name: levee_job_end_take(regclass, bigint); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_job_end_take(p_jobs regclass, p_job bigint) RETURNS boolean
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    perform public.levee_job_end_guard(p_job || '@' || p_jobs::oid);
    perform 1 from public.levee_job_end e
      where e.job_table = p_jobs and e.job_id = p_job and e.state = 'pending_discard' and public.levee_job_end_caller(e) for update;
    return found;
  end $$;


--
-- Name: levee_key_spelled(text, regtype, boolean); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_key_spelled(p_key text, p_type regtype, p_deterministic boolean) RETURNS text
    LANGUAGE plpgsql STABLE
    SET search_path TO 'public', 'pg_temp'
    AS $_$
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
  end $_$;


--
-- Name: levee_membership_found(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_membership_found(p_top text) RETURNS TABLE(o_role text, o_joined boolean)
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_partition text := public.levee_membership_joining('found');
  declare v_subject text := current_setting('levee.subject', true);
  declare v_role text;
  begin
    if coalesce(p_top, '') = '' then
      raise exception 'A partition is founded as its top role' using errcode = '22023';
    end if;
    -- The mapping's lock before the turn, as a move takes it before the mapping's rows: a partition under a parent
    -- is that parent's, so it's taken.
    perform pg_advisory_xact_lock_shared(hashtextextended('levee_scope_parent:' || public.levee_partition_key(v_partition), 0));
    perform public.levee_membership_turn(v_partition);
    select m.role into v_role from public.levee_membership m where m.partition = v_partition and m.subject = v_subject for share;
    if v_role is null then
      if exists (select 1 from public.levee_membership m where m.partition = v_partition)
        or exists (select 1 from public.levee_read_generation g where g.partition = v_partition)
        or exists (select 1 from public.levee_scope_parent p where p.partition = public.levee_partition_key(v_partition))
        or public.levee_partition_written(v_partition) then
        raise exception 'The partition % is taken', v_partition using errcode = 'LV002';
      end if;
      insert into public.levee_membership (partition, subject, role) values (v_partition, v_subject, p_top);
    end if;
    perform set_config('levee.member', '=' || v_partition, true);
    return query select coalesce(v_role, p_top), v_role is null;
  end $$;


--
-- Name: levee_membership_grant(text, text, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_membership_grant(p_subject text, p_role text, p_top text) RETURNS void
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_partition text := public.levee_membership_partition();
  begin
    if coalesce(p_subject, '') = '' or coalesce(p_role, '') = '' or coalesce(p_top, '') = '' then
      raise exception 'A membership names a subject and a role' using errcode = '22023';
    end if;
    perform public.levee_membership_turn(v_partition);
    insert into public.levee_membership as m (partition, subject, role) values (v_partition, p_subject, p_role)
      on conflict (partition, subject) do update set role = excluded.role,
        granted_at = case when m.role = excluded.role then m.granted_at else now() end;
    if not public.levee_membership_top_held(v_partition, p_top) then
      raise exception 'The partition would have no %', p_top using errcode = 'LV001';
    end if;
  end $$;


--
-- Name: levee_membership_joining(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_membership_joining(p_kind text) RETURNS text
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_partition text := split_part(coalesce(current_setting('levee.scope', true), ''), ':', 1);
  begin
    if coalesce(current_setting('levee.membered', true), '') <> 'on' or coalesce(current_setting('levee.joining', true), '') <> p_kind
      or public.levee_platform() or v_partition = '' or coalesce(current_setting('levee.subject', true), '') = '' then
      raise exception 'A partition is joined by a person''s joining write' using errcode = '42501';
    end if;
    if current_setting('transaction_read_only') = 'on' then
      raise exception 'A partition is joined in a write' using errcode = '25006';
    end if;
    return v_partition;
  end $$;


--
-- Name: levee_membership_list(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_membership_list() RETURNS TABLE(subject text, role text)
    LANGUAGE sql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ select m.subject, m.role from public.levee_membership m
        where not public.levee_platform() and public.levee_scope() <> ''
          and m.partition = split_part(public.levee_scope(), ':', 1)
        order by m.subject $$;


--
-- Name: levee_membership_mine(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_membership_mine() RETURNS TABLE(partition text, role text)
    LANGUAGE sql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ select m.partition, m.role from public.levee_membership m
        where coalesce(current_setting('levee.membered', true), '') = 'on'
          and coalesce(current_setting('levee.scope', true), '') = '' and not public.levee_platform()
          and coalesce(current_setting('levee.parent_member', true), '') = ''
          and m.subject = coalesce(current_setting('levee.subject', true), '')
        order by m.partition $$;


--
-- Name: levee_membership_partition(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_membership_partition() RETURNS text
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    if public.levee_platform() or public.levee_scope() = '' then
      raise exception 'A membership is changed in a partition''s write' using errcode = '42501';
    end if;
    if current_setting('transaction_read_only') = 'on' then
      raise exception 'A membership is changed in a write' using errcode = '25006';
    end if;
    return split_part(public.levee_scope(), ':', 1);
  end $$;


--
-- Name: levee_membership_pin(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_membership_pin() RETURNS text
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_partition text := split_part(coalesce(current_setting('levee.scope', true), ''), ':', 1);
  declare v_subject text := coalesce(current_setting('levee.subject', true), '');
  declare v_role text;
  begin
    if coalesce(current_setting('levee.membered', true), '') <> 'on' or public.levee_platform() or v_partition = '' or v_subject = '' then
      return null;
    end if;
    if current_setting('transaction_read_only') = 'on' then
      select m.role into v_role from public.levee_membership m where m.partition = v_partition and m.subject = v_subject;
    else
      select m.role into v_role from public.levee_membership m where m.partition = v_partition and m.subject = v_subject for share;
    end if;
    if v_role is not null then
      perform set_config('levee.member', '=' || v_partition, true);
    end if;
    return v_role;
  end $$;


--
-- Name: levee_membership_pin_inherited(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_membership_pin_inherited() RETURNS TABLE(o_role text, o_parent_role text)
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_partition text := split_part(coalesce(current_setting('levee.scope', true), ''), ':', 1);
  declare v_subject text := coalesce(current_setting('levee.subject', true), '');
  declare v_write boolean := current_setting('transaction_read_only') <> 'on';
  declare v_role text;
  declare v_parent text;
  declare v_parent_role text;
  begin
    if coalesce(current_setting('levee.membered', true), '') <> 'on' or public.levee_platform() or v_partition = '' or v_subject = '' then
      return query select null::text, null::text;
      return;
    end if;
    if v_write then
      select m.role into v_role from public.levee_membership m where m.partition = v_partition and m.subject = v_subject for share;
    else
      select m.role into v_role from public.levee_membership m where m.partition = v_partition and m.subject = v_subject;
    end if;
    -- A founding takes the mapping's lock before it reads the mapping, as levee_membership_found does again.
    if coalesce(current_setting('levee.joining', true), '') = 'found' then
      perform pg_advisory_xact_lock_shared(hashtextextended('levee_scope_parent:' || public.levee_partition_key(v_partition), 0));
    end if;
    if v_write then
      select p.parent into v_parent from public.levee_scope_parent p where p.partition = v_partition for share;
    else
      select p.parent into v_parent from public.levee_scope_parent p where p.partition = v_partition;
    end if;
    if v_parent is not null then
      if v_write then
        select g.role into v_parent_role from public.levee_parent_membership g where g.parent = v_parent and g.subject = v_subject for share;
      else
        select g.role into v_parent_role from public.levee_parent_membership g where g.parent = v_parent and g.subject = v_subject;
      end if;
    end if;
    perform set_config('levee.parent', '=' || coalesce(v_parent, ''), true);
    if v_role is not null or v_parent_role is not null then
      perform set_config('levee.member', '=' || v_partition, true);
      perform set_config('levee.member_inherited', case when v_role is null then 'on' else '' end, true);
    end if;
    return query select v_role, v_parent_role;
  end $$;


--
-- Name: levee_membership_revoke(text, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_membership_revoke(p_subject text, p_top text) RETURNS boolean
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_partition text := public.levee_membership_partition();
  declare v_was text;
  begin
    if coalesce(p_subject, '') = '' or coalesce(p_top, '') = '' then
      raise exception 'A membership names a subject' using errcode = '22023';
    end if;
    perform public.levee_membership_turn(v_partition);
    delete from public.levee_membership m where m.partition = v_partition and m.subject = p_subject returning m.role into v_was;
    if v_was = p_top and not public.levee_membership_top_held(v_partition, p_top) then
      raise exception 'The partition would have no %', p_top using errcode = 'LV001';
    end if;
    return v_was is not null;
  end $$;


--
-- Name: levee_membership_top_held(text, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_membership_top_held(p_partition text, p_top text) RETURNS boolean
    LANGUAGE sql STABLE
    SET search_path TO 'public', 'pg_temp'
    AS $$ select exists (select 1 from public.levee_membership m where m.partition = p_partition and m.role = p_top)
    or exists (select 1 from public.levee_scope_parent p join public.levee_parent_membership g on g.parent = p.parent
               where p.partition = public.levee_partition_key(p_partition) and g.role = p_top) $$;


--
-- Name: levee_membership_turn(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_membership_turn(p_partition text) RETURNS void
    LANGUAGE sql
    SET search_path TO 'public', 'pg_temp'
    AS $$ select pg_advisory_xact_lock(hashtextextended('levee_membership:' || p_partition, 0)) $$;


--
-- Name: levee_oauth_consent_begin(text, text, text, text, uuid, uuid, bytea); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_oauth_consent_begin(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid, p_digest bytea) RETURNS TABLE(turn bigint, home text)
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_home text;
  declare v_partitioned boolean;
  declare v_connection text := format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
  declare v_turn bigint;
  declare g public.levee_oauth_grant;
  begin
    select h.home, h.partitioned into v_home, v_partitioned from public.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
    insert into public.levee_oauth_code (provider, digest, scope, connection, at)
      values (p_provider, p_digest, v_home, v_connection, clock_timestamp())
      on conflict do nothing;
    if not found then
      return query select null::bigint, v_home;
      return;
    end if;
    g := public.levee_oauth_grant_held(v_home, v_partitioned, p_provider, v_connection, true);
    -- Retired: the code stays spent, and no turn is taken; no home tells it from a code delivered before.
    if public.levee_oauth_grant_gone(v_connection) then
      return query select null::bigint, null::text;
      return;
    end if;
    update public.levee_oauth_grant r set consent = r.consent + 1, pending = r.consent + 1, updated_at = clock_timestamp()
      where r.provider = p_provider and r.connection = v_connection
      returning r.pending into v_turn;
    return query select v_turn, v_home;
  end $$;


--
-- Name: levee_oauth_consent_end(text, text, text, text, uuid, uuid, bigint, bytea, interval, bytea); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_oauth_consent_end(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid, p_turn bigint, p_access bytea, p_left interval, p_refresh bytea) RETURNS boolean
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_home text;
  declare v_partitioned boolean;
  declare v_connection text := format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
  declare g public.levee_oauth_grant;
  begin
    select h.home, h.partitioned into v_home, v_partitioned from public.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
    g := public.levee_oauth_grant_held(v_home, v_partitioned, p_provider, v_connection, false);
    if g.connection is null or public.levee_oauth_grant_gone(v_connection) then
      return false;
    end if;
    if g.pending is distinct from p_turn then
      return g.generation = p_turn;
    end if;
    update public.levee_oauth_grant r set generation = p_turn, pending = null, issuance = r.issuance + 1, state = 'connected',
        access_token = p_access, access_until = case when p_access is not null and p_left is not null then statement_timestamp() + p_left end,
        refresh_token = p_refresh, claim = null, claimed_until = null, ended_claim = null, updated_at = clock_timestamp()
      where r.provider = p_provider and r.connection = v_connection;
    return true;
  end $$;


--
-- Name: levee_oauth_disconnect(text, text, text, text, uuid, uuid); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_oauth_disconnect(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid) RETURNS void
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_home text;
  declare v_partitioned boolean;
  declare v_connection text := format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
  declare g public.levee_oauth_grant;
  begin
    select h.home, h.partitioned into v_home, v_partitioned from public.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
    g := public.levee_oauth_grant_held(v_home, v_partitioned, p_provider, v_connection, true);
    -- Retired stays retired: a disconnect never makes a grant its row no longer names consentable again.
    if public.levee_oauth_grant_gone(v_connection) then
      return;
    end if;
    update public.levee_oauth_grant r set consent = r.consent + 1, generation = r.consent + 1, pending = null, state = 'none',
        access_token = null, access_until = null, refresh_token = null, claim = null, claimed_until = null, ended_claim = null,
        updated_at = clock_timestamp()
      where r.provider = p_provider and r.connection = v_connection;
  end $$;


--
-- Name: levee_oauth_grant_decide(text, text, text, text, uuid, uuid, public.levee_oauth_ask, bigint, bigint, uuid, public.levee_oauth_refresh_outcome, bytea, interval, bytea, interval, interval); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_oauth_grant_decide(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid, p_ask public.levee_oauth_ask, p_generation bigint, p_refused bigint, p_claim uuid, p_outcome public.levee_oauth_refresh_outcome, p_access bytea, p_left interval, p_refresh bytea, p_lease interval, p_skew interval) RETURNS TABLE(verdict public.levee_oauth_verdict, home text, generation bigint, issuance bigint, claim uuid, access_token bytea, access_for interval, refresh_token bytea)
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_home text;
  declare v_partitioned boolean;
  declare v_connection text := format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
  declare v_claim uuid := gen_random_uuid();
  declare v_now timestamptz;
  declare g public.levee_oauth_grant;
  begin
    if p_ask is null
        or (p_ask = 'send' and (p_claim is not null or p_outcome is not null or p_access is not null or p_left is not null or p_refresh is not null
          or p_lease is null or p_skew is null or (p_refused is not null and p_generation is null)))
        or (p_ask = 'hand' and (p_generation is null or p_refused is not null or p_outcome is not null or p_access is not null
          or p_left is not null or p_refresh is not null))
        or (p_ask = 'end' and (p_generation is null or p_claim is null or p_outcome is null or p_refused is not null
          or (p_outcome <> 'refreshed' and (p_access is not null or p_left is not null or p_refresh is not null)))) then
      raise exception 'A grant''s decision was asked %, with what that ask doesn''t take', coalesce(p_ask::text, 'nothing') using errcode = '22023';
    end if;
    select h.home, h.partitioned into v_home, v_partitioned from public.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
    g := public.levee_oauth_grant_held(v_home, v_partitioned, p_provider, v_connection, false);
    -- The store's clock once the row is held: a wait on its lock is no token's life.
    v_now := clock_timestamp();
    if public.levee_oauth_grant_gone(v_connection) then
      return query select (case when p_generation is null then 'required' else 'superseded' end)::public.levee_oauth_verdict,
        v_home, g.generation, g.issuance, null::uuid, null::bytea, null::interval, null::bytea;
      return;
    end if;
    if p_generation is not null and (g.connection is null or g.generation <> p_generation) then
      return query select 'superseded'::public.levee_oauth_verdict, v_home, g.generation, g.issuance, null::uuid, null::bytea, null::interval, null::bytea;
      return;
    end if;
    if g.connection is null then
      return query select 'required'::public.levee_oauth_verdict, v_home, null::bigint, null::bigint, null::uuid, null::bytea, null::interval, null::bytea;
      return;
    end if;
    if g.state = 'refreshing' and g.claimed_until <= v_now then
      -- Its refresh token may have reached the vendor: forgotten, never handed out again.
      update public.levee_oauth_grant r set state = 'spent', access_token = null, access_until = null, refresh_token = null,
          claim = null, claimed_until = null, updated_at = v_now
        where r.provider = p_provider and r.connection = v_connection
        returning r.* into g;
    end if;
    if p_ask = 'hand' then
      return query select (case
          when g.state in ('none', 'spent') then 'required'
          when p_claim is not null and (g.state <> 'refreshing' or g.claim is distinct from p_claim) then 'required'
          else 'send' end)::public.levee_oauth_verdict, v_home, g.generation, g.issuance, null::uuid, null::bytea, null::interval, null::bytea;
      return;
    end if;
    if p_ask = 'end' then
      if g.ended_claim is distinct from p_claim and g.claim = p_claim and g.state = 'refreshing' then
        update public.levee_oauth_grant r set
            state = case p_outcome when 'spent' then 'spent' else 'connected' end,
            issuance = case p_outcome when 'refreshed' then r.issuance + 1 else r.issuance end,
            access_token = case p_outcome when 'refreshed' then p_access when 'spent' then null else r.access_token end,
            access_until = case p_outcome
              when 'refreshed' then case when p_access is not null and p_left is not null then statement_timestamp() + p_left end
              when 'spent' then null else r.access_until end,
            refresh_token = case p_outcome when 'refreshed' then coalesce(p_refresh, r.refresh_token) when 'spent' then null else r.refresh_token end,
            claim = null, claimed_until = null, ended_claim = p_claim, updated_at = v_now
          where r.provider = p_provider and r.connection = v_connection
          returning r.* into g;
      end if;
      return query select (case
          when p_outcome = 'spent' or g.state in ('none', 'spent') then 'required'
          when p_outcome = 'unsent' or g.state <> 'connected' or g.access_token is null or g.access_until <= v_now then 'released'
          else 'send' end)::public.levee_oauth_verdict, v_home, g.generation, g.issuance, null::uuid,
        case when p_outcome = 'refreshed' and g.state = 'connected' and (g.access_until is null or g.access_until > v_now) then g.access_token end,
        case when p_outcome = 'refreshed' and g.state = 'connected' then g.access_until - v_now end, null::bytea;
      return;
    end if;
    if g.state in ('none', 'spent') then
      return query select 'required'::public.levee_oauth_verdict, v_home, g.generation, g.issuance, null::uuid, null::bytea, null::interval, null::bytea;
      return;
    end if;
    if g.state = 'refreshing' then
      return query select 'wait'::public.levee_oauth_verdict, v_home, g.generation, g.issuance, null::uuid, null::bytea, null::interval, null::bytea;
      return;
    end if;
    if g.access_token is not null and (p_refused is null or g.issuance <> p_refused)
        and (g.access_until is null or g.access_until - v_now > case when g.refresh_token is null then interval '0' else p_skew end) then
      return query select 'send'::public.levee_oauth_verdict, v_home, g.generation, g.issuance, null::uuid, g.access_token,
        g.access_until - v_now, null::bytea;
      return;
    end if;
    if g.refresh_token is not null then
      update public.levee_oauth_grant r set state = 'refreshing', claim = v_claim, claimed_until = v_now + p_lease, ended_claim = null, updated_at = v_now
        where r.provider = p_provider and r.connection = v_connection;
      return query select 'claimed'::public.levee_oauth_verdict, v_home, g.generation, g.issuance, v_claim, null::bytea, null::interval, g.refresh_token;
      return;
    end if;
    -- Nothing renews it, and it's ended or refused: retired on every node, and only a new consent connects it.
    update public.levee_oauth_grant r set state = 'spent', access_token = null, access_until = null, updated_at = v_now
      where r.provider = p_provider and r.connection = v_connection;
    return query select 'required'::public.levee_oauth_verdict, v_home, g.generation, g.issuance, null::uuid, null::bytea, null::interval, null::bytea;
  end $$;


--
-- Name: levee_oauth_grant_gone(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_oauth_grant_gone(p_connection text) RETURNS boolean
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    if current_setting('transaction_isolation') <> 'read committed' then
      raise exception 'A connection''s OAuth grant is asked of in a read committed transaction, not %', current_setting('transaction_isolation')
        using errcode = 'LV006';
    end if;
    return exists (select 1 from public.levee_oauth_grant_retired r where r.connection = p_connection);
  end $$;


--
-- Name: levee_oauth_grant; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_oauth_grant (
    scope text NOT NULL,
    provider text NOT NULL,
    connection text NOT NULL,
    consent bigint DEFAULT 0 NOT NULL,
    pending bigint,
    generation bigint DEFAULT 0 NOT NULL,
    issuance bigint DEFAULT 0 NOT NULL,
    state text DEFAULT 'none'::text NOT NULL,
    access_token bytea,
    access_until timestamp with time zone,
    refresh_token bytea,
    claim uuid,
    claimed_until timestamp with time zone,
    ended_claim uuid,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    partitioned boolean DEFAULT false NOT NULL,
    CONSTRAINT levee_oauth_grant_state_check CHECK ((state = ANY (ARRAY['none'::text, 'connected'::text, 'refreshing'::text, 'spent'::text])))
);


--
-- Name: levee_oauth_grant_held(text, boolean, text, text, boolean); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_oauth_grant_held(p_home text, p_partitioned boolean, p_provider text, p_connection text, p_make boolean) RETURNS public.levee_oauth_grant
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare g public.levee_oauth_grant;
  begin
    if p_make then
      insert into public.levee_oauth_grant (scope, partitioned, provider, connection) values (p_home, p_partitioned, p_provider, p_connection)
        on conflict do nothing;
    end if;
    select * into g from public.levee_oauth_grant r where r.provider = p_provider and r.connection = p_connection for update;
    if found and (g.scope is distinct from p_home or g.partitioned is distinct from p_partitioned) then
      raise exception 'A connection''s OAuth grant is kept under the scope its row was first kept in, not %', p_home
        using errcode = 'LV005';
    end if;
    return g;
  end $$;


--
-- Name: levee_oauth_grant_home(text, text, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_oauth_grant_home(p_scope text, p_schema text, p_table text, OUT home text, OUT partitioned boolean) RETURNS record
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_scope text := public.levee_oauth_grant_scope(p_scope);
  begin
    partitioned := public.levee_oauth_grant_kind(p_schema, p_table);
    home := case when partitioned then split_part(v_scope, ':', 1) else v_scope end;
  end $$;


--
-- Name: levee_oauth_grant_kind(text, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_oauth_grant_kind(p_schema text, p_table text) RETURNS boolean
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    SET quote_all_identifiers TO 'off'
    AS $_$
  declare v_relation oid := to_regclass(format('%I.%I', p_schema, p_table));
  declare v_policy oid;
  declare v_using text;
  declare v_column text;
  declare v_type text;
  declare v_owners text[];
  declare v_scope text;
  declare v_scopes text[];
  begin
    select p.oid, pg_catalog.pg_get_expr(p.polqual, p.polrelid) into v_policy, v_using
      from pg_catalog.pg_policy p join pg_catalog.pg_class c on c.oid = p.polrelid
      where p.polrelid = v_relation and p.polname = 'levee_scope' and p.polcmd = '*' and p.polpermissive and p.polroles = '{0}'::oid[]
        and c.relrowsecurity and c.relforcerowsecurity
        and pg_catalog.pg_get_expr(p.polwithcheck, p.polrelid) = pg_catalog.pg_get_expr(p.polqual, p.polrelid)
        and not exists (select 1 from pg_catalog.pg_policy o where o.polrelid = p.polrelid and o.oid <> p.oid)
        and not exists (select 1 from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid
          and not (d.refclassid = 'pg_catalog.pg_proc'::regclass or (d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjid = p.polrelid)))
        and array(select distinct d.refobjid from pg_catalog.pg_depend d
              where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid and d.refclassid = 'pg_catalog.pg_proc'::regclass order by 1)
          = array(select f from unnest(array['public.levee_platform()'::regprocedure::oid, 'public.levee_scope()'::regprocedure::oid]) f order by 1);
    if v_policy is not null then
      select pg_catalog.quote_ident(a.attname), pg_catalog.format_type(a.atttypid, a.atttypmod) into v_column, v_type
        from pg_catalog.pg_attribute a
        where a.attrelid = v_relation and a.attnum = (select min(d.refobjsubid) from pg_catalog.pg_depend d
            where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = v_policy and d.refclassid = 'pg_catalog.pg_class'::regclass
              and d.refobjsubid > 0 having count(distinct d.refobjsubid) = 1);
    end if;
    if v_column is not null then
      v_owners := case when v_type like 'character varying%' then array[v_column, '(' || v_column || ')::text'] else array[v_column] end;
      -- EnableDeclaredIsolation's for a uuid owner, its own text compared with the scope's: the whole scope's alone.
      if v_type = 'uuid' and v_using = '(levee_platform() OR ((' || v_column || $s$)::text = NULLIF(levee_scope(), ''::text)))$s$ then
        return false;
      end if;
      foreach v_scope in array array[$s$NULLIF(levee_scope(), ''::text)$s$, $s$NULLIF(split_part(levee_scope(), ':'::text, 1), ''::text)$s$] loop
        v_scopes := array[v_scope, '((' || v_scope || ')::character varying)::text']
          || case when v_type <> 'text' and v_type not like 'character varying%' then array['(' || v_scope || ')::' || v_type] else array[]::text[] end;
        if v_using in (select '(levee_platform() OR (' || o || ' = ' || c || '))' from unnest(v_owners) o cross join unnest(v_scopes) c) then
          return v_scope like '%split\_part(%';
        end if;
      end loop;
    end if;
    raise exception 'A connection''s OAuth grant is kept on a row its table isolates by scope or by partition, and %.% isn''t such a table',
      p_schema, p_table using errcode = 'LV004';
  end $_$;


--
-- Name: levee_oauth_grant_retire(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_oauth_grant_retire() RETURNS trigger
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_old jsonb := to_jsonb(old);
  declare v_new jsonb;
  declare v_connection text;
  begin
    if v_old ->> tg_argv[1] is null then
      return null;
    end if;
    if tg_op = 'UPDATE' then
      v_new := to_jsonb(new);
      if v_new ->> tg_argv[1] is not distinct from v_old ->> tg_argv[1] and v_new ->> tg_argv[0] is not distinct from v_old ->> tg_argv[0] then
        return null;
      end if;
    end if;
    -- The table the model maps, not the partition a partitioned one's row is in: the ledger keys a grant by the former.
    select format('%s.%s/%s/%s', n.nspname, c.relname, v_old ->> tg_argv[0], v_old ->> tg_argv[1]) into v_connection
      from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace
      where c.oid = coalesce(pg_catalog.pg_partition_root(tg_relid), tg_relid);
    insert into public.levee_oauth_grant_retired (connection, at) values (v_connection, clock_timestamp()) on conflict do nothing;
    update public.levee_oauth_grant r set consent = r.consent + 1, generation = r.consent + 1, pending = null, state = 'none',
        access_token = null, access_until = null, refresh_token = null, claim = null, claimed_until = null, ended_claim = null,
        updated_at = clock_timestamp()
      where r.connection = v_connection;
    return null;
  end $$;


--
-- Name: levee_oauth_grant_scope(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_oauth_grant_scope(p_scope text) RETURNS text
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    if public.levee_platform() or public.levee_parent_level() then
      raise exception 'A connection''s OAuth grant is kept in one scope, not a platform''s or a parent''s' using errcode = '42501';
    end if;
    if p_scope is distinct from public.levee_scope() then
      raise exception 'A connection''s OAuth grant is kept in its own transaction''s scope, not %', coalesce(p_scope, 'none') using errcode = '42501';
    end if;
    return p_scope;
  end $$;


--
-- Name: levee_once_claim(text, text, text, text, text, interval, regclass, bigint); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_once_claim(p_scope text, p_effect text, p_key text, p_connection text, p_origin text, p_lease interval, p_job_table regclass, p_job bigint) RETURNS jsonb
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_scope text := public.levee_billed_send_scope();
  declare v_now timestamptz := clock_timestamp();
  declare v_claim uuid := gen_random_uuid();
  declare m public.levee_once;
  begin
    if p_scope is distinct from v_scope or public.levee_parent_level() then
      raise exception 'A once marker is kept in its own transaction''s scope, not %', coalesce(p_scope, 'every scope''s') using errcode = '42501';
    end if;
    -- Again only where the marker went between the insert and its read (swept).
    loop
      insert into public.levee_once (id, scope, effect, key, state, connection, origin, claim, claimed_until, at, job_table, job_id)
        values (gen_random_uuid(), v_scope, p_effect, p_key, 'pending', p_connection, p_origin, v_claim, v_now + p_lease, v_now, p_job_table, p_job)
        on conflict on constraint levee_once_effect do nothing
        returning * into m;
      if found then
        return jsonb_build_object('found', 'claimed', 'id', m.id, 'claim', v_claim, 'turn', m.turn);
      end if;
      select * into m from public.levee_once o
        where o.scope is not distinct from v_scope and o.effect = p_effect and o.key = p_key for update;
      exit when found;
    end loop;
    if m.state = 'landed' then
      return jsonb_build_object('found', 'landed', 'id', m.id, 'turn', m.turn, 'connection', m.connection, 'origin', m.origin);
    end if;
    if m.state = 'pending' and m.claimed_until > v_now then
      return jsonb_build_object('found', 'in_flight', 'id', m.id, 'turn', m.turn);
    end if;
    if m.state = 'unsent' or m.handed_at is null then
      update public.levee_once set state = 'pending', connection = p_connection, origin = p_origin, claim = v_claim,
        claimed_until = v_now + p_lease, handed_at = null, ended_at = null, expires_at = null, job_table = p_job_table, job_id = p_job,
        turn = turn + 1
        where id = m.id returning turn into m.turn;
      return jsonb_build_object('found', 'claimed', 'id', m.id, 'claim', v_claim, 'turn', m.turn);
    end if;
    return jsonb_build_object('found', 'reconcile', 'id', m.id, 'claim', m.claim, 'turn', m.turn, 'connection', m.connection, 'origin', m.origin);
  end $$;


--
-- Name: levee_once_end(uuid, uuid, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_once_end(p_id uuid, p_claim uuid, p_state text) RETURNS boolean
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    if p_state is null or p_state not in ('pending', 'landed', 'unsent') or (p_claim is null and p_state <> 'landed') then
      raise exception 'A once marker ends pending, landed or unsent under its claim, or landed by its read' using errcode = '22023';
    end if;
    update public.levee_once set state = p_state, claim = null, claimed_until = null, turn = turn + 1,
      ended_at = case when p_state = 'pending' then null else clock_timestamp() end,
      expires_at = case when p_state = 'pending' then null else clock_timestamp() + interval '30 days' end
      where id = p_id and state = 'pending' and scope is not distinct from public.levee_billed_send_scope()
        and (claim = p_claim or (p_claim is null and (claimed_until is null or claimed_until <= clock_timestamp())));
    return found;
  end $$;


--
-- Name: levee_once_hand(uuid, uuid, interval, interval); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_once_hand(p_id uuid, p_claim uuid, p_lease interval, p_wait interval) RETURNS boolean
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    update public.levee_once set handed_at = clock_timestamp(), claimed_until = greatest(claimed_until, clock_timestamp() + p_lease),
      resend_after = greatest(resend_after, clock_timestamp() + p_wait), turn = turn + 1
      where id = p_id and claim = p_claim and state = 'pending' and claimed_until > clock_timestamp()
        and scope is not distinct from public.levee_billed_send_scope();
    return found;
  end $$;


--
-- Name: levee_once_reclaim(uuid, bigint, interval, regclass, bigint); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_once_reclaim(p_id uuid, p_turn bigint, p_lease interval, p_job_table regclass, p_job bigint) RETURNS uuid
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_claim uuid := gen_random_uuid();
  begin
    update public.levee_once set claim = v_claim, claimed_until = clock_timestamp() + p_lease, handed_at = null,
      job_table = p_job_table, job_id = p_job, turn = turn + 1
      where id = p_id and turn = p_turn and state = 'pending' and (claimed_until is null or claimed_until <= clock_timestamp())
        and (resend_after is null or resend_after <= clock_timestamp())
        and scope is not distinct from public.levee_billed_send_scope();
    return case when found then v_claim end;
  end $$;


--
-- Name: levee_once_settle(uuid, boolean); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_once_settle(p_id uuid, p_landed boolean) RETURNS boolean
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    if not public.levee_platform() then
      raise exception 'A once marker is settled by the platform alone' using errcode = '42501';
    end if;
    update public.levee_once set state = case when p_landed then 'landed' else 'unsent' end, claim = null, claimed_until = null,
      turn = turn + 1, ended_at = clock_timestamp(), expires_at = clock_timestamp() + interval '30 days'
      where id = p_id and state = 'pending' and (claimed_until is null or claimed_until <= clock_timestamp());
    return found;
  end $$;


--
-- Name: levee_once_sweep(regclass); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_once_sweep(p_jobs regclass) RETURNS void
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $_$
  begin
    if not public.levee_platform() then
      raise exception 'Once markers are swept by the platform alone' using errcode = '42501';
    end if;
    delete from public.levee_once o where o.expires_at <= clock_timestamp()
      and (o.job_id is null or exists (select 1 from public.levee_job_end e where e.job_table = o.job_table and e.job_id = o.job_id));
    if p_jobs is not null then
      execute format('delete from public.levee_once o where o.expires_at <= clock_timestamp() and o.job_table = $1 '
        || 'and not exists (select 1 from %s j where j.id = o.job_id)', p_jobs) using p_jobs;
    end if;
  end $_$;


--
-- Name: levee_oxbow_admits(xid8, text, bigint, text, smallint, text, text, jsonb, jsonb); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_oxbow_admits(enqueued_in xid8, state text, batch_id bigint, sequence_key text, sequence_continue_on smallint, partition_key text, kind text, args jsonb, metadata jsonb) RETURNS boolean
    LANGUAGE sql STABLE
    SET search_path TO 'pg_catalog', 'public'
    AS $$
  select enqueued_in = pg_current_xact_id() and state in ('available', 'scheduled') and batch_id is null
    and sequence_key is null and sequence_continue_on is null and partition_key is null
    and metadata ? 'levee:by'
    and public.levee_oxbow_runs_as(kind, public.levee_oxbow_caller(kind, args, metadata), holding => false)
    and case
      when kind in ('levee_operation', 'levee_process') then public.levee_oxbow_caller(kind, args, '{}') = public.levee_oxbow_caller(kind, args, metadata)
      else kind in ('levee_operation_sealed', 'levee_process_sealed')
      end
  $$;


--
-- Name: levee_oxbow_caller(text, jsonb, jsonb); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_oxbow_caller(kind text, args jsonb, metadata jsonb) RETURNS jsonb
    LANGUAGE sql IMMUTABLE
    SET search_path TO 'pg_catalog', 'public'
    AS $$
  select case
    when metadata ? 'levee:by' then jsonb_build_array(metadata -> 'levee:by' -> 'subject', metadata -> 'levee:by' -> 'system',
      coalesce(metadata -> 'levee:by' -> 'scope', 'null'), coalesce(metadata -> 'levee:by' -> 'unscoped', 'false'))
    when kind in ('levee_operation', 'levee_process') and jsonb_typeof(args) = 'object' then jsonb_build_array(
      public.levee_oxbow_field(args, 'subject'), public.levee_oxbow_field(args, 'system'),
      coalesce(public.levee_oxbow_field(args, 'scope'), 'null'), coalesce(public.levee_oxbow_field(args, 'unscoped'), 'false'))
  end
  $$;


--
-- Name: levee_oxbow_cancel_job(bigint); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_oxbow_cancel_job(job bigint) RETURNS text
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'pg_catalog', 'public'
    AS $$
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


--
-- Name: levee_oxbow_enqueue(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_oxbow_enqueue() RETURNS trigger
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'pg_catalog', 'public'
    AS $$
  declare
    mark text := NEW.metadata ->> 'levee:enqueue';
    computed bytea := NEW.unique_key;
    live bigint;
  begin
    if mark is not null then
      NEW.metadata := NEW.metadata - 'levee:enqueue';
    end if;
    if NEW.unique_key is not null and NEW.metadata ? 'levee:by' then
      NEW.unique_key := sha256(NEW.unique_key || convert_to(public.levee_oxbow_caller(NEW.kind, NEW.args, NEW.metadata)::text, 'UTF8'));
    end if;
    if NEW.unique_key is null or NEW.unique_states is null
       or not coalesce(public.levee_oxbow_admits(NEW.levee_enqueued_in, NEW.state::text, NEW.batch_id, NEW.sequence_key,
         NEW.sequence_continue_on, NEW.partition_key, NEW.kind, NEW.args, NEW.metadata), false) then
      return NEW;
    end if;
    live := public.levee_oxbow_live_job(NEW.unique_key, computed, public.levee_oxbow_caller(NEW.kind, NEW.args, NEW.metadata));
    if live is null
       or exists (select 1 from public.oxbow_job where id = live and unique_key = NEW.unique_key and levee_enqueued_in = pg_current_xact_id()) then
      return NEW;
    end if;
    if mark is null then
      raise exception 'A live job with this unique key exists, and this role can''t see it to return it'
        using errcode = 'unique_violation', hint = 'Enqueue through Levee''s IJobs, which names the duplicate.';
    end if;
    perform set_config('levee.oxbow_skipped', coalesce(current_setting('levee.oxbow_skipped', true), '') || mark || '=' || live || ';', true);
    return null;
  end $$;


--
-- Name: levee_oxbow_field(jsonb, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_oxbow_field(args jsonb, name text) RETURNS jsonb
    LANGUAGE sql IMMUTABLE
    SET search_path TO 'pg_catalog'
    AS $$
  select case when jsonb_typeof(args) = 'object'
    then (select case when count(*) = 1 then (array_agg(value))[1] end from jsonb_each(args) where lower(key) = name) end
  $$;


--
-- Name: levee_oxbow_hold_attempt(bigint, timestamp with time zone); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_oxbow_hold_attempt(job bigint, attempted timestamp with time zone) RETURNS void
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'pg_catalog', 'public'
    AS $$
  declare
    held boolean;
  begin
    select coalesce(public.levee_oxbow_runs_as(j.kind, public.levee_oxbow_caller(j.kind, j.args, j.metadata), holding => true), false)
      into held from public.oxbow_job j where j.id = job and j.state = 'running' and j.attempted_at = attempted;
    if coalesce(held, false) then
      perform 1 from public.oxbow_job where id = job and state = 'running' and attempted_at = attempted for share;
      held := found;
    end if;
    if not coalesce(held, false) then
      raise exception 'Job %''s attempt from % is no longer the one running', job, attempted using errcode = 'LVJ01';
    end if;
  end $$;


--
-- Name: levee_oxbow_live_job(bytea, bytea, jsonb); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_oxbow_live_job(key bytea, computed bytea, caller jsonb) RETURNS bigint
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'pg_catalog', 'public'
    AS $$
  begin
    perform pg_advisory_xact_lock(1818588773, hashtext(encode(key, 'hex')));
    return (select id from public.oxbow_job
            where (unique_key = key or (unique_key = computed and public.levee_oxbow_caller(kind, args, metadata) = caller))
              and unique_states is not null and public.oxbow_job_state_in_bitmask(unique_states, state)
            order by unique_key = key desc
            limit 1);
  end $$;


--
-- Name: levee_oxbow_runs_as(text, jsonb, boolean); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_oxbow_runs_as(kind text, caller jsonb, holding boolean) RETURNS boolean
    LANGUAGE sql STABLE
    SET search_path TO 'pg_catalog', 'public'
    AS $$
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


--
-- Name: levee_parent(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent() RETURNS text
    LANGUAGE sql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ select case
    when public.levee_platform() then null
    -- A member's transaction its membership didn't pin reads no partition, so no parent either, whatever is pinned;
    -- at a parent's level, only the parent its membership there pinned.
    when coalesce(current_setting('levee.membered', true), '') = 'on' and public.levee_scope() = '' then
      case when coalesce(current_setting('levee.scope', true), '') = ''
        and length(coalesce(current_setting('levee.parent_member', true), '')) > 1
        and current_setting('levee.parent_member', true) = coalesce(current_setting('levee.parent', true), '')
      then substr(current_setting('levee.parent', true), 2) end
    when starts_with(coalesce(current_setting('levee.parent', true), ''), '=')
      then nullif(substr(current_setting('levee.parent', true), 2), '')
    else public.levee_scope_parent_lookup() end $$;


--
-- Name: levee_parent_admin(text, boolean); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_admin(p_parent text, p_write boolean) RETURNS text
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_parent text;
  begin
    if not public.levee_platform() then
      raise exception 'A parent named by its key is administered by the platform''s operation' using errcode = '42501';
    end if;
    if p_write and current_setting('transaction_read_only') = 'on' then
      raise exception 'A parent''s membership is changed in a write' using errcode = '25006';
    end if;
    v_parent := public.levee_parent_key(p_parent);
    if p_write then
      perform public.levee_parent_membership_turn(v_parent);
    end if;
    return v_parent;
  end $$;


--
-- Name: levee_parent_invitation_accept(text, text[], text[], text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_invitation_accept(p_parent text, p_addresses text[], p_roles text[], p_top text) RETURNS TABLE(o_role text, o_joined boolean)
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_subject text := coalesce(current_setting('levee.subject', true), '');
  declare v_parent text;
  declare v_role text;
  declare v_id uuid;
  declare v_invited text;
  begin
    if coalesce(current_setting('levee.membered', true), '') <> 'on' or coalesce(current_setting('levee.joining', true), '') <> 'invited'
      or public.levee_platform() or coalesce(current_setting('levee.scope', true), '') <> '' or v_subject = '' then
      raise exception 'A parent is joined by a person''s joining write at its level' using errcode = '42501';
    end if;
    if current_setting('transaction_read_only') = 'on' then
      raise exception 'A parent is joined in a write' using errcode = '25006';
    end if;
    if coalesce(p_top, '') = '' or p_roles is null then
      raise exception 'A parent is joined as a declared role' using errcode = '22023';
    end if;
    v_parent := public.levee_parent_key(p_parent);
    perform public.levee_parent_membership_turn(v_parent);
    select g.role into v_role from public.levee_parent_membership g where g.parent = v_parent and g.subject = v_subject for share;
    if v_role is null then
      select i.id, i.role into v_id, v_invited from public.levee_parent_invitation i
        where i.parent = v_parent and i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending'
          and i.expires_at > clock_timestamp() and i.role = any (p_roles)
        order by array_position(p_roles, i.role), i.invited_at desc limit 1 for update;
      if v_id is null then
        raise exception 'No invitation to the parent % names the caller', v_parent using errcode = 'LV003';
      end if;
      insert into public.levee_parent_membership (parent, subject, role) values (v_parent, v_subject, v_invited);
      if not exists (select 1 from public.levee_parent_membership g where g.parent = v_parent and g.role = p_top) then
        raise exception 'The parent would have no %', p_top using errcode = 'LV001';
      end if;
    end if;
    update public.levee_parent_invitation i set state = 'accepted', ended_at = clock_timestamp(), ended_by = v_subject
      where i.parent = v_parent and i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending' and i.expires_at > clock_timestamp();
    perform set_config('levee.parent', '=' || v_parent, true);
    perform set_config('levee.parent_member', '=' || v_parent, true);
    return query select coalesce(v_role, v_invited), v_role is null;
  end $$;


--
-- Name: levee_parent_invitation_admin_invite(text, uuid, text, text, text, timestamp with time zone); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_invitation_admin_invite(p_parent text, p_id uuid, p_address text, p_canonical text, p_role text, p_expires timestamp with time zone) RETURNS TABLE(o_id uuid, o_invited_at timestamp with time zone)
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    return query select * from public.levee_parent_invitation_put(public.levee_parent_admin(p_parent, true), p_id, p_address, p_canonical, p_role, p_expires);
  end $$;


--
-- Name: levee_parent_invitation_admin_list(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_invitation_admin_list(p_parent text) RETURNS TABLE(id uuid, address text, role text, invited_by text, invited_at timestamp with time zone, expires_at timestamp with time zone, state text, ended_at timestamp with time zone)
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    return query select * from public.levee_parent_invitations_of(public.levee_parent_admin(p_parent, false));
  end $$;


--
-- Name: levee_parent_invitation_admin_revoke(text, uuid); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_invitation_admin_revoke(p_parent text, p_id uuid) RETURNS boolean
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    return public.levee_parent_invitation_end(public.levee_parent_admin(p_parent, true), p_id);
  end $$;


--
-- Name: levee_parent_invitation_admin_slot(text, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_invitation_admin_slot(p_parent text, p_canonical text) RETURNS TABLE(o_parent text, o_id uuid)
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_parent text := public.levee_parent_admin(p_parent, true);
  begin
    return query select v_parent, public.levee_parent_invitation_pending(v_parent, p_canonical);
  end $$;


--
-- Name: levee_parent_invitation_decline(uuid, text[]); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_invitation_decline(p_id uuid, p_addresses text[]) RETURNS boolean
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    perform public.levee_invitation_own(true);
    update public.levee_parent_invitation i set state = 'declined', ended_at = now(), ended_by = current_setting('levee.subject', true)
      where i.id = p_id and i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending' and i.expires_at > now();
    return found;
  end $$;


--
-- Name: levee_parent_invitation_end(text, uuid); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_invitation_end(p_parent text, p_id uuid) RETURNS boolean
    LANGUAGE plpgsql
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    update public.levee_parent_invitation i set state = 'revoked', ended_at = now(), ended_by = coalesce(current_setting('levee.subject', true), '')
      where i.id = p_id and i.parent = p_parent and i.state = 'pending';
    return found;
  end $$;


--
-- Name: levee_parent_invitation_invite(uuid, text, text, text, timestamp with time zone); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_invitation_invite(p_id uuid, p_address text, p_canonical text, p_role text, p_expires timestamp with time zone) RETURNS TABLE(o_id uuid, o_invited_at timestamp with time zone)
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    return query select * from public.levee_parent_invitation_put(public.levee_parent_membership_parent(true), p_id, p_address, p_canonical, p_role, p_expires);
  end $$;


--
-- Name: levee_parent_invitation_list(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_invitation_list() RETURNS TABLE(id uuid, address text, role text, invited_by text, invited_at timestamp with time zone, expires_at timestamp with time zone, state text, ended_at timestamp with time zone)
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    return query select * from public.levee_parent_invitations_of(public.levee_parent_membership_parent(false));
  end $$;


--
-- Name: levee_parent_invitation_mine(text[]); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_invitation_mine(p_addresses text[]) RETURNS TABLE(id uuid, parent text, role text, expires_at timestamp with time zone)
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    perform public.levee_invitation_own(false);
    return query select i.id, i.parent, i.role, i.expires_at from public.levee_parent_invitation i
      where i.canonical = any (coalesce(p_addresses, '{}')) and i.state = 'pending' and i.expires_at > now()
      order by i.invited_at desc, i.id;
  end $$;


--
-- Name: levee_parent_invitation_pending(text, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_invitation_pending(p_parent text, p_canonical text) RETURNS uuid
    LANGUAGE plpgsql
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_id uuid;
  begin
    perform pg_advisory_xact_lock(hashtextextended('levee_parent_invitation:' || p_parent || ':' || coalesce(p_canonical, ''), 0));
    select i.id into v_id from public.levee_parent_invitation i where i.parent = p_parent and i.canonical = p_canonical and i.state = 'pending'
      for update;
    return v_id;
  end $$;


--
-- Name: levee_parent_invitation_put(text, uuid, text, text, text, timestamp with time zone); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_invitation_put(p_parent text, p_id uuid, p_address text, p_canonical text, p_role text, p_expires timestamp with time zone) RETURNS TABLE(o_id uuid, o_invited_at timestamp with time zone)
    LANGUAGE plpgsql
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_subject text := coalesce(current_setting('levee.subject', true), '');
  begin
    if v_subject = '' or coalesce(p_role, '') = '' or coalesce(p_canonical, '') = '' or p_expires is null then
      raise exception 'An invitation names its caller, an address, a role and its expiry' using errcode = '22023';
    end if;
    return query
      with invited as (
        insert into public.levee_parent_invitation as i (id, parent, address, canonical, role, invited_by, expires_at)
          values (p_id, p_parent, p_address, p_canonical, p_role, v_subject, p_expires)
          on conflict (parent, canonical) where state = 'pending' do update
            set address = excluded.address, role = excluded.role, invited_by = excluded.invited_by, invited_at = now(),
              expires_at = excluded.expires_at
          returning i.id, i.invited_at)
      select invited.id, invited.invited_at from invited;
  end $$;


--
-- Name: levee_parent_invitation_revoke(uuid); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_invitation_revoke(p_id uuid) RETURNS boolean
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    return public.levee_parent_invitation_end(public.levee_parent_membership_parent(true), p_id);
  end $$;


--
-- Name: levee_parent_invitation_slot(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_invitation_slot(p_canonical text) RETURNS uuid
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    return public.levee_parent_invitation_pending(public.levee_parent_membership_parent(true), p_canonical);
  end $$;


--
-- Name: levee_parent_invitations_of(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_invitations_of(p_parent text) RETURNS TABLE(id uuid, address text, role text, invited_by text, invited_at timestamp with time zone, expires_at timestamp with time zone, state text, ended_at timestamp with time zone)
    LANGUAGE sql STABLE
    SET search_path TO 'public', 'pg_temp'
    AS $$ select i.id, i.address, i.role, i.invited_by, i.invited_at, i.expires_at,
        case when i.state = 'pending' and i.expires_at <= now() then 'expired' else i.state end, i.ended_at
      from public.levee_parent_invitation i where i.parent = p_parent
      order by i.invited_at desc, i.id $$;


--
-- Name: levee_parent_key(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_key(p_parent text) RETURNS text
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_type regtype;
  declare v_deterministic boolean;
  declare v_key text;
  begin
    select a.atttypid::regtype, coalesce(c.collisdeterministic, true) into v_type, v_deterministic
      from public.levee_scope_parents_source s
      join pg_catalog.pg_attribute a on a.attrelid = s.relation and a.attname = s.parent_column
      left join pg_catalog.pg_collation c on c.oid = a.attcollation;
    if coalesce(p_parent, '') = '' then
      raise exception 'A parent is named' using errcode = '22023';
    end if;
    if v_type is null then
      return p_parent;
    end if;
    v_key := public.levee_key_spelled(p_parent, v_type, v_deterministic);
    if coalesce(v_key, '') = '' then
      raise exception 'invalid input syntax for the parent column''s type %: "%"', v_type, p_parent using errcode = '22P02';
    end if;
    return v_key;
  end $$;


--
-- Name: levee_parent_level(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_level() RETURNS boolean
    LANGUAGE sql STABLE
    SET search_path TO 'public', 'pg_temp'
    AS $$ select not public.levee_platform() and public.levee_scope() = ''
    and starts_with(coalesce(current_setting('levee.parent', true), ''), '=')
    and length(current_setting('levee.parent', true)) > 1 $$;


--
-- Name: levee_parent_members_of(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_members_of(p_parent text) RETURNS TABLE(subject text, role text)
    LANGUAGE sql STABLE
    SET search_path TO 'public', 'pg_temp'
    AS $$ select g.subject, g.role from public.levee_parent_membership g where g.parent = p_parent order by g.subject $$;


--
-- Name: levee_parent_membership_admin_grant(text, text, text, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_membership_admin_grant(p_parent text, p_subject text, p_role text, p_top text) RETURNS void
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    perform public.levee_parent_membership_set(public.levee_parent_admin(p_parent, true), p_subject, p_role, p_top);
  end $$;


--
-- Name: levee_parent_membership_admin_list(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_membership_admin_list(p_parent text) RETURNS TABLE(subject text, role text)
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    return query select * from public.levee_parent_members_of(public.levee_parent_admin(p_parent, false));
  end $$;


--
-- Name: levee_parent_membership_admin_revoke(text, text, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_membership_admin_revoke(p_parent text, p_subject text, p_top text) RETURNS boolean
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    return public.levee_parent_membership_unset(public.levee_parent_admin(p_parent, true), p_subject, p_top);
  end $$;


--
-- Name: levee_parent_membership_found(text, text, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_membership_found(p_parent text, p_subject text, p_top text) RETURNS text
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_parent text;
  begin
    if not public.levee_platform() then
      raise exception 'A parent''s first member is made by the platform''s write' using errcode = '42501';
    end if;
    if current_setting('transaction_read_only') = 'on' then
      raise exception 'A parent''s first member is made in a write' using errcode = '25006';
    end if;
    if coalesce(p_subject, '') = '' or coalesce(p_top, '') = '' then
      raise exception 'A membership names a subject and a role' using errcode = '22023';
    end if;
    v_parent := public.levee_parent_key(p_parent);
    perform public.levee_parent_membership_turn(v_parent);
    if exists (select 1 from public.levee_parent_membership g where g.parent = v_parent) then
      raise exception 'The parent % has its members', v_parent using errcode = 'LV002';
    end if;
    insert into public.levee_parent_membership (parent, subject, role) values (v_parent, p_subject, p_top);
    return v_parent;
  end $$;


--
-- Name: levee_parent_membership_grant(text, text, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_membership_grant(p_subject text, p_role text, p_top text) RETURNS void
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    perform public.levee_parent_membership_set(public.levee_parent_membership_parent(true), p_subject, p_role, p_top);
  end $$;


--
-- Name: levee_parent_membership_list(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_membership_list() RETURNS TABLE(subject text, role text)
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    return query select * from public.levee_parent_members_of(public.levee_parent_membership_parent(false));
  end $$;


--
-- Name: levee_parent_membership_mine(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_membership_mine() RETURNS TABLE(parent text, role text)
    LANGUAGE sql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ select g.parent, g.role from public.levee_parent_membership g
        where coalesce(current_setting('levee.membered', true), '') = 'on'
          and coalesce(current_setting('levee.scope', true), '') = '' and not public.levee_platform()
          and coalesce(current_setting('levee.parent_member', true), '') = ''
          and g.subject = coalesce(current_setting('levee.subject', true), '')
        order by g.parent $$;


--
-- Name: levee_parent_membership_parent(boolean); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_membership_parent(p_write boolean) RETURNS text
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_pinned text := coalesce(current_setting('levee.parent_member', true), '');
  begin
    if coalesce(current_setting('levee.membered', true), '') <> 'on' or public.levee_platform()
      or coalesce(current_setting('levee.scope', true), '') <> '' or length(v_pinned) <= 1
      or v_pinned <> coalesce(current_setting('levee.parent', true), '') then
      raise exception 'A parent''s members are reached by its member, at its level' using errcode = '42501';
    end if;
    if p_write and current_setting('transaction_read_only') = 'on' then
      raise exception 'A parent''s membership is changed in a write' using errcode = '25006';
    end if;
    return substr(v_pinned, 2);
  end $$;


--
-- Name: levee_parent_membership_pin(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_membership_pin(p_parent text) RETURNS text
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_subject text := coalesce(current_setting('levee.subject', true), '');
  declare v_parent text;
  declare v_role text;
  begin
    if coalesce(current_setting('levee.membered', true), '') <> 'on' or public.levee_platform()
      or coalesce(current_setting('levee.scope', true), '') <> '' or v_subject = '' then
      return null;
    end if;
    v_parent := public.levee_parent_key(p_parent);
    if current_setting('transaction_read_only') = 'on' then
      select g.role into v_role from public.levee_parent_membership g where g.parent = v_parent and g.subject = v_subject;
    else
      perform public.levee_parent_membership_turn(v_parent);
      select g.role into v_role from public.levee_parent_membership g where g.parent = v_parent and g.subject = v_subject for share;
    end if;
    if v_role is not null then
      perform set_config('levee.parent', '=' || v_parent, true);
      perform set_config('levee.parent_member', '=' || v_parent, true);
    end if;
    return v_role;
  end $$;


--
-- Name: levee_parent_membership_revoke(text, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_membership_revoke(p_subject text, p_top text) RETURNS boolean
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    return public.levee_parent_membership_unset(public.levee_parent_membership_parent(true), p_subject, p_top);
  end $$;


--
-- Name: levee_parent_membership_set(text, text, text, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_membership_set(p_parent text, p_subject text, p_role text, p_top text) RETURNS void
    LANGUAGE plpgsql
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    if coalesce(p_subject, '') = '' or coalesce(p_role, '') = '' or coalesce(p_top, '') = '' then
      raise exception 'A membership names a subject and a role' using errcode = '22023';
    end if;
    insert into public.levee_parent_membership as g (parent, subject, role) values (p_parent, p_subject, p_role)
      on conflict (parent, subject) do update set role = excluded.role,
        granted_at = case when g.role = excluded.role then g.granted_at else now() end;
    if not exists (select 1 from public.levee_parent_membership g where g.parent = p_parent and g.role = p_top) then
      raise exception 'The parent would have no %', p_top using errcode = 'LV001';
    end if;
  end $$;


--
-- Name: levee_parent_membership_turn(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_membership_turn(p_parent text) RETURNS void
    LANGUAGE sql
    SET search_path TO 'public', 'pg_temp'
    AS $$ select pg_advisory_xact_lock(hashtextextended('levee_parent_membership:' || p_parent, 0)) $$;


--
-- Name: levee_parent_membership_unset(text, text, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_parent_membership_unset(p_parent text, p_subject text, p_top text) RETURNS boolean
    LANGUAGE plpgsql
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_was text;
  begin
    if coalesce(p_subject, '') = '' or coalesce(p_top, '') = '' then
      raise exception 'A membership names a subject' using errcode = '22023';
    end if;
    delete from public.levee_parent_membership g where g.parent = p_parent and g.subject = p_subject returning g.role into v_was;
    if v_was = p_top and not exists (select 1 from public.levee_parent_membership g where g.parent = p_parent and g.role = p_top) then
      raise exception 'The parent would have no %', p_top using errcode = 'LV001';
    end if;
    return v_was is not null;
  end $$;


--
-- Name: levee_partition_claim(text, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_partition_claim(p_kind text, p_key text) RETURNS TABLE(acquired boolean, holder text)
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_partition text := split_part(public.levee_scope(), ':', 1);
  declare v_held text := coalesce(current_setting('levee.parent_held', true), '');
  declare v_parent text;
  declare v_holder text;
  begin
    if public.levee_platform() or public.levee_scope() = '' or v_held = ''
      or coalesce(current_setting('levee.parent', true), '') <> '=' || v_held then
      raise exception 'A claim is made in a partition''s write by a caller held to its parent' using errcode = '42501';
    end if;
    if p_kind is null or p_kind not in ('dedup', 'route') or coalesce(p_key, '') = '' then
      raise exception 'A claim is a dedup or a route, of a key that isn''t empty' using errcode = '22023';
    end if;
    select p.parent into v_parent from public.levee_scope_parent p where p.partition = v_partition for share;
    if v_parent is distinct from v_held then
      raise exception 'The partition moved from its parent since its transaction was pinned' using errcode = '40001';
    end if;
    insert into public.levee_partition_claim as c (parent, kind, key, partition) values (v_held, p_kind, p_key, v_partition)
      on conflict do nothing returning c.partition into v_holder;
    if v_holder is not null then
      return query select true, v_holder;
      return;
    end if;
    select c.partition into v_holder from public.levee_partition_claim c where c.parent = v_held and c.kind = p_kind and c.key = p_key;
    return query select false, v_holder;
  end $$;


--
-- Name: levee_partition_key(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_partition_key(p_partition text) RETURNS text
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_type regtype;
  declare v_deterministic boolean;
  begin
    select a.atttypid::regtype, coalesce(c.collisdeterministic, true) into v_type, v_deterministic
      from public.levee_scope_parents_source s
      join pg_catalog.pg_attribute a on a.attrelid = s.relation and a.attname = s.partition_column
      left join pg_catalog.pg_collation c on c.oid = a.attcollation;
    if v_type is null or not v_deterministic or v_type not in ('text'::regtype, 'character varying'::regtype, 'uuid'::regtype, 'smallint'::regtype, 'integer'::regtype,
        'bigint'::regtype) then
      return p_partition;
    end if;
    return coalesce(public.levee_key_spelled(p_partition, v_type, true), p_partition);
  end $$;


--
-- Name: levee_partition_route(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_partition_route(p_key text) RETURNS text
    LANGUAGE sql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ select c.partition from public.levee_partition_claim c
        where public.levee_parent_level() and c.parent = public.levee_parent() and c.kind = 'route' and c.key = p_key $$;


--
-- Name: levee_partition_written(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_partition_written(p_partition text) RETURNS boolean
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $_$
  declare v_membered text := coalesce(current_setting('levee.membered', true), '');
  declare v_platform text := coalesce(current_setting('levee.platform', true), '');
  declare v_after text := replace(replace(replace(p_partition, '\', '\\'), '%', '\%'), '_', '\_') || ':%';
  declare v_written boolean;
  declare v_table record;
  begin
    perform set_config('levee.membered', 'off', true);
    perform set_config('levee.platform', 'on', true);
    v_written := exists (select 1 from public.levee_audit a
        where split_part(a.scope, ':', 1) = p_partition)
      or exists (select 1 from public.levee_billed_send b where b.scope = p_partition or b.scope like v_after)
      or exists (select 1 from public.levee_once o where o.scope = p_partition or o.scope like v_after);
    for v_table in
      select distinct p.polrelid::regclass as relation, a.attname as name, a.atttypid::regtype as type,
        pg_catalog.pg_get_expr(p.polqual, p.polrelid) like '%split_part(%' as partition_level, t.typcategory = 'S' as spelled
      from pg_catalog.pg_policy p
      join pg_catalog.pg_depend f on f.classid = 'pg_catalog.pg_policy'::regclass and f.objid = p.oid
        and f.refclassid = 'pg_catalog.pg_proc'::regclass and f.refobjid = 'public.levee_scope()'::regprocedure
      join pg_catalog.pg_depend c on c.classid = 'pg_catalog.pg_policy'::regclass and c.objid = p.oid
        and c.refclassid = 'pg_catalog.pg_class'::regclass and c.refobjid = p.polrelid and c.refobjsubid > 0
      join pg_catalog.pg_attribute a on a.attrelid = p.polrelid and a.attnum = c.refobjsubid
      join pg_catalog.pg_type t on t.oid = a.atttypid
      where p.polname in ('levee_scope', 'levee_partition_read') and p.polrelid <> 'public.levee_audit'::regclass
    loop
      exit when v_written;
      -- A key that isn't a value of the column's type names none of its rows.
      continue when not pg_catalog.pg_input_is_valid(p_partition, v_table.type::text);
      -- A column of the whole scope that spells its keys holds the partition's modes too (acme:live).
      if not v_table.partition_level and v_table.spelled then
        execute format('select exists (select 1 from %s where %I = $1 or %I like $2)', v_table.relation, v_table.name, v_table.name)
          into v_written using p_partition, v_after;
      else
        execute format('select exists (select 1 from %s where %I = $1::%s)', v_table.relation, v_table.name, v_table.type)
          into v_written using p_partition;
      end if;
    end loop;
    perform set_config('levee.platform', v_platform, true);
    perform set_config('levee.membered', v_membered, true);
    return v_written;
  end $_$;


--
-- Name: levee_platform(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_platform() RETURNS boolean
    LANGUAGE sql STABLE
    AS $$ select coalesce(current_setting('levee.platform', true), '') = 'on'
    and coalesce(current_setting('levee.membered', true), '') <> 'on' $$;


--
-- Name: levee_quota_count(text, text, integer, integer); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_quota_count(p_name text, p_key text, p_limit integer, p_window integer) RETURNS double precision
    LANGUAGE plpgsql
    SET search_path TO 'public', 'pg_temp'
    SET lock_timeout TO '5s'
    AS $$
  declare v_start timestamptz := to_timestamp(floor(extract(epoch from clock_timestamp()) / p_window) * p_window);
  declare v_count integer;
  begin
    if p_limit < 1 or p_window < 1 then
      raise exception 'A quota allows at least one call in a window of at least a second';
    end if;
    insert into public.levee_quota as q (name, key, window_start, expires_at, count)
      values (p_name, p_key, v_start, v_start + make_interval(secs => p_window), 1)
      on conflict (name, key, window_start) do update set count = q.count + 1 where q.count < p_limit
      returning q.count into v_count;
    if v_count is not null then
      return null;
    end if;
    return greatest(extract(epoch from v_start + make_interval(secs => p_window) - clock_timestamp()), 0);
  end $$;


--
-- Name: levee_quota_take(text, text, text, integer, integer); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_quota_take(p_name text, p_by text, p_subject text, p_limit integer, p_window integer) RETURNS double precision
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    SET lock_timeout TO '5s'
    AS $$
  declare v_key text;
  begin
    v_key := case p_by
      when 'subject' then 's:' || p_subject
      when 'scope' then 'c:' || nullif(public.levee_scope(), '')
    end;
    if v_key is null then
      raise exception 'A quota counted by % has nothing to count by in this transaction', p_by;
    end if;
    return public.levee_quota_count(p_name, v_key, p_limit, p_window);
  end $$;


--
-- Name: levee_quota_take_across(text, text, integer, integer); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_quota_take_across(p_name text, p_across text, p_limit integer, p_window integer) RETURNS double precision
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    SET lock_timeout TO '5s'
    AS $$
  declare v_key text;
  begin
    if p_across = 'parent' then
      v_key := 'p:' || nullif(public.levee_parent(), '');
      if v_key is null then
        raise exception 'A quota counted by its parent has none in this transaction' using errcode = 'LV009';
      end if;
    elsif p_across = 'platform' then
      v_key := 'g:';
    else
      raise exception 'A quota is counted across a parent or the platform, not %', coalesce(p_across, 'nothing') using errcode = '22023';
    end if;
    return public.levee_quota_count(p_name, v_key, p_limit, p_window);
  end $$;


--
-- Name: levee_quota_take_value(text, text, bytea, integer, integer); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_quota_take_value(p_name text, p_where text, p_value bytea, p_limit integer, p_window integer) RETURNS double precision
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    SET lock_timeout TO '5s'
    AS $$
  declare v_scope text := coalesce(public.levee_scope(), '');
  declare v_secret bytea;
  declare v_inner bytea;
  declare v_outer bytea;
  begin
    if octet_length(p_value) is distinct from 32 then
      raise exception 'A quota counts a member by the SHA-256 of its value';
    end if;
    if p_where is distinct from (case when public.levee_platform() then 'platform' when v_scope <> '' then 'scope' else 'unscoped' end) then
      raise exception 'A quota counted % is counted elsewhere in this transaction', p_where;
    end if;
    select s.secret into strict v_secret from public.levee_quota_secret s;
    v_inner := v_secret;
    v_outer := v_secret;
    for i in 0..63 loop
      v_inner := set_byte(v_inner, i, get_byte(v_secret, i) # 54);
      v_outer := set_byte(v_outer, i, get_byte(v_secret, i) # 92);
    end loop;
    -- Text never holds a zero byte, so each part ends where its zero does.
    return public.levee_quota_count(p_name, 'v:' || encode(sha256(v_outer || sha256(v_inner
      || convert_to(p_name, 'UTF8') || '\x00'::bytea || convert_to(p_where, 'UTF8') || '\x00'::bytea
      || convert_to(v_scope, 'UTF8') || '\x00'::bytea || p_value)), 'hex'), p_limit, p_window);
  end $$;


--
-- Name: levee_read_generation_bump(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_read_generation_bump() RETURNS trigger
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ begin perform public.levee_read_generation_count(new.scope); return null; end $$;


--
-- Name: levee_read_generation_count(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_read_generation_count(p_scope text) RETURNS void
    LANGUAGE plpgsql
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_partition text := coalesce(split_part(p_scope, ':', 1), '');
  begin
    insert into public.levee_read_generation (partition, writes) values (v_partition, 1);
    if pg_current_xact_id()::text::bigint % 16 = 0 then
      with folded as (
        delete from public.levee_read_generation g where g.ctid = any (array(
          select f.ctid from public.levee_read_generation f where f.partition = v_partition for update skip locked))
        returning g.writes)
      insert into public.levee_read_generation (partition, writes) select v_partition, sum(writes) from folded having count(*) > 0;
    end if;
  end $$;


--
-- Name: levee_read_generations(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_read_generations() RETURNS text
    LANGUAGE sql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
    select case when public.levee_platform() then null else
      coalesce((select sum(g.writes) from public.levee_read_generation g
        where public.levee_scope() <> '' and g.partition = split_part(public.levee_scope(), ':', 1)), 0)::text
      || ':' || coalesce((select sum(g.writes) from public.levee_read_generation g where g.partition = ''), 0)::text
      || '|' || coalesce(public.levee_parent(), '') end
  $$;


--
-- Name: levee_registered_client_activate(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_registered_client_activate(p_client_id text) RETURNS TABLE(id uuid, hash bytea, scope_key text, access text[])
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    if not public.levee_registered_client_reader() then
      raise exception 'A client is activated by Levee''s clients unit' using errcode = '42501';
    end if;
    return query update public.levee_registered_client c set activated_at = coalesce(c.activated_at, now())
      where c.client_id = p_client_id and c.revoked_at is null and starts_with(c.client_id, 'lvs_')
        and c.scope_key is not null and c.handed_over_at is not null
      returning c.id, c.hash, c.scope_key, c.access;
  end $$;


--
-- Name: levee_registered_client_at(boolean); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_registered_client_at(p_write boolean, OUT o_scope text, OUT o_parent text) RETURNS record
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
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


--
-- Name: levee_registered_client_find(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_registered_client_find(p_client_id text) RETURNS TABLE(id uuid, hash bytea, scope_key text, parent text, access text[], handed_over boolean, revoked boolean)
    LANGUAGE sql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ select c.id, c.hash, c.scope_key, c.parent, c.access, c.handed_over_at is not null, c.revoked_at is not null
        from public.levee_registered_client c
        where public.levee_registered_client_reader() and c.client_id = p_client_id $$;


--
-- Name: levee_registered_client_hand_over(uuid); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_registered_client_hand_over(p_id uuid) RETURNS boolean
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_at record;
  begin
    select * into v_at from public.levee_registered_client_at(true);
    update public.levee_registered_client c set handed_over_at = now()
      where c.id = p_id and c.scope_key is not distinct from v_at.o_scope and c.parent is not distinct from v_at.o_parent
        and c.handed_over_at is null and c.revoked_at is null;
    return found;
  end $$;


--
-- Name: levee_registered_client_issue(uuid, text, bytea, text[]); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_registered_client_issue(p_id uuid, p_client_id text, p_hash bytea, p_access text[]) RETURNS void
    LANGUAGE sql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ select public.levee_registered_client_issue(p_id, p_client_id, p_hash, p_access, true) $$;


--
-- Name: levee_registered_client_issue(uuid, text, bytea, text[], boolean); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_registered_client_issue(p_id uuid, p_client_id text, p_hash bytea, p_access text[], p_handed_over boolean) RETURNS void
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $_$
  declare v_at record;
  declare v_subject text := coalesce(current_setting('levee.subject', true), '');
  begin
    select * into v_at from public.levee_registered_client_at(true);
    if v_subject = '' then
      raise exception 'A client is registered by a caller' using errcode = '42501';
    end if;
    -- An id of the app's own is the owner's to adopt; a write registers only one Levee made.
    if p_client_id is null or p_client_id !~ '^lvs_[abcdefghijkmnpqrstuvwxyz23456789]{16}$' then
      raise exception 'A client is registered under an id Levee made' using errcode = '22023';
    end if;
    insert into public.levee_registered_client (id, client_id, hash, scope_key, parent, access, issued_by, handed_over_at)
      values (p_id, p_client_id, p_hash, v_at.o_scope, v_at.o_parent, p_access, v_subject, case when p_handed_over then now() end);
  end $_$;


--
-- Name: levee_registered_client_list(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_registered_client_list() RETURNS TABLE(id uuid, client_id text, access text[], issued_by text, issued_at timestamp with time zone, activated_at timestamp with time zone, revoked_at timestamp with time zone)
    LANGUAGE sql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ select c.id, c.client_id, c.access, c.issued_by, c.issued_at, c.activated_at, c.revoked_at
        from public.levee_registered_client c
        where not public.levee_platform() and public.levee_scope() <> '' and c.scope_key = public.levee_scope()
          and starts_with(c.client_id, 'lvs_') and c.handed_over_at is not null
        order by c.issued_at, c.id $$;


--
-- Name: levee_registered_client_listed(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_registered_client_listed() RETURNS TABLE(id uuid, client_id text, access text[], issued_by text, issued_at timestamp with time zone, activated_at timestamp with time zone, revoked_at timestamp with time zone, handed_over_at timestamp with time zone)
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_at record;
  begin
    select * into v_at from public.levee_registered_client_at(false);
    return query select c.id, c.client_id, c.access, c.issued_by, c.issued_at, c.activated_at, c.revoked_at, c.handed_over_at
      from public.levee_registered_client c
      where c.scope_key is not distinct from v_at.o_scope and c.parent is not distinct from v_at.o_parent
      order by c.issued_at, c.id;
  end $$;


--
-- Name: levee_registered_client_live(uuid); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_registered_client_live(p_id uuid) RETURNS boolean
    LANGUAGE sql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ select public.levee_registered_client_reader()
          and exists (select from public.levee_registered_client c where c.id = p_id and c.revoked_at is null) $$;


--
-- Name: levee_registered_client_reader(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_registered_client_reader() RETURNS boolean
    LANGUAGE sql STABLE
    SET search_path TO 'public', 'pg_temp'
    AS $$ select public.levee_platform() and coalesce(current_setting('levee.system', true), '') = 'on'
          and coalesce(current_setting('levee.subject', true), '') = 'levee.clients' $$;


--
-- Name: levee_registered_client_resolve(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_registered_client_resolve(p_client_id text) RETURNS TABLE(id uuid, hash bytea, scope_key text, access text[])
    LANGUAGE sql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ select c.id, c.hash, c.scope_key, c.access from public.levee_registered_client c
        where public.levee_registered_client_reader() and c.client_id = p_client_id and c.revoked_at is null
          and starts_with(c.client_id, 'lvs_') and c.scope_key is not null and c.handed_over_at is not null $$;


--
-- Name: levee_registered_client_revoke(uuid); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_registered_client_revoke(p_id uuid) RETURNS boolean
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_at record;
  begin
    select * into v_at from public.levee_registered_client_at(true);
    update public.levee_registered_client c set revoked_at = now()
      where c.id = p_id and c.scope_key is not distinct from v_at.o_scope and c.parent is not distinct from v_at.o_parent
        and c.revoked_at is null;
    return found;
  end $$;


--
-- Name: levee_registered_client_take(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_registered_client_take(p_client_id text) RETURNS TABLE(id uuid, hash bytea, scope_key text, parent text, access text[], handed_over boolean, revoked boolean)
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    if not public.levee_registered_client_reader() then
      raise exception 'A client is activated by Levee''s clients unit' using errcode = '42501';
    end if;
    return query update public.levee_registered_client c set activated_at = coalesce(c.activated_at, now())
      where c.client_id = p_client_id and c.revoked_at is null and c.handed_over_at is not null
      returning c.id, c.hash, c.scope_key, c.parent, c.access, true, false;
  end $$;


--
-- Name: levee_runtime(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_runtime() RETURNS text
    LANGUAGE sql IMMUTABLE
    AS $$ select 'app' $$;


--
-- Name: levee_runtime_sequences(regclass); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_runtime_sequences(t regclass) RETURNS void
    LANGUAGE plpgsql
    AS $$
    declare s regclass;
    begin
      for s in select d.objid::regclass from pg_depend d join pg_class c on c.oid = d.objid
               where c.relkind = 'S' and d.refobjid = t and d.deptype in ('a', 'i') loop
        execute format('grant usage, select on sequence %s to %I', s, public.levee_runtime());
      end loop;
    end $$;


--
-- Name: levee_scope(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_scope() RETURNS text
    LANGUAGE sql STABLE
    AS $$ select case
    when coalesce(current_setting('levee.membered', true), '') = 'on'
      and coalesce(current_setting('levee.member', true), '')
        is distinct from '=' || split_part(coalesce(current_setting('levee.scope', true), ''), ':', 1)
      then ''
    else coalesce(current_setting('levee.scope', true), '') end $$;


--
-- Name: levee_scope_parent_hold(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_scope_parent_hold(p_parent text) RETURNS boolean
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  declare v_parent text;
  begin
    if public.levee_platform() or public.levee_scope() = '' or coalesce(p_parent, '') = '' then
      return false;
    end if;
    if current_setting('transaction_read_only') = 'on' then
      select p.parent into v_parent from public.levee_scope_parent p
        where p.partition = split_part(public.levee_scope(), ':', 1);
    else
      select p.parent into v_parent from public.levee_scope_parent p
        where p.partition = split_part(public.levee_scope(), ':', 1) for share;
    end if;
    if v_parent is distinct from p_parent then
      return false;
    end if;
    perform set_config('levee.parent', '=' || v_parent, true);
    perform set_config('levee.parent_held', v_parent, true);
    return true;
  end $$;


--
-- Name: levee_scope_parent_lookup(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_scope_parent_lookup() RETURNS text
    LANGUAGE sql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ select p.parent from public.levee_scope_parent p
        where public.levee_scope() <> '' and p.partition = split_part(public.levee_scope(), ':', 1) $$;


--
-- Name: levee_scope_parent_pin(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_scope_parent_pin() RETURNS text
    LANGUAGE sql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ select '=' || case when public.levee_platform() then '' else coalesce(public.levee_scope_parent_lookup(), '') end $$;


--
-- Name: levee_scope_parent_pin_level(text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_scope_parent_pin_level(p_parent text) RETURNS boolean
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    if public.levee_platform() or public.levee_scope() <> '' or coalesce(p_parent, '') = ''
      or current_setting('transaction_read_only') <> 'on' then
      return false;
    end if;
    perform set_config('levee.parent', '=' || p_parent, true);
    return true;
  end $$;


--
-- Name: levee_scope_parent_sync(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_scope_parent_sync() RETURNS trigger
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $_$
  declare s record;
  declare v_touched text[];
  declare v_partitions text[];
  declare v_parents text[];
  declare v_empty text;
  declare v_was text := current_setting('levee.platform', true);
  begin
    select * into s from public.levee_scope_parents_source;
    if s is null or s.relation <> tg_relid then
      return null;
    end if;
    if tg_op = 'TRUNCATE' then
      delete from public.levee_scope_parent;
      delete from public.levee_partition_claim c where c.kind = 'route';
    else
      if tg_op = 'INSERT' then
        execute format('select array_agg(%1$I::text) from new_rows', s.partition_column) into v_touched;
      elsif tg_op = 'UPDATE' then
        execute format('select array_agg(p) from (select %1$I::text p from old_rows union select %1$I::text from new_rows) t', s.partition_column)
          into v_touched;
      else
        execute format('select array_agg(%1$I::text) from old_rows', s.partition_column) into v_touched;
      end if;
      -- Before any of the mapping's rows, in one order: a founding takes the same lock shared before it reads the
      -- mapping, so a partition mapped as it's founded is one or the other, never both.
      perform pg_advisory_xact_lock(hashtextextended('levee_scope_parent:' || t.p, 0))
        from (select distinct p from unnest(v_touched) p where p is not null order by p) t;
      perform set_config('levee.platform', 'on', true);
      execute format('select string_agg(%1$I::text, '', '') from %3$s where %1$I::text = any ($1) and nullif(%2$I::text, '''') is null',
        s.partition_column, s.parent_column, s.relation) into v_empty using v_touched;
      if v_empty is not null then
        raise exception 'A partition''s parent is never empty: %', v_empty using errcode = '23514';
      end if;
      -- Taken for update, in one order: a write a caller held to a parent sends holds its partition's row for share from
      -- its pin to its commit, so a move waits for it, never lands between its pin and its claims.
      perform 1 from public.levee_scope_parent m where m.partition = any (v_touched) order by m.partition for update;
      execute format('select coalesce(array_agg(%1$I::text), ''{}''), coalesce(array_agg(%2$I::text), ''{}'') from %3$s where %1$I::text = any ($1)',
        s.partition_column, s.parent_column, s.relation) into v_partitions, v_parents using v_touched;
      delete from public.levee_scope_parent m where m.partition = any (v_touched) and not (m.partition = any (v_partitions));
      insert into public.levee_scope_parent (partition, parent) select * from unnest(v_partitions, v_parents)
        on conflict (partition) do update set parent = excluded.parent where public.levee_scope_parent.parent is distinct from excluded.parent;
      -- A route is its partition's under its parent: a partition moved or gone takes its routes with it. An event's
      -- claim is the parent's, and stays.
      delete from public.levee_partition_claim c where c.kind = 'route' and c.partition = any (v_touched)
        and not exists (select 1 from public.levee_scope_parent m where m.partition = c.partition and m.parent = c.parent);
      perform set_config('levee.platform', coalesce(v_was, ''), true);
    end if;
    if to_regprocedure('public.levee_read_generation_count(text)') is not null then
      perform public.levee_read_generation_count('');
    end if;
    return null;
  end $_$;


--
-- Name: levee_scope_parents_declared(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_scope_parents_declared() RETURNS boolean
    LANGUAGE sql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ select exists (select 1 from public.levee_scope_parents_source) $$;


--
-- Name: levee_scope_parents_mistyped(regclass, name); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_scope_parents_mistyped(p_source regclass, p_parent_column name) RETURNS SETOF text
    LANGUAGE sql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
    select distinct p.polrelid::regclass::text || '.' || a.attname || ' is ' || pg_catalog.format_type(a.atttypid, a.atttypmod)
      || ', not ' || pg_catalog.format_type(s.atttypid, s.atttypmod) || ' as ' || p_source::text || '.' || p_parent_column
      || ' is, so the two could name one parent differently'
    from pg_catalog.pg_policy p
    join pg_catalog.pg_depend d on d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid
      and d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjsubid > 0
    join pg_catalog.pg_attribute a on a.attrelid = d.refobjid and a.attnum = d.refobjsubid
    join pg_catalog.pg_attribute s on s.attrelid = p_source and s.attname = p_parent_column
    where p.polname = 'levee_parent_read' and (a.atttypid, a.atttypmod) is distinct from (s.atttypid, s.atttypmod)
  $$;


--
-- Name: levee_scope_parents_problems(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_scope_parents_problems() RETURNS SETOF text
    LANGUAGE sql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
    -- A trigger fires in an ordinary session only enabled as origin or always: a replica's, or a disabled one, doesn't.
    select s.relation::text || ': its trigger ' || t.name || ' is missing, disabled, fires on a replica alone, or runs another function'
    from public.levee_scope_parents_source s
    cross join (values ('levee_scope_parent_insert'), ('levee_scope_parent_update'), ('levee_scope_parent_delete'),
      ('levee_scope_parent_truncate')) t(name)
    where not exists (select 1 from pg_catalog.pg_trigger g where g.tgrelid = s.relation and g.tgname = t.name
      and g.tgenabled in ('O', 'A') and g.tgfoid = to_regprocedure('public.levee_scope_parent_sync()'))
    union all
    select u from public.levee_scope_parents_source s cross join lateral public.levee_scope_parents_unheld(s.relation) u
    union all
    select m from public.levee_scope_parents_source s cross join lateral public.levee_scope_parents_mistyped(s.relation, s.parent_column) m
  $$;


--
-- Name: levee_scope_parents_unheld(regclass); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_scope_parents_unheld(p_source regclass) RETURNS SETOF text
    LANGUAGE sql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
    select p_source::text || ': not held by forced row-level security, so a partition could write its own parent'
    from pg_catalog.pg_class c
    where c.oid = p_source and not (c.relrowsecurity and c.relforcerowsecurity
      and exists (select 1 from pg_catalog.pg_policy p where p.polrelid = p_source))
    union all
    select p_source::text || ': its policy ' || p.polname || ' admits a write to more than the platform, so a partition could write its own parent'
    from pg_catalog.pg_policy p
    where p.polrelid = p_source and p.polpermissive and p.polcmd <> 'r'
      and (coalesce(pg_catalog.pg_get_expr(p.polwithcheck, p.polrelid), pg_catalog.pg_get_expr(p.polqual, p.polrelid), '')
             not in ('public.levee_platform()', 'levee_platform()')
        or coalesce(pg_catalog.pg_get_expr(p.polqual, p.polrelid), 'public.levee_platform()')
             not in ('public.levee_platform()', 'levee_platform()'))
  $$;


--
-- Name: levee_staff_grant(uuid, text, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_staff_grant(p_id uuid, p_address text, p_domain text) RETURNS TABLE(id uuid, granted_by text, granted_at timestamp with time zone, subjects text[])
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  #variable_conflict use_column
  declare v_subject text := public.levee_staff_platform(true);
  begin
    insert into public.levee_staff (id, address, domain, granted_by) values (p_id, p_address, p_domain, v_subject)
      on conflict do nothing;
    return query select s.id, s.granted_by, s.granted_at, public.levee_staff_subjects(s.id, s.subject) from public.levee_staff s
      where s.revoked_at is null and (s.address = p_address or s.domain = p_domain);
  end $$;


--
-- Name: levee_staff_list(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_staff_list() RETURNS TABLE(id uuid, address text, domain text, granted_by text, granted_at timestamp with time zone, revoked_at timestamp with time zone, subjects text[])
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  #variable_conflict use_column
  begin
    perform public.levee_staff_platform(false);
    return query select s.id, s.address, s.domain, s.granted_by, s.granted_at, s.revoked_at, public.levee_staff_subjects(s.id, s.subject)
      from public.levee_staff s order by s.granted_at, s.id;
  end $$;


--
-- Name: levee_staff_live(uuid, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_staff_live(p_id uuid, p_subject text) RETURNS boolean
    LANGUAGE sql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ select public.levee_staff_reader() and exists (select from public.levee_staff s
          where s.id = p_id and s.revoked_at is null
            and (s.subject = p_subject or exists (select from public.levee_staff_link l where l.staff = s.id and l.subject = p_subject))) $$;


--
-- Name: levee_staff_match(text, text[]); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_staff_match(p_subject text, p_addresses text[]) RETURNS uuid
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $_$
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
  end $_$;


--
-- Name: levee_staff_platform(boolean); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_staff_platform(p_write boolean) RETURNS text
    LANGUAGE plpgsql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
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


--
-- Name: levee_staff_reader(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_staff_reader() RETURNS boolean
    LANGUAGE sql STABLE
    SET search_path TO 'public', 'pg_temp'
    AS $$ select public.levee_platform() and coalesce(current_setting('levee.system', true), '') = 'on'
          and coalesce(current_setting('levee.subject', true), '') = 'levee.staff' $$;


--
-- Name: levee_staff_revoke(uuid); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_staff_revoke(p_id uuid) RETURNS boolean
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$
  begin
    perform public.levee_staff_platform(true);
    update public.levee_staff s set revoked_at = now() where s.id = p_id and s.revoked_at is null;
    return found;
  end $$;


--
-- Name: levee_staff_subjects(uuid, text); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_staff_subjects(p_id uuid, p_subject text) RETURNS text[]
    LANGUAGE sql STABLE
    SET search_path TO 'public', 'pg_temp'
    AS $$ select case when p_subject is not null then array[p_subject]
             else coalesce((select array_agg(l.subject order by l.linked_at, l.subject) from public.levee_staff_link l where l.staff = p_id), '{}') end $$;


--
-- Name: levee_vendor_key_secret(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.levee_vendor_key_secret() RETURNS bytea
    LANGUAGE sql STABLE SECURITY DEFINER
    SET search_path TO 'public', 'pg_temp'
    AS $$ select secret from public.levee_vendor_key_secret $$;


--
-- Name: oxbow_job_state_in_bitmask(bit, public.oxbow_job_state); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.oxbow_job_state_in_bitmask(bitmask bit, state public.oxbow_job_state) RETURNS boolean
    LANGUAGE sql IMMUTABLE
    AS $$
    SELECT CASE state
        WHEN 'available' THEN get_bit(bitmask, 7)
        WHEN 'cancelled' THEN get_bit(bitmask, 6)
        WHEN 'completed' THEN get_bit(bitmask, 5)
        WHEN 'discarded' THEN get_bit(bitmask, 4)
        WHEN 'pending'   THEN get_bit(bitmask, 3)
        WHEN 'retryable' THEN get_bit(bitmask, 2)
        WHEN 'running'   THEN get_bit(bitmask, 1)
        WHEN 'scheduled' THEN get_bit(bitmask, 0)
        ELSE 0
    END = 1;
$$;


--
-- Name: AspNetUserClaims; Type: TABLE; Schema: identity; Owner: -
--

CREATE TABLE identity."AspNetUserClaims" (
    "Id" integer NOT NULL,
    "UserId" text NOT NULL,
    "ClaimType" text,
    "ClaimValue" text
);


--
-- Name: AspNetUserClaims_Id_seq; Type: SEQUENCE; Schema: identity; Owner: -
--

ALTER TABLE identity."AspNetUserClaims" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME identity."AspNetUserClaims_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: AspNetUserLogins; Type: TABLE; Schema: identity; Owner: -
--

CREATE TABLE identity."AspNetUserLogins" (
    "LoginProvider" character varying(128) NOT NULL,
    "ProviderKey" character varying(128) NOT NULL,
    "ProviderDisplayName" text,
    "UserId" text NOT NULL
);


--
-- Name: AspNetUserPasskeys; Type: TABLE; Schema: identity; Owner: -
--

CREATE TABLE identity."AspNetUserPasskeys" (
    "CredentialId" bytea NOT NULL,
    "UserId" text NOT NULL,
    "Data" jsonb NOT NULL
);


--
-- Name: AspNetUserTokens; Type: TABLE; Schema: identity; Owner: -
--

CREATE TABLE identity."AspNetUserTokens" (
    "UserId" text NOT NULL,
    "LoginProvider" character varying(128) NOT NULL,
    "Name" character varying(128) NOT NULL,
    "Value" text
);


--
-- Name: AspNetUsers; Type: TABLE; Schema: identity; Owner: -
--

CREATE TABLE identity."AspNetUsers" (
    "Id" text NOT NULL,
    "UserName" character varying(256),
    "NormalizedUserName" character varying(256),
    "Email" character varying(256),
    "NormalizedEmail" character varying(256),
    "EmailConfirmed" boolean NOT NULL,
    "PasswordHash" text,
    "SecurityStamp" text,
    "ConcurrencyStamp" text,
    "PhoneNumber" character varying(256),
    "PhoneNumberConfirmed" boolean NOT NULL,
    "TwoFactorEnabled" boolean NOT NULL,
    "LockoutEnd" timestamp with time zone,
    "LockoutEnabled" boolean NOT NULL,
    "AccessFailedCount" integer NOT NULL
);


--
-- Name: OpenIddictApplications; Type: TABLE; Schema: identity; Owner: -
--

CREATE TABLE identity."OpenIddictApplications" (
    "Id" text NOT NULL,
    "ApplicationType" character varying(50),
    "ClientId" character varying(100),
    "ClientSecret" text,
    "ClientType" character varying(50),
    "ConcurrencyToken" character varying(50),
    "ConsentType" character varying(50),
    "DisplayName" text,
    "DisplayNames" text,
    "JsonWebKeySet" text,
    "Permissions" text,
    "PostLogoutRedirectUris" text,
    "Properties" text,
    "RedirectUris" text,
    "Requirements" text,
    "Settings" text
);


--
-- Name: OpenIddictAuthorizations; Type: TABLE; Schema: identity; Owner: -
--

CREATE TABLE identity."OpenIddictAuthorizations" (
    "Id" text NOT NULL,
    "ApplicationId" text,
    "ConcurrencyToken" character varying(50),
    "CreationDate" timestamp with time zone,
    "Properties" text,
    "Scopes" text,
    "Status" character varying(50),
    "Subject" character varying(400),
    "Type" character varying(50)
);


--
-- Name: OpenIddictScopes; Type: TABLE; Schema: identity; Owner: -
--

CREATE TABLE identity."OpenIddictScopes" (
    "Id" text NOT NULL,
    "ConcurrencyToken" character varying(50),
    "Description" text,
    "Descriptions" text,
    "DisplayName" text,
    "DisplayNames" text,
    "Name" character varying(200),
    "Properties" text,
    "Resources" text
);


--
-- Name: OpenIddictTokens; Type: TABLE; Schema: identity; Owner: -
--

CREATE TABLE identity."OpenIddictTokens" (
    "Id" text NOT NULL,
    "ApplicationId" text,
    "AuthorizationId" text,
    "ConcurrencyToken" character varying(50),
    "CreationDate" timestamp with time zone,
    "ExpirationDate" timestamp with time zone,
    "Payload" text,
    "Properties" text,
    "RedemptionDate" timestamp with time zone,
    "ReferenceId" character varying(100),
    "Status" character varying(50),
    "Subject" character varying(400),
    "Type" character varying(150)
);


--
-- Name: levee_consent_requests; Type: TABLE; Schema: identity; Owner: -
--

CREATE TABLE identity.levee_consent_requests (
    id uuid NOT NULL,
    subject text NOT NULL,
    client_id text NOT NULL,
    request jsonb NOT NULL,
    partitions text[] NOT NULL,
    created_at timestamp with time zone NOT NULL,
    consumed_at timestamp with time zone
);


--
-- Name: levee_ended_sessions; Type: TABLE; Schema: identity; Owner: -
--

CREATE TABLE identity.levee_ended_sessions (
    session text NOT NULL,
    subject text NOT NULL,
    ended_at timestamp with time zone NOT NULL,
    signed_out_at timestamp with time zone,
    told_at timestamp with time zone,
    stranded_at timestamp with time zone,
    CONSTRAINT levee_ended_sessions_session_check CHECK ((session <> ''::text)),
    CONSTRAINT levee_ended_sessions_subject_check CHECK ((subject <> ''::text))
);


--
-- Name: levee_external_schemes; Type: TABLE; Schema: identity; Owner: -
--

CREATE TABLE identity.levee_external_schemes (
    name character varying(128) NOT NULL,
    issuer text NOT NULL,
    bound_at timestamp with time zone NOT NULL,
    CONSTRAINT levee_external_schemes_issuer_check CHECK ((issuer <> ''::text)),
    CONSTRAINT levee_external_schemes_name_check CHECK (((name)::text <> ''::text))
);


--
-- Name: levee_guests; Type: TABLE; Schema: identity; Owner: -
--

CREATE TABLE identity.levee_guests (
    subject text NOT NULL,
    client text,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    member text,
    proof text,
    decided_at timestamp with time zone,
    promoted_at timestamp with time zone,
    deleted_at timestamp with time zone,
    used_at timestamp with time zone,
    keeps text,
    return_key bytea,
    return_hash bytea,
    return_client text,
    return_url text,
    device bytea,
    handoff_hash bytea,
    handoff_client text,
    handoff_authorization text,
    handoff_until timestamp with time zone,
    web_client text,
    CONSTRAINT levee_guests_member_check CHECK ((member <> ''::text)),
    CONSTRAINT levee_guests_proof_check CHECK ((proof <> ''::text)),
    CONSTRAINT levee_guests_subject_check CHECK ((subject <> ''::text)),
    CONSTRAINT levee_guests_web_client_check CHECK ((web_client <> ''::text))
);


--
-- Name: levee_identity_server_migrations; Type: TABLE; Schema: identity; Owner: -
--

CREATE TABLE identity.levee_identity_server_migrations (
    "MigrationId" character varying(150) NOT NULL,
    "ProductVersion" character varying(32) NOT NULL
);


--
-- Name: levee_identity_users_migrations; Type: TABLE; Schema: identity; Owner: -
--

CREATE TABLE identity.levee_identity_users_migrations (
    "MigrationId" character varying(150) NOT NULL,
    "ProductVersion" character varying(32) NOT NULL
);


--
-- Name: levee_keys; Type: TABLE; Schema: identity; Owner: -
--

CREATE TABLE identity.levee_keys (
    purpose text NOT NULL,
    key bytea NOT NULL,
    CONSTRAINT levee_keys_purpose_check CHECK ((purpose <> ''::text))
);


--
-- Name: levee_login_evidence; Type: TABLE; Schema: identity; Owner: -
--

CREATE TABLE identity.levee_login_evidence (
    login_provider character varying(128) NOT NULL,
    provider_key character varying(128) NOT NULL,
    claims jsonb,
    answered_at timestamp with time zone NOT NULL,
    attached_at timestamp with time zone NOT NULL
);


--
-- Name: levee_provisionings; Type: TABLE; Schema: identity; Owner: -
--

CREATE TABLE identity.levee_provisionings (
    subject text NOT NULL,
    provider character varying(128) NOT NULL,
    provider_key character varying(128) NOT NULL,
    partition text NOT NULL,
    evidence text,
    address text,
    attached_at timestamp with time zone NOT NULL,
    done_at timestamp with time zone,
    CONSTRAINT levee_provisionings_partition_check CHECK ((partition <> ''::text)),
    CONSTRAINT levee_provisionings_provider_check CHECK (((provider)::text <> ''::text)),
    CONSTRAINT levee_provisionings_provider_key_check CHECK (((provider_key)::text <> ''::text))
);


--
-- Name: levee_registrations; Type: TABLE; Schema: identity; Owner: -
--

CREATE TABLE identity.levee_registrations (
    subject text NOT NULL,
    started_at timestamp with time zone NOT NULL
);


--
-- Name: levee_sign_in_codes; Type: TABLE; Schema: identity; Owner: -
--

CREATE TABLE identity.levee_sign_in_codes (
    id uuid NOT NULL,
    address text NOT NULL,
    purpose text NOT NULL,
    client text,
    key bytea NOT NULL,
    hash bytea NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    attempts integer DEFAULT 0 NOT NULL,
    consumed_at timestamp with time zone,
    CONSTRAINT levee_sign_in_codes_address_check CHECK ((address <> ''::text)),
    CONSTRAINT levee_sign_in_codes_purpose_check CHECK ((purpose <> ''::text))
);


--
-- Name: levee_third_party_clients; Type: TABLE; Schema: identity; Owner: -
--

CREATE TABLE identity.levee_third_party_clients (
    client_id text NOT NULL,
    kind text NOT NULL,
    address text,
    created_at timestamp with time zone NOT NULL,
    used_at timestamp with time zone,
    fresh_until timestamp with time zone,
    CONSTRAINT levee_third_party_clients_kind_check CHECK ((kind = ANY (ARRAY['metadata'::text, 'registered'::text])))
);


--
-- Name: __EFMigrationsHistory; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public."__EFMigrationsHistory" (
    "MigrationId" character varying(150) NOT NULL,
    "ProductVersion" character varying(32) NOT NULL
);


--
-- Name: bills; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.bills (
    "Id" uuid NOT NULL,
    "Tenant" text NOT NULL,
    "DueAt" timestamp with time zone NOT NULL,
    "IssuedAt" timestamp with time zone
);

ALTER TABLE ONLY public.bills FORCE ROW LEVEL SECURITY;


--
-- Name: campaign_estimates; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.campaign_estimates (
    campaign_id uuid NOT NULL,
    tenant text NOT NULL,
    inputs text NOT NULL,
    engine integer NOT NULL,
    policy integer NOT NULL,
    quick boolean NOT NULL,
    cost numeric NOT NULL,
    computed_at timestamp with time zone DEFAULT now() NOT NULL
);

ALTER TABLE ONLY public.campaign_estimates FORCE ROW LEVEL SECURITY;


--
-- Name: campaigns; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.campaigns (
    "Id" uuid NOT NULL,
    "Tenant" text NOT NULL,
    "Name" text NOT NULL,
    "Rate" numeric NOT NULL,
    "Allowance" numeric NOT NULL
);

ALTER TABLE ONLY public.campaigns FORCE ROW LEVEL SECURITY;


--
-- Name: digests; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.digests (
    tenant text NOT NULL,
    day date NOT NULL,
    notes integer NOT NULL
);

ALTER TABLE ONLY public.digests FORCE ROW LEVEL SECURITY;


--
-- Name: drive_connections; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.drive_connections (
    "Id" uuid NOT NULL,
    "Tenant" text NOT NULL,
    "Member" text NOT NULL,
    "Attempt" uuid,
    "Grant" uuid NOT NULL
);

ALTER TABLE ONLY public.drive_connections FORCE ROW LEVEL SECURITY;


--
-- Name: levee_api_key; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_api_key (
    id uuid NOT NULL,
    prefix text NOT NULL,
    hash bytea NOT NULL,
    scope_key text NOT NULL,
    access text[] NOT NULL,
    issued_by text NOT NULL,
    issued_at timestamp with time zone DEFAULT now() NOT NULL,
    expires_at timestamp with time zone,
    revoked_at timestamp with time zone,
    last_used_at timestamp with time zone,
    CONSTRAINT levee_api_key_access_check CHECK ((cardinality(access) > 0)),
    CONSTRAINT levee_api_key_hash_check CHECK ((octet_length(hash) = 32)),
    CONSTRAINT levee_api_key_issued_by_check CHECK ((issued_by <> ''::text)),
    CONSTRAINT levee_api_key_prefix_check CHECK ((prefix <> ''::text)),
    CONSTRAINT levee_api_key_scope_key_check CHECK ((scope_key <> ''::text))
);


--
-- Name: levee_audit; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_audit (
    id uuid NOT NULL,
    at timestamp with time zone NOT NULL,
    scope text,
    subject text NOT NULL,
    operation text NOT NULL,
    input jsonb NOT NULL,
    result jsonb,
    subject_kind text,
    entry text,
    credential text,
    trace_id text,
    app_version text,
    events jsonb,
    http jsonb,
    txid xid8 DEFAULT pg_current_xact_id(),
    ui jsonb,
    client text,
    parent text
);

ALTER TABLE ONLY public.levee_audit FORCE ROW LEVEL SECURITY;


--
-- Name: levee_audit_aggregate; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_audit_aggregate (
    audit_id uuid NOT NULL,
    scope text,
    root_schema text NOT NULL,
    root_table text NOT NULL,
    root_id text NOT NULL,
    version_from bigint,
    version_to bigint
);

ALTER TABLE ONLY public.levee_audit_aggregate FORCE ROW LEVEL SECURITY;


--
-- Name: levee_audit_part; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_audit_part (
    audit_id uuid NOT NULL,
    seq integer NOT NULL,
    scope text,
    root_schema text NOT NULL,
    root_table text NOT NULL,
    root_id text NOT NULL,
    part_schema text NOT NULL,
    part_table text NOT NULL,
    part_id text NOT NULL,
    change text NOT NULL,
    changes jsonb NOT NULL,
    CONSTRAINT levee_audit_part_change_check CHECK ((change = ANY (ARRAY['added'::text, 'changed'::text, 'removed'::text])))
);

ALTER TABLE ONLY public.levee_audit_part FORCE ROW LEVEL SECURITY;


--
-- Name: levee_billed_send; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_billed_send (
    id uuid NOT NULL,
    at timestamp with time zone NOT NULL,
    scope text,
    subject text NOT NULL,
    operation text NOT NULL,
    provider text NOT NULL,
    action text NOT NULL,
    outcome text,
    status integer,
    failure text,
    may_have_reached boolean,
    attempts integer,
    ended_at timestamp with time zone,
    connection text,
    retry_of uuid,
    origin text,
    job_table regclass,
    job_id bigint,
    CONSTRAINT levee_billed_send_outcome_check CHECK ((outcome = ANY (ARRAY['answered'::text, 'failed'::text, 'unsent'::text])))
);

ALTER TABLE ONLY public.levee_billed_send FORCE ROW LEVEL SECURITY;


--
-- Name: levee_event_cursor; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_event_cursor (
    drain text NOT NULL,
    txid xid8 DEFAULT '0'::xid8 NOT NULL,
    id uuid DEFAULT '00000000-0000-0000-0000-000000000000'::uuid NOT NULL,
    since pg_snapshot,
    phase text DEFAULT 'txid'::text NOT NULL,
    before_at timestamp with time zone DEFAULT '-infinity'::timestamp with time zone NOT NULL,
    pending_at timestamp with time zone,
    pending_txid xid8,
    pending_id uuid,
    pass pg_snapshot,
    pass_txid xid8,
    pass_id uuid,
    pass_pending_txid xid8,
    pass_pending_id uuid,
    CONSTRAINT levee_event_cursor_pass CHECK ((((pass_txid IS NULL) = (pass_id IS NULL)) AND ((pass_pending_txid IS NULL) = (pass_pending_id IS NULL)) AND ((pass IS NOT NULL) OR ((pass_txid IS NULL) AND (pass_pending_txid IS NULL))))),
    CONSTRAINT levee_event_cursor_phase_check CHECK ((phase = ANY (ARRAY['before'::text, 'txid'::text])))
);


--
-- Name: levee_event_rejected; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_event_rejected (
    drain text NOT NULL,
    event_id text NOT NULL,
    source text NOT NULL,
    reason text NOT NULL,
    at timestamp with time zone DEFAULT now() NOT NULL,
    event jsonb NOT NULL
);


--
-- Name: levee_event_replay; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_event_replay (
    drain text NOT NULL,
    event_id text NOT NULL,
    requested_at timestamp with time zone DEFAULT now() NOT NULL,
    pending boolean DEFAULT false NOT NULL
);


--
-- Name: levee_idempotency; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_idempotency (
    scope text NOT NULL,
    subject text NOT NULL,
    operation text NOT NULL,
    key text NOT NULL,
    input_hash bytea NOT NULL,
    result text,
    expires_at timestamp with time zone NOT NULL,
    parent text
);

ALTER TABLE ONLY public.levee_idempotency FORCE ROW LEVEL SECURITY;


--
-- Name: levee_inbound_decision; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_inbound_decision (
    receipt uuid NOT NULL,
    step text NOT NULL,
    result text NOT NULL,
    at timestamp with time zone DEFAULT clock_timestamp() NOT NULL
);


--
-- Name: levee_inbound_platform_write; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_inbound_platform_write (
    receipt uuid NOT NULL,
    tx bigint NOT NULL
);


--
-- Name: levee_invitation; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_invitation (
    id uuid NOT NULL,
    partition text NOT NULL,
    address text NOT NULL,
    canonical text NOT NULL,
    role text NOT NULL,
    invited_by text NOT NULL,
    invited_at timestamp with time zone DEFAULT now() NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    state text DEFAULT 'pending'::text NOT NULL,
    ended_at timestamp with time zone,
    ended_by text,
    CONSTRAINT levee_invitation_address_check CHECK ((address <> ''::text)),
    CONSTRAINT levee_invitation_canonical_check CHECK ((canonical <> ''::text)),
    CONSTRAINT levee_invitation_invited_by_check CHECK ((invited_by <> ''::text)),
    CONSTRAINT levee_invitation_partition_check CHECK ((partition <> ''::text)),
    CONSTRAINT levee_invitation_role_check CHECK ((role <> ''::text)),
    CONSTRAINT levee_invitation_state_check CHECK ((state = ANY (ARRAY['pending'::text, 'accepted'::text, 'declined'::text, 'revoked'::text])))
);


--
-- Name: levee_job_reached; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_job_reached (
    job_table regclass NOT NULL,
    job_id bigint NOT NULL,
    at timestamp with time zone DEFAULT clock_timestamp() NOT NULL
);


--
-- Name: levee_membership; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_membership (
    partition text NOT NULL,
    subject text NOT NULL,
    role text NOT NULL,
    granted_at timestamp with time zone DEFAULT now() NOT NULL,
    CONSTRAINT levee_membership_partition_check CHECK ((partition <> ''::text)),
    CONSTRAINT levee_membership_role_check CHECK ((role <> ''::text)),
    CONSTRAINT levee_membership_subject_check CHECK ((subject <> ''::text))
);


--
-- Name: levee_oauth_code; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_oauth_code (
    provider text NOT NULL,
    digest bytea NOT NULL,
    scope text NOT NULL,
    connection text NOT NULL,
    at timestamp with time zone DEFAULT now() NOT NULL,
    CONSTRAINT levee_oauth_code_digest_check CHECK ((octet_length(digest) = 32))
);


--
-- Name: levee_oauth_grant_retired; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_oauth_grant_retired (
    connection text NOT NULL,
    at timestamp with time zone DEFAULT now() NOT NULL
);


--
-- Name: levee_once; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_once (
    id uuid NOT NULL,
    scope text,
    effect text NOT NULL,
    key text NOT NULL,
    state text NOT NULL,
    connection text,
    origin text,
    claim uuid,
    claimed_until timestamp with time zone,
    handed_at timestamp with time zone,
    resend_after timestamp with time zone,
    turn bigint DEFAULT 0 NOT NULL,
    at timestamp with time zone NOT NULL,
    ended_at timestamp with time zone,
    expires_at timestamp with time zone,
    job_table regclass,
    job_id bigint,
    CONSTRAINT levee_once_state_check CHECK ((state = ANY (ARRAY['pending'::text, 'landed'::text, 'unsent'::text])))
);

ALTER TABLE ONLY public.levee_once FORCE ROW LEVEL SECURITY;


--
-- Name: levee_parent_invitation; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_parent_invitation (
    id uuid NOT NULL,
    parent text NOT NULL,
    address text NOT NULL,
    canonical text NOT NULL,
    role text NOT NULL,
    invited_by text NOT NULL,
    invited_at timestamp with time zone DEFAULT now() NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    state text DEFAULT 'pending'::text NOT NULL,
    ended_at timestamp with time zone,
    ended_by text,
    CONSTRAINT levee_parent_invitation_address_check CHECK ((address <> ''::text)),
    CONSTRAINT levee_parent_invitation_canonical_check CHECK ((canonical <> ''::text)),
    CONSTRAINT levee_parent_invitation_invited_by_check CHECK ((invited_by <> ''::text)),
    CONSTRAINT levee_parent_invitation_parent_check CHECK ((parent <> ''::text)),
    CONSTRAINT levee_parent_invitation_role_check CHECK ((role <> ''::text)),
    CONSTRAINT levee_parent_invitation_state_check CHECK ((state = ANY (ARRAY['pending'::text, 'accepted'::text, 'declined'::text, 'revoked'::text])))
);


--
-- Name: levee_parent_membership; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_parent_membership (
    parent text NOT NULL,
    subject text NOT NULL,
    role text NOT NULL,
    granted_at timestamp with time zone DEFAULT now() NOT NULL,
    CONSTRAINT levee_parent_membership_parent_check CHECK ((parent <> ''::text)),
    CONSTRAINT levee_parent_membership_role_check CHECK ((role <> ''::text)),
    CONSTRAINT levee_parent_membership_subject_check CHECK ((subject <> ''::text))
);


--
-- Name: levee_partition_claim; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_partition_claim (
    parent text NOT NULL,
    kind text NOT NULL,
    key text NOT NULL,
    partition text NOT NULL,
    at timestamp with time zone DEFAULT now() NOT NULL,
    CONSTRAINT levee_partition_claim_key_check CHECK ((key <> ''::text)),
    CONSTRAINT levee_partition_claim_kind_check CHECK ((kind = ANY (ARRAY['dedup'::text, 'route'::text])))
);


--
-- Name: levee_process_job_table; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_process_job_table (
    job_table regclass NOT NULL
);


--
-- Name: levee_quota; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_quota (
    name text NOT NULL,
    key text NOT NULL,
    window_start timestamp with time zone NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    count integer NOT NULL
);


--
-- Name: levee_quota_secret; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_quota_secret (
    one boolean DEFAULT true NOT NULL,
    secret bytea NOT NULL,
    CONSTRAINT levee_quota_secret_one_check CHECK (one),
    CONSTRAINT levee_quota_secret_secret_check CHECK ((octet_length(secret) = 64))
);


--
-- Name: levee_read_generation; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_read_generation (
    partition text NOT NULL,
    writes bigint NOT NULL
);


--
-- Name: levee_registered_client; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_registered_client (
    id uuid NOT NULL,
    client_id text NOT NULL,
    hash bytea NOT NULL,
    scope_key text,
    access text[] NOT NULL,
    issued_by text NOT NULL,
    issued_at timestamp with time zone DEFAULT now() NOT NULL,
    activated_at timestamp with time zone,
    revoked_at timestamp with time zone,
    parent text,
    handed_over_at timestamp with time zone DEFAULT now(),
    CONSTRAINT levee_registered_client_access_check CHECK ((cardinality(access) > 0)),
    CONSTRAINT levee_registered_client_bound CHECK ((num_nonnulls(scope_key, parent) = 1)),
    CONSTRAINT levee_registered_client_client_id_check CHECK ((client_id <> ''::text)),
    CONSTRAINT levee_registered_client_hash_check CHECK ((octet_length(hash) = 32)),
    CONSTRAINT levee_registered_client_issued_by_check CHECK ((issued_by <> ''::text)),
    CONSTRAINT levee_registered_client_parent_check CHECK ((parent <> ''::text)),
    CONSTRAINT levee_registered_client_scope_key_check CHECK ((scope_key <> ''::text))
);


--
-- Name: levee_scope_parent; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_scope_parent (
    partition text NOT NULL,
    parent text NOT NULL,
    CONSTRAINT levee_scope_parent_parent_check CHECK ((parent <> ''::text))
);


--
-- Name: levee_scope_parents_source; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_scope_parents_source (
    only_one boolean DEFAULT true NOT NULL,
    relation regclass NOT NULL,
    partition_column name NOT NULL,
    parent_column name NOT NULL,
    CONSTRAINT levee_scope_parents_source_only_one_check CHECK (only_one)
);


--
-- Name: levee_staff; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_staff (
    id uuid NOT NULL,
    address text,
    domain text,
    subject text,
    granted_by text NOT NULL,
    granted_at timestamp with time zone DEFAULT now() NOT NULL,
    revoked_at timestamp with time zone,
    CONSTRAINT levee_staff_address_check CHECK ((address <> ''::text)),
    CONSTRAINT levee_staff_check CHECK (((address IS NULL) <> (domain IS NULL))),
    CONSTRAINT levee_staff_check1 CHECK (((subject IS NULL) OR (address IS NOT NULL))),
    CONSTRAINT levee_staff_domain_check CHECK ((domain <> ''::text)),
    CONSTRAINT levee_staff_granted_by_check CHECK ((granted_by <> ''::text)),
    CONSTRAINT levee_staff_subject_check CHECK ((subject <> ''::text))
);


--
-- Name: levee_staff_link; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_staff_link (
    staff uuid NOT NULL,
    subject text NOT NULL,
    linked_at timestamp with time zone DEFAULT now() NOT NULL,
    CONSTRAINT levee_staff_link_subject_check CHECK ((subject <> ''::text))
);


--
-- Name: levee_vendor_key_secret; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.levee_vendor_key_secret (
    one boolean DEFAULT true NOT NULL,
    secret bytea NOT NULL,
    CONSTRAINT levee_vendor_key_secret_one_check CHECK (one),
    CONSTRAINT levee_vendor_key_secret_secret_check CHECK ((octet_length(secret) = 32))
);


--
-- Name: notes; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.notes (
    "Id" uuid NOT NULL,
    "Tenant" text NOT NULL,
    "Text" text NOT NULL,
    "CreatedAt" timestamp with time zone NOT NULL,
    levee_txid xid8 DEFAULT pg_current_xact_id() NOT NULL
);

ALTER TABLE ONLY public.notes FORCE ROW LEVEL SECURITY;


--
-- Name: onboarding_checklists; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.onboarding_checklists (
    "Id" uuid NOT NULL,
    "Tenant" text NOT NULL,
    "Title" text NOT NULL,
    "Done" boolean NOT NULL
);

ALTER TABLE ONLY public.onboarding_checklists FORCE ROW LEVEL SECURITY;


--
-- Name: operators; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.operators (
    "Id" uuid NOT NULL,
    "Subject" text NOT NULL,
    "AddedAt" timestamp with time zone NOT NULL
);

ALTER TABLE ONLY public.operators FORCE ROW LEVEL SECURITY;


--
-- Name: oxbow_batch; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.oxbow_batch (
    id bigint NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    finalized_at timestamp with time zone,
    total integer NOT NULL,
    completed integer,
    discarded integer,
    cancelled integer,
    on_complete jsonb,
    on_success jsonb,
    on_complete_job_id bigint,
    on_success_job_id bigint,
    CONSTRAINT oxbow_batch_total_not_negative CHECK ((total >= 0))
);


--
-- Name: oxbow_batch_id_seq; Type: SEQUENCE; Schema: public; Owner: -
--

CREATE SEQUENCE public.oxbow_batch_id_seq
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1;


--
-- Name: oxbow_batch_id_seq; Type: SEQUENCE OWNED BY; Schema: public; Owner: -
--

ALTER SEQUENCE public.oxbow_batch_id_seq OWNED BY public.oxbow_batch.id;


--
-- Name: oxbow_job; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.oxbow_job (
    id bigint NOT NULL,
    state public.oxbow_job_state DEFAULT 'available'::public.oxbow_job_state NOT NULL,
    attempt smallint DEFAULT 0 NOT NULL,
    max_attempts smallint DEFAULT 25 NOT NULL,
    attempted_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    finalized_at timestamp with time zone,
    scheduled_at timestamp with time zone DEFAULT now() NOT NULL,
    priority smallint DEFAULT 1 NOT NULL,
    args jsonb NOT NULL,
    attempted_by text[],
    errors jsonb[],
    kind text NOT NULL,
    metadata jsonb DEFAULT '{}'::jsonb NOT NULL,
    queue text DEFAULT 'default'::text NOT NULL,
    tags character varying(255)[] DEFAULT '{}'::character varying[] NOT NULL,
    unique_key bytea,
    unique_states bit(8),
    batch_id bigint,
    sequence_key text,
    sequence_continue_on smallint,
    partition_key text,
    levee_enqueued_in xid8 DEFAULT pg_current_xact_id(),
    CONSTRAINT oxbow_job_finalized_or_finalized_at_null CHECK ((((finalized_at IS NULL) AND (state <> ALL (ARRAY['cancelled'::public.oxbow_job_state, 'completed'::public.oxbow_job_state, 'discarded'::public.oxbow_job_state]))) OR ((finalized_at IS NOT NULL) AND (state = ANY (ARRAY['cancelled'::public.oxbow_job_state, 'completed'::public.oxbow_job_state, 'discarded'::public.oxbow_job_state]))))),
    CONSTRAINT oxbow_job_kind_length CHECK (((char_length(kind) > 0) AND (char_length(kind) < 128))),
    CONSTRAINT oxbow_job_max_attempts_is_positive CHECK ((max_attempts > 0)),
    CONSTRAINT oxbow_job_partition_key_length CHECK (((char_length(partition_key) > 0) AND (char_length(partition_key) < 256))),
    CONSTRAINT oxbow_job_priority_in_range CHECK (((priority >= 1) AND (priority <= 4))),
    CONSTRAINT oxbow_job_queue_length CHECK (((char_length(queue) > 0) AND (char_length(queue) < 128)))
);


--
-- Name: oxbow_job_id_seq; Type: SEQUENCE; Schema: public; Owner: -
--

CREATE SEQUENCE public.oxbow_job_id_seq
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1;


--
-- Name: oxbow_job_id_seq; Type: SEQUENCE OWNED BY; Schema: public; Owner: -
--

ALTER SEQUENCE public.oxbow_job_id_seq OWNED BY public.oxbow_job.id;


--
-- Name: oxbow_job_step; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.oxbow_job_step (
    job_id bigint NOT NULL,
    name text NOT NULL,
    output jsonb NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    CONSTRAINT oxbow_job_step_name_length CHECK (((char_length(name) > 0) AND (char_length(name) < 256)))
);


--
-- Name: oxbow_leader; Type: TABLE; Schema: public; Owner: -
--

CREATE UNLOGGED TABLE public.oxbow_leader (
    elected_at timestamp with time zone NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    leader_id text NOT NULL,
    name text DEFAULT 'default'::text NOT NULL,
    CONSTRAINT oxbow_leader_leader_id_length CHECK (((char_length(leader_id) > 0) AND (char_length(leader_id) < 128))),
    CONSTRAINT oxbow_leader_name_default CHECK ((name = 'default'::text))
);


--
-- Name: oxbow_migration; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.oxbow_migration (
    version integer NOT NULL,
    applied_at timestamp with time zone DEFAULT now() NOT NULL
);


--
-- Name: oxbow_periodic_job; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.oxbow_periodic_job (
    name text NOT NULL,
    registered_in_code boolean DEFAULT false NOT NULL,
    kind text,
    args jsonb,
    options jsonb,
    cron text,
    time_zone text,
    every interval,
    paused_at timestamp with time zone,
    next_run_at timestamp with time zone,
    last_run_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    CONSTRAINT oxbow_periodic_job_name_length CHECK (((char_length(name) > 0) AND (char_length(name) < 256))),
    CONSTRAINT oxbow_periodic_job_one_schedule CHECK (((cron IS NULL) <> (every IS NULL))),
    CONSTRAINT oxbow_periodic_job_stored_definition CHECK ((registered_in_code OR ((kind IS NOT NULL) AND (args IS NOT NULL))))
);


--
-- Name: oxbow_queue; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.oxbow_queue (
    name text NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    metadata jsonb DEFAULT '{}'::jsonb NOT NULL,
    paused_at timestamp with time zone,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    rate_limit_tat timestamp with time zone
);


--
-- Name: oxbow_rate_limit; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.oxbow_rate_limit (
    queue text NOT NULL,
    partition_key text NOT NULL,
    tat timestamp with time zone NOT NULL
);


--
-- Name: platform_accounts; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.platform_accounts (
    "Id" uuid NOT NULL,
    "Vendor" text NOT NULL,
    "WebhookKeyA" bytea,
    "WebhookKeyB" bytea,
    "NewestWebhookKeyIsB" boolean NOT NULL,
    "Enabled" boolean NOT NULL
);

ALTER TABLE ONLY public.platform_accounts FORCE ROW LEVEL SECURITY;


--
-- Name: reminders; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.reminders (
    "Id" uuid NOT NULL,
    "Tenant" text NOT NULL,
    "Job" bigint NOT NULL,
    "CalledOff" boolean NOT NULL
);

ALTER TABLE ONLY public.reminders FORCE ROW LEVEL SECURITY;


--
-- Name: restore_attempts; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.restore_attempts (
    "Id" uuid NOT NULL,
    "Tenant" text NOT NULL,
    "Export" text NOT NULL,
    "Lines" integer NOT NULL,
    "TriedBy" text NOT NULL,
    "At" timestamp with time zone NOT NULL
);

ALTER TABLE ONLY public.restore_attempts FORCE ROW LEVEL SECURITY;


--
-- Name: sent_messages; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.sent_messages (
    "Id" uuid NOT NULL,
    "Connection" uuid NOT NULL,
    "Tenant" text NOT NULL,
    "AcmeId" text NOT NULL,
    "SentAt" timestamp with time zone NOT NULL,
    "Status" text NOT NULL,
    "StatusSequence" bigint NOT NULL,
    "Settled" boolean NOT NULL
);

ALTER TABLE ONLY public.sent_messages FORCE ROW LEVEL SECURITY;


--
-- Name: sign_on_domains; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.sign_on_domains (
    "Id" uuid NOT NULL,
    "Tenant" text NOT NULL,
    "Provider" uuid NOT NULL,
    "Name" text NOT NULL,
    "Verified" boolean NOT NULL
);

ALTER TABLE ONLY public.sign_on_domains FORCE ROW LEVEL SECURITY;


--
-- Name: sign_on_providers; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.sign_on_providers (
    "Id" uuid NOT NULL,
    "Tenant" text NOT NULL,
    "Issuer" text NOT NULL,
    "ClientId" text NOT NULL,
    "Client" bytea
);

ALTER TABLE ONLY public.sign_on_providers FORCE ROW LEVEL SECURITY;


--
-- Name: subscriptions; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.subscriptions (
    "Id" uuid NOT NULL,
    "Tenant" text NOT NULL,
    "Monthly" numeric NOT NULL,
    "PaidThrough" date NOT NULL
);

ALTER TABLE ONLY public.subscriptions FORCE ROW LEVEL SECURITY;


--
-- Name: team_members; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.team_members (
    id uuid NOT NULL,
    team_id uuid NOT NULL,
    tenant text NOT NULL,
    email text NOT NULL,
    lead boolean NOT NULL,
    rank text NOT NULL
);

ALTER TABLE ONLY public.team_members FORCE ROW LEVEL SECURITY;


--
-- Name: teams; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.teams (
    id uuid NOT NULL,
    tenant text NOT NULL,
    name text NOT NULL
);

ALTER TABLE ONLY public.teams FORCE ROW LEVEL SECURITY;


--
-- Name: tenant_connections; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.tenant_connections (
    "Id" uuid NOT NULL,
    "Tenant" text NOT NULL,
    "Account" bytea NOT NULL,
    "LedgerClient" bytea,
    "Enabled" boolean NOT NULL,
    "NewestWebhookKeyIsB" boolean DEFAULT false NOT NULL,
    "WebhookKeyA" bytea,
    "WebhookKeyB" bytea
);

ALTER TABLE ONLY public.tenant_connections FORCE ROW LEVEL SECURITY;


--
-- Name: tenant_webhooks; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.tenant_webhooks (
    "Id" uuid NOT NULL,
    "Tenant" text NOT NULL,
    "Endpoint" text NOT NULL,
    "SecretA" bytea,
    "SecretB" bytea,
    "NewestSecretIsB" boolean NOT NULL
);

ALTER TABLE ONLY public.tenant_webhooks FORCE ROW LEVEL SECURITY;


--
-- Name: text_lines; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.text_lines (
    "Id" uuid NOT NULL,
    "Organization" text NOT NULL,
    "Profile" text NOT NULL,
    "WebhookKeyA" bytea,
    "WebhookKeyB" bytea,
    "NewestWebhookKeyIsB" boolean NOT NULL,
    "Enabled" boolean NOT NULL
);

ALTER TABLE ONLY public.text_lines FORCE ROW LEVEL SECURITY;


--
-- Name: oxbow_batch id; Type: DEFAULT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.oxbow_batch ALTER COLUMN id SET DEFAULT nextval('public.oxbow_batch_id_seq'::regclass);


--
-- Name: oxbow_job id; Type: DEFAULT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.oxbow_job ALTER COLUMN id SET DEFAULT nextval('public.oxbow_job_id_seq'::regclass);


--
-- Data for Name: AspNetUserClaims; Type: TABLE DATA; Schema: identity; Owner: -
--



--
-- Data for Name: AspNetUserLogins; Type: TABLE DATA; Schema: identity; Owner: -
--



--
-- Data for Name: AspNetUserPasskeys; Type: TABLE DATA; Schema: identity; Owner: -
--



--
-- Data for Name: AspNetUserTokens; Type: TABLE DATA; Schema: identity; Owner: -
--



--
-- Data for Name: AspNetUsers; Type: TABLE DATA; Schema: identity; Owner: -
--



--
-- Data for Name: OpenIddictApplications; Type: TABLE DATA; Schema: identity; Owner: -
--

INSERT INTO identity."OpenIddictApplications" VALUES ('c1ca8e43-2f53-4061-b3db-248c244623c9', NULL, 'examples-web', 'AQAAAAEAACcQAAAAEFTp8ppggXtbpq0Qu0twIYjTp+TaPblR9fCjOMNCESUBpRIMbby+iv9VrZqYYMXgyg==', 'confidential', '9e88343f-e9ce-4f96-8fbe-2ed2beb1eb5c', 'implicit', NULL, NULL, NULL, '["ept:authorization","ept:token","ept:end_session","ept:revocation","gt:authorization_code","gt:refresh_token","rst:code","scp:profile","scp:offline_access"]', '["https://web.example.test/signout-callback-oidc"]', NULL, '["https://web.example.test/signin-oidc"]', '["ft:pkce"]', NULL);
INSERT INTO identity."OpenIddictApplications" VALUES ('5b522551-e3ef-44b1-b2db-27b8dde2add2', NULL, 'examples-platform', 'AQAAAAEAACcQAAAAECeI0pIhAv7LHIXelnKfUYwdapgt+7O8s4ArXg7eBfNmT7O6cnsib78HPlY7MtF0WA==', 'confidential', '99de10ff-0189-4632-b36d-3c551ecc29ee', 'implicit', NULL, NULL, NULL, '["ept:token","ept:revocation","gt:client_credentials","scp:platform-admin","scp:owner","scp:member"]', NULL, '{"levee_access":["member","owner","platform-admin"],"levee_platform":true}', NULL, NULL, NULL);


--
-- Data for Name: OpenIddictAuthorizations; Type: TABLE DATA; Schema: identity; Owner: -
--



--
-- Data for Name: OpenIddictScopes; Type: TABLE DATA; Schema: identity; Owner: -
--



--
-- Data for Name: OpenIddictTokens; Type: TABLE DATA; Schema: identity; Owner: -
--



--
-- Data for Name: levee_consent_requests; Type: TABLE DATA; Schema: identity; Owner: -
--



--
-- Data for Name: levee_ended_sessions; Type: TABLE DATA; Schema: identity; Owner: -
--



--
-- Data for Name: levee_external_schemes; Type: TABLE DATA; Schema: identity; Owner: -
--



--
-- Data for Name: levee_guests; Type: TABLE DATA; Schema: identity; Owner: -
--



--
-- Data for Name: levee_identity_server_migrations; Type: TABLE DATA; Schema: identity; Owner: -
--

INSERT INTO identity.levee_identity_server_migrations VALUES ('20261206164405_Server', '10.0.16');


--
-- Data for Name: levee_identity_users_migrations; Type: TABLE DATA; Schema: identity; Owner: -
--

INSERT INTO identity.levee_identity_users_migrations VALUES ('20261206164543_Users', '10.0.16');
INSERT INTO identity.levee_identity_users_migrations VALUES ('20261207000000_SignInMethods', '10.0.16');
INSERT INTO identity.levee_identity_users_migrations VALUES ('20261208000000_RegistrationsAndGuestReturns', '10.0.16');
INSERT INTO identity.levee_identity_users_migrations VALUES ('20261209000000_LoginEvidence', '10.0.16');
INSERT INTO identity.levee_identity_users_migrations VALUES ('20261209000000_NativeGuests', '10.0.16');
INSERT INTO identity.levee_identity_users_migrations VALUES ('20261210000000_ThirdPartyClients', '10.0.16');
INSERT INTO identity.levee_identity_users_migrations VALUES ('20261211000000_EndedSessions', '10.0.16');
INSERT INTO identity.levee_identity_users_migrations VALUES ('20261212000000_WebGuests', '10.0.16');
INSERT INTO identity.levee_identity_users_migrations VALUES ('20261213000000_ExternalSchemes', '10.0.16');
INSERT INTO identity.levee_identity_users_migrations VALUES ('20261214000012_Provisionings', '10.0.16');


--
-- Data for Name: levee_keys; Type: TABLE DATA; Schema: identity; Owner: -
--



--
-- Data for Name: levee_login_evidence; Type: TABLE DATA; Schema: identity; Owner: -
--



--
-- Data for Name: levee_provisionings; Type: TABLE DATA; Schema: identity; Owner: -
--



--
-- Data for Name: levee_registrations; Type: TABLE DATA; Schema: identity; Owner: -
--



--
-- Data for Name: levee_sign_in_codes; Type: TABLE DATA; Schema: identity; Owner: -
--



--
-- Data for Name: levee_third_party_clients; Type: TABLE DATA; Schema: identity; Owner: -
--



--
-- Data for Name: __EFMigrationsHistory; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public."__EFMigrationsHistory" VALUES ('20261129000000_Notes', '10.0.16');
INSERT INTO public."__EFMigrationsHistory" VALUES ('20261129171841_Subscriptions', '10.0.16');
INSERT INTO public."__EFMigrationsHistory" VALUES ('20261129180013_Teams', '10.0.16');
INSERT INTO public."__EFMigrationsHistory" VALUES ('20261130013945_RestoreAttempts', '10.0.16');
INSERT INTO public."__EFMigrationsHistory" VALUES ('20261130023539_Operators', '10.0.16');
INSERT INTO public."__EFMigrationsHistory" VALUES ('20261201000000_Digests', '10.0.16');
INSERT INTO public."__EFMigrationsHistory" VALUES ('20261204013655_NotesFeed', '10.0.16');
INSERT INTO public."__EFMigrationsHistory" VALUES ('20261205023513_Campaigns', '10.0.16');
INSERT INTO public."__EFMigrationsHistory" VALUES ('20261205183831_TenantConnections', '10.0.16');
INSERT INTO public."__EFMigrationsHistory" VALUES ('20261205193957_WebhookKeys', '10.0.16');
INSERT INTO public."__EFMigrationsHistory" VALUES ('20261207023153_TenantWebhooks', '10.0.16');
INSERT INTO public."__EFMigrationsHistory" VALUES ('20261208000000_HoldAggregates', '10.0.16');
INSERT INTO public."__EFMigrationsHistory" VALUES ('20261209000000_DriveConnections', '10.0.16');
INSERT INTO public."__EFMigrationsHistory" VALUES ('20261209000000_Reminders', '10.0.16');
INSERT INTO public."__EFMigrationsHistory" VALUES ('20261210000000_SentMessages', '10.0.16');
INSERT INTO public."__EFMigrationsHistory" VALUES ('20261212170229_Onboarding', '10.0.16');
INSERT INTO public."__EFMigrationsHistory" VALUES ('20261212220122_SignOnProviders', '10.0.16');
INSERT INTO public."__EFMigrationsHistory" VALUES ('20261213002025_SignOnDomains', '10.0.16');


--
-- Data for Name: bills; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: campaign_estimates; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: campaigns; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: digests; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: drive_connections; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_api_key; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_audit; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_audit_aggregate; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_audit_part; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_billed_send; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_event_cursor; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_event_rejected; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_event_replay; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_idempotency; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_inbound; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_inbound_cursor; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_inbound_decision; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_inbound_platform_write; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_inbound_socket; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_invitation; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_job_end; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_job_reached; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_membership; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.levee_membership VALUES ('acme', 'ada', 'owner', '2026-12-14 20:48:02.69255+00');


--
-- Data for Name: levee_oauth_code; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_oauth_grant; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_oauth_grant_retired; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_once; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_parent_invitation; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_parent_membership; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_partition_claim; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_process_job_table; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.levee_process_job_table VALUES ('public.oxbow_job');


--
-- Data for Name: levee_quota; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_quota_secret; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.levee_quota_secret VALUES (true, '\xabababababababababababababababababababababababababababababababababababababababababababababababababababababababababababababababab');


--
-- Data for Name: levee_read_generation; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.levee_read_generation VALUES ('', 1);
INSERT INTO public.levee_read_generation VALUES ('', 1);
INSERT INTO public.levee_read_generation VALUES ('acme', 1);


--
-- Data for Name: levee_registered_client; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_scope_parent; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_scope_parents_source; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_staff; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_staff_link; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: levee_vendor_key_secret; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.levee_vendor_key_secret VALUES (true, '\xcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcd');


--
-- Data for Name: notes; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: onboarding_checklists; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: operators; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: oxbow_batch; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: oxbow_job; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: oxbow_job_step; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: oxbow_leader; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: oxbow_migration; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.oxbow_migration VALUES (1, '2026-12-14 20:48:02.325572+00');
INSERT INTO public.oxbow_migration VALUES (2, '2026-12-14 20:48:02.325572+00');
INSERT INTO public.oxbow_migration VALUES (3, '2026-12-14 20:48:02.325572+00');


--
-- Data for Name: oxbow_periodic_job; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: oxbow_queue; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: oxbow_rate_limit; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: platform_accounts; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: reminders; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: restore_attempts; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: sent_messages; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: sign_on_domains; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: sign_on_providers; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: subscriptions; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: team_members; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: teams; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: tenant_connections; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: tenant_webhooks; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: text_lines; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Name: AspNetUserClaims_Id_seq; Type: SEQUENCE SET; Schema: identity; Owner: -
--

SELECT pg_catalog.setval('identity."AspNetUserClaims_Id_seq"', 1, false);


--
-- Name: oxbow_batch_id_seq; Type: SEQUENCE SET; Schema: public; Owner: -
--

SELECT pg_catalog.setval('public.oxbow_batch_id_seq', 1, false);


--
-- Name: oxbow_job_id_seq; Type: SEQUENCE SET; Schema: public; Owner: -
--

SELECT pg_catalog.setval('public.oxbow_job_id_seq', 1, false);


--
-- Name: AspNetUserClaims PK_AspNetUserClaims; Type: CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity."AspNetUserClaims"
    ADD CONSTRAINT "PK_AspNetUserClaims" PRIMARY KEY ("Id");


--
-- Name: AspNetUserLogins PK_AspNetUserLogins; Type: CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity."AspNetUserLogins"
    ADD CONSTRAINT "PK_AspNetUserLogins" PRIMARY KEY ("LoginProvider", "ProviderKey");


--
-- Name: AspNetUserPasskeys PK_AspNetUserPasskeys; Type: CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity."AspNetUserPasskeys"
    ADD CONSTRAINT "PK_AspNetUserPasskeys" PRIMARY KEY ("CredentialId");


--
-- Name: AspNetUserTokens PK_AspNetUserTokens; Type: CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity."AspNetUserTokens"
    ADD CONSTRAINT "PK_AspNetUserTokens" PRIMARY KEY ("UserId", "LoginProvider", "Name");


--
-- Name: AspNetUsers PK_AspNetUsers; Type: CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity."AspNetUsers"
    ADD CONSTRAINT "PK_AspNetUsers" PRIMARY KEY ("Id");


--
-- Name: OpenIddictApplications PK_OpenIddictApplications; Type: CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity."OpenIddictApplications"
    ADD CONSTRAINT "PK_OpenIddictApplications" PRIMARY KEY ("Id");


--
-- Name: OpenIddictAuthorizations PK_OpenIddictAuthorizations; Type: CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity."OpenIddictAuthorizations"
    ADD CONSTRAINT "PK_OpenIddictAuthorizations" PRIMARY KEY ("Id");


--
-- Name: OpenIddictScopes PK_OpenIddictScopes; Type: CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity."OpenIddictScopes"
    ADD CONSTRAINT "PK_OpenIddictScopes" PRIMARY KEY ("Id");


--
-- Name: OpenIddictTokens PK_OpenIddictTokens; Type: CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity."OpenIddictTokens"
    ADD CONSTRAINT "PK_OpenIddictTokens" PRIMARY KEY ("Id");


--
-- Name: levee_identity_server_migrations PK_levee_identity_server_migrations; Type: CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity.levee_identity_server_migrations
    ADD CONSTRAINT "PK_levee_identity_server_migrations" PRIMARY KEY ("MigrationId");


--
-- Name: levee_identity_users_migrations PK_levee_identity_users_migrations; Type: CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity.levee_identity_users_migrations
    ADD CONSTRAINT "PK_levee_identity_users_migrations" PRIMARY KEY ("MigrationId");


--
-- Name: levee_consent_requests levee_consent_requests_pkey; Type: CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity.levee_consent_requests
    ADD CONSTRAINT levee_consent_requests_pkey PRIMARY KEY (id);


--
-- Name: levee_ended_sessions levee_ended_sessions_pkey; Type: CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity.levee_ended_sessions
    ADD CONSTRAINT levee_ended_sessions_pkey PRIMARY KEY (session);


--
-- Name: levee_external_schemes levee_external_schemes_pkey; Type: CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity.levee_external_schemes
    ADD CONSTRAINT levee_external_schemes_pkey PRIMARY KEY (name);


--
-- Name: levee_guests levee_guests_pkey; Type: CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity.levee_guests
    ADD CONSTRAINT levee_guests_pkey PRIMARY KEY (subject);


--
-- Name: levee_keys levee_keys_pkey; Type: CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity.levee_keys
    ADD CONSTRAINT levee_keys_pkey PRIMARY KEY (purpose);


--
-- Name: levee_login_evidence levee_login_evidence_pkey; Type: CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity.levee_login_evidence
    ADD CONSTRAINT levee_login_evidence_pkey PRIMARY KEY (login_provider, provider_key);


--
-- Name: levee_provisionings levee_provisionings_pkey; Type: CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity.levee_provisionings
    ADD CONSTRAINT levee_provisionings_pkey PRIMARY KEY (subject, provider, provider_key);


--
-- Name: levee_registrations levee_registrations_pkey; Type: CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity.levee_registrations
    ADD CONSTRAINT levee_registrations_pkey PRIMARY KEY (subject);


--
-- Name: levee_sign_in_codes levee_sign_in_codes_pkey; Type: CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity.levee_sign_in_codes
    ADD CONSTRAINT levee_sign_in_codes_pkey PRIMARY KEY (id);


--
-- Name: levee_third_party_clients levee_third_party_clients_pkey; Type: CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity.levee_third_party_clients
    ADD CONSTRAINT levee_third_party_clients_pkey PRIMARY KEY (client_id);


--
-- Name: __EFMigrationsHistory PK___EFMigrationsHistory; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public."__EFMigrationsHistory"
    ADD CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY ("MigrationId");


--
-- Name: bills PK_bills; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.bills
    ADD CONSTRAINT "PK_bills" PRIMARY KEY ("Id");


--
-- Name: campaigns PK_campaigns; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.campaigns
    ADD CONSTRAINT "PK_campaigns" PRIMARY KEY ("Id");


--
-- Name: drive_connections PK_drive_connections; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.drive_connections
    ADD CONSTRAINT "PK_drive_connections" PRIMARY KEY ("Id");


--
-- Name: notes PK_notes; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.notes
    ADD CONSTRAINT "PK_notes" PRIMARY KEY ("Id");


--
-- Name: onboarding_checklists PK_onboarding_checklists; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.onboarding_checklists
    ADD CONSTRAINT "PK_onboarding_checklists" PRIMARY KEY ("Id");


--
-- Name: operators PK_operators; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.operators
    ADD CONSTRAINT "PK_operators" PRIMARY KEY ("Id");


--
-- Name: platform_accounts PK_platform_accounts; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.platform_accounts
    ADD CONSTRAINT "PK_platform_accounts" PRIMARY KEY ("Id");


--
-- Name: reminders PK_reminders; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.reminders
    ADD CONSTRAINT "PK_reminders" PRIMARY KEY ("Id");


--
-- Name: restore_attempts PK_restore_attempts; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.restore_attempts
    ADD CONSTRAINT "PK_restore_attempts" PRIMARY KEY ("Id");


--
-- Name: sent_messages PK_sent_messages; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.sent_messages
    ADD CONSTRAINT "PK_sent_messages" PRIMARY KEY ("Id");


--
-- Name: sign_on_domains PK_sign_on_domains; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.sign_on_domains
    ADD CONSTRAINT "PK_sign_on_domains" PRIMARY KEY ("Id");


--
-- Name: sign_on_providers PK_sign_on_providers; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.sign_on_providers
    ADD CONSTRAINT "PK_sign_on_providers" PRIMARY KEY ("Id");


--
-- Name: subscriptions PK_subscriptions; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.subscriptions
    ADD CONSTRAINT "PK_subscriptions" PRIMARY KEY ("Id");


--
-- Name: team_members PK_team_members; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.team_members
    ADD CONSTRAINT "PK_team_members" PRIMARY KEY (id);


--
-- Name: teams PK_teams; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.teams
    ADD CONSTRAINT "PK_teams" PRIMARY KEY (id);


--
-- Name: tenant_connections PK_tenant_connections; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.tenant_connections
    ADD CONSTRAINT "PK_tenant_connections" PRIMARY KEY ("Id");


--
-- Name: tenant_webhooks PK_tenant_webhooks; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.tenant_webhooks
    ADD CONSTRAINT "PK_tenant_webhooks" PRIMARY KEY ("Id");


--
-- Name: text_lines PK_text_lines; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.text_lines
    ADD CONSTRAINT "PK_text_lines" PRIMARY KEY ("Id");


--
-- Name: campaign_estimates campaign_estimates_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.campaign_estimates
    ADD CONSTRAINT campaign_estimates_pkey PRIMARY KEY (campaign_id, inputs, engine, policy, quick);


--
-- Name: digests digests_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.digests
    ADD CONSTRAINT digests_pkey PRIMARY KEY (tenant, day);


--
-- Name: levee_api_key levee_api_key_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_api_key
    ADD CONSTRAINT levee_api_key_pkey PRIMARY KEY (id);


--
-- Name: levee_api_key levee_api_key_prefix_key; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_api_key
    ADD CONSTRAINT levee_api_key_prefix_key UNIQUE (prefix);


--
-- Name: levee_audit_aggregate levee_audit_aggregate_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_audit_aggregate
    ADD CONSTRAINT levee_audit_aggregate_pkey PRIMARY KEY (audit_id, root_schema, root_table, root_id);


--
-- Name: levee_audit_part levee_audit_part_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_audit_part
    ADD CONSTRAINT levee_audit_part_pkey PRIMARY KEY (audit_id, seq);


--
-- Name: levee_audit levee_audit_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_audit
    ADD CONSTRAINT levee_audit_pkey PRIMARY KEY (id);


--
-- Name: levee_billed_send levee_billed_send_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_billed_send
    ADD CONSTRAINT levee_billed_send_pkey PRIMARY KEY (id);


--
-- Name: levee_event_cursor levee_event_cursor_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_event_cursor
    ADD CONSTRAINT levee_event_cursor_pkey PRIMARY KEY (drain);


--
-- Name: levee_event_rejected levee_event_rejected_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_event_rejected
    ADD CONSTRAINT levee_event_rejected_pkey PRIMARY KEY (drain, event_id);


--
-- Name: levee_event_replay levee_event_replay_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_event_replay
    ADD CONSTRAINT levee_event_replay_pkey PRIMARY KEY (drain, event_id);


--
-- Name: levee_idempotency levee_idempotency_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_idempotency
    ADD CONSTRAINT levee_idempotency_pkey PRIMARY KEY (scope, subject, operation, key);


--
-- Name: levee_inbound_cursor levee_inbound_cursor_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_inbound_cursor
    ADD CONSTRAINT levee_inbound_cursor_pkey PRIMARY KEY (source, namespace, child);


--
-- Name: levee_inbound_decision levee_inbound_decision_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_inbound_decision
    ADD CONSTRAINT levee_inbound_decision_pkey PRIMARY KEY (receipt, step);


--
-- Name: levee_inbound levee_inbound_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_inbound
    ADD CONSTRAINT levee_inbound_pkey PRIMARY KEY (id);


--
-- Name: levee_inbound_platform_write levee_inbound_platform_write_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_inbound_platform_write
    ADD CONSTRAINT levee_inbound_platform_write_pkey PRIMARY KEY (receipt, tx);


--
-- Name: levee_inbound_socket levee_inbound_socket_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_inbound_socket
    ADD CONSTRAINT levee_inbound_socket_pkey PRIMARY KEY (source, namespace);


--
-- Name: levee_inbound levee_inbound_source_namespace_key_kind_event_key_key; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_inbound
    ADD CONSTRAINT levee_inbound_source_namespace_key_kind_event_key_key UNIQUE (source, namespace, key_kind, event_key);


--
-- Name: levee_invitation levee_invitation_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_invitation
    ADD CONSTRAINT levee_invitation_pkey PRIMARY KEY (id);


--
-- Name: levee_job_end levee_job_end_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_job_end
    ADD CONSTRAINT levee_job_end_pkey PRIMARY KEY (job_table, job_id);


--
-- Name: levee_job_reached levee_job_reached_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_job_reached
    ADD CONSTRAINT levee_job_reached_pkey PRIMARY KEY (job_table, job_id);


--
-- Name: levee_membership levee_membership_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_membership
    ADD CONSTRAINT levee_membership_pkey PRIMARY KEY (partition, subject);


--
-- Name: levee_oauth_code levee_oauth_code_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_oauth_code
    ADD CONSTRAINT levee_oauth_code_pkey PRIMARY KEY (provider, digest);


--
-- Name: levee_oauth_grant levee_oauth_grant_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_oauth_grant
    ADD CONSTRAINT levee_oauth_grant_pkey PRIMARY KEY (scope, provider, connection);


--
-- Name: levee_oauth_grant_retired levee_oauth_grant_retired_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_oauth_grant_retired
    ADD CONSTRAINT levee_oauth_grant_retired_pkey PRIMARY KEY (connection);


--
-- Name: levee_once levee_once_effect; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_once
    ADD CONSTRAINT levee_once_effect UNIQUE NULLS NOT DISTINCT (scope, effect, key);


--
-- Name: levee_once levee_once_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_once
    ADD CONSTRAINT levee_once_pkey PRIMARY KEY (id);


--
-- Name: levee_parent_invitation levee_parent_invitation_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_parent_invitation
    ADD CONSTRAINT levee_parent_invitation_pkey PRIMARY KEY (id);


--
-- Name: levee_parent_membership levee_parent_membership_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_parent_membership
    ADD CONSTRAINT levee_parent_membership_pkey PRIMARY KEY (parent, subject);


--
-- Name: levee_partition_claim levee_partition_claim_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_partition_claim
    ADD CONSTRAINT levee_partition_claim_pkey PRIMARY KEY (parent, kind, key);


--
-- Name: levee_process_job_table levee_process_job_table_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_process_job_table
    ADD CONSTRAINT levee_process_job_table_pkey PRIMARY KEY (job_table);


--
-- Name: levee_quota levee_quota_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_quota
    ADD CONSTRAINT levee_quota_pkey PRIMARY KEY (name, key, window_start);


--
-- Name: levee_quota_secret levee_quota_secret_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_quota_secret
    ADD CONSTRAINT levee_quota_secret_pkey PRIMARY KEY (one);


--
-- Name: levee_registered_client levee_registered_client_client_id_key; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_registered_client
    ADD CONSTRAINT levee_registered_client_client_id_key UNIQUE (client_id);


--
-- Name: levee_registered_client levee_registered_client_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_registered_client
    ADD CONSTRAINT levee_registered_client_pkey PRIMARY KEY (id);


--
-- Name: levee_scope_parent levee_scope_parent_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_scope_parent
    ADD CONSTRAINT levee_scope_parent_pkey PRIMARY KEY (partition);


--
-- Name: levee_scope_parents_source levee_scope_parents_source_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_scope_parents_source
    ADD CONSTRAINT levee_scope_parents_source_pkey PRIMARY KEY (only_one);


--
-- Name: levee_staff_link levee_staff_link_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_staff_link
    ADD CONSTRAINT levee_staff_link_pkey PRIMARY KEY (staff, subject);


--
-- Name: levee_staff levee_staff_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_staff
    ADD CONSTRAINT levee_staff_pkey PRIMARY KEY (id);


--
-- Name: levee_vendor_key_secret levee_vendor_key_secret_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_vendor_key_secret
    ADD CONSTRAINT levee_vendor_key_secret_pkey PRIMARY KEY (one);


--
-- Name: oxbow_batch oxbow_batch_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.oxbow_batch
    ADD CONSTRAINT oxbow_batch_pkey PRIMARY KEY (id);


--
-- Name: oxbow_job oxbow_job_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.oxbow_job
    ADD CONSTRAINT oxbow_job_pkey PRIMARY KEY (id);


--
-- Name: oxbow_job_step oxbow_job_step_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.oxbow_job_step
    ADD CONSTRAINT oxbow_job_step_pkey PRIMARY KEY (job_id, name);


--
-- Name: oxbow_leader oxbow_leader_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.oxbow_leader
    ADD CONSTRAINT oxbow_leader_pkey PRIMARY KEY (name);


--
-- Name: oxbow_migration oxbow_migration_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.oxbow_migration
    ADD CONSTRAINT oxbow_migration_pkey PRIMARY KEY (version);


--
-- Name: oxbow_periodic_job oxbow_periodic_job_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.oxbow_periodic_job
    ADD CONSTRAINT oxbow_periodic_job_pkey PRIMARY KEY (name);


--
-- Name: oxbow_queue oxbow_queue_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.oxbow_queue
    ADD CONSTRAINT oxbow_queue_pkey PRIMARY KEY (name);


--
-- Name: oxbow_rate_limit oxbow_rate_limit_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.oxbow_rate_limit
    ADD CONSTRAINT oxbow_rate_limit_pkey PRIMARY KEY (queue, partition_key);


--
-- Name: teams teams_levee_scope_key; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.teams
    ADD CONSTRAINT teams_levee_scope_key UNIQUE (id, tenant);


--
-- Name: EmailIndex; Type: INDEX; Schema: identity; Owner: -
--

CREATE INDEX "EmailIndex" ON identity."AspNetUsers" USING btree ("NormalizedEmail");


--
-- Name: IX_AspNetUserClaims_UserId; Type: INDEX; Schema: identity; Owner: -
--

CREATE INDEX "IX_AspNetUserClaims_UserId" ON identity."AspNetUserClaims" USING btree ("UserId");


--
-- Name: IX_AspNetUserLogins_UserId; Type: INDEX; Schema: identity; Owner: -
--

CREATE INDEX "IX_AspNetUserLogins_UserId" ON identity."AspNetUserLogins" USING btree ("UserId");


--
-- Name: IX_AspNetUserPasskeys_UserId; Type: INDEX; Schema: identity; Owner: -
--

CREATE INDEX "IX_AspNetUserPasskeys_UserId" ON identity."AspNetUserPasskeys" USING btree ("UserId");


--
-- Name: IX_OpenIddictApplications_ClientId; Type: INDEX; Schema: identity; Owner: -
--

CREATE UNIQUE INDEX "IX_OpenIddictApplications_ClientId" ON identity."OpenIddictApplications" USING btree ("ClientId");


--
-- Name: IX_OpenIddictAuthorizations_ApplicationId_Status_Subject_Type; Type: INDEX; Schema: identity; Owner: -
--

CREATE INDEX "IX_OpenIddictAuthorizations_ApplicationId_Status_Subject_Type" ON identity."OpenIddictAuthorizations" USING btree ("ApplicationId", "Status", "Subject", "Type");


--
-- Name: IX_OpenIddictScopes_Name; Type: INDEX; Schema: identity; Owner: -
--

CREATE UNIQUE INDEX "IX_OpenIddictScopes_Name" ON identity."OpenIddictScopes" USING btree ("Name");


--
-- Name: IX_OpenIddictTokens_ApplicationId_Status_Subject_Type; Type: INDEX; Schema: identity; Owner: -
--

CREATE INDEX "IX_OpenIddictTokens_ApplicationId_Status_Subject_Type" ON identity."OpenIddictTokens" USING btree ("ApplicationId", "Status", "Subject", "Type");


--
-- Name: IX_OpenIddictTokens_AuthorizationId; Type: INDEX; Schema: identity; Owner: -
--

CREATE INDEX "IX_OpenIddictTokens_AuthorizationId" ON identity."OpenIddictTokens" USING btree ("AuthorizationId");


--
-- Name: IX_OpenIddictTokens_ReferenceId; Type: INDEX; Schema: identity; Owner: -
--

CREATE UNIQUE INDEX "IX_OpenIddictTokens_ReferenceId" ON identity."OpenIddictTokens" USING btree ("ReferenceId");


--
-- Name: UserNameIndex; Type: INDEX; Schema: identity; Owner: -
--

CREATE UNIQUE INDEX "UserNameIndex" ON identity."AspNetUsers" USING btree ("NormalizedUserName");


--
-- Name: levee_consent_requests_created; Type: INDEX; Schema: identity; Owner: -
--

CREATE INDEX levee_consent_requests_created ON identity.levee_consent_requests USING btree (created_at);


--
-- Name: levee_ended_sessions_untold; Type: INDEX; Schema: identity; Owner: -
--

CREATE INDEX levee_ended_sessions_untold ON identity.levee_ended_sessions USING btree (signed_out_at) WHERE ((signed_out_at IS NOT NULL) AND (told_at IS NULL) AND (stranded_at IS NULL));


--
-- Name: levee_guests_client; Type: INDEX; Schema: identity; Owner: -
--

CREATE INDEX levee_guests_client ON identity.levee_guests USING btree (client, created_at) WHERE (client IS NOT NULL);


--
-- Name: levee_guests_device; Type: INDEX; Schema: identity; Owner: -
--

CREATE INDEX levee_guests_device ON identity.levee_guests USING btree (device, created_at) WHERE (device IS NOT NULL);


--
-- Name: levee_guests_pending_proof; Type: INDEX; Schema: identity; Owner: -
--

CREATE UNIQUE INDEX levee_guests_pending_proof ON identity.levee_guests USING btree (proof) WHERE ((proof IS NOT NULL) AND (promoted_at IS NULL) AND (deleted_at IS NULL));


--
-- Name: levee_provisionings_waiting; Type: INDEX; Schema: identity; Owner: -
--

CREATE INDEX levee_provisionings_waiting ON identity.levee_provisionings USING btree (attached_at, subject, provider, provider_key) WHERE (done_at IS NULL);


--
-- Name: levee_registrations_started; Type: INDEX; Schema: identity; Owner: -
--

CREATE INDEX levee_registrations_started ON identity.levee_registrations USING btree (started_at);


--
-- Name: levee_sign_in_codes_address; Type: INDEX; Schema: identity; Owner: -
--

CREATE INDEX levee_sign_in_codes_address ON identity.levee_sign_in_codes USING btree (address, purpose, created_at DESC);


--
-- Name: levee_sign_in_codes_client; Type: INDEX; Schema: identity; Owner: -
--

CREATE INDEX levee_sign_in_codes_client ON identity.levee_sign_in_codes USING btree (client, created_at) WHERE (client IS NOT NULL);


--
-- Name: levee_third_party_clients_created; Type: INDEX; Schema: identity; Owner: -
--

CREATE INDEX levee_third_party_clients_created ON identity.levee_third_party_clients USING btree (kind, created_at);


--
-- Name: levee_users_confirmed_email; Type: INDEX; Schema: identity; Owner: -
--

CREATE UNIQUE INDEX levee_users_confirmed_email ON identity."AspNetUsers" USING btree ("NormalizedEmail") WHERE "EmailConfirmed";


--
-- Name: levee_users_confirmed_phone; Type: INDEX; Schema: identity; Owner: -
--

CREATE UNIQUE INDEX levee_users_confirmed_phone ON identity."AspNetUsers" USING btree ("PhoneNumber") WHERE "PhoneNumberConfirmed";


--
-- Name: IX_notes_levee_txid_Id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX "IX_notes_levee_txid_Id" ON public.notes USING btree (levee_txid, "Id");


--
-- Name: IX_operators_Subject; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX "IX_operators_Subject" ON public.operators USING btree ("Subject");


--
-- Name: IX_platform_accounts_Vendor; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX "IX_platform_accounts_Vendor" ON public.platform_accounts USING btree ("Vendor");


--
-- Name: IX_sign_on_domains_Tenant_Name; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX "IX_sign_on_domains_Tenant_Name" ON public.sign_on_domains USING btree ("Tenant", "Name");


--
-- Name: IX_team_members_team_id_email; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX "IX_team_members_team_id_email" ON public.team_members USING btree (team_id, email);


--
-- Name: levee_api_key_scope; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_api_key_scope ON public.levee_api_key USING btree (scope_key);


--
-- Name: levee_audit_aggregate_root; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_audit_aggregate_root ON public.levee_audit_aggregate USING btree (root_id, root_table, root_schema);


--
-- Name: levee_audit_before_txid; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_audit_before_txid ON public.levee_audit USING btree (at, id) WHERE (txid IS NULL);


--
-- Name: levee_audit_part_root; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_audit_part_root ON public.levee_audit_part USING btree (root_id, root_table, root_schema);


--
-- Name: levee_audit_partition; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_audit_partition ON public.levee_audit USING btree (split_part(scope, ':'::text, 1));


--
-- Name: levee_audit_scope_at; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_audit_scope_at ON public.levee_audit USING btree (scope, at);


--
-- Name: levee_audit_txid; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_audit_txid ON public.levee_audit USING btree (txid, id);


--
-- Name: levee_billed_send_at; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_billed_send_at ON public.levee_billed_send USING btree (at, id);


--
-- Name: levee_billed_send_job; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_billed_send_job ON public.levee_billed_send USING btree (job_table, job_id) WHERE (job_id IS NOT NULL);


--
-- Name: levee_billed_send_scope_at; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_billed_send_scope_at ON public.levee_billed_send USING btree (scope, at);


--
-- Name: levee_idempotency_expires_at; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_idempotency_expires_at ON public.levee_idempotency USING btree (expires_at);


--
-- Name: levee_inbound_job; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_inbound_job ON public.levee_inbound USING btree (job_table, job_id) WHERE (job_id IS NOT NULL);


--
-- Name: levee_inbound_pending; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_inbound_pending ON public.levee_inbound USING btree (source) WHERE (state = 'pending'::text);


--
-- Name: levee_invitation_canonical; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_invitation_canonical ON public.levee_invitation USING btree (canonical) WHERE (state = 'pending'::text);


--
-- Name: levee_invitation_ended; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_invitation_ended ON public.levee_invitation USING btree (COALESCE(ended_at, expires_at));


--
-- Name: levee_invitation_pending; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX levee_invitation_pending ON public.levee_invitation USING btree (partition, canonical) WHERE (state = 'pending'::text);


--
-- Name: levee_membership_subject; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_membership_subject ON public.levee_membership USING btree (subject);


--
-- Name: levee_oauth_grant_connection; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX levee_oauth_grant_connection ON public.levee_oauth_grant USING btree (provider, connection);


--
-- Name: levee_once_expires_at; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_once_expires_at ON public.levee_once USING btree (expires_at) WHERE (expires_at IS NOT NULL);


--
-- Name: levee_once_job; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_once_job ON public.levee_once USING btree (job_table, job_id) WHERE (job_id IS NOT NULL);


--
-- Name: levee_once_pending; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_once_pending ON public.levee_once USING btree (at, id) WHERE (state = 'pending'::text);


--
-- Name: levee_parent_invitation_canonical; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_parent_invitation_canonical ON public.levee_parent_invitation USING btree (canonical) WHERE (state = 'pending'::text);


--
-- Name: levee_parent_invitation_ended; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_parent_invitation_ended ON public.levee_parent_invitation USING btree (COALESCE(ended_at, expires_at));


--
-- Name: levee_parent_invitation_pending; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX levee_parent_invitation_pending ON public.levee_parent_invitation USING btree (parent, canonical) WHERE (state = 'pending'::text);


--
-- Name: levee_parent_membership_subject; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_parent_membership_subject ON public.levee_parent_membership USING btree (subject);


--
-- Name: levee_partition_claim_partition; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_partition_claim_partition ON public.levee_partition_claim USING btree (partition) WHERE (kind = 'route'::text);


--
-- Name: levee_quota_expires_at; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_quota_expires_at ON public.levee_quota USING btree (expires_at);


--
-- Name: levee_read_generation_partition; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_read_generation_partition ON public.levee_read_generation USING btree (partition);


--
-- Name: levee_registered_client_parent; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_registered_client_parent ON public.levee_registered_client USING btree (parent) WHERE (parent IS NOT NULL);


--
-- Name: levee_registered_client_scope; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_registered_client_scope ON public.levee_registered_client USING btree (scope_key);


--
-- Name: levee_staff_link_subject; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_staff_link_subject ON public.levee_staff_link USING btree (subject);


--
-- Name: levee_staff_live_address; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX levee_staff_live_address ON public.levee_staff USING btree (address) WHERE ((revoked_at IS NULL) AND (address IS NOT NULL));


--
-- Name: levee_staff_live_domain; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX levee_staff_live_domain ON public.levee_staff USING btree (domain) WHERE ((revoked_at IS NULL) AND (domain IS NOT NULL));


--
-- Name: levee_staff_subject; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX levee_staff_subject ON public.levee_staff USING btree (subject) WHERE (subject IS NOT NULL);


--
-- Name: oxbow_batch_finalized_idx; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX oxbow_batch_finalized_idx ON public.oxbow_batch USING btree (finalized_at) WHERE (finalized_at IS NOT NULL);


--
-- Name: oxbow_batch_unfinished_idx; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX oxbow_batch_unfinished_idx ON public.oxbow_batch USING btree (id) WHERE (finalized_at IS NULL);


--
-- Name: oxbow_job_batch_idx; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX oxbow_job_batch_idx ON public.oxbow_job USING btree (batch_id, state) WHERE (batch_id IS NOT NULL);


--
-- Name: oxbow_job_fetch_idx; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX oxbow_job_fetch_idx ON public.oxbow_job USING btree (state, queue, priority, scheduled_at, id);


--
-- Name: oxbow_job_finalized_idx; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX oxbow_job_finalized_idx ON public.oxbow_job USING btree (state, finalized_at) WHERE (finalized_at IS NOT NULL);


--
-- Name: oxbow_job_kind_idx; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX oxbow_job_kind_idx ON public.oxbow_job USING btree (kind);


--
-- Name: oxbow_job_partition_idx; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX oxbow_job_partition_idx ON public.oxbow_job USING btree (queue, partition_key) WHERE ((state = 'running'::public.oxbow_job_state) AND (partition_key IS NOT NULL));


--
-- Name: oxbow_job_sequence_failed_idx; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX oxbow_job_sequence_failed_idx ON public.oxbow_job USING btree (sequence_key) WHERE ((state = ANY (ARRAY['cancelled'::public.oxbow_job_state, 'discarded'::public.oxbow_job_state])) AND (sequence_key IS NOT NULL));


--
-- Name: oxbow_job_sequence_live_idx; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX oxbow_job_sequence_live_idx ON public.oxbow_job USING btree (sequence_key) WHERE ((state = ANY (ARRAY['available'::public.oxbow_job_state, 'retryable'::public.oxbow_job_state, 'running'::public.oxbow_job_state, 'scheduled'::public.oxbow_job_state])) AND (sequence_key IS NOT NULL));


--
-- Name: oxbow_job_sequence_pending_idx; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX oxbow_job_sequence_pending_idx ON public.oxbow_job USING btree (sequence_key, id) WHERE ((state = 'pending'::public.oxbow_job_state) AND (sequence_key IS NOT NULL));


--
-- Name: oxbow_job_unique_idx; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX oxbow_job_unique_idx ON public.oxbow_job USING btree (unique_key) WHERE ((unique_key IS NOT NULL) AND (unique_states IS NOT NULL) AND public.oxbow_job_state_in_bitmask(unique_states, state));


--
-- Name: oxbow_periodic_job_next_run_at_idx; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX oxbow_periodic_job_next_run_at_idx ON public.oxbow_periodic_job USING btree (next_run_at) WHERE (paused_at IS NULL);


--
-- Name: sign_on_domains_one_verified; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX sign_on_domains_one_verified ON public.sign_on_domains USING btree ("Name") WHERE "Verified";


--
-- Name: levee_external_schemes levee_external_schemes_kept; Type: TRIGGER; Schema: identity; Owner: -
--

CREATE TRIGGER levee_external_schemes_kept BEFORE DELETE OR UPDATE ON identity.levee_external_schemes FOR EACH ROW EXECUTE FUNCTION identity.levee_external_schemes_kept();


--
-- Name: campaign_estimates campaign_estimates_append_only; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER campaign_estimates_append_only BEFORE DELETE OR UPDATE ON public.campaign_estimates FOR EACH ROW EXECUTE FUNCTION public.levee_append_only();


--
-- Name: team_members levee_aggregate_part_delete; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_aggregate_part_delete AFTER DELETE ON public.team_members REFERENCING OLD TABLE AS old_rows FOR EACH STATEMENT EXECUTE FUNCTION public.levee_aggregate_part_written('"teams"', 'id', 'team_id', 'id', 'name');


--
-- Name: team_members levee_aggregate_part_insert; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_aggregate_part_insert AFTER INSERT ON public.team_members REFERENCING NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION public.levee_aggregate_part_written('"teams"', 'id', 'team_id', 'id', 'name');


--
-- Name: team_members levee_aggregate_part_update; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_aggregate_part_update AFTER UPDATE ON public.team_members REFERENCING OLD TABLE AS old_rows NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION public.levee_aggregate_part_written('"teams"', 'id', 'team_id', 'id', 'name');


--
-- Name: bills levee_aggregate_root; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_aggregate_root BEFORE INSERT OR DELETE OR UPDATE ON public.bills FOR EACH ROW EXECUTE FUNCTION public.levee_aggregate_root_written('Id');


--
-- Name: campaigns levee_aggregate_root; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_aggregate_root BEFORE INSERT OR DELETE OR UPDATE ON public.campaigns FOR EACH ROW EXECUTE FUNCTION public.levee_aggregate_root_written('Id');


--
-- Name: drive_connections levee_aggregate_root; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_aggregate_root BEFORE INSERT OR DELETE OR UPDATE ON public.drive_connections FOR EACH ROW EXECUTE FUNCTION public.levee_aggregate_root_written('Id');


--
-- Name: notes levee_aggregate_root; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_aggregate_root BEFORE INSERT OR DELETE OR UPDATE ON public.notes FOR EACH ROW EXECUTE FUNCTION public.levee_aggregate_root_written('Id');


--
-- Name: onboarding_checklists levee_aggregate_root; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_aggregate_root BEFORE INSERT OR DELETE OR UPDATE ON public.onboarding_checklists FOR EACH ROW EXECUTE FUNCTION public.levee_aggregate_root_written('Id');


--
-- Name: operators levee_aggregate_root; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_aggregate_root BEFORE INSERT OR DELETE OR UPDATE ON public.operators FOR EACH ROW EXECUTE FUNCTION public.levee_aggregate_root_written('Id');


--
-- Name: platform_accounts levee_aggregate_root; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_aggregate_root BEFORE INSERT OR DELETE OR UPDATE ON public.platform_accounts FOR EACH ROW EXECUTE FUNCTION public.levee_aggregate_root_written('Id');


--
-- Name: reminders levee_aggregate_root; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_aggregate_root BEFORE INSERT OR DELETE OR UPDATE ON public.reminders FOR EACH ROW EXECUTE FUNCTION public.levee_aggregate_root_written('Id');


--
-- Name: restore_attempts levee_aggregate_root; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_aggregate_root BEFORE INSERT OR DELETE OR UPDATE ON public.restore_attempts FOR EACH ROW EXECUTE FUNCTION public.levee_aggregate_root_written('Id');


--
-- Name: sent_messages levee_aggregate_root; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_aggregate_root BEFORE INSERT OR DELETE OR UPDATE ON public.sent_messages FOR EACH ROW EXECUTE FUNCTION public.levee_aggregate_root_written('Id');


--
-- Name: sign_on_domains levee_aggregate_root; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_aggregate_root BEFORE INSERT OR DELETE OR UPDATE ON public.sign_on_domains FOR EACH ROW EXECUTE FUNCTION public.levee_aggregate_root_written('Id');


--
-- Name: sign_on_providers levee_aggregate_root; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_aggregate_root BEFORE INSERT OR DELETE OR UPDATE ON public.sign_on_providers FOR EACH ROW EXECUTE FUNCTION public.levee_aggregate_root_written('Id');


--
-- Name: subscriptions levee_aggregate_root; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_aggregate_root BEFORE INSERT OR DELETE OR UPDATE ON public.subscriptions FOR EACH ROW EXECUTE FUNCTION public.levee_aggregate_root_written('Id');


--
-- Name: teams levee_aggregate_root; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_aggregate_root BEFORE INSERT OR DELETE OR UPDATE ON public.teams FOR EACH ROW EXECUTE FUNCTION public.levee_aggregate_root_written('id');


--
-- Name: tenant_connections levee_aggregate_root; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_aggregate_root BEFORE INSERT OR DELETE OR UPDATE ON public.tenant_connections FOR EACH ROW EXECUTE FUNCTION public.levee_aggregate_root_written('Id');


--
-- Name: tenant_webhooks levee_aggregate_root; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_aggregate_root BEFORE INSERT OR DELETE OR UPDATE ON public.tenant_webhooks FOR EACH ROW EXECUTE FUNCTION public.levee_aggregate_root_written('Id');


--
-- Name: text_lines levee_aggregate_root; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_aggregate_root BEFORE INSERT OR DELETE OR UPDATE ON public.text_lines FOR EACH ROW EXECUTE FUNCTION public.levee_aggregate_root_written('Id');


--
-- Name: levee_audit_aggregate levee_audit_aggregate_append_only; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_audit_aggregate_append_only BEFORE DELETE OR UPDATE ON public.levee_audit_aggregate FOR EACH ROW EXECUTE FUNCTION public.levee_append_only();


--
-- Name: levee_audit levee_audit_append_only; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_audit_append_only BEFORE DELETE OR UPDATE ON public.levee_audit FOR EACH ROW EXECUTE FUNCTION public.levee_append_only();


--
-- Name: levee_audit_part levee_audit_part_append_only; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_audit_part_append_only BEFORE DELETE OR UPDATE ON public.levee_audit_part FOR EACH ROW EXECUTE FUNCTION public.levee_append_only();


--
-- Name: levee_audit levee_audit_read_generation; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_audit_read_generation AFTER INSERT ON public.levee_audit FOR EACH ROW EXECUTE FUNCTION public.levee_read_generation_bump();


--
-- Name: levee_event_cursor levee_event_cursor_passes; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_event_cursor_passes BEFORE UPDATE ON public.levee_event_cursor FOR EACH ROW EXECUTE FUNCTION public.levee_event_cursor_passes();


--
-- Name: notes levee_feed_insert; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_feed_insert BEFORE INSERT ON public.notes FOR EACH ROW EXECUTE FUNCTION public.levee_feed_insert();


--
-- Name: notes levee_feed_kept; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_feed_kept BEFORE UPDATE OF levee_txid, "Id" ON public.notes FOR EACH ROW WHEN (((old.levee_txid IS DISTINCT FROM new.levee_txid) OR (old."Id" IS DISTINCT FROM new."Id"))) EXECUTE FUNCTION public.levee_feed_kept();


--
-- Name: drive_connections levee_oauth_grant_retire; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_oauth_grant_retire AFTER DELETE OR UPDATE ON public.drive_connections FOR EACH ROW EXECUTE FUNCTION public.levee_oauth_grant_retire('Id', 'Grant');


--
-- Name: oxbow_job levee_oxbow_enqueue; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER levee_oxbow_enqueue BEFORE INSERT ON public.oxbow_job FOR EACH ROW EXECUTE FUNCTION public.levee_oxbow_enqueue();


--
-- Name: AspNetUserClaims FK_AspNetUserClaims_AspNetUsers_UserId; Type: FK CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity."AspNetUserClaims"
    ADD CONSTRAINT "FK_AspNetUserClaims_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES identity."AspNetUsers"("Id") ON DELETE CASCADE;


--
-- Name: AspNetUserLogins FK_AspNetUserLogins_AspNetUsers_UserId; Type: FK CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity."AspNetUserLogins"
    ADD CONSTRAINT "FK_AspNetUserLogins_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES identity."AspNetUsers"("Id") ON DELETE CASCADE;


--
-- Name: AspNetUserPasskeys FK_AspNetUserPasskeys_AspNetUsers_UserId; Type: FK CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity."AspNetUserPasskeys"
    ADD CONSTRAINT "FK_AspNetUserPasskeys_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES identity."AspNetUsers"("Id") ON DELETE CASCADE;


--
-- Name: AspNetUserTokens FK_AspNetUserTokens_AspNetUsers_UserId; Type: FK CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity."AspNetUserTokens"
    ADD CONSTRAINT "FK_AspNetUserTokens_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES identity."AspNetUsers"("Id") ON DELETE CASCADE;


--
-- Name: OpenIddictAuthorizations FK_OpenIddictAuthorizations_OpenIddictApplications_Application~; Type: FK CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity."OpenIddictAuthorizations"
    ADD CONSTRAINT "FK_OpenIddictAuthorizations_OpenIddictApplications_Application~" FOREIGN KEY ("ApplicationId") REFERENCES identity."OpenIddictApplications"("Id");


--
-- Name: OpenIddictTokens FK_OpenIddictTokens_OpenIddictApplications_ApplicationId; Type: FK CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity."OpenIddictTokens"
    ADD CONSTRAINT "FK_OpenIddictTokens_OpenIddictApplications_ApplicationId" FOREIGN KEY ("ApplicationId") REFERENCES identity."OpenIddictApplications"("Id");


--
-- Name: OpenIddictTokens FK_OpenIddictTokens_OpenIddictAuthorizations_AuthorizationId; Type: FK CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity."OpenIddictTokens"
    ADD CONSTRAINT "FK_OpenIddictTokens_OpenIddictAuthorizations_AuthorizationId" FOREIGN KEY ("AuthorizationId") REFERENCES identity."OpenIddictAuthorizations"("Id");


--
-- Name: levee_login_evidence levee_login_evidence_login_provider_provider_key_fkey; Type: FK CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity.levee_login_evidence
    ADD CONSTRAINT levee_login_evidence_login_provider_provider_key_fkey FOREIGN KEY (login_provider, provider_key) REFERENCES identity."AspNetUserLogins"("LoginProvider", "ProviderKey") ON DELETE CASCADE;


--
-- Name: levee_provisionings levee_provisionings_subject_fkey; Type: FK CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity.levee_provisionings
    ADD CONSTRAINT levee_provisionings_subject_fkey FOREIGN KEY (subject) REFERENCES identity."AspNetUsers"("Id") ON DELETE CASCADE;


--
-- Name: levee_registrations levee_registrations_subject_fkey; Type: FK CONSTRAINT; Schema: identity; Owner: -
--

ALTER TABLE ONLY identity.levee_registrations
    ADD CONSTRAINT levee_registrations_subject_fkey FOREIGN KEY (subject) REFERENCES identity."AspNetUsers"("Id") ON DELETE CASCADE;


--
-- Name: team_members FK_team_members_teams_team_id; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.team_members
    ADD CONSTRAINT "FK_team_members_teams_team_id" FOREIGN KEY (team_id) REFERENCES public.teams(id) ON DELETE CASCADE;


--
-- Name: levee_audit_aggregate levee_audit_aggregate_audit_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_audit_aggregate
    ADD CONSTRAINT levee_audit_aggregate_audit_id_fkey FOREIGN KEY (audit_id) REFERENCES public.levee_audit(id);


--
-- Name: levee_audit_part levee_audit_part_audit_id_root_schema_root_table_root_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_audit_part
    ADD CONSTRAINT levee_audit_part_audit_id_root_schema_root_table_root_id_fkey FOREIGN KEY (audit_id, root_schema, root_table, root_id) REFERENCES public.levee_audit_aggregate(audit_id, root_schema, root_table, root_id);


--
-- Name: levee_event_replay levee_event_replay_drain_event_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_event_replay
    ADD CONSTRAINT levee_event_replay_drain_event_id_fkey FOREIGN KEY (drain, event_id) REFERENCES public.levee_event_rejected(drain, event_id) ON DELETE CASCADE;


--
-- Name: levee_inbound_decision levee_inbound_decision_receipt_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_inbound_decision
    ADD CONSTRAINT levee_inbound_decision_receipt_fkey FOREIGN KEY (receipt) REFERENCES public.levee_inbound(id) ON DELETE CASCADE;


--
-- Name: levee_inbound_platform_write levee_inbound_platform_write_receipt_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_inbound_platform_write
    ADD CONSTRAINT levee_inbound_platform_write_receipt_fkey FOREIGN KEY (receipt) REFERENCES public.levee_inbound(id) ON DELETE CASCADE;


--
-- Name: levee_staff_link levee_staff_link_staff_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.levee_staff_link
    ADD CONSTRAINT levee_staff_link_staff_fkey FOREIGN KEY (staff) REFERENCES public.levee_staff(id);


--
-- Name: oxbow_job_step oxbow_job_step_job_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.oxbow_job_step
    ADD CONSTRAINT oxbow_job_step_job_id_fkey FOREIGN KEY (job_id) REFERENCES public.oxbow_job(id) ON DELETE CASCADE;


--
-- Name: team_members team_members_levee_root; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.team_members
    ADD CONSTRAINT team_members_levee_root FOREIGN KEY (team_id, tenant) REFERENCES public.teams(id, tenant) ON DELETE CASCADE;


--
-- Name: bills; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.bills ENABLE ROW LEVEL SECURITY;

--
-- Name: campaign_estimates; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.campaign_estimates ENABLE ROW LEVEL SECURITY;

--
-- Name: campaigns; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.campaigns ENABLE ROW LEVEL SECURITY;

--
-- Name: digests; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.digests ENABLE ROW LEVEL SECURITY;

--
-- Name: drive_connections; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.drive_connections ENABLE ROW LEVEL SECURITY;

--
-- Name: levee_audit; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.levee_audit ENABLE ROW LEVEL SECURITY;

--
-- Name: levee_audit_aggregate; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.levee_audit_aggregate ENABLE ROW LEVEL SECURITY;

--
-- Name: levee_audit levee_audit_insert; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_audit_insert ON public.levee_audit FOR INSERT WITH CHECK ((public.levee_platform() OR (NOT (scope IS DISTINCT FROM NULLIF(public.levee_scope(), ''::text)))));


--
-- Name: levee_audit_aggregate levee_audit_insert; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_audit_insert ON public.levee_audit_aggregate FOR INSERT WITH CHECK ((public.levee_platform() OR (NOT (scope IS DISTINCT FROM NULLIF(public.levee_scope(), ''::text)))));


--
-- Name: levee_audit_part levee_audit_insert; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_audit_insert ON public.levee_audit_part FOR INSERT WITH CHECK ((public.levee_platform() OR (NOT (scope IS DISTINCT FROM NULLIF(public.levee_scope(), ''::text)))));


--
-- Name: levee_audit_part; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.levee_audit_part ENABLE ROW LEVEL SECURITY;

--
-- Name: levee_billed_send; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.levee_billed_send ENABLE ROW LEVEL SECURITY;

--
-- Name: levee_billed_send levee_billed_send_insert; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_billed_send_insert ON public.levee_billed_send FOR INSERT WITH CHECK ((NOT (scope IS DISTINCT FROM public.levee_billed_send_scope())));


--
-- Name: levee_billed_send levee_billed_send_read; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_billed_send_read ON public.levee_billed_send FOR SELECT USING ((public.levee_platform() OR ((scope = public.levee_scope()) AND (NOT public.levee_parent_level()))));


--
-- Name: levee_billed_send levee_billed_send_update; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_billed_send_update ON public.levee_billed_send FOR UPDATE USING ((NOT (scope IS DISTINCT FROM public.levee_billed_send_scope()))) WITH CHECK ((NOT (scope IS DISTINCT FROM public.levee_billed_send_scope())));


--
-- Name: levee_idempotency; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.levee_idempotency ENABLE ROW LEVEL SECURITY;

--
-- Name: levee_idempotency levee_idempotency_scope; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_idempotency_scope ON public.levee_idempotency USING ((public.levee_platform() OR (scope = public.levee_scope()))) WITH CHECK ((scope = public.levee_scope()));


--
-- Name: levee_inbound; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.levee_inbound ENABLE ROW LEVEL SECURITY;

--
-- Name: levee_inbound_cursor; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.levee_inbound_cursor ENABLE ROW LEVEL SECURITY;

--
-- Name: levee_inbound_decision; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.levee_inbound_decision ENABLE ROW LEVEL SECURITY;

--
-- Name: levee_inbound_platform_write; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.levee_inbound_platform_write ENABLE ROW LEVEL SECURITY;

--
-- Name: levee_inbound_socket; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.levee_inbound_socket ENABLE ROW LEVEL SECURITY;

--
-- Name: levee_job_end; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.levee_job_end ENABLE ROW LEVEL SECURITY;

--
-- Name: levee_job_reached; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.levee_job_reached ENABLE ROW LEVEL SECURITY;

--
-- Name: levee_once; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.levee_once ENABLE ROW LEVEL SECURITY;

--
-- Name: levee_once levee_once_delete; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_once_delete ON public.levee_once FOR DELETE USING (public.levee_platform());


--
-- Name: levee_once levee_once_insert; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_once_insert ON public.levee_once FOR INSERT WITH CHECK ((NOT (scope IS DISTINCT FROM public.levee_billed_send_scope())));


--
-- Name: levee_once levee_once_read; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_once_read ON public.levee_once FOR SELECT USING ((public.levee_platform() OR ((scope = public.levee_scope()) AND (NOT public.levee_parent_level()))));


--
-- Name: levee_once levee_once_update; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_once_update ON public.levee_once FOR UPDATE USING ((public.levee_platform() OR (NOT (scope IS DISTINCT FROM public.levee_billed_send_scope())))) WITH CHECK ((public.levee_platform() OR (NOT (scope IS DISTINCT FROM public.levee_billed_send_scope()))));


--
-- Name: oxbow_job levee_oxbow_enqueue; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_oxbow_enqueue ON public.oxbow_job FOR INSERT TO app WITH CHECK (public.levee_oxbow_admits(levee_enqueued_in, (state)::text, batch_id, sequence_key, sequence_continue_on, partition_key, kind, args, metadata));


--
-- Name: oxbow_job levee_oxbow_enqueued; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_oxbow_enqueued ON public.oxbow_job FOR SELECT TO app USING ((levee_enqueued_in = pg_current_xact_id()));


--
-- Name: oxbow_job levee_oxbow_enqueued_again; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_oxbow_enqueued_again ON public.oxbow_job FOR UPDATE TO app USING ((levee_enqueued_in = pg_current_xact_id())) WITH CHECK (public.levee_oxbow_admits(levee_enqueued_in, (state)::text, batch_id, sequence_key, sequence_continue_on, partition_key, kind, args, metadata));


--
-- Name: oxbow_job levee_oxbow_worker; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_oxbow_worker ON public.oxbow_job TO jobs USING (true) WITH CHECK (true);


--
-- Name: text_lines levee_parent_read; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_parent_read ON public.text_lines FOR SELECT USING ((public.levee_platform() OR ("Organization" = NULLIF(( SELECT public.levee_parent() AS levee_parent), ''::text))));


--
-- Name: text_lines levee_parent_write; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_parent_write ON public.text_lines USING (public.levee_platform()) WITH CHECK (public.levee_platform());


--
-- Name: bills levee_scope; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_scope ON public.bills USING ((public.levee_platform() OR ("Tenant" = NULLIF(public.levee_scope(), ''::text)))) WITH CHECK ((public.levee_platform() OR ("Tenant" = NULLIF(public.levee_scope(), ''::text))));


--
-- Name: campaign_estimates levee_scope; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_scope ON public.campaign_estimates USING ((public.levee_platform() OR (tenant = NULLIF(public.levee_scope(), ''::text)))) WITH CHECK ((public.levee_platform() OR (tenant = NULLIF(public.levee_scope(), ''::text))));


--
-- Name: campaigns levee_scope; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_scope ON public.campaigns USING ((public.levee_platform() OR ("Tenant" = NULLIF(public.levee_scope(), ''::text)))) WITH CHECK ((public.levee_platform() OR ("Tenant" = NULLIF(public.levee_scope(), ''::text))));


--
-- Name: digests levee_scope; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_scope ON public.digests USING ((public.levee_platform() OR (tenant = NULLIF(public.levee_scope(), ''::text)))) WITH CHECK ((public.levee_platform() OR (tenant = NULLIF(public.levee_scope(), ''::text))));


--
-- Name: drive_connections levee_scope; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_scope ON public.drive_connections USING ((public.levee_platform() OR ("Tenant" = NULLIF(public.levee_scope(), ''::text)))) WITH CHECK ((public.levee_platform() OR ("Tenant" = NULLIF(public.levee_scope(), ''::text))));


--
-- Name: levee_audit levee_scope; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_scope ON public.levee_audit FOR SELECT USING ((public.levee_platform() OR (scope = NULLIF(public.levee_scope(), ''::text))));


--
-- Name: levee_audit_aggregate levee_scope; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_scope ON public.levee_audit_aggregate FOR SELECT USING ((public.levee_platform() OR (scope = NULLIF(public.levee_scope(), ''::text))));


--
-- Name: levee_audit_part levee_scope; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_scope ON public.levee_audit_part FOR SELECT USING ((public.levee_platform() OR (scope = NULLIF(public.levee_scope(), ''::text))));


--
-- Name: notes levee_scope; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_scope ON public.notes USING ((public.levee_platform() OR ("Tenant" = NULLIF(public.levee_scope(), ''::text)))) WITH CHECK ((public.levee_platform() OR ("Tenant" = NULLIF(public.levee_scope(), ''::text))));


--
-- Name: onboarding_checklists levee_scope; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_scope ON public.onboarding_checklists USING ((public.levee_platform() OR ("Tenant" = NULLIF(public.levee_scope(), ''::text)))) WITH CHECK ((public.levee_platform() OR ("Tenant" = NULLIF(public.levee_scope(), ''::text))));


--
-- Name: reminders levee_scope; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_scope ON public.reminders USING ((public.levee_platform() OR ("Tenant" = NULLIF(public.levee_scope(), ''::text)))) WITH CHECK ((public.levee_platform() OR ("Tenant" = NULLIF(public.levee_scope(), ''::text))));


--
-- Name: restore_attempts levee_scope; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_scope ON public.restore_attempts USING ((public.levee_platform() OR ("Tenant" = NULLIF(public.levee_scope(), ''::text)))) WITH CHECK ((public.levee_platform() OR ("Tenant" = NULLIF(public.levee_scope(), ''::text))));


--
-- Name: sent_messages levee_scope; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_scope ON public.sent_messages USING ((public.levee_platform() OR ("Tenant" = NULLIF(public.levee_scope(), ''::text)))) WITH CHECK ((public.levee_platform() OR ("Tenant" = NULLIF(public.levee_scope(), ''::text))));


--
-- Name: sign_on_domains levee_scope; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_scope ON public.sign_on_domains USING ((public.levee_platform() OR ("Tenant" = NULLIF(public.levee_scope(), ''::text)))) WITH CHECK ((public.levee_platform() OR ("Tenant" = NULLIF(public.levee_scope(), ''::text))));


--
-- Name: sign_on_providers levee_scope; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_scope ON public.sign_on_providers USING ((public.levee_platform() OR ("Tenant" = NULLIF(public.levee_scope(), ''::text)))) WITH CHECK ((public.levee_platform() OR ("Tenant" = NULLIF(public.levee_scope(), ''::text))));


--
-- Name: subscriptions levee_scope; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_scope ON public.subscriptions USING ((public.levee_platform() OR ("Tenant" = NULLIF(public.levee_scope(), ''::text)))) WITH CHECK ((public.levee_platform() OR ("Tenant" = NULLIF(public.levee_scope(), ''::text))));


--
-- Name: team_members levee_scope; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_scope ON public.team_members USING ((public.levee_platform() OR (tenant = NULLIF(public.levee_scope(), ''::text)))) WITH CHECK ((public.levee_platform() OR (tenant = NULLIF(public.levee_scope(), ''::text))));


--
-- Name: teams levee_scope; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_scope ON public.teams USING ((public.levee_platform() OR (tenant = NULLIF(public.levee_scope(), ''::text)))) WITH CHECK ((public.levee_platform() OR (tenant = NULLIF(public.levee_scope(), ''::text))));


--
-- Name: tenant_connections levee_scope; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_scope ON public.tenant_connections USING ((public.levee_platform() OR ("Tenant" = NULLIF(public.levee_scope(), ''::text)))) WITH CHECK ((public.levee_platform() OR ("Tenant" = NULLIF(public.levee_scope(), ''::text))));


--
-- Name: tenant_webhooks levee_scope; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_scope ON public.tenant_webhooks USING ((public.levee_platform() OR ("Tenant" = NULLIF(public.levee_scope(), ''::text)))) WITH CHECK ((public.levee_platform() OR ("Tenant" = NULLIF(public.levee_scope(), ''::text))));


--
-- Name: operators levee_shared_read; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_shared_read ON public.operators FOR SELECT USING (true);


--
-- Name: platform_accounts levee_shared_read; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_shared_read ON public.platform_accounts FOR SELECT USING (true);


--
-- Name: operators levee_shared_write; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_shared_write ON public.operators USING (public.levee_platform()) WITH CHECK (public.levee_platform());


--
-- Name: platform_accounts levee_shared_write; Type: POLICY; Schema: public; Owner: -
--

CREATE POLICY levee_shared_write ON public.platform_accounts USING (public.levee_platform()) WITH CHECK (public.levee_platform());


--
-- Name: notes; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.notes ENABLE ROW LEVEL SECURITY;

--
-- Name: onboarding_checklists; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.onboarding_checklists ENABLE ROW LEVEL SECURITY;

--
-- Name: operators; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.operators ENABLE ROW LEVEL SECURITY;

--
-- Name: oxbow_job; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.oxbow_job ENABLE ROW LEVEL SECURITY;

--
-- Name: platform_accounts; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.platform_accounts ENABLE ROW LEVEL SECURITY;

--
-- Name: reminders; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.reminders ENABLE ROW LEVEL SECURITY;

--
-- Name: restore_attempts; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.restore_attempts ENABLE ROW LEVEL SECURITY;

--
-- Name: sent_messages; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.sent_messages ENABLE ROW LEVEL SECURITY;

--
-- Name: sign_on_domains; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.sign_on_domains ENABLE ROW LEVEL SECURITY;

--
-- Name: sign_on_providers; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.sign_on_providers ENABLE ROW LEVEL SECURITY;

--
-- Name: subscriptions; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.subscriptions ENABLE ROW LEVEL SECURITY;

--
-- Name: team_members; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.team_members ENABLE ROW LEVEL SECURITY;

--
-- Name: teams; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.teams ENABLE ROW LEVEL SECURITY;

--
-- Name: tenant_connections; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.tenant_connections ENABLE ROW LEVEL SECURITY;

--
-- Name: tenant_webhooks; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.tenant_webhooks ENABLE ROW LEVEL SECURITY;

--
-- Name: text_lines; Type: ROW SECURITY; Schema: public; Owner: -
--

ALTER TABLE public.text_lines ENABLE ROW LEVEL SECURITY;

--
-- Name: SCHEMA identity; Type: ACL; Schema: -; Owner: -
--

GRANT USAGE ON SCHEMA identity TO identity;


--
-- Name: SCHEMA public; Type: ACL; Schema: -; Owner: -
--

REVOKE USAGE ON SCHEMA public FROM PUBLIC;
GRANT USAGE ON SCHEMA public TO app;
GRANT USAGE ON SCHEMA public TO jobs;


--
-- Name: FUNCTION levee_external_schemes_kept(); Type: ACL; Schema: identity; Owner: -
--

REVOKE ALL ON FUNCTION identity.levee_external_schemes_kept() FROM PUBLIC;


--
-- Name: FUNCTION levee_api_key_issue(p_id uuid, p_prefix text, p_hash bytea, p_access text[], p_expires timestamp with time zone); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_api_key_issue(p_id uuid, p_prefix text, p_hash bytea, p_access text[], p_expires timestamp with time zone) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_api_key_issue(p_id uuid, p_prefix text, p_hash bytea, p_access text[], p_expires timestamp with time zone) TO app;


--
-- Name: FUNCTION levee_api_key_list(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_api_key_list() FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_api_key_list() TO app;


--
-- Name: FUNCTION levee_api_key_resolve(p_prefix text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_api_key_resolve(p_prefix text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_api_key_resolve(p_prefix text) TO app;


--
-- Name: FUNCTION levee_api_key_resolver(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_api_key_resolver() FROM PUBLIC;


--
-- Name: FUNCTION levee_api_key_revoke(p_id uuid); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_api_key_revoke(p_id uuid) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_api_key_revoke(p_id uuid) TO app;


--
-- Name: FUNCTION levee_api_key_scope(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_api_key_scope() FROM PUBLIC;


--
-- Name: FUNCTION levee_api_key_touch(p_id uuid); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_api_key_touch(p_id uuid) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_api_key_touch(p_id uuid) TO app;


--
-- Name: FUNCTION levee_audit_write(p_id uuid, p_scope text, p_subject text, p_operation text, p_input jsonb); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_audit_write(p_id uuid, p_scope text, p_subject text, p_operation text, p_input jsonb) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_audit_write(p_id uuid, p_scope text, p_subject text, p_operation text, p_input jsonb) TO app;


--
-- Name: FUNCTION levee_audit_write(p_id uuid, p_scope text, p_subject text, p_operation text, p_input jsonb, p_aggregates jsonb); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_audit_write(p_id uuid, p_scope text, p_subject text, p_operation text, p_input jsonb, p_aggregates jsonb) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_audit_write(p_id uuid, p_scope text, p_subject text, p_operation text, p_input jsonb, p_aggregates jsonb) TO app;


--
-- Name: FUNCTION levee_audit_write(p_id uuid, p_scope text, p_subject text, p_operation text, p_input jsonb, p_aggregates jsonb, p_facts jsonb); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_audit_write(p_id uuid, p_scope text, p_subject text, p_operation text, p_input jsonb, p_aggregates jsonb, p_facts jsonb) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_audit_write(p_id uuid, p_scope text, p_subject text, p_operation text, p_input jsonb, p_aggregates jsonb, p_facts jsonb) TO app;


--
-- Name: FUNCTION levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text) TO app;


--
-- Name: FUNCTION levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text, p_connection text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text, p_connection text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text, p_connection text) TO app;


--
-- Name: FUNCTION levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text, p_connection text, p_retry_of uuid); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text, p_connection text, p_retry_of uuid) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text, p_connection text, p_retry_of uuid) TO app;


--
-- Name: FUNCTION levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text, p_connection text, p_retry_of uuid, p_origin text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text, p_connection text, p_retry_of uuid, p_origin text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text, p_connection text, p_retry_of uuid, p_origin text) TO app;


--
-- Name: FUNCTION levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text, p_connection text, p_retry_of uuid, p_job_table regclass, p_job bigint); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text, p_connection text, p_retry_of uuid, p_job_table regclass, p_job bigint) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text, p_connection text, p_retry_of uuid, p_job_table regclass, p_job bigint) TO app;


--
-- Name: FUNCTION levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text, p_connection text, p_retry_of uuid, p_origin text, p_job_table regclass, p_job bigint); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text, p_connection text, p_retry_of uuid, p_origin text, p_job_table regclass, p_job bigint) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_billed_send_begin(p_id uuid, p_scope text, p_subject text, p_operation text, p_provider text, p_action text, p_connection text, p_retry_of uuid, p_origin text, p_job_table regclass, p_job bigint) TO app;


--
-- Name: FUNCTION levee_billed_send_end(p_id uuid, p_outcome text, p_status integer, p_failure text, p_may_have_reached boolean, p_attempts integer); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_billed_send_end(p_id uuid, p_outcome text, p_status integer, p_failure text, p_may_have_reached boolean, p_attempts integer) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_billed_send_end(p_id uuid, p_outcome text, p_status integer, p_failure text, p_may_have_reached boolean, p_attempts integer) TO app;


--
-- Name: FUNCTION levee_event_cursor_passes(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_event_cursor_passes() FROM PUBLIC;


--
-- Name: FUNCTION levee_event_replay_settle(p_drain text, p_event_ids text[], p_reason text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_event_replay_settle(p_drain text, p_event_ids text[], p_reason text) FROM PUBLIC;


--
-- Name: FUNCTION levee_event_replay_take(p_drain text, p_source text, p_size integer); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_event_replay_take(p_drain text, p_source text, p_size integer) FROM PUBLIC;


--
-- Name: FUNCTION levee_idempotency_claim(p_subject text, p_operation text, p_key text, p_hash bytea, p_replayable boolean); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_idempotency_claim(p_subject text, p_operation text, p_key text, p_hash bytea, p_replayable boolean) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_idempotency_claim(p_subject text, p_operation text, p_key text, p_hash bytea, p_replayable boolean) TO app;


--
-- Name: FUNCTION levee_idempotency_complete(p_subject text, p_operation text, p_key text, p_result text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_idempotency_complete(p_subject text, p_operation text, p_key text, p_result text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_idempotency_complete(p_subject text, p_operation text, p_key text, p_result text) TO app;


--
-- Name: FUNCTION levee_idempotency_complete(p_subject text, p_operation text, p_key text, p_result text, p_lifetime interval); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_idempotency_complete(p_subject text, p_operation text, p_key text, p_result text, p_lifetime interval) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_idempotency_complete(p_subject text, p_operation text, p_key text, p_result text, p_lifetime interval) TO app;


--
-- Name: FUNCTION levee_idempotency_sweep_processes(p_jobs regclass); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_idempotency_sweep_processes(p_jobs regclass) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_idempotency_sweep_processes(p_jobs regclass) TO app;


--
-- Name: FUNCTION levee_inbound_accept(p_jobs regclass, p_id uuid, p_source text, p_namespace text, p_key_kind text, p_key text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_payload text, p_queue text, p_max_attempts integer); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_accept(p_jobs regclass, p_id uuid, p_source text, p_namespace text, p_key_kind text, p_key text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_payload text, p_queue text, p_max_attempts integer) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_accept(p_jobs regclass, p_id uuid, p_source text, p_namespace text, p_key_kind text, p_key text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_payload text, p_queue text, p_max_attempts integer) TO app;


--
-- Name: FUNCTION levee_inbound_attempt(p_receipt public.levee_inbound, p_jobs regclass, p_job bigint, p_attempted timestamp with time zone); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_attempt(p_receipt public.levee_inbound, p_jobs regclass, p_job bigint, p_attempted timestamp with time zone) FROM PUBLIC;


--
-- Name: FUNCTION levee_inbound_decide(p_receipt uuid, p_step text, p_result text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_decide(p_receipt uuid, p_step text, p_result text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_decide(p_receipt uuid, p_step text, p_result text) TO app;


--
-- Name: FUNCTION levee_inbound_decision(p_receipt uuid, p_step text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_decision(p_receipt uuid, p_step text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_decision(p_receipt uuid, p_step text) TO app;


--
-- Name: FUNCTION levee_inbound_enqueue(p_jobs regclass, p_receipt uuid, p_queue text, p_max_attempts integer); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_enqueue(p_jobs regclass, p_receipt uuid, p_queue text, p_max_attempts integer) FROM PUBLIC;


--
-- Name: FUNCTION levee_inbound_guard(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_guard() FROM PUBLIC;


--
-- Name: FUNCTION levee_inbound_hand(p_receipt uuid, p_jobs regclass, p_job bigint, p_attempted timestamp with time zone, p_partition text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_hand(p_receipt uuid, p_jobs regclass, p_job bigint, p_attempted timestamp with time zone, p_partition text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_hand(p_receipt uuid, p_jobs regclass, p_job bigint, p_attempted timestamp with time zone, p_partition text) TO app;


--
-- Name: FUNCTION levee_inbound_hold(p_receipt uuid, p_jobs regclass, p_job bigint, p_attempted timestamp with time zone); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_hold(p_receipt uuid, p_jobs regclass, p_job bigint, p_attempted timestamp with time zone) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_hold(p_receipt uuid, p_jobs regclass, p_job bigint, p_attempted timestamp with time zone) TO app;


--
-- Name: FUNCTION levee_inbound_keep(p_jobs regclass, p_id uuid, p_source text, p_namespace text, p_key_kind text, p_key text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_payload text, p_queue text, p_max_attempts integer, p_via text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_keep(p_jobs regclass, p_id uuid, p_source text, p_namespace text, p_key_kind text, p_key text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_payload text, p_queue text, p_max_attempts integer, p_via text) FROM PUBLIC;


--
-- Name: FUNCTION levee_inbound_list(p_source text, p_since timestamp with time zone, p_take integer); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_list(p_source text, p_since timestamp with time zone, p_take integer) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_list(p_source text, p_since timestamp with time zone, p_take integer) TO app;


--
-- Name: FUNCTION levee_inbound_load(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_load(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_load(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone) TO app;


--
-- Name: FUNCTION levee_inbound_poll_accept(p_jobs regclass, p_source text, p_namespace text, p_claim uuid, p_from text, p_next text, p_events jsonb, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text, p_max_attempts integer); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_poll_accept(p_jobs regclass, p_source text, p_namespace text, p_claim uuid, p_from text, p_next text, p_events jsonb, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text, p_max_attempts integer) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_poll_accept(p_jobs regclass, p_source text, p_namespace text, p_claim uuid, p_from text, p_next text, p_events jsonb, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text, p_max_attempts integer) TO app;


--
-- Name: FUNCTION levee_inbound_poll_accept(p_jobs regclass, p_source text, p_namespace text, p_child text, p_claim uuid, p_from text, p_next text, p_wait interval, p_events jsonb, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text, p_max_attempts integer); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_poll_accept(p_jobs regclass, p_source text, p_namespace text, p_child text, p_claim uuid, p_from text, p_next text, p_wait interval, p_events jsonb, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text, p_max_attempts integer) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_poll_accept(p_jobs regclass, p_source text, p_namespace text, p_child text, p_claim uuid, p_from text, p_next text, p_wait interval, p_events jsonb, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text, p_max_attempts integer) TO app;


--
-- Name: FUNCTION levee_inbound_poll_claim(p_source text, p_namespace text, p_connection text, p_lease interval); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_poll_claim(p_source text, p_namespace text, p_connection text, p_lease interval) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_poll_claim(p_source text, p_namespace text, p_connection text, p_lease interval) TO app;


--
-- Name: FUNCTION levee_inbound_poll_claim(p_source text, p_namespace text, p_child text, p_connection text, p_lease interval); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_poll_claim(p_source text, p_namespace text, p_child text, p_connection text, p_lease interval) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_poll_claim(p_source text, p_namespace text, p_child text, p_connection text, p_lease interval) TO app;


--
-- Name: FUNCTION levee_inbound_poll_cursors(p_source text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_poll_cursors(p_source text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_poll_cursors(p_source text) TO app;


--
-- Name: FUNCTION levee_inbound_poll_due(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_connections text[], p_dead text[], p_dead_versions text[], p_stale interval); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_poll_due(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_connections text[], p_dead text[], p_dead_versions text[], p_stale interval) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_poll_due(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_connections text[], p_dead text[], p_dead_versions text[], p_stale interval) TO app;


--
-- Name: FUNCTION levee_inbound_poll_due(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_children text[], p_connections text[], p_roots text[], p_dead text[], p_dead_children text[], p_dead_versions text[], p_stale interval); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_poll_due(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_children text[], p_connections text[], p_roots text[], p_dead text[], p_dead_children text[], p_dead_versions text[], p_stale interval) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_poll_due(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_children text[], p_connections text[], p_roots text[], p_dead text[], p_dead_children text[], p_dead_versions text[], p_stale interval) TO app;


--
-- Name: FUNCTION levee_inbound_poll_guard(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_poll_guard() FROM PUBLIC;


--
-- Name: FUNCTION levee_inbound_poll_held(p_source text, p_namespace text, p_child text, p_claim uuid, p_from text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_poll_held(p_source text, p_namespace text, p_child text, p_claim uuid, p_from text) FROM PUBLIC;


--
-- Name: FUNCTION levee_inbound_poll_refused(p_source text, p_namespace text, p_claim uuid, p_from text, p_every interval); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_poll_refused(p_source text, p_namespace text, p_claim uuid, p_from text, p_every interval) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_poll_refused(p_source text, p_namespace text, p_claim uuid, p_from text, p_every interval) TO app;


--
-- Name: FUNCTION levee_inbound_poll_refused(p_source text, p_namespace text, p_child text, p_claim uuid, p_from text, p_every interval); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_poll_refused(p_source text, p_namespace text, p_child text, p_claim uuid, p_from text, p_every interval) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_poll_refused(p_source text, p_namespace text, p_child text, p_claim uuid, p_from text, p_every interval) TO app;


--
-- Name: FUNCTION levee_inbound_poll_release(p_source text, p_namespace text, p_claim uuid); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_poll_release(p_source text, p_namespace text, p_claim uuid) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_poll_release(p_source text, p_namespace text, p_claim uuid) TO app;


--
-- Name: FUNCTION levee_inbound_poll_release(p_source text, p_namespace text, p_child text, p_claim uuid); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_poll_release(p_source text, p_namespace text, p_child text, p_claim uuid) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_poll_release(p_source text, p_namespace text, p_child text, p_claim uuid) TO app;


--
-- Name: FUNCTION levee_inbound_replay(p_receipt uuid, p_jobs regclass, p_queues jsonb); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_replay(p_receipt uuid, p_jobs regclass, p_queues jsonb) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_replay(p_receipt uuid, p_jobs regclass, p_queues jsonb) TO app;


--
-- Name: FUNCTION levee_inbound_requeue(p_receipt uuid, p_jobs regclass, p_queue text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_requeue(p_receipt uuid, p_jobs regclass, p_queue text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_requeue(p_receipt uuid, p_jobs regclass, p_queue text) TO app;


--
-- Name: FUNCTION levee_inbound_settle(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone, p_state text, p_code text, p_reason text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_settle(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone, p_state text, p_code text, p_reason text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_settle(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone, p_state text, p_code text, p_reason text) TO app;


--
-- Name: FUNCTION levee_inbound_socket_accept(p_jobs regclass, p_source text, p_namespace text, p_claim uuid, p_from text, p_next text, p_id uuid, p_key text, p_payload text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text, p_max_attempts integer); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_socket_accept(p_jobs regclass, p_source text, p_namespace text, p_claim uuid, p_from text, p_next text, p_id uuid, p_key text, p_payload text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text, p_max_attempts integer) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_socket_accept(p_jobs regclass, p_source text, p_namespace text, p_claim uuid, p_from text, p_next text, p_id uuid, p_key text, p_payload text, p_connection text, p_subject text, p_scope text, p_parent text, p_partition text, p_queue text, p_max_attempts integer) TO app;


--
-- Name: FUNCTION levee_inbound_socket_due(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_connections text[], p_dead text[], p_dead_versions text[], p_lead interval, p_stale interval); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_socket_due(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_connections text[], p_dead text[], p_dead_versions text[], p_lead interval, p_stale interval) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_socket_due(p_jobs regclass, p_source text, p_queue text, p_namespaces text[], p_connections text[], p_dead text[], p_dead_versions text[], p_lead interval, p_stale interval) TO app;


--
-- Name: FUNCTION levee_inbound_socket_fence(p_source text, p_namespace text, p_claim uuid); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_socket_fence(p_source text, p_namespace text, p_claim uuid) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_socket_fence(p_source text, p_namespace text, p_claim uuid) TO app;


--
-- Name: FUNCTION levee_inbound_socket_guard(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_socket_guard() FROM PUBLIC;


--
-- Name: FUNCTION levee_inbound_socket_held(p_source text, p_namespace text, p_claim uuid); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_socket_held(p_source text, p_namespace text, p_claim uuid) FROM PUBLIC;


--
-- Name: FUNCTION levee_inbound_socket_holders(p_source text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_socket_holders(p_source text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_socket_holders(p_source text) TO app;


--
-- Name: FUNCTION levee_inbound_socket_release(p_source text, p_namespace text, p_claim uuid); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_socket_release(p_source text, p_namespace text, p_claim uuid) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_socket_release(p_source text, p_namespace text, p_claim uuid) TO app;


--
-- Name: FUNCTION levee_inbound_socket_renew(p_source text, p_namespace text, p_claim uuid, p_lease interval); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_socket_renew(p_source text, p_namespace text, p_claim uuid, p_lease interval) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_socket_renew(p_source text, p_namespace text, p_claim uuid, p_lease interval) TO app;


--
-- Name: FUNCTION levee_inbound_socket_take(p_source text, p_namespace text, p_connection text, p_over uuid, p_lease interval, p_term interval); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_socket_take(p_source text, p_namespace text, p_connection text, p_over uuid, p_lease interval, p_term interval) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_socket_take(p_source text, p_namespace text, p_connection text, p_over uuid, p_lease interval, p_term interval) TO app;


--
-- Name: FUNCTION levee_inbound_stranded(p_jobs regclass, p_source text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_stranded(p_jobs regclass, p_source text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_stranded(p_jobs regclass, p_source text) TO app;


--
-- Name: FUNCTION levee_inbound_sweep(p_source text, p_retain interval, p_replay interval); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_sweep(p_source text, p_retain interval, p_replay interval) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_inbound_sweep(p_source text, p_retain interval, p_replay interval) TO app;


--
-- Name: FUNCTION levee_inbound_visible(r public.levee_inbound); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_inbound_visible(r public.levee_inbound) FROM PUBLIC;


--
-- Name: FUNCTION levee_invitation_accept(p_addresses text[], p_roles text[], p_top text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_invitation_accept(p_addresses text[], p_roles text[], p_top text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_invitation_accept(p_addresses text[], p_roles text[], p_top text) TO app;


--
-- Name: FUNCTION levee_invitation_decline(p_id uuid, p_addresses text[]); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_invitation_decline(p_id uuid, p_addresses text[]) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_invitation_decline(p_id uuid, p_addresses text[]) TO app;


--
-- Name: FUNCTION levee_invitation_invite(p_id uuid, p_address text, p_canonical text, p_role text, p_expires timestamp with time zone); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_invitation_invite(p_id uuid, p_address text, p_canonical text, p_role text, p_expires timestamp with time zone) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_invitation_invite(p_id uuid, p_address text, p_canonical text, p_role text, p_expires timestamp with time zone) TO app;


--
-- Name: FUNCTION levee_invitation_list(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_invitation_list() FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_invitation_list() TO app;


--
-- Name: FUNCTION levee_invitation_mine(p_addresses text[]); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_invitation_mine(p_addresses text[]) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_invitation_mine(p_addresses text[]) TO app;


--
-- Name: FUNCTION levee_invitation_own(p_write boolean); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_invitation_own(p_write boolean) FROM PUBLIC;


--
-- Name: FUNCTION levee_invitation_partition(p_write boolean); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_invitation_partition(p_write boolean) FROM PUBLIC;


--
-- Name: FUNCTION levee_invitation_revoke(p_id uuid); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_invitation_revoke(p_id uuid) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_invitation_revoke(p_id uuid) TO app;


--
-- Name: FUNCTION levee_invitation_slot(p_canonical text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_invitation_slot(p_canonical text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_invitation_slot(p_canonical text) TO app;


--
-- Name: FUNCTION levee_invitation_sweep(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_invitation_sweep() FROM PUBLIC;


--
-- Name: FUNCTION levee_job_end_caller(e public.levee_job_end); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_job_end_caller(e public.levee_job_end) FROM PUBLIC;


--
-- Name: FUNCTION levee_job_end_decide(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone, p_ended text, p_code text, p_kind text, p_attempts integer, p_reached boolean, p_discard text, p_input text, p_sealed boolean, p_caller_scope text, p_credential text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_job_end_decide(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone, p_ended text, p_code text, p_kind text, p_attempts integer, p_reached boolean, p_discard text, p_input text, p_sealed boolean, p_caller_scope text, p_credential text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_job_end_decide(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone, p_ended text, p_code text, p_kind text, p_attempts integer, p_reached boolean, p_discard text, p_input text, p_sealed boolean, p_caller_scope text, p_credential text) TO app;


--
-- Name: FUNCTION levee_job_end_delivered(p_jobs regclass, p_job bigint); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_job_end_delivered(p_jobs regclass, p_job bigint) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_job_end_delivered(p_jobs regclass, p_job bigint) TO app;


--
-- Name: FUNCTION levee_job_end_find(p_jobs regclass, p_job bigint); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_job_end_find(p_jobs regclass, p_job bigint) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_job_end_find(p_jobs regclass, p_job bigint) TO app;


--
-- Name: FUNCTION levee_job_end_guard(p_mark text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_job_end_guard(p_mark text) FROM PUBLIC;


--
-- Name: FUNCTION levee_job_end_held(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_job_end_held(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone) FROM PUBLIC;


--
-- Name: FUNCTION levee_job_end_hold(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_job_end_hold(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_job_end_hold(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone) TO app;


--
-- Name: FUNCTION levee_job_end_hold_of(p_jobs regclass); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_job_end_hold_of(p_jobs regclass) FROM PUBLIC;


--
-- Name: FUNCTION levee_job_end_reach(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_job_end_reach(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_job_end_reach(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone) TO app;


--
-- Name: FUNCTION levee_job_end_reached(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_job_end_reached(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_job_end_reached(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone) TO app;


--
-- Name: FUNCTION levee_job_end_reached_of(p_jobs regclass, p_job bigint); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_job_end_reached_of(p_jobs regclass, p_job bigint) FROM PUBLIC;


--
-- Name: FUNCTION levee_job_end_refuse(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone, p_refused text, p_scope text, p_platform boolean, p_subject text, p_system boolean, p_caller_scope text, p_credential text, p_ended text, p_code text, p_kind text, p_attempts integer); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_job_end_refuse(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone, p_refused text, p_scope text, p_platform boolean, p_subject text, p_system boolean, p_caller_scope text, p_credential text, p_ended text, p_code text, p_kind text, p_attempts integer) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_job_end_refuse(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone, p_refused text, p_scope text, p_platform boolean, p_subject text, p_system boolean, p_caller_scope text, p_credential text, p_ended text, p_code text, p_kind text, p_attempts integer) TO app;


--
-- Name: FUNCTION levee_job_end_stranded(p_jobs regclass); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_job_end_stranded(p_jobs regclass) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_job_end_stranded(p_jobs regclass) TO app;


--
-- Name: FUNCTION levee_job_end_succeed(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_job_end_succeed(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_job_end_succeed(p_jobs regclass, p_job bigint, p_attempted timestamp with time zone) TO app;


--
-- Name: FUNCTION levee_job_end_sweep(p_jobs regclass); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_job_end_sweep(p_jobs regclass) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_job_end_sweep(p_jobs regclass) TO app;


--
-- Name: FUNCTION levee_job_end_take(p_jobs regclass, p_job bigint); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_job_end_take(p_jobs regclass, p_job bigint) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_job_end_take(p_jobs regclass, p_job bigint) TO app;


--
-- Name: FUNCTION levee_key_spelled(p_key text, p_type regtype, p_deterministic boolean); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_key_spelled(p_key text, p_type regtype, p_deterministic boolean) FROM PUBLIC;


--
-- Name: FUNCTION levee_membership_found(p_top text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_membership_found(p_top text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_membership_found(p_top text) TO app;


--
-- Name: FUNCTION levee_membership_grant(p_subject text, p_role text, p_top text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_membership_grant(p_subject text, p_role text, p_top text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_membership_grant(p_subject text, p_role text, p_top text) TO app;


--
-- Name: FUNCTION levee_membership_joining(p_kind text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_membership_joining(p_kind text) FROM PUBLIC;


--
-- Name: FUNCTION levee_membership_list(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_membership_list() FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_membership_list() TO app;


--
-- Name: FUNCTION levee_membership_mine(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_membership_mine() FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_membership_mine() TO app;


--
-- Name: FUNCTION levee_membership_partition(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_membership_partition() FROM PUBLIC;


--
-- Name: FUNCTION levee_membership_pin(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_membership_pin() FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_membership_pin() TO app;


--
-- Name: FUNCTION levee_membership_pin_inherited(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_membership_pin_inherited() FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_membership_pin_inherited() TO app;


--
-- Name: FUNCTION levee_membership_revoke(p_subject text, p_top text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_membership_revoke(p_subject text, p_top text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_membership_revoke(p_subject text, p_top text) TO app;


--
-- Name: FUNCTION levee_membership_top_held(p_partition text, p_top text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_membership_top_held(p_partition text, p_top text) FROM PUBLIC;


--
-- Name: FUNCTION levee_membership_turn(p_partition text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_membership_turn(p_partition text) FROM PUBLIC;


--
-- Name: FUNCTION levee_oauth_consent_begin(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid, p_digest bytea); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_oauth_consent_begin(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid, p_digest bytea) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_oauth_consent_begin(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid, p_digest bytea) TO app;


--
-- Name: FUNCTION levee_oauth_consent_end(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid, p_turn bigint, p_access bytea, p_left interval, p_refresh bytea); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_oauth_consent_end(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid, p_turn bigint, p_access bytea, p_left interval, p_refresh bytea) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_oauth_consent_end(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid, p_turn bigint, p_access bytea, p_left interval, p_refresh bytea) TO app;


--
-- Name: FUNCTION levee_oauth_disconnect(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_oauth_disconnect(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_oauth_disconnect(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid) TO app;


--
-- Name: FUNCTION levee_oauth_grant_decide(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid, p_ask public.levee_oauth_ask, p_generation bigint, p_refused bigint, p_claim uuid, p_outcome public.levee_oauth_refresh_outcome, p_access bytea, p_left interval, p_refresh bytea, p_lease interval, p_skew interval); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_oauth_grant_decide(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid, p_ask public.levee_oauth_ask, p_generation bigint, p_refused bigint, p_claim uuid, p_outcome public.levee_oauth_refresh_outcome, p_access bytea, p_left interval, p_refresh bytea, p_lease interval, p_skew interval) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_oauth_grant_decide(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid, p_ask public.levee_oauth_ask, p_generation bigint, p_refused bigint, p_claim uuid, p_outcome public.levee_oauth_refresh_outcome, p_access bytea, p_left interval, p_refresh bytea, p_lease interval, p_skew interval) TO app;


--
-- Name: FUNCTION levee_oauth_grant_gone(p_connection text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_oauth_grant_gone(p_connection text) FROM PUBLIC;


--
-- Name: FUNCTION levee_oauth_grant_held(p_home text, p_partitioned boolean, p_provider text, p_connection text, p_make boolean); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_oauth_grant_held(p_home text, p_partitioned boolean, p_provider text, p_connection text, p_make boolean) FROM PUBLIC;


--
-- Name: FUNCTION levee_oauth_grant_home(p_scope text, p_schema text, p_table text, OUT home text, OUT partitioned boolean); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_oauth_grant_home(p_scope text, p_schema text, p_table text, OUT home text, OUT partitioned boolean) FROM PUBLIC;


--
-- Name: FUNCTION levee_oauth_grant_kind(p_schema text, p_table text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_oauth_grant_kind(p_schema text, p_table text) FROM PUBLIC;


--
-- Name: FUNCTION levee_oauth_grant_retire(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_oauth_grant_retire() FROM PUBLIC;


--
-- Name: FUNCTION levee_oauth_grant_scope(p_scope text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_oauth_grant_scope(p_scope text) FROM PUBLIC;


--
-- Name: FUNCTION levee_once_claim(p_scope text, p_effect text, p_key text, p_connection text, p_origin text, p_lease interval, p_job_table regclass, p_job bigint); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_once_claim(p_scope text, p_effect text, p_key text, p_connection text, p_origin text, p_lease interval, p_job_table regclass, p_job bigint) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_once_claim(p_scope text, p_effect text, p_key text, p_connection text, p_origin text, p_lease interval, p_job_table regclass, p_job bigint) TO app;


--
-- Name: FUNCTION levee_once_end(p_id uuid, p_claim uuid, p_state text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_once_end(p_id uuid, p_claim uuid, p_state text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_once_end(p_id uuid, p_claim uuid, p_state text) TO app;


--
-- Name: FUNCTION levee_once_hand(p_id uuid, p_claim uuid, p_lease interval, p_wait interval); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_once_hand(p_id uuid, p_claim uuid, p_lease interval, p_wait interval) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_once_hand(p_id uuid, p_claim uuid, p_lease interval, p_wait interval) TO app;


--
-- Name: FUNCTION levee_once_reclaim(p_id uuid, p_turn bigint, p_lease interval, p_job_table regclass, p_job bigint); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_once_reclaim(p_id uuid, p_turn bigint, p_lease interval, p_job_table regclass, p_job bigint) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_once_reclaim(p_id uuid, p_turn bigint, p_lease interval, p_job_table regclass, p_job bigint) TO app;


--
-- Name: FUNCTION levee_once_settle(p_id uuid, p_landed boolean); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_once_settle(p_id uuid, p_landed boolean) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_once_settle(p_id uuid, p_landed boolean) TO app;


--
-- Name: FUNCTION levee_once_sweep(p_jobs regclass); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_once_sweep(p_jobs regclass) FROM PUBLIC;


--
-- Name: FUNCTION levee_oxbow_admits(enqueued_in xid8, state text, batch_id bigint, sequence_key text, sequence_continue_on smallint, partition_key text, kind text, args jsonb, metadata jsonb); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_oxbow_admits(enqueued_in xid8, state text, batch_id bigint, sequence_key text, sequence_continue_on smallint, partition_key text, kind text, args jsonb, metadata jsonb) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_oxbow_admits(enqueued_in xid8, state text, batch_id bigint, sequence_key text, sequence_continue_on smallint, partition_key text, kind text, args jsonb, metadata jsonb) TO app;


--
-- Name: FUNCTION levee_oxbow_caller(kind text, args jsonb, metadata jsonb); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_oxbow_caller(kind text, args jsonb, metadata jsonb) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_oxbow_caller(kind text, args jsonb, metadata jsonb) TO app;


--
-- Name: FUNCTION levee_oxbow_cancel_job(job bigint); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_oxbow_cancel_job(job bigint) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_oxbow_cancel_job(job bigint) TO app;


--
-- Name: FUNCTION levee_oxbow_enqueue(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_oxbow_enqueue() FROM PUBLIC;


--
-- Name: FUNCTION levee_oxbow_field(args jsonb, name text); Type: ACL; Schema: public; Owner: -
--

GRANT ALL ON FUNCTION public.levee_oxbow_field(args jsonb, name text) TO app;


--
-- Name: FUNCTION levee_oxbow_hold_attempt(job bigint, attempted timestamp with time zone); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_oxbow_hold_attempt(job bigint, attempted timestamp with time zone) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_oxbow_hold_attempt(job bigint, attempted timestamp with time zone) TO app;


--
-- Name: FUNCTION levee_oxbow_live_job(key bytea, computed bytea, caller jsonb); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_oxbow_live_job(key bytea, computed bytea, caller jsonb) FROM PUBLIC;


--
-- Name: FUNCTION levee_oxbow_runs_as(kind text, caller jsonb, holding boolean); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_oxbow_runs_as(kind text, caller jsonb, holding boolean) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_oxbow_runs_as(kind text, caller jsonb, holding boolean) TO app;


--
-- Name: FUNCTION levee_parent(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent() FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_parent() TO app;


--
-- Name: FUNCTION levee_parent_admin(p_parent text, p_write boolean); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_admin(p_parent text, p_write boolean) FROM PUBLIC;


--
-- Name: FUNCTION levee_parent_invitation_accept(p_parent text, p_addresses text[], p_roles text[], p_top text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_invitation_accept(p_parent text, p_addresses text[], p_roles text[], p_top text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_parent_invitation_accept(p_parent text, p_addresses text[], p_roles text[], p_top text) TO app;


--
-- Name: FUNCTION levee_parent_invitation_admin_invite(p_parent text, p_id uuid, p_address text, p_canonical text, p_role text, p_expires timestamp with time zone); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_invitation_admin_invite(p_parent text, p_id uuid, p_address text, p_canonical text, p_role text, p_expires timestamp with time zone) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_parent_invitation_admin_invite(p_parent text, p_id uuid, p_address text, p_canonical text, p_role text, p_expires timestamp with time zone) TO app;


--
-- Name: FUNCTION levee_parent_invitation_admin_list(p_parent text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_invitation_admin_list(p_parent text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_parent_invitation_admin_list(p_parent text) TO app;


--
-- Name: FUNCTION levee_parent_invitation_admin_revoke(p_parent text, p_id uuid); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_invitation_admin_revoke(p_parent text, p_id uuid) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_parent_invitation_admin_revoke(p_parent text, p_id uuid) TO app;


--
-- Name: FUNCTION levee_parent_invitation_admin_slot(p_parent text, p_canonical text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_invitation_admin_slot(p_parent text, p_canonical text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_parent_invitation_admin_slot(p_parent text, p_canonical text) TO app;


--
-- Name: FUNCTION levee_parent_invitation_decline(p_id uuid, p_addresses text[]); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_invitation_decline(p_id uuid, p_addresses text[]) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_parent_invitation_decline(p_id uuid, p_addresses text[]) TO app;


--
-- Name: FUNCTION levee_parent_invitation_end(p_parent text, p_id uuid); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_invitation_end(p_parent text, p_id uuid) FROM PUBLIC;


--
-- Name: FUNCTION levee_parent_invitation_invite(p_id uuid, p_address text, p_canonical text, p_role text, p_expires timestamp with time zone); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_invitation_invite(p_id uuid, p_address text, p_canonical text, p_role text, p_expires timestamp with time zone) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_parent_invitation_invite(p_id uuid, p_address text, p_canonical text, p_role text, p_expires timestamp with time zone) TO app;


--
-- Name: FUNCTION levee_parent_invitation_list(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_invitation_list() FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_parent_invitation_list() TO app;


--
-- Name: FUNCTION levee_parent_invitation_mine(p_addresses text[]); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_invitation_mine(p_addresses text[]) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_parent_invitation_mine(p_addresses text[]) TO app;


--
-- Name: FUNCTION levee_parent_invitation_pending(p_parent text, p_canonical text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_invitation_pending(p_parent text, p_canonical text) FROM PUBLIC;


--
-- Name: FUNCTION levee_parent_invitation_put(p_parent text, p_id uuid, p_address text, p_canonical text, p_role text, p_expires timestamp with time zone); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_invitation_put(p_parent text, p_id uuid, p_address text, p_canonical text, p_role text, p_expires timestamp with time zone) FROM PUBLIC;


--
-- Name: FUNCTION levee_parent_invitation_revoke(p_id uuid); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_invitation_revoke(p_id uuid) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_parent_invitation_revoke(p_id uuid) TO app;


--
-- Name: FUNCTION levee_parent_invitation_slot(p_canonical text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_invitation_slot(p_canonical text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_parent_invitation_slot(p_canonical text) TO app;


--
-- Name: FUNCTION levee_parent_invitations_of(p_parent text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_invitations_of(p_parent text) FROM PUBLIC;


--
-- Name: FUNCTION levee_parent_key(p_parent text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_key(p_parent text) FROM PUBLIC;


--
-- Name: FUNCTION levee_parent_members_of(p_parent text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_members_of(p_parent text) FROM PUBLIC;


--
-- Name: FUNCTION levee_parent_membership_admin_grant(p_parent text, p_subject text, p_role text, p_top text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_membership_admin_grant(p_parent text, p_subject text, p_role text, p_top text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_parent_membership_admin_grant(p_parent text, p_subject text, p_role text, p_top text) TO app;


--
-- Name: FUNCTION levee_parent_membership_admin_list(p_parent text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_membership_admin_list(p_parent text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_parent_membership_admin_list(p_parent text) TO app;


--
-- Name: FUNCTION levee_parent_membership_admin_revoke(p_parent text, p_subject text, p_top text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_membership_admin_revoke(p_parent text, p_subject text, p_top text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_parent_membership_admin_revoke(p_parent text, p_subject text, p_top text) TO app;


--
-- Name: FUNCTION levee_parent_membership_found(p_parent text, p_subject text, p_top text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_membership_found(p_parent text, p_subject text, p_top text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_parent_membership_found(p_parent text, p_subject text, p_top text) TO app;


--
-- Name: FUNCTION levee_parent_membership_grant(p_subject text, p_role text, p_top text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_membership_grant(p_subject text, p_role text, p_top text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_parent_membership_grant(p_subject text, p_role text, p_top text) TO app;


--
-- Name: FUNCTION levee_parent_membership_list(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_membership_list() FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_parent_membership_list() TO app;


--
-- Name: FUNCTION levee_parent_membership_mine(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_membership_mine() FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_parent_membership_mine() TO app;


--
-- Name: FUNCTION levee_parent_membership_parent(p_write boolean); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_membership_parent(p_write boolean) FROM PUBLIC;


--
-- Name: FUNCTION levee_parent_membership_pin(p_parent text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_membership_pin(p_parent text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_parent_membership_pin(p_parent text) TO app;


--
-- Name: FUNCTION levee_parent_membership_revoke(p_subject text, p_top text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_membership_revoke(p_subject text, p_top text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_parent_membership_revoke(p_subject text, p_top text) TO app;


--
-- Name: FUNCTION levee_parent_membership_set(p_parent text, p_subject text, p_role text, p_top text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_membership_set(p_parent text, p_subject text, p_role text, p_top text) FROM PUBLIC;


--
-- Name: FUNCTION levee_parent_membership_turn(p_parent text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_membership_turn(p_parent text) FROM PUBLIC;


--
-- Name: FUNCTION levee_parent_membership_unset(p_parent text, p_subject text, p_top text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_parent_membership_unset(p_parent text, p_subject text, p_top text) FROM PUBLIC;


--
-- Name: FUNCTION levee_partition_claim(p_kind text, p_key text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_partition_claim(p_kind text, p_key text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_partition_claim(p_kind text, p_key text) TO app;


--
-- Name: FUNCTION levee_partition_key(p_partition text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_partition_key(p_partition text) FROM PUBLIC;


--
-- Name: FUNCTION levee_partition_route(p_key text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_partition_route(p_key text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_partition_route(p_key text) TO app;


--
-- Name: FUNCTION levee_partition_written(p_partition text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_partition_written(p_partition text) FROM PUBLIC;


--
-- Name: FUNCTION levee_platform(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_platform() FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_platform() TO app;


--
-- Name: FUNCTION levee_quota_count(p_name text, p_key text, p_limit integer, p_window integer); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_quota_count(p_name text, p_key text, p_limit integer, p_window integer) FROM PUBLIC;


--
-- Name: FUNCTION levee_quota_take(p_name text, p_by text, p_subject text, p_limit integer, p_window integer); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_quota_take(p_name text, p_by text, p_subject text, p_limit integer, p_window integer) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_quota_take(p_name text, p_by text, p_subject text, p_limit integer, p_window integer) TO app;


--
-- Name: FUNCTION levee_quota_take_across(p_name text, p_across text, p_limit integer, p_window integer); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_quota_take_across(p_name text, p_across text, p_limit integer, p_window integer) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_quota_take_across(p_name text, p_across text, p_limit integer, p_window integer) TO app;


--
-- Name: FUNCTION levee_quota_take_value(p_name text, p_where text, p_value bytea, p_limit integer, p_window integer); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_quota_take_value(p_name text, p_where text, p_value bytea, p_limit integer, p_window integer) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_quota_take_value(p_name text, p_where text, p_value bytea, p_limit integer, p_window integer) TO app;


--
-- Name: FUNCTION levee_read_generation_bump(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_read_generation_bump() FROM PUBLIC;


--
-- Name: FUNCTION levee_read_generation_count(p_scope text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_read_generation_count(p_scope text) FROM PUBLIC;


--
-- Name: FUNCTION levee_read_generations(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_read_generations() FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_read_generations() TO app;


--
-- Name: FUNCTION levee_registered_client_activate(p_client_id text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_registered_client_activate(p_client_id text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_registered_client_activate(p_client_id text) TO app;


--
-- Name: FUNCTION levee_registered_client_at(p_write boolean, OUT o_scope text, OUT o_parent text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_registered_client_at(p_write boolean, OUT o_scope text, OUT o_parent text) FROM PUBLIC;


--
-- Name: FUNCTION levee_registered_client_find(p_client_id text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_registered_client_find(p_client_id text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_registered_client_find(p_client_id text) TO app;


--
-- Name: FUNCTION levee_registered_client_hand_over(p_id uuid); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_registered_client_hand_over(p_id uuid) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_registered_client_hand_over(p_id uuid) TO app;


--
-- Name: FUNCTION levee_registered_client_issue(p_id uuid, p_client_id text, p_hash bytea, p_access text[]); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_registered_client_issue(p_id uuid, p_client_id text, p_hash bytea, p_access text[]) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_registered_client_issue(p_id uuid, p_client_id text, p_hash bytea, p_access text[]) TO app;


--
-- Name: FUNCTION levee_registered_client_issue(p_id uuid, p_client_id text, p_hash bytea, p_access text[], p_handed_over boolean); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_registered_client_issue(p_id uuid, p_client_id text, p_hash bytea, p_access text[], p_handed_over boolean) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_registered_client_issue(p_id uuid, p_client_id text, p_hash bytea, p_access text[], p_handed_over boolean) TO app;


--
-- Name: FUNCTION levee_registered_client_list(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_registered_client_list() FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_registered_client_list() TO app;


--
-- Name: FUNCTION levee_registered_client_listed(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_registered_client_listed() FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_registered_client_listed() TO app;


--
-- Name: FUNCTION levee_registered_client_live(p_id uuid); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_registered_client_live(p_id uuid) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_registered_client_live(p_id uuid) TO app;


--
-- Name: FUNCTION levee_registered_client_reader(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_registered_client_reader() FROM PUBLIC;


--
-- Name: FUNCTION levee_registered_client_resolve(p_client_id text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_registered_client_resolve(p_client_id text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_registered_client_resolve(p_client_id text) TO app;


--
-- Name: FUNCTION levee_registered_client_revoke(p_id uuid); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_registered_client_revoke(p_id uuid) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_registered_client_revoke(p_id uuid) TO app;


--
-- Name: FUNCTION levee_registered_client_take(p_client_id text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_registered_client_take(p_client_id text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_registered_client_take(p_client_id text) TO app;


--
-- Name: FUNCTION levee_scope(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_scope() FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_scope() TO app;


--
-- Name: FUNCTION levee_scope_parent_hold(p_parent text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_scope_parent_hold(p_parent text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_scope_parent_hold(p_parent text) TO app;


--
-- Name: FUNCTION levee_scope_parent_lookup(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_scope_parent_lookup() FROM PUBLIC;


--
-- Name: FUNCTION levee_scope_parent_pin(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_scope_parent_pin() FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_scope_parent_pin() TO app;


--
-- Name: FUNCTION levee_scope_parent_pin_level(p_parent text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_scope_parent_pin_level(p_parent text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_scope_parent_pin_level(p_parent text) TO app;


--
-- Name: FUNCTION levee_scope_parent_sync(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_scope_parent_sync() FROM PUBLIC;


--
-- Name: FUNCTION levee_scope_parents_declared(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_scope_parents_declared() FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_scope_parents_declared() TO app;


--
-- Name: FUNCTION levee_scope_parents_mistyped(p_source regclass, p_parent_column name); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_scope_parents_mistyped(p_source regclass, p_parent_column name) FROM PUBLIC;


--
-- Name: FUNCTION levee_scope_parents_problems(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_scope_parents_problems() FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_scope_parents_problems() TO app;


--
-- Name: FUNCTION levee_scope_parents_unheld(p_source regclass); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_scope_parents_unheld(p_source regclass) FROM PUBLIC;


--
-- Name: FUNCTION levee_staff_grant(p_id uuid, p_address text, p_domain text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_staff_grant(p_id uuid, p_address text, p_domain text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_staff_grant(p_id uuid, p_address text, p_domain text) TO app;


--
-- Name: FUNCTION levee_staff_list(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_staff_list() FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_staff_list() TO app;


--
-- Name: FUNCTION levee_staff_live(p_id uuid, p_subject text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_staff_live(p_id uuid, p_subject text) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_staff_live(p_id uuid, p_subject text) TO app;


--
-- Name: FUNCTION levee_staff_match(p_subject text, p_addresses text[]); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_staff_match(p_subject text, p_addresses text[]) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_staff_match(p_subject text, p_addresses text[]) TO app;


--
-- Name: FUNCTION levee_staff_platform(p_write boolean); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_staff_platform(p_write boolean) FROM PUBLIC;


--
-- Name: FUNCTION levee_staff_reader(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_staff_reader() FROM PUBLIC;


--
-- Name: FUNCTION levee_staff_revoke(p_id uuid); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_staff_revoke(p_id uuid) FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_staff_revoke(p_id uuid) TO app;


--
-- Name: FUNCTION levee_staff_subjects(p_id uuid, p_subject text); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_staff_subjects(p_id uuid, p_subject text) FROM PUBLIC;


--
-- Name: FUNCTION levee_vendor_key_secret(); Type: ACL; Schema: public; Owner: -
--

REVOKE ALL ON FUNCTION public.levee_vendor_key_secret() FROM PUBLIC;
GRANT ALL ON FUNCTION public.levee_vendor_key_secret() TO app;


--
-- Name: FUNCTION oxbow_job_state_in_bitmask(bitmask bit, state public.oxbow_job_state); Type: ACL; Schema: public; Owner: -
--

GRANT ALL ON FUNCTION public.oxbow_job_state_in_bitmask(bitmask bit, state public.oxbow_job_state) TO app;
GRANT ALL ON FUNCTION public.oxbow_job_state_in_bitmask(bitmask bit, state public.oxbow_job_state) TO jobs;


--
-- Name: TABLE "AspNetUserClaims"; Type: ACL; Schema: identity; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity."AspNetUserClaims" TO identity;


--
-- Name: SEQUENCE "AspNetUserClaims_Id_seq"; Type: ACL; Schema: identity; Owner: -
--

GRANT SELECT,USAGE ON SEQUENCE identity."AspNetUserClaims_Id_seq" TO identity;


--
-- Name: TABLE "AspNetUserLogins"; Type: ACL; Schema: identity; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity."AspNetUserLogins" TO identity;


--
-- Name: TABLE "AspNetUserPasskeys"; Type: ACL; Schema: identity; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity."AspNetUserPasskeys" TO identity;


--
-- Name: TABLE "AspNetUserTokens"; Type: ACL; Schema: identity; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity."AspNetUserTokens" TO identity;


--
-- Name: TABLE "AspNetUsers"; Type: ACL; Schema: identity; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity."AspNetUsers" TO identity;


--
-- Name: TABLE "OpenIddictApplications"; Type: ACL; Schema: identity; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity."OpenIddictApplications" TO identity;


--
-- Name: TABLE "OpenIddictAuthorizations"; Type: ACL; Schema: identity; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity."OpenIddictAuthorizations" TO identity;


--
-- Name: TABLE "OpenIddictScopes"; Type: ACL; Schema: identity; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity."OpenIddictScopes" TO identity;


--
-- Name: TABLE "OpenIddictTokens"; Type: ACL; Schema: identity; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity."OpenIddictTokens" TO identity;


--
-- Name: TABLE levee_consent_requests; Type: ACL; Schema: identity; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity.levee_consent_requests TO identity;


--
-- Name: TABLE levee_ended_sessions; Type: ACL; Schema: identity; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity.levee_ended_sessions TO identity;


--
-- Name: TABLE levee_external_schemes; Type: ACL; Schema: identity; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity.levee_external_schemes TO identity;


--
-- Name: TABLE levee_guests; Type: ACL; Schema: identity; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity.levee_guests TO identity;


--
-- Name: TABLE levee_keys; Type: ACL; Schema: identity; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity.levee_keys TO identity;


--
-- Name: TABLE levee_login_evidence; Type: ACL; Schema: identity; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity.levee_login_evidence TO identity;


--
-- Name: TABLE levee_provisionings; Type: ACL; Schema: identity; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity.levee_provisionings TO identity;


--
-- Name: TABLE levee_registrations; Type: ACL; Schema: identity; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity.levee_registrations TO identity;


--
-- Name: TABLE levee_sign_in_codes; Type: ACL; Schema: identity; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity.levee_sign_in_codes TO identity;


--
-- Name: TABLE levee_third_party_clients; Type: ACL; Schema: identity; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity.levee_third_party_clients TO identity;


--
-- Name: TABLE bills; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.bills TO app;


--
-- Name: TABLE campaign_estimates; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.campaign_estimates TO app;


--
-- Name: TABLE campaigns; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.campaigns TO app;


--
-- Name: TABLE digests; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.digests TO app;


--
-- Name: TABLE drive_connections; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.drive_connections TO app;


--
-- Name: TABLE levee_audit; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT ON TABLE public.levee_audit TO app;


--
-- Name: TABLE levee_audit_aggregate; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT ON TABLE public.levee_audit_aggregate TO app;


--
-- Name: TABLE levee_audit_part; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT ON TABLE public.levee_audit_part TO app;


--
-- Name: TABLE levee_billed_send; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT ON TABLE public.levee_billed_send TO app;


--
-- Name: TABLE levee_once; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT ON TABLE public.levee_once TO app;


--
-- Name: TABLE notes; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.notes TO app;


--
-- Name: TABLE onboarding_checklists; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.onboarding_checklists TO app;


--
-- Name: TABLE operators; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.operators TO app;


--
-- Name: TABLE oxbow_batch; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.oxbow_batch TO jobs;


--
-- Name: SEQUENCE oxbow_batch_id_seq; Type: ACL; Schema: public; Owner: -
--

GRANT USAGE ON SEQUENCE public.oxbow_batch_id_seq TO jobs;


--
-- Name: TABLE oxbow_job; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT ON TABLE public.oxbow_job TO app;
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.oxbow_job TO jobs;


--
-- Name: COLUMN oxbow_job.state; Type: ACL; Schema: public; Owner: -
--

GRANT INSERT(state) ON TABLE public.oxbow_job TO app;


--
-- Name: COLUMN oxbow_job.max_attempts; Type: ACL; Schema: public; Owner: -
--

GRANT INSERT(max_attempts) ON TABLE public.oxbow_job TO app;


--
-- Name: COLUMN oxbow_job.scheduled_at; Type: ACL; Schema: public; Owner: -
--

GRANT INSERT(scheduled_at) ON TABLE public.oxbow_job TO app;


--
-- Name: COLUMN oxbow_job.priority; Type: ACL; Schema: public; Owner: -
--

GRANT INSERT(priority) ON TABLE public.oxbow_job TO app;


--
-- Name: COLUMN oxbow_job.args; Type: ACL; Schema: public; Owner: -
--

GRANT INSERT(args) ON TABLE public.oxbow_job TO app;


--
-- Name: COLUMN oxbow_job.kind; Type: ACL; Schema: public; Owner: -
--

GRANT INSERT(kind),UPDATE(kind) ON TABLE public.oxbow_job TO app;


--
-- Name: COLUMN oxbow_job.metadata; Type: ACL; Schema: public; Owner: -
--

GRANT INSERT(metadata) ON TABLE public.oxbow_job TO app;


--
-- Name: COLUMN oxbow_job.queue; Type: ACL; Schema: public; Owner: -
--

GRANT INSERT(queue) ON TABLE public.oxbow_job TO app;


--
-- Name: COLUMN oxbow_job.tags; Type: ACL; Schema: public; Owner: -
--

GRANT INSERT(tags) ON TABLE public.oxbow_job TO app;


--
-- Name: COLUMN oxbow_job.unique_key; Type: ACL; Schema: public; Owner: -
--

GRANT INSERT(unique_key) ON TABLE public.oxbow_job TO app;


--
-- Name: COLUMN oxbow_job.unique_states; Type: ACL; Schema: public; Owner: -
--

GRANT INSERT(unique_states) ON TABLE public.oxbow_job TO app;


--
-- Name: COLUMN oxbow_job.batch_id; Type: ACL; Schema: public; Owner: -
--

GRANT INSERT(batch_id) ON TABLE public.oxbow_job TO app;


--
-- Name: COLUMN oxbow_job.sequence_key; Type: ACL; Schema: public; Owner: -
--

GRANT INSERT(sequence_key) ON TABLE public.oxbow_job TO app;


--
-- Name: COLUMN oxbow_job.sequence_continue_on; Type: ACL; Schema: public; Owner: -
--

GRANT INSERT(sequence_continue_on) ON TABLE public.oxbow_job TO app;


--
-- Name: COLUMN oxbow_job.partition_key; Type: ACL; Schema: public; Owner: -
--

GRANT INSERT(partition_key) ON TABLE public.oxbow_job TO app;


--
-- Name: SEQUENCE oxbow_job_id_seq; Type: ACL; Schema: public; Owner: -
--

GRANT USAGE ON SEQUENCE public.oxbow_job_id_seq TO app;
GRANT USAGE ON SEQUENCE public.oxbow_job_id_seq TO jobs;


--
-- Name: TABLE oxbow_job_step; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT,INSERT ON TABLE public.oxbow_job_step TO jobs;


--
-- Name: TABLE oxbow_leader; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.oxbow_leader TO jobs;


--
-- Name: TABLE oxbow_migration; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT ON TABLE public.oxbow_migration TO app;
GRANT SELECT ON TABLE public.oxbow_migration TO jobs;


--
-- Name: TABLE oxbow_periodic_job; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.oxbow_periodic_job TO jobs;


--
-- Name: TABLE oxbow_queue; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.oxbow_queue TO jobs;


--
-- Name: TABLE oxbow_rate_limit; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.oxbow_rate_limit TO jobs;


--
-- Name: TABLE platform_accounts; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.platform_accounts TO app;


--
-- Name: TABLE reminders; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.reminders TO app;


--
-- Name: TABLE restore_attempts; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.restore_attempts TO app;


--
-- Name: TABLE sent_messages; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.sent_messages TO app;


--
-- Name: TABLE sign_on_domains; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.sign_on_domains TO app;


--
-- Name: TABLE sign_on_providers; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.sign_on_providers TO app;


--
-- Name: TABLE subscriptions; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.subscriptions TO app;


--
-- Name: TABLE team_members; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.team_members TO app;


--
-- Name: TABLE teams; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.teams TO app;


--
-- Name: TABLE tenant_connections; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.tenant_connections TO app;


--
-- Name: TABLE tenant_webhooks; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.tenant_webhooks TO app;


--
-- Name: TABLE text_lines; Type: ACL; Schema: public; Owner: -
--

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.text_lines TO app;


--
-- PostgreSQL database dump complete
--


