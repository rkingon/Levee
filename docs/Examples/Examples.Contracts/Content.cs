using Levee;

namespace Examples.Contracts;

// begin-snippet: cms-contract
// A document the platform's CMS published: a fact of no tenant's, so a Platform operation, recorded as the product event it is.
[Operation("content.published", "system", Summary = "Records a document the platform's CMS published.", Internal = true, Platform = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RecordContentPublished(string Document, string Type) : IOperation<Unit>;

[ProductEvent("Content Published")]
public sealed record ContentPublished(string Document, string Type);
// end-snippet
