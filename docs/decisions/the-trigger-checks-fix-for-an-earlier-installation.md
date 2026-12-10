---
status: built
release: 0.12.1
from: a trial
---

# The start's refusal of unheld aggregate tables gives a 0.11.0 installation its whole fix

Built: the refusal's `Fix:` is one sequence, right for any installation: `migrationBuilder.UpgradeLeveeSchema()` then
`migrationBuilder.HoldAggregates<YourDbContext>()` in the owner's migration, then the runtime role's grants. It said to
upgrade only "an installation from before 0.9.0", so a 0.11.0 one whose tables map an OAuth grant (0.12.0's retiring
trigger) read it as `HoldAggregates` alone.

**Why:** a refusal's fix is what an agent pastes; read alone it has to work. `UpgradeLeveeSchema` is safe to run again, so
naming it every time costs a current installation nothing.
