---
status: built
release: 0.26.0
from: a consumer
---

# A phone signing in under `dotnet levee dev`

Built: `dotnet levee dev --public-url https://<tunnel>/` serves the one Host that signs in (or the one `NAME=` names) at a
tunnel's public URL too: dev sets it as the Host's issuer and every web's authority, and hands it with the collector
(`LEVEE_DEV_PUBLIC_URL`, refused in a launch profile). Its dev provider then answers at that URL as well as this machine's,
and every sign-in, at localhost too, only by approval: its page shows a code and no form, `dotnet levee dev signin --challenge
<code> --as <who>` approves that one sign-in (no web needed, nothing opened), and the page, loading itself again every two
seconds (no script), goes on as the one approved. Where the browser holds the last step into the app until it's tapped, the
page loads once more and links the way back, the sign-in already done, to that browser alone. The Host's own lines say each waiting sign-in's code, so it's read where dev runs. The Host refuses to start where its
issuer isn't the public URL exactly, and fetches no third party's document from this machine while it's served, whatever
`ThirdPartyClients(localhost: ...)` says, the start saying so ([A native app in development](../sign-in.md#a-native-app-in-development)).

**Why:** a native app on a real device reaches a dev Host through a tunnel, and the dev provider answered only at this
machine's names, so "Continue with Google" ended on its refusal, arming included; and a tunnel issuer meant changing
`Program.cs`.

Not taken:
- **The picker at the public URL:** anyone holding the URL would sign in as anyone the database holds, staff included, with
  whatever the Host reaches; the guard's intent was that only this machine chooses who signs in.
- **The picker at localhost while tunnelling:** a tunnel that rewrites the Host header would reach it as localhost.
- **Only a tap to go on:** a sign-in waits on its approval, so the page goes on by itself as one a television's sign-in
  does; only the step into the app may need the tap, and the page asks for it alone where the browser held it.
- **A pre-arm at the public URL:** the collector holds one arm, taken by the first sign-in that fits, which could be anyone's
  through the tunnel; an approval names one page's code.
- **Fetching third parties' documents from this machine through the tunnel:** the fetch reaches the developer's machine,
  and anyone reaching the tunnel could start it.
- **Refusing the start where the app takes documents from this machine:** the app would write a test of dev's variable to
  run with a tunnel; the fetch is turned off for the run instead, which is all the refusal would have had the app do.
