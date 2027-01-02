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

    /// <summary>
    /// Each grant's consent begun and waiting for its callback (0.17): one per provider and connection, the latest begun, its
    /// PKCE verifier sealed and its state kept as a digest.
    /// </summary>
    internal const string OAuthAttemptTable = "levee_oauth_attempt";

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
            -- A consent the app decides on (0.21.0): its turn taken to be staged, then its tokens kept beside the ones sent, until the
            -- app confirms them in its own write, rejects them, a newer turn or a disconnect supersedes them, or staged_until passes.
            alter table {{schema}}.{{OAuthGrantTable}} add column if not exists pending_staged boolean not null default false;
            alter table {{schema}}.{{OAuthGrantTable}} add column if not exists staged bigint;
            alter table {{schema}}.{{OAuthGrantTable}} add column if not exists staged_access bytea;
            alter table {{schema}}.{{OAuthGrantTable}} add column if not exists staged_access_until timestamptz;
            alter table {{schema}}.{{OAuthGrantTable}} add column if not exists staged_refresh bytea;
            alter table {{schema}}.{{OAuthGrantTable}} add column if not exists staged_until timestamptz;
            -- A consent the app confirmed as continuing the one it replaced (0.22.0): the generation its line began at, valid only
            -- while line_of is the generation that stands. Every other change of generation leaves line_of behind (generations only
            -- grow), so a consent no one continued is a line of its own without any writer but the continuing confirm touching these.
            alter table {{schema}}.{{OAuthGrantTable}} add column if not exists line bigint;
            alter table {{schema}}.{{OAuthGrantTable}} add column if not exists line_of bigint;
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
            create table if not exists {{schema}}.{{OAuthAttemptTable}} (
              provider text not null,
              connection text not null,
              schema_name text not null,
              table_name text not null,
              row_key uuid not null,
              grant_id uuid not null,
              row_holder text,
              consent bigint not null,
              id uuid not null,
              scope text not null,
              digest bytea not null check (octet_length(digest) = 32),
              subject text not null,
              holder text not null,
              client_id text not null,
              redirect_uri text not null,
              verifier bytea not null,
              until timestamptz not null,
              primary key (provider, connection)
            );
            create unique index if not exists levee_oauth_attempt_digest on {{schema}}.{{OAuthAttemptTable}} (provider, digest);
            -- A person's consent for a holder they don't hold (0.21.0): begun consenting, under one sign-in and one access word, and
            -- finished only so. An ordinary attempt keeps none of them, as before.
            alter table {{schema}}.{{OAuthAttemptTable}} add column if not exists consenting boolean not null default false;
            alter table {{schema}}.{{OAuthAttemptTable}} add column if not exists session text;
            alter table {{schema}}.{{OAuthAttemptTable}} add column if not exists access text;
            revoke all on table {{schema}}.{{OAuthAttemptTable}} from public;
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
            drop function if exists {{schema}}.levee_oauth_consent_turn(text, boolean, text, text, bytea);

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
            -- How the row's table is isolated, proven from its policy as Levee's installers write it (TableIsolation's proof):
            -- forced row-level security, one policy alone (and Levee's restrictive holder policy), levee_scope, for every command, permissive, to public, depending on
            -- levee_platform(), levee_scope() and one column of its own table and nothing else, its predicate exactly one that
            -- EnableScopeIsolation, EnableScopePartitionIsolation or EnableDeclaredIsolation prints for that column, or that one with
            -- each call read once a statement. Never as a caller says:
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
                    -- Beside it, Levee's holder policy alone (0.17.0), whole, as TableIsolation proves it: restrictive, for every command,
                    -- its check its using, over one column of a key's type, reading Levee's two holder functions alone, its predicate
                    -- exactly the one EnableScopeHolderIsolation writes, or that one with each call read once a statement.
                    and not exists (select 1 from pg_catalog.pg_policy o where o.polrelid = p.polrelid and o.oid <> p.oid
                      -- Unknown is no proof: a holder policy with no check is refused, not passed over.
                      and (o.polname = 'levee_holder' and not o.polpermissive and o.polcmd = '*' and o.polroles = '{0}'::oid[]
                        and pg_catalog.pg_get_expr(o.polwithcheck, o.polrelid) = pg_catalog.pg_get_expr(o.polqual, o.polrelid)
                        and not exists (select 1 from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = o.oid
                          and not (d.refclassid = 'pg_catalog.pg_proc'::regclass or (d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjid = o.polrelid)))
                        and array(select distinct d.refobjid from pg_catalog.pg_depend d
                              where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = o.oid and d.refclassid = 'pg_catalog.pg_proc'::regclass order by 1)
                          = array(select f from unnest(array[to_regprocedure('{{schema}}.levee_holder()')::oid,
                              to_regprocedure('{{schema}}.levee_holders_any()')::oid]) f order by 1)
                        and exists (select 1 from pg_catalog.pg_attribute a
                          cross join lateral (select pg_catalog.quote_ident(a.attname) as name,
                            case when a.atttypid = 'pg_catalog.text'::regtype then pg_catalog.quote_ident(a.attname) else '(' || pg_catalog.quote_ident(a.attname) || ')::text' end as owner) h
                          where a.attrelid = o.polrelid and a.atttypid in ({{KeyTypeList}})
                            and a.attnum = (select min(d.refobjsubid) from pg_catalog.pg_depend d
                              where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = o.oid and d.refclassid = 'pg_catalog.pg_class'::regclass
                                and d.refobjsubid > 0 having count(distinct d.refobjsubid) = 1)
                            and pg_catalog.pg_get_expr(o.polqual, o.polrelid) in (
                              '(levee_holders_any() OR (' || h.name || ' IS NULL) OR (' || h.owner || $s$ = (NULLIF(levee_holder(), ''::text) COLLATE "C")))$s$,
                              '(( SELECT levee_holders_any() AS levee_holders_any) OR (' || h.name || ' IS NULL) OR (' || h.owner
                                || $s$ = (( SELECT NULLIF(levee_holder(), ''::text) AS "nullif") COLLATE "C")))$s$))) is not true)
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
                  -- The key compared with the owner's own text, byte for byte, as LeveeSchema.Keyed writes it: each call as it is,
                  -- or each read once a statement, as TableIsolation reads either.
                  v_owner := case when v_type = 'text' then v_column else '(' || v_column || ')::text' end;
                  foreach v_scope in array array['levee_scope()', $s$split_part(levee_scope(), ':'::text, 1)$s$] loop
                    if v_using in ('(levee_platform() OR (' || v_owner || $s$ = (NULLIF($s$ || v_scope || $s$, ''::text) COLLATE "C")))$s$,
                        '(( SELECT levee_platform() AS levee_platform) OR (' || v_owner || $s$ = (( SELECT NULLIF($s$ || v_scope || $s$, ''::text) AS "nullif") COLLATE "C")))$s$) then
                      return v_scope like E'%split\\_part(%';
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
                {{Unended(schema, "p_home")}}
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
            -- p_connection's grant retired: recorded whatever the provider, and every grant kept of it forgotten, in the caller's
            -- transaction (a row's removal, or its partition's ending).
            create or replace function {{schema}}.levee_oauth_grant_retire_connection(p_connection text) returns void language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                insert into {{schema}}.{{OAuthRetiredTable}} (connection, at) values (p_connection, clock_timestamp()) on conflict do nothing;
                update {{schema}}.{{OAuthGrantTable}} r set consent = r.consent + 1, generation = r.consent + 1, pending = null, state = 'none',
                    access_token = null, access_until = null, refresh_token = null, claim = null, claimed_until = null, ended_claim = null,
                    pending_staged = false, staged = null, staged_access = null, staged_access_until = null, staged_refresh = null, staged_until = null,
                    updated_at = clock_timestamp()
                  where r.connection = p_connection;
                -- Only tidied: an attempt begun before this retirement can't finish (its grant's consent moved on), so none is waited for.
                delete from {{schema}}.{{OAuthAttemptTable}} a where a.ctid in
                  (select x.ctid from {{schema}}.{{OAuthAttemptTable}} x where x.connection = p_connection for update skip locked);
              end $$;
            revoke all on function {{schema}}.levee_oauth_grant_retire_connection(text) from public;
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
                perform {{schema}}.levee_oauth_grant_retire_connection(v_connection);
                return null;
              end $$;
            -- The code recorded and a consent's turn taken, in one commit, with the home its tokens are sealed under: no turn when
            -- the code was recorded before, in any scope.
            -- The code recorded and a turn taken on the grant already held, for a consent begun by the app or by its attempt.
            create or replace function {{schema}}.levee_oauth_consent_turn(p_home text, p_partitioned boolean, p_provider text, p_connection text, p_digest bytea,
              p_staged boolean)
              returns table (turn bigint, home text) language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_turn bigint;
              declare g {{schema}}.{{OAuthGrantTable}};
              begin
                -- The grant held before the code is recorded: every writer takes the grant, then an attempt, then a code.
                g := {{schema}}.levee_oauth_grant_held(p_home, p_partitioned, p_provider, p_connection, true);
                insert into {{schema}}.{{OAuthCodeTable}} (provider, digest, scope, connection, at)
                  values (p_provider, p_digest, p_home, p_connection, clock_timestamp())
                  on conflict do nothing;
                if not found then
                  return query select null::bigint, p_home;
                  return;
                end if;
                -- Retired: the code stays spent, and no turn is taken; no home tells it from a code delivered before.
                if {{schema}}.levee_oauth_grant_gone(p_connection) then
                  return query select null::bigint, null::text;
                  return;
                end if;
                -- A newer turn supersedes a consent still waiting for the app's decision; whether this one waits is kept with it.
                update {{schema}}.{{OAuthGrantTable}} r set consent = r.consent + 1, pending = r.consent + 1, pending_staged = p_staged,
                    staged = null, staged_access = null, staged_access_until = null, staged_refresh = null, staged_until = null, updated_at = clock_timestamp()
                  where r.provider = p_provider and r.connection = p_connection
                  returning r.pending into v_turn;
                return query select v_turn, p_home;
              end $$;
            create or replace function {{schema}}.levee_oauth_consent_begin(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
              p_digest bytea)
              returns table (turn bigint, home text) language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_home text;
              declare v_partitioned boolean;
              begin
                select h.home, h.partitioned into v_home, v_partitioned from {{schema}}.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
                {{Unended(schema, "v_home")}}
                return query select t.turn, t.home
                  from {{schema}}.levee_oauth_consent_turn(v_home, v_partitioned, p_provider, format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant), p_digest, false) t;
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
                -- A turn taken to wait for the app's decision is kept only as one: never sent before the app confirms it.
                if g.pending_staged then
                  return false;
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
                -- A consent held as none (0) is no consent, answered as one never made while none stands.
                if p_generation is not null and coalesce(g.generation, 0) <> p_generation then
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
                -- Only tidied: an attempt begun before this disconnect can't finish (the consent below moves on), so none is waited for.
                delete from {{schema}}.{{OAuthAttemptTable}} a where a.ctid in
                  (select x.ctid from {{schema}}.{{OAuthAttemptTable}} x where x.provider = p_provider and x.connection = v_connection for update skip locked);
                -- Retired stays retired: a disconnect never makes a grant its row no longer names consentable again.
                if {{schema}}.levee_oauth_grant_gone(v_connection) then
                  return;
                end if;
                update {{schema}}.{{OAuthGrantTable}} r set consent = r.consent + 1, generation = r.consent + 1, pending = null, state = 'none',
                    access_token = null, access_until = null, refresh_token = null, claim = null, claimed_until = null, ended_claim = null,
                    pending_staged = false, staged = null, staged_access = null, staged_access_until = null, staged_refresh = null, staged_until = null,
                    updated_at = clock_timestamp()
                  where r.provider = p_provider and r.connection = v_connection;
              end $$;
            {{OAuthConsentDecisions(schema)}}
            -- A consent begun, in the operation's own transaction, the grant never held: kept as the one attempt waiting for the
            -- grant's callback, in place of any begun before; false where the row's grant was retired. A person's consent for a holder
            -- (p_consenting) keeps the sign-in and the access word it was begun under.
            create or replace function {{schema}}.levee_oauth_attempt_begin(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
              p_row_holder text, p_id uuid, p_digest bytea, p_subject text, p_client_id text, p_redirect_uri text, p_verifier bytea, p_until timestamptz,
              p_consenting boolean, p_session text, p_access text)
              returns boolean language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_home text;
              declare v_partitioned boolean;
              declare v_connection text := format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
              begin
                if p_consenting is null or (p_consenting and (p_session is null or p_access is null)) or (not p_consenting and (p_session is not null or p_access is not null)) then
                  raise exception 'A consent''s attempt for a holder keeps its sign-in and access word, and an ordinary one neither' using errcode = '22023';
                end if;
                select h.home, h.partitioned into v_home, v_partitioned from {{schema}}.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
                {{Unended(schema, "v_home")}}
                -- Read, never held: a begin's transaction is the operation's, and a send later in it takes the grant beside.
                if exists (select 1 from {{schema}}.{{OAuthGrantTable}} r where r.provider = p_provider and r.connection = v_connection
                           and (r.scope is distinct from v_home or r.partitioned is distinct from v_partitioned)) then
                  raise exception 'A connection''s OAuth grant is kept under the scope its row was first kept in, not %', v_home
                    using errcode = '{{GrantElsewhereState}}';
                end if;
                if {{schema}}.levee_oauth_grant_gone(v_connection) then
                  return false;
                end if;
                -- The grant's consent as it stands now: a disconnect, or another consent, committed after this read ends the attempt.
                insert into {{schema}}.{{OAuthAttemptTable}} (provider, connection, schema_name, table_name, row_key, grant_id, row_holder, consent, id, scope, digest,
                    subject, holder, client_id, redirect_uri, verifier, until, consenting, session, access)
                  values (p_provider, v_connection, p_schema, p_table, p_key, p_grant, p_row_holder,
                    coalesce((select r.consent from {{schema}}.{{OAuthGrantTable}} r where r.provider = p_provider and r.connection = v_connection), 0),
                    p_id, p_scope, p_digest, p_subject,
                    coalesce(current_setting('levee.holder', true), ''), p_client_id, p_redirect_uri, p_verifier, p_until, p_consenting, p_session, p_access)
                  on conflict (provider, connection) do update set row_holder = excluded.row_holder, consent = excluded.consent, id = excluded.id, scope = excluded.scope, digest = excluded.digest, subject = excluded.subject,
                    holder = excluded.holder, client_id = excluded.client_id, redirect_uri = excluded.redirect_uri, verifier = excluded.verifier, until = excluded.until,
                    consenting = excluded.consenting, session = excluded.session, access = excluded.access;
                return true;
              end $$;
            -- 0.20's begin, for a Host of it still running through the upgrade: an ordinary attempt.
            create or replace function {{schema}}.levee_oauth_attempt_begin(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
              p_row_holder text, p_id uuid, p_digest bytea, p_subject text, p_client_id text, p_redirect_uri text, p_verifier bytea, p_until timestamptz)
              returns boolean language sql security definer set search_path = {{schema}}, pg_temp
              as $$ select {{schema}}.levee_oauth_attempt_begin(p_scope, p_provider, p_schema, p_table, p_key, p_grant, p_row_holder, p_id, p_digest, p_subject,
                p_client_id, p_redirect_uri, p_verifier, p_until, false, null, null) $$;
            -- The attempt a callback's state names, as its caller may finish it: begun in the transaction's own scope, by
            -- p_subject, holding the transaction's holder, consenting or not as it's asked, under the sign-in and access word it was
            -- begun under, and not ended. Nothing consumed; no row where none is.
            create or replace function {{schema}}.levee_oauth_attempt_read(p_scope text, p_provider text, p_digest bytea, p_subject text, p_consenting boolean,
              p_session text, p_access text)
              returns table (database text, schema_name text, table_name text, row_key uuid, grant_id uuid, row_holder text, id uuid, client_id text,
                redirect_uri text, verifier bytea, until timestamptz)
              language plpgsql stable security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_scope text := {{schema}}.levee_oauth_grant_scope(p_scope);
              begin
                return query select current_database()::text, a.schema_name, a.table_name, a.row_key, a.grant_id, a.row_holder, a.id, a.client_id,
                    a.redirect_uri, a.verifier, a.until
                  from {{schema}}.{{OAuthAttemptTable}} a
                  where a.provider = p_provider and a.digest = p_digest and a.scope = v_scope and a.subject = p_subject
                    and a.holder = coalesce(current_setting('levee.holder', true), '') and a.until > clock_timestamp()
                    and a.consenting = coalesce(p_consenting, false) and a.session is not distinct from p_session and a.access is not distinct from p_access;
              end $$;
            -- 0.20's read, for a Host of it still running through the upgrade: an ordinary attempt alone.
            create or replace function {{schema}}.levee_oauth_attempt_read(p_scope text, p_provider text, p_digest bytea, p_subject text)
              returns table (database text, schema_name text, table_name text, row_key uuid, grant_id uuid, row_holder text, id uuid, client_id text,
                redirect_uri text, verifier bytea, until timestamptz)
              language sql stable security definer set search_path = {{schema}}, pg_temp
              as $$ select * from {{schema}}.levee_oauth_attempt_read(p_scope, p_provider, p_digest, p_subject, false, null, null) $$;
            -- A callback's attempt finished, with the grant held: still the one waiting (p_id), the caller's, as it was begun, not
            -- ended, so taken; then its code recorded and a turn taken, in the one commit, so a disconnect is before it (no attempt) or
            -- fences its turn, the turn kept to wait for the app's decision where p_staged. No turn and a home: the attempt wasn't
            -- there to take, or its code was delivered before; no home: retired. Busy: another transaction holds it, so nothing was
            -- taken and the same callback may come again.
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_oauth_attempt_finish(text, text, text, text, uuid, uuid, uuid, timestamptz, text, bytea)') is not null
                  and pg_catalog.pg_get_function_result(to_regprocedure('{{schema}}.levee_oauth_attempt_finish(text, text, text, text, uuid, uuid, uuid, timestamptz, text, bytea)')) not like '%busy%' then
                drop function {{schema}}.levee_oauth_attempt_finish(text, text, text, text, uuid, uuid, uuid, timestamptz, text, bytea);
              end if;
            end $levee$;
            create or replace function {{schema}}.levee_oauth_attempt_finish(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
              p_id uuid, p_until timestamptz, p_subject text, p_digest bytea, p_consenting boolean, p_session text, p_access text, p_staged boolean)
              returns table (turn bigint, home text, taken boolean, busy boolean) language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_home text;
              declare v_partitioned boolean;
              declare v_connection text := format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
              declare g {{schema}}.{{OAuthGrantTable}};
              begin
                -- A holder's consent is always the app's to decide on: never sent before it's confirmed.
                if p_staged is null or (coalesce(p_consenting, false) and not p_staged) then
                  raise exception 'A consent for a holder is finished pending the app''s decision' using errcode = '22023';
                end if;
                select h.home, h.partitioned into v_home, v_partitioned from {{schema}}.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
                g := {{schema}}.levee_oauth_grant_held(v_home, v_partitioned, p_provider, v_connection, true);
                -- Never waited for under the grant: one a begin is replacing, its transaction open, is busy, not ended, since it stands
                -- again where that begin rolls back.
                begin
                  delete from {{schema}}.{{OAuthAttemptTable}} a where a.ctid in
                    (select x.ctid from {{schema}}.{{OAuthAttemptTable}} x
                     where x.provider = p_provider and x.connection = v_connection and x.id = p_id and x.until = p_until and x.scope = p_scope
                       and x.subject = p_subject and x.holder = coalesce(current_setting('levee.holder', true), '') and x.until > clock_timestamp()
                       and x.consent = g.consent
                       and x.consenting = coalesce(p_consenting, false) and x.session is not distinct from p_session and x.access is not distinct from p_access
                     for update nowait);
                exception when lock_not_available then
                  return query select null::bigint, v_home, false, true;
                  return;
                end;
                if not found then
                  return query select null::bigint, v_home, false, false;
                  return;
                end if;
                return query select t.turn, t.home, true, false from {{schema}}.levee_oauth_consent_turn(v_home, v_partitioned, p_provider, v_connection, p_digest, p_staged) t;
              end $$;
            -- 0.20's finish, for a Host of it still running through the upgrade: an ordinary attempt, its consent kept as it's exchanged.
            create or replace function {{schema}}.levee_oauth_attempt_finish(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
              p_id uuid, p_until timestamptz, p_subject text, p_digest bytea)
              returns table (turn bigint, home text, taken boolean, busy boolean) language sql security definer set search_path = {{schema}}, pg_temp
              as $$ select * from {{schema}}.levee_oauth_attempt_finish(p_scope, p_provider, p_schema, p_table, p_key, p_grant, p_id, p_until, p_subject, p_digest,
                false, null, null, false) $$;
            revoke all on function {{schema}}.levee_oauth_consent_turn(text, boolean, text, text, bytea, boolean) from public;
            revoke all on function {{schema}}.levee_oauth_grant_scope(text) from public;
            revoke all on function {{schema}}.levee_oauth_grant_kind(text, text) from public;
            revoke all on function {{schema}}.levee_oauth_grant_home(text, text, text) from public;
            revoke all on function {{schema}}.levee_oauth_grant_held(text, boolean, text, text, boolean) from public;
            revoke all on function {{schema}}.levee_oauth_grant_gone(text) from public;
            revoke all on function {{schema}}.levee_oauth_grant_retire() from public;
            revoke all on function {{schema}}.levee_oauth_sweep() from public;
            {{string.Join("\n", OAuthGrantFunctions(schema).Concat(OAuthAttemptFunctions(schema)).Concat(OAuthConsentFunctions(schema)).Concat(OAuthContinueFunctions(schema)).Select(f => $"revoke all on function {f} from public;"))}}
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", OAuthGrantFunctions(schema))}} to %I', {{schema}}.levee_runtime());
                execute format('grant execute on function {{string.Join(", ", OAuthAttemptFunctions(schema))}} to %I', {{schema}}.levee_runtime());
                execute format('grant execute on function {{string.Join(", ", OAuthConsentFunctions(schema))}} to %I', {{schema}}.levee_runtime());
                execute format('grant execute on function {{string.Join(", ", OAuthContinueFunctions(schema))}} to %I', {{schema}}.levee_runtime());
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

    /// <summary>What the runtime role begins and finishes a consent's attempt through (0.17): nothing else of its table.</summary>
    internal static string[] OAuthAttemptFunctions(string schema) =>
    [
        $"{schema}.levee_oauth_attempt_begin(text, text, text, text, uuid, uuid, text, uuid, bytea, text, text, text, bytea, timestamptz)",
        $"{schema}.levee_oauth_attempt_read(text, text, bytea, text)",
        $"{schema}.levee_oauth_attempt_finish(text, text, text, text, uuid, uuid, uuid, timestamptz, text, bytea)",
    ];

    /// <summary>
    /// What the runtime role stages, decides on and reads a consent the app decides on through, and begins and finishes a
    /// holder's consent through (0.21): granted apart, so grants run against an installation not yet upgraded still apply.
    /// </summary>
    internal static string[] OAuthConsentFunctions(string schema) =>
    [
        $"{schema}.levee_oauth_consent_stage(text, text, text, text, uuid, uuid, bigint, bytea, interval, bytea, interval)",
        $"{schema}.levee_oauth_consent_confirm(text, text, text, text, uuid, uuid, bigint)",
        $"{schema}.levee_oauth_consent_reject(text, text, text, text, uuid, uuid, bigint)",
        $"{schema}.levee_oauth_grant_generation(text, text, text, text, uuid, uuid)",
        $"{schema}.levee_oauth_staged_read(text, text, text, text, uuid, uuid, bigint)",
        $"{schema}.levee_oauth_staged_hand(text, text, text, text, uuid, uuid, bigint)",
        $"{schema}.levee_oauth_attempt_begin(text, text, text, text, uuid, uuid, text, uuid, bytea, text, text, text, bytea, timestamptz, boolean, text, text)",
        $"{schema}.levee_oauth_attempt_read(text, text, bytea, text, boolean, text, text)",
        $"{schema}.levee_oauth_attempt_finish(text, text, text, text, uuid, uuid, uuid, timestamptz, text, bytea, boolean, text, text, boolean)",
    ];

    /// <summary>What the runtime role confirms a consent continuing the one it replaces through (0.22): granted apart, as 0.21's are.</summary>
    internal static string[] OAuthContinueFunctions(string schema) =>
    [
        $"{schema}.levee_oauth_consent_confirm(text, text, text, text, uuid, uuid, bigint, bigint)",
    ];

    /// <summary>
    /// A consent the app decides on (0.21.0): staged beside the consent that stands, confirmed in the app's own transaction,
    /// rejected beside it, and read for its one look at who consented; and the generation that stands, read. Each holds itself to
    /// its transaction's scope as every writer of a grant does, and sees a retirement committed while it waited.
    /// </summary>
    private static string OAuthConsentDecisions(string schema) => $$"""
            -- A consent's tokens kept as turn p_turn's pending generation, beside the ones sent, while that turn is the one pending
            -- and was taken to be staged; acknowledged, and not written again, once it was. Forgotten p_lifetime after, by the store's clock.
            create or replace function {{schema}}.levee_oauth_consent_stage(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
              p_turn bigint, p_access bytea, p_left interval, p_refresh bytea, p_lifetime interval)
              returns boolean language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_home text;
              declare v_partitioned boolean;
              declare v_connection text := format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
              declare g {{schema}}.{{OAuthGrantTable}};
              begin
                if p_lifetime is null or p_lifetime <= interval '0' then
                  raise exception 'A staged consent is kept for a lifetime' using errcode = '22023';
                end if;
                select h.home, h.partitioned into v_home, v_partitioned from {{schema}}.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
                g := {{schema}}.levee_oauth_grant_held(v_home, v_partitioned, p_provider, v_connection, false);
                if g.connection is null or {{schema}}.levee_oauth_grant_gone(v_connection) then
                  return false;
                end if;
                if g.pending is distinct from p_turn then
                  return g.staged is not distinct from p_turn;
                end if;
                if not g.pending_staged then
                  return false;
                end if;
                update {{schema}}.{{OAuthGrantTable}} r set pending = null, pending_staged = false, staged = p_turn, staged_access = p_access,
                    staged_access_until = case when p_access is not null and p_left is not null then statement_timestamp() + p_left end,
                    staged_refresh = p_refresh, staged_until = clock_timestamp() + p_lifetime, updated_at = clock_timestamp()
                  where r.provider = p_provider and r.connection = v_connection;
                return true;
              end $$;
            -- Turn p_turn's pending generation made the one that stands, in the caller's transaction, with the row held: its tokens the
            -- ones sent from now, every refresh claimed under the one before let go, and a send of it fenced by the generation.
            -- 'superseded' where it's no longer pending, or its lifetime passed by the store's clock once the row is held. Where the
            -- app declares it continues consent p_continues (0.22.0), that must be the one that stands, a consent (none disconnected,
            -- retired or never made): it is the one that stood as this turn was taken, since a newer turn, a disconnect or a
            -- retirement clears what's staged, and an older turn's end is refused while this one is pending. Otherwise
            -- 'discontinued', nothing written; continued, the new generation keeps the replaced one's line.
            create or replace function {{schema}}.levee_oauth_consent_confirm(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
              p_turn bigint, p_continues bigint)
              returns text language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_home text;
              declare v_partitioned boolean;
              declare v_connection text := format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
              declare g {{schema}}.{{OAuthGrantTable}};
              begin
                select h.home, h.partitioned into v_home, v_partitioned from {{schema}}.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
                g := {{schema}}.levee_oauth_grant_held(v_home, v_partitioned, p_provider, v_connection, false);
                if g.connection is null or {{schema}}.levee_oauth_grant_gone(v_connection) or g.staged is distinct from p_turn or g.staged_until <= clock_timestamp() then
                  return 'superseded';
                end if;
                if p_continues is not null and (g.generation is distinct from p_continues or g.generation = 0 or g.state = 'none') then
                  return 'discontinued';
                end if;
                update {{schema}}.{{OAuthGrantTable}} r set generation = p_turn, issuance = r.issuance + 1, state = 'connected',
                    access_token = r.staged_access, access_until = r.staged_access_until, refresh_token = r.staged_refresh,
                    claim = null, claimed_until = null, ended_claim = null,
                    staged = null, staged_access = null, staged_access_until = null, staged_refresh = null, staged_until = null,
                    line = case when p_continues is null then r.line when r.line_of = r.generation then r.line else r.generation end,
                    line_of = case when p_continues is null then r.line_of else p_turn end,
                    updated_at = clock_timestamp()
                  where r.provider = p_provider and r.connection = v_connection;
                return 'confirmed';
              end $$;
            -- 0.21's confirm, for a Host of it still running through the upgrade: a confirm continuing nothing.
            create or replace function {{schema}}.levee_oauth_consent_confirm(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
              p_turn bigint)
              returns boolean language sql security definer set search_path = {{schema}}, pg_temp
              as $$ select {{schema}}.levee_oauth_consent_confirm(p_scope, p_provider, p_schema, p_table, p_key, p_grant, p_turn, null) = 'confirmed' $$;
            -- Turn p_turn's pending generation forgotten, where it's still the one pending; nothing else.
            create or replace function {{schema}}.levee_oauth_consent_reject(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
              p_turn bigint)
              returns void language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_home text;
              declare v_partitioned boolean;
              declare v_connection text := format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
              declare g {{schema}}.{{OAuthGrantTable}};
              begin
                select h.home, h.partitioned into v_home, v_partitioned from {{schema}}.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
                g := {{schema}}.levee_oauth_grant_held(v_home, v_partitioned, p_provider, v_connection, false);
                update {{schema}}.{{OAuthGrantTable}} r set staged = null, staged_access = null, staged_access_until = null, staged_refresh = null,
                    staged_until = null, updated_at = clock_timestamp()
                  where r.provider = p_provider and r.connection = v_connection and r.staged = p_turn;
              end $$;
            -- The generation that stands, as the caller's transaction reads it: 0 where the grant was never consented to. Nothing held.
            create or replace function {{schema}}.levee_oauth_grant_generation(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid)
              returns bigint language plpgsql stable security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_home text;
              declare v_partitioned boolean;
              declare v_generation bigint;
              begin
                select h.home, h.partitioned into v_home, v_partitioned from {{schema}}.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
                select r.generation into v_generation from {{schema}}.{{OAuthGrantTable}} r
                  where r.provider = p_provider and r.connection = format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
                if found and not exists (select 1 from {{schema}}.{{OAuthGrantTable}} r
                    where r.provider = p_provider and r.connection = format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant)
                      and r.scope = v_home and r.partitioned = v_partitioned) then
                  raise exception 'A connection''s OAuth grant is kept under the scope its row was first kept in, not %', v_home
                    using errcode = '{{GrantElsewhereState}}';
                end if;
                return coalesce(v_generation, 0);
              end $$;
            -- Turn p_turn's pending access token, for its reads of who consented, while it's pending and live by the store's clock
            -- once the row is held; nothing where it isn't. Nothing written.
            create or replace function {{schema}}.levee_oauth_staged_read(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
              p_turn bigint)
              returns table (home text, access_token bytea) language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_home text;
              declare v_partitioned boolean;
              declare v_connection text := format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
              declare v_now timestamptz;
              declare g {{schema}}.{{OAuthGrantTable}};
              begin
                select h.home, h.partitioned into v_home, v_partitioned from {{schema}}.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
                g := {{schema}}.levee_oauth_grant_held(v_home, v_partitioned, p_provider, v_connection, false);
                v_now := clock_timestamp();
                if g.connection is null or {{schema}}.levee_oauth_grant_gone(v_connection) or g.staged is distinct from p_turn or g.staged_until <= v_now
                    or g.staged_access is null or g.staged_access_until <= v_now then
                  return;
                end if;
                return query select v_home, g.staged_access;
              end $$;
            -- Whether turn p_turn is still pending as its read is handed to the wire, the row held until the caller's transaction ends.
            create or replace function {{schema}}.levee_oauth_staged_hand(p_scope text, p_provider text, p_schema text, p_table text, p_key uuid, p_grant uuid,
              p_turn bigint)
              returns boolean language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              declare v_home text;
              declare v_partitioned boolean;
              declare v_connection text := format('%s.%s/%s/%s', p_schema, p_table, p_key, p_grant);
              declare g {{schema}}.{{OAuthGrantTable}};
              begin
                select h.home, h.partitioned into v_home, v_partitioned from {{schema}}.levee_oauth_grant_home(p_scope, p_schema, p_table) h;
                g := {{schema}}.levee_oauth_grant_held(v_home, v_partitioned, p_provider, v_connection, false);
                return g.connection is not null and not {{schema}}.levee_oauth_grant_gone(v_connection) and g.staged is not distinct from p_turn
                  and g.staged_until > clock_timestamp();
              end $$;
            -- Consents no one decided on past their lifetime, and attempts past theirs, forgotten: a platform transaction's alone, as
            -- Levee's own sweeps run it.
            create or replace function {{schema}}.levee_oauth_sweep() returns void language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              begin
                if not {{schema}}.levee_platform() then
                  raise exception 'Consents and attempts past their lifetime are swept across every scope, by a platform transaction' using errcode = '42501';
                end if;
                update {{schema}}.{{OAuthGrantTable}} r set staged = null, staged_access = null, staged_access_until = null, staged_refresh = null, staged_until = null
                  where r.staged is not null and r.staged_until <= clock_timestamp();
                delete from {{schema}}.{{OAuthAttemptTable}} a where a.until <= clock_timestamp();
              end $$;
            """;
}
