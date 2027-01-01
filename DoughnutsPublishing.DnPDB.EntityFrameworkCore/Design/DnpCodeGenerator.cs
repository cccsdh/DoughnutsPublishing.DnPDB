using System.Reflection;
using DoughnutsPublishing.DnPDB.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Scaffolding;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Design;

/// <summary>Writes UseDnPDB(...) into the context that dotnet ef dbcontext scaffold makes.</summary>
public sealed class DnpCodeGenerator(ProviderCodeGeneratorDependencies dependencies, DnpSingletonOptions singleton) : ProviderCodeGenerator(dependencies)
{
    private static readonly MethodInfo Use = typeof(DnpDbContextOptionsExtensions).GetMethod(nameof(DnpDbContextOptionsExtensions.UseDnPDB),
        [typeof(DbContextOptionsBuilder), typeof(string), typeof(Action<DnpDbContextOptionsBuilder>)])!;

    public override MethodCallCodeFragment GenerateUseProvider(string connectionString, MethodCallCodeFragment? providerOptions)
    {
        // A context for one of these must say so
        if (DnpSingletonOptions.Written(singleton.Dialect) != DnpDialect.Iso && new DnpDbConnectionStringBuilder(connectionString).Dialect == null) connectionString = connectionString.TrimEnd(';') + $";Dialect={singleton.Dialect.ToString().ToUpperInvariant()}";
        return new(Use, providerOptions == null ? [connectionString] : [connectionString, new NestedClosureCodeFragment("x", providerOptions)]);
    }
}
