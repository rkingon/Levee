# Releasing

From alpha.2: the release gate is the red team's bar, what an agent following the scaffold and the `Fix:` messages
would write; an independent audit runs alongside as continuous hardening, each finding a regression test and a fix in
the next alpha rather than a hold. A finding that keeps recurring in one area is answered by narrowing the language
there, not by another check. An audit prompt is framed as a correctness review: framed as an attack, the auditor's
provider filter refuses it.

From alpha.3.1: a trial is the gate's measure, in two kinds. Before a tag, on the release branch packed into a local
feed with its docs at that commit; after the release, on NuGet and the deployed site, as a consumer finds it. A gap
only the second finds is the release's (a site not yet deployed), not Levee's. A fix release ships what a trial found in
what the last release built; new shapes wait for the next alpha.
