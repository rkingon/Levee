---
bump: patch
---

## Docs
- **A held socket's billed send is fenced by its claim alone, and why that's enough:** the decision on a billed send from
  a long step says why no fence on the job's attempt is needed beside it (the claim is held and checked in the send's own
  record transaction), and a test holds a lapsed and a replaced claim to recording and sending nothing.
