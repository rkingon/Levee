---
status: built
release: 0.0.1-alpha.6.2
from: a consumer
supersedes: vocabulary-describes-contract-members
---

# Field descriptions kept in one vocabulary, read by wire name, not repeated on each member

Built: `[assembly: Vocabulary(typeof(Terms))]` on a Contracts project, over a static class of `const string`s, each
named as the member it describes is (its name camel cased, or `[JsonPropertyName]` on the term). A member with no
`[Description]` of its own takes its wire name's term, in `catalog.json` and in every schema `/ops` and MCP show; a term
changed is a description changed, which `levee diff` lists and never breaks on. A member's own `[Description]` that says
otherwise is refused ([LEVEE122](../rules.md#levee122-a-contracts-vocabulary-describes-its-members)) rather than
winning: a wire name means one thing in one contract, and a member that means another takes a name of its own.
`Required = true` refuses a member with no term, so a closed vocabulary needs no analyzer of the app's.

Declined with it: a term's synonyms in the catalog and the schemas. JSON Schema has no keyword for another name a
property goes by, so an extension would be read by no client and no model's tooling, and nothing that reads
`catalog.json` acts on one. A synonym helps whoever names a new member, which the app's own check, or the term's text,
can carry. A term's type stays the app's too: the member's type is the contract's, in both already.

**Why:** a second contract at scale described over a hundred members by repeating its dictionary's constant on each,
held to it by an analyzer of its own: the shape every app with a data dictionary converges on. The held decision's
objection, two readings of descriptions kept in step by nothing, is met by declaring the vocabulary where both read it
alike: an assembly attribute and constants compile as they're written, the generator reads them from the source and the
schemas from the assembly through one rule for which term a member takes, and a member that says otherwise fails the
build. Nothing is registered at run time, so nothing the build can't see describes a member.
