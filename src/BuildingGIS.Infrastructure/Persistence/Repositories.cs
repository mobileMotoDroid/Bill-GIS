using System.Text;
using BuildingGIS.Application.Ports;
using BuildingGIS.Domain.Common;
using BuildingGIS.Domain.Entities;
using Microsoft.Data.Sqlite;

namespace BuildingGIS.Infrastructure.Persistence;

public abstract class RepoBase
{
    private readonly SqliteConnectionFactory _factory;
    protected RepoBase(SqliteConnectionFactory factory) => _factory = factory;

    protected async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var h = await _factory.OpenReadAsync(ct).ConfigureAwait(false);
        return (SqliteConnection)h.Connection;
    }

    protected static string BranchClause(string column, IReadOnlySet<string>? branchIds, SqliteCommand c, string pfx = "$b")
    {
        if (branchIds is null) return "1=1";
        if (branchIds.Count == 0) return "1=0";
        var names = new List<string>();
        var i = 0;
        foreach (var b in branchIds)
        {
            var n = pfx + i++;
            c.Parameters.AddWithValue(n, b);
            names.Add(n);
        }
        return $"({column} IN ({string.Join(',', names)}))";
    }

    /// <summary>Branch rule for buildings: visible when unassigned or linked to an accessible-branch project.</summary>
    protected static string BuildingBranchClause(IReadOnlySet<string>? branchIds, SqliteCommand c)
    {
        if (branchIds is null) return "1=1";
        if (branchIds.Count == 0) return "1=0";
        var names = new List<string>();
        var i = 0;
        foreach (var b in branchIds)
        {
            var n = "$bb" + i++;
            c.Parameters.AddWithValue(n, b);
            names.Add(n);
        }
        var ins = string.Join(',', names);
        return "(NOT EXISTS(SELECT 1 FROM project_buildings pb0 WHERE pb0.building_id=b.id)" +
               " OR EXISTS(SELECT 1 FROM project_buildings pb JOIN projects p ON p.id=pb.project_id" +
               $" WHERE pb.building_id=b.id AND p.branch_id IN ({ins})))";
    }

    protected static void AddBbox(SqliteCommand c, StringBuilder where, string tableAlias, string geomCol, Bbox bbox,
        string? tableName = null)
    {
        c.Parameters.AddWithValue("$x0", bbox.MinLon);
        c.Parameters.AddWithValue("$y0", bbox.MinLat);
        c.Parameters.AddWithValue("$x1", bbox.MaxLon);
        c.Parameters.AddWithValue("$y1", bbox.MaxLat);
        var t = tableName ?? tableAlias;
        where.Append($" AND {tableAlias}.rowid IN (SELECT rowid FROM SpatialIndex" +
            $" WHERE f_table_name='{t}' AND f_geometry_column='{geomCol}'" +
            " AND search_frame=BuildMbr($x0,$y0,$x1,$y1,4326))" +
            $" AND ST_Intersects({tableAlias}.{geomCol}, BuildMbr($x0,$y0,$x1,$y1,4326))");
    }

    protected static bool TryCursor(string? cursor, out long rowid)
    {
        rowid = 0;
        if (string.IsNullOrEmpty(cursor)) return true;
        try { return long.TryParse(Encoding.UTF8.GetString(Convert.FromBase64String(cursor)), out rowid); }
        catch (FormatException) { return false; }
    }

    protected static string? NextCursor(SqliteDataReader r, int fetched, int limit)
    {
        // caller fetched limit+1 rows; when page is full the last row's rowid becomes the cursor
        return null;
    }

    protected static string? CursorOf(long rowid)
        => Convert.ToBase64String(Encoding.UTF8.GetBytes(rowid.ToString()));

    protected static GeoPoint? ReadPoint(SqliteDataReader r, int x, int y)
        => r.IsDBNull(x) || r.IsDBNull(y) ? null : new GeoPoint(r.GetDouble(x), r.GetDouble(y));

    protected static DateTimeOffset ReadDto(SqliteDataReader r, int i)
        => r.IsDBNull(i) ? default : DateTimeOffset.Parse(r.GetString(i));

    protected static DateOnly? ReadDate(SqliteDataReader r, int i)
        => r.IsDBNull(i) ? null : DateOnly.ParseExact(r.GetString(i), "yyyy-MM-dd");

    protected static string Esc(string s) => s.Replace("%", "\\%").Replace("_", "\\_");
}

public sealed class BuildingRepository : RepoBase, IBuildingRepository
{
    public BuildingRepository(SqliteConnectionFactory f) : base(f) { }

    private const string Cols =
        "b.id,b.name,b.address_raw,b.address_normalized,ST_X(b.location),ST_Y(b.location)," +
        "b.accuracy,b.built_year,b.floors,b.use_type,b.source_system,b.source_id,b.version,b.updated_at,b.verified_at,b.rowid";

    private static Building Map(SqliteDataReader r) => new()
    {
        Id = Guid.Parse(r.GetString(0)),
        Name = r.GetString(1),
        AddressRaw = r.IsDBNull(2) ? null : r.GetString(2),
        AddressNormalized = r.IsDBNull(3) ? null : r.GetString(3),
        Location = ReadPoint(r, 4, 5),
        Accuracy = Enum.TryParse<AccuracyLevel>(r.GetString(6), true, out var a) ? a : AccuracyLevel.Unknown,
        BuiltYear = r.IsDBNull(7) ? null : r.GetInt32(7),
        Floors = r.IsDBNull(8) ? null : r.GetInt32(8),
        UseType = r.IsDBNull(9) ? null : r.GetString(9),
        SourceSystem = r.GetString(10),
        SourceId = r.IsDBNull(11) ? "" : r.GetString(11),
        RowVersion = r.GetInt64(12),
        UpdatedAt = ReadDto(r, 13),
        VerifiedAt = r.IsDBNull(14) ? null : ReadDto(r, 14),
    };

    public async Task<Building?> FindByIdAsync(Guid id, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        c.CommandText = $"SELECT {Cols} FROM buildings b WHERE b.id=$id";
        c.Parameters.AddWithValue("$id", id.ToString());
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Map(r) : null;
    }

    public async Task<Building?> FindBySourceAsync(string sourceSystem, string sourceId, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        c.CommandText = $"SELECT {Cols} FROM buildings b WHERE b.source_system=$ss AND b.source_id=$si";
        c.Parameters.AddWithValue("$ss", sourceSystem);
        c.Parameters.AddWithValue("$si", sourceId);
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Map(r) : null;
    }

    public async Task<(IReadOnlyList<Building>, string?)> SearchAsync(
        Bbox? bbox, IReadOnlySet<string>? branchIds, string? nameLike, string? cursor, int limit, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        var where = new StringBuilder(" WHERE " + BuildingBranchClause(branchIds, c));
        if (bbox is { } bb) AddBbox(c, where, "b", "location", bb, "buildings");
        if (!string.IsNullOrWhiteSpace(nameLike))
        {
            where.Append(" AND (b.name LIKE $nl ESCAPE '\\' OR b.address_raw LIKE $nl ESCAPE '\\' OR b.address_normalized LIKE $nl ESCAPE '\\')");
            c.Parameters.AddWithValue("$nl", "%" + Esc(nameLike.Trim()) + "%");
        }
        if (TryCursor(cursor, out var cur) && cur > 0)
        {
            where.Append(" AND b.rowid > $cur");
            c.Parameters.AddWithValue("$cur", cur);
        }
        c.CommandText = $"SELECT {Cols} FROM buildings b{where} ORDER BY b.rowid LIMIT $lim";
        c.Parameters.AddWithValue("$lim", limit);
        var items = new List<Building>();
        string? next = null;
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            items.Add(Map(r));
            next = CursorOf(r.GetInt64(15));
        }
        return (items, next);
    }

    public async Task<int> CountMissingLocationAsync(Bbox? bbox, IReadOnlySet<string>? branchIds, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        var where = new StringBuilder(" WHERE b.location IS NULL AND " + BuildingBranchClause(branchIds, c));
        c.CommandText = $"SELECT COUNT(*) FROM buildings b{where}";
        return Convert.ToInt32(await c.ExecuteScalarAsync(ct).ConfigureAwait(false));
    }
}

public sealed class ProjectRepository : RepoBase, IProjectRepository
{
    public ProjectRepository(SqliteConnectionFactory f) : base(f) { }

    private const string Cols =
        "p.id,p.code,p.name,p.branch_id,p.status,p.assignee,p.start_date,p.end_date," +
        "p.customer_source_id,p.source_system,p.source_id,p.version,p.updated_at,p.rowid";

    private const string LocSql =
        "(SELECT ST_X(b2.location) FROM project_buildings pb JOIN buildings b2 ON b2.id=pb.building_id" +
        " WHERE pb.project_id=p.id AND b2.location IS NOT NULL LIMIT 1)";
    private const string LocSqlY =
        "(SELECT ST_Y(b2.location) FROM project_buildings pb JOIN buildings b2 ON b2.id=pb.building_id" +
        " WHERE pb.project_id=p.id AND b2.location IS NOT NULL LIMIT 1)";

    private static Project Map(SqliteDataReader r, int o = 0) => new()
    {
        Id = Guid.Parse(r.GetString(o)),
        Code = r.GetString(o + 1),
        Name = r.GetString(o + 2),
        BranchId = r.GetString(o + 3),
        Status = r.GetString(o + 4),
        Assignee = r.IsDBNull(o + 5) ? null : r.GetString(o + 5),
        StartDate = ReadDate(r, o + 6),
        EndDate = ReadDate(r, o + 7),
        CustomerSourceId = r.IsDBNull(o + 8) ? null : r.GetString(o + 8),
        SourceSystem = r.GetString(o + 9),
        SourceId = r.IsDBNull(o + 10) ? "" : r.GetString(o + 10),
        RowVersion = r.GetInt64(o + 11),
        UpdatedAt = ReadDto(r, o + 12),
    };

    public async Task<Project?> FindByIdAsync(Guid id, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        c.CommandText = $"SELECT {Cols} FROM projects p WHERE p.id=$id";
        c.Parameters.AddWithValue("$id", id.ToString());
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Map(r) : null;
    }

    public async Task<(IReadOnlyList<Project>, string?, int)> SearchAsync(
        Bbox? bbox, string? status, string? assignee, DateOnly? from, DateOnly? to,
        IReadOnlySet<string>? branchIds, string? cursor, int limit, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        var where = new StringBuilder(" WHERE " + BranchClause("p.branch_id", branchIds, c));
        if (!string.IsNullOrWhiteSpace(status))
        {
            where.Append(" AND p.status=$st");
            c.Parameters.AddWithValue("$st", status);
        }
        if (!string.IsNullOrWhiteSpace(assignee))
        {
            where.Append(" AND p.assignee LIKE $asg ESCAPE '\\'");
            c.Parameters.AddWithValue("$asg", "%" + Esc(assignee) + "%");
        }
        if (from is { } f)
        {
            where.Append(" AND (p.end_date IS NULL OR p.end_date >= $df)");
            c.Parameters.AddWithValue("$df", f.ToString("yyyy-MM-dd"));
        }
        if (to is { } t)
        {
            where.Append(" AND (p.start_date IS NULL OR p.start_date <= $dt)");
            c.Parameters.AddWithValue("$dt", t.ToString("yyyy-MM-dd"));
        }
        if (bbox is { } bb)
        {
            c.Parameters.AddWithValue("$x0", bb.MinLon);
            c.Parameters.AddWithValue("$y0", bb.MinLat);
            c.Parameters.AddWithValue("$x1", bb.MaxLon);
            c.Parameters.AddWithValue("$y1", bb.MaxLat);
            where.Append(" AND EXISTS(SELECT 1 FROM project_buildings pb JOIN buildings bx ON bx.id=pb.building_id" +
                " WHERE pb.project_id=p.id AND bx.location IS NOT NULL" +
                " AND bx.rowid IN (SELECT rowid FROM SpatialIndex WHERE f_table_name='buildings'" +
                " AND f_geometry_column='location' AND search_frame=BuildMbr($x0,$y0,$x1,$y1,4326))" +
                " AND ST_Intersects(bx.location, BuildMbr($x0,$y0,$x1,$y1,4326)))");
        }
        if (TryCursor(cursor, out var cur) && cur > 0)
        {
            where.Append(" AND p.rowid > $cur");
            c.Parameters.AddWithValue("$cur", cur);
        }
        c.CommandText = $"SELECT {Cols},{LocSql},{LocSqlY} FROM projects p{where} ORDER BY p.rowid LIMIT $lim";
        c.Parameters.AddWithValue("$lim", limit);
        var items = new List<Project>();
        string? next = null;
        var missing = 0;
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            items.Add(Map(r));
            if (r.IsDBNull(14)) missing++;
            next = CursorOf(r.GetInt64(13));
        }
        return (items, next, missing);
    }

    public async Task<IReadOnlyList<Guid>> GetBuildingIdsAsync(Guid projectId, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        c.CommandText = "SELECT building_id FROM project_buildings WHERE project_id=$id ORDER BY building_id";
        c.Parameters.AddWithValue("$id", projectId.ToString());
        var list = new List<Guid>();
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Guid.Parse(r.GetString(0)));
        return list;
    }

    public async Task<IReadOnlyList<Guid>> FindProjectIdsByBuildingAsync(Guid buildingId, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        c.CommandText = "SELECT project_id FROM project_buildings WHERE building_id=$id ORDER BY project_id";
        c.Parameters.AddWithValue("$id", buildingId.ToString());
        var list = new List<Guid>();
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Guid.Parse(r.GetString(0)));
        return list;
    }

    public async Task<IReadOnlyList<Project>> FindByNameLikeAsync(string normalizedName, IReadOnlySet<string>? branchIds, int limit, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        var where = " WHERE " + BranchClause("p.branch_id", branchIds, c) + " AND p.name LIKE $n ESCAPE '\\'";
        c.CommandText = $"SELECT {Cols} FROM projects p{where} ORDER BY p.rowid LIMIT $lim";
        c.Parameters.AddWithValue("$n", "%" + Esc(normalizedName) + "%");
        c.Parameters.AddWithValue("$lim", limit);
        var items = new List<Project>();
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) items.Add(Map(r));
        return items;
    }
}

public sealed class PartyRepository : RepoBase, IPartyRepository
{
    public PartyRepository(SqliteConnectionFactory f) : base(f) { }

    public async Task<(IReadOnlyList<Party>, string?)> SearchAsync(
        PartyKind kind, Bbox? bbox, IReadOnlySet<string>? branchIds, string? filter, string? cursor, int limit, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        var kindStr = kind.ToString().ToLowerInvariant();
        var where = new StringBuilder(" WHERE p.kind=$k AND (p.branch_id='' OR " + BranchClause("p.branch_id", branchIds, c) + ")");
        c.Parameters.AddWithValue("$k", kindStr);
        if (bbox is { } bb) AddBbox(c, where, "p", "location", bb, "parties");
        if (!string.IsNullOrWhiteSpace(filter))
        {
            where.Append(" AND p.name LIKE $f ESCAPE '\\'");
            c.Parameters.AddWithValue("$f", "%" + Esc(filter) + "%");
        }
        if (TryCursor(cursor, out var cur) && cur > 0)
        {
            where.Append(" AND p.rowid > $cur");
            c.Parameters.AddWithValue("$cur", cur);
        }
        c.CommandText =
            "SELECT p.id,p.kind,p.branch_id,p.name,ST_X(p.location),ST_Y(p.location)," +
            $"p.source_system,p.source_id,p.updated_at,p.rowid FROM parties p{where} ORDER BY p.rowid LIMIT $lim";
        c.Parameters.AddWithValue("$lim", limit);
        var items = new List<Party>();
        string? next = null;
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            items.Add(new Party
            {
                Id = Guid.Parse(r.GetString(0)),
                Kind = kind,
                BranchId = r.GetString(2),
                Name = r.GetString(3),
                Location = ReadPoint(r, 4, 5),
                SourceSystem = r.GetString(6),
                SourceId = r.IsDBNull(7) ? "" : r.GetString(7),
                UpdatedAt = ReadDto(r, 8),
            });
            next = CursorOf(r.GetInt64(9));
        }
        return (items, next);
    }
}

public sealed class FacilityRepository : RepoBase, IFacilityRepository
{
    public FacilityRepository(SqliteConnectionFactory f) : base(f) { }

    public async Task<(IReadOnlyList<Facility>, string?)> SearchAsync(
        FacilityKind kind, Bbox? bbox, IReadOnlySet<string>? branchIds, string? filter, string? cursor, int limit, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        var kindStr = kind.ToString().ToLowerInvariant();
        var where = new StringBuilder(" WHERE f.kind=$k AND (f.branch_id IS NULL OR " + BranchClause("f.branch_id", branchIds, c) + ")");
        c.Parameters.AddWithValue("$k", kindStr);
        if (bbox is { } bb) AddBbox(c, where, "f", "location", bb, "facilities");
        if (!string.IsNullOrWhiteSpace(filter))
        {
            where.Append(" AND f.name LIKE $f ESCAPE '\\'");
            c.Parameters.AddWithValue("$f", "%" + Esc(filter) + "%");
        }
        if (TryCursor(cursor, out var cur) && cur > 0)
        {
            where.Append(" AND f.rowid > $cur");
            c.Parameters.AddWithValue("$cur", cur);
        }
        c.CommandText =
            "SELECT f.id,f.kind,f.branch_id,f.name,ST_X(f.location),ST_Y(f.location),f.capacity," +
            $"f.source_system,f.source_id,f.updated_at,f.rowid FROM facilities f{where} ORDER BY f.rowid LIMIT $lim";
        c.Parameters.AddWithValue("$lim", limit);
        var items = new List<Facility>();
        string? next = null;
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            items.Add(new Facility
            {
                Id = Guid.Parse(r.GetString(0)),
                Kind = kind,
                BranchId = r.IsDBNull(2) ? "" : r.GetString(2),
                Name = r.GetString(3),
                Location = ReadPoint(r, 4, 5),
                Capacity = r.IsDBNull(6) ? null : r.GetInt64(6),
                SourceSystem = r.GetString(7),
                SourceId = r.IsDBNull(8) ? "" : r.GetString(8),
                UpdatedAt = ReadDto(r, 9),
            });
            next = CursorOf(r.GetInt64(10));
        }
        return (items, next);
    }
}
