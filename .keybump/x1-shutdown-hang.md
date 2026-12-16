---
bump: patch
---

## Levee.EntityFrameworkCore
- **A Host whose signal listener had just reconnected stops:** a stop landing as the listener began waiting again (a
  watch that ends on the refresh a reconnect sends, then the Host disposed) could be missed by Npgsql's wait, leaving the
  Host's disposal waiting forever. The listener's wait now looks at the stop again each second, or at each keepalive where
  its connection sets one (`KeepAlive`), whose interval it keeps.
