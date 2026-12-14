namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>Each connection's OAuth grant for a vendor (<see cref="IOAuthGrantLedger"/>), one per scope, provider and connection row.</summary>
    internal const string OAuthGrantTable = "levee_oauth_grant";

    /// <summary>The digest of every authorization code a consent exchanged, kept so a callback delivered again exchanges nothing.</summary>
    internal const string OAuthCodeTable = "levee_oauth_code";

    /// <summary>A grant asked of on a row whose table Levee doesn't isolate by scope or by partition.</summary>
    internal const string GrantUnisolatedState = "LV004";

    /// <summary>
    /// Each grant whose row was removed or given another grant, by connection key whatever the provider: written by
    /// <see cref="GrantRetireTrigger"/> in the transaction that made the change, so a handle loaded before it commits nothing.
    /// </summary>
    internal const string OAuthRetiredTable = "levee_oauth_grant_retired";

    /// <summary>The trigger on every table that maps an <see cref="OAuthGrant"/>, which retires the grant its row no longer names.</summary>
    internal const string GrantRetireTrigger = "levee_oauth_grant_retire";

    /// <summary>A grant asked of under another home than the one it's kept under: a scope spelled another way.</summary>
    internal const string GrantElsewhereState = "LV005";

    /// <summary>A grant asked of in a transaction that reads one snapshot throughout, which a retirement committed since isn't in.</summary>
    internal const string GrantSnapshotState = "LV006";

    /// <summary>
    /// Connections' OAuth grants (0.11.0). No role but the owner reaches either table: the runtime role reads and changes a
    /// grant only through the writers, each holding itself to its transaction's scope, refusing a platform transaction (every
    /// tenant's) and one at a parent's level. A grant is its row's: kept under the scope the row's table isolates it by, the
    /// transaction's own or, for a table every subscope of a partition shares, that partition, as the table's installed policy
    /// says, never the caller. Tokens arrive sealed. Whether a grant's token may be sent now is one decision,
    /// <c>levee_oauth_grant_decide</c>, made against the consent's generation and the grant's state with its row held: a send's,
    /// a handoff's to the wire and a refresh's end, each answered one of <c>levee_oauth_verdict</c>. A refresh is claimed, and
    /// committed, before anything is exchanged, and ended only under its claim while its lease is live: a claim whose lease ran
    /// out reads as spent, since its refresh token may have reached the vendor. A consent's turn is taken as its code is
    /// recorded, in one commit, and its end writes only while that turn is the one pending, so a newer consent or a disconnect
    /// fences it; the generation it writes, and a disconnect's, only grows.
    /// </summary>
    private static string OAuthGrants(string schema) => $$"""
            create table if not exists {{schema}}.{{OAuthGrantTable}} (
              scope text not null,
              provider text not null,
              connection text not null,
              consent bigint not null default 0,
              pending bigint,
              generation bigint not null default 0,
              issuance bigint not null default 0,
              state text not null default 'none' check (state in ('none', 'connected', 'refreshing', 'spent')),
              access_token bytea,
              access_until timestamptz,
              refresh_token bytea,
              claim uuid,
              claimed_until timestamptz,
              ended_claim uuid,
              updated_at timestamptz not null default now(),
              primary key (scope, provider, connection)
            );
            alter table {{schema}}.{{OAuthGrantTable}} add column if not exists partitioned boolean not null default false;
            -- One grant per row and provider, whatever home a caller names: a second is refused, never kept beside it.
            create unique index if not exists levee_oauth_grant_connection on {{schema}}.{{OAuthGrantTable}} (provider, connection);
            create table if not exists {{schema}}.{{OAuthRetiredTable}} (
              connection text primary key,
              at timestamptz not null default now()
            );
            create table if not exists {{schema}}.{{OAuthCodeTable}} (
              provider text not null,
              digest bytea not null check (octet_length(digest) = 32),
              scope text not null,
              connection text not null,
              at timestamptz not null default now(),
              primary key (provider, digest)
            );
            revoke all on table {{schema}}.{{OAuthGrantTable}} from public;
            revoke all on table {{schema}}.{{OAuthCodeTable}} from public;
            revoke all on table {{schema}}.{{OAuthRetiredTable}} from public;
            do $levee$
            begin
              if to_regtype('{{schema}}.levee_oauth_verdict') is null then
                create type {{schema}}.levee_oauth_verdict as enum ('send', 'claimed', 'wait', 'released', 'superseded', 'required');
              end if;
              if to_regtype('{{schema}}.levee_oauth_ask') is null then
                create type {{schema}}.levee_oauth_ask as enum ('send', 'hand', 'end');
              end if;
              if to_regtype('{{schema}}.levee_oauth_refresh_outcome') is null then
                create type {{schema}}.levee_oauth_refresh_outcome as enum ('refreshed', 'unsent', 'spent');
              end if;
            end $levee$;
            drop function if exists {{schema}}.levee_oauth_grant_read(text, text, text);
            drop function if exists {{schema}}.levee_oauth_refresh_begin(text, text, text, bigint, bigint, interval);
            drop function if exists {{schema}}.levee_oauth_refresh_begin(text, text, text, bigint, bigint, interval, boolean);
            drop function if exists {{schema}}.levee_oauth_refresh_end(text, text, text, uuid, text, bytea, interval, bytea);
            drop function if exists {{schema}}.levee_oauth_refresh_end(text, text, text, uuid, bigint, text, bytea, interval, bytea);
            drop function if exists {{schema}}.levee_oauth_consent_begin(text, text, text, bytea);
            drop function if exists {{schema}}.levee_oauth_consent_end(text, text, text, bigint, bytea, interval, bytea);
            drop function if exists {{schema}}.levee_oauth_disconnect(text, text, text);

            -- The transaction's scope, as the caller named it: never the platform's, and never a parent's level, where no grant is kept.
            create or replace function {{schema}}.levee_oauth_grant_scope(p_scope text) returns text language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if {{schema}}.levee_platform() or {{schema}}.levee_parent_level() then
                  raise exception 'A connection''s OAuth grant is kept in one scope, not a platform''s or a parent''s' using errcode = '42501';
                end if;
                if p_scope is distinct from {{schema}}.levee_scope() then
                  raise exception 'A connection''s OAuth grant is kept in its own transaction''s scope, not %', coalesce(p_scope, 'none') using errcode = '42501';
                end if;
                return p_scope;
              end $$;
            -- How the row's table is isolated, proven from its policy as Levee's installers write it (InboundRootIsolation's proof):
            -- forced row-level security, one policy alone (and Levee's restrictive holder policy), levee_scope, for every command, permissive, to public, depending on
            -- levee_platform(), levee_scope() and one column of its own table and nothing else, its predicate exactly one that
            -- EnableScopeIsolation, EnableScopePartitionIsolation or EnableDeclaredIsolation prints for that column. Never as a caller says:
            -- true where every subscope of a partition shares the table's rows.
            create or replace function {{schema}}.levee_oauth_grant_kind(p_schema text, p_table text) returns boolean language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp set quote_all_identifiers = off
              as $$
              declare v_relation oid := to_regclass(format('%I.%I', p_schema, p_table));
              declare v_policy oid;
              declare v_using text;
              declare v_column text;
              declare v_type text;
              declare v_owner text;
              declare v_scope text;
              begin
                select p.oid, pg_catalog.pg_get_expr(p.polqual, p.polrelid) into v_policy, v_using
                  from pg_catalog.pg_policy p join pg_catalog.pg_class c on c.oid = p.polrelid
                  where p.polrelid = v_relation and p.polname = 'levee_scope' and p.polcmd = '*' and p.polpermissive and p.polroles = '{0}'::oid[]
                    and c.relrowsecurity and c.relforcerowsecurity
                    and pg_catalog.pg_get_expr(p.polwithcheck, p.polrelid) = pg_catalog.pg_get_expr(p.polqual, p.polrelid)
                    -- Beside it, Levee's holder policy alone (0.17.0): restrictive, so it only narrows what the scope's admits.
                    and not exists (select 1 from pg_catalog.pg_policy o where o.polrelid = p.polrelid and o.oid <> p.oid
                      and not (o.polname = 'levee_holder' and not o.polpermissive and o.polcmd = '*'
                        and array(select distinct d.refobjid from pg_catalog.pg_depend d
                              where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = o.oid and d.refclassid = 'pg_catalog.pg_proc'::regclass order by 1)
                          = array(select f from unnest(array[to_regprocedure('{{schema}}.levee_holder()')::oid,
                              to_regprocedure('{{schema}}.levee_holders_any()')::oid]) f order by 1)))
                    and not exists (select 1 from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid
                      and not (d.refclassid = 'pg_catalog.pg_proc'::regclass or (d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjid = p.polrelid)))
                    and array(select distinct d.refobjid from pg_catalog.pg_depend d
                          where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid and d.refclassid = 'pg_catalog.pg_proc'::regclass order by 1)
                      = array(select f from unnest(array['{{schema}}.levee_platform()'::regprocedure::oid, '{{schema}}.levee_scope()'::regprocedure::oid]) f order by 1);
                if v_policy is not null then
                  select pg_catalog.quote_ident(a.attname), pg_catalog.format_type(a.atttypid, a.atttypmod) into v_column, v_type
                    from pg_catalog.pg_attribute a
                    where a.attrelid = v_relation and a.attnum = (select min(d.refobjsubid) from pg_catalog.pg_depend d
                        where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = v_policy and d.refclassid = 'pg_catalog.pg_class'::regclass
                          and d.refobjsubid > 0 having count(distinct d.refobjsubid) = 1);
                end if;
                if v_column is not null and (select a.atttypid from pg_catalog.pg_attribute a where a.attrelid = v_relation and pg_catalog.quote_ident(a.attname) = v_column) in ({{KeyTypeList}}) then
                  -- The key compared with the owner's own text, byte for byte, as LeveeSchema.Keyed writes it.
                  v_owner := case when v_type = 'text' then v_column else '(' || v_column || ')::text' end;
                  foreach v_scope in array array['levee_scope()', $s$split_part(levee_scope(), ':'::text, 1)$s$] loop
                    if v_using = '(levee_platform() OR (' || v_owner || $s$ = (NULLIF($s$ || v_scope || $s$, ''::text) COLLATE "C")))$s$ then
                      return v_scope like '%split\_part(%';
                    end if;
                  end loop;
                end if;
                raise exception 'A connection''s OAuth grant is kept on a row its table isolates by scope or by partition, and %.% isn''t such a table',
                  p_schema, p_table using errcode = '{{GrantUnisolatedState}}';
              end $$;
            -- Where the row's grant is kept: the transaction's own scope, or its partition where the row's table is shared by every
            -- subscope of one.
            create or replace function {{schema}}.levee_oauth_grant_home(p_scope text, p_schema text, p_table text, out home text, out partitioned boolean)
              language plpgsql stable security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_scope text := {{schema}}.levee_oauth_grant_scope(p_scope);
              begin
                partitioned := {{schema}}.levee_oauth_grant_kind(p_schema, p_table);
                home := case when partitioned then split_part(v_scope, '{{WorkScope.PartitionSeparator}}', 1) else v_scope end;
              end $$;
            -- The grant's row, held until the transaction ends, made first where p_make: one kept under another home or kind (a
            -- scope spelled another way) is refused, never a second grant. All null where there's none.
            create or replace function {{schema}}.levee_oauth_grant_held(p_home text, p_partitioned boolean, p_provider text, p_connection text, p_make boolean)
              returns {{schema}}.{{OAuthGrantTable}} language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare g {{schema}}.{{OAuthGrantTable}};
              begin
                if p_make then
                  insert into {{schema}}.{{OAuthGrantTable}} (scope, partitioned, provider, connection) values (p_home, p_partitioned, p_provider, p_connection)
                    on conflict do nothing;
                end if;
                select * into g from {{schema}}.{{OAuthGrantTable}} r where r.provider = p_provider and r.connection = p_connection for update;
                if found and (g.scope is distinct from p_home or g.partitioned is distinct from p_partitioned) then
                  raise exception 'A connection''s OAuth grant is kept under the scope its row was first kept in, not %', p_home
                    using errcode = '{{GrantElsewhereState}}';
                end if;
                return g;
              end $$;
            -- Whether the grant was retired: asked once its ledger row is held, in a statement of its own, so a removal that committed
            -- while the row was waited on is seen; never from a snapshot taken before it, which wouldn't see it.
            create or replace function {{schema}}.levee_oauth_grant_gone(p_connection text) returns boolean language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if current_setting('transaction_isolation') <> 'read committed' then
                  raise exception 'A connection''s OAuth grant is asked of in a read committed transaction, not %', current_setting('transaction_isolation')
                    using errcode = '{{GrantSnapshotState}}';
                end if;
                return exists (select 1 from {{schema}}.{{OAuthRetiredTable}} r where r.connection = p_connection);
              end $$;
            -- A row removed, or given another grant (by any write, a trigger's included), retires the grant it named, in that write's
            -- transaction: recorded whatever the provider, and every grant kept of it forgotten. Its arguments are the row's key
            -- column and grant column, as the owner's HoldAggregates read them from the model.
            create or replace function {{schema}}.levee_oauth_grant_retire() returns trigger language plpgsql security definer
              set search_path = {{schema}}, pg_temp
              as $$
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
                insert into {{schema}}.{{OAuthRetiredTable}} (connection, at) values (v_connection, clock_timestamp()) on conflict do nothing;
                update {{schema}}.{{OAuthGrantTable}} r set consent = r.consent + 1, generation = r.consent + 1, pending = null, state = 'none',
                    access_token = null, access_until = null, refresh_token = null, claim = null, claimed_until = null, ended_claim = null,
                    updated_at = clock_timestamp()
                  where r.connection = v_connection;
                return null;
              end $$;
            -- The code recorded and a consent's turn taken, in one commit, with the home its tokens are sealed under: no turn when
            -- the code was recorded before, in any scope.
            create or replace function {{schema}}.levee_oauth_consent_begin(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
              p_digest bytea)
              returns table (turn bigint, home text) language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_home text;
              declare v_partitioned boolean;
              declare v_connection text := format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
              declare v_turn bigint;
              declare g {{schema}}.{{OAuthGrantTable}};
              begin
                select h.home, h.partitioned into v_home, v_partitioned from {{schema}}.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
                insert into {{schema}}.{{OAuthCodeTable}} (provider, digest, scope, connection, at)
                  values (p_provider, p_digest, v_home, v_connection, clock_timestamp())
                  on conflict do nothing;
                if not found then
                  return query select null::bigint, v_home;
                  return;
                end if;
                g := {{schema}}.levee_oauth_grant_held(v_home, v_partitioned, p_provider, v_connection, true);
                -- Retired: the code stays spent, and no turn is taken; no home tells it from a code delivered before.
                if {{schema}}.levee_oauth_grant_gone(v_connection) then
                  return query select null::bigint, null::text;
                  return;
                end if;
                update {{schema}}.{{OAuthGrantTable}} r set consent = r.consent + 1, pending = r.consent + 1, updated_at = clock_timestamp()
                  where r.provider = p_provider and r.connection = v_connection
                  returning r.pending into v_turn;
                return query select v_turn, v_home;
              end $$;
            -- A consent's tokens, kept as generation p_turn while that turn is the one pending; acknowledged, and not written again,
            -- once it was. Any refresh claimed under the grant before is let go: its end writes nothing. An access token's end is
            -- counted from the statement's arrival, before any wait on the row.
            create or replace function {{schema}}.levee_oauth_consent_end(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
              p_turn bigint, p_access bytea, p_left interval, p_refresh bytea)
              returns boolean language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_home text;
              declare v_partitioned boolean;
              declare v_connection text := format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
              declare g {{schema}}.{{OAuthGrantTable}};
              begin
                select h.home, h.partitioned into v_home, v_partitioned from {{schema}}.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
                g := {{schema}}.levee_oauth_grant_held(v_home, v_partitioned, p_provider, v_connection, false);
                if g.connection is null or {{schema}}.levee_oauth_grant_gone(v_connection) then
                  return false;
                end if;
                if g.pending is distinct from p_turn then
                  return g.generation = p_turn;
                end if;
                update {{schema}}.{{OAuthGrantTable}} r set generation = p_turn, pending = null, issuance = r.issuance + 1, state = 'connected',
                    access_token = p_access, access_until = case when p_access is not null and p_left is not null then statement_timestamp() + p_left end,
                    refresh_token = p_refresh, claim = null, claimed_until = null, ended_claim = null, updated_at = clock_timestamp()
                  where r.provider = p_provider and r.connection = v_connection;
                return true;
              end $$;
            -- Whether the grant's token may be sent now, and what: the one decision every send's token is had by, every handoff of
            -- one to the wire is checked by, and every refresh's end is written by, with the row held. A call holding a consent
            -- (p_generation) is decided against it before anything else. Asked:
            -- send: the call's token. Sent while it lives past p_skew (to its end where nothing renews it), and isn't the issuance
            --   the vendor refused (p_refused); a refresh under way is waited out; otherwise a refresh is claimed, and committed,
            --   before anything is exchanged; one nothing renews is retired.
            -- hand: the token's consent still stands as it's handed to the wire, for a refresh form under its own live claim;
            --   nothing written.
            -- end: a claimed refresh's end, written once under its live claim; then what may be sent is the row's own token,
            --   judged by its life alone, and nothing is claimed: a lapsed or displaced claim confers nothing of its own.
            create or replace function {{schema}}.levee_oauth_grant_decide(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
              p_ask {{schema}}.levee_oauth_ask, p_generation bigint, p_refused bigint, p_claim uuid, p_outcome {{schema}}.levee_oauth_refresh_outcome,
              p_access bytea, p_left interval, p_refresh bytea, p_lease interval, p_skew interval)
              returns table (verdict {{schema}}.levee_oauth_verdict, home text, generation bigint, issuance bigint, claim uuid, access_token bytea,
                access_for interval, refresh_token bytea)
              language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_home text;
              declare v_partitioned boolean;
              declare v_connection text := format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
              declare v_claim uuid := gen_random_uuid();
              declare v_now timestamptz;
              declare g {{schema}}.{{OAuthGrantTable}};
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
                select h.home, h.partitioned into v_home, v_partitioned from {{schema}}.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
                g := {{schema}}.levee_oauth_grant_held(v_home, v_partitioned, p_provider, v_connection, false);
                -- The store's clock once the row is held: a wait on its lock is no token's life.
                v_now := clock_timestamp();
                if {{schema}}.levee_oauth_grant_gone(v_connection) then
                  return query select (case when p_generation is null then 'required' else 'superseded' end)::{{schema}}.levee_oauth_verdict,
                    v_home, g.generation, g.issuance, null::uuid, null::bytea, null::interval, null::bytea;
                  return;
                end if;
                if p_generation is not null and (g.connection is null or g.generation <> p_generation) then
                  return query select 'superseded'::{{schema}}.levee_oauth_verdict, v_home, g.generation, g.issuance, null::uuid, null::bytea, null::interval, null::bytea;
                  return;
                end if;
                if g.connection is null then
                  return query select 'required'::{{schema}}.levee_oauth_verdict, v_home, null::bigint, null::bigint, null::uuid, null::bytea, null::interval, null::bytea;
                  return;
                end if;
                if g.state = 'refreshing' and g.claimed_until <= v_now then
                  -- Its refresh token may have reached the vendor: forgotten, never handed out again.
                  update {{schema}}.{{OAuthGrantTable}} r set state = 'spent', access_token = null, access_until = null, refresh_token = null,
                      claim = null, claimed_until = null, updated_at = v_now
                    where r.provider = p_provider and r.connection = v_connection
                    returning r.* into g;
                end if;
                if p_ask = 'hand' then
                  return query select (case
                      when g.state in ('none', 'spent') then 'required'
                      when p_claim is not null and (g.state <> 'refreshing' or g.claim is distinct from p_claim) then 'required'
                      else 'send' end)::{{schema}}.levee_oauth_verdict, v_home, g.generation, g.issuance, null::uuid, null::bytea, null::interval, null::bytea;
                  return;
                end if;
                if p_ask = 'end' then
                  if g.ended_claim is distinct from p_claim and g.claim = p_claim and g.state = 'refreshing' then
                    update {{schema}}.{{OAuthGrantTable}} r set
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
                      else 'send' end)::{{schema}}.levee_oauth_verdict, v_home, g.generation, g.issuance, null::uuid,
                    case when p_outcome = 'refreshed' and g.state = 'connected' and (g.access_until is null or g.access_until > v_now) then g.access_token end,
                    case when p_outcome = 'refreshed' and g.state = 'connected' then g.access_until - v_now end, null::bytea;
                  return;
                end if;
                if g.state in ('none', 'spent') then
                  return query select 'required'::{{schema}}.levee_oauth_verdict, v_home, g.generation, g.issuance, null::uuid, null::bytea, null::interval, null::bytea;
                  return;
                end if;
                if g.state = 'refreshing' then
                  return query select 'wait'::{{schema}}.levee_oauth_verdict, v_home, g.generation, g.issuance, null::uuid, null::bytea, null::interval, null::bytea;
                  return;
                end if;
                if g.access_token is not null and (p_refused is null or g.issuance <> p_refused)
                    and (g.access_until is null or g.access_until - v_now > case when g.refresh_token is null then interval '0' else p_skew end) then
                  return query select 'send'::{{schema}}.levee_oauth_verdict, v_home, g.generation, g.issuance, null::uuid, g.access_token,
                    g.access_until - v_now, null::bytea;
                  return;
                end if;
                if g.refresh_token is not null then
                  update {{schema}}.{{OAuthGrantTable}} r set state = 'refreshing', claim = v_claim, claimed_until = v_now + p_lease, ended_claim = null, updated_at = v_now
                    where r.provider = p_provider and r.connection = v_connection;
                  return query select 'claimed'::{{schema}}.levee_oauth_verdict, v_home, g.generation, g.issuance, v_claim, null::bytea, null::interval, g.refresh_token;
                  return;
                end if;
                -- Nothing renews it, and it's ended or refused: retired on every node, and only a new consent connects it.
                update {{schema}}.{{OAuthGrantTable}} r set state = 'spent', access_token = null, access_until = null, updated_at = v_now
                  where r.provider = p_provider and r.connection = v_connection;
                return query select 'required'::{{schema}}.levee_oauth_verdict, v_home, g.generation, g.issuance, null::uuid, null::bytea, null::interval, null::bytea;
              end $$;
            -- The grant forgotten at a generation of its own, in the caller's transaction: a consent under way, and any claim, fenced
            -- for every scope the row is kept for.
            create or replace function {{schema}}.levee_oauth_disconnect(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid)
              returns void language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_home text;
              declare v_partitioned boolean;
              declare v_connection text := format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
              declare g {{schema}}.{{OAuthGrantTable}};
              begin
                select h.home, h.partitioned into v_home, v_partitioned from {{schema}}.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
                g := {{schema}}.levee_oauth_grant_held(v_home, v_partitioned, p_provider, v_connection, true);
                -- Retired stays retired: a disconnect never makes a grant its row no longer names consentable again.
                if {{schema}}.levee_oauth_grant_gone(v_connection) then
                  return;
                end if;
                update {{schema}}.{{OAuthGrantTable}} r set consent = r.consent + 1, generation = r.consent + 1, pending = null, state = 'none',
                    access_token = null, access_until = null, refresh_token = null, claim = null, claimed_until = null, ended_claim = null,
                    updated_at = clock_timestamp()
                  where r.provider = p_provider and r.connection = v_connection;
              end $$;
            revoke all on function {{schema}}.levee_oauth_grant_scope(text) from public;
            revoke all on function {{schema}}.levee_oauth_grant_kind(text, text) from public;
            revoke all on function {{schema}}.levee_oauth_grant_home(text, text, text) from public;
            revoke all on function {{schema}}.levee_oauth_grant_held(text, boolean, text, text, boolean) from public;
            revoke all on function {{schema}}.levee_oauth_grant_gone(text) from public;
            revoke all on function {{schema}}.levee_oauth_grant_retire() from public;
            {{string.Join("\n", OAuthGrantFunctions(schema).Select(f => $"revoke all on function {f} from public;"))}}
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", OAuthGrantFunctions(schema))}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>What the runtime role reaches connections' OAuth grants through: nothing else of either table.</summary>
    internal static string[] OAuthGrantFunctions(string schema) =>
    [
        $"{schema}.levee_oauth_grant_decide(text, text, text, text, uuid, uuid, {schema}.levee_oauth_ask, bigint, bigint, uuid, "
            + $"{schema}.levee_oauth_refresh_outcome, bytea, interval, bytea, interval, interval)",
        $"{schema}.levee_oauth_consent_begin(text, text, text, text, uuid, uuid, bytea)",
        $"{schema}.levee_oauth_consent_end(text, text, text, text, uuid, uuid, bigint, bytea, interval, bytea)",
        $"{schema}.levee_oauth_disconnect(text, text, text, text, uuid, uuid)",
    ];
}
