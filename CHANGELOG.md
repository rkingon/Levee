# Changelog

## 0.13.1 (2026-12-11)

What 0.13.0's two trials and its workers found, answered. Moving the scaffold to Levee.Identity is steps that each build and pass their tests, its MCP line compiles, and a sign-in code in development is shown by a compiled outbox of the app's own; a Host refused as it starts does no work and logs nothing beside its refusal, now that sign-in's sweep and Oxbow 1.0.1's queues wait for it to have started. Guests declared with no record to sign in as, or one that lost its mark, are refused in the build; an email field takes any mailbox; the owner's transaction is spared its TLS check only by the source that made it, and a pinned read under a fill kept across scopes proves its credential under a held lock. A region's first paint can be its fragment, rendered with the page (`HxRegion Rendered`), so it isn't fetched again on load.

**Upgrading:**

- **A Host or test that declares guests (`o.SignIn.Guests`) and maps tokens by the generated `LeveeSignIn.Principal` marks
  its guest's record, refused otherwise (LEVEE178):** add `[SignedIn(Caller.Guest)]` to its `IGuestPrincipal`, or declare
  one marked so, beside its other `[SignedIn]` records. Its guests' calls were answered 401 before.
- **An app that pins Oxbow's packages itself moves them to 1.0.1:** `Oxbow`, `Oxbow.EntityFrameworkCore` and
  `Oxbow.DataProtection`, the version `Levee.Oxbow` and `Levee.Testing` now take.
- **A test that starts a Host's hosted services by hand, not through the Host, says the Host has started for its jobs to
  run and sign-in's sweep to begin:** Oxbow 1.0.1 works its queues, and sign-in's sweep starts, once
  `IHostApplicationLifetime.ApplicationStarted` fires, which only the Host's own start does. Start the Host, or call
  `NotifyStarted()` on its lifetime (`Microsoft.Extensions.Hosting.Internal.ApplicationLifetime`) once the services have
  started.
- **A region adopting `Rendered="true"` loses its content, refused otherwise (LEVEE179):** remove the placeholder or the
  child component between its tags, `<HxRegion Get="@NoteList.For(Tenant)" Rendered="true" />`. A region keeping its placeholder omits
  `Rendered`.

### Levee.EntityFrameworkCore
- **A member's or a parent's read sent under a read kept across scopes proves a credential the platform's only under a
  lock taken before its snapshot:** its repeatable-read snapshot predates its own lock on the credential's table, so its
  proof counts where the fill (or a read between) holds that table on the same database and connection settings; on
  another database (a connection chosen per call) the platform's credential is refused before it opens, where a policy
  changed in between could have been read as it was. See
  [the decision](docs/decisions/a-platforms-connection-sent-under-a-read-kept-for-everyone.md).
- **The owner's transaction across scopes is judged by the data source that opened it:** `LeveeOwner.AcrossScopesAsync`
  exempts an unverified connection only where `LeveeDataSource.Create` made its data source and let it connect unverified
  (in Development, or `VerifiedElsewhere`). A connection opened by hand with the same settings as such a source, or from
  one made unverified outside Development with no reason, is refused, where its settings alone had exempted it.

### Levee.Oxbow
- **Oxbow 1.0.1: a Host refused as it starts begins no job:** `Levee.Oxbow` and `Levee.Testing` depend on Oxbow 1.0.1,
  where they depended on 1.0.0. Oxbow checks its schema as the Host starts and works its queues once it has started, so
  a check that refuses once the Host listens leaves a due job (Levee's `levee_process_keys` and `levee_job_ends` among
  them) untaken, and nothing is logged beside the refusal as the database's failure
  ([the decision](docs/decisions/a-refused-start-logging-the-databases-failure.md)).

### Levee.Identity
- **A mailbox not in ASCII (`ασ@example.test`) can be sent a code:** the sign-in and account pages' email fields are text
  with the email keyboard and autofill (`inputmode="email" autocomplete="email"`), where `type="email"` had the browser
  refuse the address before the server, which takes it, saw it.
- **A Host refused as it starts never sweeps:** sign-in's sweep waits for the Host to have started, so a check that refuses once it listens is no longer logged beside a database connection's failure from a sweep meeting the Host being disposed ([the decision](docs/decisions/a-refused-start-logging-the-databases-failure.md)).

### Levee.Web
- **[A region whose first paint is its fragment, rendered with the page](docs/web.md#what-a-region-shows-first):**
  `<HxRegion Get="@NoteList.For(Tenant)" Rendered="true" />` renders `Get`'s component itself, with the values its `For`
  was given, inside the page's request and as its caller, and never fetches it as it's shown: no `load` trigger, and on a
  plain region no `hx-get` (an `HxButton` inside still morphs it). With `Push` or `Live` it's that live region's first
  paint, the fragment no longer written twice. Given content too, it refuses to render. Regions written as before are
  unchanged. See [the decision](docs/decisions/a-region-rendered-with-its-page.md).

### Levee.Http
- **The refusal says why:** a credential refused that way is named as the platform's, read where nothing held its table,
  with what to read it through instead.

### Levee.Cli
- **`dotnet levee generate form` writes an email field (`Format = "email"`) as text with the email keyboard and
  autofill** (`inputmode="email" autocomplete="email"`), where `type="email"` had the browser refuse a mailbox not in
  ASCII before the app saw it, so a form takes the same mailboxes sign-in does. A form already generated keeps its field.
- **`dotnet levee generate live` writes its page's region rendered with the page:** `<HxRegion ... Push="..." Rendered="true" />`,
  in place of the list component written again as its content.

### Levee.Analyzers
- **[LEVEE178](docs/rules.md#levee178-guests-sign-in-as-a-record-the-app-marks): guests declared where the app's records
  mark none for them are refused at build.** A Host (or a test composing one) calling `o.SignIn.Guests(...)` whose
  `[SignedIn]` records, its own or its Composition's, hold no `[SignedIn(Caller.Guest)]` built and started, and every call
  a guest made was 401. So is one whose guest's record (an `IGuestPrincipal`) is unmarked, named in the message, while
  every mapping the Host writes is the generated `LeveeSignIn.Principal`. Only an app already broken that way is refused:
  one that makes its guests' principal itself, maps by a mapping of its own, or marks no record at all, isn't judged. See
  [the decision](docs/decisions/guests-declared-with-no-record-to-sign-in-as.md).
- **[LEVEE179](docs/rules.md#levee179-a-rendered-region-is-its-fragment-alone): a rendered region given content is
  refused at build.** `<HxRegion ... Rendered="true">` with content between its tags, which it would never show.

### Docs
- **A held socket's billed send is fenced by its claim alone, and why that's enough:** the decision on a billed send from
  a long step says why no fence on the job's attempt is needed beside it (the claim is held and checked in the send's own
  record transaction), and a test holds a lapsed and a replaced claim to recording and sending nothing.
- **[Antiforgery](docs/web.md#antiforgery):** a refused request is answered by its kind: htmx gets the problem, `antiforgery.invalid`; a plain form's post the 400 alone, its body the app's status page's.
- **[Third-party clients](docs/clients.md#third-party-clients) in Clients, catalog & MCP:** a client's metadata document,
  dynamic registration and the marked resource, pointing to Sign-in where they're whole.
- **[Sign-in in development](docs/sign-in.md#in-development): a sign-in code read from a development outbox:** the mail port chosen by `Providers:Mail`, the vendor's adapter in production and an outbox adapter in Development, its directory a settings record and its time the `TimeProvider`'s, each send written once and whole before it's there, its file its owner's alone.
- **[Sign-in, from the scaffold](docs/sign-in.md#from-the-scaffold): each step builds and its tests pass:** what sign-in sends (its operations, handlers, mail port and the policy's grant to `levee.identity`) comes with the tests LEVEE127 asks for, before the Host names it, and the tests' store and the Host's identity login come before the Host reads them; the web step says what its tests take.
- **The guides name the namespace a snippet's types come from where the scaffold doesn't import it:** `using
  Levee.Identity;` for `AddLeveeIdentity` and `LeveeIdentitySetup` (the Host, the Tool, the test fixture) and `using
  Levee.EntityFrameworkCore;` for a migration's `AddLeveeSchema`.
- **[Sign-in, from the scaffold](docs/sign-in.md#from-the-scaffold), the Host:** its MCP takes `request.User is { } user ? LeveeSignIn.Principal(user) : null`, where the step's unguarded call didn't compile on a nullable user.
- **[`LeveeSignIn.SignOut`](docs/web.md#signing-in) and antiforgery:** the result checks no token itself, but the web
  checks the page's on the app's endpoint as on any post, so a form posting to it carries one; a GET that signs out
  whoever asks is still logout CSRF.
- **[Clients](docs/sign-in.md#clients) and [in development](docs/postgres.md#in-development):** the Tool's development settings are `src/<App>.Tool/appsettings.Development.json`, not another app's path.

### Repository
- **An installation of 0.13.0 is upgraded from in the tests:** its schema, grants and drain as its own CLI prints them.

## 0.13.0 (2026-12-11)

What a person signs in as, beyond the code, and what a consumer's stage found its reads and its funnel missing, each shaped for every app. An operation reads its caller's verified addresses by kind, each confirmed or vouched for, and the platform finds who holds one; a Tool seeds a person by an address in the form sign-in compares, so a seed signs in by a code as anyone does; a client's `login_hint` prefills the sign-in page. An access word is described once, and the consent page reads that line and says how the client became known and that no one verified it. A web makes its guest on its own server the moment a visitor first needs one, with no redirect and no page, merges it into the person who signs in, and every sign-in hop is a redirect; the app names its sign-in path, an endpoint signs someone out, and a sign-in that didn't finish is tried again from where the app began it. A feed's page says rows are still to come, and a cursor starts at now; a read sees one snapshot, and a live page outlasts a read that raced a write; concurrent misses of a kept read in a process share one fill, and a long step's adapter makes a billed send. A post fragment's parameter the form can't bind is refused in the build.

**Upgrading:**

- **Every replica of a web that answers the sign-in's callback runs this release before the web calls
  `SignInAsGuestAsync`, as every Identity Host does:** an earlier replica's callback has no merge, so a person signing in
  there has their cookie written over the guest the web made, and the guest's work goes with it
  ([Sign-in](docs/sign-in.md#guests)).
- **A guest grant whose sign-in decision couldn't be answered is 400 `temporarily_unavailable`, where it was 429:** 429
  (with `Retry-After`) now means the address's or device's hour of guests is spent, and nothing else. A native app retries
  both: after `Retry-After` on 429, and soon, with backoff, on a 400 whose `error` is `temporarily_unavailable`; any other
  error is no guest ([Sign-in](docs/sign-in.md#a-native-app)).
- **A Host whose third-party resource offers an access word no line describes doesn't start:** describe each word a
  `.LeveeResource(...)` offers, once, in the Contracts project whose operations declare it,
  `[assembly: AccessWord("<your.access>", "<YourLine>")]` ([Sign-in](docs/sign-in.md#an-access-words-line)).
- **A `catalog.json` that describes its access words is read only by this release's CLI and later:** move the tool with
  the packages, as the scaffold pins them.
- **`FeedPage<T>` takes `Pending`:** a page mapped to another, `new FeedPage<TOut>(rows, page.Next)`, passes
  `page.Pending` too, a page deconstructed takes three values, `var (rows, next, pending) = page`, and a contract's page
  carries it to its client ([A feed](docs/postgres.md#a-feed)).
- **Deploy every Host that answers a feed's pages before a client whose page requires `Pending`:** a contract page's
  positional `bool Pending` is a required parameter, so a client built against it refuses an earlier Host's page, which
  has none.
- **Answer a cursor made by `NowAsync` only once every Host and typed client that parses the feed's cursors runs this
  release:** 0.12.2's `FeedCursor` reads only a transaction and a key, so it refuses a cursor at now, which has no key or
  carries its snapshot, and the cursors after it while that snapshot's transactions are still to come.
- **A post fragment's `[Parameter]` no form field binds fails the build (LEVEE158) and the web's start:** declare it as
  a type a field carries (text, a type that parses, a `Nullable<T>` of one, or a `T[]`, `IReadOnlyList<T>`,
  `IReadOnlyCollection<T>` or `IEnumerable<T>` of one), or move what isn't the form's (child content, a setting of the
  page) to the component that renders the form.
- **An operation that declares only reads sees one snapshot throughout:** a read that waited within itself for another
  transaction's commit (a poll inside a read handler) never sees it; make that wait a job, or a write.
- **`IVerifiedAddresses.OfAsync` answers `VerifiedAddress`es, each saying how it's held:** an app that implements it
  itself answers `new VerifiedAddress(address, AddressVerification.Vouched)` for another provider's word, `Confirmed` for
  an address its own account confirmed. `AddLeveeVerifiedAddresses` and the test book change nothing for their callers
  ([Security](docs/security.md#verified-addresses)).
- **A Host that replaces Identity's `ILookupNormalizer` doesn't start:** take its registration out. Sign-in, the Tool and
  the confirmed-address index compare an email by Identity's own normalized form, and a Host normalizing otherwise would
  find, claim and hold an address apart from the Tool ([Sign-in](docs/sign-in.md#a-persona-the-tool-makes)).
- **Seed with `LeveeIdentitySetup.PersonAsync` once every Host runs this release:** an earlier Host decides a guest's
  promotion without the address's claim the Tool's call waits on ([Sign-in](docs/sign-in.md#a-persona-the-tool-makes)).

### Levee
- **`LeveeErrors.GuestsTooMany`, `GuestRefused`, `GuestUnavailable`:** a web's answers to a guest it couldn't make.
- **`[assembly: AccessWord(word, description)]`:** an access word's one line, read by the consent page, `catalog.json`
  and OpenAPI, carried by every generated catalog and judged again as a catalog is made from its parts
  ([Sign-in](docs/sign-in.md#an-access-words-line)).
- **`FeedPage<T>.Pending`:** rows the query keeps are committed past the page but held back behind an older transaction
  still running, so a reader at the end asks again soon
  ([its decision](docs/decisions/a-feeds-page-says-rows-are-still-to-come.md)).
- **`ICallerAddresses.MineAsync`:** the verified addresses of the person sending the operation, each a `VerifiedAddress`
  in the form sign-in keeps it, its `Kind` (`Email`, `Phone`) and how it's held (`Confirmed` on the account, or `Vouched`
  by a provider the app trusts), the same on Levee.Identity, another provider and in tests; refused to a caller that isn't a
  person, and in a `[Cached]` read or anything its handler or admissions send, a stream's admissions send as it opens
  one, or a stream's handler sends as it reads one
  ([Security](docs/security.md#a-callers-own-addresses)).
- **`IAddressHolders.HolderAsync`:** the subject holding an address confirmed, for the platform's own caller (the system,
  staff, the platform's client) from an internal platform operation, checked by the lookup whatever the access policy
  grants; never by an address only vouched for ([Security](docs/security.md#who-holds-an-address)).
- **One fill per kept read:** concurrent misses of a `[Cached]` read under one key wait on one run of its handler in a
  process, holding no transaction or connection while they wait, and are answered what it kept as a hit is, each told
  the billed sends it saved; a fill that keeps nothing leaves each to run the read itself, checked again and counted once.
  Across replicas each process may still fill once ([guide](docs/caching.md#when-many-ask-at-once),
  [held](docs/decisions/one-fill-across-replicas.md)).
- **A kept read keeps nothing it depends on beyond its partition:** a read of another partition sent two sends below
  it, by its admission, by a stream it reads (however deep) or that stream's admission, or by the access policy of a
  call it sends, and a stream of another partition it opens, keep nothing of each read above whose key holds no
  generation of that partition, as a read its handler sent already didn't ([guide](docs/caching.md#when-its-dropped)).

### Levee.EntityFrameworkCore
- **`db.Notes.NowAsync(ct)`:** the feed's cursor after exactly what's committed in the reader's snapshot, so a reader
  that wants only what comes next starts there without paging every row before it, and a transaction running then is
  still handed once it commits ([its decision](docs/decisions/a-feed-read-from-now.md)); refused on a standby, whose
  snapshot names nothing running.
- **A page that answers `Pending` keeps nothing:** a `[Cached]` read that read it (in its handler, an admission, or a
  stream's handler it reads) isn't kept, nor is any read it's part of, so a reader asking again soon reads again: what's held back shows once the older
  transaction ends, and one that rolls back moves no generation ([A feed](docs/postgres.md#a-feed)).
- **A page's `Pending` is read in its own statement:** of one snapshot and one horizon with its rows, an empty page
  included; a write's own inserts aren't counted.
- **Every read-only operation runs at repeatable read** (a fill kept across scopes aside, which proves a sealed table's
  policy after locking it): its statements read one snapshot, whoever the caller, so a root and its rows read in two
  statements agree and `InputsOfAsync` is no longer refused `store.stale` by a write that
  committed between them ([its decision](docs/decisions/a-read-on-one-snapshot.md)).

### Levee.AspNetCore
- **`x-levee-access-description`:** an operation's access word's line, beside `x-levee-access` in OpenAPI.

### Levee.Identity
- **A code signs only into the account holding the mailbox it was sent to:** an account holding an email spelled otherwise
  that Identity normalizes alike (`ς` and `σ`, which a mail server delivers apart) is no one's to sign into by a code to the
  other spelling, whether found as the code was asked for or by its claim, so no guest is merged into it either. Until the
  code proves the mailbox it answers as an address with no account; once it has, the page says the address can't sign in
  here and links back to signing in. An email in another case is one mailbox ([Sign-in](docs/sign-in.md#one-time-codes)).
- **`IAddressHolders.HolderAsync` answers no one for such a spelling**, as sign-in signs no one into it
  ([Security](docs/security.md#who-holds-an-address)).
- **`LeveeIdentitySetup.WebClientAsync(..., guests: true, ct)`:** a web whose server starts its visitors' guests, counted by
  the visitor's address it names (`levee_address`, one IP however written), and merges one into the person who signs in on
  its session (`connect/guest/merge`), the person signed in for that sign-in (`auth_time`, now in a person's tokens) and
  still able to; a merge decided and not finished is finished by its retry or the sweep, and reported done once it is.
  `identity.levee_guests` gains `web_client` (a migration of the Tool's).
- **A guest grant past its count alone is 429:** an unanswered sign-in decision is `temporarily_unavailable` at 400, as
  OAuth says, so a client tells the visitor's rate from an outage (see Upgrading).
- **A merged guest's account a stop left behind is removed by the sweep**, its row kept until it is.
- **The consent page shows each word by its line**, in place of its operations' summaries, and says how the client became
  known (its metadata document at its host, or registering itself) and that who runs it hasn't been verified; a request
  whose words its resource no longer offers or describes is asked again from the app.
- **`LeveeIdentitySetup.PersonAsync(owner, address, ct)`:** the Tool's persona, the subject holding the address confirmed,
  made where no one does: one person however the address is written, however many Tools run, beside live sign-in, and
  never an address a guest's sign-in is confirming for itself, nor a mailbox another account holds spelled otherwise
  ([Sign-in](docs/sign-in.md#a-persona-the-tool-makes)).
- **Whatever confirms an address takes one claim on it:** a code's new account, a registration's confirmation and a guest
  becoming the account its address names lock the address as its holder is compared, and read its holder and a pending
  promotion together, so a guest's promotion and a new account never both take one address; a registration whose address
  another account confirmed meanwhile signs into that account, and the registration goes; so does a new account whose
  address a Host of an earlier release confirmed first.
- **`login_hint` prefills the sign-in page:** an email or a phone number a client's authorization hints fills the code
  field of its kind, for a method the Host declares; it sends no code and says nothing of an account
  ([Sign-in](docs/sign-in.md#the-pages)).
- **`IAddressHolders` is registered by `AddLeveeIdentity`.**

### Levee.Web
- **A sign-in begun with no guest writes nothing over one the web made before it came back:** another tab's guest, or a
  lapsed guest's merge still to finish, is kept, and the failure page's try is a sign-in that carries it; the provider's
  session the person already had isn't ended. A guest's link taken again over the guest it began on still replaces it
  ([Sign-in](docs/sign-in.md#guests)).
- **`await HttpContext.SignInAsGuestAsync(ct)`:** a visitor made a guest on the web's own server the first time it needs a
  caller, no redirect and no page, signed in with the web's cookie, and this same request's platform calls carrying its
  token; someone signed in stays who they are, and too many from the visitor's address (`guest.too_many`, 429), a refusal
  (`guest.refused`) or an outage (`guest.unavailable`) is an answer the app shows. Signing in carries its work to the
  person, merged server-to-server before their cookie is written; it has no link back, and its sign-out ends nothing at the
  provider ([the decision](docs/decisions/a-webs-guest-made-server-to-server.md)).
- **`LeveeSignIn.SignOut(returnUrl)`:** an endpoint's result that signs its caller out as `POST /_levee/sign-out` does, the
  provider's session ended too, and sends them on; htmx is answered `HX-Redirect`, and the endpoint is the app's to protect
  ([the decision](docs/decisions/a-web-endpoint-signs-someone-out.md)).
- **`LeveeSignInOptions.SignInPath`:** where Levee sends a browser to sign in (a session's end, a live page's, the failure
  page's fallback), `/_levee/sign-in` unless the app names its own, which `MapLeveeSignIn` maps; a guest's session there
  signs in, carrying what it made ([the decision](docs/decisions/the-apps-sign-in-path.md)).
- **Every hop of a sign-in is a redirect:** the provider answers with the code in the address, never its page that posts
  itself; in Development the correlation and nonce cookies are `SameSite=Lax`, which a browser keeps from `http://localhost`
  ([the decision](docs/decisions/every-sign-in-hop-a-redirect.md)).
- **A live push whose render is refused `store.stale` is rendered again:** up to three renders while the push is in
  hand (an item's push has no catch-up); stale every time, the stream ends for the browser to open again rather than
  with `levee:closed` ([Live pages](docs/web.md#live-pages)).
- **A post fragment's unbindable parameter refuses the web's start,** naming the fragment, the parameter, its type and
  the shapes a field carries ([its decision](docs/decisions/an-unbindable-post-parameter-refused-at-start.md)).
- **A sign-in that didn't finish is tried again from the page the app began it on**, the page that asked or the page whose
  form posted it, so a person passes through what the app asks there (a consent, a draft) again, where the page's link
  started a bare sign-in ([the decision](docs/decisions/a-sign-in-tried-again-from-where-the-app-began-it.md)).

### Levee.Http
- **A billed send from a long step:** a process's long step's adapter sends a billed read, recorded under the process
  and its caller in the scope its run is held to, in a transaction that first takes the run's hold, and metered as the
  process; it ends with the step. A billed send outside both an operation's handler and a long step is still refused
  ([guide](docs/jobs.md#a-billed-send-from-a-long-step)).

### Levee.Cli
- **`catalog.json` publishes each served word's line as `access`:** `diff` and `check` list a line changed, never as
  breaking; `catalog merge` merges the lines word by word.

### Levee.Testing
- **`VerifiedAddressBook.Vouch(subject, addresses)`:** an address a trusted provider vouches for, beside `Verify`'s
  confirmed ones ([Testing](docs/testing.md#through-the-dispatcher-as-a-principal)).
- **`BilledSendRecorder`** records a long step's send under its process and caller.

### Levee.Analyzers
- **LEVEE154, an access word is described once, where it's declared:** beside an operation of its word, once, in one line
  ([LEVEE154](docs/rules.md#levee154-an-access-word-is-described-once-where-its-declared)).
- **LEVEE158, a post fragment's `[Parameter]`s are its form's fields:** a parameter its route doesn't bind and no field
  can, its own or a base's, fails the build
  ([LEVEE158](docs/rules.md#levee158-a-post-fragments-parameters-are-its-forms-fields)).
- **LEVEE162:** a `[Cached]` read's handler reads no verified address (`ICallerAddresses`, `IAddressHolders`)
  ([rule](docs/rules.md#levee162-a-cached-read-reads-no-verified-address)).

### Docs
- **[Guests](docs/sign-in.md#guests) and [Signing in](docs/web.md#signing-in):** the guest made on the web's server is the
  conventional shape, the link the other way; an app's rule about who is signed in sits where the sign-in lands.
- **[An access word described once](docs/decisions/an-access-word-described-once.md):** built.
- **[A feed](docs/postgres.md#a-feed)** shows `Pending` and a read from now; **[Per operation](docs/postgres.md#per-operation)**
  says a read runs on one snapshot; the API reference leaves out what `PublicAPI.Unshipped.txt` marks removed.
- **What 0.13.0's trial found unsaid:** how a sign-in code is seen in development (the app's own adapter; Levee sends no
  mail), `guests: true` among the scaffold's steps to Levee.Identity, the https a Host taking third-party clients serves,
  and a feed's migration ending with `HoldAggregates` where its table is an aggregate's.
