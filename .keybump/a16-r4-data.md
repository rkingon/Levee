---
bump: patch
---

## Levee.Cli
- **`dotnet levee dev` reads a Host's host configuration and the user secrets its build names:** the variables prefixed
  `DOTNET_` (and `ASPNETCORE_`, for a Host on the Web SDK) are read beneath its settings files, as its default builder
  reads them, so `DOTNET_Postgres__Logins__reports__Host` names a server of its own. Its user secrets are those of the id
  MSBuild evaluates for it (`UserSecretsId`, set in its project, the app's Directory.Build.props or an import), the one
  the SDK compiles into the Host, read where the Host reads them.

## Levee.Identity
- **The dev provider's start check holds each options instance to what it was given:** a scheme's options built again
  (a request's snapshot beside the monitor's) are each checked against what the dev provider put in that instance, so
  neither is refused for the other.
- **The authentication service is decorated where it answers:** the last registration of it, by its place, even where
  one registration is in the collection twice.
