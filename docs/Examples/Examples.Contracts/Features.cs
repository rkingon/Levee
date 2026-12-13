using Levee;

namespace Examples.Contracts;

// begin-snippet: operation-metadata
// The app's own fact about an operation, declared where the operation is: the catalog keeps it, so the access policy, an
// outcome and GET /ops each read it from there, never from a list of operation names kept beside it.
[OperationMetadata]
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class FeatureAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}
// end-snippet
