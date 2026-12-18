---
bump: patch
---

## Repository
- **Examples.Tests:** an organization's invitation a test sends answers its email and waits for it, as a tenant's does. Left to
  its job, the send went unanswered and its retries took the answer the next test on the shared wire had queued
  (`DigestMailTests` and `DigestResumeTests` failing at random).
