---
status: built
release: 0.18.0
from: a trial
---

# `ConsentRefused<YourConsentRefusedPage>()`: a type argument the app names is written as a name

Built: inside a generic's own brackets, a Fix's or a Shape's placeholder is the name alone, `Your` first, cased as a type
(`ConsentRefused<YourConsentRefusedPage>()`, `MapLeveeConsent<YourFormPage>(...)`, `AddLeveeProvider<YourApi, YourSettings>(...)`),
never a placeholder's brackets doubled inside them (`<<YourConsentRefusedPage>>`). Pasted, it compiles once the app
declares a type of that name, as it names its own; doubled, it never compiles, so an agent pasting the Fix had to rewrite
the call before it could build what the message said. `FixesCompileTests` refuses a doubled one in any message or Shape.

**Why:** held in 0.17.0 as one placeholder form across every message, so that nothing pasted builds by accident. A trial of
0.18's upgrade found the doubled form the one shape a careful agent copied and couldn't compile, every time. A name
beginning `Your` builds only where the app declared that very type, which is never by accident.
