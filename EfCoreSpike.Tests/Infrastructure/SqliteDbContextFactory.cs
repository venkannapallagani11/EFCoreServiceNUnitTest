using EfCoreSpike.Api.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace EfCoreSpike.Tests.Infrastructure;

/// <summary>
/// Shared factory for SQLite in-memory AppDbContext instances.
///
/// A single SqliteConnection is opened and kept alive for the factory's lifetime.
/// Every CreateContext() call uses that same connection so all contexts share
/// the same in-memory database. Closing the connection would destroy the database.
/// </summary>
public sealed class SqliteDbContextFactory : IDisposable
{
    private readonly SqliteConnection _connection;

    public SqliteDbContextFactory()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
    }

    /// <summary>
    /// Returns a new AppDbContext wired to the shared in-memory SQLite database.
    /// Calls EnsureCreated() to apply the EF model (tables, indexes, constraints).
    /// </summary>
    public AppDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .Options;

        var context = new AppDbContext(options);
        context.Database.EnsureCreated();
        return context;
    }

    public void Dispose() => _connection.Dispose();
}

/// <summary>
/// NUnit global setup fixture — creates a single SqliteDbContextFactory for the
/// entire test run, mirroring xUnit's ICollectionFixture pattern.
/// </summary>
[SetUpFixture]
public class SqliteTestSetup
{
    public static SqliteDbContextFactory? Factory { get; private set; }

    [OneTimeSetUp]
    public void GlobalSetup()
    {
        Factory = new SqliteDbContextFactory();
    }

    [OneTimeTearDown]
    public void GlobalTeardown()
    {
        Factory?.Dispose();
    }
}
