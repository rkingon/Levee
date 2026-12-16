using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Levee.Cli;

/// <summary>
/// The calls a method body makes, read from its IL and never run: each call's target, and each argument where the IL proves
/// what it is (a string literal, null, the method's own <c>this</c> or first parameter, a builder a call on that parameter
/// returned, a lambda handed on, Levee's credential leads' SQL). What isn't proved is opaque.
/// </summary>
internal static class Il
{
    internal enum Kind
    {
        Opaque,
        String,
        Null,
        This,

        /// <summary>The method's first parameter after <c>this</c>: a migration's <c>MigrationBuilder</c>, a model lambda's builder.</summary>
        Parameter,

        /// <summary>What a <c>Property*("name")</c> call on <see cref="Parameter"/> returns, and every builder chained from it.</summary>
        Property,

        /// <summary>A migration's own <c>TargetModel</c>: <c>this.get_TargetModel()</c>.</summary>
        TargetModel,

        /// <summary>A delegate over a method of the assembly (a lambda's body), by its token.</summary>
        Method,

        /// <summary>
        /// What <c>LeveeSchema.CredentialLeads(leads, schema)</c> returns: SQL of Levee's own, on its own tables (the app's
        /// credential leads, its modules' record), never one of the app's.
        /// </summary>
        CredentialLeadsSql,
    }

    internal readonly record struct Value(Kind Kind, string? Text = null, int Token = 0)
    {
        public static readonly Value Opaque = new(Kind.Opaque);

        public bool Is(Kind kind) => Kind == kind;

        /// <summary>The literal, or null for anything that isn't one (a literal null included).</summary>
        public string? Literal => Kind == Kind.String ? Text : null;
    }

    /// <param name="Assembly">The declaring type's assembly, by its simple name.</param>
    /// <param name="Type">The declaring type's full name, a generic one's without its arguments (<c>Ns.Builder`1</c>).</param>
    /// <param name="ParameterTypes">Its declared parameters' types, not counting <c>this</c>: a generic method's own as <c>!!0</c>.</param>
    internal sealed record Callee(string Assembly, string Type, string Name, ImmutableArray<string> ParameterTypes, bool Instance, bool Returns)
    {
        public bool Is(string assembly, string type, string name, params string[] parameters) =>
            Assembly == assembly && Type == type && Name == name && ParameterTypes.SequenceEqual(parameters);
    }

    /// <param name="Arguments">The receiver first for an instance call, then each argument, in order.</param>
    internal sealed record Call(Callee Callee, ImmutableArray<Value> Arguments, int Offset);

    /// <param name="Linear">
    /// Every call is made whenever the method runs: no branch but the compiler's cache of a lambda's delegate, no early
    /// return, no throw, no exception handler. Anything else and no call of it is proved to run.
    /// </param>
    /// <param name="Escapes">
    /// Its first parameter is stored (a local, a field, an element), its address taken, or its slot written: a call made
    /// through what was stored isn't on <see cref="Kind.Parameter"/>, and the reader follows no alias, so what those calls do
    /// isn't read.
    /// </param>
    internal sealed record Body(IReadOnlyList<Call> Calls, bool Linear, bool Escapes = false);

    private static readonly Dictionary<ushort, OpCode> OpCodesByValue = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!)
        .ToDictionary(o => unchecked((ushort)o.Value));

    private sealed record Instruction(int Offset, OpCode Code, int Token, int Number, ImmutableArray<int> Targets);

    /// <summary>What <paramref name="method"/>'s body calls, in IL order; none for a method without a body.</summary>
    public static Body Read(PEReader image, MetadataReader metadata, MethodDefinitionHandle method)
    {
        var definition = metadata.GetMethodDefinition(method);
        if (definition.RelativeVirtualAddress == 0)
        {
            return new([], true);
        }
        var body = image.GetMethodBody(definition.RelativeVirtualAddress);
        var instructions = Decode(body);
        var cached = CachedDelegates(instructions);
        var (calls, escapes) = Interpret(instructions, metadata, cached);
        return new(calls, Linear(instructions, body, cached), escapes);
    }

    private static List<Instruction> Decode(MethodBodyBlock body)
    {
        var reader = body.GetILReader();
        var found = new List<Instruction>();
        while (reader.RemainingBytes > 0)
        {
            var offset = reader.Offset;
            var first = reader.ReadByte();
            var value = first == 0xFE ? (ushort)(0xFE00 | reader.ReadByte()) : first;
            if (!OpCodesByValue.TryGetValue(value, out var code))
            {
                throw new BadImageFormatException($"IL_{offset:X4} holds an opcode no reader knows, 0x{value:X}.");
            }
            int token = 0, number = 0;
            ImmutableArray<int> targets = [];
            switch (code.OperandType)
            {
                case OperandType.InlineNone:
                    break;
                case OperandType.ShortInlineBrTarget:
                    var near = reader.ReadSByte();
                    targets = [reader.Offset + near];
                    break;
                case OperandType.InlineBrTarget:
                    var far = reader.ReadInt32();
                    targets = [reader.Offset + far];
                    break;
                case OperandType.ShortInlineI:
                    number = reader.ReadSByte();
                    break;
                case OperandType.ShortInlineVar:
                    number = reader.ReadByte();
                    break;
                case OperandType.InlineVar:
                    number = reader.ReadUInt16();
                    break;
                case OperandType.InlineI:
                    number = reader.ReadInt32();
                    break;
                case OperandType.InlineI8:
                    reader.ReadInt64();
                    break;
                case OperandType.ShortInlineR:
                    reader.ReadSingle();
                    break;
                case OperandType.InlineR:
                    reader.ReadDouble();
                    break;
                case OperandType.InlineSwitch:
                    var count = reader.ReadInt32();
                    var deltas = new int[count];
                    for (var i = 0; i < count; i++)
                    {
                        deltas[i] = reader.ReadInt32();
                    }
                    targets = [.. deltas.Select(d => reader.Offset + d)];
                    break;
                default:
                    // A string, field, method, type, signature or token operand: a metadata token.
                    token = reader.ReadInt32();
                    break;
            }
            found.Add(new(offset, code, token, number, targets));
        }
        return found;
    }

    /// <summary>
    /// The fields the compiler caches a lambda's delegate in, each with the lambda's method: <c>ldftn M; newobj; dup; stsfld F</c>.
    /// The field is read before it's written, so a read of it is the lambda's on either path.
    /// </summary>
    private static Dictionary<int, int> CachedDelegates(List<Instruction> instructions)
    {
        var cached = new Dictionary<int, int>();
        for (var i = 3; i < instructions.Count; i++)
        {
            if (instructions[i].Code == OpCodes.Stsfld && instructions[i - 1].Code == OpCodes.Dup && instructions[i - 2].Code == OpCodes.Newobj
                && instructions[i - 3].Code == OpCodes.Ldftn)
            {
                cached[instructions[i].Token] = instructions[i - 3].Token;
            }
        }
        return cached;
    }

    private static bool Linear(List<Instruction> instructions, MethodBodyBlock body, Dictionary<int, int> cached)
    {
        if (body.ExceptionRegions.Length > 0)
        {
            return false;
        }
        for (var i = 0; i < instructions.Count; i++)
        {
            var at = instructions[i];
            if (at.Code.FlowControl == FlowControl.Throw || (at.Code.FlowControl == FlowControl.Return && i != instructions.Count - 1))
            {
                return false;
            }
            if (at.Targets.Length == 0)
            {
                continue;
            }
            // The one branch allowed: ldsfld F; dup; brtrue L; pop; ...; stsfld F; L: the delegate made once and cached.
            var benign = (at.Code == OpCodes.Brtrue || at.Code == OpCodes.Brtrue_S) && i >= 2
                && instructions[i - 1].Code == OpCodes.Dup && instructions[i - 2].Code == OpCodes.Ldsfld && cached.ContainsKey(instructions[i - 2].Token)
                && instructions.FindIndex(x => x.Offset == at.Targets[0]) is var target and > 0
                && instructions[target - 1].Code == OpCodes.Stsfld && instructions[target - 1].Token == instructions[i - 2].Token
                && instructions.Skip(i + 1).Take(target - i - 1).All(x => x.Code.FlowControl != FlowControl.Call || x.Code == OpCodes.Newobj);
            if (!benign)
            {
                return false;
            }
        }
        return true;
    }

    private static (List<Call> Calls, bool Escapes) Interpret(List<Instruction> instructions, MetadataReader metadata, Dictionary<int, int> cached)
    {
        var calls = new List<Call>();
        var escapes = false;
        var pending = new Dictionary<int, List<Value>>();
        List<Value>? stack = [];
        foreach (var at in instructions)
        {
            if (pending.Remove(at.Offset, out var arriving))
            {
                stack = stack is null ? arriving : Merge(stack, arriving);
            }
            // Reached only by a jump not yet read (a loop's back edge into it): nothing about its stack is known.
            stack ??= [];
            var code = at.Code;
            if (code.FlowControl == FlowControl.Call)
            {
                if (code == OpCodes.Calli || Resolve(metadata, at.Token) is not { } callee)
                {
                    stack = [];
                    continue;
                }
                var constructed = code == OpCodes.Newobj;
                var arguments = Pop(stack, callee.ParameterTypes.Length + (callee.Instance && !constructed ? 1 : 0));
                if (!constructed)
                {
                    calls.Add(new(callee, arguments, at.Offset));
                }
                if (callee.Returns || constructed)
                {
                    stack.Add(Returned(callee, arguments, constructed));
                }
                continue;
            }
            if (code == OpCodes.Ldstr)
            {
                stack.Add(new(Kind.String, metadata.GetUserString(MetadataTokens.UserStringHandle(at.Token))));
            }
            else if (code == OpCodes.Ldnull)
            {
                stack.Add(new(Kind.Null));
            }
            else if (code == OpCodes.Ldarg_0 || ((code == OpCodes.Ldarg_S || code == OpCodes.Ldarg) && at.Number == 0))
            {
                stack.Add(new(Kind.This));
            }
            else if (code == OpCodes.Ldarg_1 || ((code == OpCodes.Ldarg_S || code == OpCodes.Ldarg) && at.Number == 1))
            {
                stack.Add(new(Kind.Parameter));
            }
            else if (code == OpCodes.Ldftn)
            {
                stack.Add(new(Kind.Method, Token: at.Token));
            }
            else if (code == OpCodes.Ldsfld && cached.TryGetValue(at.Token, out var lambda))
            {
                stack.Add(new(Kind.Method, Token: lambda));
            }
            else if (code == OpCodes.Dup)
            {
                stack.Add(stack.Count > 0 ? stack[^1] : Value.Opaque);
            }
            else
            {
                var popped = Pop(stack, Popped(code.StackBehaviourPop));
                // Stored anywhere (stloc, stfld, stelem…), its address taken, or its slot written: an alias the reader won't follow.
                escapes |= (code.Name!.StartsWith("st", StringComparison.Ordinal) && popped.Any(p => p.Is(Kind.Parameter)))
                    || ((code == OpCodes.Ldarga || code == OpCodes.Ldarga_S || code == OpCodes.Starg || code == OpCodes.Starg_S) && at.Number == 1);
                for (var i = Pushed(code.StackBehaviourPush); i > 0; i--)
                {
                    stack.Add(Value.Opaque);
                }
            }
            foreach (var target in at.Targets)
            {
                pending[target] = pending.TryGetValue(target, out var already) ? Merge(already, stack) : [.. stack];
            }
            if (code.FlowControl is FlowControl.Branch or FlowControl.Return or FlowControl.Throw || code == OpCodes.Leave || code == OpCodes.Leave_S
                || code == OpCodes.Endfinally || code == OpCodes.Endfilter)
            {
                stack = null;
            }
        }
        return (calls, escapes);
    }

    // Two paths meeting: what both agree on is kept, the rest is opaque; stacks of different depths prove nothing.
    private static List<Value> Merge(List<Value> one, List<Value> other) =>
        one.Count != other.Count ? [] : [.. one.Zip(other, (a, b) => a == b ? a : Value.Opaque)];

    private static ImmutableArray<Value> Pop(List<Value> stack, int count)
    {
        var values = new Value[count];
        for (var i = count - 1; i >= 0; i--)
        {
            if (stack.Count == 0)
            {
                values[i] = Value.Opaque;
                continue;
            }
            values[i] = stack[^1];
            stack.RemoveAt(stack.Count - 1);
        }
        return [.. values];
    }

    private static Value Returned(Callee callee, ImmutableArray<Value> arguments, bool constructed)
    {
        if (constructed)
        {
            // A delegate made over a lambda is that lambda.
            return arguments.FirstOrDefault(a => a.Is(Kind.Method)) is { Kind: Kind.Method } method ? method : Value.Opaque;
        }
        if (callee.Name == "get_TargetModel" && arguments is [{ Kind: Kind.This }])
        {
            return new(Kind.TargetModel);
        }
        if (!callee.Instance && callee.Is("Levee.EntityFrameworkCore", "Levee.EntityFrameworkCore.LeveeSchema", "CredentialLeads", "Levee.CredentialLeads", "System.String"))
        {
            return new(Kind.CredentialLeadsSql);
        }
        // Levee's installers hand back the builder they were given, so a call chained on one is on it.
        if (callee.Assembly == "Levee.EntityFrameworkCore" && callee.Type == "Levee.EntityFrameworkCore.LeveeMigrationBuilderExtensions"
            && arguments is [{ Kind: Kind.Parameter }, ..])
        {
            return new(Kind.Parameter);
        }
        if (callee.Name.StartsWith("Property", StringComparison.Ordinal) && arguments is [{ Kind: Kind.Parameter }, { Kind: Kind.String } name, ..])
        {
            return new(Kind.Property, name.Text);
        }
        // A property's builder chained (.IsRequired().HasColumnName("c")) is still that property's.
        return arguments.Length > 0 && arguments[0].Is(Kind.Property) ? arguments[0] : Value.Opaque;
    }

    private static int Popped(StackBehaviour pop) => pop switch
    {
        StackBehaviour.Pop0 => 0,
        StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref => 1,
        StackBehaviour.Pop1_pop1 or StackBehaviour.Popi_pop1 or StackBehaviour.Popi_popi or StackBehaviour.Popi_popi8 or StackBehaviour.Popi_popr4
            or StackBehaviour.Popi_popr8 or StackBehaviour.Popref_pop1 or StackBehaviour.Popref_popi => 2,
        StackBehaviour.Popi_popi_popi or StackBehaviour.Popref_popi_popi or StackBehaviour.Popref_popi_popi8 or StackBehaviour.Popref_popi_popr4
            or StackBehaviour.Popref_popi_popr8 or StackBehaviour.Popref_popi_popref or StackBehaviour.Popref_popi_pop1 => 3,
        // ret and the like: what's left no longer matters.
        _ => 0,
    };

    private static int Pushed(StackBehaviour push) => push switch
    {
        StackBehaviour.Push0 => 0,
        StackBehaviour.Push1_push1 => 2,
        _ => 1,
    };

    /// <summary>A call's target by its token: a method of the assembly, one it references, or a generic one's instantiation.</summary>
    private static Callee? Resolve(MetadataReader metadata, int token)
    {
        var handle = MetadataTokens.EntityHandle(token);
        switch (handle.Kind)
        {
            case HandleKind.MethodDefinition:
                var definition = metadata.GetMethodDefinition((MethodDefinitionHandle)handle);
                var signature = definition.DecodeSignature(Names.Instance, null);
                return new(metadata.GetString(metadata.GetAssemblyDefinition().Name), Names.Of(metadata, definition.GetDeclaringType()),
                    metadata.GetString(definition.Name), signature.ParameterTypes, signature.Header.IsInstance, signature.ReturnType != "System.Void");
            case HandleKind.MemberReference:
                var reference = metadata.GetMemberReference((MemberReferenceHandle)handle);
                if (reference.GetKind() != MemberReferenceKind.Method)
                {
                    return null;
                }
                var referenced = reference.DecodeMethodSignature(Names.Instance, null);
                return new(AssemblyOf(metadata, reference.Parent), Names.Of(metadata, reference.Parent), metadata.GetString(reference.Name),
                    referenced.ParameterTypes, referenced.Header.IsInstance, referenced.ReturnType != "System.Void");
            case HandleKind.MethodSpecification:
                return Resolve(metadata, MetadataTokens.GetToken(metadata.GetMethodSpecification((MethodSpecificationHandle)handle).Method));
            default:
                return null;
        }
    }

    /// <summary>The simple name of the assembly a type (or a generic type's instantiation) is declared in.</summary>
    internal static string AssemblyOf(MetadataReader metadata, EntityHandle handle)
    {
        switch (handle.Kind)
        {
            case HandleKind.TypeReference:
                var reference = metadata.GetTypeReference((TypeReferenceHandle)handle);
                return reference.ResolutionScope.Kind switch
                {
                    HandleKind.AssemblyReference => metadata.GetString(metadata.GetAssemblyReference((AssemblyReferenceHandle)reference.ResolutionScope).Name),
                    HandleKind.TypeReference => AssemblyOf(metadata, reference.ResolutionScope),
                    _ => metadata.GetString(metadata.GetAssemblyDefinition().Name),
                };
            case HandleKind.TypeSpecification:
                var blob = metadata.GetBlobReader(metadata.GetTypeSpecification((TypeSpecificationHandle)handle).Signature);
                if (blob.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance)
                {
                    return "";
                }
                blob.ReadSignatureTypeCode();
                return AssemblyOf(metadata, blob.ReadTypeHandle());
            case HandleKind.MethodDefinition:
            case HandleKind.TypeDefinition:
                return metadata.GetString(metadata.GetAssemblyDefinition().Name);
            default:
                return "";
        }
    }

    /// <summary>Types by their full names, generics by their definitions': all a call's target is matched by.</summary>
    internal sealed class Names : ISignatureTypeProvider<string, object?>, ICustomAttributeTypeProvider<string>
    {
        public static readonly Names Instance = new();

        public static string Of(MetadataReader metadata, EntityHandle handle) => handle.Kind switch
        {
            HandleKind.TypeDefinition => Instance.GetTypeFromDefinition(metadata, (TypeDefinitionHandle)handle, 0),
            HandleKind.TypeReference => Instance.GetTypeFromReference(metadata, (TypeReferenceHandle)handle, 0),
            HandleKind.TypeSpecification => metadata.GetTypeSpecification((TypeSpecificationHandle)handle).DecodeSignature(Instance, null),
            HandleKind.MethodDefinition => Of(metadata, metadata.GetMethodDefinition((MethodDefinitionHandle)handle).GetDeclaringType()),
            _ => "",
        };

        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => "System." + typeCode switch
        {
            PrimitiveTypeCode.IntPtr => "IntPtr",
            PrimitiveTypeCode.UIntPtr => "UIntPtr",
            _ => typeCode.ToString(),
        };

        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
        {
            var type = reader.GetTypeDefinition(handle);
            var name = reader.GetString(type.Name);
            return type.GetDeclaringType() is { IsNil: false } outer
                ? $"{GetTypeFromDefinition(reader, outer, 0)}+{name}"
                : Qualified(reader.GetString(type.Namespace), name);
        }

        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            var type = reader.GetTypeReference(handle);
            var name = reader.GetString(type.Name);
            return type.ResolutionScope.Kind == HandleKind.TypeReference
                ? $"{GetTypeFromReference(reader, (TypeReferenceHandle)type.ResolutionScope, 0)}+{name}"
                : Qualified(reader.GetString(type.Namespace), name);
        }

        private static string Qualified(string ns, string name) => ns.Length == 0 ? name : $"{ns}.{name}";

        public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
            reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);

        // A generic instantiation is matched by its definition: Builder`1, never Builder`1<Note>.
        public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) => genericType;

        public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[]";

        public string GetSZArrayType(string elementType) => elementType + "[]";

        public string GetByReferenceType(string elementType) => elementType + "&";

        public string GetPointerType(string elementType) => elementType + "*";

        public string GetPinnedType(string elementType) => elementType;

        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;

        public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr";

        public string GetGenericMethodParameter(object? genericContext, int index) => "!!" + index.ToString(CultureInfo.InvariantCulture);

        public string GetGenericTypeParameter(object? genericContext, int index) => "!" + index.ToString(CultureInfo.InvariantCulture);

        public string GetSystemType() => "System.Type";

        public bool IsSystemType(string type) => type == "System.Type";

        public string GetTypeFromSerializedName(string name) => name.Split(',')[0].Trim();

        public PrimitiveTypeCode GetUnderlyingEnumType(string type) => PrimitiveTypeCode.Int32;
    }
}
