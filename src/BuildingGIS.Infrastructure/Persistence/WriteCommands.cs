using System.Text.Json;
using BuildingGIS.Application.Ports;
using BuildingGIS.Domain.Entities;
using Microsoft.Data.Sqlite;

namespace BuildingGIS.Infrastructure.Persistence;

/// <summary>Write-side commands executed inside the write queue's transaction.</summary>
public sealed class WriteCommands : IWriteCommands
{
    private static readonly HashSet<string> AllowedTables = new(StringComparer.Ordinal)
    {
        "buildings", "projects", "parties", "facilities", "estimates", "sales_orders",
        "invoices", "payments", "sales_records", "construction_progress", "drawings",
        "sales_areas", "administrative_areas",
    };

    private static SqliteCommand Cmd(IWriteContext ctx, string sql)
    {
        var c = ((SqliteConnection)ctx.Connection).CreateCommand();
        c.Transaction = (SqliteTransaction)ctx.Transaction;
        c.CommandText = sql;
        return c;
    }

    /// <summary>
    /// Generic upsert keyed on (source_system, source_id). On conflict, updates only
    /// when the incoming record is not older than the stored one (latest-wins,
    /// protects against out-of-order resends).
    /// </summary>
    public async Task UpsertAsync(IWriteContext ctx, UpsertRow row, CancellationToken ct)
    {
        if (!AllowedTables.Contains(row.Table))
            throw new InvalidOperationException($"Table '{row.Table}' is not allowed for upsert.");

        // find existing id + updated_at
        string? existingId = null;
        DateTimeOffset? existingUpdated = null;
        using (var c = Cmd(ctx, $"SELECT id, updated_at FROM {row.Table} WHERE source_system=$ss AND source_id=$si LIMIT 1"))
        {
            c.Parameters.AddWithValue("$ss", row.SourceSystem);
            c.Parameters.AddWithValue("$si", (object?)row.SourceId ?? DBNull.Value);
            using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                existingId = r.GetString(0);
                var s = r.IsDBNull(1) ? null : r.GetString(1);
                if (s is not null && DateTimeOffset.TryParse(s, out var dto)) existingUpdated = dto;
            }
        }

        var now = DateTimeOffset.UtcNow.ToString("O");
        double? lonV = null, latV = null;
        if (row.Values.TryGetValue("lon", out var lo) && lo is double l1) lonV = l1;
        if (row.Values.TryGetValue("lat", out var la) && la is double l2) latV = l2;
        var hasGeom = lonV.HasValue && latV.HasValue;
        var geomColumn = row.Table is "buildings" or "parties" or "facilities" ? "location" : "geom";

        if (existingId is null)
        {
            var cols = new List<string> { "source_system", "source_id", "updated_at" };
            var pars = new List<string> { "$ss", "$si", "$up" };
            using var c = Cmd(ctx, "");
            var i = 0;
            foreach (var (k, v) in row.Values)
            {
                if (k is "source_system" or "source_id" or "updated_at" or "lon" or "lat") continue;
                cols.Add(k); pars.Add("$p" + i);
                c.Parameters.AddWithValue("$p" + i, ToDb(v));
                i++;
            }
            if (hasGeom)
            {
                cols.Add(geomColumn); pars.Add($"MakePoint($lon,$lat,4326)");
                c.Parameters.AddWithValue("$lon", lonV!.Value);
                c.Parameters.AddWithValue("$lat", latV!.Value);
            }
            c.CommandText = $"INSERT INTO {row.Table}({string.Join(',', cols)}) VALUES({string.Join(',', pars)})";
            c.Parameters.AddWithValue("$ss", row.SourceSystem);
            c.Parameters.AddWithValue("$si", (object?)row.SourceId ?? DBNull.Value);
            c.Parameters.AddWithValue("$up", row.UpdatedAt == default ? now : row.UpdatedAt.ToString("O"));
            await c.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        else if (existingUpdated is null || row.UpdatedAt >= existingUpdated)
        {
            var sets = new List<string> { "updated_at=$up" };
            using var c = Cmd(ctx, "");
            var i = 0;
            foreach (var (k, v) in row.Values)
            {
                if (k is "id" or "source_system" or "source_id" or "updated_at" or "lon" or "lat") continue;
                sets.Add($"{k}=$p{i}");
                c.Parameters.AddWithValue("$p" + i, ToDb(v));
                i++;
            }
            if (hasGeom)
            {
                sets.Add($"{geomColumn}=MakePoint($lon,$lat,4326)");
                c.Parameters.AddWithValue("$lon", lonV!.Value);
                c.Parameters.AddWithValue("$lat", latV!.Value);
            }
            c.CommandText = $"UPDATE {row.Table} SET {string.Join(',', sets)} WHERE id=$id";
            c.Parameters.AddWithValue("$id", existingId);
            c.Parameters.AddWithValue("$up", row.UpdatedAt == default ? now : row.UpdatedAt.ToString("O"));
            await c.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private static object ToDb(object? v) => v switch
    {
        null => DBNull.Value,
        Guid g => g.ToString(),
        DateTimeOffset d => d.ToString("O"),
        DateOnly d => d.ToString("yyyy-MM-dd"),
        bool b => b ? 1 : 0,
        _ => v,
    };

    /// <summary>Insert + geometry for buildings on create path (lon/lat handled via MakePoint).</summary>
    public async Task<int> UpdateBuildingLocationAsync(IWriteContext ctx, Guid id, double lon, double lat,
        string accuracy, long expectedVersion, DateTimeOffset updatedAt, CancellationToken ct)
    {
        using var c = Cmd(ctx,
            "UPDATE buildings SET location=MakePoint($lon,$lat,4326), accuracy=$acc," +
            " version=version+1, updated_at=$up WHERE id=$id AND version=$v");
        c.Parameters.AddWithValue("$lon", lon);
        c.Parameters.AddWithValue("$lat", lat);
        c.Parameters.AddWithValue("$acc", accuracy);
        c.Parameters.AddWithValue("$up", updatedAt.ToString("O"));
        c.Parameters.AddWithValue("$id", id.ToString());
        c.Parameters.AddWithValue("$v", expectedVersion);
        return await c.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<int> SaveSalesAreaAsync(IWriteContext ctx, SalesArea area, long expectedVersion, DateTimeOffset updatedAt, CancellationToken ct)
    {
        using var check = Cmd(ctx, "SELECT version FROM sales_areas WHERE id=$id");
        check.Parameters.AddWithValue("$id", area.Id.ToString());
        var existing = await check.ExecuteScalarAsync(ct).ConfigureAwait(false);
        var geomExpr = area.PolygonWkt is null ? "NULL" : "GeomFromText($wkt,4326)";
        if (existing is null)
        {
            using var ins = Cmd(ctx,
                $"INSERT INTO sales_areas(id,name,assignee,geom,version,updated_at,source_system)" +
                $" VALUES($id,$name,$asg,{geomExpr},1,$up,'local')");
            ins.Parameters.AddWithValue("$id", area.Id.ToString());
            ins.Parameters.AddWithValue("$name", area.Name);
            ins.Parameters.AddWithValue("$asg", (object?)area.Assignee ?? DBNull.Value);
            ins.Parameters.AddWithValue("$wkt", (object?)area.PolygonWkt ?? DBNull.Value);
            ins.Parameters.AddWithValue("$up", updatedAt.ToString("O"));
            return await ins.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        using var upd = Cmd(ctx,
            $"UPDATE sales_areas SET name=$name, assignee=$asg, geom={geomExpr}," +
            " version=version+1, updated_at=$up WHERE id=$id AND version=$v");
        upd.Parameters.AddWithValue("$id", area.Id.ToString());
        upd.Parameters.AddWithValue("$name", area.Name);
        upd.Parameters.AddWithValue("$asg", (object?)area.Assignee ?? DBNull.Value);
        upd.Parameters.AddWithValue("$wkt", (object?)area.PolygonWkt ?? DBNull.Value);
        upd.Parameters.AddWithValue("$up", updatedAt.ToString("O"));
        upd.Parameters.AddWithValue("$v", expectedVersion);
        return await upd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<int> SaveSavedViewAsync(IWriteContext ctx, SavedView view, long expectedVersion, DateTimeOffset updatedAt, CancellationToken ct)
    {
        using var check = Cmd(ctx, "SELECT version FROM saved_views WHERE id=$id");
        check.Parameters.AddWithValue("$id", view.Id.ToString());
        var existing = await check.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (existing is null)
        {
            using var ins = Cmd(ctx,
                "INSERT INTO saved_views(id,owner_id,filter_json,version,updated_at) VALUES($id,$o,$s,1,$up)");
            ins.Parameters.AddWithValue("$id", view.Id.ToString());
            ins.Parameters.AddWithValue("$o", view.OwnerId);
            ins.Parameters.AddWithValue("$s", view.FilterJson);
            ins.Parameters.AddWithValue("$up", updatedAt.ToString("O"));
            return await ins.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        using var upd = Cmd(ctx,
            "UPDATE saved_views SET filter_json=$s, version=version+1, updated_at=$up WHERE id=$id AND version=$v");
        upd.Parameters.AddWithValue("$id", view.Id.ToString());
        upd.Parameters.AddWithValue("$s", view.FilterJson);
        upd.Parameters.AddWithValue("$up", updatedAt.ToString("O"));
        upd.Parameters.AddWithValue("$v", expectedVersion);
        return await upd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<int> SetDrawingLinkAsync(IWriteContext ctx, Guid drawingId, Guid buildingId, long expectedVersion, CancellationToken ct)
    {
        using var c = Cmd(ctx,
            "UPDATE drawings SET linked_building_id=$b, version=version+1, updated_at=$up WHERE id=$id AND version=$v");
        c.Parameters.AddWithValue("$b", buildingId.ToString());
        c.Parameters.AddWithValue("$up", DateTimeOffset.UtcNow.ToString("O"));
        c.Parameters.AddWithValue("$id", drawingId.ToString());
        c.Parameters.AddWithValue("$v", expectedVersion);
        return await c.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<int> SetLayerVisibilityAsync(IWriteContext ctx, Guid layerId, bool visible, double? opacity, CancellationToken ct)
    {
        using var c = Cmd(ctx,
            "UPDATE layers SET visible=$v, opacity=COALESCE($o, opacity) WHERE id=$id");
        c.Parameters.AddWithValue("$v", visible ? 1 : 0);
        c.Parameters.AddWithValue("$o", (object?)opacity ?? DBNull.Value);
        c.Parameters.AddWithValue("$id", layerId.ToString());
        return await c.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task InsertAuditAsync(IWriteContext ctx, AuditEvent e, CancellationToken ct)
    {
        using var c = Cmd(ctx,
            "INSERT INTO audit_events(id,actor,action,resource_id,scope,result,correlation_id,event_at)" +
            " VALUES($id,$a,$ac,$r,$s,$res,$c,$t)");
        c.Parameters.AddWithValue("$id", e.Id.ToString());
        c.Parameters.AddWithValue("$a", e.Actor);
        c.Parameters.AddWithValue("$ac", e.Action);
        c.Parameters.AddWithValue("$r", (object?)e.ResourceId ?? DBNull.Value);
        c.Parameters.AddWithValue("$s", (object?)e.Scope ?? DBNull.Value);
        c.Parameters.AddWithValue("$res", e.Result);
        c.Parameters.AddWithValue("$c", (object?)e.CorrelationId ?? DBNull.Value);
        c.Parameters.AddWithValue("$t", e.EventAt.ToString("O"));
        await c.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task InsertEditHistoryAsync(IWriteContext ctx, EditHistoryEntry e, CancellationToken ct)
    {
        using var c = Cmd(ctx,
            "INSERT INTO edit_history(id,resource_type,resource_id,actor,action,detail_json,event_at)" +
            " VALUES($id,$rt,$ri,$a,$ac,$d,$t)");
        c.Parameters.AddWithValue("$id", e.Id.ToString());
        c.Parameters.AddWithValue("$rt", e.ResourceType);
        c.Parameters.AddWithValue("$ri", e.ResourceId);
        c.Parameters.AddWithValue("$a", e.Actor);
        c.Parameters.AddWithValue("$ac", e.Action);
        c.Parameters.AddWithValue("$d", (object?)e.DetailJson ?? DBNull.Value);
        c.Parameters.AddWithValue("$t", e.EventAt.ToString("O"));
        await c.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task UpdateSyncCheckpointAsync(IWriteContext ctx, string sourceSystem, string cursor, DateTimeOffset at, CancellationToken ct)
    {
        using var c = Cmd(ctx,
            "INSERT INTO sync_checkpoints(source_system,cursor,last_success_at,last_status,applied,error_code)" +
            " VALUES($s,$c,$t,'success',0,NULL)" +
            " ON CONFLICT(source_system) DO UPDATE SET cursor=$c, last_success_at=$t, last_status='success', error_code=NULL");
        c.Parameters.AddWithValue("$s", sourceSystem);
        c.Parameters.AddWithValue("$c", cursor);
        c.Parameters.AddWithValue("$t", at.ToString("O"));
        await c.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task StartSyncRunAsync(IWriteContext ctx, Guid runId, string sourceSystem, DateTimeOffset startedAt, CancellationToken ct)
    {
        using var c = Cmd(ctx,
            "INSERT INTO sync_runs(id,source_system,started_at,status) VALUES($id,$s,$t,'running')");
        c.Parameters.AddWithValue("$id", runId.ToString());
        c.Parameters.AddWithValue("$s", sourceSystem);
        c.Parameters.AddWithValue("$t", startedAt.ToString("O"));
        await c.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task FinishSyncRunAsync(IWriteContext ctx, Guid runId, string status, long applied, string? errorCode, DateTimeOffset finishedAt, CancellationToken ct)
    {
        using var c = Cmd(ctx,
            "UPDATE sync_runs SET finished_at=$t, status=$st, applied=$a, error_code=$e WHERE id=$id");
        c.Parameters.AddWithValue("$t", finishedAt.ToString("O"));
        c.Parameters.AddWithValue("$st", status);
        c.Parameters.AddWithValue("$a", applied);
        c.Parameters.AddWithValue("$e", (object?)errorCode ?? DBNull.Value);
        c.Parameters.AddWithValue("$id", runId.ToString());
        await c.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        if (status == "success")
        {
            using var cp = Cmd(ctx,
                "UPDATE sync_checkpoints SET applied=$a, last_status='success', error_code=NULL WHERE source_system=(SELECT source_system FROM sync_runs WHERE id=$id)");
            cp.Parameters.AddWithValue("$a", applied);
            cp.Parameters.AddWithValue("$id", runId.ToString());
            await cp.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    public async Task<long> CountAppliedSinceRunAsync(IWriteContext ctx, Guid runId, CancellationToken ct)
    {
        using var c = Cmd(ctx, "SELECT applied FROM sync_runs WHERE id=$id");
        c.Parameters.AddWithValue("$id", runId.ToString());
        var v = await c.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return v is null or DBNull ? 0 : Convert.ToInt64(v);
    }

    public async Task RecordValidationAsync(IWriteContext ctx, ImportValidationRow row, CancellationToken ct)
    {
        using var c = Cmd(ctx,
            "INSERT INTO import_validations(id,file_hash,mapping,status,rows_json,created_at,idempotency_key)" +
            " VALUES($id,$h,$m,$s,$r,$t,$k)");
        c.Parameters.AddWithValue("$id", row.Id.ToString());
        c.Parameters.AddWithValue("$h", row.FileHash);
        c.Parameters.AddWithValue("$m", row.Mapping);
        c.Parameters.AddWithValue("$s", row.Status);
        c.Parameters.AddWithValue("$r", row.RowsJson);
        c.Parameters.AddWithValue("$t", row.CreatedAt.ToString("O"));
        c.Parameters.AddWithValue("$k", row.IdempotencyKey);
        await c.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task RecordJobAsync(IWriteContext ctx, ImportJobRow row, CancellationToken ct)
    {
        using var c = Cmd(ctx,
            "INSERT INTO import_jobs(id,validation_id,status,applied,quarantined,idempotency_key,file_hash,created_at)" +
            " VALUES($id,$v,$s,$a,$q,$k,$h,$t)");
        c.Parameters.AddWithValue("$id", row.JobId.ToString());
        c.Parameters.AddWithValue("$v", row.ValidationId.ToString());
        c.Parameters.AddWithValue("$s", row.Status);
        c.Parameters.AddWithValue("$a", row.Applied);
        c.Parameters.AddWithValue("$q", row.Quarantined);
        c.Parameters.AddWithValue("$k", row.IdempotencyKey);
        c.Parameters.AddWithValue("$h", row.FileHash);
        c.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("O"));
        await c.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task UpdateJobStatusAsync(IWriteContext ctx, Guid jobId, string status, int applied, int quarantined, CancellationToken ct)
    {
        using var c = Cmd(ctx,
            "UPDATE import_jobs SET status=$s, applied=$a, quarantined=$q WHERE id=$id");
        c.Parameters.AddWithValue("$s", status);
        c.Parameters.AddWithValue("$a", applied);
        c.Parameters.AddWithValue("$q", quarantined);
        c.Parameters.AddWithValue("$id", jobId.ToString());
        await c.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<ImportJobRow?> FindJobByIdempotencyKeyAsync(IWriteContext ctx, string key, CancellationToken ct)
    {
        using var c = Cmd(ctx,
            "SELECT id,validation_id,status,applied,quarantined,idempotency_key,file_hash FROM import_jobs WHERE idempotency_key=$k");
        c.Parameters.AddWithValue("$k", key);
        using var r = await c.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
        return new ImportJobRow(Guid.Parse(r.GetString(0)), Guid.Parse(r.GetString(1)), r.GetString(2),
            r.GetInt32(3), r.GetInt32(4), r.GetString(5), r.GetString(6));
    }
}
