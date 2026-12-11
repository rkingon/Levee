---
bump: patch
---

## Upgrading
- **A bearer token goes in the `Authorization` header:** a client of a Host on Levee.Identity that sent its access token as
  a form field or in the query (`access_token=`), which Levee never documented, sends it as `Authorization: Bearer`; it's
  otherwise unauthenticated.

## Levee.Identity
- **A connector asking `openid` and `profile` connects:** they're never access words, so one asking only those is asked
  for the resource's every word, as one asking none is; `openid` granted gives it an ID token naming the member by `sub`
  alone, with `auth_time`, its `sid` the consent's, so it signs no browser out unasked; `profile` adds nothing. A client already registered or kept from its
  metadata document asks for them as it is ([why](docs/decisions/a-connector-asking-openid-and-profile.md)).
- **A bearer token is read from the `Authorization` header alone:** never from a form body or the address, so a vendor's
  form-encoded callback keeps the bytes its signature is over; a token sent in a form or the address authenticates no
  one ([why](docs/decisions/a-bearer-token-read-from-its-header-alone.md)).
- **An error at `connect/authorize` or `connect/endsession` that can't go back to its client is a page to a browser:** the
  error, its description and the trace id on the sign-in layout, with OpenIddict's status, where it was bare text
  ([why](docs/decisions/a-provider-error-with-no-client-to-return-to.md)).
- **A sign-out that names nowhere to return lands on the provider's signed-out page** (`/Identity/Account/SignedOut`),
  where it landed on `/`, a 404 on a Host; its confirmation page is reached under the Host's path base
  ([why](docs/decisions/signing-out-with-nowhere-to-return.md)).

## Levee.Web
- **A sign-in that doesn't finish at `/signin-oidc` is a page to start again from:** the provider's refusal, or a
  callback without its state, is a page of the web's with a link back to where it began (a guest's as a guest's) and the
  trace id, 400, or 502 where the provider was out of reach or failed, where it was a 500 ([why](docs/decisions/a-provider-error-at-a-webs-callback.md)).
