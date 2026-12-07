---
bump: minor
---

## Levee
- **`[Unit("cent")]` on a value object written as a number** counts it wherever a contract carries it: published once in
  `catalog.json`, on its type beside its scalar, and held by `dotnet levee diff` at every member, list item and result
  that carries it ([decision](docs/decisions/a-unit-on-a-value-objects-type.md)).
- **`[property: Unit("USD")]` on a list of numbers** counts its items, published on the member as a number's
  ([decision](docs/decisions/a-unit-on-a-lists-items.md)).

## Levee.Cli
- **`dotnet levee diff` holds a number's unit wherever it's said:** at a list's items (`amounts[]`) and at every place a
  value object's type is carried; where it's said (the member, or the type) is no change. A catalog whose member and
  value object disagree on a unit is refused.

## Levee.Analyzers
- **LEVEE104 and LEVEE119 take a `[Unit]` on a list of numbers and on a numeric value object**, and refuse one on a value
  object not written as a number, on a record's type, naming nothing (`null` too), or a member's that disagrees with its
  value object's.

## Docs
- [Value objects](docs/value-objects.md#on-the-wire) and [Product events](docs/events.md#in-the-catalog) show a unit on a
  list and on a value object's type, and where the catalog publishes each.
