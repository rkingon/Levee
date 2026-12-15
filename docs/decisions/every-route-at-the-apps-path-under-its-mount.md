---
status: built
release: 0.15.0
from: the maintainer
---

# Every route a Host maps at a path the app chooses, under whatever it's mounted at

Built: every path Levee maps in a Host is the app's to move, its default kept unless it does, and refused as the Host
composes when it isn't a route of its own or would answer another's requests, the message naming the override. The
Host's operations and probes are `o.Paths.Operations`, `Live` and `Ready` where it composes its operations (`/ops`,
`/health/live`, `/health/ready`); `MapLeveeOperations` and `MapLeveeHealth` read them and take no path of their own.
Levee.Identity's are `o.Paths` on `AddLeveeIdentity`: each endpoint (OpenIddict's `/connect/*` by default, Levee's guest
and web-session endpoints beside them, the signing keys), the sign-in pages under `o.Paths.Account`
(`/Identity/Account`) or one at a time (`o.Paths.Pages.Login`), and a tenant's schemes' callbacks (`/signin-external`).
The discovery documents stay where their specifications put them. A webhook's route, a public API's prefix and an MCP
server's path were, and stay, the app's own argument. An endpoint of the app's own mapped at the very path one of
Levee's answers (its route a literal path, a group's prefix in it, on a method both take or on every method; or at
a path OpenIddict or a callback answers before routing, or beneath the assets' prefix) refuses the Host's start, naming the
setting that moves Levee's. Only that is checked, by comparing paths, never by guessing what routing would choose: a route
of the app's with a parameter, a constraint or a catch-all, or one held to a host, is left to routing and starts. Two of
Levee's paths that meet are refused with the Fix on the one the app moved from its default.

A Host or a web mounted under a path of a site, by a proxy that takes the mount off and names it (`X-Forwarded-Prefix`,
with ASP.NET Core's forwarded headers) or one that leaves it in for the app's own `UsePathBase`, writes every URL beneath
its mount: redirects, cookie paths, form actions, a web's fragment, stream and asset URLs and the refresh a write asks
for, the provider's discovery and issuer, a resource's metadata, and the fallback of a return address that would leave
it. A web's built assets answer beneath the mount either way, as routing finds them and before any sign-in or middleware
of the app's ([amended](a-webs-assets-ahead-of-its-routes.md)), at `o.Paths.Assets` (`/dist`; Vite's in Development at
`o.Paths.DevelopmentAssets`, `/_vite`). A return address is held to the mount as the proxy forwarded it, by case, and
goes on written from what it decodes to. A web finds the provider's own endpoints in its discovery; a client sends beneath
its base address, path and all, a 0.14 prefix written without its leading `/` read the same; a device asks the provider's
discovery and sends nothing to another issuer's, over a transport of its own (a proxy its only setting), so no handler of
the caller's can follow a redirect with its refresh token. With `o.Issuer` set, the provider answers RFC 8414's and RFC 9728's documents at the site's root as a
proxy forwards them, and names a resource's metadata there. A test mounts the provider and a web under `/auth` and `/app`
of one site and signs in through them by a code and a password, merges a guest's work, refreshes, calls an operation,
signs out and asks the probes, no URL, cookie or redirect leaving its mount; and a web's built assets load beneath its
mount behind either proxy.

Not built: Development under a mount; each app runs at the root of its own address.

**Why:** a product decides its own URLs, and where it's deployed: an app sharing a domain with others, behind one
ingress, mounts each under a path. A path Levee fixed collided with the app's, and a URL written from the root sent the
browser out of the app.
