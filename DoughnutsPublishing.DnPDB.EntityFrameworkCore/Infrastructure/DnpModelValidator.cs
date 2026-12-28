using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Infrastructure;

/// <summary>Refuses what the provider cannot do when the model is built, rather than with the first query.</summary>
public sealed class DnpModelValidator(ModelValidatorDependencies dependencies, RelationalModelValidatorDependencies relationalDependencies)
    : RelationalModelValidator(dependencies, relationalDependencies)
{
    public override void Validate(IModel model, IDiagnosticsLogger<DbLoggerCategory.Model.Validation> logger)
    {
        foreach (var entity in model.GetEntityTypes())
        {
            if (entity.IsMappedToJson() || entity.GetComplexProperties().Any(p => p.ComplexType.IsMappedToJson()))
                throw new NotSupportedException($"'{entity.DisplayName()}' is mapped to JSON with ToJson(), which the DnPDB provider does not support. Use tables, or a string property with a value converter.");
            foreach (var p in entity.GetDeclaredProperties())
                if (p is { IsConcurrencyToken: true, ValueGenerated: ValueGenerated.OnAddOrUpdate } && p.GetComputedColumnSql() == null)
                    throw new NotSupportedException($"'{entity.DisplayName()}.{p.Name}' is a row version, which DnPDB does not maintain. Use a property with IsConcurrencyToken() and change it yourself, for example a Guid.");
        }
        base.Validate(model, logger);
    }
}
