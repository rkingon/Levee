namespace Levee.EntityFrameworkCore;

/// <summary>
/// What <see cref="AggregateLanguage"/> refuses in a model, where it's first used: every mapping but the one shape an
/// aggregate is held in, each with its fix.
/// </summary>
internal static class AggregateChecks
{
    private const string Area = "Aggregates";

    private static readonly string ChildShape = StartupCheck.Literal(
        "HasMany(t => t.Members).WithOne().HasForeignKey(m => m.TeamId).IsRequired(), Members a read-only view of a private List<Member> _members, "
        + "Member an entity of its own with one key (Guid Id, from context.NewId()) on a table of its own, and what's unique among a team's members "
        + "a unique index on that table (HasIndex(m => new { m.TeamId, m.Email }).IsUnique()); in its migration, the team's scope on the child too "
        + "(EnableScopeIsolation(\"team_members\", \"tenant_id\") and HoldChildToRoot(\"team_members\", \"team_id\", \"teams\", \"id\", \"tenant_id\"))");

    /// <summary>A key to another aggregate, <paramref name="target"/> a hole of the message's.</summary>
    private static string ById(string target) =>
        $"HasOne<{target}>().WithMany().HasForeignKey(x => x.{target}Id).OnDelete(DeleteBehavior.Restrict), with no navigation, which also has one save "
        + "insert the one it refers to first";

    private static string KeyFix(string type) =>
        $"Fix: key {type} by a Guid (from context.NewId()), a number or text, or a typed id over one (public readonly record struct {type}Id(Guid Value), "
        + $"its key mapped with HasConversion(id => id.Value, value => new {type}Id(value))).";

    private const string NoVersionDeclared = "uint Version {{ get; private set; }}";

    public static readonly StartupCheck RootInheritance = new(Area,
        "{0} is an aggregate root in an inheritance hierarchy, whose rows span tables or types one version doesn't cover. "
        + "Fix: a root is a class of its own, mapped to one table; a variation of it is a value of the root (a kind, a complex type), "
        + "or an aggregate of its own.");

    public static readonly StartupCheck RootTable = new(Area,
        "{0} is an aggregate root mapped to no table, split across several, or read from somewhere else than its table (a view, SQL, "
        + "a function), where its version is one row's. Fix: map the root to one table of its own, read and written there; what it holds is "
        + "a value on its row or a child row in a table of the child's own.");

    public static readonly StartupCheck MarkedKey = new(Area,
        "{0}'s key {1} is marked secret or personal, but the audit names every row it writes by its key, in the clear, append-only. Fix: a "
        + "key is an identity, not personal data: key {0} by an id of its own (Guid Id, from context.NewId()) and keep the personal value in a "
        + "column of its own, marked there.");

    public static readonly StartupCheck VersionMoved = new(Area,
        "{0}'s version, {1}, is mapped to the column \"{2}\", not xmin, Postgres's own row version, "
        + "so no write moves it and two operations changing it at once would both commit. Fix: leave the version on xmin, where "
        + "configurationBuilder.AddLeveeConventions() maps it: skip {1} in a naming pass, or map it {3}.HasColumnName(\"xmin\").");

    public static readonly StartupCheck NoVersion = new(Area,
        "{0} is an aggregate root without a version, so two operations changing it at once would both commit and one change "
        + "would be lost. Fix: in the context, override ConfigureConventions(ModelConfigurationBuilder configurationBuilder) and call "
        + $"configurationBuilder.AddLeveeConventions(), which maps every root's version to xmin (declare {NoVersionDeclared} "
        + "on the root to read it); a token of the app's own, or a version mapped to another column, isn't one.");

    public static readonly StartupCheck ManyToMany = new(Area,
        "{0}.{1} links {0} to {2} many-to-many, through a join table whose rows no version covers. "
        + $"Fix: the link is a child row of {{0}}, an entity of its own holding the other's id ({ChildShape}; the link's key to the other "
        + $"aggregate {ById("{2}")}).");

    public static readonly StartupCheck Owned = new(Area,
        "{0} navigates to {1}, an owned type: an entity with a key of its own that EF keeps on the owner's row or a table of its own "
        + $"by its own rules, which one shape can't hold. Fix: a part with rows of its own is a child row, an ordinary entity: {ChildShape}; a value "
        + "with no constraint of its own is a complex type on the row (ComplexProperty, or ComplexCollection(...).ToJson() for a list).");

    public static readonly StartupCheck NavigatesToRoot = new(Area,
        "{0}.{1} navigates to {2}, another aggregate's root, from an aggregate root: a change there isn't a change of "
        + $"{{0}}, so its version doesn't cover it. Fix: refer to it by its id: a key with no navigation, {ById("{2}")}.");

    public static readonly StartupCheck NavigatesToOne = new(Area,
        "{0}.{1} navigates to one {2}, an entity, from an aggregate root: a child row is one of a collection, and an "
        + $"entity {{0}} refers to is no part of it. Fix: hold parts as child rows ({ChildShape}), a single value as a complex type on "
        + $"the root's row (ComplexProperty); an aggregate of its own is referred to by its id, {ById("{2}")}.");

    public static readonly StartupCheck TwoCollections = new(Area,
        "{0} holds {1} rows in two collections, {2} and {3}, so which a row is in, and what removing it from "
        + "one does, is two keys' to say. Fix: one collection per child type; what tells them apart is a value on {1} (a role, a kind), "
        + "and the root shows each as a filter of the one collection.");

    public static readonly StartupCheck SharedChild = new(Area,
        "{0} is held by both {1}.{2} and {3}.{4}, so no one root's version "
        + "covers it. Fix: a child row belongs to one root type; what both hold is a child type of each ({0} for one, a type of its own "
        + "for the other), or an aggregate of its own, referred to by its id.");

    public static readonly StartupCheck CompositeRootKey = new(Area,
        "{0} holds child rows ({1}) but is keyed by more than one column, where a child is held to its root by one "
        + "id. Fix: key {0} by one id, a typed id in Kernel (public readonly record struct {0}Id(Guid Value), from context.NewId()); "
        + "the rest of its key is values on its row.");

    public static readonly StartupCheck RootKeyType = new(Area,
        "{0} holds child rows ({1}) but is keyed by {2}, where a root holding children is keyed as every "
        + "save orders and reads it alike. " + KeyFix("{0}"));

    public static readonly StartupCheck RootKeyUnaudited = new(Area,
        "{0} holds child rows ({1}) but is keyed by a {2} column, where the audit names a root holding children by a uuid or "
        + "integer key: its children's changes would be kept under no aggregate. Fix: key {0} by a Guid (from context.NewId()) or an "
        + "integer, stored as one, or a typed id over one (public readonly record struct {0}Id(Guid Value), its key mapped with "
        + "HasConversion(id => id.Value, value => new {0}Id(value))); a natural key is a unique index beside it.");

    public static readonly StartupCheck NoColumnToTouch = new(Area,
        "{0} holds child rows ({1}), so a change to one is written as a write of {0}'s row, but it has no column "
        + "it may set to itself: its key is the store's (an identity) and nothing else is its own. Fix: give {0} a column of its own "
        + "besides its key (its scope's key, a name), or key it by an id the app makes (context.NewId()).");

    /// <summary>{2} is "deletes" or "changes", as the key's delete does.</summary>
    public static readonly StartupCheck Reaching = new(Area,
        "{0} refers to {1} by a key whose delete {2} "
        + "{0}: deleting it would write this aggregate, which no version covers. Fix: OnDelete(DeleteBehavior.Restrict) on that key, "
        + "HasOne<{1}>().WithMany().HasForeignKey(...).OnDelete(DeleteBehavior.Restrict), with no navigation; "
        + "what follows from the delete is an operation on this aggregate of its own.");

    public static readonly StartupCheck ChildInheritance = new(Area,
        "{0}, a child row of {1}, is in an inheritance hierarchy, whose rows span tables or types one shape doesn't hold. Fix: a child "
        + "is a class of its own on one table; a variation of it is a value on its row (a kind, a complex type).");

    public static readonly StartupCheck ChildComplex = new(Area,
        "{0}.{1}, on {2}, a child row of {3}, is a complex type kept in JSON or one that may be absent, where a child's "
        + "values are its own row's columns, each audited as it changes. Fix: a required complex type mapped to columns "
        + $"(ComplexProperty(x => x.{{1}}), no ToJson); a list of them is child rows of {{4}} ({ChildShape}).");

    public static readonly StartupCheck ChildTable = new(Area,
        "{0}, a child row of {1}, is mapped to no table, split across several, read from somewhere else (a view, SQL, a function), "
        + "or shares a table with another type, where a child is "
        + "one row of a table of its own. Fix: map it to one table of its own (ToTable(\"{2}\")); a value of it is a "
        + "complex type on that row.");

    public static readonly StartupCheck ChildManyToMany = new(Area,
        "{0}.{1} links {0}, a child row of {2}, to {3} many-to-many, through a join table "
        + $"no version covers. Fix: a child refers to another aggregate by its id, {ById("{3}")}.");

    public static readonly StartupCheck ChildNavigatesAway = new(Area,
        "{0}.{1} navigates from {0}, a child row of {2}, to {3}: a child navigates to nothing but its root, so a row "
        + "below a child (a grandchild) or beside it isn't part of what {4}'s version covers. Fix: a value of the child is a "
        + $"complex type on its row; a row of its own is a child of {{4}} ({ChildShape}); another aggregate is referred to "
        + $"by its id, {ById("{3}")}.");

    public static readonly StartupCheck NavigatesToChild = new(Area,
        "{0}.{1} navigates to {2}, a child row of {3}: a part is reached only through "
        + $"its root, whose version covers it. Fix: refer to the aggregate by its root's id, {ById("{4}")}; a part others "
        + "must reach on its own is an aggregate of its own.");

    public static readonly StartupCheck KeyToChild = new(Area,
        "{0} holds a key to {1}, a child row of {2}: a part has no identity outside its "
        + "aggregate, and a row keyed below it (a grandchild) isn't one a version covers. Fix: refer to the aggregate by its root's id, "
        + $"{ById("{3}")}; what's below a child is a value on its row, or a child of {{3}}.");

    public static readonly StartupCheck CompositeChildKey = new(Area,
        "{0}, a child row of {1}, is keyed by more than one column, where a child's key is its identity within the aggregate, held by "
        + "one column. Fix: key it by one id (Guid Id, from context.NewId()); what's unique within the root is a unique index "
        + "(HasIndex(x => new {{ x.{2}Id, x.Name }}).IsUnique()).");

    public static readonly StartupCheck ChildNoVersion = new(Area,
        "{0}, a child row of {1}, has no version, Postgres's xmin, which says under its root's lock whether it's the row this "
        + "operation read. Fix: leave it to configurationBuilder.AddLeveeConventions(), which maps it as every root's is (declare "
        + $"{NoVersionDeclared} on it to read it), and rename no column to xmin.");

    public static readonly StartupCheck ChildKeyType = new(Area,
        "{0}, a child row of {1}, is keyed by {2}, where a child is keyed as every save reads and compares it "
        + "alike. " + KeyFix("{0}"));

    /// <summary>{3} is the key's delete behavior, {4} ", optional" when it is.</summary>
    public static readonly StartupCheck ChildParentKey = new(Area,
        "{0}, a child row of {1}, is held by a key to {2} that's optional, isn't deleted with it, or isn't its primary "
        + "key ({3}{4}), so a child could outlive its root or be taken out of "
        + "{5} and left behind. Fix: a required key to the root's id, deleted with it (EF's default for a required key): "
        + "HasMany(x => x.{5}).WithOne().HasForeignKey(c => c.{2}Id).IsRequired(), so a child taken out "
        + "of the collection is deleted.");

    public static readonly StartupCheck NotLoaded = new(Area,
        "{0} isn't loaded with {1}, so a root could be changed over some of its children as if they were all of them. "
        + "Fix: leave it auto-included, as configurationBuilder.AddLeveeConventions() maps it (no AutoInclude(false)); an aggregate always "
        + "loads whole.");

    private const string ReadHoldFix =
        "Fix: hold the derived write from an operation that may write {1}, a platform operation (Platform = true on its [Operation]); "
        + "or derive it from a root of the caller's own scope.";

    /// <summary>{2} is the root's table, {3} what its policies make it ("shared across scopes", "a parent's rows").</summary>
    public static readonly StartupCheck ReadHoldShared = new(Area,
        "{0} is held to the {1} it read, but {2} is {3}, which only platform operations write, and {0} isn't one. Its commit takes "
        + "the root for share, which Postgres holds to the row's update policy, so every call would fail. " + ReadHoldFix);

    /// <summary>{0} is each table and the trigger it lacks; {1} the context; {2} Levee's schema as both calls take it, none for
    /// public; {3} the grants' role and <c>--schema</c>, none for public.</summary>
    public static readonly StartupCheck AggregateUnheld = new(Area,
        "An aggregate's tables aren't held by Levee's triggers as the model maps them ({0}), so a write past the unit of work (raw SQL, a "
        + "set-based update) would move no version, or change an aggregate a versioned operation isn't held to. Fix: "
        + "migrationBuilder.UpgradeLeveeSchema({2}) then migrationBuilder.HoldAggregates<{1}>({2}) in the owner's migration that creates or changes "
        + "those tables, after them, or in a new one; then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants{3}).");

    /// <summary>{1} is the types it added keyed by an id its call made.</summary>
    public static readonly RunTimeCheck ConflictsRepeatable = new(Area,
        "{0} declares Idempotency.Conflicts, a repeat refused, but it creates {1} keyed by context.NewId(), a new id each call, and nothing "
        + "it adds is unique on its own, so a repeat makes a second one. Fix: take the id from the input, so the caller picks it and a "
        + "repeat is refused by the key (Guid Id in the operation, the conventional create); or declare what's unique in the model "
        + RunTimeCheck.Literal("(HasIndex(x => new { x.<YourTenant>, x.<YourNaturalKey> }).IsUnique())") + ", unfiltered and over no column holding a made id; "
        + "or declare Idempotency.Idempotent where a repeat is harmless.");

    /// <summary>{2} is the root's table.</summary>
    public static readonly RunTimeCheck ReadHoldUnwritable = new(Area,
        "{0} is held to the {1} it read, which this scope may read but not write ({2}'s update policy is narrower than its select "
        + "policy: shared across scopes, a parent's rows). Its commit takes the root for share, which Postgres holds to the update "
        + "policy, so the hold would never be taken and every call would fail. " + ReadHoldFix);

    public static readonly StartupCheck Stray = new(Area,
        "{0} is deleted with {1} (a cascade key) but isn't one of "
        + "its child rows: {1} doesn't hold it in a collection, so a change to it is no change of the root "
        + $"and no version covers it. Fix: if it's part of the aggregate, hold it from the root ({ChildShape}); if it's an aggregate of its own, "
        + $"make it an IAggregateRoot and refer to the other by its id, {ById("{1}")}.");
}
