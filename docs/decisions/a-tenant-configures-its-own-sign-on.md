---
status: built
release: 0.14.0
from: a trial
---

# A tenant's owner configures its own confidential single sign-on provider

Built: a tenant's provider is the tenant's own row, in a table isolated as each of the tenant's is, so its owner's write
configures it and enters its client secret. Its scheme is named `SchemeName.Of(<tenant>, <row id>)`, written
`<partition>.<id>`: the app's scheme read and its trust read are scoped by the partition the name says
(`SchemeName.PartitionOf`), and Levee sends each held to it, refusing one made for any other scope before its handler runs.
The secret is opened from that partition's own row alone: in a table isolated by scope, its owner column that partition
byte for byte, so a name saying another tenant's partition beside this row's id reads nothing of it, in its table or its
secret. A scheme answered provisioned in another partition than its name's isn't offered. A name of no partition (a
provider's row id alone) keeps the shape of a provider every scope shares, the platform's to write
([Its client secret](../sign-in.md#its-client-secret)).

**Why:** a trial building a tenant's single sign-on as a module couldn't let a tenant configure its own confidential
provider. Such a scheme had to be named by its row's Guid, which names no tenant, so its read and the trust read couldn't be
scoped by the tenant, and its row had to be in a table every scope shares, which only the platform's operations write.
Administration became the platform's staff's alone (a staff grant, a back-office client, a second shared table for the
trust read), while the sign-in page promised a read "in the scope its name says" no confidential name could carry.
