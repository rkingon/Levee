---
status: built
release: 0.9.1
from: the maintainer
---

# A local MCP client that listens on a different port each run

Built: a third-party client's loopback redirect matches on any port: `http://127.0.0.1` and `http://[::1]` as RFC 8252
§7.3 has it, and `http://localhost`, which §8.3 discourages, for the clients that register it anyway: the port is the only part that may differ from the one its document or registration names,
read from the text as sent. Every other redirect is held exactly, and so is every redirect of the Tool's own clients. The
code is still bound to the redirect it was sent to, so it's redeemed from that port alone.

**Why:** a CLI or a desktop app listens wherever a port is free, so a redirect held to the port it first named fails the
next run. Loosening only the port, only on loopback, only for clients that consent stands between, keeps everything else
an exact match.
