---
status: built
release: 0.8.0
from: apps
---

# An image a component shows, kept beside it and built like its scripts

Built: an image beside a `.razor` component is the component's. The web's Vite builds it (AVIF and WebP at a few
widths, hashed, listed beside Vite's manifest), every component in its folder gets a typed member for it
(`TicketCard.Images.EmptyState`, its key and intrinsic size), and `<Picture>` renders it with `srcset`, `sizes`, `width`
and `height`. A shared Web project's images reach every web that references it. An `<img src>` naming the file by hand,
an image made in code, and a file no member can name are LEVEE042.

**Why:** every web ends up with images its components show, kept in `wwwroot` under paths written as strings, served at
one size in one format, with no size on the `<img>`, so the page shifts as they load and a renamed file is a broken image
found in production. Kept beside the component and named by the build, a missing image fails the build where it's used,
and what's served is the right size in a modern format by construction. The encoder (sharp) is a dev dependency of a web
that has images, not of every web: development serves the files as they are.
