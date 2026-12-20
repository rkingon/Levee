---
bump: major
---

## Upgrading
- **An MCP server that sends over the wire (`LeveeMcpOptions.Send`) sets `List` too, or it refuses to start:**
  `o.List = (request, ct) => ...` sends `GET /ops` over the same wire as `Send` does, as the same caller, and hands back
  its answer as it came (an error as the `Result`'s error). Its `tools/list` then shows each caller what the platform
  lists them ([MCP options](docs/clients.md#options)). Upgrade the Host first where it serves a `[Gated]` operation, one
  whose `[OperationMetadata]` holds a type, one with a metadata attribute put on twice, or one with two whose names differ
  only by namespace or the `Attribute` suffix: a 0.19 Host's `GET /ops` fails listing one, so the server's `tools/list`
  answers that error until it runs 0.20.

## Levee.Mcp
- **`LeveeMcpOptions.List`: a server beside the client lists each caller what the platform's `GET /ops` lists them.**
  A remote projection's `tools/list` showed every tool `Include` left, so a caller held to a partition was shown a
  `[Gated]` tool its flag hides there, or one the policy or an admission never lists to it, and the call was refused.
  `List` is handed the request a call's `Send` is (the credential's user, the request's services); only the tools its
  answer names are listed, `cacheScope: private`; a refused credential is never listed, and a `List` that fails or answers
  something else fails the listing, never shows every tool.

## Levee.AspNetCore
- **`GET /ops` lists a `[Gated]` operation:** it failed for any caller listed one, since the gate's flag is a type, which
  its metadata couldn't write. A type in an operation's metadata is written as its full name
  (`"metadata": {"Gated": {"flag": "Acme.Contracts.BetaReports"}}`).
