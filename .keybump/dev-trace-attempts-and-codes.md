---
bump: patch
---

## Levee
- **A job's attempt is one record from its worker's first look to what Oxbow is told:** the call it dispatches is recorded
  into it, so what the worker ran before dispatching and how long the whole attempt took are the attempt's, not dropped.
  An inbound delivery's attempt is recorded from the worker's first look too, so one whose delivery couldn't be read is
  still a call.
- **A delivery sent by an operation that a code-bearing one sent is code-bearing:** a sign-in code handed to an operation
  of the app's own to deliver is listed without its subject or bodies, as one the sending operation delivers itself is.
- **A trace quotes no internal failure's words but those of a bug the call threw:** an internal failure a handler returns
  (a remote's, or one it forwarded in words of its own) is recorded by its code alone.
- **A Host's SQL is still listened for when a dev sink is made as the last one is disposed.**
- **The escape character of a quoted identifier's `UESCAPE` is a `?` in a trace's SQL,** as every other literal is.
- **A trace's kind is one a call is recorded as:** `event` is gone; an event a drain delivers isn't dispatched, and what it
  leads to is traced as its own call.

## Levee.Cli
- **`dotnet levee dev inbox --code --to` shows the newest code sent,** whichever Host's push reached the collector first:
  `/codes` answers newest sent first.
