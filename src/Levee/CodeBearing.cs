namespace Levee;

/// <summary>
/// An operation of the app's that Levee sends with a secret for one person in it (a sign-in code, an invitation): a
/// delivery captured under <c>dotnet levee dev</c> while it runs is code-bearing, its subject and bodies shown only to the
/// collector's <c>/codes</c> lookup.
/// </summary>
internal sealed record CodeBearingOperation(Type Operation);

internal sealed class CodeBearingOperations(IEnumerable<CodeBearingOperation> declared)
{
    private readonly HashSet<Type> _declared = [.. declared.Select(d => d.Operation)];

    public bool Bears(Type? operation) => operation is not null && _declared.Contains(operation);
}
