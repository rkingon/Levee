# Changelog

## 0.33.1 (2026-12-31)

A connection to a whole organization, picked by its member and usable from its first call. The consent page chooses nothing for them, an app may offer a partition's sub-scopes without the partition, and an MCP client connected to an organization isn't asked which one it is.

**Upgrading:**

- **An app's own consent page (`o.Pages.Consent<T>()`), where the Host calls `t.ParentConnections()`:** a member's state may now have no partition `Chosen`, with `Words` and `Omitted` empty. Render it as a choice still to make; a page that reads the chosen one with `First(p => p.Chosen)` throws. Levee's own page needs nothing.
- **`t.SubscopesOnly(...)`, if you turn it on:** every Host serving sign-in on 0.33.1 first. No migration, and nothing else to run.

### Levee.Identity.Host
- **With `t.ParentConnections()` on, the consent page chooses nothing for the member.** They pick a project, one of its sub-scopes or an organization, and see what the client gets there before Allow appears. What they last connected the client to starts chosen when they connect it again. An Allow with nothing shown, from an app's own page, grants nothing and comes back with its choice shown ([the decision](https://github.com/rkingon/Levee/blob/main/docs/decisions/a-consent-that-chooses-nothing.md)).
- **`t.SubscopesOnly("live", "test")`:** as `t.Subscopes(...)`, the partition itself never offered, for an app that runs no work there ([A sub-scope](https://github.com/rkingon/Levee/blob/main/docs/sign-in.md#a-sub-scope)).
- **The consent page's own words:** an Allow for a choice the page hadn't shown says so, rather than that something changed; and projects reached through an organization are headed as one project each.
- **Connected apps:** each Revoke button is named by where its connection acts, so a screen reader tells two of one client apart.

### Levee.Mcp
- **A client connected to a whole organization isn't asked which.** It needn't know the organization's key: a tool at an organization's level is listed to it without that input, and a call that names none runs at its connection's. One naming another organization is still refused (`scope.parent`), and every other caller sees the input as before ([MCP](https://github.com/rkingon/Levee/blob/main/docs/clients.md#mcp)).

## 0.33.0 (2026-12-31)

An app's own chat assistant, and a client connected to a whole organization. `Levee.Assistant` hands the signed-in person's operations to the app's model as tools, each call judged and audited as theirs. A member connecting an MCP client can choose any project they reach through their organization, or, where the app offers it, the organization as a whole.

**Upgrading:**

- **The release's migration, `migrationBuilder.UpgradeLeveeSchema()`, then the Tool's grants,** for a member's consent page to
  offer the partitions their organization's membership reaches. Until both have run, a Host taking third-party clients
  offers members their own partitions alone, as 0.32 did, and logs one warning naming the fix
  ([From 0.32 to 0.33](https://github.com/rkingon/Levee/blob/main/docs/deploying.md#from-032-to-033)).
- **A word a member's roles don't grant is left out of their consent, the rest granted,** where 0.32 refused the whole
  request (`access.beyond_issuer`); a partition granting none of the words asked is still refused.
- **A member's connection to a whole organization is off until the Host turns it on** (`t.ParentConnections()`): an app that
  changes nothing keeps 0.32's behavior, and a partition's connections are untouched. Before turning it on, every Host that
  validates, introspects, redeems or revokes tokens and every queue worker runs 0.33, after the migration and the Tool's grants
  ([From 0.32 to 0.33](https://github.com/rkingon/Levee/blob/main/docs/deploying.md#from-032-to-033)). No migration beyond the release's one.

### Levee
- **`ProductEventHttp.Origin`:** what an HTTP caller says sent its call, `assistant` for Levee.Assistant's tools, else null; kept on the audit's `http` as `origin`. Analytics alone: nothing authorizes by it.
- **An operation sent by Levee.Assistant in a Host is audited with the entry `assistant`.**
- **`Caller.ParentDelegate` and `IParentDelegatePrincipal`:** a third-party client a member consented to at a parent (an
  organization), acting for them in every partition under it, its sub-scopes and those made later included, and at its own
  level. Every call is held, in its own unit of work, to the member's membership of that parent then (a membership of the
  partition alone never stands in for it), the partition's parent then, their roles there and the words consented. Never in
  every scope, no one's, a join, a stream or a process; its listing is at the parent, leaving out what it could never run.
- **`ParentNamer`:** the caller sign-in reads a parent's name as, held to that one parent and that one read; the access policy
  grants it by type. `SignInCallers.ParentNaming<TOperation>(parent)` in Levee.Testing.
- **`Consent.Parent`:** the organization a consent acts across; its `Scope` is empty then.

### Levee.AspNetCore
- **`/ops` keeps a caller's `Levee-Origin: assistant`** as the call's reported origin (anything else is dropped), refuses it from no one, and lists a caller with no membership or credential at the place it names (staff, an app's own record) as it would without one, so the assistant binds the place itself.

### Levee.Assistant
- **A new package: the signed-in person's operations as Microsoft.Extensions.AI tools, for the app's own chat assistant.** `AddLeveeAssistant()`, then `LeveeAssistant.ToolsAsync(AssistantPlace.Project(scope), ct)` in a web (over its `LeveeClient`, on the person's session) or `ToolsAsync(person, place, ct)` in a Host (through the `Dispatcher`), handed to an `IChatClient` as `ChatOptions.Tools`. Each call goes through the ordinary pipeline as the person, judged afresh and audited. The place (`Project`, `Organization` or `None`) is the app's to bind: its input is filled over the model's, and a call still naming another place is refused before it's sent. Options, each defaulted: `Include`, `Name`, `Description`, `BoundInputs` (with the place's `.With`), `RequiresApproval` (none by default; a tool it picks is an `ApprovalRequiredAIFunction`) and `Render`. On Microsoft.Extensions.AI.Abstractions alone, from 10.4.0. [A chat assistant](https://github.com/rkingon/Levee/blob/main/docs/assistant.md).

### Levee.EntityFrameworkCore
- **`levee_membership_reach`**, the function a member's consent page reads their reach through, in their own transaction alone.

### Levee.Identity.Host
- **A member's consent page offers the partitions they reach through an organization's membership** beside their own, each
  with the sub-scopes the app offers: their own all on every page, the rest 50 to a page, "Show more" continuing; the
  client's earlier connection is offered on every page. For the partition chosen it shows the words the client would be granted and, apart, those the member's roles
  there leave out. Allow grants exactly what the page showed, read again as it's posted: where that changed, nothing is
  granted and the page comes back as it is now
  ([guide](https://github.com/rkingon/Levee/blob/main/docs/sign-in.md#third-party-clients), [decision](https://github.com/rkingon/Levee/blob/main/docs/decisions/a-consent-reaching-an-organizations-projects.md)).
- **An app's own consent page gets the same:** `ConsentState.Omitted`, `Choose`, `More` and `Changed`, and each
  `ConsentPartition`'s `Chosen`, `Direct`, `Parent` and `Level`. One written for 0.32 renders and posts as it did.
- **`t.ParentConnections()` and `t.ParentNames(...)`:** the consent page offers each organization the member belongs to as a
  choice of its own, by name, never its key and never chosen for them over a project, saying it covers every project in it,
  those made later included; its words and what's left out as for a project. Connected apps lists and revokes it. Its consent is
  kept apart from any partition's, so a project and an organization of the same key are never one consent
  ([guide](https://github.com/rkingon/Levee/blob/main/docs/sign-in.md#a-whole-organization), [decision](https://github.com/rkingon/Levee/blob/main/docs/decisions/an-organization-wide-connection.md)).
- **An app's own consent page** gets each organization as a `ConsentPartition` of `Level = ScopeLevel.Parent`, its `Key` a
  value sealed to the consent.

### Levee.Mcp
- **Its tool names, descriptions, schemas and bound inputs come from the projection Levee.Assistant shares.** Nothing it answers changes.

### Levee.Oxbow
- **A job a client connected to an organization enqueues** is a kind of its own (`levee_operation_parent`), carrying the
  organization and the client, admitted by the queue's guard only from a transaction under that organization's consent, and
  run held to the organization, the project's organization and the membership as they are then. An operation declaring a
  discard or carrying a secret isn't enqueued through it, and no process is started through it.

### Levee.Analyzers
- **A Web project may reference Levee.Assistant** ([LEVEE008](https://github.com/rkingon/Levee/blob/main/docs/rules.md#levee008-the-core-and-a-web-reference-only-the-packages-they-may)).
- **LEVEE180** refuses a Host taking `t.ParentConnections()` whose mapping can make no `[SignedIn(Caller.ParentDelegate)]` record.

### Docs
- [Third-party clients](https://github.com/rkingon/Levee/blob/main/docs/sign-in.md#third-party-clients): the partitions an organization reaches, what's left out, and
  an app's own page; [From 0.32 to 0.33](https://github.com/rkingon/Levee/blob/main/docs/deploying.md#from-032-to-033).
- [A whole organization](https://github.com/rkingon/Levee/blob/main/docs/sign-in.md#a-whole-organization), [Jobs](https://github.com/rkingon/Levee/blob/main/docs/jobs.md#work-a-client-connected-to-an-organization-queues),
  [From 0.32 to 0.33](https://github.com/rkingon/Levee/blob/main/docs/deploying.md#from-032-to-033).
