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
code lands in the inbox. A delivery made while one of those operations runs is code-bearing: listed without its subject or
bodies, which only `--code --to` shows, newest first. One the app sends from elsewhere (its own magic link) says so,
`CodeBearing = true`. An HTML body is listed as text, never rendered here.

A send in Development with no collector (the Host run without `dotnet levee dev`) is still captured, and only logged. A
delivery declared with no capture, one made through the vendor's SDK, or one whose capture can't read the body sent is
refused before anything is claimed, recorded or sent, never passed to the vendor. Each provider call, captured or let
through, is a step of its call's trace.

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
proves it holds the run's token, and the route takes a replay only from it; the webhook must be mapped on the app
(`app.MapLeveeWebhook<...>`), not only in a route group.

## Diagram

To be written.

## UI

`dotnet levee dev ui` opens the collector in a browser at its own origin, `<checkout>.collector.localhost`, which
browsers resolve to this machine: its one session cookie never sits beside the app's, nor another checkout's. The URL it
opens is good once, for a minute. The rest is To be written.

## Sign in

To be written.

## Jobs

To be written.

## Origins and cookies

Each web is reached at `localhost` by default, as the redirect URIs an identity provider registers for development
name it. `dotnet levee dev --named-origins` reaches each web at its own name instead (`http://site.localhost:<port>`), so
two webs' cookies, or two apps', never pile onto one `localhost`; its https URL stays on `localhost`, the one host the
development certificate names. A web's host forwards no cookie to its Vite, which reads none, so a large sign-in
cookie never makes Vite refuse a module.

## What holds it

A Host handed the collector outside Development refuses to start, and so does one handed only half of it, or a
collector that isn't http on a loopback address. Nothing for an app to register: the Host's unit of work
(`AddLeveePostgres`) turns it on, only where `dotnet levee dev` hands it the collector, so a Host built and deployed as it
always is has none. The collector is the tool's own process, never a Host's. A browser's change through it needs the
collector's own origin and its session's antiforgery header.

A capture names a delivery ([LEVEE208](rules.md#levee208-a-deliverys-capture-names-a-delivery)), and a delivery is a provider
action ([LEVEE209](rules.md#levee209-a-delivery-is-a-provider-action)); a delivery left without a capture, or one sent through
the vendor's SDK, is refused as it's sent in Development, before anything leaves. A webhook's replay is taken only with
the run's mark, made with its token for that Host, path and body, once, and only by a webhook's route: a Host outside
`dotnet levee dev` has nothing that reads it.

## Your choice

Which actions deliver, and what the inbox shows of each: the action's `[Delivers]` and its capture. A provider whose
deliveries should reach the vendor in Development (a sandbox account, a test number) is let through, its calls passed
through and traced as such: `[Provider("acme_mail", Dev = DevUses.Real, Because = "<why>")]`, or one run's
`dotnet levee dev --real acme_mail`.

## Not here

None yet.
