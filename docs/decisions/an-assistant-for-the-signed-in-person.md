---
status: built
release: 0.33.0
from: the maintainer
---

# A chat assistant that can do whatever the signed-in person may do

Built: `Levee.Assistant`. `AddLeveeAssistant()`, then `LeveeAssistant.ToolsAsync(place, ct)` in a web (over its
`Levee.Client`, on the person's session) or `ToolsAsync(person, place, ct)` in a Host (through the `Dispatcher`), gives
the person's operations at a project, an organization or none as Microsoft.Extensions.AI `AIFunction`s. Each call goes
through the ordinary pipeline as that person, judged afresh, and is audited: entry `assistant` in-process, `http` with a
caller-reported origin `assistant` over HTTP. The place is the app's to bind: at a project only operations naming a
partition are tools, its input taken out of the schema and filled, and a call still naming another place refused before
it's sent; what the handler does after is the app's own code as the person. Every choice is an option with a default
that works unset: which operations, names and descriptions, bound inputs, which ask first (a predicate, none by default,
giving `ApprovalRequiredAIFunction`) and how a result is rendered. It depends on Microsoft.Extensions.AI.Abstractions
alone, from 10.4.0, the first release whose approval types aren't experimental.

**Why:** every product with a chat assistant writes this tool layer over its own operations, and the person, the place
and the audit are where it goes wrong. The model, the prompt, the page, the conversation and when to ask a person are the
app's, so Levee ships no UI, keeps no conversation or confirmation, and adds no mark to operations or rule to the build.

Not taken:
- **Holding the place through what a tool's handler sends, enqueues or starts:** that's the app's code running as the
  person, with the authority of the button that sends the same operation; holding it would need a new principal kind, a
  job field and a rollout rule for older workers.
- **Telling the platform the assistant sent a call over HTTP as its entry:** the Host assigns the entry, so a header any
  client can send is recorded as what the caller reports, never as `assistant`.
