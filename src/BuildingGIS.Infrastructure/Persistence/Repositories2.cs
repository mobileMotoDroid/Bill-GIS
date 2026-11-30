using System.Text;
using System.Text.Json;
using BuildingGIS.Application.Ports;
using BuildingGIS.Domain.Common;
using BuildingGIS.Domain.Entities;
using Microsoft.Data.Sqlite;

namespace BuildingGIS.Infrastructure.Persistence;

/// <summary>Location subquery shared by work-domain repos (project's first located building).</summary>
internal static class ProjLoc
{
    public const string InBBox =
        "EXISTS(SELECT 1 FROM project_buildings pb JOIN buildings bx ON bx.id=pb.building_id" +
        " WHERE pb.project_id={0}.project_id AND bx.location IS NOT NULL" +
        " AND bx.rowid IN (SELECT rowid FROM SpatialIndex WHERE f_table_name='buildings'" +
        " AND f_geometry_column='location' AND search_frame=BuildMbr($x0,$y0,$x1,$y1,4326))" +
        " AND ST_Intersects(bx.location, BuildMbr($x0,$y0,$x1,$y1,4326)))";

    public static void AddBboxParams(SqliteCommand c, Bbox b)
    {
        c.Parameters.AddWithValue("$x0", b.MinLon);
        c.Parameters.AddWithValue("$y0", b.MinLat);
        c.Parameters.AddWithValue("$x1", b.MaxLon);
        c.Parameters.AddWithValue("$y1", b.MaxLat);
    }
}

public sealed class EstimateRepository : RepoBase, IEstimateRepository
{
    public EstimateRepository(SqliteConnectionFactory f) : base(f) { }

    private static Estimate Map(SqliteDataReader r) => new()
    {
        Id = Guid.Parse(r.GetString(0)),
        ProjectId = Guid.Parse(r.GetString(1)),
        Revision = r.GetInt32(2),
        Status = r.GetString(3) == "Approved" || r.GetString(3) == "approved" ? EstimateStatus.Approved : EstimateStatus.Draft,
        AmountYen = r.IsDBNull(4) ? null : r.GetInt64(4),
        CostYen = r.IsDBNull(5) ? null : r.GetInt64(5),
        ApprovedAt = r.IsDBNull(6) ? null : DateTimeOffset.Parse(r.GetString(6)),
        SourceSystem = r.GetString(7),
        SourceId = r.IsDBNull(8) ? "" : r.GetString(8),
    };

    private const string Cols = "e.id,e.project_id,e.revision,e.status,e.amount_yen,e.cost_yen,e.approved_at,e.source_system,e.source_id,e.rowid";

    public async Task<(IReadOnlyList<Estimate>, string?)> SearchAsync(
        Bbox? bbox, bool onlyApproved, IReadOnlySet<string>? branchIds, string? cursor, int limit, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        var where = new StringBuilder(
            " WHERE EXISTS(SELECT 1 FROM projects p ON p.id=e.project_id)");
        // branch filter on the owning project
        if (branchIds is not null)
        {
            if (branchIds.Count == 0) where = new StringBuilder(" WHERE 1=0");
            else
            {
                var names = new List<string>();
                var i = 0;
                foreach (var b in branchIds) { var n = "$b" + i++; c.Parameters.AddWithValue(n, b); names.Add(n); }
                where = new StringBuilder(
                    $" WHERE EXISTS(SELECT 1 FROM projects p WHERE p.id=e.project_id AND p.branch_id IN ({string.Join(',', names)}))");
            }
        }
        else where = new StringBuilder(" WHERE 1=1");
        if (onlyApproved) where.Append(" AND e.status='approved'");
        if (bbox is { } bb) { ProjLoc.AddBboxParams(c, bb); where.Append(" AND " + string.Format(ProjLoc.InBBox, "e")); }
        if (TryCursor(cursor, out var cur) && cur > 0) { where.Append(" AND e.rowid > $cur"); c.Parameters.AddWithValue("$cur", cur); }
        c.CommandText = $"SELECT {Cols} FROM estimates e{where} ORDER BY e.rowid LIMIT $lim";
        c.Parameters.AddWithValue("$lim", limit);
        var items = new List<Estimate>();
        string? next = null;
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) { items.Add(Map(r)); next = CursorOf(r.GetInt64(9)); }
        return (items, next);
    }

    public async Task<Estimate?> FindLatestApprovedAsync(Guid projectId, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        c.CommandText = $"SELECT {Cols} FROM estimates e WHERE e.project_id=$p AND e.status='approved'" +
            " ORDER BY e.revision DESC LIMIT 1";
        c.Parameters.AddWithValue("$p", projectId.ToString());
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Map(r) : null;
    }

    public async Task<int> FindMaxRevisionAsync(Guid projectId, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        c.CommandText = "SELECT COALESCE(MAX(revision),0) FROM estimates WHERE project_id=$p";
        c.Parameters.AddWithValue("$p", projectId.ToString());
        return Convert.ToInt32(await c.ExecuteScalarAsync(ct).ConfigureAwait(false));
    }
}

public sealed class OrderRepository : RepoBase, IOrderRepository
{
    public OrderRepository(SqliteConnectionFactory f) : base(f) { }

    private static SalesOrder Map(SqliteDataReader r) => new()
    {
        Id = Guid.Parse(r.GetString(0)),
        ProjectId = Guid.Parse(r.GetString(1)),
        LineKey = r.GetString(2),
        Status = Enum.TryParse<OrderStatus>(r.GetString(3), true, out var s) ? s : OrderStatus.Ordered,
        AmountYen = r.IsDBNull(4) ? null : r.GetInt64(4),
        DueDate = ReadDate(r, 5),
        CounterpartyId = r.IsDBNull(6) ? null : Guid.Parse(r.GetString(6)),
        SourceSystem = r.GetString(7),
        SourceId = r.IsDBNull(8) ? "" : r.GetString(8),
    };

    public async Task<(IReadOnlyList<SalesOrder>, string?)> SearchAsync(
        Bbox? bbox, string? status, DateOnly? dueBefore, IReadOnlySet<string>? branchIds, string? cursor, int limit, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        var where = new StringBuilder(" WHERE " + BranchClause("p.branch_id", branchIds, c));
        if (!string.IsNullOrWhiteSpace(status)) { where.Append(" AND o.status=$st"); c.Parameters.AddWithValue("$st", status); }
        if (dueBefore is { } d) { where.Append(" AND o.due_on <= $du"); c.Parameters.AddWithValue("$du", d.ToString("yyyy-MM-dd")); }
        if (bbox is { } bb) { ProjLoc.AddBboxParams(c, bb); where.Append(" AND " + string.Format(ProjLoc.InBBox, "o")); }
        if (TryCursor(cursor, out var cur) && cur > 0) { where.Append(" AND o.rowid > $cur"); c.Parameters.AddWithValue("$cur", cur); }
        c.CommandText =
            "SELECT o.id,o.project_id,o.line_key,o.status,o.amount_yen,o.due_on,o.counterparty_id," +
            "o.source_system,o.source_id,o.rowid FROM sales_orders o" +
            " JOIN projects p ON p.id=o.project_id" + where + " ORDER BY o.rowid LIMIT $lim";
        c.Parameters.AddWithValue("$lim", limit);
        var items = new List<SalesOrder>();
        string? next = null;
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) { items.Add(Map(r)); next = CursorOf(r.GetInt64(9)); }
        return (items, next);
    }

    /// <summary>Order backlog = non-delivered, non-cancelled order amount.</summary>
    public async Task<long> SumBacklogYenAsync(Guid projectId, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        c.CommandText = "SELECT COALESCE(SUM(amount_yen),0) FROM sales_orders" +
            " WHERE project_id=$p AND status NOT IN ('Delivered','delivered','Cancelled','cancelled')";
        c.Parameters.AddWithValue("$p", projectId.ToString());
        return Convert.ToInt64(await c.ExecuteScalarAsync(ct).ConfigureAwait(false));
    }
}

public sealed class InvoiceRepository : RepoBase, IInvoiceRepository
{
    public InvoiceRepository(SqliteConnectionFactory f) : base(f) { }

    /// <summary>Outstanding = invoice amount + tax - allocated payments.</summary>
    private const string OutstandingSql =
        "(i.amount_yen + i.tax_yen - COALESCE((SELECT SUM(pa.amount_yen) FROM payment_allocations pa WHERE pa.invoice_id=i.id),0))";

    public async Task<(IReadOnlyList<(Invoice, long)>, string?)> SearchAsync(
        Bbox? bbox, string? status, DateOnly? dueBefore, IReadOnlySet<string>? branchIds, string? cursor, int limit, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        var where = new StringBuilder(" WHERE (i.project_id IS NULL OR " + BranchClause("p.branch_id", branchIds, c) + ")");
        if (!string.IsNullOrWhiteSpace(status)) { where.Append(" AND i.status=$st"); c.Parameters.AddWithValue("$st", status); }
        if (dueBefore is { } d) { where.Append(" AND i.due_on <= $du"); c.Parameters.AddWithValue("$du", d.ToString("yyyy-MM-dd")); }
        if (bbox is { } bb) { ProjLoc.AddBboxParams(c, bb); where.Append(" AND " + string.Format(ProjLoc.InBBox, "i")); }
        if (TryCursor(cursor, out var cur) && cur > 0) { where.Append(" AND i.rowid > $cur"); c.Parameters.AddWithValue("$cur", cur); }
        c.CommandText =
            "SELECT i.id,i.customer_id,i.project_id,i.issued_on,i.due_on,i.amount_yen,i.status," +
            "i.source_system,i.source_id,i.rowid," + OutstandingSql +
            " FROM invoices i LEFT JOIN projects p ON p.id=i.project_id" + where + " ORDER BY i.rowid LIMIT $lim";
        c.Parameters.AddWithValue("$lim", limit);
        var items = new List<(Invoice, long)>();
        string? next = null;
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            var inv = new Invoice
            {
                Id = Guid.Parse(r.GetString(0)),
                CustomerId = Guid.Parse(r.GetString(1)),
                ProjectId = r.IsDBNull(2) ? null : Guid.Parse(r.GetString(2)),
                IssuedOn = ReadDate(r, 3) ?? DateOnly.MinValue,
                DueOn = ReadDate(r, 4) ?? DateOnly.MinValue,
                AmountYen = r.GetInt64(5),
                Status = Enum.TryParse<InvoiceStatus>(r.GetString(6), true, out var s) ? s : InvoiceStatus.Issued,
                SourceSystem = r.GetString(7),
                SourceId = r.IsDBNull(8) ? "" : r.GetString(8),
            };
            items.Add((inv, r.GetInt64(10)));
            next = CursorOf(r.GetInt64(9));
        }
        return (items, next);
    }
}

public sealed class SalesRecordRepository : RepoBase, ISalesRecordRepository
{
    public SalesRecordRepository(SqliteConnectionFactory f) : base(f) { }

    private static SalesRecord Map(SqliteDataReader r) => new()
    {
        Id = Guid.Parse(r.GetString(0)),
        ProjectId = Guid.Parse(r.GetString(1)),
        AccountingDate = ReadDate(r, 2) ?? DateOnly.MinValue,
        AmountYen = r.GetInt64(3),
        CostYen = r.IsDBNull(4) ? null : r.GetInt64(4),
        ReversalOf = r.IsDBNull(5) ? null : Guid.Parse(r.GetString(5)),
        SourceSystem = r.GetString(6),
        SourceId = r.IsDBNull(7) ? "" : r.GetString(7),
    };

    public async Task<(IReadOnlyList<SalesRecord>, string?)> SearchAsync(
        Bbox? bbox, IReadOnlySet<string>? branchIds, DateOnly? from, DateOnly? to, string? cursor, int limit, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        var where = new StringBuilder(" WHERE " + BranchClause("p.branch_id", branchIds, c));
        if (from is { } f) { where.Append(" AND s.accounting_date >= $df"); c.Parameters.AddWithValue("$df", f.ToString("yyyy-MM-dd")); }
        if (to is { } t) { where.Append(" AND s.accounting_date <= $dt"); c.Parameters.AddWithValue("$dt", t.ToString("yyyy-MM-dd")); }
        if (bbox is { } bb) { ProjLoc.AddBboxParams(c, bb); where.Append(" AND " + string.Format(ProjLoc.InBBox, "s")); }
        if (TryCursor(cursor, out var cur) && cur > 0) { where.Append(" AND s.rowid > $cur"); c.Parameters.AddWithValue("$cur", cur); }
        c.CommandText =
            "SELECT s.id,s.project_id,s.accounting_date,s.amount_yen,s.cost_yen,s.reversal_of," +
            "s.source_system,s.source_id,s.rowid FROM sales_records s" +
            " JOIN projects p ON p.id=s.project_id" + where + " ORDER BY s.rowid LIMIT $lim";
        c.Parameters.AddWithValue("$lim", limit);
        var items = new List<SalesRecord>();
        string? next = null;
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) { items.Add(Map(r)); next = CursorOf(r.GetInt64(8)); }
        return (items, next);
    }

    /// <summary>Regional aggregation. basis: site→linked building name; branch→project branch; customer→project customer.</summary>
    public async Task<IReadOnlyList<(string, long, long, int)>> AggregateAsync(
        string groupBy, IReadOnlySet<string>? branchIds, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        var branch = BranchClause("p.branch_id", branchIds, c);
        // 配賦ルール: allocation_ratio があればそれを使い、無ければ棟数で按分（合計=売上）.
        const string ratio =
            "COALESCE(pb.allocation_ratio, 1.0/NULLIF((SELECT COUNT(*) FROM project_buildings x" +
            " WHERE x.project_id=s.project_id),0))";
        c.CommandText = groupBy switch
        {
            "site" =>
                "SELECT COALESCE(bx.name,'(未割当)')," +
                $" CAST(ROUND(SUM(s.amount_yen*{ratio})) AS INTEGER)," +
                $" CAST(ROUND(SUM(COALESCE(s.cost_yen,0)*{ratio})) AS INTEGER), COUNT(*)" +
                " FROM sales_records s JOIN projects p ON p.id=s.project_id" +
                " LEFT JOIN project_buildings pb ON pb.project_id=s.project_id" +
                " LEFT JOIN buildings bx ON bx.id=pb.building_id" +
                $" WHERE {branch} GROUP BY bx.id ORDER BY 2 DESC",
            "customer" =>
                "SELECT COALESCE(p.customer_source_id,'(不明)'), SUM(s.amount_yen), COALESCE(SUM(s.cost_yen),0), COUNT(*)" +
                " FROM sales_records s JOIN projects p ON p.id=s.project_id" +
                $" WHERE {branch} GROUP BY p.customer_source_id ORDER BY 2 DESC",
            _ =>
                "SELECT p.branch_id, SUM(s.amount_yen), COALESCE(SUM(s.cost_yen),0), COUNT(*)" +
                " FROM sales_records s JOIN projects p ON p.id=s.project_id" +
                $" WHERE {branch} GROUP BY p.branch_id ORDER BY 2 DESC",
        };
        var items = new List<(string, long, long, int)>();
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            items.Add((r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetInt32(3)));
        return items;
    }

    /// <summary>Unknown-location bucket: sales whose project has no located building.</summary>
    public async Task<(long, long, int, int)> AggregateUnknownLocationAsync(
        string locationBasis, IReadOnlySet<string>? branchIds, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        var branch = BranchClause("p.branch_id", branchIds, c);
        c.CommandText =
            "SELECT COALESCE(SUM(s.amount_yen),0), COALESCE(SUM(s.cost_yen),0), COUNT(*)" +
            " FROM sales_records s JOIN projects p ON p.id=s.project_id" +
            $" WHERE {branch} AND NOT EXISTS(SELECT 1 FROM project_buildings pb" +
            " JOIN buildings b ON b.id=pb.building_id" +
            " WHERE pb.project_id=s.project_id AND b.location IS NOT NULL)";
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false)) return (0, 0, 0, 0);
        var count = r.GetInt32(2);
        return (r.GetInt64(0), r.GetInt64(1), count, count);
    }
}

public sealed class DrawingRepository : RepoBase, IDrawingRepository
{
    public DrawingRepository(SqliteConnectionFactory f) : base(f) { }

    private static Drawing Map(SqliteDataReader r) => new()
    {
        Id = Guid.Parse(r.GetString(0)),
        ProjectId = Guid.Parse(r.GetString(1)),
        Revision = r.GetInt32(2),
        FileRef = r.IsDBNull(3) ? null : r.GetString(3),
        ApprovalStatus = Enum.TryParse<DrawingStatus>(r.GetString(4), true, out var s) ? s : DrawingStatus.Draft,
        Checksum = r.IsDBNull(5) ? null : r.GetString(5),
        SourceSystem = r.GetString(6),
        SourceId = r.IsDBNull(7) ? "" : r.GetString(7),
    };

    private const string Cols = "d.id,d.project_id,d.revision,d.file_ref,d.approval_status,d.checksum,d.source_system,d.source_id,d.rowid";

    public async Task<(IReadOnlyList<Drawing>, string?)> SearchAsync(
        Bbox? bbox, string? approvalStatus, IReadOnlySet<string>? branchIds, string? cursor, int limit, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        var where = new StringBuilder(" WHERE " + BranchClause("p.branch_id", branchIds, c));
        if (!string.IsNullOrWhiteSpace(approvalStatus)) { where.Append(" AND d.approval_status=$st"); c.Parameters.AddWithValue("$st", approvalStatus); }
        if (bbox is { } bb) { ProjLoc.AddBboxParams(c, bb); where.Append(" AND " + string.Format(ProjLoc.InBBox, "d")); }
        if (TryCursor(cursor, out var cur) && cur > 0) { where.Append(" AND d.rowid > $cur"); c.Parameters.AddWithValue("$cur", cur); }
        c.CommandText = $"SELECT {Cols} FROM drawings d JOIN projects p ON p.id=d.project_id{where} ORDER BY d.rowid LIMIT $lim";
        c.Parameters.AddWithValue("$lim", limit);
        var items = new List<Drawing>();
        string? next = null;
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) { items.Add(Map(r)); next = CursorOf(r.GetInt64(8)); }
        return (items, next);
    }

    public async Task<int> FindMaxRevisionAsync(Guid projectId, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        c.CommandText = "SELECT COALESCE(MAX(revision),0) FROM drawings WHERE project_id=$p";
        c.Parameters.AddWithValue("$p", projectId.ToString());
        return Convert.ToInt32(await c.ExecuteScalarAsync(ct).ConfigureAwait(false));
    }

    public async Task<Guid?> FindLinkedBuildingAsync(Guid drawingId, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        c.CommandText = "SELECT linked_building_id FROM drawings WHERE id=$id";
        c.Parameters.AddWithValue("$id", drawingId.ToString());
        var v = await c.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return v is null or DBNull ? null : Guid.Parse((string)v);
    }

    public async Task<Drawing?> FindByIdAsync(Guid id, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        c.CommandText = $"SELECT {Cols} FROM drawings d WHERE d.id=$id";
        c.Parameters.AddWithValue("$id", id.ToString());
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Map(r) : null;
    }
}

public sealed class ProgressRepository : RepoBase, IProgressRepository
{
    public ProgressRepository(SqliteConnectionFactory f) : base(f) { }

    public async Task<(IReadOnlyList<ConstructionProgress>, string?)> SearchAsync(
        Bbox? bbox, string? status, IReadOnlySet<string>? branchIds, string? cursor, int limit, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        var where = new StringBuilder(" WHERE " + BranchClause("p.branch_id", branchIds, c));
        if (!string.IsNullOrWhiteSpace(status)) { where.Append(" AND cp.status=$st"); c.Parameters.AddWithValue("$st", status); }
        if (bbox is { } bb) { ProjLoc.AddBboxParams(c, bb); where.Append(" AND " + string.Format(ProjLoc.InBBox, "cp")); }
        if (TryCursor(cursor, out var cur) && cur > 0) { where.Append(" AND cp.rowid > $cur"); c.Parameters.AddWithValue("$cur", cur); }
        c.CommandText =
            "SELECT cp.id,cp.project_id,cp.status,cp.percent,cp.event_time,cp.source_system,cp.source_id,cp.rowid" +
            $" FROM construction_progress cp JOIN projects p ON p.id=cp.project_id{where} ORDER BY cp.rowid LIMIT $lim";
        c.Parameters.AddWithValue("$lim", limit);
        var items = new List<ConstructionProgress>();
        string? next = null;
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            items.Add(new ConstructionProgress
            {
                Id = Guid.Parse(r.GetString(0)),
                ProjectId = Guid.Parse(r.GetString(1)),
                Status = Enum.TryParse<ProgressStatus>(r.GetString(2), true, out var s) ? s : ProgressStatus.NotStarted,
                ProgressPercent = r.IsDBNull(3) ? null : r.GetInt32(3),
                EventTime = r.IsDBNull(4) ? default : DateTimeOffset.Parse(r.GetString(4)),
                SourceSystem = r.GetString(5),
                SourceId = r.IsDBNull(6) ? "" : r.GetString(6),
            });
            next = CursorOf(r.GetInt64(7));
        }
        return (items, next);
    }
}

public sealed class SalesAreaRepository : RepoBase, ISalesAreaRepository
{
    public SalesAreaRepository(SqliteConnectionFactory f) : base(f) { }

    public async Task<IReadOnlyList<SalesArea>> ListAsync(CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        c.CommandText = "SELECT id,name,assignee,AsText(geom),version,updated_at FROM sales_areas ORDER BY name";
        var items = new List<SalesArea>();
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            items.Add(new SalesArea
            {
                Id = Guid.Parse(r.GetString(0)),
                Name = r.GetString(1),
                Assignee = r.IsDBNull(2) ? null : r.GetString(2),
                PolygonWkt = r.IsDBNull(3) ? null : r.GetString(3),
                RowVersion = r.GetInt64(4),
                UpdatedAt = ReadDto(r, 5),
            });
        }
        return items;
    }
}

public sealed class SavedViewRepository : RepoBase, ISavedViewRepository
{
    public SavedViewRepository(SqliteConnectionFactory f) : base(f) { }

    public async Task<IReadOnlyList<SavedView>> ListByOwnerAsync(string ownerId, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        c.CommandText = "SELECT id,owner_id,filter_json,version,updated_at FROM saved_views WHERE owner_id=$o ORDER BY updated_at DESC";
        c.Parameters.AddWithValue("$o", ownerId);
        var items = new List<SavedView>();
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            items.Add(new SavedView
            {
                Id = Guid.Parse(r.GetString(0)),
                OwnerId = r.GetString(1),
                FilterJson = r.GetString(2),
                RowVersion = r.GetInt64(3),
                UpdatedAt = ReadDto(r, 4),
            });
        }
        return items;
    }
}

public sealed class EditHistoryRepository : RepoBase, IEditHistoryRepository
{
    public EditHistoryRepository(SqliteConnectionFactory f) : base(f) { }

    public async Task<IReadOnlyList<EditHistoryEntry>> ListAsync(string resourceType, string resourceId, int limit, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        c.CommandText = "SELECT id,resource_type,resource_id,actor,action,detail_json,event_at" +
            " FROM edit_history WHERE resource_type=$t AND resource_id=$r ORDER BY event_at DESC LIMIT $lim";
        c.Parameters.AddWithValue("$t", resourceType);
        c.Parameters.AddWithValue("$r", resourceId);
        c.Parameters.AddWithValue("$lim", limit);
        var items = new List<EditHistoryEntry>();
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            items.Add(new EditHistoryEntry
            {
                Id = Guid.Parse(r.GetString(0)),
                ResourceType = r.GetString(1),
                ResourceId = r.GetString(2),
                Actor = r.GetString(3),
                Action = r.GetString(4),
                DetailJson = r.IsDBNull(5) ? null : r.GetString(5),
                EventAt = ReadDto(r, 6),
            });
        }
        return items;
    }
}

public sealed class AuditRepository : RepoBase, IAuditRepository
{
    public AuditRepository(SqliteConnectionFactory f) : base(f) { }

    public async Task<IReadOnlyList<AuditEvent>> QueryAsync(string? actor, DateTimeOffset? from, DateTimeOffset? to, int limit, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        var where = new StringBuilder(" WHERE 1=1");
        if (!string.IsNullOrWhiteSpace(actor)) { where.Append(" AND actor=$a"); c.Parameters.AddWithValue("$a", actor); }
        if (from is { } f) { where.Append(" AND event_at >= $f"); c.Parameters.AddWithValue("$f", f.ToString("O")); }
        if (to is { } t) { where.Append(" AND event_at <= $t"); c.Parameters.AddWithValue("$t", t.ToString("O")); }
        c.CommandText = "SELECT id,actor,action,resource_id,scope,result,correlation_id,event_at" +
            $" FROM audit_events{where} ORDER BY event_at DESC LIMIT $lim";
        c.Parameters.AddWithValue("$lim", limit);
        var items = new List<AuditEvent>();
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            items.Add(new AuditEvent
            {
                Id = Guid.Parse(r.GetString(0)),
                Actor = r.GetString(1),
                Action = r.GetString(2),
                ResourceId = r.IsDBNull(3) ? null : r.GetString(3),
                Scope = r.IsDBNull(4) ? null : r.GetString(4),
                Result = r.GetString(5),
                CorrelationId = r.GetString(6),
                EventAt = ReadDto(r, 7),
            });
        }
        return items;
    }
}

public sealed class LocalUserRepository : RepoBase, ILocalUserRepository
{
    public LocalUserRepository(SqliteConnectionFactory f) : base(f) { }

    public async Task<LocalUser?> FindBySidAsync(string sid, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        c.CommandText = "SELECT sid,display_name,roles,user_scopes,branch_ids FROM local_users WHERE sid=$s";
        c.Parameters.AddWithValue("$s", sid);
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
        static List<string> J(SqliteDataReader rr, int i)
            => rr.IsDBNull(i) || rr.GetString(i) == "" ? new() : JsonSerializer.Deserialize<List<string>>(rr.GetString(i)) ?? new();
        return new LocalUser
        {
            Sid = r.GetString(0),
            DisplayName = r.GetString(1),
            Roles = J(r, 2),
            Scopes = J(r, 3),
            BranchIds = J(r, 4),
        };
    }
}

public sealed class SyncRepository : RepoBase, ISyncRepository
{
    public SyncRepository(SqliteConnectionFactory f) : base(f) { }

    public async Task<SyncStatusRow?> GetStatusAsync(string sourceSystem, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        c.CommandText = "SELECT source_system,last_success_at,last_status,applied,error_code" +
            " FROM sync_checkpoints WHERE source_system=$s";
        c.Parameters.AddWithValue("$s", sourceSystem);
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
        return new SyncStatusRow(r.GetString(0),
            r.IsDBNull(1) ? null : DateTimeOffset.Parse(r.GetString(1)),
            r.IsDBNull(2) ? null : r.GetString(2),
            r.GetInt64(3),
            r.IsDBNull(4) ? null : r.GetString(4));
    }
}

public sealed class LayerRepository : RepoBase, ILayerRepository
{
    public LayerRepository(SqliteConnectionFactory f) : base(f) { }

    public async Task<IReadOnlyList<LayerRow>> ListAsync(CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        c.CommandText = "SELECT id,name,kind,visible,opacity,source,license_note FROM layers ORDER BY sort_order,name";
        var items = new List<LayerRow>();
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            items.Add(new LayerRow(Guid.Parse(r.GetString(0)), r.GetString(1), r.GetString(2),
                r.GetInt32(3) != 0, r.GetDouble(4),
                r.IsDBNull(5) ? null : r.GetString(5),
                r.IsDBNull(6) ? null : r.GetString(6)));
        }
        return items;
    }
}

public sealed class ImportJobRepository : RepoBase, IImportJobRepository
{
    public ImportJobRepository(SqliteConnectionFactory f) : base(f) { }

    private static ImportJobRow MapJob(SqliteDataReader r)
        => new(Guid.Parse(r.GetString(0)), Guid.Parse(r.GetString(1)), r.GetString(2),
            r.GetInt32(3), r.GetInt32(4), r.GetString(5), r.GetString(6));

    public async Task<ImportJobRow?> FindJobAsync(Guid jobId, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        c.CommandText = "SELECT id,validation_id,status,applied,quarantined,idempotency_key,file_hash FROM import_jobs WHERE id=$id";
        c.Parameters.AddWithValue("$id", jobId.ToString());
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? MapJob(r) : null;
    }

    public async Task<ImportJobRow?> FindJobByIdempotencyKeyAsync(string key, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        c.CommandText = "SELECT id,validation_id,status,applied,quarantined,idempotency_key,file_hash FROM import_jobs WHERE idempotency_key=$k";
        c.Parameters.AddWithValue("$k", key);
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? MapJob(r) : null;
    }

    public async Task<ImportValidationRow?> FindValidationAsync(Guid validationId, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        c.CommandText = "SELECT id,file_hash,mapping,status,rows_json,created_at,idempotency_key FROM import_validations WHERE id=$id";
        c.Parameters.AddWithValue("$id", validationId.ToString());
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
        return new ImportValidationRow(Guid.Parse(r.GetString(0)), r.GetString(1), r.GetString(2),
            r.GetString(3), r.GetString(4), DateTimeOffset.Parse(r.GetString(5)), r.GetString(6));
    }
}
