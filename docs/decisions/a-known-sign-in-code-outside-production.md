---
status: held
release: 0.12.2
from: a consumer
---

# A known sign-in code outside production, so a persona signs into a shared environment

Held: Levee issues no code it didn't make random. A code's delivery is the app's own operation (`o.SignIn.SmsCodes(...)`,
`EmailCodes(...)`), through its own port, so a shared environment binds that port to an adapter of its own that keeps or
shows the code for its test addresses, chosen by its setting there; the persona is made by the Tool
([a person made by the Tool](a-person-made-by-the-tool.md)).

**Why:** a code that's known is a way in past every limit the code store holds (single use, ten minutes, five tries, a few
an hour), honored wherever a setting says so; one setting carried to production opens every account. The adapter sees
each code it's handed, so the app decides which addresses' codes a shared environment reveals.
