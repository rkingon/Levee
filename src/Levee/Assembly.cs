namespace Levee;

/// <summary>An assembly's role, emitted by Levee's generator from the project's <c>LeveeRole</c>. Read by the role rules (LEVEE002).</summary>
[AttributeUsage(AttributeTargets.Assembly)]
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed class LeveeRoleAttribute(string role) : Attribute
{
    public string Role { get; } = role;

    /// <summary>
    /// What else the generator that built the assembly publishes on it: 1 from 0.0.1-alpha.4, whose
    /// <see cref="LeveeHeldSecretAttribute"/> says which types its reference assembly hides a secret in. Without it (0), none
    /// is said, which isn't the same as none held.
    /// </summary>
    public int Metadata { get; set; }

    /// <summary>Whether <paramref name="assembly"/> is a Tool's: what its process checks at start is only what it runs.</summary>
    internal static bool IsTool(System.Reflection.Assembly? assembly) =>
        assembly?.GetCustomAttributes(typeof(LeveeRoleAttribute), false) is [LeveeRoleAttribute { Role: "Tool" }];
}

/// <summary>Generated: the type whose <c>Register(IServiceCollection)</c> adds this assembly's handlers and adapters.</summary>
[AttributeUsage(AttributeTargets.Assembly)]
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed class LeveeRegistrationAttribute(Type registration) : Attribute
{
    public Type Registration { get; } = registration;
}

/// <summary>Generated: one per handler in the assembly, naming the operation it handles.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed class LeveeHandlesAttribute(Type operation) : Attribute
{
    public Type Operation { get; } = operation;
}

/// <summary>Generated: one per port an adapter in the assembly implements, with the adapter's name if it has one, and its lifetime.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed class LeveeAdaptsAttribute(Type port, string? name, AdapterLifetime lifetime) : Attribute
{
    public Type Port { get; } = port;
    public string? Name { get; } = name;
    public AdapterLifetime Lifetime { get; } = lifetime;
}

/// <summary>Generated: one per code an access policy or admission in the assembly declares it refuses with.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed class LeveeRefusesAttribute(string code) : Attribute
{
    public string Code { get; } = code;
}

/// <summary>
/// Generated: one per operation the assembly declares, its contract as the wire holds it (each member's name, type,
/// nullability and default, at every depth, and whether a key's retry is answered what was kept), for
/// <c>dotnet levee catalog</c> to read from the build without running it. The generator alone knows what the source
/// declares; metadata loses a reference's nullability.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed class LeveeContractAttribute(Type operation, string contract) : Attribute
{
    public Type Operation { get; } = operation;

    /// <summary>The contract as the catalog's JSON: the input, the result, and every type they reach.</summary>
    public string Contract { get; } = contract;
}

/// <summary>
/// Generated: one per product event the assembly declares (a <see cref="ProductEventAttribute"/> record that isn't an
/// operation), its shape as the audit writes it, for <c>dotnet levee catalog</c> to publish and <c>diff</c> to hold as it
/// holds an operation's result: the platform writes it, and what reads it downstream was built on the published catalog.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed class LeveeEventAttribute(Type @event, string contract) : Attribute
{
    public Type Event { get; } = @event;

    /// <summary>The event as the catalog's JSON: its type, and every type it reaches.</summary>
    public string Contract { get; } = contract;
}

/// <summary>
/// Generated on a composition root (the Composition project, or a Host that composes itself): the operations its catalog
/// holds, which a host built on it serves. What <c>dotnet levee catalog</c> publishes, where a reference alone would also
/// count a Contracts project the host only calls.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly)]
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed class LeveeServesAttribute(params Type[] operations) : Attribute
{
    public IReadOnlyList<Type> Operations { get; } = operations;
}

/// <summary>
/// Generated: one per type of the assembly whose members a reference assembly drops (those another assembly can't see)
/// hold a <c>[Secret]</c>, for the generator compiling against it to count it as the dispatcher, which sees every member,
/// does: whether a contract that reaches the type is <c>replayable</c>.
/// </summary>
/// <param name="type">The type, unbound if it's generic.</param>
/// <param name="wired">Where the secret is when the type's members are written as the wire writes them; null when not there.</param>
/// <param name="whole">Where it is when a converter writes the type whole, every member it holds counted; null when not there.</param>
/// <param name="typeParameters">
/// The type parameters in the type's scope those members are typed by, numbered its containing types' first (<c>Outer&lt;T&gt;.Slot</c>'s
/// <c>T</c> is 0), whose arguments may carry one too.
/// </param>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed class LeveeHeldSecretAttribute(Type type, string? wired, string? whole, params int[] typeParameters) : Attribute
{
    public Type Type { get; } = type;

    public string? Wired { get; } = wired;

    public string? Whole { get; } = whole;

    public IReadOnlyList<int> TypeParameters { get; } = typeParameters;
}
