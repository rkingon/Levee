---
bump: major
---

## Upgrading
- **A Host whose third-party resource offers an access word no line describes doesn't start:** describe each word a
  `.LeveeResource(...)` offers, once, in the Contracts project whose operations declare it,
  `[assembly: AccessWord("<your.access>", "<YourLine>")]` ([Sign-in](docs/sign-in.md#an-access-words-line)).
- **A `catalog.json` that describes its access words is read only by this release's CLI and later:** move the tool with
  the packages, as the scaffold pins them.

## Levee
- **`[assembly: AccessWord(word, description)]`:** an access word's one line, read by the consent page, `catalog.json`
  and OpenAPI, carried by every generated catalog and judged again as a catalog is made from its parts
  ([Sign-in](docs/sign-in.md#an-access-words-line)).

## Levee.Identity
- **The consent page shows each word by its line**, in place of its operations' summaries, and says how the client became
  known (its metadata document at its host, or registering itself) and that who runs it hasn't been verified; a request
  whose words its resource no longer offers or describes is asked again from the app.

## Levee.AspNetCore
- **`x-levee-access-description`:** an operation's access word's line, beside `x-levee-access` in OpenAPI.

## Levee.Cli
- **`catalog.json` publishes each served word's line as `access`:** `diff` and `check` list a line changed, never as
  breaking; `catalog merge` merges the lines word by word.

## Levee.Analyzers
- **LEVEE154, an access word is described once, where it's declared:** beside an operation of its word, once, in one line
  ([LEVEE154](docs/rules.md#levee154-an-access-word-is-described-once-where-its-declared)).

## Docs
- **[An access word described once](docs/decisions/an-access-word-described-once.md):** built.
