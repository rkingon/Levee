---
bump: patch
---

## Upgrading
- **Invitations' schema is at version 2:** as the owner, run `LeveeSchema.Modules(LeveeComposition.Modules)`, then the
  runtime role's grants (`LeveeSchema.Grants`, `dotnet levee db grants`), before the new Hosts start; it adds one function,
  keeping every invitation ([from 0.16 to 0.17](docs/deploying.md#from-016-to-017)).
- **`LeveeModuleAttribute.Provides` is new:** written by Levee's own packages; an app still never declares a module (LEVEE020; [deploying](docs/deploying.md#from-016-to-017)).

## Levee
- **A module is found by the port it provides, not its name:** an invited join, an operation behind a flag or a plan's
  limit, and credential leads each ask for a provider of `IInvitations`, `IPlans` and `IApiKeys`.

## Levee.Invitations
- **What's pending to a person is read through one function of a fixed shape,** in the statement that reads their
  memberships, a parent's invitations only where the caller may read parent memberships.

## Levee.Analyzers
- **LEVEE235 asks for a module providing `IInvitations`,** so a module of another name providing it composes an invited join.
