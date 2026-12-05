using System.ComponentModel;

namespace Levee;

/// <summary>
/// Generated: one per <see cref="CredentialAttribute"/> record of the assembly, whose printing Levee's generator wrote with its
/// secrets left out, so a project that seals it from another assembly knows it prints so (LEVEE125).
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class LeveeCredentialAttribute(Type type) : Attribute
{
    public Type Type { get; } = type;
}
