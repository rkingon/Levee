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

## The collector

`dotnet levee dev` runs one collector per checkout, on 127.0.0.1 at a port the system picks, with a token new each run.
It hands each Host it runs in Development the collector's URL and the token (`LEVEE_DEV_COLLECTOR`, `LEVEE_DEV_TOKEN`),
and removes both from every other process it starts. A Host given them sends a record of each call and each captured
delivery, without waiting: a record the queue has no room for, or the collector never takes, is dropped. The collector
keeps the last 1000 of each, and every route it serves takes the run's token, reads included.

```sh
dotnet levee dev              # the Hosts, the webs, the database and the collector
dotnet levee dev trace        # what the Hosts did, newest first
dotnet levee dev inbox        # what they'd have sent
dotnet levee dev ui           # the collector in a browser
```

A second `dotnet levee dev` in the same checkout (one Host in another terminal) joins the collector the first runs, and
its Hosts' records go there until the first stops. The CLI finds it through `.levee/dev-collector.json`, which only
its user can read.

## Trace

To be written.

## Inbox

To be written.

## Diagram

To be written.

## UI

`dotnet levee dev ui` opens the collector in a browser at its own origin, `<checkout>.collector.localhost`, which
browsers resolve to this machine: its one session cookie never sits beside the app's, nor another checkout's. The URL it
opens is good once, for a minute. The rest is To be written.

## Sign in

Under `dotnet levee dev`, a Host that signs people in (`AddLeveeIdentity`, its external logins declared) stands Levee's
dev provider in for every external scheme: those added at start (`.AddGoogle()`, `.AddMicrosoftAccount()`,
`.AddOpenIdConnect(...)`, any OAuth 2.0 handler) and every one the app supplies (a tenant's single sign-on). "Sign in with
Google" goes to a page of the Host's own, `/_levee/dev/sign-in`, where you type who signs in (an email, a subject, a name,
claims such as `hd=acme.com`) or pick one you used lately, and comes back through Google's own handler and its real
callback, so everything after runs as it would: provisioning, `EmailVouchedBy`, `RoutesAddresses`, a tenant's routing and
its issuer's binding, a guest's merge, the app's `Decides` and admission. No client id, no secret, no redirect URI
registered anywhere, and the port is whatever dev chose: the provider is the Host's own process, and its handlers reach it
through no network.

```sh
dotnet levee dev signin site --as ada@example.com              # the next sign-in, any scheme
dotnet levee dev signin site --as 00u-kim --scheme acme-sso     # with that scheme alone
dotnet levee dev signin site --as kim@acme.com --tenant acme    # with any scheme of acme's
```

`dotnet levee dev signin` arms the collector with who the next sign-in is, then opens the web's sign-in: choose the
scheme there and you're signed in as that identity without the dev page. An email signs in with the email lower-cased as
its subject; anything else is a subject alone. It's good once, for two minutes, held to the web's client (`--client`, or
the `Identity:ClientId` its appsettings name) and to `--scheme` or `--tenant` where given; adding a login to an account
never takes it. A browser signed in already goes straight back as whoever it is: sign out first.

## Jobs

To be written.

## Origins and cookies

Each web is reached at `localhost` by default, as the redirect URIs an identity provider registers for development
name it. `dotnet levee dev --named-origins` reaches each web at its own name instead (`http://site.localhost:<port>`), so
two webs' cookies, or two apps', never pile onto one `localhost`; its https URL stays on `localhost`, the one host the
development certificate names. A web's host forwards no cookie to its Vite, which reads none, so a large sign-in
cookie never makes Vite refuse a module.

## What holds it

The dev provider is composed only where `dotnet levee dev` handed the Host its collector and the Host runs in
Development: a Host deployed as it always is has no dev page, and nothing stands in for a scheme. Its page answers only a
challenge Levee's own authentication service made for that scheme, asking for the scheme's own client and callback on
this origin, reached at `localhost`, a name under it or a loopback address; a choice is taken once, from the page's own
origin, in the browser the challenge began in. A scheme it can't stand in for (neither OAuth 2.0 nor OpenID Connect)
refuses the start, rather than being guessed at.

A Host handed the collector outside Development refuses to start, and so does one handed only half of it, or a
collector that isn't http on a loopback address. Nothing for an app to register: the Host's unit of work
(`AddLeveePostgres`) turns it on, only where `dotnet levee dev` hands it the collector, so a Host built and deployed as it
always is has none. The collector is the tool's own process, never a Host's. A browser's change through it needs the
collector's own origin and its session's antiforgery header.

## Your choice

Which schemes are the real provider under dev: `Identity:Dev:Real`, in the Host's `appsettings.Development.json`, its
client id and secret then the app's own, as they'd be anywhere. Every other scheme is the dev provider's.

```json
{
  "Identity": { "Dev": { "Real": [ "Google" ] } }
}
```

The rest is To be written.

## Not here

None yet.
