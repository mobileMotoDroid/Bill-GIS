using BuildingGIS.Application.Ports;
using BuildingGIS.Contracts;
using BuildingGIS.Domain.Common;
using BuildingGIS.Domain.Entities;
using BuildingGIS.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BuildingGIS.IntegrationTests;

/// <summary>P1-03 同期: 冪等・重複 source_id 吸収・旧版再送は最新維持・監査記録.</summary>
public class SyncTests
{
    private static string FixtureLine(string sid, string updatedAt, string name)
        => $"{{\"table\":\"buildings\",\"source_id\":\"{sid}\",\"updated_at\":\"{updatedAt}\"," +
           $"\"values\":{{\"name\":\"{name}\",\"lon\":\"139.5\",\"lat\":\"35.5\"}}}}";

    [Fact]
    public async Task Run_IsIdempotent_AndSkipsStaleResend()
    {
        await using var db = await TestDb.CreateAsync();
        var fx = Path.Combine(db.Dir, "kikan.jsonl");
        await File.WriteAllTextAsync(fx, string.Join('\n',
            FixtureLine("K1", "2024-01-02T00:00:00+00:00", "ビル1"),
            FixtureLine("K1", "2024-01-02T00:00:00+00:00", "ビル1重複"), // same source_id twice
            FixtureLine("K2", "2024-01-02T00:00:00+00:00", "ビル2")));

        var sync = db.Sp.GetRequiredService<ISyncService>();
        var r1 = await sync.RunAsync("kikan");
        Assert.True(r1.IsSuccess, r1.Error?.SafeMessage);
        Assert.Equal(2, await db.ScalarAsync("SELECT COUNT(*) FROM buildings"));

        // re-run → no new rows
        var r2 = await sync.RunAsync("kikan");
        Assert.True(r2.IsSuccess);
        Assert.Equal(2, await db.ScalarAsync("SELECT COUNT(*) FROM buildings"));

        // stale resend (older updated_at) must not overwrite
        await File.WriteAllTextAsync(fx, FixtureLine("K1", "2024-01-01T00:00:00+00:00", "旧名"));
        var r3 = await sync.RunAsync("kikan");
        Assert.True(r3.IsSuccess);
        var name = await db.ScalarAsync("SELECT COUNT(*) FROM buildings WHERE source_id='K1' AND name='旧名'");
        Assert.Equal(0, name);

        // checkpoint recorded
        Assert.Equal(1, await db.ScalarAsync(
            "SELECT COUNT(*) FROM sync_checkpoints WHERE source_system='kikan' AND last_status='success'"));
        // audit row exists
        Assert.True(await db.ScalarAsync("SELECT COUNT(*) FROM audit_events WHERE action='sync.run'") >= 3);
    }
}

/// <summary>O25 取込: 検証→コミット、検証後改竄で拒否、idempotencyKey 衝突で Conflict.</summary>
public class ImportTests
{
    private static async Task<(string path, string hash)> WriteCsvAsync(TestDb db, string content)
    {
        var path = Path.Combine(db.Dir, "import.csv");
        await File.WriteAllTextAsync(path, content);
        var bytes = await File.ReadAllBytesAsync(path);
        return (path, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)));
    }

    private const string Csv =
        "source_id,name,lon,lat,address_raw\n" +
        "B-1,テストビル,139.7,35.6,東京都千代田区\n" +
        "B-2,境界ビル,140.0,36.0,\n";

    [Fact]
    public async Task Validate_ThenCommit_AppliesRows()
    {
        await using var db = await TestDb.CreateAsync();
        var (path, hash) = await WriteCsvAsync(db, Csv);
        var import = db.Sp.GetRequiredService<IImportService>();

        var v = await import.ValidateAsync(path, "buildings");
        Assert.True(v.IsSuccess, v.Error?.SafeMessage);
        Assert.Equal(2, v.Value!.ValidRows);
        Assert.Empty(v.Value.RowErrors);

        var c = await import.CommitAsync(v.Value.ValidationId, hash, "key-1");
        Assert.True(c.IsSuccess, c.Error?.SafeMessage);
        Assert.Equal("completed", c.Value!.Status);
        Assert.Equal(2, c.Value.Applied);
        Assert.Equal(2, await db.ScalarAsync("SELECT COUNT(*) FROM buildings"));

        // same key + same hash → returns existing job (冪等)
        var c2 = await import.CommitAsync(v.Value.ValidationId, hash, "key-1");
        Assert.True(c2.IsSuccess);
        Assert.Equal(c.Value.JobId, c2.Value!.JobId);
    }

    [Fact]
    public async Task Commit_RejectsPostValidationTamper_AndKeyConflict()
    {
        await using var db = await TestDb.CreateAsync();
        var (path, hash) = await WriteCsvAsync(db, Csv);
        var import = db.Sp.GetRequiredService<IImportService>();
        var v = await import.ValidateAsync(path, "buildings");
        Assert.True(v.IsSuccess);

        // tamper the file after validation
        await File.AppendAllTextAsync(path, "B-3,改竄,1,1,\n");
        var c = await import.CommitAsync(v.Value!.ValidationId, hash, "key-2");
        Assert.False(c.IsSuccess);
        Assert.Equal(ErrorCode.Validation, c.Error!.Code);

        // idempotency key conflict: existing job key + different hash
        var (path2, hash2) = await WriteCsvAsync(db, Csv);
        var v2 = await import.ValidateAsync(path2, "buildings");
        var ok = await import.CommitAsync(v2.Value!.ValidationId, hash2, "key-3");
        Assert.True(ok.IsSuccess);
        var conflict = await import.CommitAsync(v2.Value!.ValidationId, "0" + hash2[1..], "key-3");
        Assert.False(conflict.IsSuccess);
    }

    [Fact]
    public async Task Validate_RejectsBadRows()
    {
        await using var db = await TestDb.CreateAsync();
        var (path, _) = await WriteCsvAsync(db,
            "source_id,name,lon,lat\n" +
            "B-1,,139.7,35.6\n" +   // name missing
            "B-2,x,35.0,137.0\n"); // swapped coords → range violation
        var import = db.Sp.GetRequiredService<IImportService>();
        var v = await import.ValidateAsync(path, "buildings");
        Assert.True(v.IsSuccess);
        Assert.Equal(0, v.Value!.ValidRows);
        Assert.Equal(2, v.Value.RowErrors.Count);
    }

    [Fact]
    public async Task Validate_RejectsUncPath_AndNonCsv()
    {
        await using var db = await TestDb.CreateAsync();
        var import = db.Sp.GetRequiredService<IImportService>();
        var unc = await import.ValidateAsync(@"\\server\share\x.csv", "buildings");
        Assert.False(unc.IsSuccess);
        Assert.Equal(ErrorCode.Validation, unc.Error!.Code);
        var txt = Path.Combine(db.Dir, "x.txt");
        await File.WriteAllTextAsync(txt, "a,b\n1,2\n");
        var bad = await import.ValidateAsync(txt, "buildings");
        Assert.False(bad.IsSuccess);
    }
}

/// <summary>O38 位置更新: 楽観ロック・監査・編集履歴.</summary>
public class EditingTests
{
    private static async Task SeedAsync(TestDb db)
        => await db.SeedAsync(@"
INSERT INTO buildings(id,name,location,version,source_system,source_id,updated_at)
 VALUES('00000000-0000-0000-0000-00000000b001','ビル',MakePoint(139.5,35.5,4326),1,'kikan','K1','2024-01-01T00:00:00+00:00')");

    [Fact]
    public async Task UpdateLocation_OptimisticLock_AndAuditTrail()
    {
        await using var db = await TestDb.CreateAsync();
        await SeedAsync(db);
        var svc = db.Sp.GetRequiredService<IBuildingService>();
        var bid = Guid.Parse("00000000-0000-0000-0000-00000000b001");

        var ok = await svc.UpdateLocationAsync(bid, 139.6, 35.6, 1, "現地確認", AccuracyLevel.Verified);
        Assert.True(ok.IsSuccess, ok.Error?.SafeMessage);
        Assert.Equal(2, ok.Value);

        // stale version → conflict
        var stale = await svc.UpdateLocationAsync(bid, 139.7, 35.7, 1, "古い版", AccuracyLevel.Approximate);
        Assert.False(stale.IsSuccess);
        Assert.Equal(ErrorCode.Conflict, stale.Error!.Code);

        // audit + edit history recorded
        Assert.True(await db.ScalarAsync(
            "SELECT COUNT(*) FROM audit_events WHERE action='building.location.update'") >= 1);
        Assert.True(await db.ScalarAsync(
            "SELECT COUNT(*) FROM edit_history WHERE resource_type='building' AND action='location.update'") >= 1);

        // out-of-range coords rejected at validation
        var bad = await svc.UpdateLocationAsync(bid, 35.0, 137.0, 2, "座標入替", AccuracyLevel.Verified);
        Assert.False(bad.IsSuccess);
        Assert.Equal(ErrorCode.Validation, bad.Error!.Code);
    }

    [Fact]
    public async Task UpdateLocation_RequiresGisEdit()
    {
        await using var db = await TestDb.CreateAsync(u => u.Current = TestUserAccessor.BranchViewer);
        await SeedAsync(db);
        var svc = db.Sp.GetRequiredService<IBuildingService>();
        var repo = db.Sp.GetRequiredService<IBuildingRepository>();
        var b = (await repo.SearchAsync(null, null, null, null, 1, default)).Items[0];
        var r = await svc.UpdateLocationAsync(b.Id, 139.6, 35.6, 1, "権限なし", AccuracyLevel.Verified);
        Assert.False(r.IsSuccess);
        Assert.Equal(ErrorCode.Forbidden, r.Error!.Code);
    }
}

/// <summary>O25/O26 出力: CSV 数式注入対策・GeoJSON・UNC 拒否.</summary>
public class ExportTests
{
    [Fact]
    public async Task CsvExport_EscapesFormulaInjection()
    {
        await using var db = await TestDb.CreateAsync();
        await db.SeedAsync(@"
INSERT INTO buildings(id,name,location,source_system,source_id,updated_at)
 VALUES('00000000-0000-0000-0000-00000000b001','=cmd|''/C calc''!A1',MakePoint(139.5,35.5,4326),'kikan','K1','2024-01-01T00:00:00+00:00');
INSERT INTO buildings(id,name,location,source_system,source_id,updated_at)
 VALUES('00000000-0000-0000-0000-00000000b002','+plus',MakePoint(139.6,35.6,4326),'kikan','K2','2024-01-01T00:00:00+00:00')");
        var export = db.Sp.GetRequiredService<IExportService>();
        var dest = Path.Combine(db.Dir, "out.csv");
        var r = await export.CreateAsync("csv", null, DateTimeOffset.UtcNow, dest);
        Assert.True(r.IsSuccess, r.Error?.SafeMessage);
        var lines = await File.ReadAllLinesAsync(dest);
        Assert.Equal(3, lines.Length);
        // formula-injection chars are prefixed with ' so spreadsheets treat them as text
        Assert.Contains("'=cmd", lines[1]);
        Assert.Contains("'+plus", lines[2]);
        Assert.DoesNotContain(",=", lines[1]);
        Assert.DoesNotContain(",+", lines[2]);
    }

    [Fact]
    public async Task GeoJsonExport_WritesFeatureCollection()
    {
        await using var db = await TestDb.CreateAsync();
        await db.SeedAsync(@"
INSERT INTO buildings(id,name,location,source_system,source_id,updated_at)
 VALUES('00000000-0000-0000-0000-00000000b001','ビル',MakePoint(139.5,35.5,4326),'kikan','K1','2024-01-01T00:00:00+00:00')");
        var export = db.Sp.GetRequiredService<IExportService>();
        var dest = Path.Combine(db.Dir, "out.geojson");
        var r = await export.CreateAsync("geojson", null, DateTimeOffset.UtcNow, dest);
        Assert.True(r.IsSuccess, r.Error?.SafeMessage);
        var json = await File.ReadAllTextAsync(dest);
        Assert.Contains("FeatureCollection", json);
        Assert.Contains("139.5", json);
    }

    [Fact]
    public async Task Export_RejectsUncDestination()
    {
        await using var db = await TestDb.CreateAsync();
        var export = db.Sp.GetRequiredService<IExportService>();
        var r = await export.CreateAsync("csv", null, DateTimeOffset.UtcNow, @"\\server\share\o.csv");
        Assert.False(r.IsSuccess);
        Assert.Equal(ErrorCode.Validation, r.Error!.Code);
    }
}

/// <summary>O34 バックアップ/復元検証・S35 診断.</summary>
public class BackupDiagnosticsTests
{
    [Fact]
    public async Task Backup_ThenIntegrityCheck_Passes()
    {
        await using var db = await TestDb.CreateAsync();
        var backup = db.Sp.GetRequiredService<IBackupService>();
        var r = await backup.BackupAsync(Path.Combine(db.Dir, "bk"));
        Assert.True(r.IsSuccess, r.Error?.SafeMessage);
        Assert.True(File.Exists(r.Value));
        var verify = await backup.RestoreVerifyAsync(r.Value!);
        Assert.True(verify.IsSuccess);
    }

    [Fact]
    public async Task Diagnostics_ReportsWalAndSpatialite()
    {
        await using var db = await TestDb.CreateAsync();
        var d = await db.Sp.GetRequiredService<IDiagnosticsService>().GetAsync();
        Assert.Equal("wal", d.JournalMode);
        Assert.True(d.ForeignKeys);
        Assert.True(d.SpatialiteLoaded);
        Assert.True(d.WriteEnabled);
        Assert.Equal("1", d.SchemaVersion);
    }
}

/// <summary>CSV パーサ境界ケース: クォート内カンマ/改行、BOM.</summary>
public class CsvParserTests
{
    [Fact]
    public async Task ParsesQuotedFieldsAndBom()
    {
        await using var db = await TestDb.CreateAsync();
        var path = Path.Combine(db.Dir, "q.csv");
        await File.WriteAllTextAsync(path,
            "﻿a,b\n\"x,y\",\"line1\nline2\"\n1,2\n",
            new System.Text.UTF8Encoding(true));
        var parser = db.Sp.GetRequiredService<ICsvParser>();
        var r = await parser.ParseAsync(path, default);
        Assert.Null(r.Error);
        Assert.Equal(2, r.Rows.Count);
        Assert.Equal("x,y", r.Rows[0]["a"]);
        Assert.Equal("line1\nline2", r.Rows[0]["b"]);
        Assert.Equal("1", r.Rows[1]["a"]);
    }
}
