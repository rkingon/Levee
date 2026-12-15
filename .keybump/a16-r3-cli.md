---
bump: patch
---

## Levee.Cli
- **What a job's attempt threw is found by its job and attempt:** a job attempt's trace names both (`job`), and
  `dotnet levee dev jobs <id>` joins its row's errors by them. A trace id joined them before, which is absent where nothing
  listens and can be shared by attempts, so the type went missing or another attempt's was shown.
- **An operation's name is read from its `[Operation]`, never a comment:** the tool reads a Contracts project's source
  with its comments blanked, so an old name in a comment beside the attribute, or a declaration commented out, isn't
  read. A name written other than as a plain literal is still refused.
- **A replay keeps the status its Host sent:** a refusal whose body stalls is answered by its status after a few seconds,
  its message left unread, not by a 504 at the replay's deadline.
- **The playground's answer pane stays linear:** indentation is built in one pass, and an answer nested so deep its
  indentation would pass 2 MiB is shown as it was sent.
