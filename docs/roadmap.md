# Roadmap

What's planned for the next releases; each item becomes a decision in `docs/decisions/` once it ships. A release's
section leaves once it ships: what shipped is in [the changelog](../CHANGELOG.md), its earlier releases in
[docs/changelog](https://github.com/rkingon/Levee/tree/main/docs/changelog), and the decisions.

## 0.11.0

What an app that drives long-running work outside the platform still writes by hand: a run it stops, a run that takes
minutes, a credential that run needs, an answer it streams, and the vendors it reaches by SDK, by socket and by a user's
consent.

### Jobs

- **A running job cancelled by a write.** A write that makes a running job pointless (a newer request superseding it, an
  undo, a stop) cancels it in its own transaction, on whichever node runs it. Oxbow's client is no app code's
  (LEVEE018), so today an app polls for it from the job. `IJobs.CancelAsync`, held to the canceller's scope and
  committed with its write ([its decision](decisions/a-running-job-cancelled-by-a-write.md)).
- **A step that runs for minutes.** A process that drives work outside the platform (a CLI, a build, a model's loop)
  calls it from a step, through a port, outside any transaction: cancellable, alive by `ProcessContext.HeartbeatAsync`,
  rescued from a dead node. The only shape that compiles today is an `External` operation that holds its transaction
  open for the whole run ([its decision](decisions/a-step-that-runs-for-minutes.md)).

### Vendor calls

- **A credential handed to what isn't HTTP.** A sealed credential opened into an adapter marked for it (a process's
  environment, a socket's handshake, a machine's grant), from an `External` operation or a step that runs for minutes,
  told to `ICredentialOpenings`, never answered to the app's code. Today such an app writes a reader that opens any
  connection for anything ([its decision](decisions/a-credential-handed-to-what-isnt-http.md)).
- **A vendor's answer streamed.** A provider action whose answer is read as it arrives (server-sent events, a model's
  tokens), held to an idle timeout and a byte cap instead of the call's total timeout and `MaxAnswerBytes`
  ([its decision](decisions/a-vendors-answer-streamed.md)).
- **A vendor's SDK on a provider's pipeline.** The provider's pipeline handed to an SDK as its transport, so a vendor
  reached only by its SDK has the provider client's timeouts, retries, failures and logs
  ([its decision](decisions/a-vendors-sdk-on-a-providers-pipeline.md)).
- **A vendor's connection held open.** A socket a vendor pushes over, held by a job per connection for a bounded time,
  started again by a supervisor, its envelopes into the inbox with their acceptance fenced, so a superseded holder's is
  refused and never acknowledged ([its decision](decisions/a-vendors-held-connection.md)).
- **OAuth's authorization-code and refresh-token grants.** A user's consent exchanged and its grant kept and refreshed
  between nodes, to what [the first build's reviews](decisions/oauth-authorization-code-and-refresh-token-grants.md)
  found it must hold ([its decision](decisions/a-users-consent-exchanged-and-its-grant-kept.md)).
