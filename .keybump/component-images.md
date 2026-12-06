---
bump: minor
---

## Upgrading
- **An image in a folder with a `.razor` component is now that component's:** the web's `vite build` (so
  `dotnet publish`) encodes it with sharp, so a web whose components' folders hold images adds it,
  `pnpm add -D sharp` in its `ui/`; an `<img src>` in a component naming a file beside it by a relative path is
  LEVEE042, its fix `<Picture Image="@<YourComponent>.Images.<YourImage>" Alt="<YourAltText>" />`, and an image the page
  loads as it is moves to `wwwroot`.

## Levee.Web
- **A component's images are the component's:** an image beside a `.razor` component (PNG, JPEG, WebP, GIF, SVG) gets a
  member on every component in its folder, `TicketCard.Images.EmptyState` (a `ComponentImage`: its key and intrinsic
  size, read from its header as the web builds), so one renamed or removed fails the build where it's used.
  `<Picture Image="@TicketCard.Images.EmptyState" Alt="..." />` renders it as a `<picture>`: AVIF and WebP at the widths
  up to its own, `sizes` (`Sizes`, the page's width by default), and an `<img>` with its `width` and `height`, lazy unless
  `Priority`. Levee's Vite plugin builds each image into hashed files listed in `.vite/images.json`, and serves it as it
  is in development; a shared Web project's images reach every web that references it, as its elements do. Outside
  Development a web starts only with every image its components show built and deployed
  ([guide](docs/web.md#a-components-images), [its decision](docs/decisions/a-components-images-are-the-components.md)).

## Levee.Analyzers
- **LEVEE042, a component's image is shown through its member:** an `<img src>` naming an image beside its component by
  hand, a `ComponentImage` made in code, and an image no member can name (two files making one name, a name with no
  letter or digit) are refused, each with its `Fix:` ([the rule](docs/rules.md#levee042-a-components-image-is-shown-through-its-member)).
