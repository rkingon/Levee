---
status: open
release: 0.32.0
from: a consumer
---

# A staff connection's length chosen on the consent page

Open: how long a refreshing staff connection lasts is one value for the whole Host (`s.Refreshes(lasting)`). Asked for: the
app offering several lengths and a default, the staff member choosing one as they connect a client:

```csharp
t.Staff(s => s.Refreshes(offers: [TimeSpan.FromHours(8), TimeSpan.FromDays(7), TimeSpan.FromDays(30)], byDefault: TimeSpan.FromHours(8)))
```

- **The app's lengths alone:** the page offers them, and the answer is held to them on the server, so neither a client nor
  a posted form gets another. Each is held to the bounds `Refreshes(lasting)` has.
- **An app's own consent page:** the lengths and the one selected are on `ConsentState`; an answer naming none, as a page
  written before them posts, takes the default.
- **Bound as it's granted:** the connection already keeps its own deadline, counted from the fresh sign-in, but each use also
  holds it to the Host's one lasting. That becomes the longest length offered now, so shortening the offers still ends what
  outlives them.
- **Reconnecting:** the length last chosen for that client, resource and grant starts selected while it's still offered,
  kept and forgotten with [the words last granted](a-staff-reconnection-starts-from-its-last-choices.md).

**Why:** one length fits neither a client used once nor one used daily, and raising it for the second raises it for every
connection. Not scheduled: until it's taken, the Host's one `lasting` is the app's to raise, to 90 days at most.
