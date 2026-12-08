namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>The rejected events the owner asked a drain to deliver again: written by the owner alone, read and settled by the drain's job.</summary>
    internal const string EventReplayTable = "levee_event_replay";

    /// <summary>What the drain's role may run of the replay, as a grant names them.</summary>
    internal static string[] EventReplayFunctions(string schema) =>
        [$"{schema}.levee_event_replay_take(text, text, integer)", $"{schema}.levee_event_replay_settle(text, text[], text)"];

    /// <summary>
    /// The events <paramref name="drain"/> rejected for good, asked for again: every one, or those of <paramref name="eventIds"/>.
    /// Run by the database's owner; the drain's next run delivers each as it was kept, to the drain as it is now. Asking again
    /// before it's delivered changes nothing.
    /// </summary>
    /// <param name="eventIds">The events' ids; null for every one the drain rejected. An empty list is refused, never read as all.</param>
    public static string ReplayRejected(string drain, IReadOnlyCollection<string>? eventIds = null, string schema = "public")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(drain);
        Identifier(schema, nameof(schema));
        if (eventIds is { Count: 0 } || eventIds?.Any(string.IsNullOrEmpty) == true)
        {
            throw new ArgumentException("Name each event to replay by its id, or pass null for every one the drain rejected.", nameof(eventIds));
        }
        var only = eventIds is null ? "" : $" and event_id = any (array[{string.Join(", ", eventIds.Select(Text))}])";
        // Each rejection locked as it's read: one the drain's run is settling then is waited for and, once gone, skipped, rather
        // than failing the whole request on its key.
        return $"""
            insert into {schema}.{EventReplayTable} (drain, event_id)
              select drain, event_id from {schema}.{EventRejectedTable} where drain = {Text(drain)}{only}
              for key share
              on conflict do nothing;
            """;
    }

    private static string Text(string text) => $"'{text.Replace("'", "''", StringComparison.Ordinal)}'";

    /// <summary>
    /// A drain's rejected events asked for again (0.10.0). The owner asks (<see cref="ReplayRejected"/>); the
    /// drain's role reaches the requests only through two functions run as the owner, so it can deliver and settle what was
    /// asked and can neither ask itself nor erase a rejection nobody asked about. A batch is marked pending before it's
    /// delivered, so a retry after a lost answer delivers exactly it again, as the cursor's batch in flight is.
    /// </summary>
    private static string EventReplay(string schema) => $$"""
            create table if not exists {{schema}}.{{EventReplayTable}} (
              drain text not null,
              event_id text not null,
              requested_at timestamptz not null default now(),
              pending boolean not null default false,
              primary key (drain, event_id),
              foreign key (drain, event_id) references {{schema}}.{{EventRejectedTable}} (drain, event_id) on delete cascade
            );
            -- The batch pending for the drain and source, or, with none, the next p_size asked, marked pending first: fresh says
            -- which, since only a fresh batch is still to be decided on.
            create or replace function {{schema}}.levee_event_replay_take(p_drain text, p_source text, p_size integer)
              returns table (event_id text, event jsonb, fresh boolean) language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $$
              #variable_conflict use_column
              declare v_fresh boolean := false;
              begin
                -- An earlier worker is refused here too, since a replay is the first thing its run delivers.
                if exists (select 1 from {{schema}}.{{EventCursorTable}} c where c.drain = p_drain and c.pass is not null) then
                  {{PassRefused("p_drain")}}
                end if;
                -- A pass's batch in flight is delivered again first, whichever worker runs the drain.
                if exists (select 1 from {{schema}}.{{EventCursorTable}} c where c.drain = p_drain and c.pass_pending_txid is not null) then
                  return;
                end if;
                if not exists (select 1 from {{schema}}.{{EventReplayTable}} q join {{schema}}.{{EventRejectedTable}} r on r.drain = q.drain and r.event_id = q.event_id
                               where q.drain = p_drain and r.source = p_source and q.pending) then
                  update {{schema}}.{{EventReplayTable}} q set pending = true
                    where q.drain = p_drain and q.event_id in (
                      select n.event_id from {{schema}}.{{EventReplayTable}} n
                        join {{schema}}.{{EventRejectedTable}} r on r.drain = n.drain and r.event_id = n.event_id
                      where n.drain = p_drain and r.source = p_source
                      order by n.requested_at, n.event_id limit p_size);
                  v_fresh := true;
                end if;
                return query select q.event_id, r.event, v_fresh from {{schema}}.{{EventReplayTable}} q
                  join {{schema}}.{{EventRejectedTable}} r on r.drain = q.drain and r.event_id = q.event_id
                  where q.drain = p_drain and r.source = p_source and q.pending
                  order by q.event_id;
              end $$;
            -- Only what was asked is settled. Delivered, or no longer the drain's (no reason): no longer rejected. Rejected again:
            -- at rest with its new reason, the event as it was first kept, until the owner asks again.
            create or replace function {{schema}}.levee_event_replay_settle(p_drain text, p_event_ids text[], p_reason text)
              returns void language sql security definer set search_path = {{schema}}, pg_temp
              as $$
                update {{schema}}.{{EventRejectedTable}} r set reason = p_reason, at = now()
                  from {{schema}}.{{EventReplayTable}} q
                  where p_reason is not null and q.drain = r.drain and q.event_id = r.event_id and r.drain = p_drain and r.event_id = any (p_event_ids);
                delete from {{schema}}.{{EventRejectedTable}} r
                  using {{schema}}.{{EventReplayTable}} q
                  where p_reason is null and q.drain = r.drain and q.event_id = r.event_id and r.drain = p_drain and r.event_id = any (p_event_ids);
                delete from {{schema}}.{{EventReplayTable}} where drain = p_drain and event_id = any (p_event_ids);
              $$;
            -- Postgres grants a new function to PUBLIC: these run as the owner, so only a drain's role may call them (LeveeSchema.DrainGrants).
            revoke all on function {{EventReplayFunctions(schema)[0]}} from public;
            revoke all on function {{EventReplayFunctions(schema)[1]}} from public;
            -- A worker from before 0.11.0 reads below the oldest running transaction and would advance over a pass's place: it's
            -- refused while a pass is open, here and at the replay's take, before it delivers anything, and runs again where it may. Made last, in one statement:
            -- a drain reads by passes once this trigger exists, so everything a pass needs, the replay's wait included, is in place.
            create or replace function {{schema}}.levee_event_cursor_passes() returns trigger
              language plpgsql set search_path = {{schema}}, pg_temp
              as $$
              begin
                if NEW.pass is not null then
                  {{PassRefused("NEW.drain")}}
                end if;
                return NEW;
              end $$;
            revoke all on function {{schema}}.levee_event_cursor_passes() from public;
            create or replace trigger levee_event_cursor_passes before update on {{schema}}.{{EventCursorTable}}
              for each row execute function {{schema}}.levee_event_cursor_passes();
            """;

    /// <summary>A worker that doesn't say it reads by passes refused, wherever it would first act on a drain whose pass is open.</summary>
    private static string PassRefused(string drain) => $$"""
        if coalesce(current_setting('{{EventFacts.DrainPasses}}', true), '') <> 'on' then
                    raise exception 'The drain %''s cursor is in the middle of a pass, and a worker from before Levee 0.11.0 can''t read it', {{drain}}
                      using hint = 'Fix: run every process that works the drains'' queue on Levee 0.11.0 or later. To go back to an earlier '
                        || 'Levee, let a 0.11.0 worker end the pass first (events.md, The cursor).';
                  end if;
        """;
}
