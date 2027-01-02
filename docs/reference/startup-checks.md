# Startup checks

<!-- generated from each StartupCheck in Levee's packages by tests/Levee.Docs.Tests: LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests rewrites it. -->

What Levee refuses as an app starts, before its first operation, each with what's wrong, then `Fix:` and the shape to
write. "…" is what the check names from the app it found. What Postgres holds is checked against the database the
context's own connection reaches; a database start didn't reach (a connection chosen per call, a server restarted
since) is checked by its first operation, which fails with the same message.

## Aggregates

### Aggregate unheld

```text wrap
An aggregate's tables aren't held by Levee's triggers as the model maps them (…), so a write past the unit of work (raw SQL, a set-based update) would move no version, or change an aggregate a versioned operation isn't held to. Fix: migrationBuilder.UpgradeLeveeSchema(…) then migrationBuilder.HoldAggregates<…>(…) in the owner's migration that creates or changes those tables, after them, or in a new one; then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants…).
```

### Child complex

```text wrap
….…, on …, a child row of …, is a complex type kept in JSON or one that may be absent, where a child's values are its own row's columns, each audited as it changes. Fix: a required complex type mapped to columns (ComplexProperty(x => x.…), no ToJson); a list of them is child rows of … (HasMany(t => t.Members).WithOne().HasForeignKey(m => m.TeamId).IsRequired(), Members a read-only view of a private List<Member> _members, Member an entity of its own with one key (Guid Id, from context.NewId()) on a table of its own, and what's unique among a team's members a unique index on that table (HasIndex(m => new { m.TeamId, m.Email }).IsUnique()); in its migration, the team's scope on the child too (EnableScopeIsolation("team_members", "tenant_id") and HoldChildToRoot("team_members", "team_id", "teams", "id", "tenant_id"))).
```

### Child inheritance

```text wrap
…, a child row of …, is in an inheritance hierarchy, whose rows span tables or types one shape doesn't hold. Fix: a child is a class of its own on one table; a variation of it is a value on its row (a kind, a complex type).
```

### Child key type

```text wrap
…, a child row of …, is keyed by …, where a child is keyed as every save reads and compares it alike. Fix: key … by a Guid (from context.NewId()), a number or text, or a typed id over one (public readonly record struct …Id(Guid Value), its key mapped with HasConversion(id => id.Value, value => new …Id(value))).
```

### Child many to many

```text wrap
….… links …, a child row of …, to … many-to-many, through a join table no version covers. Fix: a child refers to another aggregate by its id, HasOne<…>().WithMany().HasForeignKey(x => x.…Id).OnDelete(DeleteBehavior.Restrict), with no navigation, which also has one save insert the one it refers to first.
```

### Child navigates away

```text wrap
….… navigates from …, a child row of …, to …: a child navigates to nothing but its root, so a row below a child (a grandchild) or beside it isn't part of what …'s version covers. Fix: a value of the child is a complex type on its row; a row of its own is a child of … (HasMany(t => t.Members).WithOne().HasForeignKey(m => m.TeamId).IsRequired(), Members a read-only view of a private List<Member> _members, Member an entity of its own with one key (Guid Id, from context.NewId()) on a table of its own, and what's unique among a team's members a unique index on that table (HasIndex(m => new { m.TeamId, m.Email }).IsUnique()); in its migration, the team's scope on the child too (EnableScopeIsolation("team_members", "tenant_id") and HoldChildToRoot("team_members", "team_id", "teams", "id", "tenant_id"))); another aggregate is referred to by its id, HasOne<…>().WithMany().HasForeignKey(x => x.…Id).OnDelete(DeleteBehavior.Restrict), with no navigation, which also has one save insert the one it refers to first.
```

### Child no version

```text wrap
…, a child row of …, has no version, Postgres's xmin, which says under its root's lock whether it's the row this operation read. Fix: leave it to configurationBuilder.AddLeveeConventions(), which maps it as every root's is (declare uint Version { get; private set; } on it to read it), and rename no column to xmin.
```

### Child parent key

```text wrap
…, a child row of …, is held by a key to … that's optional, isn't deleted with it, or isn't its primary key (……), so a child could outlive its root or be taken out of … and left behind. Fix: a required key to the root's id, deleted with it (EF's default for a required key): HasMany(x => x.…).WithOne().HasForeignKey(c => c.…Id).IsRequired(), so a child taken out of the collection is deleted.
```

### Child table

```text wrap
…, a child row of …, is mapped to no table, split across several, read from somewhere else (a view, SQL, a function), or shares a table with another type, where a child is one row of a table of its own. Fix: map it to one table of its own (ToTable("…")); a value of it is a complex type on that row.
```

### Composite child key

```text wrap
…, a child row of …, is keyed by more than one column, where a child's key is its identity within the aggregate, held by one column. Fix: key it by one id (Guid Id, from context.NewId()); what's unique within the root is a unique index (HasIndex(x => new { x.…Id, x.Name }).IsUnique()).
```

### Composite root key

```text wrap
… holds child rows (…) but is keyed by more than one column, where a child is held to its root by one id. Fix: key … by one id, a typed id in Kernel (public readonly record struct …Id(Guid Value), from context.NewId()); the rest of its key is values on its row.
```

### Key to child

```text wrap
… holds a key to …, a child row of …: a part has no identity outside its aggregate, and a row keyed below it (a grandchild) isn't one a version covers. Fix: refer to the aggregate by its root's id, HasOne<…>().WithMany().HasForeignKey(x => x.…Id).OnDelete(DeleteBehavior.Restrict), with no navigation, which also has one save insert the one it refers to first; what's below a child is a value on its row, or a child of ….
```

### Many to many

```text wrap
….… links … to … many-to-many, through a join table whose rows no version covers. Fix: the link is a child row of …, an entity of its own holding the other's id (HasMany(t => t.Members).WithOne().HasForeignKey(m => m.TeamId).IsRequired(), Members a read-only view of a private List<Member> _members, Member an entity of its own with one key (Guid Id, from context.NewId()) on a table of its own, and what's unique among a team's members a unique index on that table (HasIndex(m => new { m.TeamId, m.Email }).IsUnique()); in its migration, the team's scope on the child too (EnableScopeIsolation("team_members", "tenant_id") and HoldChildToRoot("team_members", "team_id", "teams", "id", "tenant_id")); the link's key to the other aggregate HasOne<…>().WithMany().HasForeignKey(x => x.…Id).OnDelete(DeleteBehavior.Restrict), with no navigation, which also has one save insert the one it refers to first).
```

### Marked key

```text wrap
…'s key … is marked secret or personal, but the audit names every row it writes by its key, in the clear, append-only. Fix: a key is an identity, not personal data: key … by an id of its own (Guid Id, from context.NewId()) and keep the personal value in a column of its own, marked there.
```

### Named twice

```text wrap
… names its inputs … twice. Fix: one HasInputs("…", ...) on …, its child rows' with WithParts; another value's inputs under a name of its own.
```

### Navigates to child

```text wrap
….… navigates to …, a child row of …: a part is reached only through its root, whose version covers it. Fix: refer to the aggregate by its root's id, HasOne<…>().WithMany().HasForeignKey(x => x.…Id).OnDelete(DeleteBehavior.Restrict), with no navigation, which also has one save insert the one it refers to first; a part others must reach on its own is an aggregate of its own.
```

### Navigates to one

```text wrap
….… navigates to one …, an entity, from an aggregate root: a child row is one of a collection, and an entity … refers to is no part of it. Fix: hold parts as child rows (HasMany(t => t.Members).WithOne().HasForeignKey(m => m.TeamId).IsRequired(), Members a read-only view of a private List<Member> _members, Member an entity of its own with one key (Guid Id, from context.NewId()) on a table of its own, and what's unique among a team's members a unique index on that table (HasIndex(m => new { m.TeamId, m.Email }).IsUnique()); in its migration, the team's scope on the child too (EnableScopeIsolation("team_members", "tenant_id") and HoldChildToRoot("team_members", "team_id", "teams", "id", "tenant_id"))), a single value as a complex type on the root's row (ComplexProperty); an aggregate of its own is referred to by its id, HasOne<…>().WithMany().HasForeignKey(x => x.…Id).OnDelete(DeleteBehavior.Restrict), with no navigation, which also has one save insert the one it refers to first.
```

### Navigates to root

```text wrap
….… navigates to …, another aggregate's root, from an aggregate root: a change there isn't a change of …, so its version doesn't cover it. Fix: refer to it by its id: a key with no navigation, HasOne<…>().WithMany().HasForeignKey(x => x.…Id).OnDelete(DeleteBehavior.Restrict), with no navigation, which also has one save insert the one it refers to first.
```

### No column to touch

```text wrap
… holds child rows (…), so a change to one is written as a write of …'s row, but it has no column it may set to itself: its key is the store's (an identity) and nothing else is its own. Fix: give … a column of its own besides its key (its scope's key, a name), or key it by an id the app makes (context.NewId()).
```

### No version

```text wrap
… is an aggregate root without a version, so two operations changing it at once would both commit and one change would be lost. Fix: in the context, override ConfigureConventions(ModelConfigurationBuilder configurationBuilder) and call configurationBuilder.AddLeveeConventions(), which maps every root's version to xmin (declare uint Version { get; private set; } on the root to read it); a token of the app's own, or a version mapped to another column, isn't one.
```

### Not a part

```text wrap
…'s inputs … name its …, which isn't a collection of …'s child rows. Fix: WithParts(x => x.<YourChildRows>, c => new { c.<YourMember> }) over a collection the aggregate holds as child rows.
```

### Not loaded

```text wrap
… isn't loaded with …, so a root could be changed over some of its children as if they were all of them. Fix: leave it auto-included, as configurationBuilder.AddLeveeConventions() maps it (no AutoInclude(false)); an aggregate always loads whole.
```

### Owned

```text wrap
… navigates to …, an owned type: an entity with a key of its own that EF keeps on the owner's row or a table of its own by its own rules, which one shape can't hold. Fix: a part with rows of its own is a child row, an ordinary entity: HasMany(t => t.Members).WithOne().HasForeignKey(m => m.TeamId).IsRequired(), Members a read-only view of a private List<Member> _members, Member an entity of its own with one key (Guid Id, from context.NewId()) on a table of its own, and what's unique among a team's members a unique index on that table (HasIndex(m => new { m.TeamId, m.Email }).IsUnique()); in its migration, the team's scope on the child too (EnableScopeIsolation("team_members", "tenant_id") and HoldChildToRoot("team_members", "team_id", "teams", "id", "tenant_id")); a value with no constraint of its own is a complex type on the row (ComplexProperty, or ComplexCollection(...).ToJson() for a list).
```

### Reaching

```text wrap
… refers to … by a key whose delete … …: deleting it would write this aggregate, which no version covers. Fix: OnDelete(DeleteBehavior.Restrict) on that key, HasOne<…>().WithMany().HasForeignKey(...).OnDelete(DeleteBehavior.Restrict), with no navigation; what follows from the delete is an operation on this aggregate of its own.
```

### Read hold shared

```text wrap
… is held to the … it read, but … is …, which only platform operations write, and … isn't one. Its commit takes the root for share, which Postgres holds to the row's update policy, so every call would fail. Fix: hold the derived write from an operation that may write …, a platform operation (Platform = true on its [Operation]); or derive it from a root of the caller's own scope.
```

### Root inheritance

```text wrap
… is an aggregate root in an inheritance hierarchy, whose rows span tables or types one version doesn't cover. Fix: a root is a class of its own, mapped to one table; a variation of it is a value of the root (a kind, a complex type), or an aggregate of its own.
```

### Root key type

```text wrap
… holds child rows (…) but is keyed by …, where a root holding children is keyed as every save orders and reads it alike. Fix: key … by a Guid (from context.NewId()), a number or text, or a typed id over one (public readonly record struct …Id(Guid Value), its key mapped with HasConversion(id => id.Value, value => new …Id(value))).
```

### Root key unaudited

```text wrap
… holds child rows (…) but is keyed by a … column, where the audit names a root holding children by a uuid or integer key: its children's changes would be kept under no aggregate. Fix: key … by a Guid (from context.NewId()) or an integer, stored as one, or a typed id over one (public readonly record struct …Id(Guid Value), its key mapped with HasConversion(id => id.Value, value => new …Id(value))); a natural key is a unique index beside it.
```

### Root table

```text wrap
… is an aggregate root mapped to no table, split across several, or read from somewhere else than its table (a view, SQL, a function), where its version is one row's. Fix: map the root to one table of its own, read and written there; what it holds is a value on its row or a child row in a table of the child's own.
```

### Shared child

```text wrap
… is held by both ….… and ….…, so no one root's version covers it. Fix: a child row belongs to one root type; what both hold is a child type of each (… for one, a type of its own for the other), or an aggregate of its own, referred to by its id.
```

### Stray

```text wrap
… is deleted with … (a cascade key) but isn't one of its child rows: … doesn't hold it in a collection, so a change to it is no change of the root and no version covers it. Fix: if it's part of the aggregate, hold it from the root (HasMany(t => t.Members).WithOne().HasForeignKey(m => m.TeamId).IsRequired(), Members a read-only view of a private List<Member> _members, Member an entity of its own with one key (Guid Id, from context.NewId()) on a table of its own, and what's unique among a team's members a unique index on that table (HasIndex(m => new { m.TeamId, m.Email }).IsUnique()); in its migration, the team's scope on the child too (EnableScopeIsolation("team_members", "tenant_id") and HoldChildToRoot("team_members", "team_id", "teams", "id", "tenant_id"))); if it's an aggregate of its own, make it an IAggregateRoot and refer to the other by its id, HasOne<…>().WithMany().HasForeignKey(x => x.…Id).OnDelete(DeleteBehavior.Restrict), with no navigation, which also has one save insert the one it refers to first.
```

### Two collections

```text wrap
… holds … rows in two collections, … and …, so which a row is in, and what removing it from one does, is two keys' to say. Fix: one collection per child type; what tells them apart is a value on … (a role, a kind), and the root shows each as a filter of the one collection.
```

### Unmapped

```text wrap
…'s inputs … name ….…, which isn't a scalar column its table maps. Fix: name a mapped property of …'s own row (not its version, a navigation, an array or a value inside a complex type); a value the derived value reads from elsewhere is in its fingerprint of its own.
```

### Version moved

```text wrap
…'s version, …, is mapped to the column "…", not xmin, Postgres's own row version, so no write moves it and two operations changing it at once would both commit. Fix: leave the version on xmin, where configurationBuilder.AddLeveeConventions() maps it: skip … in a naming pass, or map it ….HasColumnName("xmin").
```

## Caching

### Uncacheable

```text wrap
… is [Cached], but …. Fix: …
```

## Clients, catalog & MCP

### Default changed

```text wrap
….… defaults to …, which the wire writes as … and reads back as something else. Fix: a default the wire writes as itself, or none (LEVEE104).
```

### Default null

```text wrap
….… defaults to null, which the member doesn't take, so what a caller that leaves it out is read as can't be written back. Fix: make it nullable, or default to a value (LEVEE104).
```

### Default unwritable

```text wrap
….… defaults to a value the wire can't write and read back (…). Fix: a default the wire writes as itself, or none (LEVEE104).
```

### Destructive unfit

```text wrap
… declares Destructive and …. Fix: a destructive operation is a write a person approves call by call: Idempotency.Idempotent or Conflicts, no [Secret] in its input; or take Destructive off a read (LEVEE260).
```

### Dictionary key

```text wrap
… is keyed by …. Fix: key it by a string, number, Guid, date or enum (LEVEE104).
```

### End unfit

```text wrap
… ends its partition (EndsPartition = true) and …. Fix: … (LEVEE293).
```

### External unheld

```text wrap
… acts outside the platform (Effects.External) and declares Idempotency.…, but what it did there no rollback undoes, and a request is retried, a job and a process run at least once. Fix: declare Idempotency.Idempotent: through Levee.Http each act at a vendor is harmless to repeat by construction: an action that only reads, one idempotent by what it is, or one held by the vendor's idempotency key taken from this operation's input (LEVEE105).
```

### Join unfit

```text wrap
… joins its caller to a partition (Joins = Join.…) and …. Fix: … (LEVEE129).
```

### Json attribute

```text wrap
… carries […]. Fix: values, lists and dictionaries of them, plain positional records whose members are their parameters, and an abstract record with no members whose [JsonDerivedType] subtypes are such records (LEVEE104).
```

### Many dimensional array

```text wrap
… is a many-dimensional array. Fix: an array of arrays (LEVEE104).
```

### Named twice

```text wrap
Two operations are named …: … and …, and a name is one operation's on every surface. Fix: rename the app's own, its name what its clients already call kept by the other's; a module of Levee's own composed twice is referenced at one release (LEVEE103).
```

### Not a choice

```text wrap
… isn't a choice of shapes the wire reads: no members, no base, each subtype deriving from it with a discriminator. Fix: values, lists and dictionaries of them, plain positional records whose members are their parameters, and an abstract record with no members whose [JsonDerivedType] subtypes are such records (LEVEE104).
```

### Not in language

```text wrap
… isn't in the contract language. Fix: values, lists and dictionaries of them, plain positional records whose members are their parameters, and an abstract record with no members whose [JsonDerivedType] subtypes are such records (LEVEE104).
```

### Not own record

```text wrap
… is …'s, not the contract's own. Fix: values, lists and dictionaries of them, plain positional records whose members are their parameters, and an abstract record with no members whose [JsonDerivedType] subtypes are such records (LEVEE104).; a record several Contracts projects carry is declared once, [SharedRecord], in a Contracts project they reference
```

### Not positional

```text wrap
… has a member or constructor besides its parameters, or a JSON attribute on one. Fix: values, lists and dictionaries of them, plain positional records whose members are their parameters, and an abstract record with no members whose [JsonDerivedType] subtypes are such records (LEVEE104).
```

### Parent level acts

```text wrap
… runs at a parent's level (Level = ScopeLevel.Parent) and …. Fix: … (LEVEE124).
```

### Read answers secret

```text wrap
… only reads, but its …'s … is a [Secret], which is shown once: a read answers it every time. Fix: personal data is [property: Personal], kept out of the audit and outcomes but answered; a secret is answered only by the write that makes it, in a result no read answers (LEVEE116).
```

### Record base

```text wrap
… derives from …: a record's only base is the choice of shapes that names it. Fix: values, lists and dictionaries of them, plain positional records whose members are their parameters, and an abstract record with no members whose [JsonDerivedType] subtypes are such records (LEVEE104).
```

### Tool name too long

```text wrap
… (…) is the MCP tool …, longer than the 64 characters a tool's name may be. Fix: a shorter name, at most 64 characters with each dot an underscore (LEVEE103).
```

### Tool named twice

```text wrap
… and … would both be the MCP tool … (each dot an underscore): … and …. Fix: rename the app's own so the two differ apart from where a dot and an underscore stand (LEVEE103).
```

### Value object enum

```text wrap
… is a value object written as the enum …, whose names the catalog doesn't show through it. Fix: make the member's type … itself, or write the value object as a string, [ValueObject(typeof(string))] (LEVEE104).
```

### Word described twice

```text wrap
The access word '…' is described … times, and a person consenting reads one line for it. Fix: keep one [assembly: AccessWord("…", "<YourLine>")], in the project whose own operations declare it (LEVEE154).
```

### Word undeclared

```text wrap
The access word '…' is described, and no operation of the catalog declares it, so its line describes nothing a caller can be granted. Fix: remove the [assembly: AccessWord] describing '…', or name the word its operations declare (LEVEE154).
```

### Word unfit

```text wrap
The access word '…' is described by an [assembly: AccessWord] that can't be shown to a person consenting: …. Fix: one line, written to them, [assembly: AccessWord("…", "<YourLine>")] (LEVEE154).
```

## Connections

### Endpoint twice

```text wrap
… keeps two tenant's endpoints, … and …, and every sealed credential on a row is held to its one endpoint's origin. Fix: a connection of its own for each endpoint, its secret on the same row.
```

### Key ring that doesnt seal

```text wrap
… keeps sealed credentials, but the Data Protection key ring doesn't open what it seals: …. Fix: make the ring readable and writable by every node (its key store reachable, its keys' protection, a KMS key or a certificate, available here).
```

### No key ring for sealed credentials

```text wrap
… keeps sealed credentials, but no Data Protection key ring is registered to seal them. Fix: register the key ring every node shares, persisted and protected at rest, under one application name: services.AddDataProtection().SetApplicationName("<your-app>").PersistKeysTo...(...).ProtectKeysWith...(...), the ring Oxbow's AddArgsEncryption uses too.
```

### Sealed in a complex value

```text wrap
… keeps a sealed credential in a complex value, …, which no row's key names apart from the row it's on. Fix: a Sealed<TCredential> property directly on an entity of its own table, keyed by one Guid the app assigns (Guid Id, from context.NewId(), or a typed id over one); the connection's other values may stay in the complex value.
```

### Sealed off a table

```text wrap
… keeps a sealed credential, …, but isn't mapped to one table of its own (a view, SQL, a function), so it has no row to seal it to. Fix: a Sealed<TCredential> property directly on an entity of its own table, keyed by one Guid the app assigns (Guid Id, from context.NewId(), or a typed id over one).
```

### Sealed on a generated key

```text wrap
… keeps a sealed credential, …, but its key … is generated by the store, so it isn't known when the credential is sealed. Fix: a Sealed<TCredential> property directly on an entity of its own table, keyed by one Guid the app assigns (Guid Id, from context.NewId(), or a typed id over one), its key mapped ValueGeneratedNever().
```

### Sealed on a key that isnt one uuid

```text wrap
… keeps a sealed credential, …, but isn't keyed by one UUID, which its ciphertext is bound to. Fix: a Sealed<TCredential> property directly on an entity of its own table, keyed by one Guid the app assigns (Guid Id, from context.NewId(), or a typed id over one).
```

## Consents

### Begin not a consent

```text wrap
The consent's begin at … returns …, and a begin answers the operation that begins the consent, which Levee sends as the browser's session. Fix: return the connect operation from what the route binds, your page's type in place of YourFormPage: app.MapLeveeConsent<YourFormPage>("…", (string <yourKey>) => new <YourConnect>(<yourKey>), "<your-callback>", callback => new <YourFinish>(callback), LeveeIdentitySession.Scheme, LeveeSignIn.Principal), its operation answering OAuthConsentRequest.
```

### Callback not literal

```text wrap
A consent's callback is mapped at …, which isn't a literal path, and the begin holds the vendor's redirect URI to the very path its callback answers. Fix: one literal path for each provider's callback, under a literal prefix, the path its redirect URI names, your page's type in place of YourFormPage: app.MapLeveeConsent<YourFormPage>("<your-form-path>", (string <yourKey>) => new <YourConnect>(<yourKey>), "/<your-provider>/callback", callback => new <YourFinish>(callback), LeveeIdentitySession.Scheme, LeveeSignIn.Principal).
```

### Callback twice

```text wrap
Two consents map their callback at …, so the vendor's return would reach one of them, or neither. Fix: one MapLeveeConsent for each callback, every other form that begins it added to it, your page's type in place of YourFormPage and the other's in place of YourOtherFormPage: app.MapLeveeConsent<YourFormPage>("<your-form-path>", (string <yourKey>) => new <YourConnect>(<yourKey>), "…", callback => new <YourFinish>(callback), LeveeIdentitySession.Scheme, LeveeSignIn.Principal).Form<YourOtherFormPage>("<your-other-form-path>", (string <yourKey>) => new <YourConnect>(<yourKey>)).
```

### No antiforgery

```text wrap
A consent's callback is mapped at …, and its begin is a form's POST checked by antiforgery, which isn't registered here. Fix: register it where the Host composes, services.AddAntiforgery(), or name its pages, your page's type in place of YourConsentRefusedPage: services.AddLeveeHostPages(o => o.ConsentRefused<YourConsentRefusedPage>()), which composes it.
```

### No components

```text wrap
The consent's form at … is the app's page, …, a component, and this Host renders no Razor components. Fix: name its pages where the Host composes, your page's type in place of YourConsentRefusedPage: services.AddLeveeHostPages(o => o.ConsentRefused<YourConsentRefusedPage>()), which composes them.
```

## Inbound

### Child key not uuid

```text wrap
The inbound source … polls … per child of … by …, which isn't a Uuid as the database holds it: a child is listed by its root's key. Fix: hold …'s key in ….… as its own Guid (or the typed id … is keyed by), public Guid … { get; private set; }.
```

### Child not its roots

```text wrap
The inbound source … polls … per child of … by …, but … is a part of …'s aggregate, held to it by its own key: a child named by another key would be polled as a connection it isn't under. Fix: o.PolledPer<…, …>(c => c.…, c => c.<YourVendorName>), its root's own key.
```

### Child unisolated

```text wrap
The inbound source … polls per child of …, but its table … isn't isolated as Levee's own policies isolate a table: …. A child is polled only where its owner is its connection's, so it's proven before any is. Fix: in the migration that creates the table, migrationBuilder.EnableScopeIsolation("<your_table>", "<YourOwnerColumn>") (or EnableScopePartitionIsolation, EnableScopeParentIsolation, ShareAcrossScopes) as its root's table is, and no policy of its own beside it.
```

### Child unmapped

```text wrap
The inbound source … polls per child of …, which … doesn't map. Fix: map … in …, its own table, keyed by one column, with its root's key a column of it.
```

### Held port unbound

```text wrap
The inbound source … is held open by …, but no adapter of it is bound here, so no holder could run. Fix: reference the Adapter project whose [Adapter(TakesCredentials = true)] class implements … where this Host composes, so its generated registration binds it.
```

### Held under parent

```text wrap
The inbound source … holds its connections open from …, whose table … is isolated under a parent: a holder's credential is read as the connection, and a parent's level reads only in a transaction that can't hold the holder's claim. Fix: hold it from a scope's, a partition's or the platform's root, its table isolated by migrationBuilder.EnableScopeIsolation, EnableScopePartitionIsolation or ShareAcrossScopes.
```

### Not installed

```text wrap
The inbound sources … keep what they accept in Levee's inbox, and …, so the app doesn't start. Fix: as the schema's owner, after the app's migrations, install Levee's modules, LeveeSchema.Modules(LeveeComposition.Modules) (dotnet levee new's Tool does), then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants <your_app_role> --jobs-role <your_jobs_role>); the Host starts once both have run.
```

### Root column unmapped

```text wrap
The inbound source … reads ….…, which isn't a column the model maps: Levee reads it from the row. Fix: map … as a column of …'s table.
```

### Root held in partition

```text wrap
The inbound source … connects from …, whose table … is isolated by partition and held by holder in …: a held row's delivery runs as its holder, which acts only in its own scope's key, so it could write in none of the partition's subscopes it's bound to. Fix: hold a holder's connections in a table isolated by scope, migrationBuilder.EnableScopeIsolation("<your_table>", "<YourOwnerColumn>") then EnableScopeHolderIsolation("<your_table>", "<YourHolderColumn>"), or leave a partition's root unheld.
```

### Root key not uuid

```text wrap
The inbound source … connects from …, whose key isn't one Uuid as the database holds it: a connection is named, sealed and polled by its Guid. Fix: key … by one Guid (or a typed id converted to one), public Guid Id { get; private set; }.
```

### Root unisolated

```text wrap
The inbound source … connects from …, but its table … isn't isolated as Levee's own policies isolate a table: …. A delivery is bound where the row's isolation puts it, so it's proven before any delivery is. Fix: in the migration that creates the table, migrationBuilder.EnableScopeIsolation("<your_table>", "<YourOwnerColumn>") for a scope's connection, EnableScopePartitionIsolation or EnableScopePartitionReadOnly for a partition's, EnableScopeParentIsolation for a parent's, or ShareAcrossScopes for the platform's, and no policy of its own beside it.
```

### Root unmapped

```text wrap
The inbound source … connects from …, which … doesn't map. Fix: map … in …, its own table, keyed by the Guid its sealed webhook keys are bound to.
```

### Root unstored at start

```text wrap
The inbound sources … connect from an aggregate root, but no store of Levee's reads it here, so none of their deliveries would be accepted. Fix: AddLeveePostgres<YourDbContext>() in every Host that accepts or processes their deliveries, its context mapping each root.
```

### Roots one table

```text wrap
The inbound source … connects from …, which share one table (…): a delivery is resolved to its root by the table its connection is a row of. Fix: connect from each table's root once.
```

### Uncomposed

```text wrap
The inbound sources … are registered, and the app doesn't compose Levee's inbound module, so nothing would keep, poll or process their deliveries. Fix: reference the Levee.Inbound package from the project that declares the app's context, <PackageReference Include="Levee.Inbound" />, and install it with LeveeSchema.Modules(LeveeComposition.Modules) where the Tool runs the grants.
```

### Unsealed at start

```text wrap
The inbound sources … keep what they accept sealed, and Levee's jobs here have no args protector: nothing would seal a delivery or what its processing keeps, so the app doesn't start. Fix: call AddLeveeOxbow(...).AddLeveeJobs().AddArgsEncryption(...) (Oxbow.DataProtection, which Levee.Inbound brings), over a key ring every node shares, in every Host that accepts or processes deliveries.
```

## Jobs

### App beyond enqueue

```text wrap
The app's role … isn't held to enqueuing on Oxbow's queue: …. Its operations' SQL would read or change every tenant's queued jobs. Fix: as the owner, run what dotnet levee db grants <app_role> --jobs-role <jobs_role> prints.
```

### Discard on read

```text wrap
… declares its discard …, but it doesn't write, and a discard records the end of a write's job, in the unit its success commits in. Fix: declare the discard on the write the job runs (Effects.Write), IDiscardedAs<TDiscard> on a write's operation, TDiscard an internal Effects.Write operation of its scope kind.
```

### Discard uncatalogued

```text wrap
…'s discard … isn't an operation in the catalog, so nothing would run it. Fix: declare it [Operation(..., Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)] with a handler.
```

### Discard unfit

```text wrap
…'s discard … …. Fix: declare it [Operation(..., Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)] in …'s scope kind, as LEVEE123 says.
```

### Drain hold

```text wrap
The drain …'s data source is the … login's, which Postgres:Logins:…:PoolMode declares a pooler in transaction mode, and this process works the drain's queue: a run holds the drain by a session lock across the transactions it commits, and the pooler hands the backend to another client between them, the lock still held on it. Fix: reach Postgres itself for the drain's login, the same database: o.DataSource = _ => LeveeDataSource.Create(builder.Configuration, builder.Environment, "<YourDrainLogin>"), its Host and Port Postgres's own, not the pooler's, with no PoolMode.
```

### Guard holds no operation

```text wrap
… a discard, and Oxbow's attempt guard holds a process's attempt alone, so such a job's run couldn't hold its own and every one would end as superseded. Fix: as the owner, run what dotnet levee db grants <app_role> --jobs-role <jobs_role> prints.
```

### Guard missing

```text wrap
Oxbow's queue isn't held to who enqueues: …. Fix: as the owner, run what dotnet levee db jobs-guard prints (an install from before 0.0.1-alpha.5), then what dotnet levee db grants <app_role> --jobs-role <jobs_role> prints.
```

### Jobs listen

```text wrap
Oxbow works the queue on the … login's data source, which Postgres:Logins:…:PoolMode declares a pooler in transaction mode: Oxbow listens on it for new jobs, and the pooler hands the backend, the LISTEN with it, to another client between transactions. Fix: reach Postgres itself for the jobs login, the same database: Postgres:Logins:…:Host and :Port Postgres's own, not the pooler's, with no PoolMode; or, to keep it behind the pooler, poll only: AddLeveeOxbow(<yourJobsDataSource>, o => o.PollOnly = true).
```

### Jobs role reach

```text wrap
The jobs role … reaches the app's tables (…), where Oxbow's worker needs only its own: a job's operation runs through the pipeline as the app's role. Fix: revoke them from … (revoke all on <table> from …); it holds Oxbow's grants alone.
```

### No connection

```text wrap
Oxbow's data source, …, has no database to connect to: its connection string is unset or names no server (…), so the Host doesn't start. Fix: in Development, run dotnet levee dev, which starts a Postgres for the app in Docker, migrates it as the owner and sets the Postgres settings (Postgres:Host, Postgres:Logins:app, Postgres:Logins:jobs) for each Host it runs; elsewhere, set …, a login granted by what dotnet levee db grants <your_app_role> --jobs-role <your_jobs_role> prints.
```

### No jobs role

```text wrap
Oxbow's data source connects as …, which isn't the jobs role: …. Fix: connect it as a login that is no superuser, doesn't bypass row-level security and owns nothing, granted as the jobs role by dotnet levee db grants <app_role> --jobs-role ….
```

### No protector

```text wrap
Jobs seal their inputs (AddLeveeJobs(sealSecrets: true)), and nothing is registered to seal them, so the first sealed job or process would fail as it's enqueued. Fix: services.AddDataProtection() with a key ring every node shares, and AddLeveeJobs(sealSecrets: true).AddArgsEncryption(o => o.UniqueKeySecret = Convert.FromBase64String(<yourSettings>.UniqueKeySecret)), the secret at least 32 random bytes, the same on every node, a [Secret] of a settings record (openssl rand -base64 32).
```

### No unique key

```text wrap
Jobs seal their inputs (AddLeveeJobs(sealSecrets: true)), and their sealing has no UniqueKeySecret (ArgsEncryptionOptions): a unique job's key is a keyed hash of its sealed input, and every process is sealed, so the first job or process enqueued with Unique would fail long after the start. Fix: services.AddDataProtection() with a key ring every node shares, and AddLeveeJobs(sealSecrets: true).AddArgsEncryption(o => o.UniqueKeySecret = Convert.FromBase64String(<yourSettings>.UniqueKeySecret)), the secret at least 32 random bytes, the same on every node, a [Secret] of a settings record (openssl rand -base64 32).
```

### Not installed

```text wrap
… a discard, and …: each job's end is recorded there before its discard is sent, so the app doesn't start. Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants <your_app_role> --jobs-role <your_jobs_role>); the Host starts once both have run.
```

### Not installed

```text wrap
… done once, and …: each marker is kept there before its effect is done, so the app doesn't start. Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants); the Host starts once both have run.
```

### Overgranted

```text wrap
The runtime role may write … past its writers (insert, update, delete or truncate), so a marker could be forged, settled or removed. Fix: as the schema's owner, run this release's grants (LeveeSchema.Grants, dotnet levee db grants), which reset the role to its read of it.
```

### Oxbow behind

```text wrap
Oxbow's queue public.…job is at schema version …, and Levee's functions call what version 4 installs (…job_insert, …job_cancel, …job_retry), so a job couldn't be enqueued, cancelled or retried. Fix: as the owner, before the grants, what dotnet levee db schema --jobs prints (LeveeJobsSchema.Create()), which applies Oxbow's migrations past the version installed; where the app's own migrations install Oxbow's tables, in a new migration of the app's: migrationBuilder.Sql(LeveeJobsSchema.Create()).
```

### Oxbow behind prefixed

```text wrap
Oxbow's queue public.…job is at schema version …, and Levee's functions call what version 4 installs (…job_insert, …job_cancel, …job_retry), so a job couldn't be enqueued, cancelled or retried. Fix: as the owner, once, before the grants, the SQL of OxbowSchema.GetMigrations(…, 4, "public", "…").
```

### Oxbow unreachable

```text wrap
Oxbow's queue public.…job records schema version …, but Levee's functions can't call …. Fix: as the owner, grant execute on each function to the role named beside it; one dropped since is made again, in one transaction, by its create function statement and its revoke from public, both from Oxbow's version 4 script (OxbowSchema.GetMigrations(3, 4, "public", "…")), then that grant.
```

### Oxbow unrecorded

```text wrap
Oxbow's queue public.…job is there, but public.…migration, where Oxbow records its schema version, isn't, so no migration can tell what it's to apply. Fix: as the owner, restore public.…migration with a row for each version the queue's tables are at, then apply Oxbow's migrations past it and the grants again.
```

### Several discards

```text wrap
… declares several discards (…), and a job's end is recorded by one. Fix: keep one IDiscardedAs<TDiscard>; what else its end does is that operation's handler's.
```

### Unmade

```text wrap
Jobs seal their inputs (AddLeveeJobs(sealSecrets: true)), and what seals them couldn't be made: … Fix: services.AddDataProtection() with a key ring every node shares, and AddLeveeJobs(sealSecrets: true).AddArgsEncryption(o => o.UniqueKeySecret = Convert.FromBase64String(<yourSettings>.UniqueKeySecret)), the secret at least 32 random bytes, the same on every node, a [Secret] of a settings record (openssl rand -base64 32).
```

### Worker is app

```text wrap
Oxbow works the queue as …, the app's role, which only enqueues: its worker can't claim or finish a job. Fix: give AddLeveeOxbow a data source of the jobs role's own (AddLeveeOxbow(_ => LeveeDataSource.Create(builder.Configuration, builder.Environment, "jobs"), ...)), a login of its own (Postgres:Logins:jobs) granted by dotnet levee db grants <app_role> --jobs-role <jobs_role>.
```

### Works without jobs role

```text wrap
This process works Oxbow's queue or periodic jobs (…) but was given no jobs role's data source: the app's role only enqueues. Fix: AddLeveeOxbow(_ => LeveeDataSource.Create(builder.Configuration, builder.Environment, "jobs"), o => ...) where the process works queues; AddLeveeOxbow(jobs: null) only where it works none.
```

## Metered usage

### Declared apart

```text wrap
The meter '…' is declared by … as … and by … as …: one name is one meter downstream, so the Host doesn't start. Fix: declare it alike everywhere, or name the second its own meter.
```

### No ledger

```text wrap
… recorded, and the app registers no store of Levee's to record a report in, so the Host doesn't start. Fix: services.AddLeveePostgres<YourDbContext>() where the app composes, or declare each observed alone (Recorded = false).
```

### Not installed

```text wrap
… recorded, and …: each report is recorded there, so the app doesn't start. Fix: as the schema's owner, run LeveeSchema.Upgrade (a new migration whose Up is migrationBuilder.UpgradeLeveeSchema()), then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants); the Host starts once both have run.
```

### Overgranted

```text wrap
… recorded, and the runtime role may write … past its writer (insert, update, delete or truncate), so a report could be forged, changed or removed. Fix: as the schema's owner, run this release's grants (LeveeSchema.Grants, dotnet levee db grants), which reset the role to its read of it.
```

## Modules

### Composed twice

```text wrap
AddLeveeOperations ran twice on one Host's services, so Levee's modules would be composed twice, each time with other options. Fix: call AddLeveeOperations once, where the app composes; a test's own operations go through AddLeveeTestOperations.
```

### Cycle

```text wrap
Levee's modules … each follow another of them, so none can be installed first. Fix: reference every Levee package at the same release.
```

### No plan

```text wrap
The services hold no composition of the app's, so there's no owner's plan to read: the drains its Hosts declare are unknown. Fix: call the app's registration first, as a Host does, new ServiceCollection().Add<YourApp>(configuration, environment), then LeveeOwnerPlan.Of(services).
```

### Options uncomposed

```text wrap
… configures Levee's module …, which the app doesn't compose, so nothing would read it. Fix: reference … from the project that declares the app's context, or take the call that configures it out of AddLeveeOperations.
```

### Twice

```text wrap
… each declare Levee's module …, and a module is composed once. Fix: reference one of them, every Levee package at the same release.
```

### Uncomposed

```text wrap
… is an operation of Levee's module …, which the app doesn't compose, so nothing of the module's handles it. Fix: reference …'s package from the project that declares the app's context, every Levee package at the same release.
```

### Unhandled

```text wrap
… is an operation … contributes, and the handler the container resolves for it isn't that module's own (none, or one registered after it), so a call would run what the module never declared. Fix: take out the app's registration of a handler for …, and reference every Levee package at the same release.
```

### Unrequired

```text wrap
Levee's module … needs Levee's module …, which the app doesn't compose. Fix: reference …'s package beside …'s, from the project that declares the app's context.
```

## Operations

### Disagree

```text wrap
The quota … is declared differently by the operations that share it (…), so whose limit a call is held to would depend on which one counted first. Fix: declare it alike on each, or give each limit a name of its own.
```

### Not a path

```text wrap
AddLeveeOperations' o.Paths.… is …, and …: each of the Host's paths is its own route, written from the root of wherever the Host is mounted (a proxy's X-Forwarded-Prefix, UsePathBase), so it's under that mount however it's reached. Fix: builder.Services.AddLeveeOperations(builder.Configuration, o => o.Paths.… = "/<your-path>"), or leave it as it was, ….
```

### Overlapping

```text wrap
AddLeveeOperations' o.Paths.… (…) meets o.Paths.… (…): the same route, or one beneath the operations', so one would answer the other's requests. Fix: give the one the app set a path of its own, builder.Services.AddLeveeOperations(builder.Configuration, o => o.Paths.… = "/<your-path>").
```

### Taken

```text wrap
AddLeveeOperations' o.Paths.… answers …, and … is mapped there too, on a method both take, so a request there reaches only one of them, or neither (an ambiguous match). Fix: give it a path of its own, builder.Services.AddLeveeOperations(builder.Configuration, o => o.Paths.… = "/<your-path>"), or move the app's.
```

### Uncomposed

```text wrap
… maps the Host's paths in a host that composes no Levee operations, so nothing holds them apart from the app's own endpoints as it starts (nor answers what they're for). Fix: compose them before it builds, builder.Services.AddLeveeOperations(builder.Configuration), and map after.
```

### Unfit

```text wrap
… is counted against the quota …, but …. Fix: [Quota("<your.quota>", By = QuotaBy.Subject, Limit = <YourLimit>, WindowSeconds = <YourWindow>)] on an operation that answers once; By = QuotaBy.Scope only where it runs in a tenant's scope, By = QuotaBy.Parent only where it runs in a partition's scope or at its parent's level, By = QuotaBy.Member with Member = nameof(<YourInput>.<YourMember>) only of a string, Guid, int or long (or a value object written as one) that's never null, and WhenUncounted = Uncounted.Allow only on a read.
```

## Plans

### Defaults

```text wrap
The app declares plans, and … the Default, the plan of every partition the platform set none for. Fix: [Plan("<your.plan>", Default = true)] on exactly one.
```

### Gated outside

```text wrap
… is [Gated(typeof(…))], but …, and a flag is on or off for a partition. Fix: gate an operation that runs in a partition's scope (IScopedOperation), or take [Gated] off and decide it in the platform's own policy.
```

### Limit unfit

```text wrap
The plan … limits the quota …, but …. Fix: [PlanLimit("<your.quota>", <YourLimit>)] for a quota an operation declares [Quota("<your.quota>", By = QuotaBy.Scope, ...)], once per plan, at least 1.
```

### No flag

```text wrap
…'s … names …, which isn't a [Flag] record, so nothing turns it on. Fix: [Flag("<your.flag>")] public sealed record …; in Contracts.
```

### Settings unmade

```text wrap
… is a tenant's settings, but …. Fix: default every member, public sealed record …(<YourType> <YourMember> = <YourDefault>), and keep a secret in a sealed credential, never a tenant's settings.
```

### Twice

```text wrap
… are each […("…")], and a name is what one of them is kept by. Fix: give each a name of its own.
```

### Unanswered

```text wrap
… declares [Gated(typeof(…))], and the app doesn't compose Levee.Plans nor register an IFlagSource, either of which answers its flag: it would run for every tenant, whatever its flag. Fix: reference Levee.Plans from the Adapter project that declares the app's context (<PackageReference Include="Levee.Plans" />), or register the app's own flag service in Composition, services.AddSingleton<IFlagSource, YourFlagSource>().
```

### Uncomposed

```text wrap
… declares …, and the app doesn't compose Levee.Plans, which keeps it: …. Fix: reference Levee.Plans from the Adapter project that declares the app's context (<PackageReference Include="Levee.Plans" />).
```

### Unisolated

```text wrap
… isn't held as Levee.Plans installs it: …. Fix: run LeveeSchema.Modules(LeveeComposition.Modules) as the owner, which puts its isolation back.
```

### Unnamed

```text wrap
…'s […("…")] isn't lowercase and dotted, and it's what the platform sets it by. Fix: […("<your.name>")], named once and never renamed.
```

## Postgres

### Another context

```text wrap
… is a DbContext besides …, Levee's unit of work: it reaches the database outside every operation's transaction. Fix: map its entities in …; a Tool's owner work builds its own context; a separate bounded context the app doesn't model (identity) is marked [SeparateContext(library)] and registered with AddLeveeSeparateContext<T>, and nothing else.
```

### Child not shared

```text wrap
…, where …'s … are kept, isn't held by the policies … is, so a … that loads could load only some of its …. Fix: share it as … is (ShareAcrossScopes("…")).
```

### Child policies

```text wrap
…, where …'s … are kept, isn't held by the policies … is, so a … that loads could load only some of its …. Fix: give … its own copy of …'s scope column, isolated as … is (EnableScopeIsolation("…", "…")), and a key to the root over its id and scope (HoldChildToRoot("…", "…", "…", "…", "…"), LeveeSchema.ChildOf), with … setting a …'s scope as it adds one; where …'s scope is its own key, isolate … on its key to it instead (EnableScopeIsolation("…", "…")), which the key EF writes holds, with no copy of the scope; where … declares its scope (HasScopeIsolation), … declares its own too, e.HasScopeIsolation(x => x.<YourScopeProperty>), and migrationBuilder.EnableDeclaredIsolation(TargetModel) installs both.
```

### Child policies typed

```text wrap
…, where …'s … are kept, has the policies … has, but … reads columns of other types (…): what each type's operator or cast reads (a comparison with a number, pg_typeof) answers differently on each, however alike the two print, so a … that loads could load only some of its …. Fix: in a migration, drop …'s policies (Postgres alters no column a policy reads), alter table … …, and make them again (EnableScopeIsolation("…", "<YourScopeColumn>") and the app's own); or write … on both so it reads each column's text alone, as Levee's own do.
```

### Child scope compared

```text wrap
…, where …'s … are kept, is keyed to … by an equality of the app's own on the scope (…), which can take two spellings as one where the policies see two: a … of acme could hold a … spelled ACME, which acme's operations never load and ACME's can write. The equality is the operator class of the index the key rests on (…), which a column's collation changed since leaves as it is. Fix: in a migration, drop the key … (…) and every other key resting on that index, drop the index, make it again over the same columns with their own operator classes, then add each key back as it was.
```

### Child scope loose

```text wrap
…, where …'s … are kept, is keyed to … over a scope column its key compares as one value where the policies see two (…): a … of acme could hold a … spelled ACME, which acme's operations never load and ACME's can write. Fix: in a migration, the scope column of both tables text or varchar under a deterministic collation (alter table "…" alter column "<YourScopeColumn>" type text collate "default", and …'s alike), or a uuid or an integer.
```

### Child unkeyed

```text wrap
…, where …'s … are kept, has no validated key to …, over columns that can't be null, of …'s id and its scope (…), so a … of another scope could sit under a …, and a … would load without it. Fix: give … its own copy of …'s scope column, isolated as … is (EnableScopeIsolation("…", "…")), and a key to the root over its id and scope (HoldChildToRoot("…", "…", "…", "…", "…"), LeveeSchema.ChildOf), with … setting a …'s scope as it adds one; where …'s scope is its own key, isolate … on its key to it instead (EnableScopeIsolation("…", "…")), which the key EF writes holds, with no copy of the scope; where … declares its scope (HasScopeIsolation), … declares its own too, e.HasScopeIsolation(x => x.<YourScopeProperty>), and migrationBuilder.EnableDeclaredIsolation(TargetModel) installs both.
```

### Context not scoped

```text wrap
… is registered …, so the operation's unit of work and what else takes it (a module's repository, as DbContext) would each hold an instance of their own, and a write tracked by one is never committed by the other. Fix: register it scoped, AddDbContext<…>(...) with no contextLifetime argument.
```

### Credential leads differ

```text wrap
The Host declares the credential leads …, and …'s database lists …, so a client a write registers, a credential the Host reads or one the owner adopts would be judged by leads the other doesn't hold. Fix: as the schema's owner, write the Host's after migrating: where the Tool writes them, from the one declaration the Host composes with (<YourApp>Credentials.Leads), never a copy of its own, which puts back what it says on every run, and the same into a pipeline test's database, LeveePostgresOptions.Sql = LeveeSchema.CredentialLeads(<YourApp>Credentials.Leads, "…"), which a fixture from before 0.15.0 doesn't write; or, where the app's migrations write them, a migration of their own, migrationBuilder.Sql(LeveeSchema.CredentialLeads(…, "…")), each lead written there as it is; or, where the database's are the app's, make them its one declaration: public static CredentialLeads Leads { get; } = …, which the app composes with, o.CredentialLeads(<YourApp>Credentials.Leads).
```

### Credential leads unlisted

```text wrap
…'s database holds credentials made under leads it doesn't list (…), as an upgrade from 0.14.0 leaves its lvs_ clients and lvk_ keys: a key under one isn't read, a client under one isn't held to the app's leads, and the owner's next write of them is refused. Fix: keep each listed, retired behind the app's own, in the one declaration the app composes with (o.CredentialLeads(<YourApp>Credentials.Leads)), public static CredentialLeads Leads { get; } = …, and as the schema's owner write the same after migrating: the Tool, from that declaration, or, where the app's migrations write the leads, a migration of its own, migrationBuilder.Sql(LeveeSchema.CredentialLeads(…, "…")), each lead written there as it is.
```

### Declared isolation missing

```text wrap
… declares its table … one scope's by … (HasScopeIsolation), but …. Fix: in a migration (dotnet ef migrations add, then in its Up), migrationBuilder.EnableDeclaredIsolation(TargetModel), which installs the policy its mapping declares, replacing the one it has.
```

### Feed unheld

```text wrap
A feed's table isn't held as Levee holds it, so an insert could carry an old transaction and sit behind a cursor for good: …. Fix: EnableFeed("<your_table>", "<YourKey>") in the migration that adds the table's levee_txid, after the column: it makes the triggers.
```

### Holder unheld

```text wrap
A table the app's role reaches is held by holder otherwise than Levee holds it: …. A holder's policy narrows its scope's isolation, so it's held only over exactly one scope's or partition's policy, and only as Levee's installer writes it. Fix: in a migration, the table's scope (migrationBuilder.EnableScopeIsolation or EnableScopePartitionIsolation) and no other policy, then migrationBuilder.EnableScopeHolderIsolation("<your_table>", "<YourHolderColumn>"); for a table its mapping declares held (HasScopeHolderIsolation), migrationBuilder.EnableDeclaredIsolation(TargetModel).
```

### Internal service provider

```text wrap
… is configured with UseInternalServiceProvider, a provider of EF's services the app built: Levee's guard and aggregate interceptors can't be added to it, and what it holds runs unchecked. Fix: remove UseInternalServiceProvider and let EF build its own; an interceptor goes in the context's options (AddInterceptors), where Levee checks it.
```

### Key column not a key

```text wrap
Levee's isolation on what the app's role reaches is keyed by a column whose text isn't one spelling of each value, as an installer before 0.15.0 took it: …. The upgrade leaves such a policy as it was, and the installer refuses the column. Fix: in a migration the owner runs, for each, as named: drop the policy (Postgres alters no column a policy reads), move the column to a key's type that keeps each owner one value in one spelling, as each names, with the entity's property, then the installer again, its call taken out of the migration that made it before, so a new database replaying that one doesn't refuse the column before this moves it.
```

### Keys inexact

```text wrap
Levee's isolation on what the app's role reaches doesn't compare its key exactly: …. One installed before 0.15.0 casts the key to its column's type or compares it under the column's collation, so a key spelled another way ('01' and '1', a uuid's case or braces, text a case-insensitive collation takes as one) reaches another tenant's rows; two installers' policies together admit a row either admits. Fix: migrationBuilder.UpgradeLeveeSchema() in a migration the owner runs, which moves each policy Levee's installer wrote; for one it leaves (written by hand, or changed since), the installer again in that migration, which takes its place: migrationBuilder.EnableScopeIsolation("<your_table>", "<YourScopeColumn>") (or EnableScopePartitionIsolation, EnableScopePartitionReadOnly, EnableScopeParentIsolation, as the table was).
```

### Keys not installed

```text wrap
…'s Levee schema is from before 0.15.0, whose isolation compares each key exactly: its founding and its proofs of a table's policy still read a key through its column's type, so the app doesn't start. Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants (LeveeSchema.Grants).
```

### Leads uncomposed

```text wrap
The Host declares credential leads (…) and the app doesn't compose API access, whose tables keep them, so the database holds none of them. Fix: reference Levee.ApiAccess from the Adapter project that declares the app's context, <PackageReference Include="Levee.ApiAccess" />, or take o.CredentialLeads(...) out of AddLeveeOperations.
```

### Module not installed

```text wrap
The app composes Levee's module …, and …'s schema doesn't hold it (never installed, or Levee's own schema is from before 0.17.0), so the app doesn't start. Fix: as the schema's owner, after the app's migrations, run LeveeSchema.Modules(LeveeComposition.Modules) (dotnet levee new's Tool does), then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants).
```

### Module older

```text wrap
Levee's module … in …'s schema is version …, and the package the app runs is version …, so what it adds isn't there and the app doesn't start. Fix: as the schema's owner, run LeveeSchema.Modules(LeveeComposition.Modules) of this release after the app's migrations (dotnet levee new's Tool does), then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants).
```

### Module ungranted

```text wrap
The runtime role isn't granted … of Levee's module …, so the app doesn't start. Fix: as the schema's owner, run the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants) after LeveeSchema.Modules.
```

### No connection

```text wrap
… has no database to connect to: its connection string is unset or names no server (…), so the Host doesn't start. Fix: in Development, run dotnet levee dev, which starts a Postgres for the app in Docker, migrates it as the owner and sets the Postgres settings (Postgres:Host, Postgres:Logins:app, and Postgres:Logins:jobs with jobs) for each Host it runs; elsewhere, set Postgres:Host, Postgres:Database and Postgres:Logins:app to the app's role, read by LeveeDataSource.Create(configuration, environment, "app"), which the owner makes with what dotnet levee db schema prints, the app's migrations and what dotnet levee db grants prints.
```

### No guard

```text wrap
… doesn't carry Levee's guard, so it would run commands outside every operation. Fix: take DbContextOptions<…> in its constructor and configure it in AddDbContext, not OnConfiguring.
```

### Oxbow unregistered

```text wrap
Oxbow's tables are installed but the app doesn't register Oxbow, which is what answers for them, so its role reaches a queue no one holds: …. Fix: register it where the app composes, services.AddLeveeOxbow(jobs) (Levee.Oxbow, on the jobs role's data source), or drop Oxbow's tables if the app runs no jobs; never isolate or share them.
```

### Parent level not installed

```text wrap
… … at the caller's parent's level (Level = ScopeLevel.Parent), and …'s Levee schema can't hold a caller to its parent (an installation from before 0.0.1-alpha.6.6), or the runtime role isn't granted what does, so the app doesn't start. Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants).
```

### Parents unheld

```text wrap
The table that names each partition's parent isn't held as Levee holds it, so a partition could be read as another parent's: …. Fix: in a migration, EnableScopeParentIsolation(table, parentColumn) (or ShareAcrossScopes(table)) on it, then EnableScopeParents(table, partitionColumn, parentColumn) again, which makes its triggers.
```

### Partition end not installed at start

```text wrap
… … (EndsPartition = true), and …'s Levee schema can't end one (an installation from before 0.37.0 or one a prerelease of it upgraded, a migration recorded without UpgradeLeveeSchema()), or the runtime role isn't granted what does, so the app doesn't start. Fix: as the schema's owner, add a new migration (dotnet ef migrations add LeveeEnding) whose Up is migrationBuilder.UpgradeLeveeSchema(…), then run the Tool as every deploy does (the migrations, LeveeSchema.Modules(LeveeComposition.Modules), the grants). A migration already applied isn't run again, so the call goes in a new one.
```

### Quota across not installed

```text wrap
… … counted across a parent or the platform (By = QuotaBy.Parent or QuotaBy.Platform), and …'s Levee schema can't count one (an installation from before 0.12.0), or the runtime role isn't granted levee_quota_take_across, so the app doesn't start. Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants (LeveeSchema.Grants).
```

### Quota by member not installed

```text wrap
… … counted by a member of its input (By = QuotaBy.Member), and …'s Levee schema can't count one (an installation from before 0.10.0), or the runtime role isn't granted levee_quota_take_value, so the app doesn't start. Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants (LeveeSchema.Grants).
```

### Read once not installed

```text wrap
….levee_policies_read_once() isn't there, which 0.18.0's upgrade of Levee's schema installs, so nothing shows that upgrade ran: where it didn't (a migration recorded without UpgradeLeveeSchema()), Levee's policies may still read its calls again for every row and what 0.18.0 adds may be missing, so it's refused: the Tool's deploy stops here and the Host doesn't start. Fix: as the schema's owner, add a new migration (dotnet ef migrations add LeveeUpgrade) whose Up is migrationBuilder.UpgradeLeveeSchema(…), then run the Tool as every deploy does. A migration already applied isn't run again, so the call goes in a new one, not in an applied one left empty.
```

### Registered twice

```text wrap
… is registered more than once, so it resolves as more than one context and only one is checked. Fix: register it once, with …<…>, and nothing else.
```

### Retries on failure

```text wrap
… retries on failure (EnableRetryOnFailure), which can't run a transaction the caller began. Fix: remove it; a transient failure answers Unavailable, which a client may repeat and a job retries.
```

### Role sets not installed

```text wrap
…'s Levee schema holds one role a member, as before 0.25.0, whose memberships and invitations hold a set of roles each, so this release reads none of them: the Tool's deploy stops here and the Host doesn't start. Fix: as the schema's owner, add a new migration (dotnet ef migrations add LeveeRoleSets) whose Up is migrationBuilder.UpgradeLeveeSchema(…); with every Host and worker of the release before stopped, run the Tool as every deploy does (the migrations, the modules, the grants), then start this release's. A Host of the release before doesn't run on the upgraded schema.
```

### Role unbound

```text wrap
Row-level security doesn't bind the role the app connects as: …, so every tenant's operations could see every row. Fix: connect as a role that is no superuser, doesn't bypass row-level security and owns nothing, granted only LeveeSchema.Grants(role); the owner (or a superuser) runs migrations and grants, never the app.
```

### Save interceptor after

```text wrap
… carries …, a save interceptor registered after Levee's, so what it changes as a save begins is written after the unit of work took what the save writes, and no aggregate's version is held to it. Fix: configure it in AddDbContext's options, before AddLeveePostgres<…>() adds Levee's, so the unit of work sees what it changes; work that follows a save is a job the operation enqueues.
```

### Separate as app role

```text wrap
… connects as …, the app's own role, so nothing in the database keeps the two apart. Fix: connect it as a role of its own, granted only its library's schema; the app's role is granted only the tables Levee's policies hold.
```

### Separate maps app entity

```text wrap
… is …'s store ([SeparateContext]), but maps …, the app's own (its assembly is built with Levee): that would be the app's data outside every operation. Fix: map it in …; a separate context holds a library's entities alone, and names that library, not the app.
```

### Separate maps foreign

```text wrap
… is …'s store ([SeparateContext]), but maps …, which isn't …'s: that would be the app's own data outside every operation. Fix: map it in …; a separate context holds its library's entities alone.
```

### Transaction interceptor

```text wrap
… carries …, an interceptor of EF's transactions: Levee's unit of work commits each operation's transaction on the connection itself, so it would never see a commit. Fix: remove it; what follows a commit is a job the operation enqueues, which commits with it.
```

### Unprotected

```text wrap
Row-level security doesn't hold what the app's role can read and write, so every tenant's operations would see all of it: …. Fix: in the migration that creates a table, EnableScopeIsolation(table, column) for one scope's rows, or ShareAcrossScopes(table) for rows every scope reads and only platform operations write, EnableScopeParentIsolation(table, column) for a parent's rows its partitions read (an organization's, read by its projects); create a view with (security_invoker = true); read a materialized view's data through a table instead.
```

### Unreachable

```text wrap
…'s database couldn't be checked as the Host started (…), so what its role reaches is unknown, and the Host doesn't start. Fix: start the Host once its database is reachable and migrated, as the owner migrates it first (dotnet levee db schema, then the app's migrations and grants); a test migrates before it starts the Host (LeveePostgres.StartAsync).
```

## Postgres TLS

### No reason

```text wrap
The … login's data source is VerifiedElsewhere, but says nothing of what verifies it. Fix: name it, o.VerifiedElsewhere = "<YourReason>" (the proxy beside the process that verifies the server); where nothing does, set Postgres:RootCertificate instead and leave VerifiedElsewhere unset.
```

### Owner unverified

```text wrap
LeveeOwner.AcrossScopesAsync was handed a transaction whose connection isn't verified TLS (…), and …, so nothing held it to the environment the Tool runs in. Fix: ….
```

### Unset

```text wrap
The database's settings for the login … aren't what LeveeDataSource.Create needs:…
Each is read by its key, or by the environment variable after it (… for …). Fix: set each; Postgres:Logins:…:Password in the environment or the secret store the configuration reads (Secrets Manager, Key Vault), never in a committed appsettings file. In Development, dotnet levee dev sets them all for the Hosts and the Tool it runs.
```

### Untrusted

```text wrap
… couldn't verify the database server's certificate against …, so the Host doesn't start: … Fix: set Postgres:RootCertificate (Postgres__RootCertificate) to the path of the CA that signed the server's certificate (RDS: the global bundle, global-bundle.pem), or add that CA to the image's trust store.
```

### Unverified

```text wrap
Outside Development every connection to the database is verified TLS, and these aren't, so whoever answers at the database's address is taken for it:…
Each is refused before anything connects. Fix: build each with LeveeDataSource.Create(configuration, environment, "<YourLogin>"), whose SSL Mode is VerifyFull, and set Postgres:RootCertificate (Postgres__RootCertificate) to the CA's path where the server's certificate doesn't chain to the OS's trust store (RDS: the global bundle, global-bundle.pem). Where something else verifies the server (a proxy beside the process), the data source says so, with why: LeveeDataSource.Create(configuration, environment, "<YourLogin>", o => o.VerifiedElsewhere = "<YourReason>").
```

## Postgres connections

### Ceiling split

```text wrap
Postgres:Logins:…:MaxConnections holds the … login to … connections in this process, but … data sources of the login's are held here, each made by LeveeDataSource.Create with pools of its own (…), and no pool holds another's to it. Fix: make the login's data source once and hand that one to each: var <yourDataSource> = LeveeDataSource.Create(configuration, environment, "…"); then _ => <yourDataSource> wherever one is asked for (o.DataSource = _ => <yourDataSource> for each drain).
```

### Ceiling under least

```text wrap
The … login's data source pools … connections for sign-in, and with third-party clients or guests it needs … at least: one its sweep holds for its whole run while it takes another, one a consent holds for its turn while it takes another, and one the two take in turn; what holds one while it takes another is admitted one fewer at once than the pool, so under that a consent's turn waits out the sweep's whole run. Fix: Postgres:Logins:…:MaxConnections=… or more (Postgres__Logins__…__MaxConnections), one kept beside an operation's and … for sign-in, and one more for each consent or web refresh to run at once beyond the first; a data source registered in the default's place leaves its Maximum Pool Size at … or more.
```

### Ceiling unheld

```text wrap
The … login's data source… can't be held to Postgres:Logins:…:MaxConnections (…): …. Fix: where a login has a ceiling, leave Pooling on, the operations' pool at two or more, and Postgres:Host one host; to bound each pool of a host list instead, leave MaxConnections unset and set the pools' size in the data source's builder: LeveeDataSource.Create(configuration, environment, "…", o => o.Builder = b => b.ConnectionStringBuilder.MaxPoolSize = <YourPoolSize>).
```

### Pool under two

```text wrap
The … login's data source pools … connection for sign-in, and a web's refresh holds one in its session's turn while its checks take another, so every refresh would wait out Npgsql's timeout and fail. Fix: a Maximum Pool Size of 2 or more on the data source registered for it (its builder's ConnectionStringBuilder.MaxPoolSize, or Maximum Pool Size in its connection string); where Postgres:Logins:…:MaxConnections holds it, 3 or more, one kept beside an operation's.
```

## Product events

### Attempts under one

```text wrap
The drain … caps a batch's attempts at …, so no batch would ever be tried once before its events are sent alone and rejected. Fix: set o.Attempts to 1 or more, or leave it null, a transient failure retried however long.
```

### Batch under one

```text wrap
The drain … reads batches of …, so a read past its cursor finds nothing however much is waiting, and the drain takes that for caught up. Fix: set o.BatchSize to 1 or more (500 unless set).
```

### Filter ignored

```text wrap
The drain … takes On<…>(), but … is no product event: it's [ProductEvent(Ignore = true)], or an internal read that isn't marked [ProductEvent]. Fix: take it out of the drain's filter, or mark … [ProductEvent] without Ignore.
```

### Filter names no event

```text wrap
The drain … takes On<…>(), which is neither an operation in the catalog nor a [ProductEvent] record, so it's never an event. Fix: name an operation's type or a declared event's ([ProductEvent] public sealed record …(...) in Contracts).
```

### Interval under a second

```text wrap
The drain … runs every …, and Oxbow schedules at most once a second. Fix: set o.Interval to a second or more.
```

### Name taken

```text wrap
A drain named … is registered already: each drain's cursor is its name's. Fix: name each drain apart.
```

### Narrowed

```text wrap
The drain … connects as …, and a restrictive policy applies to it on the audit (…): it narrows every read of the drain's, so the drain would pass events it can't see and never deliver them. Fix: as the owner, drop the policy, or name only the roles it's meant for, alter policy <yourPolicy> on <yourTable> to <yourRoles>, never … nor PUBLIC.
```

### No connection

```text wrap
The drain … has no connection to the database, so it can't read the audit. Fix: name its login, d.Login = "drain" (Postgres:Logins:drain), a role of its own the Tool grants as the drain's, LeveeSchema.Drains(<YourDrainRoles>), the roles of LeveeOwnerPlan.Of(<YourRegisteredServices>).DrainLogins; in a pipeline test, LeveePostgresOptions.Plan = LeveeOwnerPlan.Of(<YourRegisteredServices>) makes and grants each drain's role the app declares, as the Tool does (LeveePostgresOptions.DrainRole for a drain kept on a connection string), its login (Postgres:Logins:drain) in the LeveePostgres.Settings the fixture copies into the Host.
```

### Not its own

```text wrap
The drain … connects as …, …, and a drain reads every scope's audit, which no other connection of the app's may: the drains' grants refuse that role. Fix: set the drain's login (Postgres:Logins:drain) to a role of its own, made with the app's roles and granted after Levee's grants, LeveeSchema.Drains(<YourDrainRoles>), the roles of LeveeOwnerPlan.Of(<YourRegisteredServices>).DrainLogins; in a pipeline test, LeveePostgresOptions.Plan = LeveeOwnerPlan.Of(<YourRegisteredServices>) makes and grants each drain's role the app declares, as the Tool does (LeveePostgresOptions.DrainRole for a drain kept on a connection string), its login (Postgres:Logins:drain) in the LeveePostgres.Settings the fixture copies into the Host.
```

### Source unmade

```text wrap
The drain …'s data source can't be made, so it couldn't place its cursor or read the audit: … Fix: set the drain's login (Postgres:Logins:drain, read by LeveeDataSource.Create(<YourConfiguration>, <YourEnvironment>, "drain")) as that says; in a pipeline test, LeveePostgresOptions.Plan = LeveeOwnerPlan.Of(<YourRegisteredServices>) makes and grants each drain's role the app declares, as the Tool does (LeveePostgresOptions.DrainRole for a drain kept on a connection string), its login (Postgres:Logins:drain) in the LeveePostgres.Settings the fixture copies into the Host.
```

### Two connections

```text wrap
The drain … is given more than one of d.Login, d.ConnectionString and d.DataSource, so which it reads the audit on is unclear. Fix: keep d.Login = "drain" and remove the others.
```

### Ungranted

```text wrap
The drain … connects as …, which lacks what the drains' grants give it (…), so it couldn't place its cursor or read every scope's audit. Its role's name is the app's, so its grants are the owner's deploy step, after Levee's grants: no module's install makes them. Fix: in the Tool, make the role with the app's, LeveeSchema.Roles(<yourAppRole>, <yourJobsRole>, "…"), and grant the drains the app declares, LeveeSchema.Drains(<YourDrainRoles>), the roles of LeveeOwnerPlan.Of(<YourRegisteredServices>).DrainLogins, after LeveeSchema.Grants(<yourAppRole>) on every deploy, on the database the drain connects to, in schema … (a drain kept on a connection string: LeveeSchema.DrainGrants("…", "…"), which dotnet levee db drain … prints); the role is one of its own, never the app's runtime role or the jobs role, which the drains' grants refuse; in a pipeline test, LeveePostgresOptions.Plan = LeveeOwnerPlan.Of(<YourRegisteredServices>) makes and grants each drain's role the app declares, as the Tool does (LeveePostgresOptions.DrainRole for a drain kept on a connection string), its login (Postgres:Logins:drain) in the LeveePostgres.Settings the fixture copies into the Host.
```

### Uninstalled

```text wrap
The drain … reads Levee's schema …, where … isn't there, so it couldn't place its cursor or read the audit; no grant makes it. Fix: point the drain at the schema Levee's modules are installed in (o.Schema on its DrainOptions, "public" unless set), or, as the owner, run LeveeSchema.Modules(LeveeComposition.Modules) there after the app's migrations, then the drains' grants, LeveeSchema.Drains(<YourDrainRoles>), the roles of LeveeOwnerPlan.Of(<YourRegisteredServices>).DrainLogins.
```

### Unreached

```text wrap
The drain … couldn't connect to the database as its role: … Fix: set the drain's login (Postgres:Logins:drain) to the drains' role, made by the owner's deploy with the app's roles; in a pipeline test, LeveePostgresOptions.Plan = LeveeOwnerPlan.Of(<YourRegisteredServices>) makes and grants each drain's role the app declares, as the Tool does (LeveePostgresOptions.DrainRole for a drain kept on a connection string), its login (Postgres:Logins:drain) in the LeveePostgres.Settings the fixture copies into the Host.
```

### Wake pool

```text wrap
The drain … wakes on commit, and this process works its queue on a jobs data source that pools … connections: Oxbow's LISTEN and the drains' wakes each hold one for as long as the Host runs, leaving too few to fetch, complete and enqueue jobs with. Fix: let the jobs login pool … or more, Postgres:Logins:<YourJobsLogin>:MaxConnections at least … (one is kept beside), or a Maximum Pool Size of … or more on the data source AddLeveeOxbow is handed.
```

## Search

### Search ungranted

```text wrap
The app's role can't run Levee's search (…), so every search would fail. Fix: run Levee's grants again as the owner, after the migration that installed it (LeveeSchema.Grants("<your_app_role>")).
```

### Search unheld

```text wrap
A searched table isn't held as Levee holds it, so a search could miss a row or answer an old one: …. Fix: migrationBuilder.EnableDeclaredSearch(TargetModel) in a migration after the change: dotnet ef migrations add writes it where the mapping changed, and it's written by hand into a new migration's Up for anything else (an isolation or a column changed by hand, a Down run); a table still filling is filled by LeveeSchema.FillSearch() run as the owner after the migrations, as the Tool runs it.
```

## Security

### Assignable undeclared

```text wrap
LeveeOptions.Membership lets a tenant's role grant '…' (Assignable), which no operation declares, so no role a tenant defines could do anything with it. Fix: name the access word of an operation the app declares, or take it off Assignable.
```

### Cant stand in

```text wrap
Under dotnet levee dev, Levee's dev provider stands in for every external scheme, and …'s handler (…) is neither OAuth 2.0 nor OpenID Connect, so it can't, and nothing is guessed. Fix: sign in with the real provider under dev, its name in the Host's appsettings.Development.json, "Identity": { "Dev": { "Real": [ "…" ] } }, with its own settings; or add it as an OAuth or OpenID Connect handler.
```

### Certificate outlived

```text wrap
Sign-in's … certificate … expires no sooner than …, the one valid from last, so … would be the one in use. Fix: replace … with one that expires after every other, or take … out of Identity:… once nothing it issued is still honored.
```

### Certificate staged

```text wrap
Sign-in's … certificate … isn't valid until …, and OpenIddict chooses the certificate it uses once, as the Host starts, so a Host started before then would never move to it. Fix: add … to Identity:… once it's valid, and restart or deploy the Host; the ones beside it keep validating what they issued.
```

### Certificate unreadable

```text wrap
Sign-in couldn't read the certificate … that …:Path names: … Fix: a PKCS#12 file the Host can read at …:Path, its password at …:Password.
```

### Certificate unset

```text wrap
Sign-in has no … certificate (Identity:…:Path) in …, so it can't issue or read a token. Fix: a PKCS#12 file the Host can read, Identity:…:Path and Identity:…:Password among its settings, its password a secret of the deployment's (several, Identity:…:0:Path and on, while one replaces another); in Development, leave both certificates unset and a development pair is made and kept for the app.
```

### Code unsealed

```text wrap
…, named by o.SignIn.…, …, so the audit would keep every code it sends. Fix: carry the code in one member marked secret, public sealed record …(string To, [property: Secret] string Code), and put it nowhere else.
```

### Delivery misdeclared

```text wrap
…, named by LeveeOptions.Invitations' …, isn't declared as an invitation's delivery is sent. Fix: declare it Internal = true, Unscoped = true; the module grants it to its sender alone, which the access policy accepts with its _ when request.ModuleGranted => null arm.
```

### Delivery unknown

```text wrap
…, named by LeveeOptions.Invitations' …, isn't an operation of the catalog with a handler, so no invitation is delivered. Fix: declare it in Contracts, [Operation("<your.name>", "<your-access>", Internal = true, Unscoped = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)], and its handler in Application.
```

### Delivery unmarked

```text wrap
…, named by LeveeOptions.Invitations' …, …. Fix: carry the address in one member marked personal, public sealed record …([property: Personal] string To, string Partition, string Roles, DateTimeOffset Expires), made from invite.Address.
```

### Delivery unqueued

```text wrap
…, named by LeveeOptions.Invitations' …, is enqueued as a job with each invitation, and Levee's jobs refuse it: … Fix: declare what a repeat of it does, Idempotency.Idempotent (sent again, it sends nothing twice) or Idempotency.Conflicts (sent again, it's refused), an IOperation<Unit> that answers once.
```

### Delivery without jobs

```text wrap
… declares … to deliver each invitation, and no jobs are registered to enqueue it with the invitation. Fix: add Levee's jobs, builder.Services.AddLeveeOxbow(<YourJobsDataSource>).AddLeveeJobs(), or take …(...) out and let invitees find theirs (IInvitations.MineAsync).
```

### External without scheme

```text wrap
The Host's sign-in declares external logins and the Host adds none with a display name, the name the sign-in page offers a scheme by, so it would offer nothing. Fix: add each where the Host composes sign-in, builder.AddLeveeHost(host => host.Identity(o => o.SignIn.ExternalLogins(), auth => auth.AddGoogle(<YourGoogleOptions>))); or supply them as the app runs, o.SignIn.ExternalLogins(name => new <YourReadScheme>(name), (<YourProvider> provider) => new ExternalScheme(<YourName>, <YourDisplayName>, new Uri(<YourIssuer>), <YourClientId>)); or take ExternalLogins() out.
```

### Granted elsewhere

```text wrap
… answers the access word '…', and … declares it with no handler in …: a module's grants answer only for its own operations, never the app's or Levee's, which the app's policy decides. Fix: give the module's operations a word they alone declare, [Operation("<your.operation>", "<your-module-access>")], answered by an IAccessGrants in the project that handles them; leave '…' to the app's IAccessPolicy.
```

### Granted twice

```text wrap
The access word '…' is answered by … and by …, and an operation's word is one module's to grant. Fix: answer it in one IAccessGrants, the one in the project whose handlers handle its operations.
```

### Granted undeclared

```text wrap
… answers the access word '…', which no operation in the catalog declares, so it would grant nothing. Fix: answer the words its module's operations declare, [Operation("<your.operation>", "…")], and compose that module's operations.
```

### Guests unverifiable

```text wrap
The Host's sign-in declares guests and no way for one to verify who it is, so none could become a member. Fix: declare passkeys or a code alongside them, o.SignIn.Passkeys().Guests(promotion => new <YourKeepGuestWork>(promotion.Partition, promotion.Member)).
```

### Invite only guests

```text wrap
Sign-in is invite-only (o.SignIn.InviteOnly()) and starts guests (o.SignIn.Guests(...)), and a guest is an account made for no one's invitation. Fix: take Guests(...) out where the Host composes sign-in, or InviteOnly() out.
```

### Invite only uninvitable

```text wrap
Sign-in is invite-only (o.SignIn.InviteOnly()) and the app doesn't compose Levee's invitations, so no invitation could ever admit anyone. Fix: reference the Levee.Invitations package from the project that declares the app's context, <PackageReference Include="Levee.Invitations" />, and install it with LeveeSchema.Modules(LeveeComposition.Modules) where the Tool runs the grants; or take InviteOnly() out.
```

### Invite only unproved

```text wrap
Sign-in is invite-only (o.SignIn.InviteOnly()) and o.SignIn.… registers an account by a name no code proves, so no invitation could ever be matched to it. Fix: declare a code to prove the address with where the Host composes sign-in, o.SignIn.EmailCodes(code => new <YourSendCode>(code.Address, code.Code)); or take InviteOnly() out.
```

### Issuer elsewhere

```text wrap
dotnet levee dev serves the Host at … (--public-url), and its issuer is …: the tokens a phone is handed there would name another issuer than the one it reached. Fix: leave the issuer to dev while --public-url runs: drop o.Issuer where the Host composes sign-in for Development, or Identity__Issuer from its launch profile.
```

### Issuer unset

```text wrap
The Host's sign-in takes third-party clients and its issuer isn't an https address with no query, so the URLs it tells them (its discovery, a resource's metadata, the resource a token is for) would be whatever host a request names. Fix: set Identity:Issuer to the Host's public https address, under the path a proxy mounts it at if it does ("Identity": { "Issuer": "https://<your-host>/<your-mount>/" }), or where the Host composes sign-in, builder.AddLeveeHost(host => host.Identity(o => o.Issuer = new Uri("https://<your-host>/<your-mount>/"))).
```

### Lifetime too short

```text wrap
IdempotencyKeyLifetime is …, and … sends the app's operation under a key that sign-in's sweep sends again, every ten minutes, while the dispatcher still answers it as its first: under …, a send that failed could pass that before a sweep comes, and never be sent. Fix: keep the lifetime at … or more (24 hours by default), builder.Services.AddLeveeOperations(builder.Configuration, o => o.IdempotencyKeyLifetime = TimeSpan.FromHours(24)).
```

### Localhost outside development

```text wrap
Sign-in's supplied external logins reach a provider on this machine (ReachesLocalhost(true)), and the environment is …: a tenant's provider reaches no address of the platform's own outside Development. Fix: o.SignIn.ExternalLogins(...).ReachesLocalhost(builder.Environment.IsDevelopment()).
```

### Localhost outside development

```text wrap
The Host's sign-in fetches third-party clients' metadata documents from this machine (ThirdPartyClients(localhost: true)), and the environment is …, its issuer and what it listens on …: a client's document reaches no address of the platform's own except in Development, with the provider on loopback alone. Fix: take it in Development alone, o.ThirdPartyClients(localhost: builder.Environment.IsDevelopment()), the issuer https://localhost:<your-port>/ there.
```

### New unoffered

```text wrap
Sign-in's o.SignIn.NewWithoutAsking("…") names no external login added at start that the sign-in page offers, so no sign-in would skip the question. Fix: declare external logins and add the scheme it names, builder.AddLeveeHost(host => host.Identity(o => o.SignIn.ExternalLogins().NewWithoutAsking("…"), auth => auth.AddGoogle("…", <YourGoogleOptions>))) or its provider's own; a scheme the app supplies, answer it new ExternalScheme(...).ProvisionedIn(<YourPartition>, newWithoutAsking: true); or take NewWithoutAsking out.
```

### No source

```text wrap
AddLeveeSchemeSecrets says where the secrets of …'s providers are sealed, and the Host's sign-in supplies no scheme as it runs, so none is ever sent. Fix: o.SignIn.ExternalLogins(name => new <YourReadScheme>(name), (<YourProvider> provider) => new ExternalScheme(<YourName>, <YourDisplayName>, new Uri(<YourIssuer>), <YourClientId>) { Confidential = <YourHasSecret> }); or take AddLeveeSchemeSecrets out.
```

### No store

```text wrap
AddLeveeSchemeSecrets says the secrets are sealed on …, and the Host has no store of Levee's that reads a sealed column. Fix: builder.Services.AddLeveePostgres<YourDbContext>(), the context mapping ….
```

### Normalizer replaced

```text wrap
The Host replaces Identity's ILookupNormalizer with …, and an address's account is found, claimed and held unique by Identity's own normalized form, which the Tool's LeveeIdentitySetup.PersonAsync and every Host compare alike. Fix: take out the registration of …; Identity's UpperInvariantLookupNormalizer is the one sign-in compares by.
```

### Not stood in

```text wrap
Under dotnet levee dev, Levee's dev provider stands in for …, and the … its handler is handed don't reach it alone, as it answers: …. An options factory or monitor of the app's own builds them without each IPostConfigureOptions<…>, or a post-configuration of … the app registered after AddLeveeHost changes them again. Fix: let the app's IOptionsFactory<…> run every IPostConfigureOptions<…> it's given (OptionsFactory<…> does), and register a post-configuration of … that sets its endpoints, backchannel, discovery, client, audience or flow before AddLeveeHost; or sign in with the real provider under dev, its name in the Host's appsettings.Development.json, "Identity": { "Dev": { "Real": [ "…" ] } }.
```

### Opened unknown

```text wrap
o.BeyondStaff<…>() opens … to callers who aren't staff, and the app composes no module of Levee's own contributing it, so it opens nothing: an operation of the app's own is its access policy's already. Fix: name an operation a module the app composes contributes, or take the call out.
```

### Operation misdeclared

```text wrap
…, named by …, isn't declared as sign-in sends it. Fix: declare it …, and grant it to the system principal "levee.identity" in the access policy.
```

### Operation unknown

```text wrap
…, named by …, isn't an operation of the catalog with a handler, so sign-in has nothing to send. Fix: declare it in Contracts, [Operation("<your.name>", "<your-access>", Internal = true)], …, and its handler in Application.
```

### Outside development

```text wrap
… is registered in …, outside Development: it signs in whoever a request says it is, with no password. Fix: register it only where builder.Environment.IsDevelopment(), as the scaffold does, and the app's own sign-in everywhere else: a web's cookie with OpenID Connect saving its tokens (SaveTokens, so ForwardCredentials forwards the access token either one holds), and a Host's JwtBearer validating them.
```

### Outside development

```text wrap
The Host is handed dotnet levee dev's collector (…) in …, outside Development: it would send what each call did, who made it and its SQL to whatever listens there. Fix: unset LEVEE_DEV_COLLECTOR and LEVEE_DEV_TOKEN in this environment; only dotnet levee dev sets them, for a Host it runs in Development.
```

### Overlapping

```text wrap
The credential leads '…' (…) and '…' (…) are one, or one starts the other, so a credential under one could be read as the other's. Fix: a lead of its own for each kind, current and retired alike, none the start of another: new("<your-lead>_").
```

### Parent undelivered

```text wrap
… invites to an organization, and LeveeOptions.Invitations declares Deliver (…) for a partition's invitations alone, so an organization's is made and never sent. Fix: declare its email apart, an operation of its own declared as … is, beside the partition's: o.Invitations(i => i.Deliver(invite => new <YourSendInvitation>(invite.Id, invite.Address, invite.Partition, string.Join(", ", invite.RoleNames), invite.Expires, invite.InvitedBy)).DeliverToParents(invite => new <YourSendOrganizationInvitation>(invite.Id, invite.Address, invite.Partition, string.Join(", ", invite.RoleNames), invite.Expires, invite.InvitedBy))).
```

### Provider unregistered

```text wrap
The Host's sign-in names the token provider … for a password's second factor, and Identity has no two-factor token provider under that name that its services make. Fix: TokenOptions.DefaultAuthenticatorProvider for an authenticator app, which Levee registers; or map the app's own under that name, o.Identity = identity => identity.Tokens.ProviderMap["…"] = new TokenProviderDescriptor(typeof(YourTokenProvider)), with builder.Services.AddTransient<YourTokenProvider>().
```

### Provider without second factor

```text wrap
The Host's sign-in names the token provider … for a password's second factor (SecondFactorBy) and declares no second factor, so a password alone would sign in. Fix: o.SignIn.Passwords(secondFactor: true).SecondFactorBy("…"), or take SecondFactorBy out.
```

### Provisions unsupplied

```text wrap
The Host's sign-in declares o.SignIn.Provisions and no external logins the app supplies, so no scheme is provisioned in a partition. Fix: supply them, and answer each provisioned in its partition, o.SignIn.ExternalLogins(name => new <YourReadScheme>(name), (<YourProvider> provider) => new ExternalScheme(<YourName>, <YourDisplayName>, new Uri(<YourIssuer>), <YourClientId>).ProvisionedIn(<YourPartition>)).Provisions(first => new <YourProvision>(first.Partition, first.Subject)); or take Provisions out.
```

### Route without way

```text wrap
Sign-in's o.SignIn.RoutesAddresses(...) routes an address by …, and the Host declares no code to send it or no external login to route it to, so it would route nothing. Fix: declare both beside it, o.SignIn.EmailCodes(code => new <YourSendCode>(code.Address, code.Code)).ExternalLogins(name => new <YourReadScheme>(name), (<YourProvider> provider) => new ExternalScheme(<YourName>, <YourDisplayName>, new Uri(<YourIssuer>), <YourClientId>)).RoutesAddresses(address => new …(address)); or take RoutesAddresses out.
```

### Scheme undeclared

```text wrap
The Host adds the external sign-in scheme … and the Host's sign-in declares no external logins, so no page offers it, and a request it's asked for fails on its options (a client id never set). Fix: declare them where the Host composes sign-in, builder.AddLeveeHost(host => host.Identity(o => o.SignIn.ExternalLogins(), auth => auth.Add<YourScheme>(<YourOptions>))), or take the scheme out.
```

### Second factor without code

```text wrap
The Host's sign-in declares a password's second factor and no code to send for it. Fix: declare the code it sends, o.SignIn.Passwords(secondFactor: true).EmailCodes(code => new <YourSendCode>(code.Address, code.Code)), or the token provider whose code it is, o.SignIn.Passwords(secondFactor: true).SecondFactorBy(TokenOptions.DefaultAuthenticatorProvider).
```

### Staff access unmarked

```text wrap
… offers staff access words (.LeveeStaffAccess) and isn't a resource, so no client could be issued a token for it. Fix: mark it a resource first, .LeveeResource("<YourName>", "<your.access>").LeveeStaffAccess("<your.staff.access>").
```

### Staff ungranted

```text wrap
The Host's sign-in takes connections of staff's (t.Staff()), and the app doesn't declare that Levee keeps the platform's staff, so no grant could hold a connection as it's used. Fix: declare staff where the app composes, services.AddLeveeOperations(configuration, o => o.Staff()), and grant them in the platform's write (IStaff.GrantAsync).
```

### Staff untaken

```text wrap
The resource … offers staff access words (.LeveeStaffAccess), and the Host's sign-in takes no connections of staff's, so no staff member could connect a client to it. Fix: take them where sign-in composes, o.ThirdPartyClients(t => t.Staff()), or take .LeveeStaffAccess off.
```

### Try unsealed

```text wrap
…, the check named by o.SignIn.…, …, so the vendor couldn't be asked about the very code it sent, or not without the audit keeping what was typed. Fix: carry what the person typed in one member marked secret, public sealed record …(string Reference, [property: Secret] string Code), put the code nowhere else, and ask the vendor by the reference.
```

### Undeclared at start

```text wrap
The Host …, and the app declares no lead for those credentials (…), so none it hands out or reads carries the app's prefix. Fix: declare the app's leads once, in a property the app composes with, o.CredentialLeads(<YourApp>Credentials.Leads), public static CredentialLeads Leads { get; } = new CredentialLeads { … = new("<your-lead>_") }; and the owner writes the same after migrating: its Tool, every run, from that one declaration, LeveeSchema.CredentialLeads(<YourApp>Credentials.Leads), or, where the app's migrations write the leads instead, a migration of their own, migrationBuilder.Sql(LeveeSchema.CredentialLeads(new CredentialLeads { … = new("<your-lead>_") })), each lead written there as a literal, never the declaration, which a migration replayed later would read as it is then.
```

### Undescribed word

```text wrap
The resource … offers '…', and no [assembly: AccessWord] describes it, so a member asked to let a client do it would be shown the word and nothing a person reads. Fix: describe it once, in the project whose own operations declare it, [assembly: AccessWord("…", "<YourLine>")], a line saying what they let an app do (LEVEE154).
```

### Unfit

```text wrap
dotnet levee dev handed the Host the public URL … (LEVEE_DEV_PUBLIC_URL), which isn't an https URL with no user, query or fragment. Fix: dotnet levee dev --public-url https://<your-tunnel>/, the https address the tunnel serves the Host at.
```

### Unknown word

```text wrap
The resource … is marked for '…', which no operation declares, so a client consented to it could do nothing it names. Fix: mark it for the access words its operations declare, .LeveeResource("…", "<your.access>").
```

### Unmapped

```text wrap
AddLeveeSchemeSecrets says the secrets are sealed in ….…, and … doesn't map … to one table of its own with … a sealed column of it, so none is ever read. Fix: map … in …, a table of its own keyed by one Guid (the id the scheme's name carries), … its Sealed<YourClientCredential>? column.
```

### Unshaped

```text wrap
The credential lead '…' (…) isn't one: a lead is 3 to 16 of a-z, 0-9 and '_', a letter first and '_' last, so it's written into a URL, a header and a secret scanner's pattern as it is. Fix: new("<your-lead>_"), as acme_ is.
```

### Untaken

```text wrap
The resource … is marked (.LeveeResource), and the Host's sign-in takes no third-party clients, so no client could be issued a token for it. Fix: take them where the Host composes sign-in, builder.AddLeveeHost(host => host.Identity(o => o.ThirdPartyClients())), or take the mark off.
```

### Unusable

```text wrap
The Host is handed dotnet levee dev's collector as …, …. Fix: run the Host with dotnet levee dev, which sets LEVEE_DEV_COLLECTOR (http://127.0.0.1:<port>/) and LEVEE_DEV_TOKEN together, or unset both.
```

### Vouch unoffered

```text wrap
Sign-in's o.SignIn.EmailVouchedBy("…", ...) names no external login the sign-in page offers, so none would ever vouch for an address. Fix: declare external logins and add the scheme it names, builder.AddLeveeHost(host => host.Identity(o => o.SignIn.ExternalLogins().EmailVouchedBy("…", <YourVouchedEmail>), auth => auth.AddGoogle("…", <YourGoogleOptions>))) or its provider's own; or take EmailVouchedBy out.
```

### Vouch unsupplied

```text wrap
Sign-in's o.SignIn.EmailVouchedBy(email, (scheme, address) => ...) trusts the schemes the app supplies, and it supplies none, so none would ever vouch for an address. Fix: supply them, o.SignIn.ExternalLogins(name => new <YourReadScheme>(name), (<YourProvider> provider) => new ExternalScheme(<YourName>, <YourDisplayName>, new Uri(<YourIssuer>), <YourClientId>)); or, for a scheme added at start, o.SignIn.ExternalLogins().EmailVouchedBy("<YourScheme>", <YourVouchedEmail>).
```

## Settings

### Key shared

```text wrap
… is a secret, and Development answers … here without the vendor: if it's only the key of one of those, it's asked for because its record is one Levee can't prove only that provider reads (a handler's, or the address's beside it). Fix: where it is, move it to a record of its own under the same section, its key unchanged, [Settings("…", KeyOf = typeof(<YourProviderApi>))] internal sealed partial record <YourProviderKey>([property: Secret] string …), sent by the provider's registration, .AddLeveeKey(ProviderKey.Bearer<YourProviderKey>(key => key.…)) in place of the handler that sends it: Development then doesn't ask for it.
```

### Key unread

```text wrap
… is …'s key (KeyOf = typeof(…)), and no registration of … reads it, so no send carries it. Fix: send it where … is registered, services.AddLeveeProvider<…>(http => http.BaseAddress = <YourVendorUri>).AddLeveeKey(ProviderKey.Bearer<…>(key => key.<YourKey>)) (Header, Headers, Basic or Query where the vendor reads it there); or take KeyOf off if it isn't a key.
```

### No configuration

```text wrap
… read their settings from the configuration, but AddLeveeOperations was passed none. Fix: pass it, services.AddLeveeOperations(builder.Configuration), as every root that composes the app does.
```

### Registered by hand

```text wrap
… is a settings record, bound from … by its project's generated registration, but it's registered by hand too, so what's taken would be that one, never checked. Fix: remove the registration; set its keys in the configuration, and in a test, set them in the configuration it composes with.
```

### Unset

```text wrap
The app's settings aren't what their records declare:…
Each is read by its key, or by the environment variable after it (… for …). Fix: set each, in appsettings.json if it isn't a secret; a [Secret] one in the environment or the secret store the configuration reads (Key Vault, Secrets Manager), in Development with dotnet user-secrets set … <YourValue>, never in a committed appsettings file. One the app can do without is nullable in its record, or has a default.
```

## Sign-in

### Authentication registered after

```text wrap
The Host's IAuthenticationService is …, registered after Levee's, so what decides which credential a request authenticated with is something Levee can't see. Fix: register your own where the Host composes, above …, so Levee's wraps it: builder.Services.AddScoped<IAuthenticationService, YourAuthenticationService>().
```

### Document taken

```text wrap
… is where … puts the provider's document, and … is mapped there too, so a request there reaches only one of them, or neither (an ambiguous match). Fix: map the app's at a path of its own; a client finds the provider by this one.
```

### Evaluator registered after

```text wrap
The Host's IPolicyEvaluator is …, registered after Levee's, so which of an endpoint's schemes its policy authenticated with is something Levee can't see. Fix: leave policy evaluation to ASP.NET Core's, and put what yours adds in middleware or an authorization requirement. Registered where the Host composes, above …, Levee's wraps it and the Host starts (builder.Services.AddTransient<IPolicyEvaluator, YourPolicyEvaluator>()), but a request one of Levee's schemes answers then maps no one where it evaluates the endpoint's policy: which scheme answered is read of ASP.NET Core's own evaluator alone.
```

### Forms registered after

```text wrap
The Host's IAntiforgeryAdditionalDataProvider is …, registered after Levee's, so the provider's forms (its pages', its consent answers' and a consent's read by Levee.Identity.Session) are no longer bound to the sign-in they were rendered for: one rendered before the browser signed in again would still be accepted. Fix: register yours where the Host composes, above …, so Levee keeps your data beside its own: builder.Services.AddSingleton<IAntiforgeryAdditionalDataProvider, YourAdditionalDataProvider>().
```

### Not a path

```text wrap
Sign-in's o.Paths.… is …, and …: each of the provider's paths is its own route, written from the root of wherever the Host is mounted (a proxy's X-Forwarded-Prefix, UsePathBase), so it's under that mount however it's reached. Fix: builder.AddLeveeHost(host => host.Identity(o => o.Paths.… = "/<your-path>")), or leave it as it was, ….
```

### Overlapping

```text wrap
Sign-in's … (…) meets … (…): the same route, or one beneath the other, which answers every path beneath it, so one would answer the other's requests. Fix: give the one the app set a path of its own, builder.AddLeveeHost(host => host.Identity(o => … = "/<your-path>")).
```

### Person unfit

```text wrap
Under dotnet levee dev, the dev provider's page offers each person the Host's settings declare, and one it can't sign in refuses the start: … Fix: each person in the Host's appsettings.Development.json an email or a subject at least, a name, and claims the provider doesn't say itself, "Identity": { "Dev": { "People": [ { "Email": "<email>", "Name": "<name>", "Claims": { "<type>": "<value>" } } ] } }, each subject (the email lower-cased, unless Subject names another) once.
```

### Pooled

```text wrap
Sign-in's data source is the … login's, which Postgres:Logins:…:PoolMode declares a pooler in transaction mode: its sweep, and a consent's turn, hold a session lock across what they run on one connection, and the pooler hands the backend to another client between transactions, the lock still held on it. Fix: reach Postgres itself for the identity login, the same database: Postgres:Logins:identity:Host and :Port Postgres's own, not the pooler's, with no PoolMode. The app's login stays behind the pooler.
```

### Shared

```text wrap
AddLeveeOperations' o.Paths.… (…) meets sign-in's … (…): the same route, or one beneath the other, which answers every path beneath it, so one would answer the other's requests. Fix: give the one the app set a path of its own, builder.Services.AddLeveeOperations(builder.Configuration, o => o.Paths.… = "/<your-path>").
```

### Shared moved

```text wrap
Sign-in's … (…) meets AddLeveeOperations' o.Paths.… (…): the same route, or one beneath the other, which answers every path beneath it, so one would answer the other's requests. Fix: give the one the app set a path of its own, builder.AddLeveeHost(host => host.Identity(o => … = "/<your-path>")).
```

### Taken

```text wrap
Sign-in's o.… answers …, and … is mapped there too, on a method both take, so a request there reaches only one of them, or neither (an ambiguous match). Fix: give it a path of its own, builder.AddLeveeHost(host => host.Identity(o => o.… = "/<your-path>")), or move the app's.
```

### Unchecked

```text wrap
Sign-in's store couldn't be checked as the Host started, connecting as the … login (…), so whether it's migrated is unknown, and the Host doesn't start. Fix: start the Host once the database is reachable as that login (Postgres:Logins:…) and the Tool has migrated sign-in's store, LeveeIdentitySetup.MigrateAsync(owner, ct) then LeveeIdentitySetup.Grants("identity") as the owner.
```

### Uncomposed

```text wrap
The Host serves Levee.Identity's Host side (o.Identity in AddLeveeHost), and the app doesn't compose Levee.Identity, the module it serves, so the platform's staff a sign-in is matched to aren't kept, nor a supplied scheme's secret declared. Fix: reference the Levee.Identity package from the project that declares the app's context, <PackageReference Include="Levee.Identity" />, and install it with LeveeSchema.Modules(LeveeComposition.Modules) where the Tool runs the grants.
```

### Unmigrated

```text wrap
Sign-in's store in this database lacks what its newest migrations make: …, so a sign-in that needs it would fail. Fix: run the Tool as every deploy runs it, before the Hosts: as the owner, LeveeIdentitySetup.MigrateAsync(owner, ct), then LeveeIdentitySetup.Grants("identity").
```

## Subscriptions

### Pool under two

```text wrap
The data source AddLeveePostgres<…> was handed to listen on pools … connection, and the LISTEN holds it for as long as the Host runs, so readiness's probe of it waits for one that never comes. Fix: leave its pool at two or more: LeveeDataSource.Create(builder.Configuration, builder.Environment, "<YourDirectLogin>") without a Maximum Pool Size, or o => o.Builder = b => b.ConnectionStringBuilder.MaxPoolSize = 2.
```

### Pooled

```text wrap
Signals are listened for on …, the … login's, which Postgres:Logins:…:PoolMode declares a pooler in transaction mode: it hands the backend to another client between transactions, and the LISTEN goes with it, so no subscription hears a change. Fix: listen on a login reached at Postgres itself, the same database: AddLeveePostgres<…>(listen: _ => LeveeDataSource.Create(builder.Configuration, builder.Environment, "<YourDirectLogin>")), its settings under Postgres:Logins:<YourDirectLogin> with no PoolMode and its Host and Port Postgres's own, not the pooler's.
```

## Vendor calls

### App unnamed

```text wrap
… by each connection's OAuth grant, sealed under the app's Data Protection key ring, and no application name is set, so Data Protection tells this app apart by its directory, …: a node deployed to another directory reads no grant. Fix: name the app, the same on every node and never changed once grants are kept: services.AddDataProtection().SetApplicationName("<your-app>").
```

### Authorize cleartext

```text wrap
…'s authorization endpoint is …, and a consent's state and the user's sign-in at the vendor go through it: it's an absolute https address with no fragment, its query naming none of response_type, client_id, redirect_uri, scope, state, code_challenge, code_challenge_method. Fix: set the setting the AuthorizationCodeClient's authorization endpoint is read from to the vendor's, https://<your-vendor>/<your-authorize-path>.
```

### Callback shared

```text wrap
… and … name the same redirect URI path, …, so a consent's callback couldn't be told which provider's it is. Fix: give each provider a callback of its own, https://<your-app>/<your-provider>/callback, and map each with MapLeveeConsent.
```

### Clients of both kinds

```text wrap
… is registered with both one client of its own (AddLeveeClientCredentials) and a client per connection (AddLeveeConnectionClientCredentials), so a send couldn't be told which. Fix: one of them: the provider's own client where the platform calls as itself, or a client per connection where each tenant brings its own.
```

### Configured drop answers

```text wrap
Levee:Providers:…:Uses is Drop, and ….… answers …: a dropped send is answered as sent, with nothing for the action's read to take. Fix: set Uses to StandIn, Off or Real; Drop is for a provider none of whose actions answers anything (a beacon, a pixel).
```

### Configured scenario unknown

```text wrap
Levee:Providers:…:Scenario is '…', and … declares …. Fix: name one of those, or declare it beside the provider: [StandIn(typeof(…), Scenario = "…")].
```

### Configured stand in missing

```text wrap
Levee:Providers:…:Uses is StandIn, and … has no stand-in. Fix: declare one beside it, [StandIn(typeof(…))] internal sealed class …StandIn : I…StandIn, a member per action; or set Uses to Real, Off or Drop.
```

### Credential stood in

```text wrap
… is answered by Levee itself here (Levee:Providers:…:Uses is …), and … configured for it (…): a credential has no place where nothing is sent to its vendor. Fix: unset … in this environment's configuration; or, where … is meant to reach its vendor, set Levee:Providers:…:Uses to Real.
```

### Endpoint cleartext

```text wrap
…'s token endpoint is …, and the client's secret and every user's refresh token are sent to it: it's an absolute https address. Fix: set the setting the AuthorizationCodeClient's token endpoint is read from to the vendor's https address, https://<your-vendor>/<your-token-path>.
```

### Endpoint cleartext

```text wrap
…'s token endpoint is …, and the client's secret is sent to it: it's an absolute https address, to the machine itself too, since the address is configuration every environment is deployed with. Fix: set the setting the ClientCredentials' token endpoint is read from to the vendor's https address, https://<your-vendor>/<your-token-path>.
```

### Endpoint keyed

```text wrap
… sends to tenants' endpoints, where nothing of the platform's goes: a provider's key would reach a host a tenant chose. Fix: authenticate each send by its endpoint's own credential, ProviderCredential.Signed([<yourEndpoint>.<YourSecret>], c => c.<YourSecret>), or a credential sealed on the endpoint's row.
```

### Endpoint tokened

```text wrap
… sends to tenants' endpoints, and is registered with client credentials, a token Levee would have from a vendor's token endpoint and hand a host the tenant chose. Fix: take AddLeveeClientCredentials or AddLeveeConnectionClientCredentials off …; a send to a tenant's endpoint is authenticated by a credential on its own row, ProviderCredential.Signed([<yourConnection>.<YourSecret>], s => s.<YourSecretMember>).
```

### Endpoint unwritten

```text wrap
…'s token endpoint is …, and Levee writes its path and query into the token request exactly as given, since a vendor may match them byte for byte: one with a fragment, or a character a request carries only escaped (a space, a letter outside ASCII, a % that begins no escape), can't be. Fix: write the token endpoint as the vendor documents it, percent-encoded and with no fragment, https://<your-vendor>/<your-token-path>.
```

### Grant twice

```text wrap
… keeps two OAuth grants, … and …, and a row's grant at a provider is one. Fix: one OAuthGrant on the connection, public OAuthGrant Grant { get; private set; }, consented to once for each provider that sends with it.
```

### Grants beside

```text wrap
… is registered with both its users' grants (AddLeveeAuthorizationCode) and client credentials, so a send couldn't be told which token it carries. Fix: one per provider; a second typed client, a provider of its own, for the vendor's calls made as the app.
```

### Header twice

```text wrap
…'s key names the header … twice: each header carries one part. Fix: name each header once, ProviderKey.Headers<…>(("<Your-Account-Header>", key => key.<YourAccount>), ("<Your-Key-Header>", key => key.<YourKey>)).
```

### Header unsendable

```text wrap
…'s key names the header …, which no key goes in: the last handler before the wire takes a trace header off every request, and Host names another site on the vendor's address. Fix: the header the vendor reads its key from, ProviderKey.Header<…>("<Your-Key-Header>", key => key.<YourKey>).
```

### Kept behind handler

```text wrap
… keeps vendors' answers (…), and its client has a handler of the app's, …, which could answer, rewrite or re-aim a send whose answer is kept for the vendor's. Fix: take the handler off …'s registration; what it did (a header, a version) goes in the action's request (WithHeader).
```

### Kept change

```text wrap
….… keeps its answer (Keeps = true) and acts as Acts.…: only a read's answer is the same when it's asked again (LEVEE290). Fix: take Keeps = true off, or declare the action Acts.Reads where it changes nothing at the vendor.
```

### Kept undeclared

```text wrap
….… sets … without Keeps = true, which says how a kept answer is kept (LEVEE290). Fix: add Keeps = true, or take … off.
```

### Kept unsealed

```text wrap
… keeps vendors' answers (…), and …: every kept answer is sealed in the store, so the app doesn't start. Fix: register the key ring every node shares, persisted and protected at rest, under one application name: services.AddDataProtection().SetApplicationName("<your-app>").PersistKeysTo...(...).ProtectKeysWith...(...).
```

### Kept who consented

```text wrap
….… reads who consented (ReadsWhoConsented = true) and keeps its answer: a consent's reads are sent once, before the app decides on it. Fix: take Keeps = true off.
```

### Key as address

```text wrap
… is …'s key (KeyOf = typeof(…)), and … reads … from it: what every send needs (an address) is read wherever the provider is, so a key record holds the key alone. Fix: keep … in the provider's settings record, [Settings("<YourSection>")] internal sealed record <YourProviderSettings>(Uri Url), the key in its own under the same section.
```

### Key beside tokens

```text wrap
…'s own sends are authenticated by AddLeveeKey and by …, and they carry one credential. Fix: keep the one the vendor documents, AddLeveeKey for a key it issues, … for a token it exchanges or a user's grant.
```

### Key header propagated

```text wrap
….… sends its key in …, a header .NET writes the current trace into, which Levee takes off every request before it leaves: the vendor would never read the key. Fix: name the header the vendor reads its idempotency key from, KeyHeader = "<Your-Key-Header>".
```

### Key header unkeyed

```text wrap
….… acts … and names where a key goes, …: a key is what an Acts.ByKey action is held by. Fix: declare it Acts.ByKey and send its key, or take … off.
```

### Key of a callback

```text wrap
… is …'s key (KeyOf = typeof(…)), and AddLeveeClientCredentials hands it to a function of the app's, which could keep the secret. Fix: name its members, AddLeveeClientCredentials<YourProviderSettings, …>(s => s.<YourTokenUrl>, key => key.<YourClientId>, key => key.<YourClientSecret>).
```

### Key of a grant

```text wrap
… is …'s key (KeyOf = typeof(…)), and AddLeveeAuthorizationCode reads it: a grant's client is read wherever a user consents or a grant is refreshed, and its provider is never answered in Development. Fix: keep the client in the provider's settings record, AddLeveeAuthorizationCode<YourProviderSettings>(s => new AuthorizationCodeClient(s.<YourTokenUrl>, s.<YourClientId>, s.<YourClientSecret>, s.<YourRedirectUrl>)).
```

### Key of another

```text wrap
… is …'s key (KeyOf = typeof(…)), and it's registered for …: a key is one provider's, so another's sends never carry it. Fix: give … a key record of its own, [Settings("<YourSection>", KeyOf = typeof(…))], or register this one where … is.
```

### Key placed twice

```text wrap
….… names its key in more than one place, …: a key goes where the vendor reads it, once. Fix: keep the one the vendor's reference documents for this endpoint, [ProviderAction(..., Acts.ByKey, KeyHeader = "<Your-Key-Header>")], KeyQuery = "<your_key_parameter>" or KeyMember = "<your_key_member>"; with none, the key goes in Idempotency-Key.
```

### Keyed twice

```text wrap
…'s key is registered twice: a provider's own sends carry one key. Fix: call AddLeveeKey once, where its typed client is registered.
```

### Localhost outside development

```text wrap
… sends to tenants' endpoints on localhost (localhost: true), and the environment is …: a tenant's endpoint reaches no address of the platform's own outside Development. Fix: register it AddLeveeEndpointProvider<…>(localhost: builder.Environment.IsDevelopment()); a test answers the endpoint's host with services.AddLeveeEndpointResolver() (Levee.Testing).
```

### Named twice

```text wrap
… is registered as provider …, and … is provider … already: a provider's name is what its calls are logged, traced, recorded and authenticated by, so it's one registration's. Fix: give each its own name, [Provider("<your_provider>")], as the vendor's API it speaks for.
```

### No key ring

```text wrap
… sealed under the app's Data Protection key ring, and none is registered. Fix: register the key ring every node shares, persisted and protected at rest, under one application name: services.AddDataProtection().SetApplicationName("<your-app>").PersistKeysTo...(...).
```

### No store

```text wrap
… by each connection's OAuth grant, and no store of Levee's keeps grants between nodes here. Fix: compose the app's database with AddLeveePostgres<YourDbContext>() in every Host that sends to ….
```

### Not a key

```text wrap
… is read as a provider's key, and it isn't one: a key's record says whose it is, so nothing but that provider's sends reads it. Fix: mark it [Settings("<YourSection>", KeyOf = typeof(<YourProviderApi>))], the section its keys are under (the provider's other settings' may be the same).
```

### Not a member

```text wrap
… doesn't select one of …'s settings as itself: Levee reads the member it names from the record's bound values, never running code of the app's with the key. Fix: select the member alone, key => key.<YourKey>.
```

### Not durable

```text wrap
… by each connection's OAuth grant, kept here in a store that a restart loses (one in memory, a test's), and a rotated refresh token lost is a grant lost. Fix: compose the app's database with AddLeveePostgres<YourDbContext>(); keep the in-memory store to tests.
```

### Not installed

```text wrap
… billed, and …: each billed send is recorded there before it's sent, so the app doesn't start. Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants); the Host starts once both have run.
```

### Not installed

```text wrap
… kept, and …: a kept answer is keyed under its tokens, so the app doesn't start. Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants); the Host starts once both have run.
```

### Not installed

```text wrap
… by each connection's OAuth grant, and …: each grant is kept there, so the app doesn't start. Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants); the Host starts once both have run.
```

### Not installed

```text wrap
… keyed, and …: each key the vendor is sent is made under the installation's secret, so the app doesn't start. Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants); the Host starts once both have run. Until then, a provider may send its keys unscoped, as before 0.11.0, ProviderOptions.UnscopedKeys = true where its options are set.
```

### Once key placed

```text wrap
….… acts Once and names where a key goes, …: an Acts.Once action's key is held by Levee's marker, and the vendor reads none. Fix: take … off; if the vendor reads a key there, declare it [ProviderAction("<your-action>", Acts.ByKey)] instead.
```

### Opaque client stood in

```text wrap
… is answered by Levee itself here (Levee:Providers:…:Uses is …), and its client-credentials client is made by a projection of … Levee can't read (…), so whether a client is configured for it can't be told. Fix: name the client's members, AddLeveeClientCredentials<…, YourKey>(s => s.TokenUrl, k => k.ClientId, k => k.Secret), its id and secret on a key record of the provider's ([Settings("<Section>", KeyOf = typeof(<YourProvider>))]), which Levee reads itself.
```

### Outside development

```text wrap
The Host is handed … in …, outside Development: a provider would be answered by a stand-in, or not sent at all, where its vendor is meant. Fix: unset LEVEE_DEV_PROVIDERS and LEVEE_DEV_RECORDINGS in this environment; only dotnet levee dev sets them, for a Host it runs in Development.
```

### Overgranted

```text wrap
… billed, and the runtime role may write … past its writers (insert, update, delete or truncate), so a send's record could be forged, changed or removed. Fix: as the schema's owner, run this release's grants (LeveeSchema.Grants, dotnet levee db grants), which reset the role to its read of it.
```

### Platform named

```text wrap
…'s [Provider("…")] is another Levee platform (Platform = true) and names its members …: a platform's wire is the contract's, which names them itself. Fix: [Provider("…", Platform = true)], with no Naming.
```

### Protector elsewhere

```text wrap
… by each connection's OAuth grant, and grants would be sealed by an IDataProtectionProvider, …, that doesn't use the key ring the app keeps: every grant it seals is lost with it, at the latest as the process ends. Fix: leave grants to the ring services.AddDataProtection() keeps: remove UseEphemeralDataProtectionProvider(), or the IDataProtectionProvider registered in place of Data Protection's own.
```

### Provider named twice

```text wrap
Levee:Providers:… names …, whose names differ only by case, and configuration reads its keys case aside. Fix: name the providers apart, [Provider("<name>")], so each has a section of its own.
```

### Provider unconfigurable

```text wrap
The configuration names Levee:Providers:…, and the Host registers no provider named … (…). Fix: name the provider as its declaration does, [Provider("<name>")], or remove the section.
```

### Reachable

```text wrap
… kept, and the runtime role holds a privilege on … itself, where only levee_kept_tokens(), levee_kept_forget() and levee_kept_refresh() should reach it. Fix: as the schema's owner, run this release's grants (LeveeSchema.Grants, dotnet levee db grants), which reset the role to the functions alone, and take the role out of any predefined role that reads or writes every table (pg_read_all_data, pg_write_all_data, pg_maintain).
```

### Reachable

```text wrap
… by each connection's OAuth grant, and the runtime role holds a privilege on … itself, so a query of the app's could read or change a grant past Levee's writers. Fix: as the schema's owner, run this release's grants (LeveeSchema.Grants, dotnet levee db grants), which reset the role to the writers alone, and take the role out of any predefined role that reads or writes every table (pg_read_all_data, pg_write_all_data, pg_maintain).
```

### Reachable

```text wrap
… keyed, and the runtime role holds a privilege on … itself, where only levee_vendor_key_secret() should read it. Fix: as the schema's owner, run this release's grants (LeveeSchema.Grants, dotnet levee db grants), which reset the role to the function alone, and take the role out of any predefined role that reads or writes every table (pg_read_all_data, pg_write_all_data, pg_maintain).
```

### Resource unregistered

```text wrap
… authenticates by its users' grants, and its registration makes no https base address: their tokens go only to the vendor it was registered for. Fix: set the provider's address where it's registered, AddLeveeProvider<YourApi, YourSettings>(settings => settings.Url), its setting https.
```

### Resource unregistered

```text wrap
… authenticates by client credentials, and its registration makes no https base address: its token goes only to the vendor it was registered for, which a configuration after it can't name. Fix: set the provider's address where it's registered, AddLeveeProvider<YourApi, YourSettings>(settings => settings.Url), its setting https.
```

### Ring per node

```text wrap
… by each connection's OAuth grant, sealed under the app's Data Protection key ring, and no repository keeps the ring, so each node keeps its own (a directory of its own, or memory): a grant one node keeps is unreadable to the next. Fix: keep the ring where every node reads it, on services.AddDataProtection(): .PersistKeysToDbContext<YourKeysContext>(), .PersistKeysToStackExchangeRedis(<yourRedis>), .PersistKeysToAzureBlobStorage(<yourBlobUri>, <yourCredential>).
```

### Ring that doesnt seal

```text wrap
… by each connection's OAuth grant, but the Data Protection key ring doesn't open what it seals: …. Fix: make the ring readable and writable by every node (its key store reachable, its keys' protection, a KMS key or a certificate, available here).
```

### Scenario without stand in

```text wrap
Levee:Providers:…:Scenario is '…', and … isn't answered by its stand-in (Uses is …): a scenario is a stand-in's. Fix: set Levee:Providers:…:Uses to StandIn, or remove its Scenario.
```

### Send id header is the keys

```text wrap
….… sends its key and its send id in one header, …: a key is the same on every send of one act, and a send id is each send's own. Fix: name the header the vendor reads a request's id from, apart from its key's.
```

### Send id header unbilled

```text wrap
….… names a send id header, …, and isn't billed: a send id is what a billed send is recorded under. Fix: declare it [ProviderAction(..., Billed = true, SendIdHeader = "…")] if the vendor bills each send, or take SendIdHeader off.
```

### Share beside

```text wrap
… sends under another provider's users' grants (AddLeveeGrantOf) and is registered with … too, so a send couldn't be told which credential it carries. Fix: one per provider; send the owner's grant with ProviderCredential.Granted(<yourConnection>.Grant), and give the vendor's calls made as the app a provider of their own.
```

### Share chained

```text wrap
… sends under …'s users' grants, and … sends under another provider's itself: a grant has one owner, whose name keys it. Fix: name the owner, the provider registered with AddLeveeAuthorizationCode, in every sharer's AddLeveeGrantOf.
```

### Share own self

```text wrap
… is registered to send under its own users' grants by AddLeveeGrantOf, which names another provider's. Fix: register … with .AddLeveeAuthorizationCode<YourSettings>(s => new AuthorizationCodeClient(...)), and AddLeveeGrantOf on each other host of the vendor.
```

### Share owner ungranted

```text wrap
… sends under …'s users' grants (AddLeveeGrantOf<…>), and … isn't registered with them. Fix: register …'s grants, .AddLeveeAuthorizationCode<YourSettings>(s => new AuthorizationCodeClient(...)) on what AddLeveeProvider<…> returns.
```

### Share owner unregistered

```text wrap
… sends under …'s users' grants (AddLeveeGrantOf<…>), and … isn't a provider registered here. Fix: register it where its adapter is set up, services.AddLeveeProvider<…, YourSettings>(settings => settings.<YourUrl>).AddLeveeAuthorizationCode<YourSettings>(s => new AuthorizationCodeClient(...)).
```

### Stand in missing

```text wrap
… is answered by a stand-in in Development (Dev = DevUses.StandIn), and … has none. Fix: declare one beside it, [StandIn(typeof(…))] internal sealed class …StandIn : I…StandIn, a member per action; or choose another way, Dev = DevUses.Sandbox (Local, Off, Drop, or Real with Because).
```

### Stood in in production

```text wrap
The Host runs in Production, and its configuration sets a provider's way:…
In Production every provider reaches its vendor. Fix: remove each from Production's configuration; a provider is answered by Levee itself only in an environment that's neither Development nor Production (a staging).
```

### Token handled

```text wrap
…'s token endpoint takes a handler of the app's, …, and its client is read from a key record: the handler would see the client's secret. Fix: remove the handler from …'s token client; Levee sends the exchange itself.
```

### Unbound

```text wrap
… is read as a provider's key, and no registration of the app's binds it: its project's generated registration binds each settings record. Fix: compose the project that declares it, services.AddLeveeOperations(configuration), as every root that composes the app does.
```

### Unknown scenario

```text wrap
The run chooses the scenario '…' for …, and … declares …. Fix: dotnet levee dev --scenario …=<one of those>, or declare it: [StandIn(typeof(…), Scenario = "…")].
```

### Unmade

```text wrap
…'s authorization-code client couldn't be made from its settings: …. Fix: set the token endpoint, client id, secret and redirect URI in the settings AddLeveeAuthorizationCode reads them from, new AuthorizationCodeClient(<yourSettings>.TokenUrl, <yourSettings>.ClientId, <yourSettings>.ClientSecret, <yourSettings>.RedirectUrl).
```

### Unmade

```text wrap
…'s client credentials couldn't be made from its settings: …. Fix: set the token endpoint, client id and secret in the settings AddLeveeClientCredentials reads them from, new ClientCredentials(<yourSettings>.TokenUrl, <yourSettings>.ClientId, <yourSettings>.ClientSecret).
```

### Unmade

```text wrap
…'s … can't be sent as the provider's key: …. Fix: set it, in the environment or the secret store the configuration reads (in Development with dotnet user-secrets), as the vendor issued it.
```

### Unreadable

```text wrap
The Host is handed LEVEE_DEV_PROVIDERS as '…': …. Fix: unset it, and choose per run with dotnet levee dev --real|--off|--record <provider> and --scenario <provider>=<name>, which write it.
```

### Unsecret

```text wrap
….… is what a provider's key sends, and it isn't a [Secret], so it would print and could be committed. Fix: mark it, [property: Secret] string …, in …'s parameters.
```

### Uses unknown

```text wrap
Levee:Providers:…:Uses is '…', which isn't a way a provider is answered. Fix: set it to StandIn (its stand-in), Off (every attempt answered as the vendor down), Drop (every action answered as sent, nothing sent) or Real (its vendor, as when it's unset).
```

## Webhooks

### Webhook delivery misdeclared

```text wrap
…, named by LeveeOptions.Webhooks' Deliver, …. Fix: declare it [Operation(..., Internal = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)] with no Holders = Holders.Any, an IOperation<Unit> and IScopedOperation whose ScopeKey is the delivery's scope; the module grants it to its sender alone, which the access policy accepts with its _ when request.ModuleGranted => null arm.
```

### Webhook delivery undeclared

```text wrap
The app composes what takes IWebhooks (…), and declares no operation that delivers a webhook, so the first endpoint subscribed would be refused as it runs. Fix: where the app composes, o.Webhooks(w => w.Deliver(d => new <YourDeliverWebhook>(d.Delivery, d.Scope))), [Operation("<your.name>", "<your-access>", Internal = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)] public sealed record <YourDeliverWebhook>(Guid Delivery, string Scope) : IOperation<Unit>, IScopedOperation { string IScopedOperation.ScopeKey => Scope; }, its handler returning await <yourWebhooks>.SendAsync(operation.Delivery, ct).
```

### Webhook delivery unknown

```text wrap
…, named by LeveeOptions.Webhooks' Deliver, isn't an operation of the catalog with a handler, so no delivery is sent. Fix: declare it in Contracts, [Operation("<your.name>", "<your-access>", Internal = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)] public sealed record …(Guid Delivery, string Scope) : IOperation<Unit>, IScopedOperation, and its handler in Application.
```

### Webhook delivery unmade

```text wrap
…, named by LeveeOptions.Webhooks' Deliver, …. Fix: make it from the delivery alone, w.Deliver(d => new …(d.Delivery, d.Scope)), naming no holder.
```

### Webhook jobs missing

```text wrap
… delivers each webhook, and no jobs are registered for Levee's job to send them with, so nothing recorded would be sent. Fix: add Levee's jobs, builder.Services.AddLeveeOxbow(<YourJobsDataSource>).AddLeveeJobs(), in every process that composes the app, a process working a queue among them.
```

### Webhook key ring missing

```text wrap
Levee's webhooks seal each endpoint's path and its signing secrets, and no Data Protection key ring is registered. Fix: services.AddDataProtection().SetApplicationName("<your-app>").PersistKeysTo<YourStore>(...), the key ring every process shares.
```

### Webhook key ring that doesnt seal

```text wrap
Levee's webhooks seal each endpoint's path and its signing secrets, and the Data Protection key ring doesn't seal: …. Fix: configure the key ring every process shares so it protects and unprotects (its store reachable, its keys readable).
```

### Webhook tables reached

```text wrap
The app's role holds … on …, which Levee's webhooks reach through their functions alone. Fix: revoke all on … from the app's role.
```

### Webhooks untriggered

```text wrap
The audit doesn't record webhooks' deliveries in …: its trigger is missing, disabled, or not as the module makes it (a replica's alone, another function, another event, a condition, deferred), so committed writes would send nothing. Fix: run LeveeSchema.Modules(LeveeComposition.Modules) as the owner, and never disable the trigger levee_webhook_record on levee_audit.
```

## Webs

### Asset missing

```text wrap
The web's Vite manifest (…) links …, which isn't in …: a page would ask for it and get a 404. Fix: deploy wwwroot/dist whole, as the publish that wrote the manifest built it.
```

### Callback taken

```text wrap
OpenID Connect's … is …, which the sign-in's handler answers before any endpoint, so … never runs. Fix: map the app's at a path of its own; the callback is where the provider sends the browser back, the address the web's client is registered with.
```

### Consent begin not a consent

```text wrap
The consent's begin at … returns …, and a begin answers the operation that begins the consent, which the web sends as the signed-in caller. Fix: return the connect operation from what the route binds, your page's type in place of YourFormPage: app.MapLeveeConsent<YourFormPage>("…", (string <yourKey>) => new <YourConnect>(<yourKey>), "<your-callback>", callback => new <YourFinish>(callback)), its operation answering OAuthConsentRequest.
```

### Consent callback not literal

```text wrap
A consent's callback is mapped at …, which isn't a literal path, and the begin holds the vendor's redirect URI to the very path its callback answers. Fix: one literal path for each provider's callback, under a literal prefix, the path its redirect URI names, your page's type in place of YourFormPage: app.MapLeveeConsent<YourFormPage>("<your-form-path>", (string <yourKey>) => new <YourConnect>(<yourKey>), "/<your-provider>/callback", callback => new <YourFinish>(callback)).
```

### Consent callback twice

```text wrap
Two consents map their callback at …, so the vendor's return would reach one of them, or neither. Fix: one MapLeveeConsent for each callback, every other form that begins it added to it, your page's type in place of YourFormPage and the other's in place of YourOtherFormPage: app.MapLeveeConsent<YourFormPage>("<your-form-path>", (string <yourKey>) => new <YourConnect>(<yourKey>), "…", callback => new <YourFinish>(callback)).Form<YourOtherFormPage>("<your-other-form-path>", (string <yourKey>) => new <YourConnect>(<yourKey>)).
```

### Consent no antiforgery

```text wrap
A consent's callback is mapped at …, and its begin is a form's POST checked by antiforgery, which isn't registered here. Fix: compose the web before it maps, your page's type in place of YourConsentRefusedPage: builder.Services.AddLeveeWeb(o => o.Pages.ConsentRefused<YourConsentRefusedPage>()), which registers it.
```

### Entry missing

```text wrap
The web's Vite manifest (…) has no …, an entry <ViteAssets> links on every page. Fix: keep the web's entries where levee() builds them, ui/src/main.ts and ui/src/main.css, and publish again.
```

### Fragment field unbound

```text wrap
… is a post fragment ([Fragment("…", Method = FragmentMethod.Post)]) whose [Parameter] … is a …, which no field of a form binds, so it's never set, whatever the form posts. Fix: declare it as a type a field carries (text, a type that parses, IParsable<T>, a Nullable<T> of one, or a T[], IReadOnlyList<T>, IReadOnlyCollection<T> or IEnumerable<T> of one): [Parameter] public string? … { get; set; }; what isn't the form's (child content, a setting of the page) goes on the component that renders the form. LEVEE158 refuses this in the build.
```

### Fragment route refused

```text wrap
… is a fragment ([Fragment("…")]) whose route ASP.NET's routing refuses, so MapLeveeWeb can't map it: … Fix: write it as routing reads it, literal segments and {name} or {name:constraint} ones, each constraint one routing knows (int, guid, alpha, min(1), length(1,64), regex(...) of a pattern .NET's Regex parses) given the arguments it takes, or your own registered before builder.Build(), its type in place of YourConstraint: builder.Services.Configure<RouteOptions>(o => o.SetParameterPolicy<YourConstraint>("<your-name>")).
```

### Fragment unbound

```text wrap
… is a fragment ([Fragment("…")]) whose route names {…}, but the component …, so MapLeveeWeb can't render it. Fix: declare it on the component, by that name, as a type a route carries (text, a number, a Guid, a date, a value object that parses, IParsable<T>): [Parameter] public string Team { get; set; } = ""; LEVEE035 refuses this in the build.
```

### Image missing

```text wrap
A component this web renders shows …, an image beside it, which isn't in the web's built images (…): a page showing it would fail. Fix: publish the web again with dotnet publish, whose Vite build makes every component image of the web and the Web projects it references; a deploy that builds elsewhere builds from the same commit and copies wwwroot/dist whole, its .vite/images.json included.
```

### Install failed

```text wrap
… in … exited with …, so the web's Vite has no packages to run (its output is in the host's log above). Fix: run it yourself in … to see why; the lockfile (…) is what's installed, so commit the one it writes.
```

### Manifest missing

```text wrap
This web has no Vite manifest at …, so <ViteAssets> has nothing to link and its pages would load without their scripts and styles. Fix: publish it with dotnet publish, which runs the web's Vite build (ui/ to wwwroot/dist) through Levee.Web's LeveeWebBuildUi target; a deploy that builds elsewhere copies wwwroot/dist, its .vite/manifest.json included.
```

### Node missing

```text wrap
This web runs its Vite with Node.js, which isn't on the PATH the host runs with (…). Fix: install Node.js 22 LTS (https://nodejs.org) and start dotnet watch from a shell that finds node; Vite needs Node.js 20.19 or 22.12 and later.
```

### Node too old

```text wrap
This web runs its Vite with Node.js …, older than Vite supports. Fix: install Node.js 22 LTS (https://nodejs.org); Vite needs Node.js 20.19 or 22.12 and later.
```

### Page missing

```text wrap
… answers with the … page, which the web doesn't name: a page a person reads is the app's, rendered in its own layout. Fix: write it as a component of the web's, @inherits LeveePage<…>, saying what its State holds in the app's layout, and name it where the web composes, your page's type in place of Your…Page: builder.Services.AddLeveeWeb(o => o.Pages.…<Your…Page>()).
```

### Path not local

```text wrap
LeveeWebPaths.… is '…', which isn't a literal path of the web's own: …. Routing, the browser and Levee each read the address it names, so it's root-relative, not the root, with no query, fragment, escape, route template, dot segment or trailing slash. Fix: name a path of the app's where the web composes, builder.Services.AddLeveeWeb(o => o.Paths.… = "/<your-path>").
```

### Path taken

```text wrap
LeveeWebPaths.… answers …, which … answers too, so a request there reaches only one of them, or neither. Fix: move it to a path of its own where the web composes, builder.Services.AddLeveeWeb(o => o.Paths.… = "/<your-path>").
```

### Pnpm missing

```text wrap
This web's packages are pnpm's (…), and neither pnpm nor corepack, which provides it, is on the PATH the host runs with, so its Vite can't be installed. Fix: run corepack enable (corepack ships with Node.js 22 and 24; npm install -g corepack adds it to a later one), or install pnpm 10 (npm install -g pnpm@10), then start dotnet watch again.
```

### Rotation undeclared

```text wrap
This web keeps its sessions in a store of its own (…), over a provider other than Levee.Identity, and hasn't said that the provider, asked to revoke a refresh token, ends every refresh token rotated from it: a rotated token a replica received and lost before the store kept it would live on, with nothing left to end it. Fix: once the provider's revocation endpoint is confirmed to end a token's family (RFC 9700 §4.14.2), or the provider never rotates a refresh token, AddLeveeSignIn(builder.Configuration, o => o.ProviderRevokesRotatedTokens = true); a provider that rotates and doesn't can't keep a web's sessions.
```

### Sign in nowhere

```text wrap
This web maps no sign-in of its provider's (LeveeWebPaths.SignIn is null) and names no sign-in page of its own (LeveeWebPaths.SignInAgain), so a browser whose session ended, or that must sign in to finish moving a guest's work, would have nowhere to go. Fix: name the page the web signs people in on where it composes, builder.Services.AddLeveeWeb(o => { o.Paths.SignIn = null; o.Paths.SignInAgain = "/<your-sign-in-page>"; }); or leave o.Paths.SignIn as it was, the provider's sign-in.
```

### Sign in unmapped

```text wrap
This web registers its sign-in (…) and never maps it, so nothing answers the paths it sends a browser to (its sign-in, its sign-out, a sign-in's same-site step). Fix: map it after UseAuthentication and UseAuthorization: app.…();
```

### Ui missing

```text wrap
This web runs in Development, where the host runs its Vite, but … has no package.json. Fix: the web's Vite project is ui/ beside its project file (package.json, its lockfile, vite.config.ts with levee() from ./.levee/vite.js, src/main.ts and src/main.css), or set LeveeWebOptions.Ui to where it is; LeveeWebOptions.RunVite = false runs it yourself.
```

### Uncomposed

```text wrap
… maps the web's paths in a host that registers none of what it maps, so nothing holds them apart from the app's own endpoints as it starts (nor answers what they're for). Fix: register it before the app builds, …, and map after.
```

### Vite exited

```text wrap
The web's Vite exited with … before it listened on … (its output is in the host's log above). Fix: run node … in … to see why; a port in use is LeveeWebOptions.VitePort, 0 for a free one.
```

### Vite not installed

```text wrap
… has no node_modules/vite after its install, so the web's Vite can't run. Fix: add vite to ui/package.json's devDependencies (… add -D vite in ui/) and commit the lockfile.
```

### Vite slow

```text wrap
The web's Vite didn't listen on … within …. Fix: see its output in the host's log above; a first install or a cold dependency optimization can take longer, which LeveeWebOptions.ViteStartTimeout allows.
```
