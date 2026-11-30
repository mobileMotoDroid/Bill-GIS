using BuildingGIS.Application.Ports;
using BuildingGIS.Contracts;
using BuildingGIS.Domain.Common;
using BuildingGIS.Domain.Entities;
using BuildingGIS.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BuildingGIS.IntegrationTests;

/// <summary>DB-T 追加観点: FK・rollback・WAL・競合・索引・注入・配賦・座標変換.</summary>
public class RobustnessTests
{
    /// <summary>DB-T04: 存在しない案件への売上挿入は FK 拒否.</summary>
    [Fact]
    public async Task ForeignKey_RejectsOrphanSalesRecord()
    {
        await using var db = await TestDb.CreateAsync();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SeedAsync(@"
INSERT INTO sales_records(id,project_id,accounting_date,amount_yen,source_system,source_id,updated_at)
 VALUES('00000000-0000-0000-0000-00000000c009','00000000-0000-0000-0000-00000000ffff','2024-01-01',100,'k','S9','2024-01-01T00:00:00Z')"));
        Assert.Equal(0, await db.ScalarAsync("SELECT COUNT(*) FROM sales_records"));
    }

    /// <summary>DB-T05: 本体・監査・カーソルは1TXで全ロールバック.</summary>
    [Fact]
    public async Task FailedJob_RollsBackEverything()
    {
        await using var db = await TestDb.CreateAsync();
        var queue = db.Sp.GetRequiredService<IWriteQueue>();
        var commands = db.Sp.GetRequiredService<IWriteCommands>();
        var r = await queue.EnqueueAsync(async (ctx, ct) =>
        {
            await commands.InsertAuditAsync(ctx, new AuditEvent
            {
                Id = Guid.NewGuid(), Actor = "t", Action = "x", Result = "ok",
                CorrelationId = "c", EventAt = DateTimeOffset.UtcNow,
            }, ct);
            return Result.Fail(ErrorCode.Validation, "注入例外");
        });
        Assert.False(r.IsSuccess);
        Assert.Equal(0, await db.ScalarAsync("SELECT COUNT(*) FROM audit_events"));
    }

    /// <summary>DB-T06/07: 読取中のスナップショット整合 + 新規読取で反映.</summary>
    [Fact]
    public async Task Wal_ReadSnapshotIsolation()
    {
        await using var db = await TestDb.CreateAsync();
        var factory = db.Sp.GetRequiredService<SqliteConnectionFactory>();
        await using var snap = await factory.OpenReadAsync(default);
        var conn = (SqliteConnection)snap.Connection;
        var begin = conn.CreateCommand();
        begin.CommandText = "BEGIN";
        await begin.ExecuteNonQueryAsync();

        var c = conn.CreateCommand();
        c.CommandText = "SELECT COUNT(*) FROM buildings";
        Assert.Equal(0L, await c.ExecuteScalarAsync()); // 読取によりスナップショット固定

        await db.SeedAsync(@"
INSERT INTO buildings(id,name,location,source_system,source_id,updated_at)
 VALUES('00000000-0000-0000-0000-00000000b0aa','w',MakePoint(139,35,4326),'k','WA','2024-01-01T00:00:00Z')");

        Assert.Equal(0L, await c.ExecuteScalarAsync()); // スナップショットは書込前
        var rb = conn.CreateCommand();
        rb.CommandText = "ROLLBACK";
        await rb.ExecuteNonQueryAsync();
        Assert.Equal(1L, await c.ExecuteScalarAsync()); // 新規読取で反映
    }

    /// <summary>DB-T08/09: 別接続の書込ロック中は BUSY、解除後は重複なく成功.</summary>
    [Fact]
    public async Task WriteLock_BusyThenRecovery()
    {
        await using var db = await TestDb.CreateAsync();
        var factory = db.Sp.GetRequiredService<SqliteConnectionFactory>();
        var opened = await factory.OpenWriteAsync(default);
        Assert.True(opened.IsSuccess);
        await using var handle = opened.Value!;
        var locker = (SqliteConnection)handle.Connection;
        await using var tx = locker.BeginTransaction();
        var ins = locker.CreateCommand();
        ins.Transaction = tx;
        ins.CommandText = "INSERT INTO buildings(id,name,source_system,source_id,updated_at)" +
            " VALUES('00000000-0000-0000-0000-00000000b0bb','l','k','LB','2024-01-01T00:00:00Z')";
        await ins.ExecuteNonQueryAsync();

        // ロック保持中にキュー経由で書込 → busy_timeout(5s) 後 BUSY
        var r = await db.SeedTask("INSERT INTO buildings(id,name,source_system,source_id,updated_at)" +
            " VALUES('00000000-0000-0000-0000-00000000b0cc','x','k','LC','2024-01-01T00:00:00Z')");
        Assert.False(r.IsSuccess);

        tx.Rollback();
        var r2 = await db.SeedTask("INSERT INTO buildings(id,name,source_system,source_id,updated_at)" +
            " VALUES('00000000-0000-0000-0000-00000000b0cc','x','k','LC','2024-01-01T00:00:00Z')");
        Assert.True(r2.IsSuccess);
        Assert.Equal(1, await db.ScalarAsync("SELECT COUNT(*) FROM buildings WHERE source_id='LC'"));
    }

    /// <summary>DB-T10: 並行書込は単一キューで順序処理.</summary>
    [Fact]
    public async Task WriteQueue_SerializesConcurrentJobs()
    {
        await using var db = await TestDb.CreateAsync();
        var tasks = Enumerable.Range(0, 50).Select(i => db.SeedTask(
            $"INSERT INTO buildings(id,name,source_system,source_id,updated_at)" +
            $" VALUES('00000000-0000-0000-0000-{i + 1:d12}','q{i}','k','Q{i}','2024-01-01T00:00:00Z')")).ToArray();
        var results = await Task.WhenAll(tasks);
        Assert.All(results, r => Assert.True(r.IsSuccess));
        Assert.Equal(50, await db.ScalarAsync("SELECT COUNT(*) FROM buildings"));
    }

    /// <summary>DB-T13/27: 位置更新で R*Tree 索引が整合（旧位置ヒットなし・新位置ヒット）.</summary>
    [Fact]
    public async Task SpatialIndex_TracksLocationUpdates()
    {
        await using var db = await TestDb.CreateAsync();
        var id = "00000000-0000-0000-0000-00000000b0dd";
        await db.SeedAsync($@"
INSERT INTO buildings(id,name,location,version,source_system,source_id,updated_at)
 VALUES('{id}','idx',MakePoint(139.5,35.5,4326),1,'k','IX','2024-01-01T00:00:00Z')");
        var svc = db.Sp.GetRequiredService<IBuildingService>();
        var q = db.Sp.GetRequiredService<ISpatialQuery>();
        var bid = Guid.Parse(id);

        var before = await q.SearchAsync("building", new Bbox(139.0, 35.0, 140.0, 36.0), SpatialRelation.Intersects, null, null, 10);
        Assert.Contains(before.Value!.Items, i => i.Id == bid);

        await svc.UpdateLocationAsync(bid, 135.0, 34.0, 1, "移転", AccuracyLevel.Verified);
        var oldBox = await q.SearchAsync("building", new Bbox(139.0, 35.0, 140.0, 36.0), SpatialRelation.Intersects, null, null, 10);
        Assert.DoesNotContain(oldBox.Value!.Items, i => i.Id == bid);
        var newBox = await q.SearchAsync("building", new Bbox(134.0, 33.0, 136.0, 35.0), SpatialRelation.Intersects, null, null, 10);
        Assert.Contains(newBox.Value!.Items, i => i.Id == bid);
        Assert.Equal(1, await db.ScalarAsync("SELECT COUNT(*) FROM idx_buildings_location"));
    }

    /// <summary>DB-T15: 金額は INTEGER円。long 上限は格納可、REAL 列なし.</summary>
    [Fact]
    public async Task Money_IsIntegerYen_NoRealColumns()
    {
        await using var db = await TestDb.CreateAsync();
        await db.SeedAsync(@"
INSERT INTO projects(id,code,name,branch_id,status,source_system,source_id,updated_at)
 VALUES('00000000-0000-0000-0000-00000000a00a','C','m','B1','active','k','PM','2024-01-01T00:00:00Z');
INSERT INTO sales_records(id,project_id,accounting_date,amount_yen,source_system,source_id,updated_at)
 VALUES('00000000-0000-0000-0000-00000000c00a','00000000-0000-0000-0000-00000000a00a','2024-01-01',9223372036854775807,'k','SM','2024-01-01T00:00:00Z')");
        Assert.Equal(1, await db.ScalarAsync("SELECT COUNT(*) FROM sales_records WHERE amount_yen=9223372036854775807"));
        var factory = db.Sp.GetRequiredService<SqliteConnectionFactory>();
        await using var h = await factory.OpenReadAsync(default);
        var c = ((SqliteConnection)h.Connection).CreateCommand();
        c.CommandText = "SELECT COUNT(*) FROM pragma_table_info('sales_records') WHERE name='amount_yen' AND type='INTEGER'";
        Assert.Equal(1L, await c.ExecuteScalarAsync());
    }

    /// <summary>DB-T22: 検索文字列は値として扱われる（SQL注入不成立）.</summary>
    [Fact]
    public async Task SqlInjection_TreatedAsLiteral()
    {
        await using var db = await TestDb.CreateAsync();
        await db.SeedAsync(@"
INSERT INTO buildings(id,name,location,source_system,source_id,updated_at)
 VALUES('00000000-0000-0000-0000-00000000b0ee','bldg',MakePoint(139,35,4326),'k','INJ','2024-01-01T00:00:00Z')");
        var search = db.Sp.GetRequiredService<ISearchService>();
        var r = await search.ByBuildingNameAsync("'; DROP TABLE buildings; --", 10);
        Assert.True(r.IsSuccess);
        Assert.Empty(r.Value!);
        Assert.Equal(1, await db.ScalarAsync("SELECT COUNT(*) FROM buildings"));
    }

    /// <summary>DB-T39: 2棟案件の売上1000円は按分合計1000円.</summary>
    [Fact]
    public async Task TwoBuildingAllocation_SumsToTotal()
    {
        await using var db = await TestDb.CreateAsync();
        await db.SeedAsync(@"
INSERT INTO projects(id,code,name,branch_id,status,source_system,source_id,updated_at)
 VALUES('00000000-0000-0000-0000-00000000a00b','C','al','B1','active','k','PA','2024-01-01T00:00:00Z');
INSERT INTO buildings(id,name,location,source_system,source_id,updated_at)
 VALUES('00000000-0000-0000-0000-00000000b0f1','棟1',MakePoint(139,35,4326),'k','AL1','2024-01-01T00:00:00Z');
INSERT INTO buildings(id,name,location,source_system,source_id,updated_at)
 VALUES('00000000-0000-0000-0000-00000000b0f2','棟2',MakePoint(140,36,4326),'k','AL2','2024-01-01T00:00:00Z');
INSERT INTO project_buildings(project_id,building_id,allocation_ratio)
 VALUES('00000000-0000-0000-0000-00000000a00b','00000000-0000-0000-0000-00000000b0f1',0.5);
INSERT INTO project_buildings(project_id,building_id,allocation_ratio)
 VALUES('00000000-0000-0000-0000-00000000a00b','00000000-0000-0000-0000-00000000b0f2',0.5);
INSERT INTO sales_records(id,project_id,accounting_date,amount_yen,source_system,source_id,updated_at)
 VALUES('00000000-0000-0000-0000-00000000c00b','00000000-0000-0000-0000-00000000a00b','2024-01-01',1000,'k','SA','2024-01-01T00:00:00Z')");
        var a = db.Sp.GetRequiredService<IAnalyticsService>();
        var r = await a.AggregateAsync("sales", null, "region", "site");
        Assert.True(r.IsSuccess, r.Error?.SafeMessage);
        var total = r.Value!.Buckets.Sum(b => b.TotalAmountYen);
        Assert.Equal(1000, total);
    }

    /// <summary>DB-T14: 座標変換は既知値と一致（4326→3857）・軸逆転は検証で拒否.</summary>
    [Fact]
    public async Task Transform_4326to3857_KnownValue()
    {
        await using var db = await TestDb.CreateAsync();
        var t = db.Sp.GetRequiredService<ITransformService>();
        var r = await t.TransformAsync(139.7671, 35.6812, 4326, 3857);
        Assert.True(r.IsSuccess, r.Error?.SafeMessage);
        // 東京駅付近の既知値（球面メルカトル）に近いこと
        Assert.InRange(r.Value!.X, 15_550_000, 15_570_000);
        Assert.InRange(r.Value!.Y, 4_240_000, 4_270_000);
        var bad = await t.TransformAsync(35.0, 137.0, 4326, 3857);
        Assert.False(bad.IsSuccess);
        Assert.Equal(ErrorCode.Validation, bad.Error!.Code);
    }

    /// <summary>DB-T18: バックアップを別フォルダへ復元検証（件数一致）.</summary>
    [Fact]
    public async Task Restore_BackupContainsAllRows()
    {
        await using var db = await TestDb.CreateAsync();
        await db.SeedAsync(@"
INSERT INTO buildings(id,name,location,source_system,source_id,updated_at)
 VALUES('00000000-0000-0000-0000-00000000b0fa','r',MakePoint(139,35,4326),'k','R1','2024-01-01T00:00:00Z')");
        var backup = db.Sp.GetRequiredService<IBackupService>();
        var r = await backup.BackupAsync(Path.Combine(db.Dir, "restore"));
        Assert.True(r.IsSuccess);
        await using var conn = new SqliteConnection($"Data Source={r.Value};Mode=ReadOnly");
        await conn.OpenAsync();
        var c = conn.CreateCommand();
        c.CommandText = "SELECT COUNT(*) FROM buildings";
        Assert.Equal(1L, await c.ExecuteScalarAsync());
    }
}
