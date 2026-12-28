using System.Text;
using Microsoft.EntityFrameworkCore.Storage;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Storage;

/// <summary>Writes parameters as <c>:name</c>, the ISO form.</summary>
public sealed class DnpSqlGenerationHelper(RelationalSqlGenerationHelperDependencies dependencies) : RelationalSqlGenerationHelper(dependencies)
{
    public override string GenerateParameterNamePlaceholder(string name) => ":" + name.TrimStart('@', ':');
    public override void GenerateParameterNamePlaceholder(StringBuilder builder, string name) => builder.Append(GenerateParameterNamePlaceholder(name));
}
