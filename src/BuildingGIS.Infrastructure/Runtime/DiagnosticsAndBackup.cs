using BuildingGIS.Contracts;
using BuildingGIS.Domain.Common;
using BuildingGIS.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;

namespace BuildingGIS.Infrastructure.Runtime;

/// <summary>S35 診断: PRAGMA/versions/file stats + write-enable state.</summary>
public sealed class DiagnosticsService : IDiagnosticsService
{
    private readonly SqliteConnectionFactory _factory;

    public DiagnosticsService(SqliteConnectionFactory factory) => _factory = factory;

    public async Task<DiagnosticsDto> GetAsync(CancellationToken ct = default)
    {
        var messages = new List<string>();
        long fileBytes = 0;
        try { fileBytes = new FileInfo(_factory.DbPath).Length; } catch { }

        string sqliteVer = "", journal = "", schema = "";
        var fk = false;
        await using var handle = await _factory.OpenReadAsync(ct).ConfigureAwait(false);
        var conn = (SqliteConnection)handle.Connection;
        using (var c = conn.CreateCommand())
        {
            c.CommandText = "SELECT sqlite_version()";
            sqliteVer = c.ExecuteScalar()?.ToString() ?? "";
            c.CommandText = "PRAGMA journal_mode";
            journal = c.ExecuteScalar()?.ToString() ?? "";
            c.CommandText = "PRAGMA foreign_keys";
            fk = Convert.ToInt32(c.ExecuteScalar()) == 1;
            c.CommandText = "SELECT COALESCE(MAX(version),0) FROM schema_migrations";
            schema = c.ExecuteScalar()?.ToString() ?? "0";
        }
        if (_factory.SpatialiteStatus != SpatialiteStatus.Loaded)
            messages.Add("SpatiaLite がロードされていません。書込は禁止状態です。");
        if (journal != "wal") messages.Add("journal_mode が WAL ではありません。");
        if (!fk) messages.Add("foreign_keys が OFF です。");
        return new DiagnosticsDto(
            Path.GetFullPath(_factory.DbPath), fileBytes, schema, sqliteVer,
            _factory.SpatialiteVersion, _factory.SpatialiteStatus == SpatialiteStatus.Loaded,
            journal, fk, _factory.SpatialiteStatus == SpatialiteStatus.Loaded, messages);
    }
}

/// <summary>O34 バックアップ（SQLite Backup API でオンラインバックアップ）/復元検証.</summary>
public sealed class BackupService : IBackupService
{
    private readonly SqliteConnectionFactory _factory;

    public BackupService(SqliteConnectionFactory factory) => _factory = factory;

    public async Task<Result<string>> BackupAsync(string destinationDirectory, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(destinationDirectory))
            return Result.Fail<string>(ErrorCode.Validation, "出力先が空です。");
        var dir = Path.GetFullPath(destinationDirectory);
        if (dir.StartsWith(@"\\", StringComparison.Ordinal))
            return Result.Fail<string>(ErrorCode.Validation, "共有パス（UNC）への出力はできません。");
        try
        {
            Directory.CreateDirectory(dir);
            var dest = Path.Combine(dir, $"buildinggis-backup-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}.sqlite");
            await using var handle = await _factory.OpenReadAsync(ct).ConfigureAwait(false);
            var src = (SqliteConnection)handle.Connection;
            var destConn = new SqliteConnection($"Data Source={dest}");
            await destConn.OpenAsync(ct).ConfigureAwait(false);
            await using (destConn.ConfigureAwait(false))
                src.BackupDatabase(destConn);
            return Result.Ok(dest);
        }
        catch (Exception ex)
        {
            return Result.Fail<string>(ErrorCode.Busy, "バックアップに失敗しました。", retryable: true, ex.Message);
        }
    }

    public async Task<Result> RestoreVerifyAsync(string backupPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(backupPath) || !File.Exists(backupPath))
            return Result.Fail(ErrorCode.NotFound, "バックアップファイルが見つかりません。");
        try
        {
            await using var conn = new SqliteConnection(
                new SqliteConnectionStringBuilder { DataSource = backupPath, Mode = SqliteOpenMode.ReadOnly }.ToString());
            await conn.OpenAsync(ct).ConfigureAwait(false);
            using var c = conn.CreateCommand();
            c.CommandText = "PRAGMA integrity_check";
            var result = c.ExecuteScalar()?.ToString();
            if (result != "ok")
                return Result.Fail(ErrorCode.DbCorrupt, "バックアップの整合性チェックに失敗しました。");
            return Result.Ok();
        }
        catch (Exception ex)
        {
            return Result.Fail(ErrorCode.DbCorrupt, "バックアップを開けません。", retryable: false, ex.Message);
        }
    }
}
