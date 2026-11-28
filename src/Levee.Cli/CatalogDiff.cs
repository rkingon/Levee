using View = Levee.Cli.CatalogCommand.OperationView;

namespace Levee.Cli;

/// <summary>One difference between the published catalog and the build's.</summary>
/// <param name="Operation">The operation it's in; null for what every operation shares (the refusals) or the file itself.</param>
/// <param name="Breaking">It strands a client built on the published catalog, or a job queued under it.</param>
/// <param name="Message">What changed; when it's breaking, whom that strands, then <c>Fix:</c> and the shape that keeps them.</param>
internal sealed record CatalogChange(string? Operation, bool Breaking, string Message);

/// <summary>
/// The published catalog against the build's, judged by what the wire does to a caller built on the published one and to
/// a job queued under it: a client sends every member it knows, and the platform refuses one it doesn't; a client skips an
/// answer's member it doesn't know, but refuses one missing that it requires, null where it was promised a value, and a
/// value it can't name, and so does the platform reading back an answer it kept (a key's replay, a process's recorded
/// step); a job keeps its input as the wire wrote it and runs its operation by name; and a client retries, and a job
/// repeats, by what the operation declared of its effects.
/// </summary>
internal static class CatalogDiff
{
    /// <summary>
    /// Every change, and when the build writes the catalog differently though nothing the wire carries changed (an order, a
    /// type's name), that too: the committed catalog is the published one only while it's exactly what the build writes.
    /// </summary>
    public static IReadOnlyList<CatalogChange> Of(string publishedText, string source, IReadOnlyList<View> built)
    {
        var changes = Between(CatalogFile.Parse(publishedText, source), built);
        return changes.Count == 0 && CatalogFile.Serialize(built) != publishedText.ReplaceLineEndings("\n")
            ? [new CatalogChange(null, false, $"{CatalogFile.Name} isn't what the build writes, though nothing a client or a job reads changed (an order, a type's name).")]
            : changes;
    }

    public static IReadOnlyList<CatalogChange> Between(IReadOnlyList<View> published, IReadOnlyList<View> built)
    {
        var changes = new List<CatalogChange>();
        var was = published.ToDictionary(o => o.Name, StringComparer.Ordinal);
        var now = built.ToDictionary(o => o.Name, StringComparer.Ordinal);
        var successors = new HashSet<string>(StringComparer.Ordinal);
        foreach (var old in published)
        {
            if (now.TryGetValue(old.Name, out var current))
            {
                Operation(old, current, changes);
            }
            // The same input type under a new name is the operation renamed: what it strands is the old name.
            else if (built.FirstOrDefault(o => !was.ContainsKey(o.Name) && !successors.Contains(o.Name) && o.Type == old.Type) is { } successor)
            {
                successors.Add(successor.Name);
                changes.Add(new(old.Name, true, $"renamed {successor.Name}. A client calls it by name, and a job queued for it runs it by name, so each fails. "
                    + $"Fix: keep {old.Name} beside {successor.Name}, each its own operation, until nothing calls it."));
            }
            else
            {
                changes.Add(new(old.Name, true, "removed. A client calls it by name, and a job queued for it runs it by name, so each fails. "
                    + "Fix: keep it, answering as it did, beside what replaces it, until nothing calls it."));
            }
        }
        changes.AddRange(built.Where(o => !was.ContainsKey(o.Name) && !successors.Contains(o.Name)).Select(o => new CatalogChange(o.Name, false, "added.")));
        Refusals(published.SelectMany(o => o.Refusals).ToHashSet(StringComparer.Ordinal), built.SelectMany(o => o.Refusals).ToHashSet(StringComparer.Ordinal), changes);
        return changes;
    }

    private static void Operation(View was, View now, List<CatalogChange> changes)
    {
        void Change(bool breaking, string message) => changes.Add(new(now.Name, breaking, message));
        if (was.Streams != now.Streams)
        {
            Change(true, (now.Streams ? "now a subscription, and was answered once" : "now answered once, and was a subscription")
                + ": a client sends the one and opens the other, so each fails. Fix: the new shape is an operation of its own, beside this one.");
        }
        if (was.Internal != now.Internal)
        {
            Change(now.Internal, now.Internal
                ? "now internal, so no client can call it. Fix: keep it public; what only the platform calls is an internal operation of its own."
                : "no longer internal: a client may call it.");
        }
        if (was.Access != now.Access)
        {
            Change(true, $"access is '{now.Access}', was '{was.Access}'. The access policy decides by it, so a caller it allowed may be refused, and so may a job one queued, "
                + $"authorized again as it runs. Fix: keep '{was.Access}' while its callers keep their access; other access is an operation of its own.");
        }
        if (was.Scope != now.Scope)
        {
            Change(true, $"scoped by {CatalogNames.Of(now.Scope)}, was {CatalogNames.Of(was.Scope)}. Whose rows a call sees, and where a queued job runs, move with it, so a call or a job "
                + "runs somewhere else or is refused. Fix: an operation of its own in the new scope, beside this one.");
        }
        if (was.Effects != now.Effects || was.Idempotency != now.Idempotency)
        {
            var declared = $"declares {Declared(now)}, was {Declared(was)}";
            Change(LessSafe(was, now), LessSafe(was, now)
                ? $"{declared}: a repeat is less safe than it promised, and a client retries it, and a job runs at least once, by that promise. "
                    + "Fix: an operation of its own for the new effects, beside this one."
                : $"{declared}: a repeat is at least as safe as it promised.");
        }
        if (was.Summary != now.Summary)
        {
            Change(false, "its summary changed.");
        }
        foreach (var code in was.Errors.Except(now.Errors, StringComparer.Ordinal))
        {
            Change(true, $"no longer declares {code}. A client that branches on it never takes that branch again, and the failure it named comes back as another. "
                + $"Fix: keep declaring {code} while anything fails with it.");
        }
        foreach (var code in now.Errors.Except(was.Errors, StringComparer.Ordinal))
        {
            Change(false, $"declares {code}: a client reads a code it doesn't know by its kind.");
        }
        var shapes = new Shapes(was, now, changes);
        shapes.Compare(new NamedRef(was.Type, false), new NamedRef(now.Type, false), input: true, "input");
        shapes.Compare(was.Result, now.Result, input: false, "result");
    }

    private static string Declared(View operation) =>
        $"{(operation.Effects == Effects.None ? "no effects" : CatalogNames.Of(operation.Effects))} ({CatalogNames.Of(operation.Idempotency)})";

    /// <summary>
    /// A client retries, and a job repeats, by what the operation said: from reads to a write, a write gaining the world
    /// outside (<c>External</c>), or its idempotency moving down from safe, idempotent, conflicts to none.
    /// </summary>
    private static bool LessSafe(View was, View now)
    {
        static bool Writes(Effects effects) => (effects & (Effects.Write | Effects.External)) != 0;
        static int Rank(Idempotency idempotency) => idempotency switch
        {
            Idempotency.Safe => 0,
            Idempotency.Idempotent => 1,
            Idempotency.Conflicts => 2,
            Idempotency.None => 3,
            _ => throw new ArgumentOutOfRangeException(nameof(idempotency), idempotency, "Levee declares no such idempotency."),
        };
        return !Writes(was.Effects) && Writes(now.Effects) || !was.Effects.HasFlag(Effects.External) && now.Effects.HasFlag(Effects.External)
            || Rank(now.Idempotency) > Rank(was.Idempotency);
    }

    private static void Refusals(HashSet<string> was, HashSet<string> now, List<CatalogChange> changes)
    {
        foreach (var code in was.Except(now).Order(StringComparer.Ordinal))
        {
            changes.Add(new(null, true, $"{code} is no longer a refusal. A client that branches on it never takes that branch again. "
                + $"Fix: keep {code} in the [Refuses] of the access policy or admission while it refuses with it."));
        }
        foreach (var code in now.Except(was).Order(StringComparer.Ordinal))
        {
            changes.Add(new(null, false, $"{code} is a new refusal: a client reads a code it doesn't know by its kind."));
        }
    }

    /// <summary>
    /// Two contracts' types, side by side, from where an operation reads them (<c>input</c>: sent by a caller, kept by a
    /// job) or writes them (<c>result</c>: read by a caller, and by the platform from what it kept). The same change strands
    /// one and not the other: a new enum value is taken from a caller, and can't be read in an answer by one that doesn't know
    /// it; a default changed is what a caller that leaves the member out is sent as, and never read in an answer, which writes
    /// every member.
    /// </summary>
    private sealed class Shapes(View was, View now, List<CatalogChange> changes)
    {
        private readonly HashSet<(string Was, string Now, bool Input)> _compared = [];

        private void Change(bool breaking, string message) => changes.Add(new(now.Name, breaking, message));

        public void Compare(TypeRef a, TypeRef b, bool input, string path)
        {
            if (a.Nullable != b.Nullable)
            {
                Nullability(a.Nullable, input, path);
            }
            switch (Resolve(a, was), Resolve(b, now))
            {
                case (ValueShape x, ValueShape y):
                    Value(x, y, input, path);
                    break;
                case (ValueShape x, ScalarRef y):
                    Value(x, new ValueShape(y with { Nullable = false }, null, null), input, path);
                    break;
                case (ScalarRef x, ValueShape y):
                    Value(new ValueShape(x with { Nullable = false }, null, null), y, input, path);
                    break;
                case (ScalarRef x, ScalarRef y) when x.Name == y.Name:
                    break;
                case (ListRef x, ListRef y):
                    Compare(x.Item, y.Item, input, path + "[]");
                    break;
                case (MapRef x, MapRef y):
                    Compare(x.Key, y.Key, input, path + "{key}");
                    Compare(x.Value, y.Value, input, path + "{}");
                    break;
                case (RecordShape x, RecordShape y):
                    if (First(a, b, input))
                    {
                        Members(x, y, input, path);
                    }
                    break;
                case (EnumShape x, EnumShape y):
                    if (First(a, b, input))
                    {
                        Values(x, y, input, path);
                    }
                    break;
                case (ChoiceShape x, ChoiceShape y):
                    if (First(a, b, input))
                    {
                        Cases(x, y, input, path);
                    }
                    break;
                default:
                    Change(true, $"{path} is {b with { Nullable = false }}, was {a with { Nullable = false }}, and a client built on {CatalogFile.Name} "
                        + $"{(input ? "sends" : "reads")} the old one. Fix: keep it; a new type is a member of its own, beside it.");
                    break;
            }
        }

        /// <summary>A named type is what its operation's types describe; anything else is itself.</summary>
        private static object Resolve(TypeRef type, View operation) => type is NamedRef named ? operation.Types[named.Name] : type;

        /// <summary>Each pair of named types compared once from each side, so a record that holds itself ends.</summary>
        private bool First(TypeRef a, TypeRef b, bool input) => _compared.Add((((NamedRef)a).Name, ((NamedRef)b).Name, input));

        private void Nullability(bool wasNullable, bool input, string path)
        {
            if (input)
            {
                Change(wasNullable, wasNullable
                    ? $"{path} no longer takes null, so a caller that sends null, or a job queued with it, is refused. Fix: keep it nullable."
                    : $"{path} now takes null.");
            }
            else
            {
                Change(!wasNullable, wasNullable
                    ? $"{path} is never null now."
                    : $"{path} may now be null, which a client built on {CatalogFile.Name} refuses. Fix: keep answering a value; what isn't there is a value of the contract's own (an empty list, a case of a choice).");
            }
        }

        private void Members(RecordShape x, RecordShape y, bool input, string path)
        {
            // The wire reads a name whatever its case.
            var after = y.Members.GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var before = x.Members.Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var member in x.Members)
            {
                if (!after.TryGetValue(member.Name, out var current))
                {
                    var gone = $"{path}.{member.Name}";
                    if (input)
                    {
                        Change(true, $"{gone} is gone, and the wire refuses a member it doesn't know: a caller sends every member it knows, and a job keeps every member "
                            + "it was queued with, so each is refused. Fix: keep it, unused if need be, until nothing sends it.");
                    }
                    else
                    {
                        Change(member.Required, member.Required
                            ? $"{gone} is gone, and a client built on {CatalogFile.Name} requires it, so it can't read the answer. Fix: keep answering it."
                            : $"{gone} is gone: a client fills in its default.");
                    }
                    continue;
                }
                var at = $"{path}.{current.Name}";
                if (member.Required != current.Required)
                {
                    if (input)
                    {
                        Change(current.Required, current.Required
                            ? $"{at} is now required, so a caller that leaves it out, as its default allowed, is refused. Fix: keep its default."
                            : $"{at} now has a default.");
                    }
                    else
                    {
                        Change(false, $"{at} {(current.Required ? "no longer has" : "now has")} a default: an answer writes every member, so a client reads it either way.");
                    }
                }
                else if (member.Default != current.Default)
                {
                    Change(input, input
                        ? $"{at} defaults to {current.Default}, was {member.Default}, so a caller that leaves it out, as before, is sent as something else. "
                            + $"Fix: keep defaulting to {member.Default}; another default is a member of its own."
                        : $"{at} defaults to {current.Default}, was {member.Default}: an answer writes every member, so its default is never read.");
                }
                Compare(member.Type, current.Type, input, at);
            }
            foreach (var added in y.Members.Where(m => !before.Contains(m.Name)))
            {
                var at = $"{path}.{added.Name}";
                if (input)
                {
                    Change(added.Required, added.Required
                        ? $"{at} is new and required, so a caller that doesn't send it, and a job queued without it, is refused. "
                            + "Fix: give it a default (a positional parameter with = ...), so what was sent before still reads."
                        : $"{at} is new, with a default.");
                }
                else
                {
                    Change(added.Required, added.Required
                        ? $"{at} is new and required, so an answer the platform kept before it (a key's replay, a process's recorded step) is read back "
                            + "without it, and refused. Fix: give it a default (a positional parameter with = ...), so what was kept before still reads."
                        : $"{at} is new, with a default: a client skips an answer's member it doesn't know, and an answer kept before it reads it as its default.");
                }
            }
        }

        private void Values(EnumShape x, EnumShape y, bool input, string path)
        {
            foreach (var value in x.Values.Except(y.Values, StringComparer.Ordinal))
            {
                Change(input, input
                    ? $"{path} no longer takes {value}, so a caller that sends it, or a job queued with it, is refused. Fix: keep {value}."
                    : $"{path} is never {value} now.");
            }
            foreach (var value in y.Values.Except(x.Values, StringComparer.Ordinal))
            {
                Change(!input, input
                    ? $"{path} takes {value}."
                    : $"{path} may now be {value}, which a client built on {CatalogFile.Name} can't read. "
                        + "Fix: every client first takes a contract that has it; then record it.");
            }
        }

        private void Cases(ChoiceShape x, ChoiceShape y, bool input, string path)
        {
            var after = y.Cases.ToDictionary(c => c.Discriminator);
            foreach (var choice in x.Cases)
            {
                if (after.TryGetValue(choice.Discriminator, out var current))
                {
                    Compare(choice.Type, current.Type, input, $"{path}({choice.Discriminator})");
                    continue;
                }
                Change(input, input
                    ? $"{path} no longer takes its {choice.Discriminator} case, so a caller that sends it, or a job queued with it, is refused. Fix: keep the case."
                    : $"{path} is never its {choice.Discriminator} case now.");
            }
            foreach (var added in y.Cases.Where(c => !x.Cases.Any(o => o.Discriminator == c.Discriminator)))
            {
                Change(!input, input
                    ? $"{path} takes a {added.Discriminator} case."
                    : $"{path} may now be its {added.Discriminator} case, which a client built on {CatalogFile.Name} can't read. "
                        + "Fix: every client first takes a contract that has it; then record it.");
            }
        }

        /// <summary>
        /// A value object is the scalar its converter writes, and what it promises of it: a type's name isn't on the wire, but
        /// a format or a pattern is the converter's to hold, which the diff can't see either way.
        /// </summary>
        private void Value(ValueShape x, ValueShape y, bool input, string path)
        {
            Compare(x.Wire, y.Wire, input, path);
            foreach (var (what, before, after) in new[] { ("format", x.Format, y.Format), ("pattern", x.Pattern, y.Pattern) }.Where(p => p.Item2 != p.Item3))
            {
                Change(true, $"{path}'s {what} is {Quoted(after)}, was {Quoted(before)}, and its converter holds it to it, so a value "
                    + $"{(input ? "a caller sends" : "a client reads")} may be refused. Fix: keep the {what}; a value held to another is a type of its own.");
            }
        }

        private static string Quoted(string? value) => value is null ? "none" : $"'{value}'";
    }
}
