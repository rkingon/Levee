---
bump: patch
---

## Levee.Cli
- **`generate adapter` refuses a port method answering a stream** (`Task<Result<IAsyncEnumerable<T>>>`), naming the
  hand-written shape (an action answering `ProviderStream<T>` from `StreamAsync`), where it wrote an action answered
  whole, which would wait out the vendor and read the stream at once.
