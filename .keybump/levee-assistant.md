---
bump: minor
---

## Levee.Assistant
- **A new package: the signed-in person's operations as Microsoft.Extensions.AI tools, for the app's own chat assistant.** `AddLeveeAssistant()`, then `LeveeAssistant.ToolsAsync(AssistantPlace.Project(scope), ct)` in a web (over its `LeveeClient`, on the person's session) or `ToolsAsync(person, place, ct)` in a Host (through the `Dispatcher`), handed to an `IChatClient` as `ChatOptions.Tools`. Each call goes through the ordinary pipeline as the person, judged afresh and audited. The place (`Project`, `Organization` or `None`) is the app's to bind: its input is filled over the model's, and a call still naming another place is refused before it's sent. Options, each defaulted: `Include`, `Name`, `Description`, `BoundInputs` (with the place's `.With`), `RequiresApproval` (none by default; a tool it picks is an `ApprovalRequiredAIFunction`) and `Render`. On Microsoft.Extensions.AI.Abstractions alone, from 10.4.0. [A chat assistant](docs/assistant.md).

## Levee
- **`ProductEventHttp.Origin`:** what an HTTP caller says sent its call, `assistant` for Levee.Assistant's tools, else null; kept on the audit's `http` as `origin`. Analytics alone: nothing authorizes by it.
- **An operation sent by Levee.Assistant in a Host is audited with the entry `assistant`.**

## Levee.AspNetCore
- **`/ops` keeps a caller's `Levee-Origin: assistant`** as the call's reported origin (anything else is dropped), refuses it from no one, and lists a caller with no membership or credential at the place it names (staff, an app's own record) as it would without one, so the assistant binds the place itself.

## Levee.Mcp
- **Its tool names, descriptions, schemas and bound inputs come from the projection Levee.Assistant shares.** Nothing it answers changes.

## Levee.Analyzers
- **A Web project may reference Levee.Assistant** ([LEVEE008](docs/rules.md#levee008-the-core-and-a-web-reference-only-the-packages-they-may)).
