# Changelog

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

## 0.12.2 (2026-12-10)

What a consumer's stage and connectors found wrong in 0.12, fixed. Levee's scope functions are no longer anyone's to run but the roles Levee grants them to, so a login an app grants `SELECT` on its tables (a reporting or CDC reader) can't read across partitions by setting Levee's settings; and `Postgres:Logins:<login>:MaxConnections` holds a login's connections within a Host to one ceiling, across the pools Levee makes for it. A connector asking `openid`/`profile` is taken as OpenID Connect defines them, a bearer token is read from the header alone so a signed form callback keeps its bytes, and the provider answers an error it can't send back, a sign-out with nowhere to return and a web's failed callback with pages of its own. A post fragment's nullable field binds, a web's start checks its own images, a live page whose subscription is done stops reopening it, and an open dialog survives a morph. 0.13.0's roadmap, from the same consumer's list, is on the roadmap.

**Upgrading:**

- **A bearer token goes in the `Authorization` header:** a client of a Host on Levee.Identity that sent its access token as
  a form field or in the query (`access_token=`), which Levee never documented, sends it as `Authorization: Bearer`; it's
  otherwise unauthenticated.
- **A login of the database's own that read an isolated table is refused once the owner's grants run:** `levee_scope()`
  and `levee_platform()` are revoked from PUBLIC, so such a login (a reporting or CDC reader that set `levee.scope` or
  `levee.platform`) read every tenant's rows, and its read is now denied; it reads through an operation, or, for what
  the app did, a drain's product events. A role that owns a writer of Levee's apart from the functions' owner is granted
  them first (`grant execute on function levee_scope(), levee_platform() to <role>`), or its next write in a scope is
  refused. The grants, and `UpgradeLeveeSchema()`, refuse while another role's grant still lets PUBLIC run either, naming the fix
  ([why](docs/decisions/a-login-not-levees-reads-no-isolated-row.md)).

### Levee.EntityFrameworkCore
- **PUBLIC loses its default execute on Levee's scope functions:** the schema, its upgrade and the grants each revoke it,
  so a role runs them only where it's granted them (the runtime role, by the grants) or owns them; a shared table stays
  readable by a login granted it ([Footholds](docs/security.md#footholds)).
- **`Postgres:Logins:<login>:MaxConnections` holds a Host's process to that many of a login's connections:** split
  between the operations' pool and one connection kept for Levee's writes beside an operation, at least 3; the start
  refuses two data sources of one login, and `LeveeDataSource.Create` refuses a ceiling over an unpooled data source or
  a host list. Unset, nothing changes ([A login's connections](docs/postgres.md#a-logins-connections)).
- **A context's connection is judged and held as the data source that made it, never by its settings:** one
  `SetDbConnection` puts in place, from a pool of identical settings, takes neither its provider's `VerifiedElsewhere`
  nor its place under the ceiling; a separate context's, the signal listener's and the start's isolation check's are
  judged for TLS before they open, as an operation's is.
- **The connection Levee writes beside an operation's is its data source's twin wherever the provider took the data
  source from:** a context configured with `UseNpgsql()` and a registered data source took a clone instead.

### Levee.AspNetCore
- **A subscription's stream ends with `completed`** when its handler ended it on its own: never for a failure, nor while
  the host stops ([Subscriptions](docs/subscriptions.md#over-http)).

### Levee.Identity
- **A connector asking `openid` and `profile` connects:** they're never access words, so one asking only those is asked
  for the resource's every word, as one asking none is; `openid` granted gives it an ID token naming the member by `sub`
  alone, with `auth_time`, its `sid` the consent's, so it signs no browser out unasked; `profile` adds nothing. A client already registered or kept from its
  metadata document asks for them as it is ([why](docs/decisions/a-connector-asking-openid-and-profile.md)).
- **A bearer token is read from the `Authorization` header alone:** never from a form body or the address, so a vendor's
  form-encoded callback keeps the bytes its signature is over; a token sent in a form or the address authenticates no
  one ([why](docs/decisions/a-bearer-token-read-from-its-header-alone.md)).
- **An error at `connect/authorize` or `connect/endsession` that can't go back to its client is a page to a browser:** the
  error, its description and the trace id on the sign-in layout, with OpenIddict's status, where it was bare text
  ([why](docs/decisions/a-provider-error-with-no-client-to-return-to.md)).
- **A sign-out that names nowhere to return lands on the provider's signed-out page** (`/Identity/Account/SignedOut`),
  where it landed on `/`, a 404 on a Host; its confirmation page is reached under the Host's path base
  ([why](docs/decisions/signing-out-with-nowhere-to-return.md)).
- **With third-party clients, the identity login's least is 4:** sign-in's sweep holds a connection for its run while it
  takes another, as a consent does for its turn, so a Host whose identity login has a ceiling and pools fewer than three
  for sign-in is refused as it starts ([A login's connections](docs/postgres.md#a-logins-connections)).

### Levee.Client
- **`LeveeClient` reads `completed` as a subscription's end**, telling a subscription that's done from a stream that
  closed.

### Levee.Web
- **A sign-in that doesn't finish at `/signin-oidc` is a page to start again from:** the provider's refusal, or a
  callback without its state, is a page of the web's with a link back to where it began (a guest's as a guest's) and the
  trace id, 400, or 502 where the provider was out of reach or failed, where it was a 500 ([why](docs/decisions/a-provider-error-at-a-webs-callback.md)).
- **A post fragment's nullable field (`int?`, `DateOnly?`) binds:** sent, it's read as its type; sent empty, it's null;
  not sent, the parameter is left as it was. A repeated field's empty values are null in place, and fields a base
  component declares bind too ([the decision](docs/decisions/a-post-fragments-nullable-field.md)).
- **A web's start is held to its own images:** its project's, its root component's and those of the Web projects they
  reference, not the process's entry assembly's (unless its application is named for no assembly), so a test project
  that references two webs starts each ([the decision](docs/decisions/a-webs-start-held-to-its-own-images.md)).
- **A live page whose subscription is done stops for good:** what changed before is sent, then `levee/completed`, which
  the runtime closes the stream on with nothing shown, rather than open it again after every retry
  ([the decision](docs/decisions/a-live-page-whose-subscription-is-done.md)). A browser that says it's someone else
  as the last push renders is sent none of it, and its stream closes as any caller changed does.
- **An open modal `<dialog>` stays open across a morph:** its `open` is the browser's, so a push into the region it's in
  no longer hides it while it's still modal, leaving the page inert; a nonmodal dialog's `open` is still the server's
  ([the decision](docs/decisions/a-dialog-open-across-a-morph.md)).

### Docs
- **[Roadmap](docs/roadmap.md):** 0.13.0 takes a caller's verified addresses read by kind and who holds one found, a person
  made by the Tool, an access word described once, and `login_hint`; a feed's pending rows and a cursor at now, one fill per
  kept read, a billed send from a long step and a read on one snapshot if there's room. Each is an open decision; what a
  consumer asked that Levee already gives a way to, or that one app alone needs, is held, each linked from its guide.
- **[Sign-in](docs/sign-in.md):** a sign-in page an app replaces at its path is its own, handlers and all: a Login of the
  app's posts its code forms to Levee's Code page and has no password or passkey handler; the layout restyles every page.
- **[Roadmap](docs/roadmap.md):** 0.13.0 takes a fragment's post parameter it can't bind, refused as the web starts, an
  open decision.
- **Deploying says what 0.12.2 asks of an upgrade:** no migration; the Tool's grants close the scope functions.
- **[`dotnet levee dev` failing with many worktrees on macOS](docs/decisions/dev-with-many-worktrees-on-macos.md):**
  held as the SDK's: macOS's file-system event streams, shared by every process, run out, and `dotnet watch` retries
  without end; `DOTNET_USE_POLLING_FILE_WATCHER=1` where `dev` runs.

### Repository
- **The development-CA stand-in example's test holds its certificate within its authority's validity,** so it no longer
  fails when the clock crosses a second between the two.
