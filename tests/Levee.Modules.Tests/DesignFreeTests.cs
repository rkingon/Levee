using System.Reflection;
using Levee.EntityFrameworkCore;

namespace Levee.Modules.Tests;

/// <summary>
/// Levee.EntityFrameworkCore compiles against EF's design package for dotnet ef's scaffolding alone: a process without it (a
/// Host, as this one is) reflects over every type, field, property and signature of it, as Levee's own scans and an app's do.
/// </summary>
public sealed class DesignFreeTests
{
    [Fact]
    public void Levees_EF_package_reflects_whole_where_EFs_design_package_isnt()
    {
        Assert.Throws<FileNotFoundException>(() => Assembly.Load("Microsoft.EntityFrameworkCore.Design"));
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

        foreach (var type in typeof(LeveeSchema).Assembly.GetTypes())
        {
            _ = type.BaseType;
            _ = type.GetInterfaces();
            _ = type.GetCustomAttributes(inherit: false);
            foreach (var field in type.GetFields(all))
            {
                _ = field.FieldType;
            }
            foreach (var property in type.GetProperties(all))
            {
                _ = property.PropertyType;
            }
            foreach (var method in type.GetMethods(all))
            {
                _ = method.ReturnType;
                _ = method.GetParameters().Select(p => p.ParameterType).ToList();
            }
        }
    }
}
