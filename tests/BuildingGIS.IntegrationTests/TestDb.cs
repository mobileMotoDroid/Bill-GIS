using BuildingGIS.Application.Ports;
using BuildingGIS.Infrastructure;
using BuildingGIS.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace BuildingGIS.IntegrationTests;

/// <summary>
/// Per-test fixture: temp-directory SQLite file (never in-memory — WAL/lock behavior
/// requires a real file), real SpatiaLite native binaries, injectable user context.
/// </summary>
public sealed class TestDb : IAsyncDisposable
{
    public string Dir { get; }
    public string DbPath { get; }
    public ServiceProvider Sp { get; }
    public TestUserAccessor Users { get; } = new();

    private TestDb(string dir, ServiceProvider sp)
    {
        Dir = dir;
        DbPath = Path.Combine(dir, "test.sqlite");
        Sp = sp;
    }

    public static async Task<TestDb> CreateAsync(Action<TestUserAccessor>? configureUser = null,
        bool spatialiteNativeDirOverride = false)
    {
        var dir = Path.Combine(Path.GetTempPath(), "bgis-it-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var dbPath = Path.Combine(dir, "test.sqlite");
        var users = new TestUserAccessor();
        var services = new ServiceCollection();
        services.AddBuildingGis(new SqliteOptions
        {
            DbPath = dbPath,
            SpatialiteNativeDir = spatialiteNativeDirOverride
                ? Path.Combine(dir, "no-native-here")
                : null,
        }, fixtureDirectory: dir);
        services.AddSingleton<ICurrentUserAccessor>(users);
        var sp = services.BuildServiceProvider();
        var db = new TestDb(dir, sp) { };
        if (!spatialiteNativeDirOverride)
            await DependencyInjection.InitializeDatabaseAsync(sp, bootstrapAdmin: false);
        else
            await sp.GetRequiredService<SqliteConnectionFactory>().InitializeAsync(default);
        configureUser?.Invoke(users);
        return db;
    }

    /// <summary>Runs raw SQL inside the write queue; throws on failure.</summary>
    public async Task SeedAsync(string sql, params (string, object?)[] parameters)
    {
        var r = await SeedTask(sql, parameters);
        if (!r.IsSuccess) throw new InvalidOperationException(r.Error!.SafeMessage + " | " + r.Error.CorrelationId);
    }

    /// <summary>Runs raw SQL inside the write queue's transaction; returns the Result.</summary>
    public async Task<BuildingGIS.Domain.Common.Result> SeedTask(string sql, params (string, object?)[] parameters)
    {
        var queue = Sp.GetRequiredService<IWriteQueue>();
        var r = await queue.EnqueueAsync(async (ctx, ct) =>
        {
            foreach (var stmt in sql.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var c = ((SqliteConnection)ctx.Connection).CreateCommand();
                c.Transaction = (SqliteTransaction)ctx.Transaction;
                c.CommandText = stmt;
                foreach (var (n, v) in parameters)
                    c.Parameters.AddWithValue(n, v ?? DBNull.Value);
                await c.ExecuteNonQueryAsync(ct);
                c.Dispose();
            }
            return BuildingGIS.Domain.Common.Result.Ok();
        });
        return r;
    }

    public async Task<long> ScalarAsync(string sql)
    {
        var factory = Sp.GetRequiredService<SqliteConnectionFactory>();
        await using var h = await factory.OpenReadAsync(default);
        var c = ((SqliteConnection)h.Connection).CreateCommand();
        c.CommandText = sql;
        var v = await c.ExecuteScalarAsync();
        return v is null or DBNull ? 0 : Convert.ToInt64(v);
    }

    public async ValueTask DisposeAsync()
    {
        if (Sp.GetService<SqliteWriteQueue>() is { } q) await q.DisposeAsync();
        await Sp.DisposeAsync();
        try { Directory.Delete(Dir, recursive: true); } catch { }
    }
}

/// <summary>Controllable user context for RBAC tests.</summary>
public sealed class TestUserAccessor : ICurrentUserAccessor
{
    public static readonly LocalUserContextSnapshot Admin = new(
        "S-1-5-test-admin", "Test Admin",
        new HashSet<string> { "admin" },
        new HashSet<string> { "admin", "map.read", "amount.read", "gis.edit", "data.import", "data.export", "audit.read" },
        new HashSet<string>());

    public static readonly LocalUserContextSnapshot BranchViewer = new(
        "S-1-5-test-viewer", "Branch Viewer",
        new HashSet<string>(),
        new HashSet<string> { "map.read", "amount.read" },
        new HashSet<string> { "B1" });

    public static readonly LocalUserContextSnapshot NoAmountViewer = new(
        "S-1-5-test-noamount", "No Amount Viewer",
        new HashSet<string>(),
        new HashSet<string> { "map.read" },
        new HashSet<string> { "B1" });

    public static readonly LocalUserContextSnapshot Denied = new(
        "", "", new HashSet<string>(), new HashSet<string>(), new HashSet<string>());

    public LocalUserContextSnapshot Current { get; set; } = Admin;
    public Task<LocalUserContextSnapshot> GetAsync(CancellationToken ct) => Task.FromResult(Current);
}
