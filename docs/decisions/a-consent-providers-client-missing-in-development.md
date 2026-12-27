---
status: built
release: 0.26.0
from: a consumer
---

# A consent provider whose client is missing, in Development

Built: in Development alone, an `AddLeveeAuthorizationCode` provider whose client id or secret is missing from its settings
doesn't refuse the start: its addresses are still held as every client's are (an https token endpoint written as given, an
authorization endpoint Levee writes onto, its callback a path of its own), the start logs why, and every consent begun or
finished, and every grant refreshed, is refused with the message the start would have given, nothing spent or sent. Anywhere
else the start is refused as before. A record whose credentials a developer may lack declares them `string?`, which
`AuthorizationCodeClient` takes ([Connections](../connections.md#a-users-consent)).

**Why:** a Host connecting to a vendor a developer has no client registration for refused to start in Development, though
the app meant to start there and refuse only connecting: the client was made as the Host started, and its missing id refused
every environment's start alike.

Not taken:
- **The dev provider standing in for the consent:** a granted send is more than its answer, so it isn't stood in
  ([still open](a-stand-in-for-granted-actions-under-dev.md)).
- **Anything else missing or wrong in Development** (a token endpoint, a relative redirect, an app's factory that throws):
  each still refuses the start, since nothing about it is the vendor's registration.
