---
bump: minor
---

## Upgrading
- **A keyed send's send id is marked where it's carried, and the build refuses one made on the way (LEVEE130, LEVEE023):** mark the send id's parameter `[SendId]` on the port's method, the keyed action and any method between (`Task<Result<Unit>> ChargeAsync(Guid subscription, [SendId] string sendId, CancellationToken ct)`). An adapter passes on the parameter its port's method marks as handed, and a handler passes a member of its operation (`operation.SendId`): a key built in the handler that sends (`$"invitation:{operation.Invitation}"`) moves to where the send is decided, into the operation's input (for an operation Levee sends, the lambda that makes it in the app's composition).

## Levee
- **`[SendId]`:** marks a parameter as a send id, made once by the operation that decides to send and carried as made to the action that keys on it ([LEVEE130](docs/rules.md#levee130-a-send-id-is-made-where-the-send-is-decided), [decision](docs/decisions/key-made-where-its-sent.md)).

## Levee.Analyzers
- **LEVEE130, a send id is made where the send is decided:** what's passed to a `[SendId]` parameter is the method's own marked parameter, the one an adapter's method implements from a port that marks it, or a member of a handler's operation; never an interpolation, a call, a local or `context.NewId()`, and never one the method writes. A method implementing an interface's is held by the interface's mark, never its own alone; and a method or lambda that marks one isn't made a delegate whose parameter doesn't. Judged by the mark, so it holds across projects.
- **LEVEE023 refuses a keyed action's key that reads no parameter marked `[SendId]`**, whatever the action's kind, or one an interface the action implements doesn't mark.
