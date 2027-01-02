namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>Each subject whose account was ended: no membership is made for it again.</summary>
    internal const string SubjectEndedTable = "levee_subject_ended";

    /// <summary>
    /// Where an account's ending took away its subject's top role, each judged as its write commits and removed then: no row
    /// outlives the transaction that wrote it.
    /// </summary>
    internal const string SubjectEndingPlaceTable = "levee_subject_ending_place";

    /// <summary>What raises a membership made for a subject whose account was ended, classified as <see cref="LeveeErrors.AccountEnded"/>.</summary>
    internal const string AccountEndedState = "LVU01";

    /// <summary>
    /// What refuses the COMMIT of a write that ended a subject's memberships without its identity provider's ending of the account
    /// beside them: unclassified, so the caller is answered <c>internal</c> and the log says why.
    /// </summary>
    internal const string AccountUnendedState = "LVU02";

    /// <summary>How long an account's ending waits for each thing it holds before it's answered as contention, in seconds.</summary>
    internal const int AccountEndingWait = 10;

    /// <summary>The functions the runtime role ends a subject's memberships through.</summary>
    internal static string[] AccountEndingFunctions(string schema) => [$"{schema}.levee_subject_end(text)"];

    /// <summary>
    /// An account ended by its person (0.37.0). The subject's record, which every membership made from then on is refused by,
    /// read after its lock by a trigger on both membership tables, so each way in (a grant, an acceptance, a founding, the Tool's)
    /// holds to it, a Host of a release before included; the ending of the subject's memberships of every partition and parent,
    /// in the write's transaction; and, as it commits, the judgment of every partition and parent it took the top role from, and
    /// the check that the identity provider's ending of the account commits with it.
    /// </summary>
    private static string AccountEnding(string schema) => $$"""
            create table if not exists {{schema}}.{{SubjectEndedTable}} (
              subject text primary key check (subject <> ''),
              ended_at timestamptz not null default now()
            );
            revoke all on table {{schema}}.{{SubjectEndedTable}} from public;
            create table if not exists {{schema}}.{{SubjectEndingPlaceTable}} (
              subject text not null,
              level text not null check (level in ('partition', 'parent')),
              place text not null,
              top text not null,
              primary key (subject, level, place)
            );
            revoke all on table {{schema}}.{{SubjectEndingPlaceTable}} from public;
            -- The advisory lock p_name, shared or not, polled and never queued: a holder waiting on this transaction in-process is
            -- a wait Postgres sees no cycle in, so past the account's wait it's contention.
            create or replace function {{schema}}.levee_lock_polled(p_name text, p_shared boolean) returns void language plpgsql volatile
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_key bigint := hashtextextended(p_name, 0);
              declare v_until timestamptz := clock_timestamp() + interval '{{AccountEndingWait}} seconds';
              declare v_wait double precision := 0.005;
              begin
                while not (case when p_shared then pg_try_advisory_xact_lock_shared(v_key) else pg_try_advisory_xact_lock(v_key) end) loop
                  if clock_timestamp() >= v_until then
                    raise exception 'An account''s ending waited on % past % seconds', p_name, {{AccountEndingWait}} using errcode = '55P03';
                  end if;
                  perform pg_sleep(v_wait);
                  v_wait := least(v_wait * 2, 0.1);
                end loop;
              end $$;
            -- Every membership made, as its row is inserted (an upsert's too), after the partition's or parent's turn the way in took:
            -- the subject's lock shared, which an account's ending takes exclusively, then its record read in a statement of its own,
            -- so a way in that waited on the ending finds it. At read committed alone, where that statement sees what committed.
            create or replace function {{schema}}.levee_membership_unended() returns trigger language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if current_setting('transaction_isolation') <> 'read committed' then
                  raise exception 'A membership is made in a transaction at read committed' using errcode = '25001';
                end if;
                perform pg_advisory_xact_lock_shared(hashtextextended('levee_account:' || new.subject, 0));
                if exists (select 1 from {{schema}}.{{SubjectEndedTable}} e where e.subject = new.subject) then
                  raise exception 'The account of % was ended', new.subject using errcode = '{{AccountEndedState}}';
                end if;
                return new;
              end $$;
            drop trigger if exists {{MembershipTable}}_unended on {{schema}}.{{MembershipTable}};
            create trigger {{MembershipTable}}_unended before insert on {{schema}}.{{MembershipTable}}
              for each row execute function {{schema}}.levee_membership_unended();
            drop trigger if exists {{ParentMembershipTable}}_unended on {{schema}}.{{ParentMembershipTable}};
            create trigger {{ParentMembershipTable}}_unended before insert on {{schema}}.{{ParentMembershipTable}}
              for each row execute function {{schema}}.levee_membership_unended();
            -- The calling person's memberships ended, every partition's and parent's, in their own write: the subject's record written,
            -- each place they held p_top recorded for the judgment at COMMIT, each partition's generation moved, and every kept read's
            -- where a parent's went. Its holds, each polled: every partition's fence shared, then its mapping's lock shared (as a
            -- founding takes it), so an ending holding one exclusively is waited for, never raced; then the parents' turns (one a
            -- write at a parent's level holds from its pin first), then the partitions', each in key order; then the subject's lock,
            -- after which no membership of theirs commits. What committed meanwhile is read again, and taken at once or it's
            -- contention. A row a write of theirs pinned is waited for up to the same bound.
            create or replace function {{schema}}.levee_subject_end(p_top text) returns void language plpgsql volatile security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_lock_timeout text := current_setting('lock_timeout');
              declare v_subject text := coalesce(current_setting('levee.subject', true), '');
              declare v_partitions text[];
              declare v_parents text[];
              declare v_key text;
              declare v_roles text[];
              declare v_parent_moved boolean := false;
              begin
                if v_subject = '' or coalesce(current_setting('levee.platform', true), '') = 'on' or coalesce(current_setting('levee.system', true), '') = 'on'
                   or coalesce(current_setting('levee.guest', true), '') <> '' or coalesce(current_setting('levee.caller_scope', true), '') <> ''
                   or coalesce(current_setting('levee.caller_holder', true), '') <> '' then
                  raise exception 'An account is ended by its person''s own call' using errcode = '42501';
                end if;
                if current_setting('transaction_read_only') = 'on' then
                  raise exception 'An account is ended in a write' using errcode = '25006';
                end if;
                -- Each look after a lock reads what committed while it waited, which a transaction's one snapshot wouldn't.
                if current_setting('transaction_isolation') <> 'read committed' then
                  raise exception 'An account is ended in a transaction at read committed' using errcode = '25001';
                end if;
                select coalesce(array_agg(m.partition order by m.partition collate "C"), '{}') into v_partitions
                  from {{schema}}.{{MembershipTable}} m where m.subject = v_subject;
                select coalesce(array_agg(g.parent order by g.parent collate "C"), '{}') into v_parents
                  from {{schema}}.{{ParentMembershipTable}} g where g.subject = v_subject;
                foreach v_key in array v_partitions loop
                  perform {{schema}}.levee_lock_polled('{{PartitionEndedTable}}:' || v_key, true);
                end loop;
                foreach v_key in array v_partitions loop
                  perform {{schema}}.levee_lock_polled('{{ScopeParentTable}}:' || v_key, true);
                end loop;
                foreach v_key in array v_parents loop
                  perform {{schema}}.levee_lock_polled('{{ParentMembershipTable}}:' || v_key, false);
                end loop;
                foreach v_key in array v_partitions loop
                  perform {{schema}}.levee_lock_polled('{{MembershipTable}}:' || v_key, false);
                end loop;
                perform {{schema}}.levee_lock_polled('levee_account:' || v_subject, false);
                for v_key in select m.partition from {{schema}}.{{MembershipTable}} m where m.subject = v_subject and not (m.partition = any (v_partitions)) loop
                  if not (pg_try_advisory_xact_lock_shared(hashtextextended('{{PartitionEndedTable}}:' || v_key, 0))
                      and pg_try_advisory_xact_lock_shared(hashtextextended('{{ScopeParentTable}}:' || v_key, 0))
                      and pg_try_advisory_xact_lock(hashtextextended('{{MembershipTable}}:' || v_key, 0))) then
                    raise exception 'A membership of the account was made in % as its ending began', v_key using errcode = '55P03';
                  end if;
                  v_partitions := v_partitions || v_key;
                end loop;
                for v_key in select g.parent from {{schema}}.{{ParentMembershipTable}} g where g.subject = v_subject and not (g.parent = any (v_parents)) loop
                  if not pg_try_advisory_xact_lock(hashtextextended('{{ParentMembershipTable}}:' || v_key, 0)) then
                    raise exception 'A membership of the account was made at % as its ending began', v_key using errcode = '55P03';
                  end if;
                  v_parents := v_parents || v_key;
                end loop;
                if coalesce(p_top, '') = '' and (exists (select 1 from {{schema}}.{{MembershipTable}} m where m.subject = v_subject)
                    or exists (select 1 from {{schema}}.{{ParentMembershipTable}} g where g.subject = v_subject)) then
                  raise exception 'An account holding memberships is ended naming the top role' using errcode = '22023',
                    hint = 'Fix: declare the roles where the app composes, o.Membership(m => m.Role("<YourTopRole>", ...)).';
                end if;
                insert into {{schema}}.{{SubjectEndedTable}} (subject) values (v_subject) on conflict do nothing;
                -- A row a write of theirs pinned waits no longer than the account's wait, or the transaction's own where shorter.
                perform set_config('lock_timeout', (extract(epoch from least(coalesce(nullif(v_lock_timeout::interval, interval '0'),
                  interval '{{AccountEndingWait}} seconds'), interval '{{AccountEndingWait}} seconds')) * 1000)::bigint::text, true);
                foreach v_key in array v_partitions loop
                  v_roles := null;
                  delete from {{schema}}.{{MembershipTable}} m where m.partition = v_key and m.subject = v_subject returning m.declared_roles into v_roles;
                  continue when v_roles is null;
                  if p_top = any (v_roles) then
                    insert into {{schema}}.{{SubjectEndingPlaceTable}} (subject, level, place, top) values (v_subject, 'partition', v_key, p_top) on conflict do nothing;
                  end if;
                  perform {{schema}}.levee_read_generation_count(v_key);
                end loop;
                foreach v_key in array v_parents loop
                  v_roles := null;
                  delete from {{schema}}.{{ParentMembershipTable}} g where g.parent = v_key and g.subject = v_subject returning g.declared_roles into v_roles;
                  continue when v_roles is null;
                  if p_top = any (v_roles) then
                    insert into {{schema}}.{{SubjectEndingPlaceTable}} (subject, level, place, top) values (v_subject, 'parent', v_key, p_top) on conflict do nothing;
                  end if;
                  v_parent_moved := true;
                end loop;
                -- A parent's roles reach every partition under it, so the generation every kept read holds moves.
                if v_parent_moved then
                  perform {{schema}}.levee_read_generation_count('');
                end if;
                perform set_config('lock_timeout', v_lock_timeout, true);
              end $$;
            -- At COMMIT, each place the ending took the top role from: a partition this write ended is passed over; any other keeps a
            -- holder, its own or through its parent as committed now, and a parent one of its own. A parent keeping one leaves every
            -- partition under it one through it, so those need no look of their own.
            create or replace function {{schema}}.levee_subject_ending_held() returns trigger language plpgsql security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                if new.level = 'partition' then
                  if not exists (select 1 from {{schema}}.{{PartitionEndedTable}} e where e.partition = new.place)
                     and not {{schema}}.levee_membership_top_held(new.place, new.top) then
                    raise exception 'The partition % would have no %', new.place, new.top using errcode = '{{LastOwnerState}}';
                  end if;
                elsif not exists (select 1 from {{schema}}.{{ParentMembershipTable}} g where g.parent = new.place and new.top = any (g.declared_roles)) then
                  raise exception 'The parent % would have no %', new.place, new.top using errcode = '{{LastOwnerState}}';
                end if;
                delete from {{schema}}.{{SubjectEndingPlaceTable}} p where p.subject = new.subject and p.level = new.level and p.place = new.place;
                return null;
              end $$;
            drop trigger if exists {{SubjectEndingPlaceTable}}_held on {{schema}}.{{SubjectEndingPlaceTable}};
            create constraint trigger {{SubjectEndingPlaceTable}}_held after insert on {{schema}}.{{SubjectEndingPlaceTable}}
              deferrable initially deferred for each row execute function {{schema}}.levee_subject_ending_held();
            -- At COMMIT, the write that ended a subject's memberships: refused unless the identity provider's ending of the account
            -- (Levee.Identity's, whose module defines the look) commits with it, so no handler that caught its refusal commits half.
            create or replace function {{schema}}.levee_subject_ended_held() returns trigger language plpgsql security definer
              set search_path = {{schema}}, pg_temp
              as $$
              declare v_ended boolean;
              begin
                if to_regprocedure('{{schema}}.levee_identity_account_ended(text)') is not null then
                  execute 'select {{schema}}.levee_identity_account_ended($1)' into v_ended using new.subject;
                end if;
                if not coalesce(v_ended, false) then
                  raise exception 'The account %''s memberships were ended without its identity provider''s ending of it', new.subject
                    using errcode = '{{AccountUnendedState}}';
                end if;
                return null;
              end $$;
            drop trigger if exists {{SubjectEndedTable}}_held on {{schema}}.{{SubjectEndedTable}};
            create constraint trigger {{SubjectEndedTable}}_held after insert on {{schema}}.{{SubjectEndedTable}}
              deferrable initially deferred for each row execute function {{schema}}.levee_subject_ended_held();
            revoke all on function {{schema}}.levee_lock_polled(text, boolean) from public;
            revoke all on function {{schema}}.levee_membership_unended() from public;
            revoke all on function {{schema}}.levee_subject_ending_held() from public;
            revoke all on function {{schema}}.levee_subject_ended_held() from public;
            {{string.Join("\n", AccountEndingFunctions(schema).Select(f => $"revoke all on function {f} from public;"))}}
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", AccountEndingFunctions(schema))}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;
}
