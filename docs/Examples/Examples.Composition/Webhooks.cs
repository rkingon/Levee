using Levee;

namespace Examples.Composition;

// begin-snippet: webhook-principal
// A vendor's connection, the caller its webhook runs as: what it writes is recorded as the connection, in its tenant.
internal sealed record WebhookConnection(string Id, string Tenant) : Principal($"connection/{Id}");
// end-snippet
