---
bump: minor
---

## Upgrading
- **A Host or test that takes third-party clients and maps its tokens by its `[SignedIn]` records, with none a delegate's
  and its mapping (the generated one, or one that can return no delegate) unable to make one, fails to build
  ([LEVEE180](docs/rules.md#levee180-third-party-clients-act-as-a-record-the-app-marks))**, where its start refused it.
  A Host that makes its delegates in a mapping of its own now starts.
- **LEVEE178 refuses more:** a mapping that can return no guest (a fixture's anonymous-only delegate,
  `LeveeSignIn.Principal(user) as Member`), a fixture's mapping read and never handed on, and `Guests(...)` called in a
  Composition's or TestSupport's setup that the Host or test calls.

## Levee.Analyzers
- **LEVEE178 judged by what a mapping can return:** a delegate returning only what no guest's could be is judged as the
  generated mapping where it's installed or reaches it; a user-defined conversion, a cast or pattern to a guest's record,
  or a mapping handed on from a Composition or fixture is left alone; a Composition's or TestSupport's member that
  declares guests is published, and the Host calling it is judged.
- **LEVEE180: third-party clients act as a record the app marks**, judged as LEVEE178 judges guests.

## Levee.Identity
- **The start no longer refuses third-party clients for a missing `[SignedIn(Caller.Delegate)]` record:** it can't see the
  mapping; the build (LEVEE180) holds it.
