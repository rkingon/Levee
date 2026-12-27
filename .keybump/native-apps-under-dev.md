---
bump: minor
---

## Levee.Identity.Host
- **The dev sign-in page reaches a native app's redirect:** under `dotnet levee dev`, the dev provider's page lets its form
  lead to a `NativeClientAsync` client's registered redirect (its private-use scheme, or its claimed link's origin), as it
  does to a web's callback, so a native app's sign-in through the page ends back in the app.
- **A phone signs in under `dotnet levee dev`:** a Host served at a tunnel's public URL (`--public-url`) has its dev
  provider answer there too, and every sign-in, at localhost as well, only by this machine's approval of the code its page
  shows (`dotnet levee dev signin --challenge`), the page going on by itself once it's approved. The Host's lines say each waiting sign-in's code. The Host refuses to start where its issuer isn't that URL, and
  fetches no third party's document from this machine while it's served.

## Levee.Http
- **A consent provider whose client is missing starts in Development:** an `AddLeveeAuthorizationCode` provider whose
  client id or secret is unset logs why as the Host starts and refuses every consent with it, its addresses still held;
  anywhere else the start is refused as before. `AuthorizationCodeClient` takes the id and secret as `string?`.

## Levee.Cli
- **`--port Name=https:NNNN`:** dev gives a project its https port, and a Host's issuer pinned on this machine follows the
  port dev serves its scheme at, each web's authority with it, so two checkouts run side by side with no tracked file
  changed.
- **`dotnet levee dev --public-url https://<tunnel>/`** serves the Host that signs in at a tunnel's URL for a phone, its
  issuer and every web's authority this run; **`dotnet levee dev signin --challenge <code> --as <who>`** approves the one
  sign-in whose page shows that code, with no web running.

## Docs
- **A native app in development:** the simulator, an emulator and a device, each with how it reaches and trusts the Host.
