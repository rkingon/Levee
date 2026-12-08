---
bump: patch
---

## Levee.Http
- **Whether an attempt may go on the wire is decided once, directly before the transport,** from what the call holds:
  past any handler of the provider's or wrapper of its primary handler, a request leaves only within its attempt and its
  call, before its total timeout, its attempt's and its job's deadline on the provider's clock (a timer that hasn't fired
  yet no longer lets it through), uncancelled by its caller whatever token a handler forwards, and never once its
  streamed answer's first bytes arrived, which is now told there, so a wrapper of the primary can't send an opened stream
  again. A handler that sends after its attempt or call returned, hands a call to Levee's retries twice, or sends
  synchronously is refused before anything leaves; a refusal of the credential is sent again only where the vendor
  answered it at the wire ([guide](docs/providers.md#what-an-attempt-is)).
- **An SDK's request is held to its action:** sent under the action's cancellation and ended with it whatever token the
  SDK passes, refused once its call's total timeout has run, and its answer handed back keeps the request it made
  (`RequestMessage`) ([guide](docs/providers.md#a-vendor-reached-by-its-sdk)).
