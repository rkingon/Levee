---
status: built
release: 0.13.0
from: a consumer
---

# An access word described once, and a third-party client's provenance on its consent

Built: `[assembly: AccessWord("member", "Act as you in your tenant: anything a member can do there, ...")]`, the
one line a person reads for a word, declared once in a project whose own operations declare it, in Contracts beside them
(LEVEE154: beside an operation of its word, once, one line). The consent page shows each word it asks for by that line,
in place of the summaries of every operation that declares it, and a Host whose resource (`.LeveeResource(...)`) offers a
word no line describes doesn't start. The generated catalogs carry the lines (a composition its projects', a Contracts
project's client catalog its own), a catalog made from parts judges them together, and `catalog.json` publishes them as
`access` (read from the project that owns each line; `diff` lists a line changed, never as breaking; `catalog merge`
merges them word by word, and a line left with no operation once merged is a conflict). OpenAPI shows it beside
`x-levee-access` as `x-levee-access-description`. The consent page also says how the client became known, by its
metadata document at its host or by registering itself, and that who runs it hasn't been verified.

**Why:** a member consenting read a word as a list of operations' summaries, which says what the code does, not what
they're allowing, and an internal operation's summary was shown to no one: a resource could offer a word whose consent
showed nothing, or an operation's name. Nothing on the page told a member that the client named itself. Refusing the
undescribed word at start, and only for a resource's words, is the one place the set a consent shows is known: endpoints
are marked as the Host maps them, out of the build's sight, and most words (`anyone`, a platform's own) never reach a
consent page.

Where a line reaches, and where it doesn't:
- **MCP:** `tools/list` describes tools, each by its operation's summary. A delegate's call of a tool its token lacks is
  answered 403 by the resource's gate, the challenge naming the scope it needs; a client that asks for it, where the
  resource offers it, reaches the consent page, where the line is. MCP has no place of its own where a client shows a permission.
- **Protected-resource metadata:** `scopes_supported` lists the words, as RFC 9728 has it, with no description.
- **A Contracts project's client catalog:** its own lines alone, so its metadata accounts for every line it holds. A word
  described in another project is described in the Host's catalog, which is the one consent reads.

An app that marks a resource describes each word it offers before its Host starts again. A CLI older than this release
refuses a `catalog.json` that carries `access`: the tool and the packages move together, as the scaffold pins them.

Not taken:
- **A line on `[Operation]`:** a word is shared by many operations, and a line on each is what drifts.
- **A static class of words, as `[Vocabulary]` is:** a word isn't an identifier (`notes.read`, `platform-admin`), and an
  operation names its word as a string; a class of them would be a second way to name it.
- **A shared Contracts project describing words only its dependents declare:** a catalog that holds the line without its
  operations, or the operations without the line, would each say something else. The line goes beside an operation of
  its word.
- **The summaries as a fallback:** two ways the page could describe a word, one of them what the code does.
