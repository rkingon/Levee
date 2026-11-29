---
status: built
release: 0.0.1-alpha.4.1
from: a trial
---

# The scaffold builds `dotnet ef`'s migrations

The scaffold's `.editorconfig` marks `src/**/Migrations/**.cs` generated, in whichever project `--project` names, under
any `Migrations` folder `-o` gives. That only quiets .NET's rules: every Levee analyzer reports in generated code, so
what's written by hand in a migration (a helper's SQL, a wall-clock read) is still refused.

**Why:** `dotnet ef migrations add` writes a block namespace and array arguments, which the scaffold's
warnings-as-errors build refused (IDE0161, CA1861); a trial's agent marked the folder `generated_code` by hand. Every
app's migrations are EF's.
