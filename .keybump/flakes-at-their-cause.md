---
bump: patch
---

## Levee.Cli
- **`dotnet levee dev` never chooses again a port Docker refused:** where Docker refused the port a checkout's database was
  made on (another container bound it between dev's look and Docker's bind), dev tried the next with that refused port
  still preferred, so a host probe that called it free sent dev back to it until its tries ran out. Every port Docker
  refused in a start is now passed over.

## Repository
- **Five tests that failed at random hold what they claim:** the dev trace's secret is one no timestamp or id is written
  with; the two-checkout Docker test accepts a stopped database made again on another port when something took its own,
  its data kept; the web's shared-refresh test holds the session's reads until five have read it, rather than waiting 100 ms,
  and asks that each refresh token be presented once (a request reading the session after the refresh rightly refreshes
  the next generation when it rechecks on every request); the Examples' Tool deploy, its web's client registered, runs once in the fixture before the Host
  starts, not in the funnel's test on the database the other tests write in; and the snippet tests read the references of the configuration
  they were built in, not the newest manifest.
