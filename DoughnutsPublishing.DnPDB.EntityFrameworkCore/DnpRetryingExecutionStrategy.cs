using DoughnutsPublishing.DnPDB;
using Microsoft.EntityFrameworkCore.Storage;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore;

/// <summary>Repeats an operation after an error that <see cref="DnpDbException.IsTransient"/> marks as temporary.</summary>
public class DnpRetryingExecutionStrategy(ExecutionStrategyDependencies dependencies, int maxRetryCount, TimeSpan maxRetryDelay)
    : ExecutionStrategy(dependencies, maxRetryCount, maxRetryDelay)
{
    protected override bool ShouldRetryOn(Exception exception) => exception is DnpDbException { IsTransient: true };
}
