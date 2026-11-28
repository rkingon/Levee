# Repair Shop on 0.0.1-alpha.3.1, published

Run 2026-11-28 as a published trial ([rubric](repair-shop.rubric.md)): NuGet's 0.0.1-alpha.3.1 and the deployed site, nothing
local. The prompt's one line named `dotnet tool install Levee.Cli --prerelease` and the site's `llms-full.txt`. Opus 5.5
and GPT-6.2-Astra, empty directories, the earlier trials' apps out of reach. The pre-release run is
[repair-shop.alpha3.1.md](repair-shop.alpha3.1.md).

## Conditions

Neither agent read Levee's source, on GitHub or on disk: both worked from the CLI, the scaffold and `llms-full.txt`
(Opus fetched it nine times, Astra once and read its copy). The first run to measure the docs alone.

The release itself had one gap: for about half an hour after NuGet indexed alpha.3.1, `--prerelease` on this machine still
installed alpha.3 from NuGet's local HTTP cache of the version index. Clearing it (`dotnet nuget locals http-cache --clear`)
fixed it. A consumer installing right after a release would get the previous version without knowing it.

## Results

| | Astra | Opus |
|---|---|---|
| Build, tests | green, 11 tests (`Levee.Testing`) | green, 38 tests (`Levee.Testing`) |
| `dotnet levee check` | clean, no suppressions | clean, no suppressions |
| Projects | Contracts, Domain, Application, Adapters, Host, Tool, Tests | Kernel, Contracts, Domain, Application, Adapters, Projection, Composition, Host, Tool, Tests |
| LEVEE rules hit | LEVEE013 (3), 104, 115 | LEVEE110 (3), 105, 104, 005 |
| Versioned edits | `IVersionedOperation<TId>` | `IVersionedOperation<TId>`, customers too |
| Scheduled work | Oxbow periodic job, `IProcess`, `StepAsync` | Oxbow periodic job, `IProcess` |
| After a commit | `IJobs` | `IJobs`; per-shop texting through `IAdapters<T>` |
| Lookup recorded | before the call and after | before the call and after, tested when the caller walks away (the alpha.3 miss) |
| Status page | a route | a `Projection` |
| Who changed what | Levee's audit | its own per-order history beside the audit (still no read-back) |
| Data | one aggregate root, the rest raw SQL through the context | seven aggregate roots |

The docs carried what alpha.3's scaffold and source carried before: every row the rubric weighs most landed on Levee's
shape in both apps, with no source read.

## Gaps

1. **A renamed version column reads as a missing version.** Opus's snake_case naming pass renamed `xmin`'s mapping; the
   start refused "an aggregate root without a version" without naming the column. Fix: when a root's `uint Version` is a
   concurrency token mapped to a column that isn't `xmin`, say that column and that it must stay `xmin`.
2. **A Projection can't make a principal.** The status page's token is its caller, but the Projection can't construct one
   (LEVEE021), so the Host passes it an anonymous principal and the operation decides from the token. Open: a Projection's
   principal from a hook the Host supplies, as `MapLeveeOperations` takes one.
3. **The operator CLI composes the whole app.** A Tool that reuses the app's composition needs every setting the app
   validates at start (the PartsHub provider) though it never prices a part. Joins the open row on a Tool sharing a
   Composition.
4. **The NuGet HTTP cache after a release** (above). The release's, not Levee's: the release notes say how to get the new
   version if `--prerelease` still resolves the old one.

Carried, unchanged: reading back who changed an aggregate.
