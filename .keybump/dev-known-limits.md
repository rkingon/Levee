---
bump: patch
---

## Levee.Cli
- **Development's known limits are written down:** [Known limits](docs/dev.md#known-limits) names each place dev refuses
  or says unknown rather than guess, and the few where it can still read wrongly:
  - a job attempt's cause after a second, code-less failure;
  - `generate` reading an operation's name from plain source alone;
  - `diagram`'s table inventory where a migration's builder escapes or raw SQL changes tables, and a table raw SQL
    dropped read wrongly afterwards;
  - what `--record` keeps and a dropped send's log shows;
  - the schemes dev sign-in refuses to stand in for, an app's token-reading `AudienceValidator` among them;
  - `dev signin`'s `--client` where dev can't read the web's client id, or reads a launch profile's empty or expanded
    environment as written;
  - a model saved by a 0.16 prerelease, to be regenerated.
