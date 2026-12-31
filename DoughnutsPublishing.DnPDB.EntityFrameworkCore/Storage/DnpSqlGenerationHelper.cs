using System.Text;
using DoughnutsPublishing.DnPDB.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Storage;

/// <summary>Writes parameters as <c>:name</c>, the ISO form. For MySQL they are <c>@name</c>, and names stand in backticks.</summary>
public sealed class DnpSqlGenerationHelper(RelationalSqlGenerationHelperDependencies dependencies, DnpSingletonOptions options) : RelationalSqlGenerationHelper(dependencies)
{
    public override string GenerateParameterNamePlaceholder(string name) => (options.MySql ? "@" : ":") + name.TrimStart('@', ':');
    public override void GenerateParameterNamePlaceholder(StringBuilder builder, string name) => builder.Append(GenerateParameterNamePlaceholder(name));

    public override string EscapeIdentifier(string identifier) => options.MySql ? identifier.Replace("`", "``") : base.EscapeIdentifier(identifier);
    public override void EscapeIdentifier(StringBuilder builder, string identifier) => builder.Append(EscapeIdentifier(identifier));
    public override string DelimitIdentifier(string identifier) => options.MySql ? $"`{EscapeIdentifier(identifier)}`" : base.DelimitIdentifier(identifier);
    public override void DelimitIdentifier(StringBuilder builder, string identifier) => builder.Append(DelimitIdentifier(identifier));
}
