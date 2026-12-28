using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Metadata;

public sealed class DnpLoggingDefinitions : RelationalLoggingDefinitions;

public sealed class DnpConventionSetBuilder(ProviderConventionSetBuilderDependencies dependencies, RelationalConventionSetBuilderDependencies relationalDependencies)
    : RelationalConventionSetBuilder(dependencies, relationalDependencies);

/// <summary>Marks the columns whose values the database numbers.</summary>
public sealed class DnpAnnotationProvider(RelationalAnnotationProviderDependencies dependencies) : RelationalAnnotationProvider(dependencies)
{
    public const string Identity = "DnPDB:Identity";

    public override IEnumerable<IAnnotation> For(IColumn column, bool designTime)
    {
        foreach (var annotation in base.For(column, designTime)) yield return annotation;
        if (column is { DefaultValue: null, DefaultValueSql: null, ComputedColumnSql: null } && column.PropertyMappings.Any(IsIdentity))
            yield return new Annotation(Identity, true);
    }

    private static bool IsIdentity(IColumnMapping mapping)
    {
        var property = mapping.Property;
        if (property.ValueGenerated != ValueGenerated.OnAdd || property.GetContainingForeignKeys().Any(k => !IsInheritance(k))) return false;
        // Where one entity has several tables, the first gives the number to the others
        if (mapping.TableMapping.TypeBase != property.DeclaringType || mapping.TableMapping.IsSplitEntityTypePrincipal == false) return false;
        var type = property.GetTypeMapping().Converter?.ProviderClrType ?? property.ClrType;
        type = Nullable.GetUnderlyingType(type) ?? type;
        // With a table for each type, the key of the derived one refers to that of the base
        static bool IsInheritance(IForeignKey k) => k.PrincipalKey.Properties.SequenceEqual(k.Properties) && k.PrincipalEntityType.IsAssignableFrom(k.DeclaringEntityType);
        return type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(uint) || type == typeof(ushort)
            || type == typeof(byte) || type == typeof(sbyte);
    }
}
