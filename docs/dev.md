# Developing locally

<!-- guide: stub -->

## Levee decides

Under `dotnet levee dev`, everything outside the app's own processes and its database is a stand-in by default: a
vendor's delivery is captured, an identity provider is Levee's own, and mail, SMS, push and webhooks land in an inbox
the CLI and a browser read, each provider or scheme let through to the real service only where the app says so.
Postgres is always real, since row-level security, grants and transactions are what Levee holds and a mocked database
would hide them ([the decision](decisions/local-development-stands-in-for-what-the-app-doesnt-own.md)).

## You write

Nothing, to start: `dotnet levee dev` runs every Host and web of the app, and each Host it runs in Development sends the
checkout's collector what each call did. The rest is To be written.

It builds the solution first, once, less its tests (each project whose own file sets a test's `LeveeRole`, unconditioned,
and that MSBuild evaluates as one still, after what it imports, under the configuration the solution builds it in; every other entry the solution builds, of any kind), through a filter of it it writes to `.levee/dev-build.slnf`: an
outcome no test asserts yet ([LEVEE127](rules.md#levee127-what-the-catalog-declares-a-test-asserts)) fails the test
project's build, under `dotnet test` and a build of the solution as always, and keeps no Host from starting and saying
what it refuses as it starts ([the decision](decisions/dev-builds-the-solution-less-its-tests.md)). A test project whose
role is imported (a `Directory.Build.props`) or conditioned is built, and its failure still stops the start; so is one
whose role an import after its own file (a `Directory.Build.targets`) makes another's, that MSBuild can't evaluate,
whose configuration in the solution dev can't read (one a `.slnx` maps), or whose role the solution's whole configuration
(`CurrentSolutionConfigurationContents`) changes. The environment's `Configuration` and `Platform` are read in any
spelling, as MSBuild reads them.
What dev runs is still what each project's own file names: a Host or web its role comes to only by an import isn't one
it starts. So `dotnet levee catalog --no-build`, which reads the tests' builds too, reads none dev made: run it without `--no-build`.

## The collector

`dotnet levee dev` runs one collector per checkout, on 127.0.0.1 at a port the system picks, with a token new each run.
It hands each Host it runs in Development the collector's URL and a credential of that Host's own, made from the token
for its run and project (`LEVEE_DEV_COLLECTOR`, `LEVEE_DEV_TOKEN`), and removes both from every other process it starts.
A Host given them sends a record of each call and each captured delivery, without waiting: a record the queue has no room
for, or the collector never takes, is dropped. The collector keeps the last 1000 of each, and every route it serves takes
the run's token, reads included; a Host's credential reaches only what a Host sends (its records, a sign-in's take, which
only a Host that signs people in makes), and proves that Host alone to the collector, never another
([the decision](decisions/each-dev-host-holds-a-credential-of-its-own.md)). The run's token sits in a file of the
checkout's `.levee` only its user reads, so it's kept from a Host by what the Host is handed, not by the machine: a Host's
code runs as that user. A second `dotnet levee dev` of the checkout joins its collector only from the same Levee tool.

```sh
dotnet levee dev              # the Hosts, the webs, the database and the collector
dotnet levee dev trace        # what the Hosts did, newest first
dotnet levee dev inbox        # what they'd have sent
dotnet levee dev ui           # the collector in a browser
dotnet levee dev ui --no-browser   # its one-time URL printed, for a browser of your own
```

In the background (`dotnet levee dev &`), `$!` is the .NET SDK's process that runs the tool, which passes on SIGTERM
alone: `kill $!` stops dev and everything it started, as Ctrl+C does.

A second `dotnet levee dev` in the same checkout (one Host in another terminal) joins the collector the first runs, and
its Hosts' records go there until the first stops. The CLI finds it through `.levee/dev-collector.json`, which only
its user can read.

## Trace

Each call a Host makes under `dotnet levee dev` is one record: an operation or query, each attempt of a job or a process,
and each attempt of an inbound delivery. It has an id of its own, and a retry gets a new one. A job's attempt is linked to
the call that enqueued it, never made its child: the enqueuer's id is kept in the job's row, so every attempt, a retry's
included, says which call it came from, and its record names the job and the attempt it is (`job`), which is how the
queue's view finds what an attempt threw. An operation a handler or a process's step sends is a call of its own too,
its record naming the call it was sent from (`parentCallId`).

```sh
dotnet levee dev trace                          # the last 50, newest first
dotnet levee dev trace --refused                # only those that didn't end ok
dotnet levee dev trace --operation notes.create --last 5
dotnet levee dev trace 0190a3c4d5e6f708192a3b4c5d6e7f80   # one call whole
dotnet levee dev trace --json                   # the records as the collector serves them
```

A line says when, the call's id, how it ended (`ok`, `refused`, `failed`), how long it took, what it was, how it came
(`http`, `mcp`, `assistant`, `job`, `process`, `inbound`, `operation` for one a handler sent) and who called: their kind (`member`,
`client` for a server's client or a key, `delegate`, `guest`, `staff`, `platform`), subject and scope, and the holder the
call was held to inside it (`holding agent:42`, the app's own key for an agent or a source, a job's its enqueuer's),
where it was. Beneath a refusal are its
code and who refused it (`access policy Acme.Policy`, `credential limits`, `admission Acme.OnePlan`); beneath a bug that was
one of Levee's own checks, the check and its `Fix:`. One call shows each step against its start (scope, authorize,
admission, handler, audit, enqueue, provider, commit, rollback), its SQL, what it enqueued, and the attempts of the jobs it
enqueued.

What a record never holds: the call's input or result, a failure's own message (only its code: a handler's or a policy's
words, or the JSON reader's about the input, can carry what the caller sent), or a literal of its SQL. Each statement is
read from Npgsql's own spans, EF's and Levee's alike, and kept with every literal a `?` and every comment gone; a command
Levee can't strip safely (a `SET`, DDL, a type modifier that isn't a number, a quote it can't be sure where Postgres ends)
keeps its time and loses its text. Each names the login it ran as (`as app`, `role` in JSON): the one its data source
signs in as, for a data source `LeveeDataSource.Create` built in Development, read by the name Npgsql gives it,
whatever name the app gives it. Levee sets no other role as it runs, so that's the role unless the app sets another (a `SET ROLE`, a
connection's initializer). A data source built otherwise names none, unless the app gives it a name one Levee built
has; two Levee built that the app names alike for different logins name neither. A bug's message is Levee's own, with
the trace to quote.

Nothing is captured in a Host without the collector: the dispatcher checks for a sink once, and nothing is timed,
formatted or listened for without one. While a Host under dev runs a call, Npgsql's span for each command exists because
Levee asked for it, so an exporter of the app's that listens to Npgsql is told of it too ([the decision](decisions/a-trace-of-each-call-in-development.md)).
A subscription's record is its opening.

## Inbox

A provider action that delivers to someone (a mail, a text, a push, a webhook to a tenant's endpoint) says so beside its
`[ProviderAction]`, and its capture, where the provider is registered, reads the body it sends into what the inbox shows:

<!-- snippet: mail-provider -->
```csharp
// A message is one act at the vendor, held to the key it's sent with, and a delivery: under dotnet levee dev, captured.
[Provider("acme_mail", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class AcmeMailApi(ProviderClient<AcmeMailApi> acme)
{
    [ProviderAction("messages.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> SendAsync(AcmeMessage message, [SendId] string sendId, CancellationToken ct) =>
        acme.SendAsync<Unit>(ProviderRequest.Post("messages", message).WithIdempotencyKey(sendId), ct);
}

internal sealed record AcmeMessage(string Account, string Subject, string Text, string? To);

// Acme Mail's key, its alone: Development captures every message, so a Host there starts without it.
[Settings("AcmeMail", KeyOf = typeof(AcmeMailApi), Adapter = typeof(AcmeMailer))]
internal sealed partial record AcmeMailKey([property: Secret] string Key);

[Adapter("acme")]
internal sealed class AcmeMailer(AcmeMailApi acme) : IMailer
{
    public Task<Result<Unit>> SendAsync(Mail mail, string key, CancellationToken ct) =>
        acme.SendAsync(new AcmeMessage(mail.Tenant, mail.Subject, mail.Body, mail.To), key, ct);
}
```
<!-- end-snippet -->

<!-- snippet: mail-capture -->
```csharp
// What the inbox shows of each message, read from the body the action sends; it reads no answer, so none is declared.
services.AddLeveeDelivery<AcmeMailApi, AcmeMessage>(nameof(AcmeMailApi.SendAsync),
    message => new DevDelivery([message.To ?? message.Account]) { Subject = message.Subject, Text = message.Text });
```
<!-- end-snippet -->

In Development each send of it is answered there and then, never handed to the network: with no body for an action that
reads none, or with the vendor's record the capture's third argument makes (the record the action's own read takes, not
what the action returns; a record of another shape is read as the vendor's would be, so make it the one the vendor
sends). Everything above the wire runs as it does against the vendor: the retries, the once marker (the capture's 2xx
lands it), the billed record, the logs. A keyed action's repeat (a job run again, a retry) is the same delivery, answered
the same answer: make an answer from the body, not at random, and a repeat on another Host answers alike. Under
`dotnet levee dev` each is kept in the checkout's collector, with the call that made it:

```sh
dotnet levee dev inbox                          # newest first
dotnet levee dev inbox --to ada@example.com     # to one recipient
dotnet levee dev inbox --channel sms --json     # one channel, as records
dotnet levee dev inbox --code --to ada@example.com
```

A sign-in code is a delivery the app's own operation makes (`EmailCodes`, `SmsCodes`), and so is an invitation
(`Invitations`): the operation's handler sends through its port, its adapter through an action like the one above, and the
code lands in the inbox; one the vendor makes ([sign-in](sign-in.md#a-code-its-vendor-makes-and-checks)) is the capture's to
make up, and its stand-in's to check. A delivery made while one of those operations runs is code-bearing: listed without its subject or
bodies, which only `--code --to` shows, newest first. One the app sends from elsewhere (its own magic link) says so,
`CodeBearing = true`. An HTML body is listed as text, never rendered here.

A send in Development with no collector (the Host run without `dotnet levee dev`) is still captured, and only logged. A
delivery declared with no capture, one made through the vendor's SDK, or one whose capture can't read the body sent is
refused before anything is claimed, recorded or sent, never passed to the vendor. Each provider call is a step of its
call's trace: `captured` (answered in Development without the vendor: a stand-in's answer, a drop, a delivery, which
lands in the inbox), `replayed` (answered from a recording, below), `passedThrough` to the vendor, or `refused`.

Its key is the provider's alone (`KeyOf`, in the record above), sent by its registration on each send that reaches the
vendor:

<!-- snippet: mail-key -->
```csharp
// Its key on each send that reaches Acme Mail, none in Development, which captures every one.
services.AddLeveeProvider<AcmeMailApi>(http => http.BaseAddress = new Uri(configuration["AcmeMail:Url"] ?? "https://mail.acme.example/"),
        options => configuration.GetSection("AcmeMail:Calls").Bind(options))
    .AddLeveeKey(ProviderKey.Bearer<AcmeMailKey>(key => key.Key));
```
<!-- end-snippet -->

So a Host whose every send of the provider Development captures starts without the key: nothing asks for it, nothing reads
it, and the provider's transport refuses every send, so nothing of it leaves. A developer without the vendor's account sets
nothing. Where a send may reach the vendor (`--real`, `--record`, any environment but Development) the key is asked for as
the Host starts. A key kept in a record of the app's other settings, or read by a handler, is still asked for: Levee can't
say it goes to that provider alone, and the start's message shows the record to move it into
([its decision](decisions/a-captured-providers-key-in-development.md)). A webhook's signing secret is never the
provider's key, and is always asked for: a value Levee stood in would verify a forged delivery.

**Held:** `[Delivers]` on a method that isn't one of its provider's actions doesn't build
([LEVEE209](rules.md#levee209-a-delivery-is-a-provider-action)), nor a capture naming an action not marked `[Delivers]`
([LEVEE208](rules.md#levee208-a-deliverys-capture-names-a-delivery)), which a Host also refuses as it registers; in
Development a delivery with no capture, sent through an SDK, or whose capture can't read its body is refused before
anything is claimed, recorded or sent; a provider's key taken by anything but its registration doesn't build
([LEVEE270](rules.md#levee270-a-providers-key-is-read-by-its-registration-alone)). **You decide:** which actions deliver
and on which channel, what the inbox shows of each and the answer it's given, and `CodeBearing` on a code the app sends
outside Levee's own operations.

## A vendor's webhook, replayed

```sh
dotnet levee dev inbound /webhooks/acme/3f2c0e1a-... --file payload.json
dotnet levee dev inbound /webhooks/acme/3f2c0e1a-... --file payload.json --header "Stripe-Signature: t=...,v1=..."
```

The payload goes once to the Host's own route, as the vendor's POST would: its routing, root and connection, its inbox
and the operation its hook sends. Without `--header` the route signs it for its connection, inside the Host, trying each
scheme Levee knows (Standard Webhooks, Stripe, GitHub, Slack, Shopify) against the source's own `Verify` and keeping the
first it accepts; the connection's keys never leave the Host. A vendor that signs with a private key (Ed25519), or a scheme
of its own, says so: replay a delivery the vendor signed, with `--header` for each header it signed. `--host` names the
Host where dev runs more than one that listens. The collector reaches only a Host dev listed, on this machine, after it
proves it holds the credential dev handed it, and the route takes a replay only from it; the webhook must be mapped on the app
(`o.Webhook<TSource>(pattern)` in its `AddLeveeHost`), not only in a route group.

## Diagram

The collector serves the running app's model ([seen whole](shape.md#seen-whole)) at `/model`, read from the build dev
made, as `dotnet levee diagram --json` reads it: the one Host's, or with several, the one `?host=` names: by its
assembly's name as its build names it, else its name in the run or its project's (asked without, it answers 400 naming each). `?format=mermaid&view=modules|roles|operations|data` draws one view, `?format=c4`
the containers.

## UI

`dotnet levee dev ui` opens the collector in a browser at its own origin, `<checkout>.collector.localhost`, which
browsers resolve to this machine: its one session cookie never sits beside the app's, nor another checkout's. The URL it
opens is good once, for a minute. `--no-browser` prints it and opens nothing, for a browser of your own (an agent's).

The page reads what the CLI reads, from the same routes, and shows nothing an agent can't get at a terminal:

- **Traces:** the calls, newest first (`/traces`), and one call whole: its steps against its start, its provider calls,
  its SQL, what it enqueued and the attempts linked to it, the call it was sent from. A trace id links out to the app's
  own trace viewer, Aspire's dashboard by default (`http://localhost:18888/traces/detail/{traceId}`), another kept in the
  page's settings, in that browser alone.
- **Inbox:** the captured deliveries (`/sends`). A delivery's HTML renders in a sandboxed frame, served apart with a
  policy of its own: no script, no request out, no form, nothing it can do to the page. A code-bearing one shows its code
  only when asked, through `/codes`, and only its own.
- **Jobs:** the queue (`/jobs`), one job's attempts, and a retry.
- **Catalog:** one running Host's model (`/model`): its modules, operations, ports, vendors and what each uses in
  development, tables and their isolation, clients, sign-in methods, with what the build can't prove shown as unknown.
- **Diagram:** the model's views, drawn as Mermaid in the page, from a copy compiled into the tool: no CDN, and it draws
  offline.
- **Sign in:** opens a web's sign-in in this browser, where the dev provider's page takes who signs in; what a
  `dotnet levee dev signin` armed is shown, since it takes the next sign-in first, and can be disarmed.
- **Playground:** runs an operation on a Host, through its own operations' route (where the Host says it maps them, its
  `o.Paths.Operations`; one mapped only within a group or a branch, which the Host can't say, is named once beside it and
  kept): its authentication, its principal's delegate, its access policy and admissions, as a client of it would. A Host
  with `AddLeveeDevelopment()` is called as the claims you give, the first naming who, as `dotnet levee token` makes them;
  a Host on Levee.Identity takes its own tokens alone, so you paste one it issued (a device sign-in). With neither, the
  call carries no credential: an operation anyone may call runs, and the rest answer as they answer anyone. Without an
  operation, it lists the catalog as that caller sees it, each operation's input schema with it.

The playground's call goes from the collector, never the browser, and only to a Host dev runs in Development that
listens on this machine: first the Host says where it maps its operations (asked at its root by `LEVEE-DEV-OPERATIONS`,
answered with its credential over the paths it names, by a Host that maps them on the app; the path it routes, without a
`UsePathBase` base), then proves, at that path, that it holds the credential dev handed it (asked there by `LEVEE-DEV-HELLO`), and the
call rides the connection those came on, or isn't sent. Neither takes a path of the app's: each is asked by a method of
its own, answered only by a Host dev handed its collector. A webhook's replay asks `LEVEE-DEV-HELLO` at the Host's root,
naming no route or connection until the Host has proved itself, and rides that connection too. A call or a replay whose
answer never comes may have been taken, and isn't sent again.

## Sign in

Under `dotnet levee dev`, a Host that signs people in (`o.Identity(...)` in its `AddLeveeHost`, its external logins declared) stands Levee's
dev provider in for every external scheme: those added at start (`.AddGoogle()`, `.AddMicrosoftAccount()`,
`.AddOpenIdConnect(...)`, any OAuth 2.0 handler) and every one the app supplies (a tenant's single sign-on). "Sign in with
Google" goes to a page of the Host's own, `/dev/sign-in` unless the Identity options' `Paths.DevSignIn` moves it (mapped
under dev alone, and refused as it maps where a route of the provider's answers one segment beneath it, as the page does), where you choose who signs in
from one list (the people the Host declares, the app's accounts, those used lately) or type someone (an email, a subject,
a name, claims such as `hd=acme.com`), and comes back through Google's own handler and its real
callback, so everything after runs as it would: provisioning, `EmailVouchedBy`, `RoutesAddresses`, a tenant's routing and
its issuer's binding, a guest's merge, the app's `Decides` and admission. Nothing is registered with the real
provider: a scheme added at start needs no client id or secret (unless the app's own `IOptionsFactory<>`, which checks a
scheme's options before the dev provider's word, keeps them set), one the app supplies still names its client id in its
own record, no redirect URI is registered anywhere, and the port is whatever dev chose: the provider is the Host's own
process, and its handlers reach it through no network. The page's form may lead only to the Host itself and to where the
sign-in returns, as its client registered it: a web's callback on this machine (`WebClientAsync`'s confidential client), or
a native app's own address (`NativeClientAsync`'s: its private-use scheme, `com.example.app:`, or its claimed link's
origin), never a third party's. A browser holds every redirect after a form's post to the page's `form-action`, and
neither is the Host ([the decision](decisions/the-dev-sign-in-page-reaches-a-native-apps-redirect.md)).

A phone reaches the Host through a tunnel: `dotnet levee dev --public-url https://<your-tunnel>/` serves the one Host that
signs in there too (`--public-url Api=https://...` where several do), its issuer and every web's authority this run. While
it's served, the dev provider signs in only whom this machine approves, at localhost too: its page shows a code, no form,
and `dotnet levee dev signin --challenge <code> --as <email>` approves that one sign-in; the page, asking again every few seconds,
then goes on by itself as the one named, and the Host's own lines say the code too. The Host refuses to start where an
issuer of its own (`o.Issuer`, a launch profile's) isn't the public URL, and fetches no third party's document from this
machine while it's served, `ThirdPartyClients(localhost: true)` or not ([A native app in
development](sign-in.md#a-native-app-in-development), [the decision](decisions/a-phone-signing-in-under-dev.md)).

```sh
dotnet levee dev signin site --as ada@example.com              # the next sign-in, any scheme
dotnet levee dev signin site --as 00u-kim --scheme acme-sso     # with that scheme alone
dotnet levee dev signin site --as kim@acme.com --tenant acme    # with any scheme of acme's
dotnet levee dev signin --challenge K7QM-2XPA --as ada@example.com   # the page showing that code (--public-url)
```

The people a team signs in as are declared once, in the Host's `appsettings.Development.json`, and the page offers each
first, in the order written, so signing in as one is a single choice:

```json
{
  "Identity": {
    "Dev": {
      "People": [
        { "Email": "ada@acme.com", "Name": "Ada Lovelace", "Claims": { "hd": "acme.com" } },
        { "Subject": "00u-kim", "Email": "kim@acme.com", "Claims": { "groups": [ "admins", "staff" ], "email_verified": false } }
      ]
    }
  }
}
```

Each is an email or a subject at least (the subject the email lower-cased unless `Subject` names another), a name, and
claims the provider doesn't say itself (an array is a claim of several values); a subject declared twice, or a person the
page couldn't take as typed, refuses the start. They're read as the page is shown, so one added while dev runs is offered
at the next sign-in; one that's unfit then is listed beneath, not offered. A declared person's account is one the app means
to exist: their first sign-in makes it, never asking "new here, or add to an account?", under `InviteOnly()` with no
invitation too, and every one after signs into it.

A sign-in hinted who's expected (`login_hint`, an invitation's link) fills the page's email with it.

The list offers the app's accounts too: each that holds a login of the scheme, the latest kept first (twenty at most),
as the dev provider last answered for that subject (email, name and claims), so a restart of the Host or of
`dotnet levee dev` forgets no one the database holds. The provider keeps who it answered as with the login as it's added
or signs in, in Identity's own token table (`AspNetUserTokens`, its provider `levee.dev:` and a hash of the login's
subject), and drops it as the login is removed, by any Host, or signs in through the real provider
(`Identity:Dev:Real`); with two browsers at the page at once for one subject, the answer kept is the provider's last for it. A login from before 0.24.2, or one whose record no
longer fits the page, is offered by its subject alone, and its next sign-in through the page keeps it. Where the token
table can't be read, the list offers the rest. A person the Host declares is offered as declared, never again as an account, and an account
isn't offered again among those used lately. While a login is being added to an account, the list offers no account: each
of those logins is already another account's.

`dotnet levee dev signin` arms the collector with who the next sign-in is, then opens the web's sign-in: choose the
scheme there and you're signed in as that identity without the dev page. An email signs in with the email lower-cased as
its subject; anything else is a subject alone; either naming a declared person (their email in any case, their subject
as written) signs in as that person, their name and claims too, and then one naming an account's subject or email (the
latest signed in, where two share one) as that account last signed in. It's good once, for two minutes, held to the web's client (`--client`, or
the `Identity:ClientId` dev read from how it started the web: its environment, launch profile, user secrets and settings
files; where dev read none, `--client` is required and nothing is armed without it) and to `--scheme` or `--tenant` where given; adding a login to an account
never takes it. A browser signed in already goes straight back as whoever it is: sign out first. `--no-browser` prints the
web's sign-in URL and opens nothing, for a browser of your own: the arm is the collector's, so whichever browser signs in
next takes it.

## Jobs

The collector reads the checkout's queue from the database dev made, as the jobs role, through Oxbow's own client: the
jobs waiting, running, failed (another attempt coming) and dead (out of attempts, or ended for good), one job's
attempts, and a retry, or a stuck one's rescue.

```sh
dotnet levee dev jobs              # newest first, all but the completed
dotnet levee dev jobs --failed     # failed and dead
dotnet levee dev jobs --stuck      # running, with no sign of their run for two minutes
dotnet levee dev jobs 42           # its attempts, and the call that enqueued it
dotnet levee dev jobs retry 42     # run it again now, or ask Oxbow's rescuer for it if it's stuck
```

A job's operation is named where its input isn't sealed. Each failed attempt says how it ended (it threw, timed out,
was cancelled or rescued), what it threw by type, and Levee's own code; never the message, which is whatever the handler
wrote and stays in the Worker's log, nor the job's input. An app's own refusal code is the attempt's call's: the job names
the call that enqueued it, and `dotnet levee dev trace` shows that call and each attempt linked to it.

Stuck is a suspicion, not a verdict: Oxbow keeps no record of which process holds a run, so a running job is shown stuck
once neither its attempt starting nor a heartbeat has been seen for two minutes. A retry is Oxbow's own: a job that isn't
running is made available now (one out of attempts gets one more; a completed one runs again, its operation answering as
it recorded). Oxbow's retry leaves a running one alone, so a running one is asked of Oxbow's rescuer instead, for the
attempt read and only once it's been quiet two minutes ([Rescuing a stuck job](https://github.com/rkingon/Oxbow/blob/main/docs/managing-jobs.md#rescuing-a-stuck-job)):
the request is recorded on the job (`rescueRequestedAt`), and the app's leader applies it on its next pass (about 30
seconds), deciding as for any stuck job: retried, discarded when out of attempts, cancelled if a cancel was requested,
or left running while its Worker's timeout holds it. Dev reads the queue without running a node of it, so it can't see
whether there's a leader: the rescue applies once the app's Host runs and leads the queue. A heartbeat or a new attempt
voids the request, and one heard from lately, or past the attempt read, is refused.

The routes are the collector's (`GET /jobs?state=`, `GET /jobs/{id}`, `POST /jobs/{id}/retry`), behind the run's token,
a browser's retry behind the collector's origin and its session's antiforgery header
([the decision](decisions/dev-reads-the-queue-and-retries-a-job.md)). A retry answers 200 with the job as Oxbow left
it, 202 with the running job when a rescue was requested, 409 when no rescue was (the job heard from lately, on a newer
attempt, or no longer running) or a live job holds its unique key, and 404 when it's gone. `?attemptedAt=` names the
attempt a rescue is for, the job's `attemptedAt` exactly as served (URL-encoded, to the microsecond), and makes the
request that rescue alone: a job that finished since is never run again by it. Without it, a job that isn't running is
retried, and a running one's rescue is asked for the attempt running.

## Providers

Each provider is answered as it declares ([in development](providers.md#in-development)): its stand-in by default, else
its vendor's sandbox, a local emulator, the vendor itself (said why), off or dropped. A run changes that without code:

```sh
dotnet levee dev --off acme                     # every acme action fails as the vendor down: the outage drill
dotnet levee dev --real zip_lookup              # the vendor itself, with the development credential its settings give
dotnet levee dev --record zip_lookup            # through to the vendor once per request, each answer kept
dotnet levee dev --scenario acme=rate_limited   # the stand-in [StandIn(typeof(AcmeApi), Scenario = "rate_limited")] names
```

Each flag repeats, one way per provider; a provider no Host the run starts in Development declares, as its build compiled
it (read once the run has built, or from the build there is under `--no-build`), refuses the run. The
choices go to each Host dev runs in Development as `LEVEE_DEV_PROVIDERS`, never to a web, and are refused in a launch
profile; a Host handed them outside Development refuses to start, as does one handed a scenario its provider doesn't
declare.

A provider whose actions are sent under a connection's OAuth grant (Gmail's, Calendar's, Drive's) isn't stood in at all: a
stand-in would answer what the grant's token is sent to, but the token would be refreshed at the vendor first, so the Host
refuses to start ([Grant stood in](reference/run-time-checks.md#grant-stood-in)). Under `dotnet levee dev`, a granted
action goes to its vendor's sandbox (`Dev = DevUses.Sandbox`), a local emulator where the vendor ships one (`DevUses.Local`),
or the vendor itself (`--real <provider>`, or `DevUses.Real` with its reason), with a developer's own consent. What the
product does with what such an action answers is a pipeline test's, on the vendor's wire faked
([Testing](testing.md#what-levee-holds-failed-or-held-by-a-test)), never dev's: offline, dev exercises everything but the
granted call itself ([a stand-in for granted actions](decisions/a-stand-in-for-granted-actions-under-dev.md), open).

`--record` keeps each answer in the checkout's `.levee/recordings`, which git ignores, one file per request, named by a
hash of the request as it was sent, never its record read again (its method, its request target as resolved, no
fragment and its credential left out where it was placed, the headers it sets, its connection, its key, and its body as
written with each value its record marks `[Secret]` blanked): a request answered once is replayed, never sent again, and
two Hosts recording into the checkout send it once. Only an answer the action reads as a record Levee knows is kept, as
the bytes the vendor sent held to that record (what it doesn't name left out, its `[Secret]` and `[Personal]` values,
the whole of one a converter writes, and anything named like a credential replaced; one whose marks the record can't
tell, as an object or a list a converter of the app's reads as it will, isn't kept), and only where the action's own read takes it, before and after; one read by its own read, a
stream, a record holding JSON it doesn't model (`JsonElement`, extension data), an empty body for a record, or one its
replacements leave unreadable (a number named like a token) is passed through for the action to read as sent and not
kept, the log saying why, as is one whose keeping fails anyhow. An answer past the provider's cap fails as it would
unrecorded. No request header is ever kept. A
stand-in's `Vendor.Recorded()` replays what was kept on any later run; nothing kept for the request is refused, saying
to record it. A replayed answer's trace step reads `replayed`: in JSON its disposition stays `captured`, with `replayed:
true` beside it, so a collector before 0.17.1 still reads it, as `captured`.

Under `dotnet levee dev` the stand-ins' state lives in the collector, one copy for every Host of the run: each
provider's chosen scenario and generation, and each test person's stand-in state. Each Host reads it over its own
credential, so a worker Host that listens for nothing, and one `dotnet watch` restarted, see what's current with no change
fanned out to it. A scenario and a person's state are cached for a second. A provider's generation is never cached, and
it keys the provider's kept answers, so a reset is asked of the stand-in again on the next read. A Host handed the
collector never answers from state of its own when the collector fails: the read fails, as a vendor's would. A Host run
in Development without it (a test's) keeps its own. A deployed sandbox keeps the same state in its database
([in a deployed sandbox](providers.md#in-a-deployed-sandbox)).

A dropped provider's sends are logged as `dropped in Development` with what each would have sent: its method, its path
with credentials left out, and the record it carried with its secrets replaced, or `a body, not shown` where the record
isn't the type its action declares, or holds a value of a type that isn't sealed (one a converter writes whole included), or a member its own converter writes, whose
marks its declared type can't vouch for.

## Origins and cookies

Each web is reached at `localhost` by default, as the redirect URIs an identity provider registers for development
name it. `dotnet levee dev --named-origins` reaches each web at its own name instead (`http://site.localhost:<port>`), so
two webs' cookies, or two apps', never pile onto one `localhost`; its https URL stays on `localhost`, the one host the
development certificate names. A web's host forwards no cookie to its Vite, which reads none, so a large sign-in
cookie never makes Vite refuse a module.

## Two checkouts side by side

A second checkout's dev runs beside the first's with no tracked file changed: each Host and web is moved with `--port`,
`https:` for its https, one of each at most, in place of its launch profile's URLs.

```sh
dotnet levee dev --port Api=5444 --port Api=https:5445 --port Site=5102
```

A Host that signs in and pins its `Identity:Issuer` on this machine (`https://localhost:5443/`, which a Host taking third
parties needs as https) is served as that issuer on the port dev gives its scheme (`Identity__Issuer`, said as it's moved),
and each web's `Identity:Authority` is that issuer; dev says what to pass where it serves the issuer's scheme on no port.
An issuer set in code (`o.Issuer`) or a launch profile's wins over dev's: set it where dev can move it, the Host's settings
([the decision](decisions/a-hosts-https-under-dev-and-its-issuer.md)).

## Known limits

Where dev can't prove something it mostly refuses or says unknown rather than guess, and a few cases below it can still
read wrongly; each is development's alone, and no Host deployed as it always is meets it.

- **A job attempt's cause:** an attempt whose call failed and whose worker then failed again, with no code of its own,
  ends with the worker's status and the call's cause.
- **`generate` reads an operation's name from plain source alone:** a contracts file with any line beginning `#`, a type
  declared more than once (partial parts too), or an `[Operation]` whose name isn't one plain literal is refused, naming
  why, a `#` line inside a block comment included; the tool ships no compiler to settle it.
- **`diagram` proves a context's tables from its migrations' builder calls:** one whose migration keeps or replaces its
  `MigrationBuilder`, runs raw `Sql(...)` (Levee's own credential leads, `LeveeSchema.CredentialLeads(...)`, aside),
  hands the builder to a helper, or names or branches a table at run time shows its table count as unknown, the tables
  it can't prove left out, and `diagram diff` reports only that change.
- **`--record` keeps only what it can account for:** an object or a list an app's converter reads as it will isn't
  kept, and a dropped send's body is logged only where every type in its record is sealed and none has a converter of
  its own on a property; otherwise `a body, not shown`.
- **Dev sign-in stands in only for options it can see whole:** a scheme whose effective options the dev provider can't
  answer (built by a factory or monitor that skips post-configuration, an OpenID Connect authorization sent by form
  post or requiring pushed authorization, an audience the client's own tokens would fail: an `AudienceValidator` of the
  app's is asked of one the provider issues the client, for a subject of its own, and where it refuses that, of none)
  refuses the start; name it in `Identity:Dev:Real` to use the real provider.
- **`dotnet levee dev signin` arms for the client dev read:** where the web's client id comes from a source dev doesn't
  compose, or the `DOTNET_ENVIRONMENT` and `ASPNETCORE_ENVIRONMENT` it's handed differ (an empty one too), pass
  `--client`.
- **A model saved by a 0.16 prerelease:** regenerate it; `v: 1` now carries `inventories`.
- **A Composition change needs a restart:** hot reload applies a change to a registration in a Composition file (a
  polled child's `where`) and says so, but a Host reads its sources' options once, as it starts, so it keeps the old one
  until it restarts: stop `dotnet levee dev` and run it again
  ([the decision](decisions/a-registration-changed-under-hot-reload.md)).

## What holds it

A Host handed the collector outside Development refuses to start, and so does one handed only half of it, or a
collector that isn't http on a loopback address. Nothing for an app to register: the Host's unit of work
(`AddLeveePostgres`) turns it on, only where `dotnet levee dev` hands it the collector, so a Host built and deployed as it
always is has none. The collector is the tool's own process, never a Host's. A browser's change through it needs the
collector's own origin and its session's antiforgery header. The UI's page runs only the tool's own scripts and is
framed by nothing; a delivery's HTML is framed only by it, and runs nothing.

A provider declares what it uses in development ([LEVEE205](rules.md#levee205-a-provider-declares-what-it-uses-in-dev)),
drops only where no action answers ([LEVEE206](rules.md#levee206-drop-is-for-a-provider-that-answers-nothing)) and reaches
the real vendor only saying why ([LEVEE207](rules.md#levee207-development-reaching-the-real-vendor-says-why)); a Host
handed a run's provider choices outside Development refuses to start.

A capture names a delivery ([LEVEE208](rules.md#levee208-a-deliverys-capture-names-a-delivery)), and a delivery is a provider
action ([LEVEE209](rules.md#levee209-a-delivery-is-a-provider-action)); a delivery left without a capture, or one sent through
the vendor's SDK, is refused as it's sent in Development, before anything leaves. A webhook's replay is taken only with
the run's mark, made with the credential dev handed that Host, for its path and body, once, and only by a webhook's route: a Host outside
`dotnet levee dev` has nothing that reads it.

The dev provider is composed only where `dotnet levee dev` handed the Host its collector and the Host runs in
Development: a Host deployed as it always is has no dev page, and nothing stands in for a scheme. Its page answers only a
challenge Levee's own authentication service made for that scheme, asking for the scheme's own client and callback on
this origin, reached at `localhost`, a name under it or a loopback address; a choice is taken once, from the page's own
origin, in the browser the challenge began in. A scheme it can't stand in for (neither OAuth 2.0 nor OpenID Connect)
refuses the start, rather than being guessed at. A scheme is stood in by a post-configuration of its options, so
whatever options factory the app registers builds them as it would; one whose options a scheme's handler is handed
don't reach the dev provider alone (a factory or monitor that skips the post-configuration, or a post-configuration of
the app's after `AddLeveeHost` that points them back) refuses the start.

## Your choice

Which actions deliver, and what the inbox shows of each: the action's `[Delivers]` and its capture. A provider whose
deliveries should reach the vendor in Development (a sandbox account, a test number) is let through, its calls passed
through and traced as such: `[Provider("acme_mail", Dev = DevUses.Real, Because = "<why>")]`, or one run's
`dotnet levee dev --real acme_mail`.

Which schemes are the real provider under dev: `Identity:Dev:Real`, in the Host's `appsettings.Development.json`, its
client id and secret then the app's own, as they'd be anywhere. Every other scheme is the dev provider's.

```json
{
  "Identity": { "Dev": { "Real": [ "Google" ] } }
}
```

## Not here

The outbox and a queue's depth, which no route serves yet; choosing who signs in from the UI itself, before the web's
sign-in opens (the arm is a web's client's, not a browser's); and a playground for a subscription's stream
([the decision](decisions/dev-ui-reads-what-the-cli-reads.md)).
