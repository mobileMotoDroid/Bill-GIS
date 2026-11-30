using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BuildingGIS.Application.Ports;
using BuildingGIS.Contracts;
using BuildingGIS.Domain.Common;
using BuildingGIS.Domain.Entities;

namespace BuildingGIS.Application.Services;

/// <summary>O25 CSV入出力 / O26 GeoJSON入出力（取込検証→差分→承認→単一TX upsert）.</summary>
public sealed class ImportService : ServiceBase, IImportService
{
    private const long MaxFileBytes = 200L * 1024 * 1024;
    private const int MaxRows = 100_000;

    private readonly IImportJobRepository _jobs;
    private readonly IWriteQueue _writes;
    private readonly IWriteCommands _commands;
    private readonly ICsvParser _csv;
    private readonly IClock _clock2;

    public ImportService(ICurrentUserAccessor users, IClock clock,
        IImportJobRepository jobs, IWriteQueue writes, IWriteCommands commands, ICsvParser csv)
        : base(users, clock)
    {
        _jobs = jobs;
        _writes = writes;
        _commands = commands;
        _csv = csv;
        _clock2 = clock;
    }

    private sealed record StagedEnvelope(string FilePath, string Mapping, List<Dictionary<string, string>> Rows);

    public async Task<Result<ValidationResultDto>> ValidateAsync(string filePath, string mapping, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<ValidationResultDto>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.Import) is { } err) return Result.Fail<ValidationResultDto>(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (string.IsNullOrWhiteSpace(filePath)) return Validation<ValidationResultDto>("filePath が空です。");
        if (mapping is not ("buildings" or "projects" or "sales_records"))
            return Validation<ValidationResultDto>("mapping は buildings/projects/sales_records です。");
        var fullPath = Path.GetFullPath(filePath);
        if (fullPath.StartsWith(@"\\", StringComparison.Ordinal))
            return Validation<ValidationResultDto>("共有パス（UNC）のファイルは取り込めません。");
        var fi = new FileInfo(fullPath);
        if (!fi.Exists) return Result.Fail<ValidationResultDto>(ErrorCode.NotFound, "ファイルが見つかりません。");
        if (fi.Length > MaxFileBytes) return Validation<ValidationResultDto>("ファイルサイズ上限を超えています。");
        if (!string.Equals(fi.Extension, ".csv", StringComparison.OrdinalIgnoreCase))
            return Validation<ValidationResultDto>("CSV ファイルのみ対応しています。");

        var hash = await ComputeHashAsync(fullPath, ct).ConfigureAwait(false);
        var parse = await _csv.ParseAsync(fullPath, ct).ConfigureAwait(false);
        if (parse.Error is not null)
            return Validation<ValidationResultDto>(parse.Error);
        if (parse.Rows.Count == 0)
            return Validation<ValidationResultDto>("データ行がありません。");
        if (parse.Rows.Count > MaxRows)
            return Validation<ValidationResultDto>("行数上限を超えています。");

        var errors = new List<string>();
        var staged = new List<Dictionary<string, string>>(parse.Rows.Count);
        for (var i = 0; i < parse.Rows.Count; i++)
        {
            var row = parse.Rows[i];
            var rowErr = ValidateRow(mapping, row, i + 2);
            if (rowErr is not null) errors.Add(rowErr);
            else staged.Add(row);
        }

        var envelope = new StagedEnvelope(fullPath, mapping, staged);
        var validationId = Guid.NewGuid();
        var rowJson = JsonSerializer.Serialize(envelope);

        var saveResult = await _writes.EnqueueAsync(async (w, wct) =>
        {
            var row = new ImportValidationRow(validationId, hash, mapping, "validated", rowJson, _clock2.UtcNow, hash);
            await _commands.RecordValidationAsync(w, row, wct).ConfigureAwait(false);
            await _commands.InsertAuditAsync(w, new AuditEvent
            {
                Id = Guid.NewGuid(), Actor = ctx.Value!.DisplayName, Action = "import.validate",
                ResourceId = validationId.ToString(), Scope = Scopes.Import, Result = "ok",
                CorrelationId = Guid.NewGuid().ToString("N"), EventAt = _clock2.UtcNow,
            }, wct).ConfigureAwait(false);
            return Result.Ok();
        }, ct).ConfigureAwait(false);
        if (!saveResult.IsSuccess) return Result.Fail<ValidationResultDto>(saveResult.Error!.Code, saveResult.Error.SafeMessage);

        // diff counts computed at commit time against live DB; here we report stage counts.
        return Result.Ok(new ValidationResultDto(
            validationId, hash, parse.Rows.Count, staged.Count, 0, 0, errors));
    }

    private static string? ValidateRow(string mapping, Dictionary<string, string> row, int lineNo)
    {
        string? Need(string key) => row.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;
        if (Need("source_id") is null) return $"L{lineNo}: source_id が必須です。";
        switch (mapping)
        {
            case "buildings":
                if (Need("name") is null) return $"L{lineNo}: name が必須です。";
                var hasLon = Need("lon") is not null;
                var hasLat = Need("lat") is not null;
                if (hasLon != hasLat) return $"L{lineNo}: lon/lat は両方必要です。";
                if (hasLon)
                {
                    if (!double.TryParse(row["lon"], NumberStyles.Float, CultureInfo.InvariantCulture, out var lon)
                        || !double.TryParse(row["lat"], NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)
                        || !GeoPoint.TryCreate(lon, lat, out _))
                        return $"L{lineNo}: lon/lat が範囲外です。";
                }
                break;
            case "projects":
                if (Need("code") is null || Need("name") is null || Need("branch_id") is null || Need("status") is null)
                    return $"L{lineNo}: code/name/branch_id/status が必須です。";
                break;
            case "sales_records":
                if (Need("project_source_id") is null || Need("accounting_date") is null || Need("amount_yen") is null)
                    return $"L{lineNo}: project_source_id/accounting_date/amount_yen が必須です。";
                if (!DateOnly.TryParseExact(row["accounting_date"], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                    return $"L{lineNo}: accounting_date は yyyy-MM-dd です。";
                if (!long.TryParse(row["amount_yen"], NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                    return $"L{lineNo}: amount_yen は整数円です。";
                break;
        }
        return null;
    }

    public async Task<Result<ImportJobDto>> CommitAsync(Guid validationId, string fileHash, string idempotencyKey, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<ImportJobDto>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.Import) is { } err) return Result.Fail<ImportJobDto>(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (validationId == Guid.Empty || string.IsNullOrWhiteSpace(fileHash) || string.IsNullOrWhiteSpace(idempotencyKey))
            return Validation<ImportJobDto>("validationId/fileHash/idempotencyKey が必須です。");

        var validation = await _jobs.FindValidationAsync(validationId, ct).ConfigureAwait(false);
        if (validation is null) return Result.Fail<ImportJobDto>(ErrorCode.NotFound, "検証結果が見つかりません。");
        if (!string.Equals(validation.FileHash, fileHash, StringComparison.OrdinalIgnoreCase))
            return Result.Fail<ImportJobDto>(ErrorCode.Validation, "ファイルハッシュが一致しません。");

        // DB-T41: re-verify file hash to detect post-validation tampering.
        var envelope = JsonSerializer.Deserialize<StagedEnvelope>(validation.RowsJson);
        if (envelope is null) return Result.Fail<ImportJobDto>(ErrorCode.DbCorrupt, "検証データが壊れています。", retryable: false);
        if (File.Exists(envelope.FilePath))
        {
            var currentHash = await ComputeHashAsync(envelope.FilePath, ct).ConfigureAwait(false);
            if (!string.Equals(currentHash, fileHash, StringComparison.OrdinalIgnoreCase))
                return Result.Fail<ImportJobDto>(ErrorCode.Validation, "検証後にファイルが変更されました。");
        }

        var existing = await _jobs.FindJobByIdempotencyKeyAsync(idempotencyKey, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            if (string.Equals(existing.FileHash, fileHash, StringComparison.OrdinalIgnoreCase))
                return Result.Ok(new ImportJobDto(existing.JobId, existing.Status, existing.Applied, existing.Quarantined));
            return Result.Fail<ImportJobDto>(ErrorCode.Conflict, "同じ idempotencyKey で異なる内容が投入されました。");
        }

        var jobId = Guid.NewGuid();
        var apply = await _writes.EnqueueAsync(async (w, wct) =>
        {
            var job = new ImportJobRow(jobId, validationId, "running", 0, 0, idempotencyKey, fileHash);
            await _commands.RecordJobAsync(w, job, wct).ConfigureAwait(false);
            var applied = 0;
            var quarantined = 0;
            try
            {
                foreach (var row in envelope.Rows)
                {
                    var upsert = ToUpsert(envelope.Mapping, row);
                    if (upsert is null) { quarantined++; continue; }
                    await _commands.UpsertAsync(w, upsert, wct).ConfigureAwait(false);
                    applied++;
                }
                await _commands.UpdateJobStatusAsync(w, jobId, "completed", applied, quarantined, wct).ConfigureAwait(false);
                await _commands.InsertAuditAsync(w, new AuditEvent
                {
                    Id = Guid.NewGuid(), Actor = ctx.Value!.DisplayName, Action = "import.commit",
                    ResourceId = jobId.ToString(), Scope = Scopes.Import, Result = "ok",
                    CorrelationId = Guid.NewGuid().ToString("N"), EventAt = _clock2.UtcNow,
                }, wct).ConfigureAwait(false);
            }
            catch
            {
                // whole-transaction rollback: job row is also rolled back by design.
                throw;
            }
            return Result.Ok(new ImportJobDto(jobId, "completed", applied, quarantined));
        }, ct).ConfigureAwait(false);
        return apply;
    }

    private static UpsertRow? ToUpsert(string mapping, Dictionary<string, string> row)
    {
        var v = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        object? Parse(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
        switch (mapping)
        {
            case "buildings":
                v["id"] = Guid.NewGuid().ToString();
                v["name"] = row["name"];
                v["address_raw"] = Parse(row.GetValueOrDefault("address_raw"));
                v["address_normalized"] = Parse(row.GetValueOrDefault("address_raw"));
                if (row.TryGetValue("lon", out var lonS) && double.TryParse(lonS, NumberStyles.Float, CultureInfo.InvariantCulture, out var lon)
                    && row.TryGetValue("lat", out var latS) && double.TryParse(latS, NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)
                    && GeoPoint.TryCreate(lon, lat, out var pt))
                {
                    v["lon"] = pt.Lon; v["lat"] = pt.Lat;
                }
                return new UpsertRow("buildings", v, "csv", row["source_id"], DateTimeOffset.UtcNow);
            case "projects":
                v["id"] = Guid.NewGuid().ToString();
                v["code"] = row["code"]; v["name"] = row["name"];
                v["branch_id"] = row["branch_id"]; v["status"] = row["status"];
                v["assignee"] = Parse(row.GetValueOrDefault("assignee"));
                return new UpsertRow("projects", v, "csv", row["source_id"], DateTimeOffset.UtcNow);
            case "sales_records":
                v["id"] = Guid.NewGuid().ToString();
                v["project_source_id"] = row["project_source_id"];
                v["accounting_date"] = row["accounting_date"];
                v["amount_yen"] = long.Parse(row["amount_yen"], CultureInfo.InvariantCulture);
                v["cost_yen"] = row.TryGetValue("cost_yen", out var cs) && long.TryParse(cs, NumberStyles.Integer, CultureInfo.InvariantCulture, out var c) ? c : null;
                return new UpsertRow("sales_records", v, "csv", row["source_id"], DateTimeOffset.UtcNow);
            default:
                return null;
        }
    }

    private static async Task<string> ComputeHashAsync(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }
}

/// <summary>CSV/GeoJSON の出力（O25/O26）.</summary>
public sealed class ExportService : ServiceBase, IExportService
{
    private readonly IBuildingRepository _buildings;
    private readonly IWriteQueue _writes;
    private readonly IWriteCommands _commands;
    private readonly IGeoJsonWriter _geojson;

    public ExportService(ICurrentUserAccessor users, IClock clock,
        IBuildingRepository buildings, IWriteQueue writes, IWriteCommands commands, IGeoJsonWriter geojson)
        : base(users, clock)
    {
        _buildings = buildings;
        _writes = writes;
        _commands = commands;
        _geojson = geojson;
    }

    public async Task<Result<Guid>> CreateAsync(string format, string? filters, DateTimeOffset asOf, string destinationPath, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<Guid>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.Export) is { } err) return Result.Fail<Guid>(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (format is not ("csv" or "geojson")) return Validation<Guid>("format は csv/geojson です。");
        if (string.IsNullOrWhiteSpace(destinationPath)) return Validation<Guid>("destinationPath が空です。");
        var full = Path.GetFullPath(destinationPath);
        if (full.StartsWith(@"\\", StringComparison.Ordinal))
            return Validation<Guid>("共有パス（UNC）への出力はできません。");
        var dir = Path.GetDirectoryName(full);
        if (dir is null || !Directory.Exists(dir))
            return Result.Fail<Guid>(ErrorCode.NotFound, "出力先ディレクトリがありません。");

        var (items, _) = await _buildings.SearchAsync(null, BranchFilter(ctx.Value!), filters, null, 1000, ct).ConfigureAwait(false);

        var jobId = Guid.NewGuid();
        var temp = full + ".tmp-" + jobId.ToString("N");
        try
        {
            if (format == "csv")
            {
                await using var sw = new StreamWriter(temp, false, new UTF8Encoding(false));
                await sw.WriteLineAsync("id,name,address_raw,lon,lat,accuracy,source_system,source_id").ConfigureAwait(false);
                foreach (var b in items)
                {
                    var line = string.Join(',',
                        Csv(b.Id.ToString()), Csv(b.Name), Csv(b.AddressRaw),
                        b.Location?.Lon.ToString(CultureInfo.InvariantCulture) ?? "",
                        b.Location?.Lat.ToString(CultureInfo.InvariantCulture) ?? "",
                        Csv(b.Accuracy.ToString()), Csv(b.SourceSystem), Csv(b.SourceId));
                    await sw.WriteLineAsync(line).ConfigureAwait(false);
                }
            }
            else
            {
                var json = _geojson.WriteFeatures(items
                    .Where(b => b.Location is not null)
                    .Select(b => (new GeoPoint(b.Location!.Value.Lon, b.Location!.Value.Lat),
                        (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
                        {
                            ["id"] = b.Id.ToString(), ["name"] = b.Name,
                            ["address_raw"] = b.AddressRaw, ["source_id"] = b.SourceId,
                        })));
                await File.WriteAllTextAsync(temp, json, new UTF8Encoding(false), ct).ConfigureAwait(false);
            }
            File.Move(temp, full, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            throw;
        }

        var audit = await _writes.EnqueueAsync(async (w, wct) =>
        {
            await _commands.InsertAuditAsync(w, new AuditEvent
            {
                Id = Guid.NewGuid(), Actor = ctx.Value!.DisplayName, Action = "export." + format,
                ResourceId = jobId.ToString(), Scope = Scopes.Export, Result = "ok",
                CorrelationId = Guid.NewGuid().ToString("N"), EventAt = Clock.UtcNow,
            }, wct).ConfigureAwait(false);
            return Result.Ok();
        }, ct).ConfigureAwait(false);
        if (!audit.IsSuccess) return Result.Fail<Guid>(audit.Error!.Code, audit.Error.SafeMessage);
        return Result.Ok(jobId);
    }

    // CSV formula-injection guard: leading =,+,-,@ are escaped. Values are always quoted-safe.
    private static string Csv(string? value)
    {
        if (value is null) return "";
        var v = value;
        if (v.Length > 0 && (v[0] is '=' or '+' or '-' or '@')) v = "'" + v;
        if (v.Contains('"') || v.Contains(',') || v.Contains('\n') || v.Contains('\r'))
            v = "\"" + v.Replace("\"", "\"\"") + "\"";
        return v;
    }
}
