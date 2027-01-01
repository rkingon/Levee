---
bump: minor
---

## Upgrading
- **Sign-in's store has a migration** (`20261231000000_VendorCodes`): run the Tool before the Hosts, as on any release. An
  app that turns a channel to its vendor's codes does so once every Host runs this release; a code sent before the switch,
  either way, signs no one in, and its person asks for another.

## Levee.Identity
- **Sign-in codes a vendor makes and checks** (Twilio Verify, or a service of the app's own):
  `o.SignIn.SmsCodes(ask => new <YourSend>(...), tried => new <YourCheck>(...))`, and `EmailCodes` the same. The first
  operation answers the vendor's reference, the second a `SignInCodeVerdict`; the caps, tries, lockout and uniform
  answers stay Levee's ([A code its vendor makes and checks](docs/sign-in.md#a-code-its-vendor-makes-and-checks)).
- **`CodeState.SixDigits`:** whether a Code page's input may ask for six digits; a vendor's code has a form of its own.
- **A code-delivery operation that's `[Cached]` refuses the Host's start:** a kept answer would be a code never sent.
- A first-party check's `invalid_code` says "The code wasn't confirmed.", and Levee.Web's `sign_in.code_wrong` "That code
  wasn't confirmed: check it, or send a new one."
