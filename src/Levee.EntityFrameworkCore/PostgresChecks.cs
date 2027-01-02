namespace Levee.EntityFrameworkCore;

/// <summary>What the unit of work refuses of the app's contexts, its role and its tables as the Host starts, and of what it does as it runs.</summary>
internal static class PostgresChecks
{
    private const string Area = "Postgres";

    public static readonly RunTimeCheck HoldUnbuildable = new(Area,
        "{0} has no design-time factory in its assembly, nor a constructor that takes only its DbContextOptions<{0}>, so its model can't "
        + "be read to hold its aggregates. Fix: beside {0}, the factory dotnet ef makes it with, configured as AddDbContext configures it "
        + "and calling the constructor {0} has, with what else it takes: internal sealed class DesignTime{0} : IDesignTimeDbContextFactory<{0}> "
        + "{{ public {0} CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<{0}>().UseNpgsql(\"Host=localhost\").Options, <YourOtherArguments>); }}");

    public static readonly RunTimeCheck HoldFactories = new(Area,
        "{0} has more than one design-time factory ({1}), so which configures the model its aggregates are held from is unknown. "
        + "Fix: keep one IDesignTimeDbContextFactory<{0}> in its assembly, configured as AddDbContext configures it.");

    public static readonly RunTimeCheck HoldModelUnbuilt = new(Area,
        "{0}'s model couldn't be built to hold its aggregates. EF says: {1} With no design-time factory in its assembly, it's built on "
        + "UseNpgsql() alone, not as the app configures its provider. Fix: where the mapping EF refuses needs a provider plugin (pgvector's "
        + "Vector), beside {0} the factory dotnet ef makes it with, configured as AddDbContext configures it, plugins included: internal "
        + "sealed class DesignTime{0} : IDesignTimeDbContextFactory<{0}> {{ public {0} CreateDbContext(string[] args) => "
        + "new(new DbContextOptionsBuilder<{0}>().UseNpgsql(\"Host=localhost\", o => o.UseVector()).Options); }}; otherwise, the "
        + "mapping EF names, in {0}'s OnModelCreating.");

    public static readonly RunTimeCheck QuotaUncounted = new(Area,
        "The quota {0} can't be counted: {1}'s Levee schema has no {2} the runtime role may run. Fix: "
        + "migrationBuilder.UpgradeLeveeSchema() in a migration of the owner's (LeveeSchema.Upgrade), then Levee's grants again.");

    public static readonly RunTimeCheck IsolationUntargeted = new(Area,
        "EnableDeclaredIsolation(TargetModel) was given a target model that maps nothing: the migration has no Designer file, so what its tables declare as it was "
        + "written isn't known. Fix: write the migration with dotnet ef migrations add, which writes its Designer beside it, or name each table its mapping "
        + "declares: migrationBuilder.EnableScopeIsolation(\"<your_table>\", \"<YourScopeColumn>\", schema: \"{0}\").");

    public static readonly RunTimeCheck ScopeColumnType = new(Area,
        "{0} declares its scope in {1}, stored as {2}: a scope is text, so its column holds a string, or a Guid as a uuid. "
        + "Fix: HasScopeIsolation(e => e.<YourScopeProperty>) on a string property (a typed id converted to one), or a Guid.");

    public static readonly RunTimeCheck HolderColumnType = new(Area,
        "{0} declares its holder in {1}, stored as {2}: a holder is text, so its column holds a string, or a Guid as a uuid, null for a row no holder holds. "
        + "Fix: HasScopeHolderIsolation(e => e.<YourHolderProperty>) on a string property (a typed id converted to one), or a Guid.");

    public static readonly StartupCheck DeclaredIsolationMissing = new(Area,
        "{0} declares its table {1} one scope's by {2} (HasScopeIsolation), but {3}. Fix: in a migration (dotnet ef migrations add, then in its Up), "
        + "migrationBuilder.EnableDeclaredIsolation(TargetModel), which installs the policy its mapping declares, replacing the one it has.");

    public static readonly StartupCheck HolderUnheld = new(Area,
        "A table the app's role reaches is held by holder otherwise than Levee holds it: {0}. A holder's policy narrows its scope's isolation, "
        + "so it's held only over exactly one scope's or partition's policy, and only as Levee's installer writes it. Fix: in a migration, the table's scope "
        + "(migrationBuilder.EnableScopeIsolation or EnableScopePartitionIsolation) and no other policy, then migrationBuilder.EnableScopeHolderIsolation(\"<your_table>\", \"<YourHolderColumn>\"); "
        + "for a table its mapping declares held (HasScopeHolderIsolation), migrationBuilder.EnableDeclaredIsolation(TargetModel).");

    public static readonly StartupCheck AnotherContext = new(Area,
        "{0} is a DbContext besides {1}, Levee's unit of work: it reaches the database outside every operation's transaction. "
        + "Fix: map its entities in {1}; a Tool's owner work builds its own context; a separate bounded context the app doesn't model "
        + "(identity) is marked [SeparateContext(library)] and registered with AddLeveeSeparateContext<T>, and nothing else.");

    public static readonly StartupCheck ContextNotScoped = new(Area,
        "{0} is registered {1}, so the operation's unit of work and what else takes it (a module's repository, as DbContext) would each "
        + "hold an instance of their own, and a write tracked by one is never committed by the other. Fix: register it scoped, "
        + "AddDbContext<{0}>(...) with no contextLifetime argument.");

    public static readonly StartupCheck RegisteredTwice = new(Area,
        "{0} is registered more than once, so it resolves as more than one context and only one is checked. "
        + "Fix: register it once, with {1}<{0}>, and nothing else.");

    public static readonly StartupCheck SeparateMapsAppEntity = new(Area,
        "{0} is {1}'s store ([SeparateContext]), but maps {2}, the app's own (its assembly is built with Levee): that would be the app's "
        + "data outside every operation. Fix: map it in {3}; a separate context holds a library's entities alone, and names that library, "
        + "not the app.");

    public static readonly StartupCheck SeparateMapsForeign = new(Area,
        "{0} is {1}'s store ([SeparateContext]), but maps {2}, which isn't {1}'s: that would be the app's own data outside every "
        + "operation. Fix: map it in {3}; a separate context holds its library's entities alone.");

    public static readonly StartupCheck SeparateAsAppRole = new(Area,
        "{0} connects as {1}, the app's own role, so nothing in the database keeps the two apart. Fix: connect it as a role of its own, "
        + "granted only its library's schema; the app's role is granted only the tables Levee's policies hold.");

    public static readonly StartupCheck InternalServiceProvider = new(Area,
        "{0} is configured with UseInternalServiceProvider, a provider of EF's services the app built: Levee's guard and aggregate "
        + "interceptors can't be added to it, and what it holds runs unchecked. Fix: remove UseInternalServiceProvider and let EF build "
        + "its own; an interceptor goes in the context's options (AddInterceptors), where Levee checks it.");

    public static readonly StartupCheck NoGuard = new(Area,
        "{0} doesn't carry Levee's guard, so it would run commands outside every operation. Fix: take DbContextOptions<{0}> in its "
        + "constructor and configure it in AddDbContext, not OnConfiguring.");

    public static readonly StartupCheck TransactionInterceptor = new(Area,
        "{0} carries {1}, an interceptor of EF's transactions: Levee's unit of work commits each operation's transaction on the "
        + "connection itself, so it would never see a commit. Fix: remove it; what follows a commit is a job the operation enqueues, "
        + "which commits with it.");

    public static readonly StartupCheck SaveInterceptorAfter = new(Area,
        "{0} carries {1}, a save interceptor registered after Levee's, so what it changes as a save begins is written after the unit "
        + "of work took what the save writes, and no aggregate's version is held to it. Fix: configure it in AddDbContext's options, "
        + "before AddLeveePostgres<{0}>() adds Levee's, so the unit of work sees what it changes; work that follows a save is a job the "
        + "operation enqueues.");

    public static readonly StartupCheck RetriesOnFailure = new(Area,
        "{0} retries on failure (EnableRetryOnFailure), which can't run a transaction the caller began. Fix: remove it; a transient "
        + "failure answers Unavailable, which a client may repeat and a job retries.");

    public static readonly StartupCheck NoConnection = new(Area,
        "{0} has no database to connect to: its connection string is unset or names no server ({1}), so the Host doesn't start. "
        + "Fix: in Development, run dotnet levee dev, which starts a Postgres for the app in Docker, migrates it as the owner and sets "
        + "the Postgres settings (Postgres:Host, Postgres:Logins:app, and Postgres:Logins:jobs with jobs) for each Host it runs; elsewhere, "
        + "set Postgres:Host, Postgres:Database and Postgres:Logins:app to the app's role, read by LeveeDataSource.Create(configuration, "
        + "environment, \"app\"), which the owner makes with what dotnet levee db schema prints, the app's migrations and what dotnet levee db grants prints.");

    // What the database holds, checked against a target (server, database, role, search path) as the Host starts, for the one
    // its context's connection reaches, and by the first operation on one start didn't reach: a connection chosen per call, a
    // server restarted since, a Host built and never started.
    public static readonly StartupCheck Unreachable = new(Area,
        "{0}'s database couldn't be checked as the Host started ({1}), so what its role reaches is unknown, and the Host doesn't "
        + "start. Fix: start the Host once its database is reachable and migrated, as the owner migrates it first (dotnet levee db "
        + "schema, then the app's migrations and grants); a test migrates before it starts the Host (LeveePostgres.StartAsync).");

    public static readonly StartupCheck RoleUnbound = new(Area,
        "Row-level security doesn't bind the role the app connects as: {0}, so every tenant's operations could see every row. "
        + "Fix: connect as a role that is no superuser, doesn't bypass row-level security and owns nothing, granted only "
        + "LeveeSchema.Grants(role); the owner (or a superuser) runs migrations and grants, never the app.");

    public static readonly StartupCheck Unprotected = new(Area,
        "Row-level security doesn't hold what the app's role can read and write, so every tenant's operations would see all of it: "
        + "{0}. Fix: in the migration that creates a table, EnableScopeIsolation(table, column) for one scope's rows, or "
        + "ShareAcrossScopes(table) for rows every scope reads and only platform operations write, EnableScopeParentIsolation(table, column) "
        + "for a parent's rows its partitions read (an organization's, read by its projects); create a view with "
        + "(security_invoker = true); read a materialized view's data through a table instead.");

    public static readonly StartupCheck QuotaByMemberNotInstalled = new(Area,
        "{0} {1} counted by a member of its input (By = QuotaBy.Member), and {2}'s Levee schema can't count one (an installation from "
        + "before 0.10.0), or the runtime role isn't granted levee_quota_take_value, so the app doesn't start. Fix: as the schema's owner, "
        + "run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants (LeveeSchema.Grants).");

    public static readonly RunTimeCheck ClientAdoptedStoreOlder = new(Area,
        "The client {0} wasn't adopted: the identity provider's store in this database is from before 0.17.0, which can't say whether the id, "
        + "or the subject its tokens would name it by, is already the provider's. Fix: set the store up as this release ships it first, "
        + "LeveeIdentitySetup.MigrateAsync(owner, ct) in the Tool, then adopt again.");

    public static readonly StartupCheck ModuleNotInstalled = new(Area,
        "The app composes Levee's module {0}, and {1}'s schema doesn't hold it (never installed, or Levee's own schema is from before 0.17.0), so the app doesn't start. "
        + "Fix: as the schema's owner, after the app's migrations, run LeveeSchema.Modules(LeveeComposition.Modules) (dotnet levee new's Tool does), "
        + "then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants).");

    public static readonly StartupCheck ModuleOlder = new(Area,
        "Levee's module {0} in {1}'s schema is version {2}, and the package the app runs is version {3}, so what it adds isn't there and the app doesn't start. "
        + "Fix: as the schema's owner, run LeveeSchema.Modules(LeveeComposition.Modules) of this release after the app's migrations (dotnet levee new's Tool does), "
        + "then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants).");

    public static readonly StartupCheck ModuleUngranted = new(Area,
        "The runtime role isn't granted {1} of Levee's module {0}, so the app doesn't start. "
        + "Fix: as the schema's owner, run the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants) after LeveeSchema.Modules.");

    public static readonly StartupCheck QuotaAcrossNotInstalled = new(Area,
        "{0} {1} counted across a parent or the platform (By = QuotaBy.Parent or QuotaBy.Platform), and {2}'s Levee schema can't count one (an "
        + "installation from before 0.12.0), or the runtime role isn't granted levee_quota_take_across, so the app doesn't start. Fix: as the schema's "
        + "owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants (LeveeSchema.Grants).");

    /// <summary>{0} the operations; {1} "ends its partition" or "end their partitions"; {2} Levee's schema; {3} that schema as UpgradeLeveeSchema takes it, none for public.</summary>
    public static readonly StartupCheck PartitionEndNotInstalledAtStart = new(Area,
        "{0} {1} (EndsPartition = true), and {2}'s Levee schema can't end one (an installation from before 0.37.0 or "
        + "one a prerelease of it upgraded, a migration recorded without UpgradeLeveeSchema()), or the runtime role isn't granted what does, so the app doesn't start. Fix: as the schema's owner, add a "
        + "new migration (dotnet ef migrations add LeveeEnding) whose Up is migrationBuilder.UpgradeLeveeSchema({3}), then run the Tool as every "
        + "deploy does (the migrations, LeveeSchema.Modules(LeveeComposition.Modules), the grants). A migration already applied isn't run again, so "
        + "the call goes in a new one.");

    public static readonly StartupCheck ParentLevelNotInstalled = new(Area,
        "{0} {1} at the caller's parent's level (Level = ScopeLevel.Parent), and {2}'s Levee schema can't hold a caller to its parent (an installation "
        + "from before 0.0.1-alpha.6.6), or the runtime role isn't granted what does, so the app doesn't start. Fix: as the schema's owner, run "
        + "LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants (LeveeSchema.Grants, "
        + "dotnet levee db grants).");

    public static readonly RunTimeCheck ParentMembershipNotInstalled = new(Area,
        "Work at {0}'s level runs as {1}, a member (IMemberPrincipal), and {2}'s Levee schema can't hold it to its membership there (an installation from "
        + "before 0.10.0), or the runtime role isn't granted what does, so nothing is read. Fix: as the schema's owner, run "
        + "LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants (LeveeSchema.Grants, "
        + "dotnet levee db grants).");

    // A run-time check, not a start check: nothing an app declares says a handler names a parent, so the Host can't ask at start.
    public static readonly RunTimeCheck ClientAdoptedReserved = new(Area,
        "The client {0} would be adopted for '{1}', the access of Levee's own administration (its words under 'levee.'), which no key or client is issued. "
        + "Fix: adopt it for the app's own operations' access words alone; staff reach Levee's administration signed in, or through a connector they consent to.");

    public static readonly RunTimeCheck DirectoryNotInstalled = new(Area,
        "{0} asked IMemberships for the membership directory, and {1}'s Levee schema can't list it (an installation from before 0.18.0, or Levee.Invitations' "
        + "from before its version 3), or the runtime role isn't granted what does (an earlier release's grants rerun since). Fix: as the schema's owner, run "
        + "LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration) and LeveeSchema.Modules(LeveeComposition.Modules), then the runtime "
        + "role's grants (LeveeSchema.Grants, dotnet levee db grants).");

    public static readonly RunTimeCheck ParentAdminNotInstalled = new(Area,
        "{0} asked {1} to {2} the parent {3}, and {4}'s Levee schema can't do it for the platform (an installation from before 0.12.0), or the "
        + "runtime role isn't granted what does (an earlier release's grants rerun since), so nothing is changed. Fix: as the schema's owner, run "
        + "LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants (LeveeSchema.Grants, "
        + "dotnet levee db grants).");

    public static readonly RunTimeCheck OwnerWriteIsolated = new(Area,
        "The owner's transaction writes into {0}, and it isn't at read committed, so it couldn't see the partition ended while it waited. "
        + "Fix: begin it at read committed, the default: connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct).");

    public static readonly RunTimeCheck OwnerPartitionEnded = new(Area,
        "The owner's transaction writes into {0}, which was ended, and an ended partition is never written again, so nothing is changed. "
        + "Fix: write into a partition that's live; an ended one's key never comes back.");

    public static readonly RunTimeCheck PartitionEndNotInstalled = new(Area,
        "{0} ends its partition, and {1}'s Levee schema can't end one (an installation from before 0.37.0), so nothing is changed. "
        + "Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration) and LeveeSchema.Modules(LeveeComposition.Modules), "
        + "then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants).");

    public static readonly RunTimeCheck PartitionFenceUngranted = new(Area,
        "Work in {0} can't be held to its partition: {1}'s Levee schema ends partitions, and the runtime role isn't granted what holds a partition's work from "
        + "its ending (an earlier release's grants rerun since), so it's refused rather than run unheld. Fix: as the schema's owner, run this release's grants "
        + "for the runtime role (LeveeSchema.Grants, dotnet levee db grants).");

    public static readonly RunTimeCheck PartitionLeftBehind = new(Area,
        "{0} ended the partition {1}, and rows of it are left in {2}, so the write is rolled back and the partition stays. "
        + "Fix: remove them in {0}'s handler before it returns, or declare what each table's rows become in a migration, as the schema's owner: "
        + "migrationBuilder.RemoveAtEnding(\"<your_table>\") where Levee removes them, or migrationBuilder.KeepAfterEnding(\"<your_table>\", \"<why they're kept>\", KeptFor.Days(<days>)) "
        + "where they're kept (KeptFor.Ever for no end). A table declared removed whose rows another still references keeps them: declare or remove that one too.");

    /// <summary>{0} is KeepAfterEnding or RemoveAtEnding; {1} its table; {2} Levee's schema; {3} that schema as UpgradeLeveeSchema takes it, none for public.</summary>
    public static readonly RunTimeCheck DispositionBeforeUpgrade = new(Area,
        "{0}(\"{1}\") declares what the table's rows become once their partition ends, and {2}'s Levee schema can't end one yet (from "
        + "before 0.37.0), so the migration stops here. Fix: call migrationBuilder.UpgradeLeveeSchema({3}) before it, first in this "
        + "migration's Up or in an earlier migration that hasn't been applied.");

    public static readonly RunTimeCheck AccountEndNotInstalled = new(Area,
        "{0} ends its caller's account, and {1}'s Levee schema can't end a subject's memberships (an installation from before 0.37.0), or the runtime role "
        + "isn't granted what does (an earlier release's grants rerun since), so nothing is changed. Fix: as the schema's owner, run LeveeSchema.Upgrade "
        + "(migrationBuilder.UpgradeLeveeSchema() in a migration) and LeveeSchema.Modules(LeveeComposition.Modules), then the runtime role's grants "
        + "(LeveeSchema.Grants, dotnet levee db grants).");

    public static readonly RunTimeCheck PartitionKeptUncleared = new(Area,
        "The rows of ended partitions kept in {0} past the period it's kept for weren't removed: {1}. Fix: where rows of another table "
        + "reference them, that table's rows of the partition go first (declare it RemoveAtEnding, or KeepAfterEnding for no longer); where "
        + "a table can't be swept (partitioned, inheriting, isolated by more than one column, under a policy of the app's own), declare it KeptFor.Ever and remove its rows "
        + "yourself; otherwise what the database answered. Every sweep tries it again.");

    public static readonly RunTimeCheck ParentEndNotInstalled = new(Area,
        "{0} asked IMemberships to end the parent {1}, and {2}'s Levee schema can't end one (an installation from before 0.20.0), or the runtime role "
        + "isn't granted what does (an earlier release's grants rerun since), so nothing is changed. Fix: as the schema's owner, run LeveeSchema.Upgrade "
        + "(migrationBuilder.UpgradeLeveeSchema() in a migration) and LeveeSchema.Modules(LeveeComposition.Modules), then the runtime role's grants "
        + "(LeveeSchema.Grants, dotnet levee db grants).");

    public static readonly RunTimeCheck MembershipNotInstalled = new(Area,
        "Work in {0} runs as {1}, a member (IMemberPrincipal), and {2}'s Levee schema can't hold it to its membership (an installation from "
        + "before 0.8.0), or the runtime role isn't granted what does, so nothing is read. Fix: as the schema's owner, run "
        + "LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants (LeveeSchema.Grants, "
        + "dotnet levee db grants).");

    public static readonly RunTimeCheck ParentHoldNotInstalled = new(Area,
        "{0} runs as {1}, a caller held to a parent (IParentScopedPrincipal), and {2}'s Levee schema can't hold it to its parent (an installation from "
        + "before 0.0.1-alpha.6.6), or the runtime role isn't granted what does, so nothing is read. Fix: as the schema's owner, run "
        + "LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants (LeveeSchema.Grants, "
        + "dotnet levee db grants).");

    public static readonly StartupCheck LeadsUncomposed = new(Area,
        "The Host declares credential leads ({0}) and the app doesn't compose API access, whose tables keep them, so the database holds "
        + "none of them. Fix: reference Levee.ApiAccess from the Adapter project that declares the app's "
        + "context, <PackageReference Include=\"Levee.ApiAccess\" />, or take o.CredentialLeads(...) out of AddLeveeOperations.");

    public static readonly StartupCheck CredentialLeadsDiffer = new(Area,
        "The Host declares the credential leads {0}, and {1}'s database lists {2}, so a client a write registers, a credential the Host reads "
        + "or one the owner adopts would be judged by leads the other doesn't hold. Fix: as the schema's owner, write the Host's after migrating: where "
        + "the Tool writes them, from the one declaration the Host composes with (<YourApp>Credentials.Leads), never a copy of its own, which puts back what "
        + "it says on every run, and the same into a pipeline test's database, LeveePostgresOptions.Sql = "
        + "LeveeSchema.CredentialLeads(<YourApp>Credentials.Leads, \"{1}\"), which a fixture from before 0.15.0 doesn't write; or, where the app's migrations write them, a migration of their own, migrationBuilder.Sql(LeveeSchema.CredentialLeads({0}, \"{1}\")), "
        + "each lead written there as it is; or, where the database's are the app's, make them its one declaration: "
        + "public static CredentialLeads Leads {{ get; }} = {2}, which the app composes with, o.CredentialLeads(<YourApp>Credentials.Leads).");

    public static readonly StartupCheck CredentialLeadsUnlisted = new(Area,
        "{0}'s database holds credentials made under leads it doesn't list ({1}), as an upgrade from 0.14.0 leaves its lvs_ clients and lvk_ keys: "
        + "a key under one isn't read, a client under one isn't held to the app's leads, and the owner's next write of them is refused. Fix: keep each listed, "
        + "retired behind the app's own, in the one declaration the app composes with (o.CredentialLeads(<YourApp>Credentials.Leads)), "
        + "public static CredentialLeads Leads {{ get; }} = {2}, and as the schema's owner write the same after migrating: the Tool, from that declaration, "
        + "or, where the app's migrations write the leads, a migration of its own, migrationBuilder.Sql(LeveeSchema.CredentialLeads({2}, \"{0}\")), "
        + "each lead written there as it is.");

    public static readonly RunTimeCheck ClientUnadoptable = new(Area,
        "LeveeOwner.AdoptClientAsync was given the client id '{0}', and {1}: an adopted id is the app's own, of letters, digits, '-', '.', '_' and '~', "
        + "never starting with a lead of the app's credentials (LeveeSchema.CredentialLeads), so it's never read as a client Levee made. Fix: adopt it under the id its server already sends, if that's one; otherwise register a new "
        + "client (IRegisteredClients.IssueAsync) and hand its server the id and secret that answers.");

    public static readonly RunTimeCheck ClientAdoptedUninstalled = new(Area,
        "LeveeOwner.AdoptClientAsync was asked to adopt the client id '{0}' in {1}, where API access, which keeps registered clients, isn't installed, or is from before its version 5. "
        + "Fix: reference Levee.ApiAccess from the Adapter project that declares the app's context, and run LeveeSchema.Modules(LeveeComposition.Modules) "
        + "as the owner before adopting.");

    public static readonly RunTimeCheck ClientAdoptedIsolated = new(Area,
        "LeveeOwner.AdoptClientAsync was asked to adopt the client id '{0}' in a transaction above read committed, whose snapshot could miss the Tool's "
        + "client of the same id committed while the adoption waited for it. Fix: adopt in a transaction at read committed, Postgres's default.");

    public static readonly RunTimeCheck ClientAdoptedElsewhere = new(Area,
        "LeveeOwner.AdoptClientAsync was asked to adopt the client id '{0}', and {1} holds it, so it isn't adopted: an id is one client's for good. "
        + "Fix: adopt each client once, under its own id and the row id it was first adopted with; a rerun with the same values keeps it as it is.");

    public static readonly RunTimeCheck BackfillNotAcrossScopes = new(Area,
        "A claim is backfilled in a transaction that isn't held across scopes ({0}'s levee_platform() is off), so it would claim for a partition no "
        + "scope chose. Fix: await LeveeOwner.AcrossScopesAsync(transaction, ct) first, as the owner, in the Tool's own transaction.");

    public static readonly StartupCheck ParentsUnheld = new(Area,
        "The table that names each partition's parent isn't held as Levee holds it, so a partition could be read as another parent's: "
        + "{0}. Fix: in a migration, EnableScopeParentIsolation(table, parentColumn) (or ShareAcrossScopes(table)) on it, then "
        + "EnableScopeParents(table, partitionColumn, parentColumn) again, which makes its triggers.");

    public static readonly StartupCheck OxbowUnregistered = new(Area,
        "Oxbow's tables are installed but the app doesn't register Oxbow, which is what answers for them, so its role reaches a queue "
        + "no one holds: {0}. Fix: register it where the app composes, services.AddLeveeOxbow(jobs) (Levee.Oxbow, on the jobs role's data source), or drop Oxbow's tables if the app "
        + "runs no jobs; never isolate or share them.");

    private const string HoldChild =
        "Fix: give {0} its own copy of {3}'s scope column, isolated as {3} is (EnableScopeIsolation(\"{0}\", \"{5}\")), and a key to the "
        + "root over its id and scope (HoldChildToRoot(\"{0}\", \"{6}\", \"{3}\", \"{7}\", \"{5}\"), LeveeSchema.ChildOf), with {1} setting "
        + "a {4}'s scope as it adds one; where {3}'s scope is its own key, isolate {0} on its key to it instead (EnableScopeIsolation(\"{0}\", \"{6}\")), "
        + "which the key EF writes holds, with no copy of the scope; where {3} declares its scope (HasScopeIsolation), {4} declares its own too, "
        + "e.HasScopeIsolation(x => x.<YourScopeProperty>), and migrationBuilder.EnableDeclaredIsolation(TargetModel) installs both.";

    public static readonly RunTimeCheck AcrossScopesNotOwner = new(Area,
        "LeveeOwner.AcrossScopesAsync was handed a transaction of a role that doesn't own {0}'s Levee schema: across scopes is the owner's bootstrap, never the app's. "
        + "Fix: open the Tool's connection as the schema's owner, from LeveeDataSource.Create(builder.Configuration, builder.Environment, \"owner\") (Postgres:Logins:owner); what the app's role does across scopes is a platform operation, sent through the Dispatcher.");

    public static readonly StartupCheck ChildUnkeyed = new(Area,
        "{0}, where {1}'s {2} are kept, has no validated key to {3}, over columns that can't be null, of {1}'s id and its scope ({8}), "
        + "so a {4} of another scope could sit under a {1}, and a {1} would load without it. " + HoldChild);

    public static readonly StartupCheck ChildPolicies = new(Area,
        "{0}, where {1}'s {2} are kept, isn't held by the policies {3} is, so a {1} that loads could load only some of its {2}. " + HoldChild);

    public static readonly StartupCheck ChildPoliciesTyped = new(Area,
        "{0}, where {1}'s {2} are kept, has the policies {3} has, but {4} reads columns of other types ({5}): what each type's operator "
        + "or cast reads (a comparison with a number, pg_typeof) answers differently on each, however alike the two print, so a {1} that "
        + "loads could load only some of its {2}. Fix: in a migration, drop {0}'s policies (Postgres alters no column a policy reads), "
        + "alter table {0} {6}, and make them again (EnableScopeIsolation(\"{0}\", \"<YourScopeColumn>\") and the app's own); or write {4} "
        + "on both so it reads each column's text alone, as Levee's own do.");

    public static readonly StartupCheck ChildNotShared = new(Area,
        "{0}, where {1}'s {2} are kept, isn't held by the policies {3} is, so a {1} that loads could load only some of its {2}. "
        + "Fix: share it as {3} is (ShareAcrossScopes(\"{0}\")).");

    public static readonly StartupCheck ChildScopeLoose = new(Area,
        "{0}, where {1}'s {2} are kept, is keyed to {3} over a scope column its key compares as one value where the policies see two ({4}): a "
        + "{1} of acme could hold a {5} spelled ACME, which acme's operations never load and ACME's can write. Fix: in a migration, the scope column "
        + "of both tables text or varchar under a deterministic collation (alter table \"{0}\" alter column \"<YourScopeColumn>\" type text collate \"default\", "
        + "and {3}'s alike), or a uuid or an integer.");

    public static readonly StartupCheck ChildScopeCompared = new(Area,
        "{0}, where {1}'s {2} are kept, is keyed to {3} by an equality of the app's own on the scope ({4}), which can take two spellings as one "
        + "where the policies see two: a {1} of acme could hold a {5} spelled ACME, which acme's operations never load and ACME's can write. The "
        + "equality is the operator class of the index the key rests on ({7}), which a column's collation changed since leaves as it is. Fix: in a "
        + "migration, drop the key {6} ({8}) and every other key resting on that index, drop the index, make it again over the same columns with "
        + "their own operator classes, then add each key back as it was.");

    public static readonly StartupCheck KeysInexact = new(Area,
        "Levee's isolation on what the app's role reaches doesn't compare its key exactly: {0}. One installed before 0.15.0 casts the key to its "
        + "column's type or compares it under the column's collation, so a key spelled another way ('01' and '1', a uuid's case or braces, text a "
        + "case-insensitive collation takes as one) reaches another tenant's rows; two installers' policies together admit a row either admits. Fix: migrationBuilder.UpgradeLeveeSchema() in a migration the "
        + "owner runs, which moves each policy Levee's installer wrote; for one it leaves (written by hand, or changed since), the installer again in that "
        + "migration, which takes its place: migrationBuilder.EnableScopeIsolation(\"<your_table>\", \"<YourScopeColumn>\") (or "
        + "EnableScopePartitionIsolation, EnableScopePartitionReadOnly, EnableScopeParentIsolation, as the table was).");

    public static readonly StartupCheck KeyColumnNotAKey = new(Area,
        "Levee's isolation on what the app's role reaches is keyed by a column whose text isn't one spelling of each value, as an installer before "
        + "0.15.0 took it: {0}. The upgrade leaves such a policy as it was, and the installer refuses the column. Fix: in a migration the owner runs, "
        + "for each, as named: drop the policy (Postgres alters no column a policy reads), move the column to a key's type that keeps each owner one "
        + "value in one spelling, as each names, with the entity's property, then the installer again, its call taken out of the migration that made "
        + "it before, so a new database replaying that one doesn't refuse the column before this moves it.");

    public static readonly StartupCheck KeysNotInstalled = new(Area,
        "{0}'s Levee schema is from before 0.15.0, whose isolation compares each key exactly: its founding and its proofs of a table's policy "
        + "still read a key through its column's type, so the app doesn't start. Fix: as the schema's owner, run LeveeSchema.Upgrade "
        + "(migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants (LeveeSchema.Grants).");

    /// <summary>{0} is Levee's schema; {1} that schema as UpgradeLeveeSchema takes it, none for public.</summary>
    public static readonly StartupCheck ReadOnceNotInstalled = new(Area,
        "{0}.levee_policies_read_once() isn't there, which 0.18.0's upgrade of Levee's schema installs, so nothing shows that upgrade ran: "
        + "where it didn't (a migration recorded without UpgradeLeveeSchema()), Levee's policies may still read its calls again for every row "
        + "and what 0.18.0 adds may be missing, so it's refused: the Tool's deploy stops here and the Host doesn't start. Fix: as the schema's owner, add a new migration (dotnet ef "
        + "migrations add LeveeUpgrade) whose Up is migrationBuilder.UpgradeLeveeSchema({1}), then run the Tool as every deploy does. A "
        + "migration already applied isn't run again, so the call goes in a new one, not in an applied one left empty.");

    /// <summary>{0} is Levee's schema; {1} that schema as UpgradeLeveeSchema takes it, none for public.</summary>
    public static readonly StartupCheck RoleSetsNotInstalled = new(Area,
        "{0}'s Levee schema holds one role a member, as before 0.25.0, whose memberships and invitations hold a set of roles each, so "
        + "this release reads none of them: the Tool's deploy stops here and the Host doesn't start. Fix: as the schema's owner, add a new "
        + "migration (dotnet ef migrations add LeveeRoleSets) whose Up is migrationBuilder.UpgradeLeveeSchema({1}); with every Host and "
        + "worker of the release before stopped, run the Tool as every deploy does (the migrations, the modules, the grants), then start "
        + "this release's. A Host of the release before doesn't run on the upgraded schema.");

    public static readonly RunTimeCheck OutsideAnOperation = new(Area,
        "The app's DbContext ran a command outside an operation's unit of work ({0}), so it's not authorized, scoped or audited. "
        + "Fix: send an operation through the Dispatcher; a Tool's owner work runs inside LeveeOwner.Run().");

    public static readonly RunTimeCheck NotAnIdentifier = new(Area,
        "\"{0}\" isn't a Postgres identifier Levee writes unquoted, as the {1}. Fix: name it in lowercase letters, digits and "
        + "underscores, starting with a letter or an underscore, at most 63 characters (app_role, billing).");

    public static readonly RunTimeCheck Unquotable = new(Area,
        "\"{0}\" isn't a {1} name Levee can write: letters, digits and underscores, or schema.table for a table. Fix: pass the name as "
        + "the model maps it, unquoted, its case kept (EnableScopeIsolation(\"Invoices\", \"TenantId\") for EF's defaults, "
        + "EnableScopeIsolation(\"billing.invoices\", \"tenant_id\") for snake_case).");
}
