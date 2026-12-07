---
bump: minor
---

## Upgrading
- **A delivery's hook, and each item of a stream a delivery's handler opens, send only as the delivery's caller:** a send there as anyone else (a Composition service the hook calls that dispatches as its own) is refused before it runs, a bug thrown as a handler's is. Send it through the hook's `InboundSender`, or a handler's or a stream's `context.Principal`.

## Levee
- **A delivery's caller held through its hook and its streams:** what `DeliverAsync` sends outside any handler, and what a stream's items send, as another principal, in the same scope or not, is refused; one as the caller is held to the delivery's binding ([decision](docs/decisions/a-deliverys-caller-through-its-hook-and-its-streams.md)).
