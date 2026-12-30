---
status: built
release: 0.32.0
from: a trial
---

# A whole number searched as words

A `smallint`, `integer` or `bigint` column (a model year, a stock number kept as a number), nullable or a value converted to
one, is searched as words: its digits, cast to text by the generation's code, so `22890` is found by `22890` and `22-890`. An
enum stored as a number, a decimal, a date, a flag, and a whole number as an identifier are refused as the model is built,
each with its fix. A searched column changed from text to a number, or back, is named by a Host's start, and its declaration
replayed makes its words again.

**Why:** a number an app keeps as a number is still what a person types to find the row, and a column of the app's own holding
it as text would drift from it. An enum's number is no word anyone types, and a decimal's or a date's text is one format of
many a person might type; an identifier is matched as text, whole. A column's type changed in place rewrites its rows with no
trigger, so the words kept from its old text would go on finding what the row no longer holds.

Not taken:
- **Decimals and dates as words:** `19.99`, `19,99` and `$19.99`, or `2024-03-05` and `3/5/24`, would each need its own
  normalisation, which is the app's to choose: a text property of its own, searched as words.
