---
bump: minor
---

## Levee
- **A module's grants, composed into the app's one policy:** an `IAccessGrants` in a module's Application, composed with
  it by its generated registration, answers who may run its operations, for the access words they alone declare; the dispatcher asks it for those words before the app's
  `IAccessPolicy`, which reads its answer as `AccessRequest.ModuleGranted` and still decides every call. The app accepts
  what its modules grant with one arm, `_ when request.ModuleGranted => null`, below what it refuses whatever a module
  grants. Resolving the dispatcher refuses a grant answering a word an operation it doesn't handle declares, one two grants
  answer, or one no operation declares. Scope, a credential's words, a member's role, the admissions, a job's enqueue and
  run and a stream's recheck hold as before ([Security](docs/security.md#a-modules-grants)).
- **A stream's recheck refuses a caller held to a parent, as its opening does:** the same subject, now an
  `IParentScopedPrincipal`, no longer keeps open a stream it couldn't open.

## Levee.Analyzers
- **A module's grant is held as a policy is:** it reads the scope's key in `GrantsAsync` or what it calls (LEVEE113), and
  holds nothing that acts (LEVEE117). A policy's branch that grants only what a module granted (`request.ModuleGranted`) is
  credited by LEVEE113.

## Levee.Cli
- **`levee new`'s access policy accepts what a module grants:** `_ when request.ModuleGranted => null`, below its owner arm.
