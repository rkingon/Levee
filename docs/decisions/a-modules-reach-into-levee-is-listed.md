---
status: built
release: 0.17.0
from: an audit
---

# A module's reach into the rest of Levee's internals is listed beside it

Levee's modules and their Host sides reach what Levee keeps internal through `InternalsVisibleTo`, which grants a whole
assembly: G15's answer, kept, since they ship in lockstep and no app can be a friend. What each one actually binds is listed
in its own folder, `src/<Package>/InternalsReached.txt`, one line per type or member, grouped by the package that grants it,
as `PublicAPI.Unshipped.txt` lists what it publishes. The list is a generated page: read from the package's source as its
build compiled it (the compiler's own arguments and the files its generators made, recorded under `obj/` by
`src/Directory.Build.targets`), held by `ReachTests`, and rewritten by `LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests`.
A module that starts or stops binding a friend's internal changes its list, so the change is a diff a reviewer sees.

It counts what the source binds, not what the assembly's IL names: a constant the compiler inlines (Identity.Host's use
of `StaffText.Matcher`), a page Razor generates, the base constructor of a class that declares none, an operator, and an
accessor that alone is internal (`OperationContext.Role`'s `init`). A compile that doesn't come out as the build's did is
refused rather than read, so the list is never smaller for a reference it missed.

Not taken:
- **Reading each assembly's IL:** a constant is inlined and leaves no reference, and generated code has no source to point at.
- **Running the generators in the test:** the SDK's Razor and regex generators are built against a newer Roslyn than the
  tests reference; the build writes out what they made instead.
- **A rule refusing a module's reach (no LEVEE number):** the wrong code compiles only inside Levee's repository, through
  friends an app can't have; AGENTS.md's bar is wrong code an app can compile.
- **A per-capability seam analyzer:** marking each intended internal capability is a design of its own; a listed reach
  is reviewable now and is what such an analyzer would start from.
- **Refusing a grant nothing in the list binds:** the list shows it (no section for that friend); removing a grant is
  proven by removing it and building, not by the list alone.

**Why:** a friend grant lets a module compile any internal of core, and the audit found that reach only by a one-off Roslyn
scan. A list per package makes each module's actual dependency on core a reviewed fact, and keeps two module branches from
conflicting in one shared file.
