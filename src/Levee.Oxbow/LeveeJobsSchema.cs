namespace Levee.Oxbow;

/// <summary>
/// Oxbow's side of Levee's schema, as <c>LeveeSchema</c> gives Levee's own: Oxbow's tables, what holds the app's role to
/// enqueuing on them, and the two roles' grants, for the owner's migrations or a Tool to run. The one definition
/// <c>dotnet levee db</c> prints, so an app's Tool runs this rather than a copy of what the tool once printed, which a Levee
/// upgrade wouldn't refresh.
/// </summary>
/// <remarks>Oxbow's tables are in <c>public</c> whatever Levee's schema is; <c>schema</c> is where Levee's functions are.</remarks>
public static class LeveeJobsSchema
{
    /// <summary>
    /// Oxbow's tables, Levee's guard on them, and the job table named for processes' keys: run by the owner after
    /// <c>LeveeSchema.Create(schema)</c>, in the same migration, as <c>dotnet levee db schema --jobs</c> prints both. Safe to
    /// run again, as <c>LeveeSchema.Create</c> is: each of Oxbow's migrations runs only where the version Oxbow records is
    /// below it, so tables already installed are kept, and older ones are migrated to this release's version.
    /// </summary>
    public static string Create(string schema = "public") => OxbowSql.Create(schema);

    /// <summary>
    /// Levee's guard on Oxbow's tables, and the job table named for processes' keys, brought up to this release: safe to run
    /// again, after <c>LeveeSchema.Upgrade(schema)</c> and before the grants. Oxbow's own tables move by Oxbow's migrations
    /// (<c>OxbowSchema.GetMigrations</c>), run before this.
    /// </summary>
    public static string Upgrade(string schema = "public") => OxbowSql.Upgrade(schema);

    /// <summary>
    /// What <paramref name="app"/>, the runtime role, may do on the queue (enqueue, and see only what its own transaction
    /// enqueued) and what <paramref name="jobs"/>, the role that works it, may: run right after
    /// <c>LeveeSchema.Grants(app, schema)</c>, which resets the app's role and would revoke these, in the same transaction.
    /// </summary>
    public static string Grants(string app, string jobs, string schema = "public") => OxbowSql.Granted(app, jobs, schema);
}
