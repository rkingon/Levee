namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>The rejected events the owner asked a drain to deliver again: written by the owner alone, read and settled by the drain's job.</summary>
    internal const string EventReplayTable = "levee_event_replay";

    /// <summary>The events module's schema version this release installs (Levee.Events declares it): what the replay's own DDL here matches.</summary>
    internal const int EventsVersion = 1;

    /// <summary>
    /// The events <paramref name="drain"/> rejected for good, asked for again: every one, or those of <paramref name="eventIds"/>.
    /// Run by the database's owner; the drain's next run delivers each as it was kept, to the drain as it is now. Asking again
    /// before it's delivered changes nothing; where no drain's rejections were ever kept, nothing.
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
        // Written into a dollar-quoted block, which a name holding its tag would end.
        if (drain.Contains("$levee$", StringComparison.Ordinal) || eventIds?.Any(id => id.Contains("$levee$", StringComparison.Ordinal)) == true)
        {
            throw new ArgumentException("A drain's name and an event's id never hold $levee$.", nameof(drain));
        }
        var only = eventIds is null ? "" : $" and event_id = any (array[{string.Join(", ", eventIds.Select(Text))}])";
        // Each rejection locked as it's read: one the drain's run is settling then is waited for and, once gone, skipped, rather
        // than failing the whole request on its key.
        var insert = $"""
            insert into {schema}.{EventReplayTable} (drain, event_id)
              select drain, event_id from {schema}.{EventRejectedTable} where drain = {Text(drain)}{only}
              for key share
              on conflict do nothing
            """;
        // An app's migration may call this after UpgradeLeveeSchema(), before the owner installs the events module: where the
        // rejections are kept from before (0.16.0 or earlier) the request is kept too, its table made as the module makes it,
        // under the owner's locks in their one order (the leads', then the modules'); where there are none, there's nothing to ask for again.
        return $"""
            do $levee$
            begin
              perform {CredentialLeadsLock};
              perform pg_advisory_xact_lock({ModulesLock});
              if to_regclass('{schema}.{ModuleTable}') is not null then
                if exists (select 1 from {schema}.{ModuleTable} where name = 'events' and version > {EventsVersion}) then
                  raise exception 'Levee''s events module in {schema} is from a newer release than this one (its schema version %, this package''s {EventsVersion})',
                      (select version from {schema}.{ModuleTable} where name = 'events')
                    using hint = 'Fix: ask for the replay with the release the newer Hosts run, never an older one''s.';
                end if;
              end if;
              if to_regclass('{schema}.{EventRejectedTable}') is null then
                raise notice 'Levee''s events module isn''t installed in {schema}, so it keeps no drain''s rejections to ask for again'
                  using hint = 'Fix: reference Levee.Events from the project that declares the app''s context, and run LeveeSchema.Modules(LeveeComposition.Modules) as the owner, every deploy.';
                return;
              end if;
              execute {Text(EventReplayRequests(schema))};
              execute {Text(insert)};
            end $levee$;
            """;
    }

    /// <summary>
    /// The owner's requests to deliver a drain's rejected events again (0.10.0): the events module's, made here too for
    /// <see cref="ReplayRejected"/> where an installation keeps rejections from before the module.
    /// </summary>
    internal static string EventReplayRequests(string schema) => $"""
            create table if not exists {schema}.{EventReplayTable} (
              drain text not null,
              event_id text not null,
              requested_at timestamptz not null default now(),
              pending boolean not null default false,
              primary key (drain, event_id),
              foreign key (drain, event_id) references {schema}.{EventRejectedTable} (drain, event_id) on delete cascade
            );
            """;

    private static string Text(string text) => $"'{text.Replace("'", "''", StringComparison.Ordinal)}'";
}
