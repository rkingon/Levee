# Aggregates

<!-- guide: stub -->

## Levee decides

An aggregate is a root and its child rows, each in a table of its own, changed only through the root's methods and
versioned as one by Postgres's `xmin`, so two operations changing one aggregate at once can't both commit. A part with no
constraint of its own is a value on the root's row.

## You write

To be written: the root, its child rows and their mapping. Until then, [Postgres & RLS](postgres.md) has the shape.

## What holds it

To be written: LEVEE007 and LEVEE019, the [startup checks](reference/startup-checks.md) that refuse every other mapping,
and what the database guarantees.

## Your choice

To be written: where the aggregate's boundary is, which no analyzer can tell.

## Not here

To be written.
