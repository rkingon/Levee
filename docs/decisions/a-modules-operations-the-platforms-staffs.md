---
status: built
release: 0.18.0
from: the maintainer
---

# A module's operations, the platform's staff's, and a destructive call a person approves

Built ([A module's operations](../modules.md#a-modules-operations)): a module of Levee's own contributes operations to the
catalog of every root that composes it, and of none that doesn't. Their contracts are a package of the Contracts role, each
marked the module's by an attribute internal to Levee, so an app can't claim one; their handlers are the module's package's,
declared and registered as it registers, a handler of the app's for one failing the build and one the Host registers after
composing refusing its start. A web or a client references the contracts alone and sends them through its catalog;
`dotnet levee catalog`, `diff` and `check` read them as the Host's own. Their names and words begin `levee.`, which no
operation of the app's may take (LEVEE261), and two declarations sharing a name or an MCP tool's fail the build naming each.
They're Levee's to test, not the app's pipeline tests' (LEVEE127).

A module's operation is the platform's staff's alone: the dispatcher refuses it `access.staff_only` to anyone else before
the app's policy is asked, and grants staff it as a module grants (`ModuleGranted`), the policy keeping its veto. Staff are
the record the Host's sign-in mapping makes for them (`[SignedIn(Caller.Staff)]`, and the staff delegate a third-party
client acts as), never what a principal says of itself (`SubjectKind.Operator`), nor the system, its jobs or the platform's
client. The app opens one to others where it composes (`o.BeyondStaff<T>()`), its policy then deciding them. Listing over
HTTP and MCP shows them to whom the gate passes, whatever the policy answers of listing; an MCP server sending over the wire
projects none.

An operation declared `Destructive` runs only once a person approved that very call: the dispatcher asks the app's approval
(`IApprovals`, Levee.Identity's for staff) to spend an approval of exactly its operation, its whole input and its caller,
in the call's own transaction, for every call whoever sends it and from wherever, a handler's send and the platform's
included; none spent, it's refused `approval.required` with the receipt the person finds it by, and with none composed, with
the Fix. It's a write that runs again harmlessly (`Idempotent` or `Conflicts`), keeps no answer under an idempotency key,
carries no `[Secret]` and is never enqueued (LEVEE260).

**Why:** Levee ships the admin operations every platform's staff needs (organizations, members, invitations, credentials,
jobs, deliveries, the audit), through `/ops`, Levee.Client and MCP, where an agent the staff consented to can call them. An
app's policy that grants by word or by kind would hand them to anyone holding the word; the gate holds them to staff by
evidence the Host made, and the policy decides within it. A model can be told to do what its person never meant, so what
can't be taken back is approved by a person, call by call, bound to what they read; an approval spent outside the call's
transaction, or reusable for a retry with a kept answer, would let one approval do twice what a person approved once.
