# Changelog

## 0.35.1 (2027-01-01)

A fix and a shape. A connected platform's fault partway through a subscription is transient, as it is on a call, where it had been an unexpected response never worth another try. And an app people sign in to with no organizations has its conventional shape: each person a tenant of one, keyed by their subject, which the access policy grants to them alone.

### Levee.Http
- **A connected platform's own fault partway through a subscription is `provider.unavailable`,** transient, and its rate limit
  `provider.rate_limited`, as either is on a call. Each reached the adapter as the platform's own code, which `MapRefusals`
  made `provider.unexpected_response`, never worth another try.

### Docs
- **An app people sign in to with no organizations** has its shape in the guide and the brief: each person a tenant of one,
  keyed by their subject, which the access policy grants to them alone
  ([An account of each person's own](https://github.com/rkingon/Levee/blob/main/docs/security.md#an-account-of-each-persons-own)).

## 0.35.0 (2027-01-01)

Sign-in codes a vendor makes and checks. An app hands its email or text codes to a verification service such as Twilio Verify, or to one of its own, through two operations: one has the code sent, the other asks whether what a person typed is right. The caps, the tries, lockout and single use stay Levee's.

**Upgrading:**

- **Sign-in's store has a migration** (`20261231000000_VendorCodes`): run the Tool before the Hosts, as on any release. An
  app that turns a channel to its vendor's codes does so once every Host runs this release; a code sent before the switch,
  either way, signs no one in, and its person asks for another.

### Levee.Identity
- **Sign-in codes a vendor makes and checks** (Twilio Verify, or a service of the app's own):
  `o.SignIn.SmsCodes(ask => new <YourSend>(...), tried => new <YourCheck>(...))`, and `EmailCodes` the same. The first
  operation answers the vendor's reference, the second a `SignInCodeVerdict`; the caps, tries, lockout and uniform
  answers stay Levee's ([A code its vendor makes and checks](https://github.com/rkingon/Levee/blob/main/docs/sign-in.md#a-code-its-vendor-makes-and-checks)).
- **`CodeState.SixDigits`:** whether a Code page's input may ask for six digits; a vendor's code has a form of its own.
- **A code-delivery operation that's `[Cached]` refuses the Host's start:** a kept answer would be a code never sent.
- A first-party check's `invalid_code` says "The code wasn't confirmed.", and Levee.Web's `sign_in.code_wrong` "That code
  wasn't confirmed: check it, or send a new one."
