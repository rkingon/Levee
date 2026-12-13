---
status: open
release: next
from: an audit
---

# A return address judged local as the browser reads it

Open, slotted into [0.15.0](../roadmap.md#0150): sign-in's own check of a return address (`Addresses.Local`) accepts one ASP.NET's `IsLocalUrl` refuses, such as `/` then a tab, so the external-login confirmation page answers 500 where it redirects. Sign-in returns the person to a valid root-relative path, or home.

**Why:** a return address is the caller's input; one that isn't local is refused quietly, never a 500.
