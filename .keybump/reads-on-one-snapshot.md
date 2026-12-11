---
bump: major
---

## Upgrading
- **`FeedPage<T>` takes `Pending`:** a page mapped to another, `new FeedPage<TOut>(rows, page.Next)`, passes
  `page.Pending` too, and a contract's page carries it to its client
  ([A feed](docs/postgres.md#a-feed)).
- **A post fragment's `[Parameter]` no form field binds fails the build (LEVEE158) and the web's start:** declare it as
  a type a field carries (text, a type that parses, a `Nullable<T>` of one, or a `T[]`, `IReadOnlyList<T>`,
  `IReadOnlyCollection<T>` or `IEnumerable<T>` of one), or move what isn't the form's (child content, a setting of the
  page) to the component that renders the form.
- **An operation that declares only reads sees one snapshot throughout:** a read that waited within itself for another
  transaction's commit (a poll inside a read handler) never sees it; make that wait a job, or a write.

## Levee
- **`FeedPage<T>.Pending`:** rows the query keeps are committed past the page but held back behind an older transaction
  still running, so a reader at the end asks again soon
  ([its decision](docs/decisions/a-feeds-page-says-rows-are-still-to-come.md)).

## Levee.EntityFrameworkCore
- **`db.Notes.NowAsync(ct)`:** the feed's cursor after exactly what's committed in the reader's snapshot, so a reader
  that wants only what comes next starts there without paging every row before it, and a transaction running then is
  still handed once it commits ([its decision](docs/decisions/a-feed-read-from-now.md)); refused on a standby, whose
  snapshot names nothing running.
- **A page's `Pending` is read in its own statement:** of one snapshot and one horizon with its rows, an empty page
  included; a write's own inserts aren't counted.
- **Every read-only operation runs at repeatable read** (a fill kept across scopes aside, which proves a sealed table's
  policy after locking it): its statements read one snapshot, whoever the caller, so a root and its rows read in two
  statements agree and `InputsOfAsync` is no longer refused `store.stale` by a write that
  committed between them ([its decision](docs/decisions/a-read-on-one-snapshot.md)).

## Levee.Web
- **A live push whose render is refused `store.stale` is rendered again:** up to three renders while the push is in
  hand (an item's push has no catch-up); stale every time, the stream ends for the browser to open again rather than
  with `levee:closed` ([Live pages](docs/web.md#live-pages)).
- **A post fragment's unbindable parameter refuses the web's start,** naming the fragment, the parameter, its type and
  the shapes a field carries ([its decision](docs/decisions/an-unbindable-post-parameter-refused-at-start.md)).

## Levee.Analyzers
- **LEVEE158, a post fragment's `[Parameter]`s are its form's fields:** a parameter its route doesn't bind and no field
  can, its own or a base's, fails the build
  ([LEVEE158](docs/rules.md#levee158-a-post-fragments-parameters-are-its-forms-fields)).

## Docs
- **[A feed](docs/postgres.md#a-feed)** shows `Pending` and a read from now; **[Per operation](docs/postgres.md#per-operation)**
  says a read runs on one snapshot; the API reference leaves out what `PublicAPI.Unshipped.txt` marks removed.
