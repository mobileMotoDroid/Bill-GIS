using System.Text;
using BuildingGIS.Application.Ports;
using BuildingGIS.Domain.Common;
using Microsoft.Data.Sqlite;

namespace BuildingGIS.Infrastructure.Persistence;

/// <summary>Generic spatial search over allowlisted entity kinds (O16/O20).</summary>
public sealed class SpatialRepository : RepoBase, ISpatialRepository
{
    public SpatialRepository(SqliteConnectionFactory f) : base(f) { }

    private sealed record KindSpec(string Table, string Alias, string GeomCol, string LabelCol, string? KindValue);

    private static KindSpec SpecFor(string kind) => kind switch
    {
        "building" => new("buildings", "t", "location", "name", null),
        "project" or "site" => new("projects", "t", null!, "name", null),
        "customer" or "supplier" or "contractor" => new("parties", "t", "location", "name", kind),
        "office" or "factory" or "warehouse" => new("facilities", "t", "location", "name", kind),
        _ => throw new ArgumentException($"unknown entity kind: {kind}"),
    };

    private static string RelExpr(SpatialRelation rel, string geomExpr) => rel switch
    {
        SpatialRelation.Intersects => $"ST_Intersects({geomExpr}, BuildMbr($x0,$y0,$x1,$y1,4326))",
        SpatialRelation.Covers => $"ST_Covers(BuildMbr($x0,$y0,$x1,$y1,4326), {geomExpr})",
        SpatialRelation.Within => $"ST_Within({geomExpr}, BuildMbr($x0,$y0,$x1,$y1,4326))",
        _ => throw new ArgumentOutOfRangeException(nameof(rel)),
    };

    private const string ProjLocX =
        "(SELECT ST_X(b2.location) FROM project_buildings pb JOIN buildings b2 ON b2.id=pb.building_id" +
        " WHERE pb.project_id=t.id AND b2.location IS NOT NULL LIMIT 1)";
    private const string ProjLocY =
        "(SELECT ST_Y(b2.location) FROM project_buildings pb JOIN buildings b2 ON b2.id=pb.building_id" +
        " WHERE pb.project_id=t.id AND b2.location IS NOT NULL LIMIT 1)";

    private static string ProjRelExpr(SpatialRelation rel)
        => "EXISTS(SELECT 1 FROM project_buildings pb JOIN buildings bx ON bx.id=pb.building_id" +
           " WHERE pb.project_id=t.id AND bx.location IS NOT NULL AND " +
           rel switch
           {
               SpatialRelation.Intersects => "ST_Intersects(bx.location, BuildMbr($x0,$y0,$x1,$y1,4326))",
               SpatialRelation.Covers => "ST_Covers(BuildMbr($x0,$y0,$x1,$y1,4326), bx.location)",
               SpatialRelation.Within => "ST_Within(bx.location, BuildMbr($x0,$y0,$x1,$y1,4326))",
               _ => "1=0",
           } + ")";

    public async Task<(IReadOnlyList<SpatialItem>, string?, int)> SearchAsync(
        string entityKind, Bbox? bbox, SpatialRelation relation, IReadOnlySet<string>? branchIds,
        string? filter, string? cursor, int limit, CancellationToken ct)
    {
        var spec = SpecFor(entityKind);
        var isProject = spec.GeomCol is null;
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();

        string branchCol = spec.Table switch
        {
            "projects" => "t.branch_id",
            "parties" => "t.branch_id",
            "facilities" => "t.branch_id",
            _ => "", // buildings: project-derived branch rule
        };
        var where = new StringBuilder(" WHERE ");
        if (spec.Table == "buildings")
            where.Append(BuildingBranchClause(branchIds, c).Replace("b.id", "t.id"));
        else if (spec.Table == "parties")
            where.Append("(t.branch_id='' OR " + BranchClause(branchCol, branchIds, c) + ")");
        else if (spec.Table == "facilities")
            where.Append("(t.branch_id IS NULL OR " + BranchClause(branchCol, branchIds, c) + ")");
        else
            where.Append(BranchClause(branchCol, branchIds, c));

        if (spec.KindValue is not null)
        {
            where.Append(" AND t.kind=$k");
            c.Parameters.AddWithValue("$k", spec.KindValue);
        }
        if (bbox is { } bb)
        {
            c.Parameters.AddWithValue("$x0", bb.MinLon);
            c.Parameters.AddWithValue("$y0", bb.MinLat);
            c.Parameters.AddWithValue("$x1", bb.MaxLon);
            c.Parameters.AddWithValue("$y1", bb.MaxLat);
            where.Append(isProject
                ? " AND " + ProjRelExpr(relation)
                : " AND t." + spec.GeomCol + " IS NOT NULL AND " + RelExpr(relation, "t." + spec.GeomCol));
        }
        if (!string.IsNullOrWhiteSpace(filter))
        {
            where.Append(" AND t." + spec.LabelCol + " LIKE $f ESCAPE '\\'");
            c.Parameters.AddWithValue("$f", "%" + Esc(filter) + "%");
        }
        if (TryCursor(cursor, out var cur) && cur > 0)
        {
            where.Append(" AND t.rowid > $cur");
            c.Parameters.AddWithValue("$cur", cur);
        }

        var xExpr = isProject ? ProjLocX : "ST_X(t." + spec.GeomCol + ")";
        var yExpr = isProject ? ProjLocY : "ST_Y(t." + spec.GeomCol + ")";
        var statusCol = spec.Table == "projects" ? ",t.status" : ",NULL";
        var branchSel = spec.Table == "buildings" ? ",''" : ",COALESCE(t.branch_id,'')";
        c.CommandText =
            $"SELECT t.id,t.{spec.LabelCol},{xExpr},{yExpr}{statusCol}{branchSel},t.rowid" +
            $" FROM {spec.Table} t{where} ORDER BY t.rowid LIMIT $lim";
        c.Parameters.AddWithValue("$lim", limit);

        var items = new List<SpatialItem>();
        string? next = null;
        var missing = 0;
        using (var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                var loc = ReadPoint(r, 2, 3);
                if (loc is null) missing++;
                items.Add(new SpatialItem(Guid.Parse(r.GetString(0)), r.GetString(1), null, loc,
                    r.IsDBNull(4) ? null : r.GetString(4),
                    r.IsDBNull(5) ? "" : r.GetString(5), null));
                next = CursorOf(r.GetInt64(6));
            }
        }
        return (items, next, missing);
    }

    public async Task<IReadOnlyList<ClusterCell>> ClusterAsync(
        string entityKind, Bbox bbox, double cellDegrees, IReadOnlySet<string>? branchIds, CancellationToken ct)
    {
        var spec = SpecFor(entityKind);
        if (spec.GeomCol is null)
            return Array.Empty<ClusterCell>(); // project clustering not supported in Phase 1 grid mode

        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        var where = new StringBuilder(" WHERE t." + spec.GeomCol + " IS NOT NULL AND " + RelExpr(SpatialRelation.Intersects, "t." + spec.GeomCol));
        c.Parameters.AddWithValue("$x0", bbox.MinLon);
        c.Parameters.AddWithValue("$y0", bbox.MinLat);
        c.Parameters.AddWithValue("$x1", bbox.MaxLon);
        c.Parameters.AddWithValue("$y1", bbox.MaxLat);
        if (spec.KindValue is not null) { where.Append(" AND t.kind=$k"); c.Parameters.AddWithValue("$k", spec.KindValue); }
        if (spec.Table == "buildings")
            where.Append(" AND " + BuildingBranchClause(branchIds, c).Replace("b.id", "t.id"));
        else
            where.Append(" AND (t.branch_id='' OR t.branch_id IS NULL OR " + BranchClause("t.branch_id", branchIds, c) + ")");

        c.CommandText =
            "SELECT CAST((ST_X(t." + spec.GeomCol + ")-$x0)/$cell AS INTEGER) gx," +
            " CAST((ST_Y(t." + spec.GeomCol + ")-$y0)/$cell AS INTEGER) gy," +
            " COUNT(*), AVG(ST_X(t." + spec.GeomCol + ")), AVG(ST_Y(t." + spec.GeomCol + "))" +
            $" FROM {spec.Table} t{where} GROUP BY gx, gy ORDER BY 3 DESC LIMIT 1000";
        c.Parameters.AddWithValue("$cell", cellDegrees);
        var items = new List<ClusterCell>();
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            items.Add(new ClusterCell(r.GetDouble(3), r.GetDouble(4), r.GetInt32(2)));
        return items;
    }
}

/// <summary>SpatiaLite-backed coordinate transforms (O30).</summary>
public sealed class SpatialFunctions : RepoBase, ISpatialFunctions
{
    public SpatialFunctions(SqliteConnectionFactory f) : base(f) { }

    public async Task<(double, double)?> TransformAsync(double lon, double lat, int fromSrid, int toSrid, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var c = conn.CreateCommand();
        c.CommandText = "SELECT ST_X(g), ST_Y(g) FROM (SELECT ST_Transform(MakePoint($lon,$lat,$f), $t) g)";
        c.Parameters.AddWithValue("$lon", lon);
        c.Parameters.AddWithValue("$lat", lat);
        c.Parameters.AddWithValue("$f", fromSrid);
        c.Parameters.AddWithValue("$t", toSrid);
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false) || r.IsDBNull(0)) return null;
        return (r.GetDouble(0), r.GetDouble(1));
    }
}
