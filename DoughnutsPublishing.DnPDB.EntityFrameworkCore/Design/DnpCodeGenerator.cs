using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Scaffolding;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Design;

/// <summary>Writes UseDnPDB(...) into the context that dotnet ef dbcontext scaffold makes.</summary>
public sealed class DnpCodeGenerator(ProviderCodeGeneratorDependencies dependencies) : ProviderCodeGenerator(dependencies)
{
    private static readonly MethodInfo Use = typeof(DnpDbContextOptionsExtensions).GetMethod(nameof(DnpDbContextOptionsExtensions.UseDnPDB),
        [typeof(DbContextOptionsBuilder), typeof(string), typeof(Action<DnpDbContextOptionsBuilder>)])!;

    public override MethodCallCodeFragment GenerateUseProvider(string connectionString, MethodCallCodeFragment? providerOptions) =>
        new(Use, providerOptions == null ? [connectionString] : [connectionString, new NestedClosureCodeFragment("x", providerOptions)]);
}
