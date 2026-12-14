---
bump: patch
---

## Levee.Web
- **A post fragment that starts its visitor's guest writes under its form's key:** an `HxForm`'s post whose component
  calls `SignInAsGuestAsync` and then `LeveeClient.SendAsync` sends that write under the form's key, so the form sent again
  after its answer was lost is the same guest writing once, where each submission had gone under a fresh key. The posted key
  is installed whoever is signed in as the component starts.
- **A sign-out's refresh token is revoked however its request goes:** it's kept with the end that cleared it until the
  provider acknowledges its revocation, asked under a bound of its own (10 seconds), never the request's, so a browser that
  disconnects as its sign-out lands, or a store's answer lost after it kept the end, no longer leaves the token unrevoked;
  one the provider couldn't take is asked again, beside the request, as the browser comes back, carried to whichever
  credential it goes on with, for as long as the store keeps that credential's record (a day past its session's end). Only
  the endpoint's own 200 forgets it: a revocation endpoint the discovery document names but the web may not send its
  credentials to (http outside Development), or one answering from a page it redirected to, keeps it, and a first
  discovery the provider is slow to answer holds the sign-out no longer than the revocation's bound.

## Levee.Client
- **A send as no one takes no form key:** `SendAsync` asks whether the call goes as no one before it takes a post's form
  key, so a write sent anonymously before the post starts its guest neither numbers that key nor is refused for a key that
  isn't one; the guest's write after it goes under the key itself.

## Levee.Identity
- **A Host whose identity pool holds one connection is refused at start,** however its size was set (a data source
  registered in the default's place, a builder's `MaxPoolSize`, no ceiling): a web's refresh holds one connection in its
  session's turn while its checks take another, so every refresh waited out Npgsql's timeout and failed. Fix: a Maximum Pool
  Size of 2 or more.

## Docs
- **The Examples' Tool registers its web for guests** (`WebClientAsync(..., guests: true, ct)`), so the funnel's own form
  starts a guest against the registration the Tool installs; a test drives that form, sent again after its answer was lost,
  to one note in the guest's partition.
