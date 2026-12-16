using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Levee.Cli.Tests;

/// <summary>An app's assembly as its build leaves it: compiled from source into a directory, beside the Levee assemblies it names.</summary>
internal static class BuiltAssembly
{
    public static string Compile(string directory, string name, string source)
    {
        var output = Directory.CreateDirectory(directory).FullName;
        string[] levee = [typeof(LeveeRoleAttribute).Assembly.Location, typeof(Levee.Http.ProviderAttribute).Assembly.Location];
        foreach (var dll in levee)
        {
            File.Copy(dll, Path.Combine(output, Path.GetFileName(dll)), overwrite: true);
        }
        var compilation = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(source)],
            [.. Generated.Framework(Generated.Runtime), .. levee.Select(dll => MetadataReference.CreateFromFile(dll))],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var path = Path.Combine(output, name + ".dll");
        var emitted = compilation.Emit(path);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        return path;
    }
}
