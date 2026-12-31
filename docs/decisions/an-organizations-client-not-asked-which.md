---
status: built
release: 0.33.1
from: a consumer
---

# A client connected to an organization isn't asked which

Built, in `Levee.Mcp` in-process: for an `IParentDelegatePrincipal`, a tool at an organization's level
(`Level = ScopeLevel.Parent`, `IParentScopedOperation`) is listed without the input that names the organization, and a call that names none has
it filled with the connection's `ParentKey`. Every other caller sees and sends it as before. The dispatcher judges the call as it
does any: this grants nothing.

**Why:** nothing of Levee's tells the client the organization's key, on the consent page or with its token; whether a tool
answers it is the app's. The read it's to start from, the organization's projects, asked for it, so a client that knew only its tools could do nothing.

How it holds:
- **A key the client names is judged as it came**, never overwritten as a bound input is: another organization's is refused
  (`scope.parent`), not run at the connection's own, and a client holding an earlier listing goes on working.
- **Only an input that alone carries the key**, by its getter's own code: `ParentKey => Organization`, or `OrganizationId.ToString()`
  for an id type of the app's, whose value is made as the wire makes it and must read back as exactly the connection's key. Where
  the getter reads any other input (`Override ?? Organization`, a key joined from two), or its code can't be read, filling one
  could outrank what the client named and move a write; where it reads a part of one (`Path.Split('/')[0]`), the rest is the
  client's to say. Either way the tool asks as before.
- **`BoundInputs` first:** an input the app binds is the app's to fill, for every caller.

Not taken:
- **The key in a tool, the server's instructions or the token's answer:** the client would copy it into each call, and it's an id
  people are never shown.
- **Over the wire (`Send`):** such a server knows no caller; its listing keeps the input.
