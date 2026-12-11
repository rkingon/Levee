---
bump: patch
---

## Levee.Web
- **A post fragment's nullable field (`int?`, `DateOnly?`) binds:** sent, it's read as its type; sent empty, it's null;
  not sent, the parameter is left as it was. A repeated field's empty values are null in place, and fields a base
  component declares bind too ([the decision](docs/decisions/a-post-fragments-nullable-field.md)).
- **A web's start is held to its own images:** its project's, its root component's and those of the Web projects they
  reference, not the process's entry assembly's (unless its application is named for no assembly), so a test project
  that references two webs starts each ([the decision](docs/decisions/a-webs-start-held-to-its-own-images.md)).
- **A live page whose subscription is done stops for good:** what changed before is sent, then `levee/completed`, which
  the runtime closes the stream on with nothing shown, rather than open it again after every retry
  ([the decision](docs/decisions/a-live-page-whose-subscription-is-done.md)). A browser that says it's someone else
  as the last push renders is sent none of it, and its stream closes as any caller changed does.
- **An open modal `<dialog>` stays open across a morph:** its `open` is the browser's, so a push into the region it's in
  no longer hides it while it's still modal, leaving the page inert; a nonmodal dialog's `open` is still the server's
  ([the decision](docs/decisions/a-dialog-open-across-a-morph.md)).

## Levee.AspNetCore
- **A subscription's stream ends with `completed`** when its handler ended it on its own: never for a failure, nor while
  the host stops ([Subscriptions](docs/subscriptions.md#over-http)).

## Levee.Client
- **`LeveeClient` reads `completed` as a subscription's end**, telling a subscription that's done from a stream that
  closed.

## Docs
- **[`dotnet levee dev` failing with many worktrees on macOS](docs/decisions/dev-with-many-worktrees-on-macos.md):**
  held as the SDK's: macOS's file-system event streams, shared by every process, run out, and `dotnet watch` retries
  without end; `DOTNET_USE_POLLING_FILE_WATCHER=1` where `dev` runs.
