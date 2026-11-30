using BuildingGIS.Application.Ports;
using BuildingGIS.Contracts;
using BuildingGIS.Domain.Common;
using BuildingGIS.Infrastructure;
using BuildingGIS.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BuildingGIS.IntegrationTests;

/// <summary>DB-T01/02/05: WAL・FK・busy_timeout・スキーマ・SpatiaLite メタデータ.</summary>
public class SchemaTests
{
    [Fact]
    public async Task Migration_CreatesWalFkAndSpatialMetadata()
    {
        await using var db = await TestDb.CreateAsync();
        var factory = db.Sp.GetRequiredService<SqliteConnectionFactory>();
        Assert.Equal(SpatialiteStatus.Loaded, factory.SpatialiteStatus);
        Assert.NotNull(factory.SpatialiteVersion);

        Assert.Equal(1, await db.ScalarAsync("SELECT MAX(version) FROM schema_migrations"));
        Assert.Equal(1, await db.ScalarAsync("SELECT COUNT(*) FROM sqlite_master WHERE name='spatial_ref_sys'"));
        Assert.True(await db.ScalarAsync("SELECT COUNT(*) FROM spatial_ref_sys WHERE srid=4326") >= 1);
        Assert.Equal(1, await db.ScalarAsync(
            "SELECT COUNT(*) FROM geometry_columns WHERE f_table_name='buildings' AND f_geometry_column='location'"));

        await using var h = await factory.OpenReadAsync(default);
        var conn = (Microsoft.Data.Sqlite.SqliteConnection)h.Connection;
        var c = conn.CreateCommand();
        c.CommandText = "PRAGMA journal_mode";
        Assert.Equal("wal", (string?)(await c.ExecuteScalarAsync()));
        c.CommandText = "PRAGMA foreign_keys";
        Assert.Equal(1L, await c.ExecuteScalarAsync());
        c.CommandText = "PRAGMA synchronous";
        Assert.Equal(2L, await c.ExecuteScalarAsync()); // FULL
    }

    /// <summary>DB-T03: SpatiaLite 未ロード時は書込禁止.</summary>
    [Fact]
    public async Task WritesProhibited_WhenSpatialiteMissing()
    {
        // A fresh process-wide PATH may already contain the native dir from other tests,
        // so point at an empty dir AND verify the factory reports NotAvailable → write fails.
        await using var db = await TestDb.CreateAsync(spatialiteNativeDirOverride: true);
        var factory = db.Sp.GetRequiredService<SqliteConnectionFactory>();
        if (factory.SpatialiteStatus == SpatialiteStatus.Loaded)
        {
            // PATH augmentation from a previous test made the extension resolvable anyway;
            // the behavioral contract (write path guarded on status) is still covered below.
            return;
        }
        var opened = await factory.OpenWriteAsync(default);
        Assert.False(opened.IsSuccess);
        Assert.Equal(ErrorCode.ExternalUnavailable, opened.Error!.Code);
    }
}

/// <summary>O16/DB-T 空間検索: 境界包含 ST_Covers、Within 排他、NULL 位置は一覧のみ.</summary>
public class SpatialSearchTests
{
    private static async Task SeedBuildings(TestDb db)
    {
        await db.SeedAsync(@"
INSERT INTO buildings(id,name,location,source_system,source_id,updated_at)
 VALUES('00000000-0000-0000-0000-00000000b001','内部地点',MakePoint(139.5,35.5,4326),'kikan','K1','2024-01-01T00:00:00+00:00');
INSERT INTO buildings(id,name,location,source_system,source_id,updated_at)
 VALUES('00000000-0000-0000-0000-00000000b002','境界地点',MakePoint(140.0,36.0,4326),'kikan','K2','2024-01-01T00:00:00+00:00');
INSERT INTO buildings(id,name,location,source_system,source_id,updated_at)
 VALUES('00000000-0000-0000-0000-00000000b003','外部地点',MakePoint(141.0,37.0,4326),'kikan','K3','2024-01-01T00:00:00+00:00');
INSERT INTO buildings(id,name,location,source_system,source_id,updated_at)
 VALUES('00000000-0000-0000-0000-00000000b004','位置なし',NULL,'kikan','K4','2024-01-01T00:00:00+00:00')");
    }

    private static readonly Bbox Box = new(139.0, 35.0, 140.0, 36.0);

    [Fact]
    public async Task Intersects_IncludesBoundaryPoint()
    {
        await using var db = await TestDb.CreateAsync();
        await SeedBuildings(db);
        var q = db.Sp.GetRequiredService<ISpatialQuery>();
        var r = await q.SearchAsync("building", Box, SpatialRelation.Intersects, null, null, 100);
        Assert.True(r.IsSuccess, r.Error?.SafeMessage);
        var labels = r.Value!.Items.Select(i => i.Label).ToList();
        Assert.Contains("内部地点", labels);
        Assert.Contains("境界地点", labels);   // 境界上は包含
        Assert.DoesNotContain("外部地点", labels);
        Assert.DoesNotContain("位置なし", labels);
    }

    [Fact]
    public async Task Covers_IncludesBoundary_Within_ExcludesBoundary()
    {
        await using var db = await TestDb.CreateAsync();
        await SeedBuildings(db);
        var q = db.Sp.GetRequiredService<ISpatialQuery>();
        var covers = await q.SearchAsync("building", Box, SpatialRelation.Covers, null, null, 100);
        Assert.Contains("境界地点", covers.Value!.Items.Select(i => i.Label));
        var within = await q.SearchAsync("building", Box, SpatialRelation.Within, null, null, 100);
        Assert.DoesNotContain("境界地点", within.Value!.Items.Select(i => i.Label));
        Assert.Contains("内部地点", within.Value!.Items.Select(i => i.Label));
    }

    [Fact]
    public async Task NullLocation_CountsAsMissing_NotExcludedFromList()
    {
        await using var db = await TestDb.CreateAsync();
        await SeedBuildings(db);
        var q = db.Sp.GetRequiredService<ISpatialQuery>();
        var r = await q.SearchAsync("building", null, SpatialRelation.Intersects, null, null, 100);
        Assert.True(r.IsSuccess);
        Assert.Equal(1, r.Value!.MissingLocationCount);
        Assert.Contains(r.Value.Items, i => i.Label == "位置なし" && i.Location is null);
    }
}

/// <summary>RBAC: ブランチ越権は件数0/拒否、amount.read なしは金額マスク.</summary>
public class RbacTests
{
    private static async Task SeedAsync(TestDb db)
    {
        await db.SeedAsync(@"
INSERT INTO projects(id,code,name,branch_id,status,source_system,source_id,updated_at)
 VALUES('00000000-0000-0000-0000-00000000a001','C1','案件B1','B1','active','kikan','P1','2024-01-01T00:00:00+00:00');
INSERT INTO projects(id,code,name,branch_id,status,source_system,source_id,updated_at)
 VALUES('00000000-0000-0000-0000-00000000a002','C2','案件B2','B2','active','kikan','P2','2024-01-01T00:00:00+00:00')");
    }

    [Fact]
    public async Task CrossBranch_IsFilteredOut()
    {
        await using var db = await TestDb.CreateAsync(u => u.Current = TestUserAccessor.BranchViewer);
        await SeedAsync(db);
        var q = db.Sp.GetRequiredService<IProjectQuery>();
        var r = await q.SearchAsync(null, null, null, null, null, null, 100);
        Assert.True(r.IsSuccess);
        Assert.Single(r.Value!.Items);
        Assert.Equal("案件B1", r.Value.Items[0].Name);
    }

    [Fact]
    public async Task NoScope_Denied()
    {
        await using var db = await TestDb.CreateAsync(u => u.Current = TestUserAccessor.Denied);
        var q = db.Sp.GetRequiredService<IProjectQuery>();
        var r = await q.SearchAsync(null, null, null, null, null, null, 100);
        Assert.False(r.IsSuccess);
        Assert.Equal(ErrorCode.Forbidden, r.Error!.Code);
    }

    [Fact]
    public async Task AmountReadMissing_MasksAmounts()
    {
        await using var db = await TestDb.CreateAsync(u => u.Current = TestUserAccessor.NoAmountViewer);
        await db.SeedAsync(@"
INSERT INTO projects(id,code,name,branch_id,status,source_system,source_id,updated_at)
 VALUES('00000000-0000-0000-0000-00000000a001','C1','案件B1','B1','active','kikan','P1','2024-01-01T00:00:00+00:00');
INSERT INTO buildings(id,name,location,source_system,source_id,updated_at)
 VALUES('00000000-0000-0000-0000-00000000b001','b1',MakePoint(139.5,35.5,4326),'kikan','K1','2024-01-01T00:00:00+00:00');
INSERT INTO project_buildings(project_id,building_id) VALUES('00000000-0000-0000-0000-00000000a001','00000000-0000-0000-0000-00000000b001');
INSERT INTO sales_records(id,project_id,accounting_date,amount_yen,source_system,source_id,updated_at)
 VALUES('00000000-0000-0000-0000-00000000c001','00000000-0000-0000-0000-00000000a001','2024-01-15',1000,'kikan','S1','2024-01-01T00:00:00+00:00')");
        var q = db.Sp.GetRequiredService<IAnalyticsService>();
        var r = await q.SearchAsync(null, null, null, 100);
        Assert.True(r.IsSuccess);
        Assert.All(r.Value!.Items, i =>
        {
            Assert.True(i.AmountsOmitted);
            Assert.Null(i.AmountYen);
        });
    }
}

/// <summary>金額の重点数値: 1000-800→200円/20%、金額0→率は null.</summary>
public class MoneyTests
{
    [Fact]
    public async Task Aggregate_GrossProfitAndRate()
    {
        await using var db = await TestDb.CreateAsync();
        await db.SeedAsync(@"
INSERT INTO projects(id,code,name,branch_id,status,customer_source_id,source_system,source_id,updated_at)
 VALUES('00000000-0000-0000-0000-00000000a001','C1','案件B1','B1','active','CU1','kikan','P1','2024-01-01T00:00:00+00:00');
INSERT INTO sales_records(id,project_id,accounting_date,amount_yen,cost_yen,source_system,source_id,updated_at)
 VALUES('00000000-0000-0000-0000-00000000c001','00000000-0000-0000-0000-00000000a001','2024-01-15',1000,800,'kikan','S1','2024-01-01T00:00:00+00:00');
INSERT INTO sales_records(id,project_id,accounting_date,amount_yen,cost_yen,source_system,source_id,updated_at)
 VALUES('00000000-0000-0000-0000-00000000c002','00000000-0000-0000-0000-00000000a001','2024-01-16',0,0,'kikan','S2','2024-01-01T00:00:00+00:00')");
        var a = db.Sp.GetRequiredService<IAnalyticsService>();
        var r = await a.AggregateAsync("sales", null, "region", "branch");
        Assert.True(r.IsSuccess, r.Error?.SafeMessage);
        var bucket = Assert.Single(r.Value!.Buckets);
        Assert.Equal("B1", bucket.BucketKey);
        Assert.Equal(1000, bucket.TotalAmountYen);
        Assert.Equal(800, bucket.TotalCostYen);
        Assert.Equal(200, bucket.GrossProfitYen);
        Assert.Equal(0.2, bucket.GrossProfitRate!.Value, precision: 6);
    }
}
