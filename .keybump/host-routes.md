---
bump: major
---

## Upgrading
- **`MapLeveeOperations` and `MapLeveeHealth` take no path:** a Host that passed one sets it where it composes its
  operations, `AddLeveeOperations(configuration, o => o.Paths.Operations = "/<your-path>")`; `MapLeveeHealth("/x")`, which
  mapped `/x/live` and `/x/ready`, is `o.Paths.Live = "/x/live"; o.Paths.Ready = "/x/ready"`. A Host that passed none
  answers where it did.
- **A web finds Levee.Identity's guest and session endpoints in its discovery**, so a web and its provider are upgraded
  together; a provider that names none keeps no sessions for the web, as one from before 0.15.
- **`LeveeClient` sends beneath its `BaseAddress`, path and all:** a client whose base address has a path
  (`https://example.com/api`) reached `/ops` at the site's root before and reaches `/api/ops` now.
- **`LeveeDeviceSignIn` takes the provider's address, not an `HttpClient`:** `new LeveeDeviceSignIn(new Uri("https://<your-host>/"),
  "<your-device-client>")`, disposed once done; its transport is its own, never a handler of the caller's, and a device
  behind a proxy names it, the third argument (`IWebProxy`). It asks the provider's discovery for its endpoints there, sends nothing to a document naming another
  issuer or to an endpoint outside the provider's mount, and follows no redirect: a refresh token goes to the provider alone.
- **A third-party resource's metadata is named at the site's root** (RFC 9728), `/.well-known/oauth-protected-resource`
  then the resource's whole path; for a provider at its site's root, as before.

## Levee
- **`LeveeOptions.Paths`** (`LeveePaths`): where a Host answers its operations (`/ops`) and its probes (`/health/live`,
  `/health/ready`), each the app's to move.

## Levee.AspNetCore
- **`MapLeveeOperations` and `MapLeveeHealth` read `o.Paths`,** each refused as it maps when it isn't a path of the Host's
  own or would answer another's requests, the message naming the override.

## Levee.Identity
- **`LeveeIdentityOptions.Paths`** (`LeveeIdentityPaths`): each endpoint (OpenIddict's `/connect/*` by default), the
  sign-in pages (`Account`, `/Identity/Account`, and `Pages` one at a time), the signing keys and a tenant's schemes'
  callbacks, each the app's to move, refused as the Host composes when it isn't one of its own or meets another's,
  the Host's operations and probes among them.
- **Mounted under a path by a proxy**, every URL the provider writes is beneath it: its discovery, its issuer, a
  resource's metadata, its redirects and cookies; a return address outside the mount goes to the mount's root. An issuer
  may name a path (`https://example.com/auth`) with third-party clients, and RFC 8414's and RFC 9728's documents are
  answered at the site's root as a proxy forwards them.
- **Discovery names Levee's own endpoints** (`levee_guest_merge_endpoint`, `levee_guest_end_endpoint`,
  `levee_web_session_endpoint`, `levee_web_session_write_endpoint`).

## Levee.Client
- **`LeveeClient` sends beneath its base address's path, and `LeveeDeviceSignIn` finds its endpoints by discovery,** so a
  platform mounted under a path, its endpoints moved, is reached as it's addressed.

## Levee.Web
- **Under a mount, every URL a web writes is beneath it:** a region's, a form's and a button's fragment, a live page's
  stream, a write's refresh, a picture's and a page's built assets; a build's stylesheets and chunks load beside it. A
  mount left in the path for the app's own `UsePathBase` serves the build there too, before any page or middleware.
- **The provider's guest and session endpoints are read from its discovery,** wherever it put them.

## Docs
- **Deploying: behind a proxy, in a sub-folder** — the forwarded headers, the paths, the documents a proxy forwards.
