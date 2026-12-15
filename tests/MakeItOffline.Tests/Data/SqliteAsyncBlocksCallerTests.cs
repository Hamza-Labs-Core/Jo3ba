using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.Data;

/// <summary>
/// Why the window froze for seconds after each finished download: Microsoft.Data.Sqlite has no asynchronous I/O, so an
/// awaited EF Core query runs entirely on the thread that starts it. Queries the window waits for must therefore be
/// started on a background thread (<c>UiThread.QueryAsync</c>). If a future SQLite provider becomes truly
/// asynchronous these tests fail, and that rule can be revisited.
/// </summary>
public sealed class SqliteAsyncBlocksCallerTests : IDisposable
{
    private static readonly TimeSpan Work = TimeSpan.FromMilliseconds(300);
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<MakeItOfflineDbContext> _options;

    public SqliteAsyncBlocksCallerTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        // A query that takes a while and tells which thread ran it
        _connection.CreateFunction("slow_thread_id", () =>
        {
            Thread.Sleep(Work);
            return Environment.CurrentManagedThreadId;
        });
        _options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using var context = new MakeItOfflineDbContext(_options);
        context.Database.EnsureCreated();
    }

    public void Dispose() => _connection.Dispose();

    [Fact]
    public async Task AdoNetExecuteScalarAsync_RunsTheQueryOnTheCallingThreadBeforeReturning()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT slow_thread_id()";
        var caller = Environment.CurrentManagedThreadId;
        var watch = Stopwatch.StartNew();

        var task = command.ExecuteScalarAsync();

        watch.Elapsed.Should().BeGreaterThanOrEqualTo(Work - TimeSpan.FromMilliseconds(20), "the 'async' call does the work before it returns");
        task.IsCompleted.Should().BeTrue();
        Convert.ToInt32(await task).Should().Be(caller);
    }

    [Fact]
    public async Task EfCoreToListAsync_RunsTheQueryOnTheCallingThreadBeforeReturning()
    {
        using var context = new MakeItOfflineDbContext(_options);
        var caller = Environment.CurrentManagedThreadId;
        var watch = Stopwatch.StartNew();

        var task = context.Database.SqlQueryRaw<int>("SELECT slow_thread_id() AS \"Value\"").ToListAsync();

        watch.Elapsed.Should().BeGreaterThanOrEqualTo(Work - TimeSpan.FromMilliseconds(20), "EF Core awaits the provider, which never yields");
        task.IsCompleted.Should().BeTrue();
        (await task).Single().Should().Be(caller);
    }
}
