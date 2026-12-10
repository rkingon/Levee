---
bump: patch
---

## Levee.Cli
- **The scaffold's access policy grants an owner's work at a parent's level too**, `(request.Scope.Key ?? request.Scope.Parent)
  is not null`, where it refused every organization owner's write (registering its client, granting at its level); never
  across every scope. Its `AccessPolicyTests` holds both. An app scaffolded before writes the same in its `AccessPolicy`.
- **`dotnet levee dev` gives each web the Host's URL as its `Identity:Authority`** where the Host references
  Levee.Identity, `http://localhost:<port>` as the provider issues its tokens
  ([its decision](docs/decisions/dev-gives-each-web-its-identity-authority.md)). Whether it does, for that and for the
  identity role dev makes, is read from the Host's references as MSBuild evaluates them (a package's or a project's),
  not its text, where a comment naming Levee.Identity counted as signing in.
- **`generate operation --result SignInAs`** answers Levee's own type, declaring no record of the app's beside it that
  every file it writes would find ambiguous. Levee's types are told by name and arity, as C# tells them: `--result
  FeedPage` declares the app's own `FeedPage`, where it declared nothing, and `FeedPage<NoteRow>` answers Levee's. The
  app's own types are found by name and arity too: a generic the Contracts project declares with that arity is reused
  (`FeedPage<int,string>` beside its `FeedPage<TItem, TCursor>`), and one it doesn't is refused before anything's
  written, with the record to declare, where it declared `record FeedPage()` and the contract failed CS0308.
- **`generate operation reports.create Reports.CreateReport`** says the type's namespace comes from the operation
  name's prefix and gives the command with the type named alone, where it said only that the type wasn't a type name.

## Levee.EntityFrameworkCore
- **`scope.last_owner` says both of its cases and its fix:** a change that takes the top role from its last holder, or a
  lesser role granted where no one holds it yet (an organization with no owner), which removes no one.

## Docs
- **[Sign-in](docs/sign-in.md#you-write):** `LeveeSignIn.Principal` is the generated one, `using Levee.Generated;`, a type
  apart from `Levee.Web.LeveeSignIn`; `access.not_granted` is asked once the policy grants the call.
- **[The Tool, whole](docs/postgres.md#the-tool-whole):** its host, what it reads (`Postgres:Logins:*`, `Identity:Web:*`,
  `Identity:Platform:*`), its migrations and the owner's connection every other snippet uses; it registers the
  platform's client too.
- **[Membership at a parent's level](docs/security.md#membership-at-a-parents-level):** the access policy grants a
  member's work there, where the scope's `Parent` is set and its `Key` null.
- **Held:** a `--joins` flag on `generate operation`, a development stand-in delivering sign-in codes, quieting EF Core's
  error for a declared refusal, and `Levee.Testing` helpers for an organization's member and a client's token.
