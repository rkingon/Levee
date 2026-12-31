# Record search

## Levee decides

A search box finds a record from whatever someone half remembers, so Levee keeps a table's words and identifiers in tables
of its own, in step with every write in the writer's transaction, and answers a search from them through one function that
holds the caller to the table's own policy. A search written by hand (`ILIKE '%' || text || '%'`, `pg_trgm` on the table, a
normalised column of the app's own) reads every row of the table: row-level security keeps Postgres from using a trigram or
pattern index under the policy, and the hand-written versions drift in how they fold case and accents, and treat `%` and `_`
as patterns.

## You write

The fields a record is found by, on its mapping: words (typos forgiven, the last word a prefix, in any order across fields,
a word typed together or apart, case, accents and punctuation ignored; a text field, or a whole number, such as a model year or a stock number, by its digits)
and identifiers, each matched whole by its own normalisation. A field may be words and one identifier at once (`s.Words(x =>
x.Phone).Phone(x => x.Phone)`: the number typed whole is the phone, a part of it among a name's words is a word). An email
so declared (`s.Words(x => x.Email).Email(x => x.Email)`) is found whole, by the part before the `@` as typed (`maria.garcia`
finds `maria.garcia370@example.com`), and by each of its words, the domain's too: `example` finds everyone there. That suits
few apps, since the last word typed is a prefix: `co` matches every .com address and `gm` every Gmail one. Its name alone as
words is `s.Email(x => x.Email, nameAsWords: true)`: the part before the last `@`, cut at a `+` tag, so `maria.garcia`,
`maria`, `garcia` and `mariag` find it, `example` and `co` don't; a value with no `@` has no name, and the field isn't named in
`Words` too ([decision](decisions/search-an-emails-name-as-words.md)).

<!-- snippet: search-model -->
```csharp
public static void MapCustomers(this ModelBuilder modelBuilder) =>
    modelBuilder.Entity<Customer>(e =>
    {
        e.ToTable(CustomersTable);
        e.HasKey(c => c.Id);
        // Found by their words, typos forgiven, in any order across both fields, and by their email or phone whole.
        e.HasSearch(s => s.Words(c => c.Name, c => c.Company).Email(c => c.Email).Phone(c => c.Phone));
    });
```
<!-- end-snippet -->

`dotnet ef migrations add` writes the line that installs it, last in the migration's `Up`, whenever what a search installs
changed since the snapshot: a search added or removed, a field, its kind or the typos changed, a searched column or the key
renamed or retyped, Levee's schema moved. EF itself would write nothing (a search is no column of the table's), so the line
is Levee's, from design-time services its package names in the app's projects: nothing to configure. It installs each
table's search as this migration's own model declared it, so a migration replayed later installs what was declared when
it was written; deleted, the search isn't installed, and a Host doesn't start. A migration that makes a searched table gets
a comment above the line: the table's isolation goes there, since a search installs only on a table one scope's alone, and
the migration refuses one with none:

<!-- snippet: search-migration -->
```csharp
migrationBuilder.EnableScopeIsolation("customers", "Tenant"); // one tenant's rows: the only isolation a search holds yet
migrationBuilder.EnableDeclaredSearch(TargetModel); // each table's search as its mapping declared it when this was written
```
<!-- end-snippet -->

A migration where no search changed gets no line, and `Down` never does: the line installs this migration's model, not the
one before. A change the model can't show (an isolation or a column changed by hand, a `Down` that dropped a column a search
reads, which leaves the table's writes failing until it's installed again) gets the same line by hand in a new migration's
`Up`; it's harmless twice ([decision](decisions/search-line-written-by-ef.md)).

The read, in the Adapters: the entity's set and its filters, searched, then mapped:

<!-- snippet: search-read -->
```csharp
internal sealed class EfCustomerSearch(AppDbContext db) : ICustomerSearch
{
    // The set and its filters, searched, then mapped. Row-level security holds what's found and what's read to the tenant.
    public async Task<SearchPage<CustomerView>> FindAsync(string text, int take, CancellationToken ct)
    {
        var customers = db.Set<Customer>().AsNoTracking().Where(c => !c.Archived);
        // As typed first, so a near name never crowds out the one typed; typos forgiven only where that found nothing at all.
        var page = await customers.SearchAsync(text, take, SearchTypos.None, ct);
        if (page.Rows.Count == 0 && !page.Truncated)
        {
            page = await customers.SearchAsync(text, take, SearchTypos.Forgiven, ct);
        }
        return new SearchPage<CustomerView>([.. page.Rows.Select(c => new CustomerView(c.Id, c.Name, c.Company))], page.Truncated);
    }
}
```
<!-- end-snippet -->

A call asks how many typos it forgives, `SearchAsync(text, take, SearchTypos.None, ct)`, and gets the stricter of that and the
declared `Typos`, so a call never loosens the declaration; the call without one gets the declared. `None` finds a word only as
it's typed (whole, as the last word's prefix, inside another, typed together or apart), so `rob` finds Rob and Robert, never
Bob, Roi or Ron. A word typed together or apart keeps every letter, so `None` finds it and the read below stops there, though
forgiving would rank a row with a typo of one word above one of two words split. The usual
read is the one above: none first, then typos forgiven only where that found nothing (and wasn't `Truncated`, which says to
narrow the search, not to loosen it).

behind a port the operation's handler reads, answering a contract that says when the search should be narrowed:

<!-- snippet: search-contract -->
```csharp
[Operation("customers.find", "member", Summary = "The tenant's customers a search box's text finds, best first.")]
public sealed record FindCustomers(string Tenant, string Text) : IOperation<CustomersFound>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// Truncated: the search reached its ceiling before the filters filled the page, so customers it could have shown may be left
// out: type more. A full page is the sign more may match.
public sealed record CustomersFound(IReadOnlyList<CustomerView> Customers, bool Truncated);
```
<!-- end-snippet -->

A table too large to fill inside its migration's one transaction (more than 10,000 rows) is left filling by it, and filled
by the Tool after the migrations, a batch per transaction, so the running release's writes go on between batches. The fill
gives way to them: a row an open transaction holds is passed over and come back to, and while only such rows are left it
says so in a notice (the connection's `Notice` event) and waits, holding nothing. The scaffold's Tool (`dotnet levee new
--tool`) runs it last, once the grants are committed, and writes each notice; a Tool of the app's own runs it as the owner,
outside any transaction of its own, with no command timeout. Every fill analyzes Levee's tables as they grow and once more
before the search is ready, between batches and waiting for no lock, so the running release's writes are planned for what
they hold, on connections open all along too; and each `FillSearch` analyzes any ready search's tables that have outgrown
their statistics, such as a table searched from empty and loaded since ([why](decisions/search-fill-analyzes-its-tables.md)):

<!-- snippet: tool-fill-search -->
```csharp
// A searched table its migration left filling (one too large to fill in a migration's one transaction), filled a batch
// at a time, each committed, so the running release's writes go on between them; then the words a contended delete left
// dropped: nothing where every search is ready and clean.
await using (var fill = new NpgsqlCommand(LeveeSchema.FillSearch(), connection))
{
    fill.CommandTimeout = 0;
    await fill.ExecuteNonQueryAsync(ct);
}
```
<!-- end-snippet -->

**Held:** the search answers only rows the table's policy shows the caller, by the function the app's role alone may run,
which compares each stored row's own scope byte for byte as the policy does and re-reads each answer from the table; the
app's filter is applied before the page is taken, and again as its rows are read by key; a `[Secret]` or sealed field, a
field neither text nor a whole number (an enum stored as a number among them), a whole number as an identifier, a field named
twice as words or as two identifiers, and a key of more than one column are refused as the model is built
([run-time checks](reference/run-time-checks.md#search)); a table under any isolation but one scope's alone is refused by
its migration; a Host doesn't start while a declared search isn't installed as declared, kept by its triggers or under the
isolation it was installed under, or while the role can't run it ([startup checks](reference/startup-checks.md#search));
Levee's tables of words are never the app's role's, through any number of grants. **You decide:** which fields are words and
which are identifiers, how many typos a word forgives (`s.Typos(SearchTypos.Fewer)` or `SearchTypos.None`) and how many a
call asks (never more), the filters a search reads under, and how many rows a page shows (1 to 100).

## What a search matches

- **Words.** A field's words are its whitespace-separated parts, each folded (lower case, accents dropped by Unicode
  decomposition) with its punctuation dropped, so `F-150` is `f150` and `O'Brien` is `obrien`; a part punctuation split is
  kept whole and as each run of letters and digits (`smith-jones` is `smithjones`, `smith` and `jones`). Letters, digits and
  case are Unicode's, of any script, whatever the database's locale
  ([why](decisions/search-classifies-by-unicode-not-the-databases-locale.md)). A word is kept, and searched, by its first 64
  letters: two longer words alike that far match each other, and what follows isn't found. A long reference (a tracking
  number, a hash) belongs in a `Code`, matched whole. Every word of the search must match a word of the row, in any field,
  in any order. A whole number's words are its digits (`22890` is found by `22890` and `22-890`).
- **How a word matches.** Exactly; as a prefix, for the last word, from two letters (`joh` finds `John`); inside a word, from
  three letters (`smith` finds `Goldsmith`); typed as two of the row's words (`maryann` finds `Mary Ann`, `northsta` as the last
  word finds `North Star`) or two typed as one (`studio 54` finds `Studio54`); or with typos: none in a word of one or two letters, one in three to five, two
  beyond (`SearchTypos.Fewer`: none up to four, one up to eight). A swap of two neighbouring letters is one mistake
  (`jhon` finds `John`). A word with a digit in it, of any script (`f150`, `١٢٣٤`), is never forgiven one. Digits of two
  scripts stay two (`١٢٣٤` isn't `1234`); full-width ones are folded to ASCII's.
- **Typed together or apart.** One typed word is two of the row's words, in any fields, as its first part and the rest: each
  three characters or more, never cut between two digits (`1500` is never 15 and 00), the letters' side four or more where letters
  meet digits (`t1243` is never a T and 1243, `suite1500` is Suite and 1500), the rest a prefix as the last word. Two neighbouring
  typed words are one of the row's words, whole, or its prefix where the second is the last word of two letters or more; never
  between two digits (`15 00` is never 1500). Each part matches exactly, never with a typo, under every strictness, `None`
  included, since a space is no misspelling. Every typed word is matched once: two joins can't share a word. A row's words carry
  no order, so `northstar` finds Star North too ([decision](decisions/search-words-typed-together-or-apart.md)).
- **Identifiers.** Each matches the whole search, never fuzzily. An email is trimmed and its case folded, whole; a `+` or a
  `.` stays part of it, so `jane.doe@acme.com` and `janedoe@acme.com` stay two. A code is folded, letters and digits only
  (`ord-0012` is `ORD0012`). A phone is its digits, of any script, whole, or, typed with 7 digits or more, as the end of the
  stored number (`(415) 555-0123` finds `+1 415 555 0123`), ranked below a whole match. An address typed among other words is
  that word matched exactly where it's the row's email whole (`jose j.oconnor@example.com`), though the email isn't searched as
  words.
- **Best first.** An identifier matched whole, then a phone's end, then by how the words match, each word scored exact,
  prefix, inside a word or typed together or apart (a split as one word inside another, a join as one for its two words), then
  by its typos, a typo of the first letter counting as more (`jon` ranks John above Ron); then the
  highest key first, in the key column's own collation, so the order is stable: newest first where keys are time-ordered (a
  UUIDv7, an identity), and a text key in reverse alphabetical order
  ([why](decisions/search-ties-list-the-highest-key-first.md)).
- **Text, never patterns.** `%`, `_` and `\` are punctuation, dropped like any; a search of nothing but punctuation, or blank,
  finds nothing. A search holding a NUL (which no Postgres text can), or past 256 characters or 8 words, is answered
  `input.invalid`.

## A page, and when it's capped

`SearchAsync` ranks the best thousand candidates in the caller's scope, left joins them to the rows the query's filters keep,
and takes the page from those, so the filters are applied before the page is taken: a common name whose first hundred
candidates the filter drops still finds the next. Where the filters keep less than a page of them and more candidates are
left, it ranks again, the best 10,000, then the best 100,000, each time taking the whole page afresh from those in one
statement, until the page is full or every candidate is ranked. So a page is exactly the first rows the filters keep, by rank
then the highest key, wherever they fall. A page the first thousand fills, or a search with fewer candidates, is one statement
as before; each step after works out every match again, so a filter keeping almost nothing of a broad search costs most
([below](#what-it-costs)).

The ceiling is 100,000 candidates. `Truncated` says rows the filters keep may have been left out: the page is short of its take
(empty, perhaps) and candidates were left past the ceiling, or, rarely, Levee's re-read of a candidate under the table's policy
dropped one (a policy added since the caller's snapshot: [what holds it](#what-holds-it)). A full page is never truncated,
however many candidates are behind it: it holds the first rows the filters keep. So `Truncated` asks the reader to narrow the
search (another word, a longer one), never to loosen it, and a full page (`Rows.Count == take`) is the sign more may match: an
app that tells its reader to narrow a broad search says so on a full page too. `SearchAsync` takes the set with `Where` only (and
`AsNoTracking`, `AsTracking`, `IgnoreAutoIncludes`, `TagWith`); a projection, an order or a join is refused, and is the app's
after.

Read committed, each step ranks in a snapshot of its own, and the page is the last step's whole, never pieced from two: a write
committed between two steps is seen as the later one sees it, and no row comes twice. Under repeatable read or serializable,
every step sees one snapshot. Cancelled, a search ranks no further than the step under way.

The page is read in two steps: its keys, as above, then its rows by key through the same query, so what it auto-includes
(collections and references) and owns is loaded, its filters and the policy hold again, and it's tracked and tagged as the
query says. A row deleted or no longer kept by the filters between the two (read committed, another writer's commit) is
left out, never returned as it was, and the page isn't filled again from past its take. A row whose required principal (an
auto-included reference on the foreign key's side) its filter or policy hides is one EF never returns, so it gives way to
the next before the page is taken; a hidden dependent leaves its row in the page without it
([why](decisions/search-page-reads-its-rows-by-key.md)).

## What it costs

On Postgres 16 and 17, a million rows, as the app's role, measured when a page was one EF statement that read its rows too
(the read by key that now follows it isn't measured; [benchmarks](benchmarks.md#record-search)):
a search in a tenant of 500 rows takes 2 to 3 ms, and in a tenant of 500,000, 12 to 40 ms, where ILIKE by hand takes 165
to 190 ms and `pg_trgm` by hand 400 to 560 ms. A tenant of 100,000 distinct words takes about 50 ms for a typo, as long as
ILIKE by hand there. A naive search by hand in a small tenant reads the whole table (about 30 ms); one that names the
tenant explicitly reads only its rows (under 1 ms), a little faster than Levee's search there. A search with no word to split or
join costs what it did before them, a few probes of the scope's words saying so; one that splits or joins, 15 to 45% more in the
tenant of 500,000 ([benchmarks](benchmarks.md#words-typed-together-or-apart)).

A filter keeping less than a page of the best thousand candidates costs a step more each time: in the tenant of 500,000, `jo`
with a filter keeping 1% takes about 60 to 70 ms and with one keeping none about 190 ms, where the search that stopped at a
thousand took 20 ms and found less; a word all 500,000 rows share, with a filter keeping none, 0.9 to 1.4 s through the
ceiling, against 2.4 to 4.5 s ranking them all ([benchmarks](benchmarks.md#a-filter-keeping-few-of-a-broad-search)).

Every write pays for its words in its own transaction: an insert of one row about a millisecond more than unsearched
(1.2 ms against 0.4), and an insert of 10,000 rows of almost all new words in one statement about 14 times as long (820 to
830 ms against 60). An app importing millions of rows should expect around 12,000 rows a second into a searched table, and
can import into the table before declaring its search, letting the migration's fill (about 10,000 rows a second, between the
app's writes) build it after. An update that changes none of the searched fields, the scope or the key rewrites nothing of
them, and one that changes some rewrites only those. Writers at once wait on each other no more than unsearched; under
repeatable read and serializable they retry more (see [benchmarks](benchmarks.md#record-search)).

## Installing and upgrading

`EnableDeclaredSearch(TargetModel)` installs everything it needs where it's missing: Levee's search functions (which fold
under ICU's root collation, `pg_catalog."und-x-icu"`, so the server must be built with ICU, as the official images and managed
hosts are; one that isn't is refused with its fix), the `fuzzystrmatch` extension (trusted from Postgres 13, so an owner
with `CREATE` on the database makes it; an extension an administrator put in another schema is taken there), and each
declared table's tables of words, triggers and fill. An app declaring no search installs nothing. It's core, not a module, so a migration never calls what a later step of the Tool
installs ([why](decisions/search-is-levees-core-not-a-module.md)).

Its migration replayed changes nothing; a declaration changed (a field added or dropped, an identifier's kind, the key), or
the table's isolation, makes a new generation of its words, filled beside the old one, which answers, and is still kept by
every write, until the new one is ready and takes its place; a field dropped leaves none of its words once it has. A
generation that can't be kept (a trigger missing or changed, a column it reads gone, or changed from text to a number or back,
which a Host's start names) is dropped at once, and the search says it isn't ready until its replacement is. A table its model maps and no longer declares searched keeps none of its words; a table it doesn't map is left to the model that does (a library's own store, a second context), as `EnableDeclaredIsolation` leaves it. A later Levee release
that changes a search's code writes it in place in `UpgradeLeveeSchema`, with nothing filled again
([decision](decisions/search-generations-upgraded-in-place.md)).

A server upgrade that brings a new ICU (a new major version of the image's OS, say) can fold a few words differently from
how they were stored. Each generation records the version it was folded under, so after one, the owner adds a migration whose
`Up` is `migrationBuilder.UpgradeLeveeSchema()` and runs the Tool: each search folded under another version fills a new
generation beside the old one, which answers until it's ready, as a changed declaration does.

## What holds it

- **Its function.** The app's role reaches Levee's search only through `levee_search`, a function of the owner's that
  answers the rows whose stored scope is the caller's, compared as the table's policy compares it, and re-reads each answer
  from the table under its policy. It refuses a table whose isolation changed since it was installed (`LVS04`), or whose read
  the caller was refused. One limit: a policy *added* to the table after a caller's snapshot was taken (a repeatable read
  transaction begun before it) isn't seen by that caller's direct call until its next snapshot, so under a restrictive
  policy `to` the app's role the call can answer the key of a row the new policy hides, and under one `to public` it can
  answer truncated with no key. `SearchAsync` never returns that row, and no call crosses scopes
  ([held](decisions/search-direct-call-under-a-policy-added-after-its-snapshot.md)). Its tables are the owner's alone: no
  grant of Levee's reaches them, and a Host's start refuses any table the role reaches without row-level security.
- **Its tables hold personal data.** Levee's search tables (`levee_search_<id>_keys`, `_terms`, `_words` and `_loose`) hold
  copies of the searched values, emails and phones included, so a backup, an export or an erasure treats them as the table
  itself: a row's identifiers and postings go with it in its write's transaction, and its last copies of a word as below.
- **Its triggers.** Every insert, update, delete and truncate, set-based or raw SQL, cascades included, keeps the words in
  the writer's transaction, from the row as it's stored after the statement (an app's own trigger included); a write rolled
  back keeps none. A row's words stop finding it the moment its write commits. A word whose last use is gone is dropped
  in the same transaction where nothing else holds it; otherwise (another writer adding or taking it at the same moment, or
  a write at repeatable read or serializable) it stays in Levee's owner-only tables, finding nothing, until a later read
  committed write to the table or the Tool's `FillSearch` drops it. So a `[Personal]` value changed, cleared or deleted
  leaves none of its words once that cleanup has run: an app writing only at repeatable read or above, or wanting a deleted
  value's words gone at once, runs `FillSearch` as the owner (the Tool does on every deploy).
- **Its writes wait no more than the table's own.** Search never makes one write wait on another over a word, nor deadlock
  with it: writers of rows that share words, a common name or a word being emptied at that moment, and two writers giving a
  scope the same new word, never meet in Levee's tables. Read committed, repeatable read and serializable writes all keep it
  exactly; under repeatable read and serializable, a write is refused only as contention to retry (`40001`), when what it
  changes was changed by a transaction committed since its snapshot (a copy of a word dropped by another, or a batch of a
  fill), or, under serializable, as a read/write dependency with another write sharing its words.
  ([Why](decisions/search-writes-never-wait-on-each-other-over-a-word.md).)
- **A key checked at once.** A table whose key is deferrable is refused by its migration: Levee's search relies on a key
  used again only once the old row's deleter has finished (an EF Core key always is).
- **One scope's tables alone, for now.** A partition's, a parent's, a shared or platform-only table, a holder's, and a
  partitioned or inherited table are refused by the migration, each with its fix, until each is proven
  ([open](decisions/search-on-other-isolations.md)).
- **Its checks.** As the model is built ([run-time checks](reference/run-time-checks.md#search)); as its migration runs
  (an isolation other than one scope's alone, a partitioned or inherited table, an extension it can't make or reach, each
  named with its fix); and as a Host starts ([startup checks](reference/startup-checks.md#search)).

## Your choice

Which fields are words and which identifiers, the strictness of typos, the filters and the page's size. None of how a word
is folded or ranked, on purpose: one normalisation for every table and every app is what keeps a row's words and a query's
the same.

## Not here

None yet.
