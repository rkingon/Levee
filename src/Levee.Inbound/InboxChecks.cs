namespace Levee.Inbound;

internal static class InboxChecks
{
    private const string Area = "Inbound";

    public static readonly RunTimeCheck AdminUninstalled = new(Area,
        "{0} administers vendors' deliveries, and the installed inbound module is from before 0.18.0, which has no staff functions. Fix: as the owner, run "
        + "LeveeSchema.Modules(LeveeComposition.Modules) where the Tool runs, then the grants, before the Hosts start.");

    public static readonly RunTimeCheck HeldUnderParent = new(Area,
        "The inbound source {0} holds its connections open from {1}, whose table is isolated under a parent: its holder's credential is read as the connection, "
        + "and a parent's level reads only in a transaction that can't hold the holder's claim. Fix: hold it from a scope's, a partition's or the platform's root, "
        + "o.HoldFrom<<YourRoot>>(where: r => r.<YourEnabled>), its table isolated by EnableScopeIsolation, EnableScopePartitionIsolation or ShareAcrossScopes.");

    public static readonly RunTimeCheck RootUnstored = new(Area,
        "The inbound source {0} connects from {1}, but no store of Levee's reads it here. Fix: AddLeveePostgres<<YourDbContext>>() in every Host "
        + "that accepts or processes its deliveries, its context mapping {1}.");

    public static readonly RunTimeCheck KeptUnrooted = new(Area,
        "The inbound source {0} kept a delivery for a root none of its roots here ({1}) is: this Host's configuration hasn't it yet, or it was removed. "
        + "It's tried again, its attempts counting, so a Host that has the root processes it. Fix: run every Host with the source's same roots; "
        + "a delivery whose attempts this spends is replayed once they do.");

    public static readonly RunTimeCheck KeyUnreachable = new(Area,
        "The inbound source {0}'s connection {1} couldn't open its webhook key: the key ring couldn't reach its key (its store, or what protects it, "
        + "didn't answer). The vendor is answered 503, so it tries again. Fix: keep the ring's key store and its protection (the KMS key, Key Vault) "
        + "reachable from every node that accepts deliveries.");

    public static readonly StartupCheck RootUnstoredAtStart = new(Area,
        "The inbound sources {0} connect from an aggregate root, but no store of Levee's reads it here, so none of their deliveries would be "
        + "accepted. Fix: AddLeveePostgres<<YourDbContext>>() in every Host that accepts or processes their deliveries, its context mapping each root.");

    public static readonly StartupCheck HeldPortUnbound = new(Area,
        "The inbound source {0} is held open by {1}, but no adapter of it is bound here, so no holder could run. Fix: reference the Adapter project whose "
        + "[Adapter(TakesCredentials = true)] class implements {1} where this Host composes, so its generated registration binds it.");

    public static readonly RunTimeCheck NotRegistered = new(Area,
        "{0} is mapped as a webhook but isn't registered. Fix: AddLeveeInbound<{0}, TRecord>(name, o => o.Connect = ...) where the app composes.");

    public static readonly RunTimeCheck Unsealed = new(Area,
        "The inbound source {0} has nothing to seal a delivery with: Levee's jobs aren't composed here, or have no args protector. "
        + "Fix: call AddLeveeOxbow(...).AddLeveeJobs().AddArgsEncryption(...) (Oxbow.DataProtection, which Levee.Inbound brings), "
        + "over a key ring every node shares, in every Host that accepts or processes deliveries.");

    public static readonly StartupCheck UnsealedAtStart = new(Area,
        "The inbound sources {0} keep what they accept sealed, and Levee's jobs here have no args protector: nothing would seal a delivery or what its processing keeps, so the app doesn't start. "
        + "Fix: call AddLeveeOxbow(...).AddLeveeJobs().AddArgsEncryption(...) (Oxbow.DataProtection, which Levee.Inbound brings), "
        + "over a key ring every node shares, in every Host that accepts or processes deliveries.");

    public static readonly RunTimeCheck ParentUnheld = new(Area,
        "The inbound source {0}'s connection is bound under the parent {2}, but its caller, a {1}, isn't held to that parent: its writes would run where nothing holds them. "
        + "Fix: make the connection's caller an IParentScopedPrincipal whose ParentKey is the binding's parent.");

    public static readonly RunTimeCheck PlatformNotSystem = new(Area,
        "The inbound source {0}'s connection is bound to the platform, but its caller, a {1}, isn't the system: a vendor account the platform holds acts for no tenant or member. "
        + "Fix: make the connection's caller a SystemPrincipal named for the vendor's account (new SystemPrincipal(\"<vendor account>\")), where the app composes.");

    public static readonly RunTimeCheck HolderUnbound = new(Area,
        "The inbound source {0}'s connection makes its caller a {1} holding {2}, and binds its deliveries to {3}: a delivery runs as the holder its root's row is held by, "
        + "and as none where there's none. Fix: connect a holder's deliveries from its own row, o.ConnectFrom<<YourRoot>, <YourKey>>([r => r.<YourKeyA>, r => r.<YourKeyB>], k => k.<YourSecret>) on a table held by "
        + "migrationBuilder.EnableScopeHolderIsolation, whose rows Levee binds to their holder; a Connect from settings makes a caller that holds none.");

    public static readonly RunTimeCheck OutsideHandler = new(Area,
        "A vendor's deliveries were {0} outside an operation's handler (an access policy, an admission, a task left running), where no transaction or scope holds what's reached. "
        + "Fix: take IInboundDeliveries in the handler of the operation that reads or replays them.");

    public static readonly RunTimeCheck ReplayFromRead = new(Area,
        "{0} replays a vendor's delivery, but declares no write: a replay queues the delivery's processing again. "
        + "Fix: declare the operation a write (Effects = Effects.Write, Idempotency = Idempotency.Idempotent), and replay from its handler.");
}
