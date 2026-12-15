---
status: built
release: 0.13.0
from: a consumer
---

# A person found or made by the Tool, holding a confirmed address

Built: `LeveeIdentitySetup.PersonAsync(owner, address, ct)`, the Tool's alone (LEVEE018), answers the subject of the
person holding the address confirmed, making one of nothing but it where no one does. The address's form is its method:
an `@` makes it an email, otherwise it's a phone number of `+`, digits and the punctuation people write one with, and
anything else is refused. It's kept as sign-in keeps it (an email lower-cased, compared by Identity's normalized form; a
phone number its `+` and digits), so the same person answers however it's written, and it's safe to run again. A persona
then signs in as any person does, by a code to that address.

Every way an address becomes an account's takes one claim on it first: the Tool's person, a code's new account, a
registration's confirmation, and a guest's decision to become the account its address names. The claim is a lock on the
address as its holder is compared, under which the confirmed holder and a guest's pending promotion are read in one
statement, and the change is committed before the lock goes. The two unique indexes (a confirmed address's on the
accounts, a pending promotion's on the guests) each settle one table; the claim settles the two together. So Tools racing
make one person, a sign-in racing a Tool finds the other's account and signs into it (a registration that lost is
removed), and an address a guest is confirming for itself is refused the Tool until the guest has it, when it answers the
guest. An email whose account holds it spelled otherwise (two spellings Identity normalizes alike, which a mail server may
deliver to two people) is refused, never answered as that account, and sign-in compares it the same way: a code to one
spelling signs into no account holding the other, found before its claim or by it, so no guest is merged into it either.
An email in another case is one mailbox, kept lower-cased and compared so. Every Host compares by Identity's own normalizer,
refused at start where it's replaced, so the Tool and sign-in find one holder. Seed once every Host runs 0.13.0: an
earlier Host decides a guest's promotion without the claim.
Since 0.15.0 no guest becomes the account its address names (it's merged into an account of its own), so the claim reads
the confirmed holder alone, and nothing is refused the Tool for a guest
([a 0.14 session signs in again](a-0-14-session-signs-in-again.md)).

The Tool holds a data source, not the Host's sign-in, so it's the Host that holds a persona to its methods: the address's
form names a code method, and a Host that doesn't declare it sends no code by it, so that persona has no way in. A seed's
prerequisite is the Host declaring `EmailCodes` or `SmsCodes` for the addresses it seeds.

**Why:** a Tool seeding personas reached Identity's `UserManager` and wrote a phone number as it was typed, and sign-in
finds an account only by the exact form it normalizes a number to: a seed that compiled and that no one could sign into.
Who holds an address, and in what form, is sign-in's to keep, so the Tool asks sign-in's own claim for it.
