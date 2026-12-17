---
status: built
release: 0.10.0
from: a consumer
---

# An app `SignsIn` operation sent at authorize, given the web and the external login's claims (Admin only for staff, Console only for members)

Built as `o.SignIn.Decides(attempt => new <YourDecision>(...))`: the app's internal, unscoped read answering `SignInAs`
(`Person`, `Staff`, `Guest` or `Refused`), sent by Levee as the system with the subject, the client, how the provider's
sign-in was proved and the external login's scheme and claims. It's asked at `connect/authorize` and a device's approval,
and again for every token issued (the code's exchange, each refresh), so the decision is bound to the client and the sign-in
and rechecked as the session goes on: a refusal or another kind ends the session for good, and a decision that can't answer
refuses nothing for good. Guests are asked too, admitted only as guests. Named `Decides`, since `SignsIn` is already the
operation flag for an app's own credential check (LEVEE045).

**Why:** which web a person may use, as what, is a per-app choice behind a hook, and the provider is the one place every
token passes. Asked at authorize alone, the evidence (the external login's claims, cleared before authorize) and the
decision would be lost by the code's exchange and the refresh, which rebuilt a person from the account.

How it reaches 0.9.1's ways in, since every token Levee issues is held to it:
- **A third-party client a member consents to** (an MCP connector): asked as the member reaches the consent, and again at
  the code's exchange and each refresh, with the member, the client's id and how they signed in, and
  `attempt.ThirdParty` set. `SignInAs.Person` admits it as a member's delegate, holding no more than their memberships;
  since 0.18.0, where the Host takes staff's connections, `SignInAs.Staff` under the platform's grant admits it as a staff
  delegate ([staff through any MCP client](staff-through-any-mcp-client.md)). Any other answer, or a kind other than the
  one it was issued as, at a refresh revokes the consent for good, its tokens with it, as a person's session ends; a
  decision that can't answer refuses nothing for good.
- **A native app's guest grant:** asked as a guest's attempt for the native client before anything is counted or made,
  and again at each refresh; a refusal starts no guest.
- **A native guest's proof into the browser:** asked nothing itself, since it issues no token; the browser signed in as
  that guest only to be promoted, and the token that sign-in issued was asked as any person's is. Gone since 0.15.0 with the
  proof ([a guest moved only by its web's sign-in](a-guest-moved-only-by-its-webs-sign-in.md)).

Not taken: asking the member's `Decides` as if the connector were one of the app's own webs (`attempt.Client` alone): a
client id fetched from a metadata document or registered dynamically isn't one the app can list ahead, so the attempt says
it's a third party's.
