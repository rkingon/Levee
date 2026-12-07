---
bump: minor
---

## Upgrading
- **A sealed credential on an entity that gains a `TenantEndpoint` no longer opens:** every sealed credential on a row with an endpoint is held to its origin, and one sealed before the row had an endpoint wasn't. Its send answers `provider.credential_unreadable`; have the tenant supply it again, which seals it held to the endpoint. A vendor's key the tenant brings belongs on a connection of its own, with no endpoint.

## Levee
- **`TenantEndpoint`:** where a tenant has the platform send, a value on the app's connection aggregate; `TenantEndpoint.Of(url)` judges its syntax (https, no user info or fragment, no private IP literal), `provider.endpoint_refused` otherwise. Its origin is kept in the clear, its path and query sealed on its row ([guide](docs/connections.md#a-tenants-endpoint)).
- **`provider.endpoint_refused` and `provider.destination_refused`:** a URL that can't be a tenant's endpoint, and an endpoint that resolved, as it connected, to an address a tenant may not reach.

## Levee.EntityFrameworkCore
- **A `TenantEndpoint` column:** `text`, its origin and its sealed path, mapped by `AddLeveeConventions()`; every sealed credential on its row is sealed held to its origin, so a changed endpoint, by the app or by hand, leaves them unopenable. An entity keeps one endpoint at most.

## Levee.Http
- **`AddLeveeEndpointProvider<TClient>(options, localhost)`:** a typed client that sends only to tenants' endpoints (`ProviderRequest.Post(endpoint, body)`, `Get`, `Put`, `Patch`, `Delete`), each connection made to an address judged as it's made (no loopback, private, link-local, CGNAT, metadata, multicast, reserved, or IPv6 form of IPv4), through Levee's own transport: no redirect, proxy, cookie, client certificate, HTTP/3, handler of the app's or default header. `localhost: true` is Development's alone, refused at start anywhere else. Its actions aren't billed (`Billed = true` is refused as it's registered): a tenant's endpoint isn't a vendor the platform pays.
- **`ProviderCredential.Signed(slots, s => s.Secret)`:** a send signed as Standard Webhooks sign one, under every live slot of a rotation, per attempt at the wire; a write's `webhook-id` is its `Acts.ByKey` key, a read's minted for the call.

## Levee.Testing
- **`AddLeveeEndpointResolver().Resolves(host, addresses)`:** what a tenant's endpoint's host resolves to in a test, beside the faked wire, which judges each send's destination as production's connection would.
- **`VendorSend.SignedWith(secret)`:** whether a send was signed under a Standard Webhooks secret.
