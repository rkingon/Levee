---
status: built
release: 0.12.1
from: a trial
---

# Levee.Testing's verified-address book, in a fixture whose tests sign in through Levee.Identity

Built as documentation: `AddLeveeVerifiedAddressBook()` stands in for every `IVerifiedAddresses` the Host composes, the
provider's removed, so on a Host on Levee.Identity it's what sign-in matches staff grants and invitations against too. A
fixture whose tests sign people in through the provider leaves it out ([Testing](../testing.md#through-the-dispatcher-as-a-principal)).
Not built: a book that adds to the provider's addresses.

**Why:** a test's addresses are the test's: a book merged with the provider's would match an address neither the test nor
the person proved. A compiled test driving the provider's pages stays held with
[the staff-match helper](a-staff-match-proved-in-a-pipeline-test.md): it would publish the pages' forms as a contract.
