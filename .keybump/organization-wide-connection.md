---
bump: minor
---

## Upgrading
- **A member's connection to a whole organization is off until the Host turns it on** (`t.ParentConnections()`): an app that
  changes nothing keeps 0.32's behavior, and a partition's connections are untouched. Before turning it on, every Host that
  validates, introspects, redeems or revokes tokens and every queue worker runs 0.33, after the migration and the Tool's grants
  ([From 0.32 to 0.33](docs/deploying.md#from-032-to-033)). No migration beyond the release's one.

## Levee
- **`Caller.ParentDelegate` and `IParentDelegatePrincipal`:** a third-party client a member consented to at a parent (an
  organization), acting for them in every partition under it, its sub-scopes and those made later included, and at its own
  level. Every call is held, in its own unit of work, to the member's membership of that parent then (a membership of the
  partition alone never stands in for it), the partition's parent then, their roles there and the words consented. Never in
  every scope, no one's, a join, a stream or a process; its listing is at the parent, leaving out what it could never run.
- **`ParentNamer`:** the caller sign-in reads a parent's name as, held to that one parent and that one read; the access policy
  grants it by type. `SignInCallers.ParentNaming<TOperation>(parent)` in Levee.Testing.
- **`Consent.Parent`:** the organization a consent acts across; its `Scope` is empty then.

## Levee.Identity.Host
- **`t.ParentConnections()` and `t.ParentNames(...)`:** the consent page offers each organization the member belongs to as a
  choice of its own, by name, never its key and never chosen for them over a project, saying it covers every project in it,
  those made later included; its words and what's left out as for a project. Connected apps lists and revokes it. Its consent is
  kept apart from any partition's, so a project and an organization of the same key are never one consent
  ([guide](docs/sign-in.md#a-whole-organization), [decision](docs/decisions/an-organization-wide-connection.md)).
- **An app's own consent page** gets each organization as a `ConsentPartition` of `Level = ScopeLevel.Parent`, its `Key` a
  value sealed to the consent.

## Levee.Oxbow
- **A job a client connected to an organization enqueues** is a kind of its own (`levee_operation_parent`), carrying the
  organization and the client, admitted by the queue's guard only from a transaction under that organization's consent, and
  run held to the organization, the project's organization and the membership as they are then. An operation declaring a
  discard or carrying a secret isn't enqueued through it, and no process is started through it.

## Levee.Analyzers
- **LEVEE180** refuses a Host taking `t.ParentConnections()` whose mapping can make no `[SignedIn(Caller.ParentDelegate)]` record.

## Docs
- [A whole organization](docs/sign-in.md#a-whole-organization), [Jobs](docs/jobs.md#work-a-client-connected-to-an-organization-queues),
  [From 0.32 to 0.33](docs/deploying.md#from-032-to-033).
