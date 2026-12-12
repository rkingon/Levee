---
bump: patch
---

## Levee.Analyzers
- **[LEVEE178](docs/rules.md#levee178-guests-sign-in-as-a-record-the-app-marks): guests declared where the app's records
  mark none for them are refused at build.** A Host (or a test composing one) calling `o.SignIn.Guests(...)` whose
  `[SignedIn]` records, its own or its Composition's, hold no `[SignedIn(Caller.Guest)]` built and started, and every call
  a guest made was 401. So is one whose guest's record (an `IGuestPrincipal`) is unmarked, named in the message, while
  every mapping the Host writes is the generated `LeveeSignIn.Principal`. Only an app already broken that way is refused:
  one that makes its guests' principal itself, maps by a mapping of its own, or marks no record at all, isn't judged. See
  [the decision](docs/decisions/guests-declared-with-no-record-to-sign-in-as.md).
