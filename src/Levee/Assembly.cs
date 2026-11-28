namespace Levee;

/// <summary>An assembly's role, emitted by Levee's generator from the project's <c>LeveeRole</c>. Read by the role rules (LEVEE002).</summary>
[AttributeUsage(AttributeTargets.Assembly)]
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed class LeveeRoleAttribute(string role) : Attribute
{
    public string Role { get; } = role;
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
/// nullability and whether it's required, at every depth), for <c>dotnet levee catalog</c> to read from the build without
/// running it. The generator alone knows what the source declares; metadata loses a reference's nullability.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed class LeveeContractAttribute(Type operation, string contract) : Attribute
{
    public Type Operation { get; } = operation;

    /// <summary>The contract as the catalog's JSON: the input, the result, and every type they reach.</summary>
    public string Contract { get; } = contract;
}
