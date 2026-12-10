---
bump: patch
---

## Repository
- **A read kept for everyone sent with the platform's own OAuth client is proven through the pipeline:** a client sealed
  on a table only the platform writes, sent `ProviderCredential.ClientCredentials`: loaded by the fill itself, it's sent
  once and every caller is answered from it; loaded by a platform read the fill sends, which keeps nothing, it's sent for
  each caller under one token. Its token is exchanged once and its sends are recorded under the platform's connection; a tenant's own client under the same fill, after the platform's token is held, is still refused before
  anything is exchanged or sent
  ([decision](docs/decisions/a-platforms-oauth-client-under-a-read-kept-for-everyone.md)).
