---
status: built
release: 0.0.1-alpha.6
from: the maintainer
---

# Events from the page, and what the `ui` field holds

Built: an operation a web sent through `Levee.Client` carries the web, the page and the element it came from on its own
event's `ui` (`ProductEventUi`): the web's application name (`web`), the page's route template (`route`, never its path
or query), and the htmx trigger's `id` and `name` (`trigger_id`, `trigger_name`, from `HX-Trigger` and
`HX-Trigger-Name`). `Levee.Web` sets them for each request it serves; `LeveeClient` sends them with each call, a
stream's opening included, as one bounded header (`Levee-Ui`, a JSON object of ASCII alone); `MapLeveeOperations` reads
it, keeps what's well-formed and drops the rest without failing the call. A committed write keeps them in the audit's
`ui` column, added by its definition alone, so every record from before keeps none; an observed call keeps them on its
event. A page's own event is tracked by the operation it sends (`[ProductEvent]`), not sent beside it.

**Why:** What the page knows is the web's to say, and the operation's event is where it belongs: a request is the
transport that carried an operation ([An event per HTTP request](http-requests-as-product-events.md)), so the page that
sent it is another fact of that one event, not an event of its own. The route template, not the path, for the reason
`http.route` is one: a path and a query carry what the user sent, and a template is a value a report groups by. The
trigger's `id` and `name` are what htmx already sends and what the web's markup names, and the web's name is its
assembly's, so they mean the same in every app; each is bounded and held to a markup name's characters, so no free text
the user typed fits. They're the client's word, which the platform can't check, so they're analytics alone: nothing
authorizes, scopes or decides by them, and one malformed is dropped rather than refused, since a call never fails for
its analytics. The hook that sets them (`UiOrigin.Use`) is internal to `Levee.Client`, shared with `Levee.Web` alone: no
app writes it, so no app writes it differently.
