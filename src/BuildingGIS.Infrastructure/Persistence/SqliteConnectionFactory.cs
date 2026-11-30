using BuildingGIS.Application.Ports;
using BuildingGIS.Domain.Common;
using Microsoft.Data.Sqlite;

namespace BuildingGIS.Infrastructure.Persistence;

public enum SpatialiteStatus { Loaded, NotAvailable }

/// <summary>
/// Creates SQLite connections with the spec PRAGMAs:
/// foreign_keys=ON, busy_timeout, journal_mode=WAL, synchronous=FULL.
/// SpatiaLite is loaded per-connection when native binaries are available;
/// writes are prohibited when unavailable (no spatial metadata possible).
/// </summary>
public sealed class SqliteConnectionFactory
{
    private readonly SqliteOptions _opt;
    private static bool _envPrepared;

    public SqliteConnectionFactory(SqliteOptions options)
    {
        _opt = options ?? throw new ArgumentNullException(nameof(options));
        if (string.IsNullOrWhiteSpace(options.DbPath)) throw new ArgumentException("DbPath is required");
        if (!_envPrepared)
        {
            SpatialiteLoader.PrepareEnvironment(options.SpatialiteNativeDir);
            _envPrepared = true;
        }
    }

    public string DbPath => _opt.DbPath;
    public SpatialiteStatus SpatialiteStatus { get; private set; } = SpatialiteStatus.NotAvailable;
    public string? SpatialiteVersion { get; private set; }

    /// <summary>Tests load and records status. Called once during initialization/migration.</summary>
    public async Task<Result> InitializeAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_opt.DbPath))!);
        await using var conn = OpenCore(SqliteOpenMode.ReadWriteCreate);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        ApplyPragmas(conn, createIfMissing: true);
        SpatialiteVersion = SpatialiteLoader.Load(conn);
        SpatialiteStatus = SpatialiteVersion is not null ? SpatialiteStatus.Loaded : SpatialiteStatus.NotAvailable;
        return Result.Ok();
    }

    private SqliteConnection OpenCore(SqliteOpenMode mode)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = _opt.DbPath,
            Mode = mode,
            Cache = SqliteCacheMode.Default,
        };
        return new SqliteConnection(cs.ToString());
    }

    private void ApplyPragmas(SqliteConnection conn, bool createIfMissing)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "PRAGMA foreign_keys=ON;" +
            $"PRAGMA busy_timeout={_opt.BusyTimeoutMs};" +
            (createIfMissing ? "PRAGMA journal_mode=WAL;" : "") +
            "PRAGMA synchronous=FULL;";
        cmd.ExecuteNonQuery();
    }

    /// <summary>Opens a read connection (Mode=ReadWrite). SpatiaLite loaded if available.</summary>
    public async Task<DbConnectionHandle> OpenReadAsync(CancellationToken ct)
    {
        var conn = OpenCore(SqliteOpenMode.ReadWrite);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        ApplyPragmas(conn, createIfMissing: false);
        if (SpatialiteStatus == SpatialiteStatus.Loaded) SpatialiteLoader.Load(conn);
        return new DbConnectionHandle(conn);
    }

    /// <summary>
    /// Opens the single writer connection (Mode=ReadWriteCreate).
    /// Fails when SpatiaLite unavailable (writes prohibited per spec).
    /// </summary>
    public async Task<Result<DbConnectionHandle>> OpenWriteAsync(CancellationToken ct)
    {
        if (SpatialiteStatus != SpatialiteStatus.Loaded)
            return Result.Fail<DbConnectionHandle>(ErrorCode.ExternalUnavailable,
                "SpatiaLite が利用不可のため書込を停止しています。", retryable: true);
        var conn = OpenCore(SqliteOpenMode.ReadWriteCreate);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        ApplyPragmas(conn, createIfMissing: false);
        SpatialiteLoader.Load(conn);
        return Result.Ok(new DbConnectionHandle(conn));
    }
}

/// <summary>Ambient handle exposing a DbConnection (keeps Application layer free of Sqlite types).</summary>
public sealed class DbConnectionHandle : IAsyncDisposable
{
    public DbConnectionHandle(System.Data.Common.DbConnection connection) => Connection = connection;
    public System.Data.Common.DbConnection Connection { get; }
    public async ValueTask DisposeAsync() => await Connection.DisposeAsync().ConfigureAwait(false);
}
