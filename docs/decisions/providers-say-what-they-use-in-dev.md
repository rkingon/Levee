---
status: open
release: next
from: the maintainer
---

# Providers say what they use in dev

Open, slotted into [0.16.0](../roadmap.md#0160): every `[Provider]` declares what its sends reach in Development, or the
build fails (LEVEE205). By default that's a stand-in: `[StandIn(typeof(AcmeApi))]` on a class implementing
`IAcmeApiStandIn`, which Levee generates beside the provider with one member per action, so an action without an answer
doesn't build. The other five ways are `Dev = DevUses.Sandbox`, `Local`, `Off`, `Drop` (every action answering nothing,
LEVEE206) and `Real` with its `Because` (LEVEE207) ([in development](../providers.md#in-development)). A run overrides any
of them without code: `dotnet levee dev --real|--off|--record <provider>` and `--scenario <provider>=<name>`
([providers in dev](../dev.md#providers)). Applies to Hosts in Development only, and a Host handed a run's choices
anywhere else refuses to start. It's one part of standing in for what the app doesn't own
([the decision](local-development-stands-in-for-what-the-app-doesnt-own.md)).

**Why:** what every app converges on without this is a branch in a handler (`if (IsDevelopment())`, an `enabled`
flag). That branch is code production never runs, and a reader has to go find it. Declared on the provider, the
difference sits in one place, where the build, the architecture model and a PR's diff all see it.

**Where it answers:** at the transport's edge, below the provider's pipeline. Timeouts, retries, the app's handlers,
once markers, billed-send records and logs all run as they do for the vendor, so Development exercises the app's handling
of a 404, a rate limit's wait or an outage. Each answer is a response the action's own read takes; nothing bypasses the
read. A typed action (`SendAsync<T>(request, ct)`) is answered with a value of `T` or a vendor's failure (`Vendor.NotFound()`,
`RateLimited`, `Timeout`, `Down`, `BadAnswer`, `Refuses`, `Recorded`). Any other action (its own read, an SDK's request,
a stream) is answered the way the wire carries it. The brief's shape was `class ZipStandIn : IStandIn<ZipApi>`. A
generator can't add members to a closed generic, though, so the per-provider interface is what makes a missing answer a
compile error, and `[StandIn(typeof(...))]` is what the generator finds it by on a first build.

**Off and Drop** stay two choices because they promise opposite outcomes to the caller: `Off` fails as the vendor down
(the outage drill), `Drop` succeeds and sends nothing. Whichever a provider takes, the reader sees it.

**Record and replay:** `--record` sends each request through once with the development credential the provider's
settings give, and keeps the answer in the checkout's `.levee/recordings` (ignored by git), which a stand-in's
`Vendor.Recorded()` replays on any later run. No request header is kept. An answer is kept only where its record is
known, with its marked secrets and anything named like a credential replaced. Streams, answers read by their own read,
and records carrying unmodeled JSON pass through without being kept.

**Pipeline tests:** a test Host run as Development (`WebApplicationFactory`'s default) uses the stand-ins.
`AddLeveeVendorWire` stays the low-level fake, and a faked provider never meets anything of Development's.

**Left open:**

- A provider authorized by a user's OAuth grant isn't stood in. The grant's refresh would spend a real token first, so a
  stand-in, `Off` or `Drop` for it is refused, and it takes `Sandbox` or `Real`.
- A stood-in provider's settings are still checked at start. Its Development values are placeholders the vendor never
  sees.
- `--off` and the other flags are checked against the providers declared in the source of the Hosts the run starts (and
  the projects those reference), not against what each Host registered.
