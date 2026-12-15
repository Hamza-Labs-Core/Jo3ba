using Xunit;

namespace MakeItOffline.Tests.Helpers;

/// <summary>
/// The test classes that call <c>SqliteConnection.ClearAllPools()</c>, directly or through
/// <c>DatabaseProfileService</c>. That call is process-wide: it closes the pooled connection handles of every
/// database, so a class running in parallel can get "Cannot access a disposed object. Object name:
/// 'SQLitePCL.sqlite3'" on a connection it just took from its own pool. Classes in this collection run alone,
/// after the parallel ones.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SqlitePoolCollection
{
    public const string Name = "Clears every SQLite connection pool";
}
