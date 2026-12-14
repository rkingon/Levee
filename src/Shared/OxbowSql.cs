using Oxbow;

namespace Levee;

/// <summary>
/// Oxbow's tables and grants as Levee's owner runs them: one definition, compiled into <c>dotnet levee db</c>, into
/// Levee.Testing and into Levee.Oxbow, so a test's database is granted what the printed grants give and the start checks
/// hold the app to the same.
/// </summary>
/// <remarks>
/// Two roles reach the queue. The app's runtime role only enqueues, in its operation's transaction: it sees and changes
/// only the jobs that transaction inserted, each naming the caller and scope the unit of work set, so its SQL can neither
/// read another tenant's queued work nor queue work that runs as someone else. The jobs role works the queue (Oxbow's
/// worker) and reaches nothing of the app's.
/// </remarks>
internal static class OxbowSql
{
    /// <summary>Who enqueued a job, in its metadata: what the insert policy holds to the transaction's caller, and the worker to the job's args.</summary>
    public const string EnqueuedBy = "levee:by";

    /// <summary>
    /// The call that enqueued a job, in its metadata, kept only under <c>dotnet levee dev</c>: what each attempt's trace is linked
    /// to. A correlation, never trusted for anything else; no policy or key reads it.
    /// </summary>
    public const string Call = "levee:call";

    /// <summary>
    /// The scope a job was authorized in, in its metadata: a scope's key, <c>""</c> for no one's, null for the platform's.
    /// What a cancel is held to; who enqueued it is <see cref="EnqueuedBy"/>'s, which needn't be the same scope.
    /// </summary>
    public const string Target = "levee:target";

    /// <summary>
    /// The holder a job was authorized holding inside <see cref="Target"/> (0.17.0), in its metadata: a holder's key, or null for
    /// none. A row queued before it was kept names none at all, and its run isn't compared by holder.
    /// </summary>
    public const string TargetHolder = "levee:holder";

    /// <summary>Beside <see cref="TargetHolder"/>, <c>"any"</c> where the job was authorized reaching every holder's rows (Holders.Any).</summary>
    public const string TargetHolders = "levee:holders";

    /// <summary>What Oxbow's own cancel leaves on a job's row: its completer turns a run that didn't finish into a cancelled one.</summary>
    public const string CancelRequested = "cancel_attempted_at";

    /// <summary>A job's place in its insert, for the trigger to name a duplicate the inserting role may not see.</summary>
    public const string Mark = "levee:enqueue";

    /// <summary>Where the trigger leaves, for the transaction alone, each duplicate it skipped: <c>mark=id;</c>.</summary>
    public const string Skipped = "levee.oxbow_skipped";

    /// <summary>The SQLSTATE <c>levee_oxbow_hold_attempt</c> raises for an attempt that's no longer the one running.</summary>
    public const string Superseded = "LVJ01";

    // The unit of work's own settings, beside levee.scope and levee.platform: the caller it runs as.
    public const string SubjectSetting = "levee.subject";
    public const string SystemSetting = "levee.system";
    public const string CallerScopeSetting = "levee.caller_scope";
    public const string CallerHolderSetting = "levee.caller_holder";

    /// <summary>
    /// Oxbow's tables, then <see cref="Guard"/>: what <c>dotnet levee db schema --jobs</c> installs. Safe to run again: each of
    /// Oxbow's migrations runs only where the version Oxbow records is below it, so tables at this release's version are
    /// left as they are and older ones are migrated up to it.
    /// </summary>
    public static string Sql => Migrations() + "\n" + Guard();

    private static string Migrations()
    {
        var steps = OxbowSchema.GetMigrations(0).Select(m => m.Sql.Contains("$oxbow$", StringComparison.Ordinal) || m.Sql.Contains("$levee$", StringComparison.Ordinal)
            ? throw new InvalidOperationException($"Oxbow's schema version {m.Version} holds a dollar quote Levee wraps it in.")
            : $"""
                if installed < {m.Version} then
                  -- Oxbow schema version {m.Version}
                  execute $oxbow${m.Sql}$oxbow$;
                end if;
              """);
        // Read dynamically: a plpgsql expression naming the table is planned whole, so a missing one would fail it.
        return $"""
            do $levee$
            declare installed int := 0;
            begin
              if to_regclass('public.oxbow_migration') is not null then
                execute 'select coalesce(max(version), 0) from public.oxbow_migration' into installed;
              end if;
            {string.Join("\n", steps)}
            end $levee$;
            """;
    }

    /// <summary>
    /// What holds the app's role to enqueuing, on Oxbow's installed tables, as the owner: after Oxbow's migrations, wherever
    /// they run (<c>dotnet levee db schema --jobs</c>, the app's own migrations). Safe to run again, so an install from before
    /// it is brought up to date by running it alone (<c>dotnet levee db jobs-guard</c>). Row-level security on the queue is
    /// never forced: its owner, and the functions it owns, see every job.
    /// </summary>
    public static string Guard(string prefix = "oxbow_") => Prefixed(prefix, $"""
        -- Levee: the app's role enqueues, and sees only what its own transaction enqueued
        alter table public.{prefix}job add column if not exists levee_enqueued_in xid8;
        alter table public.{prefix}job alter column levee_enqueued_in set default pg_current_xact_id();
        alter table public.{prefix}job enable row level security;
        alter table public.{prefix}job no force row level security;

        -- Who enqueued a job, as [subject, system, scope, unscoped]: what its stamp says, or, for one of Levee's envelopes queued
        -- before stamps, what the envelope Postgres can read says, under whatever naming its serializer used. A field written
        -- twice under two namings names no one, and neither does a sealed envelope queued before stamps.
        create or replace function public.levee_oxbow_field(args jsonb, name text) returns jsonb
          language sql immutable set search_path = pg_catalog as $$
          select case when jsonb_typeof(args) = 'object'
            then (select case when count(*) = 1 then (array_agg(value))[1] end from jsonb_each(args) where lower(key) = name) end
          $$;
        create or replace function public.levee_oxbow_caller(kind text, args jsonb, metadata jsonb) returns jsonb
          language sql immutable set search_path = pg_catalog, public as $$
          select case
            when metadata ? '{EnqueuedBy}' then jsonb_build_array(metadata -> '{EnqueuedBy}' -> 'subject', metadata -> '{EnqueuedBy}' -> 'system',
              coalesce(metadata -> '{EnqueuedBy}' -> 'scope', 'null'), coalesce(metadata -> '{EnqueuedBy}' -> 'unscoped', 'false'))
            when kind in ('levee_operation', 'levee_process') and jsonb_typeof(args) = 'object' then jsonb_build_array(
              public.levee_oxbow_field(args, 'subject'), public.levee_oxbow_field(args, 'system'),
              coalesce(public.levee_oxbow_field(args, 'scope'), 'null'), coalesce(public.levee_oxbow_field(args, 'unscoped'), 'false'))
          end
          $$;
        revoke all on function public.levee_oxbow_caller(text, jsonb, jsonb) from public;

        -- Earlier shapes of what follows, so a guard run again leaves none behind.
        drop function if exists public.levee_{prefix}live_job(bytea);
        drop function if exists public.levee_{prefix}live_job(bytea, bytea);

        -- The live job of the same caller a unique insert meets: by its key, or, queued before Levee partitioned keys, by the
        -- key Oxbow computed, once the job is known to be that caller's. The lock makes a concurrent insert of the same key
        -- wait, then find the first once it commits.
        create or replace function public.levee_{prefix}live_job(key bytea, computed bytea, caller jsonb) returns bigint
          language plpgsql security definer set search_path = pg_catalog, public as $$
          begin
            perform pg_advisory_xact_lock(1818588773, hashtext(encode(key, 'hex')));
            return (select id from public.{prefix}job
                    where (unique_key = key or (unique_key = computed and public.levee_oxbow_caller(kind, args, metadata) = caller))
                      and unique_states is not null and public.{prefix}job_state_in_bitmask(unique_states, state)
                    order by unique_key = key desc
                    limit 1);
          end $$;
        revoke all on function public.levee_{prefix}live_job(bytea, bytea, jsonb) from public;

        -- As the owner, on every insert. A unique key is partitioned by who enqueued it, so one caller's key never meets
        -- another's job. Only an enqueue the insert policy admits whole (the caller the unit of work set, a job waiting to run
        -- in nothing shared) is looked up: a live duplicate of that caller's its own transaction didn't insert is skipped, its
        -- id left for Levee's insert middleware. Anything else goes on to Oxbow's ON CONFLICT and the policy, which refuses it
        -- before the conflict arbiter runs.
        create or replace function public.levee_{prefix}enqueue() returns trigger
          language plpgsql security definer set search_path = pg_catalog, public as $$
          declare
            mark text := NEW.metadata ->> '{Mark}';
            computed bytea := NEW.unique_key;
            live bigint;
          begin
            if mark is not null then
              NEW.metadata := NEW.metadata - '{Mark}';
            end if;
            if NEW.unique_key is not null and NEW.metadata ? '{EnqueuedBy}' then
              NEW.unique_key := sha256(NEW.unique_key || convert_to(public.levee_oxbow_caller(NEW.kind, NEW.args, NEW.metadata)::text, 'UTF8'));
            end if;
            if NEW.unique_key is null or NEW.unique_states is null
               or not coalesce(public.levee_{prefix}admits(NEW.levee_enqueued_in, NEW.state::text, NEW.batch_id, NEW.sequence_key,
                 NEW.sequence_continue_on, NEW.partition_key, NEW.kind, NEW.args, NEW.metadata), false) then
              return NEW;
            end if;
            live := public.levee_{prefix}live_job(NEW.unique_key, computed, public.levee_oxbow_caller(NEW.kind, NEW.args, NEW.metadata));
            if live is null
               or exists (select 1 from public.{prefix}job where id = live and unique_key = NEW.unique_key and levee_enqueued_in = pg_current_xact_id()) then
              return NEW;
            end if;
            if mark is null then
              raise exception 'A live job with this unique key exists, and this role can''t see it to return it'
                using errcode = 'unique_violation', hint = 'Enqueue through Levee''s IJobs, which names the duplicate.';
            end if;
            perform set_config('{Skipped}', coalesce(current_setting('{Skipped}', true), '') || mark || '=' || live || ';', true);
            return null;
          end $$;
        revoke all on function public.levee_{prefix}enqueue() from public;
        drop trigger if exists levee_oxbow_enqueue on public.{prefix}job;
        create trigger levee_oxbow_enqueue before insert on public.{prefix}job for each row execute function public.levee_{prefix}enqueue();

        -- A process's write, or an operation's job's unit, held to its attempt in its own transaction: the share lock lasts as
        -- that transaction does, and the rescuer and the completer wait on it. Only for the job's own caller, where it may act:
        -- any other call, or an attempt no longer running, raises {Superseded} alike, and locks nothing.
        create or replace function public.levee_{prefix}hold_attempt(job bigint, attempted timestamptz) returns void
          language plpgsql security definer set search_path = pg_catalog, public as $$
          declare
            held boolean;
          begin
            select coalesce(public.levee_oxbow_runs_as(j.kind, public.levee_oxbow_caller(j.kind, j.args, j.metadata), holding => true), false)
              into held from public.{prefix}job j where j.id = job and j.state = 'running' and j.attempted_at = attempted;
            if coalesce(held, false) then
              perform 1 from public.{prefix}job where id = job and state = 'running' and attempted_at = attempted for share;
              held := found;
            end if;
            if not coalesce(held, false) then
              raise exception 'Job %''s attempt from % is no longer the one running', job, attempted using errcode = '{Superseded}';
            end if;
          end $$;
        revoke all on function public.levee_{prefix}hold_attempt(bigint, timestamptz) from public;
        """);

    /// <summary>The columns of <c>oxbow_job</c> Oxbow's insert names: the app's role inserts these, and no others.</summary>
    public static readonly string[] InsertColumns = ["args", "kind", "max_attempts", "metadata", "priority", "queue", "scheduled_at", "state",
        "tags", "unique_key", "unique_states", "batch_id", "sequence_key", "sequence_continue_on", "partition_key"];

    /// <summary>
    /// The app's role's grants on Oxbow's queue, run after Levee's (which reset the role to its allow-list): enqueue, and see
    /// only what its own transaction enqueued. Then the jobs role's: Oxbow's own, which work the queue. One statement with
    /// Levee's, so they hold together or not at all.
    /// </summary>
    /// <remarks><paramref name="schema"/> is where Levee's functions are, which the insert policy reads.</remarks>
    public static string Grants(string app, string jobs, string schema = "public", string prefix = "oxbow_") => Prefixed(prefix, $"""
        -- Whether the caller this transaction's unit of work runs as is the one a job names, where it may act: a job enqueued
        -- in a scope that caller may run in (any, for a platform operation); a process's write in its own scope, whatever the
        -- writing transaction's own flag (any scope only for a process the platform started).
        create or replace function public.levee_oxbow_runs_as(kind text, caller jsonb, holding boolean) returns boolean
          language sql stable set search_path = pg_catalog, public as $$
          select caller ->> 0 = current_setting('{SubjectSetting}', true)
            and caller -> 1 = to_jsonb(coalesce(current_setting('{SystemSetting}', true), '') = 'on')
            and case
              when holding and kind in ('levee_process', 'levee_process_sealed') then
                (caller -> 2 = 'null' and caller -> 3 = 'false')
                  or (coalesce(caller ->> 2, '') = {schema}.levee_scope() and caller -> 3 = to_jsonb({schema}.levee_scope() = ''))
              -- An operation's job holds its attempt as its run's own unit of work, where its caller may act, as it enqueued it.
              when holding then kind in ('levee_operation', 'levee_operation_sealed')
                and ({schema}.levee_platform() or caller -> 2 = 'null'
                  or caller ->> 2 in ({schema}.levee_scope(), current_setting('{CallerScopeSetting}', true)))
              when kind in ('levee_process', 'levee_process_sealed') then {schema}.levee_platform()
                or (coalesce(caller ->> 2, '') = {schema}.levee_scope() and caller -> 3 = to_jsonb({schema}.levee_scope() = ''))
              else {schema}.levee_platform() or caller -> 2 = 'null'
                or caller ->> 2 in ({schema}.levee_scope(), current_setting('{CallerScopeSetting}', true))
              end
          $$;
        revoke all on function public.levee_oxbow_runs_as(text, jsonb, boolean) from public;

        -- What the app's role may enqueue, whole: a row of its own transaction's, waiting to run in no batch, sequence or
        -- partition (what Oxbow shares across tenants is its own to set), one of Levee's kinds stamped with the caller this
        -- transaction runs as. An envelope Postgres can read names the same caller; a sealed one is held to it by the worker.
        drop policy if exists levee_oxbow_enqueue on public.{prefix}job;
        drop policy if exists levee_oxbow_enqueued on public.{prefix}job;
        drop policy if exists levee_oxbow_enqueued_again on public.{prefix}job;
        drop function if exists public.levee_oxbow_enqueues(text, jsonb, jsonb);
        -- The holder a job's stamp names (0.17.0), none where it names none: a process's the one its transaction holds, as its
        -- scope is its transaction's (any for one the platform started, as any scope is); an operation's job its enqueuer's, as
        -- its caller's scope is. An envelope Postgres can read names the same.
        create or replace function public.levee_oxbow_holds(kind text, args jsonb, metadata jsonb) returns boolean
          language sql stable set search_path = pg_catalog, public as $$
          select (case
              when kind in ('levee_process', 'levee_process_sealed') then
                (coalesce(jsonb_typeof(metadata -> '{EnqueuedBy}' -> 'scope'), 'null') = 'null' and coalesce(metadata -> '{EnqueuedBy}' ->> 'unscoped', 'false') = 'false')
                or coalesce(metadata -> '{EnqueuedBy}' ->> 'holder', '') = coalesce(current_setting('levee.holder', true), '')
              else coalesce(metadata -> '{EnqueuedBy}' ->> 'holder', '') = coalesce(current_setting('{CallerHolderSetting}', true), '')
              end)
            and (kind not in ('levee_operation', 'levee_process')
              or coalesce(public.levee_oxbow_field(args, 'holder') #>> '{"{}"}', '') = coalesce(metadata -> '{EnqueuedBy}' ->> 'holder', ''))
          $$;
        revoke all on function public.levee_oxbow_holds(text, jsonb, jsonb) from public;

        create or replace function public.levee_{prefix}admits(enqueued_in xid8, state text, batch_id bigint, sequence_key text,
          sequence_continue_on smallint, partition_key text, kind text, args jsonb, metadata jsonb) returns boolean
          language sql stable set search_path = pg_catalog, public as $$
          select enqueued_in = pg_current_xact_id() and state in ('available', 'scheduled') and batch_id is null
            and sequence_key is null and sequence_continue_on is null and partition_key is null
            and metadata ? '{EnqueuedBy}'
            and public.levee_oxbow_runs_as(kind, public.levee_oxbow_caller(kind, args, metadata), holding => false)
            and public.levee_oxbow_holds(kind, args, metadata)
            and case
              when kind in ('levee_operation', 'levee_process') then public.levee_oxbow_caller(kind, args, '{"{}"}') = public.levee_oxbow_caller(kind, args, metadata)
              else kind in ('levee_operation_sealed', 'levee_process_sealed')
              end
          $$;
        revoke all on function public.levee_{prefix}admits(xid8, text, bigint, text, smallint, text, text, jsonb, jsonb) from public;

        grant usage on schema public to {app};
        grant select on public.{prefix}job to {app};
        -- The columns Oxbow's insert names, no others: an id, an attempt, an outcome are the queue's own.
        grant insert ({string.Join(", ", InsertColumns)}) on public.{prefix}job to {app};
        -- Oxbow's ON CONFLICT names the duplicate by updating it to itself; only one this transaction inserted is reached.
        grant update (kind) on public.{prefix}job to {app};
        grant usage on sequence public.{prefix}job_id_seq to {app};
        -- Oxbow reads its schema's version as it starts, in a process that only enqueues too.
        grant select on public.{prefix}migration to {app};
        grant execute on function public.{prefix}job_state_in_bitmask(bit(8), public.{prefix}job_state) to {app};
        grant execute on function public.levee_{prefix}admits(xid8, text, bigint, text, smallint, text, text, jsonb, jsonb),
          public.levee_oxbow_runs_as(text, jsonb, boolean), public.levee_oxbow_holds(text, jsonb, jsonb), public.levee_oxbow_caller(text, jsonb, jsonb),
          public.levee_oxbow_field(jsonb, text) to {app};
        grant execute on function public.levee_{prefix}hold_attempt(bigint, timestamptz) to {app};

        -- A job of Levee's cancelled by the write that runs, committed with it: Oxbow's own cancel, as its client writes it, so its
        -- notification and its mark land only if that write commits. Held to the jobs of the write's scope as each was
        -- authorized (the platform's reach any), and to their holder; one of no one's or the platform's, or authorized where its row doesn't say,
        -- is the platform's to cancel. Another scope's job is looked at, never locked, and answered as none.
        create or replace function public.levee_{prefix}cancel_job(job bigint) returns text
          language plpgsql security definer set search_path = pg_catalog, public as $$
          declare
            found_job record;
            target text;
          begin
            select j.kind, j.args, j.metadata into found_job from public.{prefix}job j
              where j.id = job and j.kind in ('levee_operation', 'levee_operation_sealed', 'levee_process', 'levee_process_sealed');
            if not found then
              return null;
            end if;
            -- As recorded; for a job queued before it was, a process's scope (where it runs, as its stamp names it), or an
            -- operation's discard's, which keeps the scope it was authorized in.
            target := case
              when found_job.metadata ? '{Target}' then
                case when jsonb_typeof(found_job.metadata -> '{Target}') = 'string' then found_job.metadata ->> '{Target}' end
              when found_job.kind in ('levee_process', 'levee_process_sealed') then
                public.levee_oxbow_caller(found_job.kind, found_job.args, found_job.metadata) ->> 2
              when found_job.kind = 'levee_operation' then
                public.levee_oxbow_field(public.levee_oxbow_field(found_job.args, 'ending'), 'target') #>> '{"{}"}'
              end;
            if not coalesce({schema}.levee_platform() or (target <> '' and target = {schema}.levee_scope()), false) then
              return null;
            end if;
            -- And to the holder it was authorized holding, where its row kept one: a sibling's job is no job to it.
            if found_job.metadata ? '{TargetHolder}' and coalesce(current_setting('levee.holders', true), '') <> 'any'
               and (coalesce(found_job.metadata ->> '{TargetHolder}', '') <> coalesce(current_setting('levee.holder', true), '')
                    or found_job.metadata ->> '{TargetHolders}' = 'any') then
              return null;
            end if;
            -- Waits, as Oxbow's completer does, for a write its run has open (that write holds its row), and for a fetch
            -- claiming it: what's read is the row as committed.
            select j.id, j.queue, j.state::text as state, j.finalized_at into found_job from public.{prefix}job j where j.id = job for no key update;
            if not found or found_job.state in ('cancelled', 'completed', 'discarded') or found_job.finalized_at is not null then
              return null;
            end if;
            perform pg_notify('public.{prefix}control', json_build_object('action', 'cancel', 'job_id', job, 'queue', found_job.queue)::text);
            update public.{prefix}job j set
              state = case when j.state = 'running' then j.state else 'cancelled' end,
              finalized_at = case when j.state = 'running' then j.finalized_at else now() end,
              metadata = jsonb_set(j.metadata, '{"{"}{CancelRequested}{"}"}', to_jsonb(now()), true)
              where j.id = job;
            return case when found_job.state = 'running' then 'running' else 'waiting' end;
          end $$;
        revoke all on function public.levee_{prefix}cancel_job(bigint) from public;
        grant execute on function public.levee_{prefix}cancel_job(bigint) to {app};
        create policy levee_oxbow_enqueue on public.{prefix}job for insert to {app}
          with check (public.levee_{prefix}admits(levee_enqueued_in, state::text, batch_id, sequence_key, sequence_continue_on, partition_key,
            kind, args, metadata));
        create policy levee_oxbow_enqueued on public.{prefix}job for select to {app} using (levee_enqueued_in = pg_current_xact_id());
        create policy levee_oxbow_enqueued_again on public.{prefix}job for update to {app} using (levee_enqueued_in = pg_current_xact_id())
          with check (public.levee_{prefix}admits(levee_enqueued_in, state::text, batch_id, sequence_key, sequence_continue_on, partition_key,
            kind, args, metadata));
        {OxbowSchema.GetGrants(jobs, "public", prefix)}
        -- Only the owner migrates, whatever a release of Oxbow grants on its migration table.
        revoke insert, update, delete on public.{prefix}migration from {jobs};
        drop policy if exists levee_oxbow_worker on public.{prefix}job;
        create policy levee_oxbow_worker on public.{prefix}job to {jobs} using (true) with check (true);
        """);

    /// <summary>Oxbow's tables, the guard, and the job table named for processes' keys, safe to rerun: <c>LeveeJobsSchema.Create</c>, and <c>db schema --jobs</c>.</summary>
    public static string Create(string schema)
    {
        Named(schema, nameof(schema));
        return Sql + "\n" + ProcessJobTable(schema);
    }

    /// <summary>The guard and the job table's name again, safe to rerun: <c>LeveeJobsSchema.Upgrade</c>, and <c>db jobs-guard</c>.</summary>
    public static string Upgrade(string schema)
    {
        Named(schema, nameof(schema));
        return Guard() + "\n" + ProcessJobTable(schema);
    }

    /// <summary>
    /// <see cref="Grants"/> for two roles named as Postgres writes them unquoted, never one role twice nor a name Postgres
    /// reads as a role specification (<c>public</c> is every login), and checked as the statement runs to be two login roles.
    /// </summary>
    public static string Granted(string app, string jobs, string schema)
    {
        Named(app, nameof(app));
        Named(jobs, nameof(jobs));
        Named(schema, nameof(schema));
        Role(app, nameof(app));
        Role(jobs, nameof(jobs));
        if (app == jobs)
        {
            throw new ArgumentException($"{app} can't be both: the app's role only enqueues, and the jobs role works the queue. Fix: a login of its own for the jobs role.", nameof(jobs));
        }
        return $"""
            do $levee_roles$
            begin
              if not exists (select 1 from pg_catalog.pg_roles where rolname = '{app}' and rolcanlogin) then
                raise exception 'The app''s role {app} isn''t a login role here'
                  using hint = 'Fix: create role {app} login, a role of its own that owns nothing, then run the grants again.';
              end if;
              if not exists (select 1 from pg_catalog.pg_roles where rolname = '{jobs}' and rolcanlogin) then
                raise exception 'The jobs role {jobs} isn''t a login role here'
                  using hint = 'Fix: create role {jobs} login, a role of its own apart from the app''s, then run the grants again.';
              end if;
            end $levee_roles$;
            {Grants(app, jobs, schema)}
            """;
    }

    // What Postgres reads in a role's place as something else: every login, the session's own, or a reserved role.
    internal static readonly string[] Specifications = ["public", "current_user", "session_user", "current_role", "user", "none", "all"];

    private static void Role(string name, string parameter)
    {
        if (Specifications.Contains(name, StringComparer.Ordinal) || name.StartsWith("pg_", StringComparison.Ordinal))
        {
            throw new ArgumentException($"\"{name}\" isn't a role a grant can name: Postgres reads it as {(name == "public" ? "every login" : "a role specification or a reserved role")}. "
                + "Fix: name the login role of its own the queue is granted to.", parameter);
        }
    }

    // Where Levee's schema is there: the sweep of processes' keys reads only a job table the owner named.
    private static string ProcessJobTable(string schema) => $"""
        do $levee$
        begin
          if to_regclass('{schema}.levee_process_job_table') is not null then
            insert into {schema}.levee_process_job_table (job_table) values ('"public"."oxbow_job"'::regclass) on conflict do nothing;
          end if;
        end $levee$;
        """;

    private static void Named(string name, string parameter)
    {
        ArgumentNullException.ThrowIfNull(name, parameter);
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, "^[a-z_][a-z0-9_]{0,62}$"))
        {
            throw new ArgumentException($"\"{name}\" isn't a Postgres name Levee writes unquoted: lowercase letters, digits and underscores, starting with a letter or underscore.", parameter);
        }
    }

    /// <summary>The SQL for Oxbow's tables at <paramref name="prefix"/> (in <c>public</c>, as Levee holds them), its name checked first.</summary>
    private static string Prefixed(string prefix, string sql) =>
        System.Text.RegularExpressions.Regex.IsMatch(prefix, "^[a-z_][a-z0-9_]{0,40}$")
            ? sql
            : throw new ArgumentException($"\"{prefix}\" isn't a table prefix: lowercase letters, digits and underscores.", nameof(prefix));
}
