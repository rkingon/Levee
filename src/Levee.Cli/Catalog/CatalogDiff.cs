using System.Text.Json.Serialization;
using Catalog = Levee.Cli.CatalogCommand.CatalogView;
using EventView = Levee.Cli.CatalogCommand.EventView;
using ProcessView = Levee.Cli.CatalogCommand.ProcessView;
using View = Levee.Cli.CatalogCommand.OperationView;

namespace Levee.Cli;

/// <summary>One difference between the published catalog and the build's.</summary>
/// <param name="Operation">The operation it's in; null for what every operation shares (the refusals), an event's, or the file itself.</param>
/// <param name="Breaking">Some reader can't read what some writer wrote: a client built on the published catalog, a job queued under it, or an answer the platform kept.</param>
/// <param name="Message">What changed; when it's breaking, whom that strands, then <c>Fix:</c> and the shape that keeps them.</param>
/// <param name="Event">The product event the app declares it's in, by name; null, and not written, for anything else.</param>
/// <param name="Untested">What a test asserted that none does now: no client stranded, but nothing holds it; written only when it is.</param>
/// <param name="Process">The process whose job keeps it, by what a queued job names it; null, and not written, for anything else.</param>
/// <param name="Meter">The meter it's of, by name; null, and not written, for anything else.</param>
internal sealed record CatalogChange(string? Operation, bool Breaking, string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Event = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Untested = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Process = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Meter = null);

/// <summary>
/// The published catalog against the build's. An operation's name, access, scope and effects are what a caller and a job
/// call it by, and its version precondition what refuses a client's stale edit; its input and result are what's written
/// on one side of the deploy and read on the other, judged by <see cref="Exchange"/>. A product event's name is what a report downstream is keyed by, and its members are written by
/// the platform and read downstream, as an operation's result is.
/// </summary>
internal static class CatalogDiff
{
    /// <summary>
    /// Every change, and when the build writes the catalog differently though nothing the wire carries changed (an order, a
    /// type's name), that too: the committed catalog is the published one only while it's exactly what the build writes.
    /// Against the scaffold's catalog, which no client or job was built on, the build's is one change, and strands no one.
    /// </summary>
    public static IReadOnlyList<CatalogChange> Of(string publishedText, string source, Catalog built)
    {
        if (NewApp.Scaffolded(publishedText) && CatalogFile.Serialize(built) != Files.Lf(publishedText))
        {
            // Stranding no one, but a test the scaffold wrote deleted is still a test deleted.
            var untested = new List<CatalogChange>();
            Tested(CatalogFile.Parse(publishedText, source), built, untested);
            return [new CatalogChange(null, false, $"{CatalogFile.Name} is the one dotnet levee new wrote, which no client or job was built on, so nothing the build changes "
                + "from it strands anyone: the build's catalog is the first published."), .. untested.Where(c => c.Untested)];
        }
        var changes = Between(CatalogFile.Parse(publishedText, source), built);
        return changes.Count == 0 && CatalogFile.Serialize(built) != Files.Lf(publishedText)
            ? [new CatalogChange(null, false, $"{CatalogFile.Name} isn't what the build writes, though nothing a client or a job reads changed (an order, a type's name).")]
            : changes;
    }

    public static IReadOnlyList<CatalogChange> Between(Catalog published, Catalog built)
    {
        var changes = Between(published.Operations, built.Operations);
        Events(published.Events, built.Events, changes);
        Processes(published.Processes, built.Processes, changes);
        Access(published.Access, built.Access, changes);
        Meters(published.Meters, built.Meters, changes);
        Tested(published, built, changes);
        return changes;
    }

    /// <summary>
    /// A meter, by name: what a report downstream and the <c>levee.usage</c> metric are keyed by, its unit what its quantities
    /// mean. One gone or renamed strands a report keyed by it, and one whose unit changed sums two units under one name; whether
    /// it's recorded is the adapter's choice, strands no one, and is said.
    /// </summary>
    private static void Meters(IReadOnlyList<CatalogCommand.MeterView> published, IReadOnlyList<CatalogCommand.MeterView> built, List<CatalogChange> changes)
    {
        var now = built.ToDictionary(m => m.Name, StringComparer.Ordinal);
        foreach (var was in published)
        {
            void Change(bool breaking, string message) => changes.Add(new(null, breaking, $"The meter {was.Name}: {message}", Meter: was.Name));
            if (!now.TryGetValue(was.Name, out var current))
            {
                Change(true, "removed. A report downstream keyed by it, and its levee.usage series, stop counting it. "
                    + $"Fix: keep declaring it, [Meter(\"{was.Name}\", \"{was.Unit}\")], on the adapter that reports it, until nothing downstream reads it.");
            }
            else if (current.Unit != was.Unit)
            {
                Change(true, $"its unit is {current.Unit} now, was {was.Unit}. A report downstream sums both under one name. "
                    + $"Fix: keep its unit, [Meter(\"{was.Name}\", \"{was.Unit}\")], and declare the new unit's quantities as a meter of their own.");
            }
            else if (current.Recorded != was.Recorded)
            {
                Change(false, current.Recorded ? "recorded now: each report is a durable record from this deploy on." : "no longer recorded: reports from this deploy on are observed alone, and IUsageRecords reads none of them.");
            }
        }
        changes.AddRange(built.Where(m => !published.Any(p => p.Name == m.Name)).Select(m => new CatalogChange(null, false, $"The meter {m.Name}: added.", Meter: m.Name)));
    }

    /// <summary>An access word's line, which a person reads before they consent: what it says strands no client or job.</summary>
    private static void Access(IReadOnlyDictionary<string, string> was, IReadOnlyDictionary<string, string> now, List<CatalogChange> changes)
    {
        foreach (var word in was.Keys.Union(now.Keys).Order(StringComparer.Ordinal))
        {
            var (before, after) = (was.GetValueOrDefault(word), now.GetValueOrDefault(word));
            if (before != after)
            {
                changes.Add(new(null, false, before is null ? $"the access word '{word}' is described: \"{after}\"."
                    : after is null ? $"the access word '{word}' is no longer described (it was \"{before}\")."
                    : $"the access word '{word}' is described as \"{after}\", was \"{before}\"."));
            }
        }
    }

    /// <summary>
    /// What the app's tests assert, published against built, when the build read its tests (a composition root's project): an
    /// outcome a test asserted that's still declared and none asserts now is coverage dropped, the change this exists to
    /// catch, whatever deleted it (a test, a test project, every one of them). One newly asserted is a change too, recorded
    /// as any is. A vendor's status can be judged only against a build whose adapters say what they map.
    /// </summary>
    private static void Tested(Catalog published, Catalog built, List<CatalogChange> changes)
    {
        if (built.Tested is not { } now)
        {
            return;
        }
        var was = published.Tested ?? new(new Dictionary<string, CatalogCommand.OperationTested>(), new Dictionary<string, IReadOnlyList<int>>());
        var declared = built.Operations.ToDictionary(o => o.Name, StringComparer.Ordinal);
        foreach (var (name, before) in was.Operations)
        {
            if (!declared.TryGetValue(name, out var op))
            {
                continue;
            }
            var after = now.Operations.GetValueOrDefault(name);
            if (before.Sent && after?.Sent != true)
            {
                changes.Add(new(name, false, $"no test sends it through the dispatcher now, as one did. Fix: send {Short(op.Type)} in a test again, and assert what it answers.",
                    Untested: true));
            }
            foreach (var code in before.Codes.Where(c => op.Errors.Contains(c, StringComparer.Ordinal) && after?.Codes.Contains(c, StringComparer.Ordinal) != true))
            {
                changes.Add(new(name, false, $"no test asserts it fails with {code} now, as one did. Fix: assert it again, Outcomes.Failed(<yourSend>, ErrorKind.<YourKind>, \"{code}\"), "
                    + $"on the result of sending {Short(op.Type)}.", Untested: true));
            }
        }
        var mapped = built.Maps.Select(m => (m.Provider, m.Status)).ToHashSet();
        foreach (var (provider, statuses) in was.Vendors)
        {
            foreach (var status in statuses.Where(s => now.Vendors.GetValueOrDefault(provider)?.Contains(s) != true))
            {
                if (mapped.Contains((provider, status)))
                {
                    changes.Add(new(null, false, $"{provider}'s {status}: no test answers it on {provider}'s wire now, as one did. Fix: answer it again, "
                        + $"<yourWire>.Answers((HttpStatusCode){status}), on the wire AddLeveeVendorWire(\"{provider}\") returned.", Untested: true));
                }
                else if (built.Unmapped.Count > 0)
                {
                    changes.Add(new(null, false, $"{provider}'s {status}: a test answered it, and whether one still must can't be said: {string.Join(", ", built.Unmapped)} "
                        + "was built before Levee published what its vendor actions read. Fix: build it with this version of Levee, then compare again.", Untested: true));
                }
            }
        }
        foreach (var (name, after) in now.Operations)
        {
            var before = was.Operations.GetValueOrDefault(name);
            if (after.Sent && before?.Sent != true)
            {
                changes.Add(new(name, false, "a test sends it through the dispatcher now."));
            }
            foreach (var code in after.Codes.Where(c => before?.Codes.Contains(c, StringComparer.Ordinal) != true))
            {
                changes.Add(new(name, false, $"a test asserts it fails with {code} now."));
            }
        }
        foreach (var (provider, statuses) in now.Vendors)
        {
            foreach (var status in statuses.Where(s => was.Vendors.GetValueOrDefault(provider)?.Contains(s) != true))
            {
                changes.Add(new(null, false, $"{provider}'s {status}: a test answers it on {provider}'s wire now."));
            }
        }
    }

    private static string Short(string type) => type[(type.LastIndexOf('.') + 1)..];

    private static List<CatalogChange> Between(IReadOnlyList<View> published, IReadOnlyList<View> built)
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
            // LEVEE261 refuses an app's own word beginning levee., so the old one can't be kept: the rename is the fix, granted as the old was.
            var reserved = now.Module is null && (was.Access == "levee" || was.Access.StartsWith("levee.", StringComparison.Ordinal));
            Change(true, $"access is '{now.Access}', was '{was.Access}'. The access policy decides by it, so a caller it allowed may be refused, and so may a job one queued, "
                + "authorized again as it runs. " + (reserved
                    ? $"'{was.Access}' is a word of Levee's own modules, which LEVEE261 refuses the app, so it isn't kept. Fix: keep the app's own '{now.Access}', "
                        + $"granted in the access policy wherever '{was.Access}' was, in the same deploy, and give '{now.Access}' to each key, client and consent that held '{was.Access}'."
                    : $"Fix: keep '{was.Access}' while its callers keep their access; other access is an operation of its own."));
        }
        if (was.Scope != now.Scope)
        {
            Change(true, $"scoped by {CatalogNames.Of(now.Scope)}, was {CatalogNames.Of(was.Scope)}. Whose rows a call sees, and where a queued job runs, move with it, so a call or a job "
                + "runs somewhere else or is refused. Fix: an operation of its own in the new scope, beside this one.");
        }
        if (was.Holders != now.Holders)
        {
            Change(true, (was.Holders, now.Holders) switch
            {
                (_, Holders.Any) => "now reaches every holder's rows in its scope (Holders = Holders.Any), and reached its caller's holder's: a caller holding one is refused it now. "
                    + "Fix: an operation of its own that reaches every holder, beside this one.",
                (_, Holders.Consent) => "now consents for the holder its input names (Holders = Holders.Consent), refused to a caller that holds one, and "
                    + $"{(was.Holders == Holders.Any ? "reached every holder's rows" : "reached its caller's holder's")}: a caller that sent it before is refused it now. "
                    + "Fix: a consent for a holder of its own, beside this one.",
                (Holders.Consent, _) => "no longer consents for the holder its input names (Holders = Holders.Consent): a person's consent for an agent begun before "
                    + "is finished by no caller now. Fix: keep Holders = Holders.Consent; an operation of its own for the rest, beside this one.",
                _ => "now reaches its caller's holder's rows alone, and reached every holder's (Holders = Holders.Any): a caller that managed every holder's "
                    + "rows through it sees none held now. Fix: keep Holders = Holders.Any; an operation of its own for one holder's, beside this one.",
            });
        }
        if (was.Effects != now.Effects || was.Idempotency != now.Idempotency)
        {
            var declared = $"declares {Declared(now)}, was {Declared(was)}";
            Change(LessSafe(was, now), LessSafe(was, now)
                ? $"{declared}: a repeat is less safe than it promised, and a client retries it, and a job runs at least once, by that promise. "
                    + "Fix: an operation of its own for the new effects, beside this one."
                : $"{declared}: a repeat is at least as safe as it promised.");
        }
        if (was.Versioned != now.Versioned)
        {
            Change(was.Versioned, was.Versioned
                ? "no longer held to the version its caller saw (IVersionedOperation). A client built on it sends the version its reader saw so a stale edit is refused "
                    + $"store.stale; now a stale edit is applied over the one it never saw. Fix: keep {now.Type} an IVersionedOperation<YourRootId>, its ExpectedVersion "
                    + "the version the caller saw; an edit not held to one is an operation of its own, beside this one."
                : "now held to the version its caller saw (IVersionedOperation): a stale edit is refused store.stale, which a client reads by its kind.");
        }
        if (was.Joins != now.Joins)
        {
            Change(true, $"joins its caller to its partition as {CatalogNames.Of(now.Joins)}, was {CatalogNames.Of(was.Joins)}: who may run it, and what it makes of the partition's "
                + "members, move with it, so a caller is refused, or made a member it wasn't. Fix: an operation of its own for the new join, beside this one.");
        }
        if (was.Module != now.Module)
        {
            Change(now.Module is not null, now.Module is not null
                ? $"now Levee's module {now.Module}'s, the platform's staff's alone, and was {(was.Module is null ? "the app's" : $"Levee's module {was.Module}'s")}: "
                    + "every caller but staff is refused it. Fix: keep it where it was; a module's is beside it, named levee.<module>.<verb>."
                : $"no longer Levee's module {was.Module}'s: the app's policy alone decides it, for every caller.");
        }
        if (was.Destructive != now.Destructive)
        {
            Change(now.Destructive, now.Destructive
                ? "now destructive: each call runs only once a person approved it, so a client that sent it alone is refused approval.required. "
                    + "Fix: keep it as it was; what a person approves is an operation of its own, beside this one."
                : "no longer destructive: a call runs without a person's approval.");
        }
        if (was.EndsPartition != now.EndsPartition)
        {
            Change(was.EndsPartition, was.EndsPartition
                ? "no longer ends its partition: a client that sends it to close an account or a tenant has it refused, and the partition stays. "
                    + "Fix: keep EndsPartition = true on it; a write that doesn't end it is an operation of its own, beside this one."
                : "now may end its partition: a call ends it, where its handler does.");
        }
        if (was.Summary != now.Summary)
        {
            Change(false, "its summary changed.");
        }
        if (was.Event is null && now.Event is { Name: null } && now.Internal && Levee.Declared.ReadOnly(now.Effects))
        {
            // An internal read an event only by default before, never marked one: the platform's own read, on every request, which
            // no report counts as something a caller did. One that was marked, renamed or not, is held as any event's removal.
            Change(false, $"is no product event now, was '{was.EventName}': it's an internal read, which the platform sends itself. A drain that wants it "
                + $"marks it, [ProductEvent] on {now.Type}.");
        }
        else if (was.EventName != now.EventName)
        {
            // Downstream was keyed by the old name; an event that was none stranded no one.
            Change(was.EventName is not null, (was.EventName, now.EventName) switch
            {
                (null, var named) => $"is a product event now, '{named}'.",
                (var named, null) => $"is no product event now (Ignore = true), was '{named}'. A report downstream keyed by it stops counting it, and a receiver acting "
                    + $"on it is never sent it again. Fix: keep it an event, '{named}'; a drain that doesn't want it leaves it out of its filter.",
                var (before, after) => $"its product event is '{after}' now, was '{before}'. A report downstream is keyed by the name, so it stops counting '{before}' "
                    + $"and counts '{after}' as another event. Fix: keep its name, [ProductEvent(\"{before}\")] on {now.Type}.",
            });
        }
        // A subscription keeps nothing under a key, and one that became one or stopped being one is broken already, above.
        if (was.Streams == now.Streams)
        {
            Kept(was, now, Change);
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
        // A write a process may send is keyed, sent from a step, by its input's value: one its rerun builds otherwise is another write.
        var keyed = !Levee.Declared.ReadOnly(was.Effects) && Levee.Declared.KeptByStep(was.Effects, was.Idempotency, was.Streams);
        new Shapes(was.Types, now.Types, Exchange.OfInput(was), Change, keyed).Compare(new NamedRef(was.Type, false), new NamedRef(now.Type, false), "input");
        new Shapes(was.Types, now.Types, Exchange.OfResult(was), Change).Compare(was.Result, now.Result, "result");
    }

    /// <summary>
    /// The app's own events, by name: what a report downstream is keyed by, so one gone or renamed strands it. The same record
    /// under a new name is the event renamed. Its members are judged as an operation's result is (<see cref="Exchange.OfEvent"/>).
    /// </summary>
    private static void Events(IReadOnlyList<EventView> published, IReadOnlyList<EventView> built, List<CatalogChange> changes)
    {
        var was = published.ToDictionary(e => e.Name, StringComparer.Ordinal);
        var now = built.ToDictionary(e => e.Name, StringComparer.Ordinal);
        var successors = new HashSet<string>(StringComparer.Ordinal);
        foreach (var old in published)
        {
            void Change(bool breaking, string message) => changes.Add(new(null, breaking, message, old.Name));
            if (now.TryGetValue(old.Name, out var current))
            {
                new Shapes(old.Types, current.Types, Exchange.OfEvent(), Change).Compare(new NamedRef(old.Type, false), new NamedRef(current.Type, false), "properties");
            }
            else if (built.FirstOrDefault(e => !was.ContainsKey(e.Name) && !successors.Contains(e.Name) && e.Type == old.Type) is { } successor)
            {
                successors.Add(successor.Name);
                Change(true, $"renamed '{successor.Name}'. A report downstream is keyed by the name, so it stops counting '{old.Name}' and counts '{successor.Name}' "
                    + $"as another event. Fix: keep its name, [ProductEvent(\"{old.Name}\")] on {old.Type}.");
            }
            else
            {
                Change(true, "removed. A report downstream keyed by it stops counting it, and a receiver acting on it is never sent it again. "
                    + "Fix: keep declaring it, tracked where it was, until nothing downstream reads it.");
            }
        }
        changes.AddRange(built.Where(e => !was.ContainsKey(e.Name) && !successors.Contains(e.Name)).Select(e => new CatalogChange(null, false, "added.", e.Name)));
    }

    /// <summary>
    /// What a process's job keeps, by what a queued job names it: its input, read strictly by every run, and each step's
    /// recorded result, read tolerantly by a run that resumes past it (<see cref="Exchange.OfProcess"/>). A process gone, or
    /// its input's type renamed, cancels every run still queued. A step gone leaves what it recorded unread, unless its name
    /// is computed: then a run in flight may still read it under a name the build can't see, so it's held as its result.
    /// </summary>
    private static void Processes(IReadOnlyList<ProcessView> published, IReadOnlyList<ProcessView> built, List<CatalogChange> changes)
    {
        var now = built.ToDictionary(p => p.Name, StringComparer.Ordinal);
        foreach (var old in published)
        {
            void Change(bool breaking, string message) => changes.Add(new(null, breaking, message, Process: old.Name));
            if (!now.TryGetValue(old.Name, out var current))
            {
                Change(true, $"removed, or its input renamed. A run still queued names it by its input's type, and is cancelled. Fix: keep {old.Input} "
                    + "and an IProcess of it until no run of it is queued; a new input is a process of its own.");
                continue;
            }
            new Shapes(old.Types, current.Types, Exchange.OfProcess(step: false), Change).Compare(old.Input, current.Input, "input");
            var steps = current.Steps.ToList();
            foreach (var step in old.Steps)
            {
                var match = steps.FirstOrDefault(s => step.Name is not null ? s.Name == step.Name : s.Name is null && s.Result.ToString() == step.Result.ToString());
                if (match is null)
                {
                    Change(step.Name is null, step.Name is null
                        ? $"a step whose name is computed, recording {step.Result}, is gone or records another type now: a run in flight may still read what it recorded "
                            + $"under a name the build can't see. Fix: keep its result {step.Result}; another result is a step of its own, under a name of its own."
                        : $"step '{step.Name}' is gone: what it recorded is never read again.");
                    continue;
                }
                steps.Remove(match);
                new Shapes(old.Types, current.Types, Exchange.OfProcess(step: true), Change)
                    .Compare(step.Result, match.Result, step.Name is null ? "a computed step's result" : $"step '{step.Name}'");
            }
            foreach (var added in steps)
            {
                Change(false, added.Name is null ? $"a step whose name is computed records {added.Result} now." : $"step '{added.Name}' is new.");
            }
        }
        var was = published.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        changes.AddRange(built.Where(p => !was.Contains(p.Name)).Select(p => new CatalogChange(null, false, "added.", Process: p.Name)));
    }

    /// <summary>
    /// A key's retry is answered what was kept only while a key keeps the answer (<see cref="Levee.Declared.KeptByKey"/>): a
    /// write's whose result can carry no secret. Kept no longer, for either, what was kept is never read again, and a caller
    /// retrying under its key to learn its answer is answered otherwise.
    /// </summary>
    private static void Kept(View was, View now, Action<bool, string> change)
    {
        var before = Levee.Declared.KeptByKey(was.Effects, was.Streams, was.Replayable);
        var after = Levee.Declared.KeptByKey(now.Effects, now.Streams, now.Replayable);
        var secret = was.Replayable == now.Replayable ? null : now.Replayable ? "its result carries no [Secret] now" : "its result may carry a [Secret] now";
        // Kept as it was, or kept now: what changed strands no one (a read become a write is told by its effects, above).
        if (!before || after)
        {
            if (secret is not null)
            {
                change(false, after ? $"{secret}: a write retried under its key is answered what was kept." : $"{secret}; a key keeps nothing of a read's either way.");
            }
            return;
        }
        var lostToSecret = !now.Replayable && was.Replayable;
        var kept = Exchange.OfResult(was).First(e => e.Replay);
        change(true, (lostToSecret
                ? "its result may carry a [Secret] now, so what it answers isn't kept, and a write retried under its key is refused idempotency.replayed"
                : "it's a read now, whose key is ignored, so a retry under its key runs it again rather than answering what it did")
            + $": {kept.Who} is never read again, so a caller retrying to learn its answer is answered otherwise. Fix: "
            + (lostToSecret
                ? "keep the secret out of this result, answered once by an operation of its own that issues it."
                : "keep it a write, its answer kept under its key; what only reads is an operation of its own."));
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
    /// One way a contract crosses the deploy: something written on one side, built on one catalog, read on the other. Every
    /// classification of a change to an input or a result is whether each of its exchanges still reads what it's written.
    /// </summary>
    /// <param name="Who">Who's stranded when it doesn't.</param>
    /// <param name="WrittenBefore">The writer is built on the published catalog and the reader on the build's; else the reverse.</param>
    /// <param name="Tolerant">The reader skips a member it doesn't know (<c>LeveeJson.Answers</c>); else it refuses one.</param>
    /// <param name="LeavesOut">The writer may be without a member that has a default: a caller may leave it out, and what the
    /// platform stored may have been written before the member was, since a queued job, a key's answer or a step outlives a
    /// release, so any older writer may still be read. An answer written now writes every member.</param>
    /// <param name="Replay">The writer is the platform keeping a write's answer under its key, for a retry under the key to read.</param>
    /// <param name="Stored">The writer is what the platform stored to read later: a job queued, an answer a key or a step kept.</param>
    private sealed record Exchange(string Who, bool WrittenBefore, bool Tolerant, bool LeavesOut, bool Replay = false, bool Stored = false)
    {
        /// <summary>
        /// What's sent: by a caller built on the published catalog, which may leave out what has a default; and stored by a job
        /// queued under it or any release before. The platform reads both strictly. Only what a job may run is queued
        /// (<see cref="Queued"/>); an internal operation has no caller outside the build.
        /// </summary>
        public static Exchange[] OfInput(View was) => Of(
            was.Internal ? null : new Exchange($"a caller built on {CatalogFile.Name}", WrittenBefore: true, Tolerant: false, LeavesOut: true),
            Queued.Refusal(was.Name, was.Idempotency, was.Streams) is null
                ? new Exchange($"a job queued under {CatalogFile.Name}", WrittenBefore: true, Tolerant: false, LeavesOut: true, Stored: true)
                : null);

        /// <summary>
        /// What's answered: read by a client built on the published catalog, from the build's platform; and what the published
        /// platform kept, read by the build's: a write's answer under its key, and a process's recorded step, each only where
        /// the platform keeps one (<see cref="Levee.Declared"/>). All read tolerantly. An answer written now writes every member;
        /// one kept may be from before a member with a default was added. An internal operation answers no client.
        /// </summary>
        public static Exchange[] OfResult(View was) => Of(
            was.Internal ? null : new Exchange($"a client built on {CatalogFile.Name}", WrittenBefore: false, Tolerant: true, LeavesOut: false),
            Levee.Declared.KeptByKey(was.Effects, was.Streams, was.Replayable)
                ? new Exchange("an answer kept under its key before (a retry's replay)", WrittenBefore: true, Tolerant: true, LeavesOut: true, Replay: true, Stored: true)
                : null,
            Levee.Declared.KeptByStep(was.Effects, was.Idempotency, was.Streams)
                ? new Exchange("an answer a process's step recorded before", WrittenBefore: true, Tolerant: true, LeavesOut: true, Stored: true)
                : null);

        /// <summary>
        /// A product event the app declares: written by the build's platform and read downstream by what was built on the
        /// published catalog; and kept in the audit by the published platform, or any before, then delivered after the deploy
        /// (a drain behind, or one reading from the beginning) to what reads it now. Each read tolerantly, as a client reads an answer.
        /// </summary>
        public static Exchange[] OfEvent() =>
        [
            new($"a reader downstream built on {CatalogFile.Name}", WrittenBefore: false, Tolerant: true, LeavesOut: false),
            new("an event the audit kept before (delivered after the deploy)", WrittenBefore: true, Tolerant: true, LeavesOut: true, Stored: true),
        ];

        /// <summary>
        /// What a process's job keeps, written by the published platform (or any before) and read by the build's as a run goes
        /// on after the deploy: its input strictly, a step's recorded result tolerantly, either written before a member with a
        /// default was added.
        /// </summary>
        public static Exchange[] OfProcess(bool step) =>
        [
            step
                ? new("a step a run recorded before the deploy", WrittenBefore: true, Tolerant: true, LeavesOut: true, Stored: true)
                : new("a run queued before the deploy", WrittenBefore: true, Tolerant: false, LeavesOut: true, Stored: true),
        ];

        private static Exchange[] Of(params Exchange?[] exchanges) => [.. exchanges.OfType<Exchange>()];

        /// <summary>The writer's side of a pair, the published side first.</summary>
        public T Writer<T>(T published, T built) => WrittenBefore ? published : built;

        public T Reader<T>(T published, T built) => WrittenBefore ? built : published;

        /// <summary>The verb for what the writer does with what it wrote.</summary>
        public string Carries => WrittenBefore ? "carries" : "is answered";
    }

    /// <summary>
    /// A contract's types on both sides, an operation's or an event's, walked together from one place in it, each difference
    /// judged against every exchange that carries that place. A type both input and result carry is walked from each.
    /// </summary>
    /// <param name="change">Records a difference: whether it's breaking, and what it is.</param>
    /// <param name="keyed">The input of a write a process's step may send, keyed by its value, null members left out.</param>
    private sealed class Shapes(IReadOnlyDictionary<string, TypeShape> was, IReadOnlyDictionary<string, TypeShape> now, IReadOnlyList<Exchange> exchanges,
        Action<bool, string> change, bool keyed = false)
    {
        private const string Rerun = "a write a process's step sent before the deploy";
        private readonly HashSet<(string Was, string Now)> _compared = [];

        /// <param name="what">The difference, as a clause.</param>
        /// <param name="strands">Why an exchange can't read across it, or null when it can.</param>
        /// <param name="fix">The shape that keeps what it strands.</param>
        /// <param name="rerun">Why a step in flight would send the write again under another key, or null when it wouldn't.</param>
        private void Judge(string what, Func<Exchange, string?> strands, string fix, string? rerun = null)
        {
            var why = exchanges.Select(strands).Append(rerun).OfType<string>().ToList();
            change(why.Count > 0, why.Count == 0 ? $"{what}." : $"{what}: {string.Join("; ", why)}. Fix: {fix}");
        }

        /// <param name="saidA">What the member that holds <paramref name="a"/> says its numbers are counted in, its own <c>[Unit]</c>: itself, or a list's items.</param>
        public void Compare(TypeRef a, TypeRef b, string path, string? saidA = null, string? saidB = null)
        {
            if (a.Nullable != b.Nullable)
            {
                Judge(b.Nullable ? $"{path} now takes null" : $"{path} no longer takes null",
                    e => e.Writer(a.Nullable, b.Nullable) && !e.Reader(a.Nullable, b.Nullable)
                        ? e.WrittenBefore ? $"{e.Who} may hold null there, which is refused now" : $"{e.Who} refuses the null it may be answered now"
                        : null,
                    b.Nullable
                        ? "keep answering a value; what isn't there is a value of the contract's own (an empty list, a case of a choice)."
                        : "keep it nullable while anything written with null may still be read.");
            }
            // Once per number, whatever its wire: a value object's own unit is read wherever it's carried, a member's where it is.
            if (Counts(a, was, out var typeA) && Counts(b, now, out var typeB) && (saidA ?? typeA) != (saidB ?? typeB))
            {
                Unit(saidA ?? typeA, saidB ?? typeB, path, saidA is null && typeA is not null ? ((NamedRef)a).Name : null, (b as NamedRef)?.Name, typeB is not null, saidB is not null);
            }
            switch (Resolve(a, was), Resolve(b, now))
            {
                case (ValueShape x, ValueShape y):
                    Value(x, y, path);
                    break;
                case (ValueShape x, ScalarRef y):
                    Value(x, new ValueShape(y with { Nullable = false }, null, null), path);
                    break;
                case (ScalarRef x, ValueShape y):
                    Value(new ValueShape(x with { Nullable = false }, null, null), y, path);
                    break;
                case (ScalarRef x, ScalarRef y) when x.Name == y.Name:
                    break;
                case (ListRef x, ListRef y):
                    Compare(x.Item, y.Item, path + "[]", saidA, saidB);
                    break;
                case (MapRef x, MapRef y):
                    Compare(x.Key, y.Key, path + "{key}");
                    Compare(x.Value, y.Value, path + "{}");
                    break;
                case (RecordShape x, RecordShape y):
                    if (First(a, b))
                    {
                        Members(x, y, path, ((NamedRef)b).Name);
                    }
                    break;
                case (EnumShape x, EnumShape y):
                    if (First(a, b))
                    {
                        // Read whatever its case, as a member's name is.
                        Named(x.Values, y.Values, v => v, StringComparer.OrdinalIgnoreCase, path, "", "");
                    }
                    break;
                case (ChoiceShape x, ChoiceShape y):
                    if (First(a, b))
                    {
                        Cases(x, y, path);
                    }
                    break;
                default:
                    Judge($"{path} is {b with { Nullable = false }}, was {a with { Nullable = false }}",
                        e => $"{e.Who} {(e.WrittenBefore ? "carries" : "reads")} the old one",
                        "keep it; a new type is a member of its own, beside it.");
                    break;
            }
        }

        /// <summary>A named type is what its contract's types describe; anything else is itself.</summary>
        private static object Resolve(TypeRef type, IReadOnlyDictionary<string, TypeShape> types) => type is NamedRef named ? types[named.Name] : type;

        /// <summary>Each pair of named types compared once from this place, so a record that holds itself ends.</summary>
        private bool First(TypeRef a, TypeRef b) => _compared.Add((((NamedRef)a).Name, ((NamedRef)b).Name));

        private void Members(RecordShape x, RecordShape y, string path, string record)
        {
            // The wire reads a name whatever its case.
            var after = y.Members.GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var before = x.Members.Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var member in x.Members)
            {
                if (!after.TryGetValue(member.Name, out var current))
                {
                    Gone(member, y.Retires(member.Name) ? null : record, $"{path}.{member.Name}");
                    continue;
                }
                var at = $"{path}.{current.Name}";
                if (member.Default != current.Default)
                {
                    Default(member.Default, current.Default, at);
                }
                // What it says of the member, never what the wire carries: nobody's reading of it changes.
                if (member.Description != current.Description)
                {
                    Judge($"{at}'s description {(current.Description is null ? "is gone" : member.Description is null ? "is new" : "changed")}", _ => null, "");
                }
                // Where a value is kept out of, never what the wire carries.
                foreach (var (mark, had, has) in new[] { ("secret", member.Secret, current.Secret), ("personal", member.Personal, current.Personal) }.Where(m => m.Item2 != m.Item3))
                {
                    Judge($"{at} is {(has ? "now" : "no longer")} marked {mark}", _ => null, "");
                }
                Compare(member.Type, current.Type, at, member.Unit, current.Unit);
            }
            foreach (var added in y.Members.Where(m => !before.Contains(m.Name)))
            {
                var rerun = keyed && !added.Required && !IsNull(added.Default)
                    ? $"{Rerun} is sent again by its rerun with {added.Name} at {added.Default}, which its key didn't hold, so a step in flight runs it again"
                    : null;
                Judge(added.Required ? $"{path}.{added.Name} is new and required" : $"{path}.{added.Name} is new, with a default",
                    e => !e.WrittenBefore ? e.Tolerant ? null : $"{e.Who} {e.Carries} it, and a member the platform doesn't know is refused"
                        : added.Required ? $"{e.Who} is without it, and it's required" : null,
                    rerun is null
                        ? "give it a default (a positional parameter with = ...), so what was written without it still reads."
                        : "add it nullable, defaulting to null, which a write's key leaves out as it was without it; or add it once no process in flight sends it.",
                    rerun);
            }
            foreach (var name in x.Retired ?? [])
            {
                if (!y.Retires(name))
                {
                    // Not only what was kept: a client or a caller built before the retirement holds the old member too.
                    Judge($"{path} no longer retires {name}, so another member may take it",
                        e => $"{e.Who}{(e.Stored ? "" : ", or one built before it,")} may hold {name} as the member it retired was",
                        $"keep {ContractLanguage.Retirement(name)} on {record}: a retired name stays retired.");
                }
            }
            foreach (var name in (y.Retired ?? []).Where(n => !x.Retires(n) && !before.Contains(n)))
            {
                Judge($"{path} retires {name}", _ => null, "");
            }
        }

        /// <summary>
        /// A member the build no longer has: a writer that has it writes it, which a strict reader refuses, and a reader that
        /// requires it isn't answered it. Whoever holds it, written or read, holds it as its type, so a name not retired
        /// (<paramref name="unretiredOn"/>, its record) strands them too: it may come back as another shape, each step against
        /// the one before looking safe.
        /// </summary>
        private void Gone(MemberShape member, string? unretiredOn, string at)
        {
            string? Refused(Exchange e) =>
                e.WrittenBefore ? e.Tolerant ? null : $"{e.Who} {e.Carries} it, and a member the platform doesn't know is refused"
                : member.Required ? $"{e.Who} requires it, and it isn't answered" : null;
            var retire = $"{ContractLanguage.Retirement(member.Name)} on {unretiredOn}";
            var refused = exchanges.Any(e => Refused(e) is not null);
            Judge(unretiredOn is null ? $"{at} is gone, its name retired" : $"{at} is gone",
                e => Refused(e) ?? (unretiredOn is null ? null
                    : $"{e.Who} {(e.WrittenBefore ? "holds" : "reads")} it as {member.Type}, and its name, not retired, may come back as another shape"),
                refused
                    ? "keep it, unused if need be, until nothing written or read with it is left" + (unretiredOn is null ? "." : $"; then remove it with its name retired, {retire}.")
                    : $"retire its name, {retire}, so nothing takes it again with another shape.");
        }

        /// <summary>
        /// A default is read only when a writer is without its member: a caller that left it out where it had one, or an answer
        /// kept from before it was added. Then the reader needs a default, and the same one, or the same request, or the same
        /// kept answer, means something else.
        /// </summary>
        private void Default(WireValue? before, WireValue? after, string at)
        {
            // A step's write that leaves the member out is built with the default, which its key holds unless it's null.
            var rerun = keyed && before is not null && after is not null && !(IsNull(before) && IsNull(after))
                ? $"{Rerun}, leaving {at} out, is sent again by its rerun at {after}, where its key held {before}, so a step in flight runs it again"
                : null;
            Judge(after is null ? $"{at} no longer has a default" : before is null ? $"{at} now has a default, {after}" : $"{at} defaults to {after}, was {before}",
                e => !e.LeavesOut || e.Writer(before, after) is not { } left
                    ? null
                    : e.Reader(before, after) is { } read
                        ? e.Stored ? $"{e.Who}, written without it, is read as {read}, where it meant {left}" : $"{e.Who} that leaves it out is read as {read}, where it meant {left}"
                        : e.Stored ? $"{e.Who} may be without it, written before it was added, and that's refused now"
                            : $"{e.Who} may leave it out, as its default allowed, and that's refused now",
                before is null ? "keep it as it was." : $"keep defaulting to {before}; another default is a member of its own.",
                rerun);
        }

        /// <summary>
        /// A number is read by what it's counted in: one in another unit, or in none said, is the same number meaning something
        /// else to every reader built on the unit, whichever side wrote it. A unit said where none was strands no one.
        /// </summary>
        /// <param name="onType">The value object whose type said <paramref name="before"/>, where the member didn't.</param>
        /// <param name="carried">The type carried there now, when it's one of the app's.</param>
        /// <param name="typeCounts">Whether the type carried now says a unit of its own, where a member's can't be said.</param>
        /// <param name="memberSays">Whether the member says one now, which LEVEE104 refuses beside a type's that disagrees.</param>
        private void Unit(string? before, string? after, string at, string? onType, string? carried, bool typeCounts, bool memberSays) =>
            Judge(before is null ? $"{at} is counted in {after} now" : after is null ? $"{at} is no longer said to be counted in {before}" : $"{at} is counted in {after}, was {before}",
                e => before is null ? null : $"{e.Who} reads it in {before}",
                onType is not null ? onType == carried
                    ? $"keep it counted in {before}, [Unit(\"{before}\")] on {onType}{(memberSays ? ", and the member's own [Unit] taken off" : "")}; a value in another unit is a type of its own."
                    : $"keep carrying {onType} there, counted in {before}{(memberSays ? ", and the member's own [Unit] taken off" : "")}; a value in another unit is a member of its own."
                : typeCounts ? $"keep it counted in {before}: a number with [property: Unit(\"{before}\")], or a type counted in {before}; a value in another unit is a member of its own."
                : $"keep it counted in {before}, [property: Unit(\"{before}\")]; a value in another unit is a member of its own.");

        /// <summary>Whether a type is a number, a scalar or a value object written as one, and the unit its value object's type says.</summary>
        private static bool Counts(TypeRef type, IReadOnlyDictionary<string, TypeShape> types, out string? unit)
        {
            unit = null;
            switch (Resolve(type, types))
            {
                case ScalarRef scalar:
                    return Numbers.Contains(scalar.Name);
                case ValueShape value when Numbers.Contains(value.Wire.Name):
                    unit = value.Unit;
                    return true;
                default:
                    return false;
            }
        }

        private static readonly HashSet<string> Numbers = new(StringComparer.Ordinal)
        {
            "sbyte", "byte", "short", "ushort", "int", "uint", "long", "ulong", "float", "double", "decimal",
        };

        private static bool IsNull(WireValue? value) => value is { Json: "null" };

        private void Cases(ChoiceShape x, ChoiceShape y, string path)
        {
            var after = y.Cases.ToDictionary(c => c.Discriminator);
            foreach (var choice in x.Cases.Where(c => after.ContainsKey(c.Discriminator)))
            {
                Compare(choice.Type, after[choice.Discriminator].Type, $"{path}({choice.Discriminator})");
            }
            Named(x.Cases.Select(c => c.Discriminator), y.Cases.Select(c => c.Discriminator), d => d.ToString(), EqualityComparer<Discriminator>.Default, path, "its ", " case");
        }

        /// <summary>
        /// The names a value may be written by, an enum's values or a choice's cases: a reader, tolerant or not, can't read one it
        /// has no name for, so a name only a writer has strands its reader.
        /// </summary>
        private void Named<T>(IEnumerable<T> before, IEnumerable<T> after, Func<T, string> text, IEqualityComparer<T> same, string path, string prefix, string suffix)
        {
            var was = before.ToList();
            var now = after.ToList();
            foreach (var (name, inPublished) in was.Except(now, same).Select(n => (n, true)).Concat(now.Except(was, same).Select(n => (n, false))))
            {
                var written = $"{prefix}{text(name)}{suffix}";
                Judge(inPublished ? $"{path} no longer has {written}" : $"{path} has {written} now",
                    e => e.WrittenBefore != inPublished
                        ? null
                        : e.WrittenBefore ? $"{e.Who} may hold {written}, which is refused now" : $"{e.Who} can't read {written}, which it may be answered now",
                    inPublished
                        ? $"keep {written} while anything written with it may still be read."
                        : "every client first takes a contract that has it; then record it.");
            }
        }

        /// <summary>
        /// A value object is the scalar its converter writes, and what it promises of it: a type's name isn't on the wire, but
        /// a format or a pattern is the converter's to hold, which the diff can't see either way.
        /// </summary>
        private void Value(ValueShape x, ValueShape y, string path)
        {
            Compare(x.Wire, y.Wire, path);
            foreach (var (what, before, after) in new[] { ("format", x.Format, y.Format), ("pattern", x.Pattern, y.Pattern) }.Where(p => p.Item2 != p.Item3))
            {
                Judge($"{path}'s {what} is {Quoted(after)}, was {Quoted(before)}",
                    e => $"{e.Who} {e.Carries} values its converter may refuse",
                    $"keep the {what}; a value held to another is a type of its own.");
            }
        }

        private static string Quoted(string? value) => value is null ? "none" : $"'{value}'";
    }
}
