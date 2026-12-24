using System;
using Microsoft.Data.Sqlite;

namespace MakeItOffline.Tests.Fixtures;

/// <summary>
/// A database in memory that each context opens with a connection of its own, as in the app: two threads cannot use
/// one connection at the same time, so a test that shares one fails now and then on a busy computer.
/// </summary>
public static class TestDatabase
{
    /// <summary>
    /// The connection that keeps a new database in memory: open it for as long as the test runs, and give the contexts
    /// its <see cref="SqliteConnection.ConnectionString"/>, not the connection.
    /// </summary>
    public static SqliteConnection InMemory() => new($"Data Source=test-{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
}
