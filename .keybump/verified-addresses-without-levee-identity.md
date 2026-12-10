---
bump: minor
---

## Levee
- **`services.AddLeveeVerifiedAddresses<YourPerson>(p => [p.VerifiedEmail])`:** an app on another provider matches
  invitations against the addresses its Host's delegate put on the caller's record, read from the caller rather than the
  request, so a send through the dispatcher matches as a request does. `VerifiedAddressRequest.Principal` is the caller
  Levee asks for.

## Levee.Testing
- **`services.AddLeveeVerifiedAddressBook()`:** a pipeline test's verified addresses, `book.Verify(subject, address)`, in
  place of the provider's.

## Docs
- **[Security](docs/security.md#verified-addresses):** verified addresses read from the caller on another provider, and
  [Testing](docs/testing.md#through-the-dispatcher-as-a-principal) the book a test of an acceptance gives them with.
