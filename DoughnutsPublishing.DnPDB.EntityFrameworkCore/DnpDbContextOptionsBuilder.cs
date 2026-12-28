using DoughnutsPublishing.DnPDB.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore;

/// <summary>DnPDB settings of a DbContext.</summary>
public sealed class DnpDbContextOptionsBuilder(DbContextOptionsBuilder optionsBuilder)
    : RelationalDbContextOptionsBuilder<DnpDbContextOptionsBuilder, DnpOptionsExtension>(optionsBuilder)
{
    /// <summary>Repeats an operation that failed because another transaction was writing.</summary>
    public DnpDbContextOptionsBuilder EnableRetryOnFailure(int maxRetryCount = 6, TimeSpan? maxRetryDelay = null) =>
        ExecutionStrategy(d => new DnpRetryingExecutionStrategy(d, maxRetryCount, maxRetryDelay ?? TimeSpan.FromSeconds(30)));
}
