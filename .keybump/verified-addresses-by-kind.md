---
bump: major
---

## Upgrading
- **`IVerifiedAddresses.OfAsync` answers `VerifiedAddress`es, each saying how it's held:** an app that implements it
  itself answers `new VerifiedAddress(address, AddressVerification.Vouched)` for another provider's word, `Confirmed` for
  an address its own account confirmed. `AddLeveeVerifiedAddresses` and the test book change nothing for their callers
  ([Security](docs/security.md#verified-addresses)).
- **A Host that replaces Identity's `ILookupNormalizer` doesn't start:** take its registration out. Sign-in, the Tool and
  the confirmed-address index compare an email by Identity's own normalized form, and a Host normalizing otherwise would
  find, claim and hold an address apart from the Tool ([Sign-in](docs/sign-in.md#a-persona-the-tool-makes)).
- **Seed with `LeveeIdentitySetup.PersonAsync` once every Host runs this release:** an earlier Host decides a guest's
  promotion without the address's claim the Tool's call waits on ([Sign-in](docs/sign-in.md#a-persona-the-tool-makes)).

## Levee
- **`ICallerAddresses.MineAsync`:** the verified addresses of the person sending the operation, each a `VerifiedAddress`
  in the form sign-in keeps it, its `Kind` (`Email`, `Phone`) and how it's held (`Confirmed` on the account, or `Vouched`
  by a provider the app trusts), the same on Levee.Identity, another provider and in tests; refused to a caller that isn't a
  person, and in a `[Cached]` read or anything its handler or admissions send, a stream's admissions send as it opens
  one, or a stream's handler sends as it reads one
  ([Security](docs/security.md#a-callers-own-addresses)).
- **`IAddressHolders.HolderAsync`:** the subject holding an address confirmed, for the platform's own caller (the system,
  staff, the platform's client) from an internal platform operation, checked by the lookup whatever the access policy
  grants; never by an address only vouched for ([Security](docs/security.md#who-holds-an-address)).

## Levee.Identity
- **`LeveeIdentitySetup.PersonAsync(owner, address, ct)`:** the Tool's persona, the subject holding the address confirmed,
  made where no one does: one person however the address is written, however many Tools run, beside live sign-in, and
  never an address a guest's sign-in is confirming for itself, nor a mailbox another account holds spelled otherwise
  ([Sign-in](docs/sign-in.md#a-persona-the-tool-makes)).
- **Whatever confirms an address takes one claim on it:** a code's new account, a registration's confirmation and a guest
  becoming the account its address names lock the address as its holder is compared, and read its holder and a pending
  promotion together, so a guest's promotion and a new account never both take one address; a registration whose address
  another account confirmed meanwhile signs into that account, and the registration goes; so does a new account whose
  address a Host of an earlier release confirmed first.
- **`login_hint` prefills the sign-in page:** an email or a phone number a client's authorization hints fills the code
  field of its kind, for a method the Host declares; it sends no code and says nothing of an account
  ([Sign-in](docs/sign-in.md#the-pages)).
- **`IAddressHolders` is registered by `AddLeveeIdentity`.**

## Levee.Testing
- **`VerifiedAddressBook.Vouch(subject, addresses)`:** an address a trusted provider vouches for, beside `Verify`'s
  confirmed ones ([Testing](docs/testing.md#through-the-dispatcher-as-a-principal)).

## Levee.Analyzers
- **LEVEE162:** a `[Cached]` read's handler reads no verified address (`ICallerAddresses`, `IAddressHolders`)
  ([rule](docs/rules.md#levee162-a-cached-read-reads-no-verified-address)).
