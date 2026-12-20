namespace Levee.Tests
{
    /// <summary>An app's metadata an operation may carry more than once.</summary>
    [OperationMetadata]
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    public sealed class LabelAttribute(string text) : Attribute
    {
        public string Text { get; } = text;
    }

    /// <summary>Three metadata types one short name, <c>Kind</c>, names, as two libraries' and the app's own may.</summary>
#pragma warning disable CA1710 // The shape under test: an attribute without the suffix, sharing its short name with one that has it.
    [OperationMetadata]
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class Kind(string of) : Attribute
    {
        public string Of { get; } = of;
    }
#pragma warning restore CA1710

    [OperationMetadata]
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class KindAttribute(string of) : Attribute
    {
        public string Of { get; } = of;
    }
}

namespace Levee.Tests.Elsewhere
{
    [OperationMetadata]
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class KindAttribute(string of) : Attribute
    {
        public string Of { get; } = of;
    }
}
