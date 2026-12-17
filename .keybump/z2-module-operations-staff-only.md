---
bump: major
---

## Upgrading
- **An operation or access word beginning `levee.` is Levee's now:** a module of Levee's own contributes its operations under
  `levee.<module>.<verb>`, granted by `levee.<set>.read|write`, so an app's operation named `levee.…` or `levee_…`, or declared
  with a word `levee.…`, fails the build (LEVEE261). Rename it for the app's own area and keep its old name's clients in mind
  (`dotnet levee diff`).
- **Two operations sharing an MCP tool's name fail the build:** `a.b_c` and `a_b.c` are one tool (each dot an underscore), and
  failed only where the app served MCP; now every composition root, Contracts project and web refuses them (LEVEE103), and a
  catalog made at run time at start, naming the type and assembly of each. Rename the newer one.
- **A module's operations are the platform's staff's:** where an app composes a module of Levee's own that contributes
  operations (the admin operations of 0.18), its catalog, `GET /ops` and MCP hold them, refused `access.staff_only` to anyone
  but staff before the access policy is asked. Staff are the `[SignedIn(Caller.Staff)]` record the Host's sign-in mapping
  makes, granted them as a module grants (`request.ModuleGranted`), so a policy with the `_ when request.ModuleGranted => null`
  arm (the scaffold's) runs them for staff; refuse any of them in an arm above it. Open one to other callers with
  `o.BeyondStaff<TOperation>()`, which your policy then decides.

## Levee
- **A module's operations ([A module's operations](docs/modules.md#a-modules-operations)):** a module of Levee's own contributes
  operations to the catalog of a root that composes it and of none that doesn't, their contracts a package of the Contracts role
  a client or a web references alone, their handlers the module's, refused at start where the handler the container resolves
  isn't the module's. Each is the platform's staff's alone (`access.staff_only`), the app's policy keeping its veto, and
  `o.BeyondStaff<TOperation>()` opens one; `GET /ops` and MCP list them to staff alone whatever the policy answers of listing.
- **A destructive operation is approved call by call:** `[Operation(..., Destructive = true)]` runs only once a person approved
  that very call (its operation, its whole input, its caller) through the approval the app composes, spent in the call's own
  transaction; refused `approval.required` with the receipt otherwise. It's a write that runs again harmlessly, keeps no answer
  under an idempotency key, carries no `[Secret]` and is never enqueued.
- **Two operations sharing a name or an MCP tool's name** are refused as the catalog is made, naming the type, assembly and
  module of each.

## Levee.Mcp
- **A module's staff operations:** an in-process server lists them to staff alone and projects one only where the Host's own
  catalog holds it; a server sending over the wire (`Send`) projects none.

## Levee.Analyzers
- **LEVEE260:** a destructive operation is a write run again harmlessly, with no `[Secret]` in its input.
- **LEVEE261:** an app's operation or word may not begin `levee.`; a module's must, its MCP tool's name within 64 characters.
- **LEVEE103** holds MCP tool names too, and a module's operations are composed only where their module is, handled by its
  package alone; composing one adds nothing to what LEVEE127 asks of the app's tests.

## Levee.Cli
- **`catalog`, `diff` and `check`** read a module's operations from the Host's build as handled by its package, marked as the
  module's and as approved; `diff` names a change to either.

## Docs
- **[A module's operations](docs/modules.md#a-modules-operations)**, LEVEE260 and LEVEE261, and
  [the decision](docs/decisions/a-modules-operations-the-platforms-staffs.md).

## Repository
- **A `src` project declaring a role** (`<LeveeRole>Contracts</LeveeRole>`) is built with the generator and the rules, as a
  module's contracts package is; the Tally fixture contributes `levee.tally.count_in` and the destructive `levee.tally.forget`.
