using System.Runtime.CompilerServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using BuildingGIS.Application.Ports;
using BuildingGIS.Contracts;
using BuildingGIS.Domain.Common;
using BuildingGIS.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using NetTopologySuite;
using NetTopologySuite.Features;
using NetTopologySuite.Geometries;
using NetTopologySuite.IO;

namespace BuildingGIS.Infrastructure.Runtime;

public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

/// <summary>
/// Resolves the current Windows user (SID) against the local_users permission table.
/// Unknown users get an empty-SID snapshot → every scope check fails closed.
/// </summary>
public sealed class CurrentUserAccessor : ICurrentUserAccessor
{
    private readonly ILocalUserRepository _users;

    public CurrentUserAccessor(ILocalUserRepository users) => _users = users;

    public async Task<LocalUserContextSnapshot> GetAsync(CancellationToken ct)
    {
        var sid = OperatingSystem.IsWindows() ? WindowsIdentity.GetCurrent()?.User?.Value ?? "" : "";
        var name = OperatingSystem.IsWindows() ? WindowsIdentity.GetCurrent()?.Name ?? "" : "";
        if (sid.Length == 0)
            return new LocalUserContextSnapshot("", "", new HashSet<string>(), new HashSet<string>(), new HashSet<string>());
        var u = await _users.FindBySidAsync(sid, ct).ConfigureAwait(false);
        if (u is null)
            return new LocalUserContextSnapshot("", name, new HashSet<string>(), new HashSet<string>(), new HashSet<string>());
        return new LocalUserContextSnapshot(u.Sid, u.DisplayName,
            u.Roles.ToHashSet(), u.Scopes.ToHashSet(), u.BranchIds.ToHashSet());
    }
}

/// <summary>IIdentityService facade over the same Windows+local_users resolution.</summary>
public sealed class WindowsIdentityService : IIdentityService
{
    private readonly ICurrentUserAccessor _accessor;

    public WindowsIdentityService(ICurrentUserAccessor accessor) => _accessor = accessor;

    public async Task<Result<LocalUserContext>> GetContextAsync(CancellationToken ct = default)
    {
        var s = await _accessor.GetAsync(ct).ConfigureAwait(false);
        if (s.Sid.Length == 0) return Result.Ok(LocalUserContext.Denied);
        return Result.Ok(new LocalUserContext(s.Sid, s.DisplayName, s.Roles, s.UserScopes, s.BranchIds));
    }
}

/// <summary>Creates an admin row for the current Windows SID when local_users is empty (first-run bootstrap).</summary>
public static class BootstrapUsers
{
    public static async Task SeedIfEmptyAsync(SqliteConnectionFactory factory, CancellationToken ct)
    {
        var sid = OperatingSystem.IsWindows() ? WindowsIdentity.GetCurrent()?.User?.Value : null;
        var name = OperatingSystem.IsWindows() ? WindowsIdentity.GetCurrent()?.Name ?? "admin" : "admin";
        if (sid is null) return;
        var opened = await factory.OpenWriteAsync(ct).ConfigureAwait(false);
        if (!opened.IsSuccess) return;
        await using var conn = (SqliteConnection)opened.Value!.Connection;
        using var check = conn.CreateCommand();
        check.CommandText = "SELECT COUNT(*) FROM local_users";
        if (Convert.ToInt64(await check.ExecuteScalarAsync(ct).ConfigureAwait(false)) > 0) return;
        using var ins = conn.CreateCommand();
        ins.CommandText =
            "INSERT INTO local_users(sid,display_name,roles,user_scopes,branch_ids,created_at)" +
            " VALUES($s,$n,$r,$u,$b,$t)";
        ins.Parameters.AddWithValue("$s", sid);
        ins.Parameters.AddWithValue("$n", name);
        ins.Parameters.AddWithValue("$r", JsonSerializer.Serialize(new[] { "admin" }));
        ins.Parameters.AddWithValue("$u", JsonSerializer.Serialize(new[]
        {
            Scopes.Admin, Scopes.MapRead, Scopes.AmountRead, Scopes.GisEdit,
            Scopes.Import, Scopes.Export, Scopes.AuditRead,
        }));
        ins.Parameters.AddWithValue("$b", JsonSerializer.Serialize(Array.Empty<string>()));
        ins.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("O"));
        await ins.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}

/// <summary>RFC4180 CSV parser. UTF-8 (BOM-aware). Header row required.</summary>
public sealed class CsvParser : ICsvParser
{
    public async Task<CsvParseResult> ParseAsync(string path, CancellationToken ct)
    {
        try
        {
            await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var rows = new List<Dictionary<string, string>>();
            string[]? header = null;
            var inQuotes = false;
            var fields = new List<string>();
            var field = new StringBuilder();
            var firstLine = true;

            while (true)
            {
                var line = await sr.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                {
                    if (inQuotes) return new CsvParseResult(rows, "引用符が閉じられていません。");
                    fields.Add(field.ToString());
                    field.Clear();
                    EmitRow();
                    break;
                }
                for (var i = 0; i < line.Length; i++)
                {
                    var ch = line[i];
                    if (inQuotes)
                    {
                        if (ch == '"')
                        {
                            if (i + 1 < line.Length && line[i + 1] == '"') { field.Append('"'); i++; }
                            else inQuotes = false;
                        }
                        else field.Append(ch);
                    }
                    else if (ch == '"' && field.Length == 0) inQuotes = true;
                    else if (ch == ',') { fields.Add(field.ToString()); field.Clear(); }
                    else field.Append(ch);
                }
                if (inQuotes)
                {
                    field.Append('\n'); // newline inside a quoted field
                    continue;
                }
                fields.Add(field.ToString());
                field.Clear();
                EmitRow();
            }

            void EmitRow()
            {
                if (firstLine)
                {
                    firstLine = false;
                    header = fields.Select(h => h.Trim().TrimStart('﻿')).ToArray();
                    fields = new List<string>();
                    return;
                }
                if (header is null) return;
                if (fields.Count == 1 && string.IsNullOrEmpty(fields[0])) { fields = new List<string>(); field.Clear(); return; }
                var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < header.Length && i < fields.Count; i++)
                    d[header[i]] = fields[i];
                rows.Add(d);
                fields = new List<string>();
                field.Clear();
            }

            return new CsvParseResult(rows, header is null ? "ヘッダ行がありません。" : null);
        }
        catch (IOException ex)
        {
            return new CsvParseResult(Array.Empty<Dictionary<string, string>>(), "ファイルを読めません: " + ex.Message);
        }
    }
}

/// <summary>GeoJSON writer/reader via NTS.</summary>
public sealed class GeoJsonService : IGeoJsonWriter
{
    private static readonly NtsGeometryServices Nts = NtsGeometryServices.Instance;

    public string WriteFeatures(IEnumerable<(GeoPoint Point, IReadOnlyDictionary<string, object?> Properties)> features)
    {
        var fc = new FeatureCollection();
        foreach (var (pt, props) in features)
        {
            var geom = Nts.CreateGeometryFactory(4326).CreatePoint(new Coordinate(pt.Lon, pt.Lat));
            var f = new NetTopologySuite.Features.Feature(geom, new AttributesTable());
            foreach (var (k, v) in props) f.Attributes.Add(k, v);
            fc.Add(f);
        }
        return new GeoJsonWriter().Write(fc);
    }

    public GeoPoint? ReadPoint(string geoJson)
    {
        var geom = new GeoJsonReader().Read<NetTopologySuite.Geometries.Geometry>(geoJson);
        return geom is Point p ? new GeoPoint(p.X, p.Y) : null;
    }
}

/// <summary>Deterministic fictional geocoder (Q02 mock): hash → point inside Japan's extent.</summary>
public sealed class FixtureGeocodeAdapter : IGeocodeAdapter
{
    public Task<(GeoPoint, string, string, string)?> LookupAsync(string address, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(address))
            return Task.FromResult<(GeoPoint, string, string, string)?>(null);
        var h = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(address));
        var lon = 129.0 + (BitConverter.ToUInt32(h, 0) % 16000) / 1000.0;   // 129–145
        var lat = 31.0 + (BitConverter.ToUInt32(h, 4) % 15000) / 1000.0;   // 31–46
        return Task.FromResult<(GeoPoint, string, string, string)?>(
            (new GeoPoint(lon, lat), address.Trim(), "approximate", "fixture-geocoder"));
    }
}

/// <summary>Fictional upstream feed (Q01 mock). Reads {dir}/{sourceSystem}.jsonl fixture files. Never writes back.</summary>
public sealed class FixtureKikanAdapter : IKikanSourceAdapter
{
    private readonly string _dir;

    public FixtureKikanAdapter(string fixtureDirectory) => _dir = fixtureDirectory;

    public async IAsyncEnumerable<KikanRecord> ReadAllAsync(string sourceSystem,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var path = Path.Combine(_dir, sourceSystem + ".jsonl");
        if (!File.Exists(path)) yield break;
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var sr = new StreamReader(fs, Encoding.UTF8);
        while (await sr.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var e = doc.RootElement;
            var values = new Dictionary<string, string?>();
            if (e.TryGetProperty("values", out var vs))
                foreach (var p in vs.EnumerateObject())
                    values[p.Name] = p.Value.ValueKind == JsonValueKind.Null ? null : p.Value.ToString();
            var updated = e.TryGetProperty("updated_at", out var ua) && DateTimeOffset.TryParse(ua.GetString(), out var d)
                ? d : DateTimeOffset.UtcNow;
            yield return new KikanRecord(
                e.GetProperty("table").GetString()!,
                values,
                e.GetProperty("source_id").GetString()!,
                updated);
        }
    }
}

/// <summary>Maps fictional upstream records to upserts. Only allowlisted tables pass through.</summary>
public sealed class RecordMapper : IRecordMapper
{
    public UpsertRow? Map(KikanRecord record)
    {
        var v = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        string? S(string k) => record.Values.TryGetValue(k, out var s) && !string.IsNullOrWhiteSpace(s) ? s : null;

        switch (record.Table)
        {
            case "buildings":
                if (S("name") is not { } bname) return null;
                v["id"] = Guid.NewGuid().ToString();
                v["name"] = bname;
                v["address_raw"] = S("address_raw");
                v["address_normalized"] = S("address_normalized") ?? S("address_raw");
                if (S("lon") is { } ls && double.TryParse(ls, out var lon)
                    && S("lat") is { } la && double.TryParse(la, out var lat)
                    && GeoPoint.TryCreate(lon, lat, out _))
                {
                    v["lon"] = lon; v["lat"] = lat;
                }
                if (S("accuracy") is { } acc) v["accuracy"] = acc;
                break;
            case "projects":
                if (S("code") is not { } code || S("name") is not { } pname
                    || S("branch_id") is not { } br || S("status") is not { } st) return null;
                v["id"] = Guid.NewGuid().ToString();
                v["code"] = code; v["name"] = pname; v["branch_id"] = br; v["status"] = st;
                v["assignee"] = S("assignee");
                v["start_date"] = S("start_date"); v["end_date"] = S("end_date");
                v["customer_source_id"] = S("customer_source_id");
                break;
            case "parties":
                if (S("kind") is not { } kind || S("name") is not { } party) return null;
                v["id"] = Guid.NewGuid().ToString();
                v["kind"] = kind; v["name"] = party;
                v["branch_id"] = S("branch_id") ?? "";
                v["address_raw"] = S("address_raw");
                if (S("lon") is { } pl && double.TryParse(pl, out var plon)
                    && S("lat") is { } pa && double.TryParse(pa, out var plat)
                    && GeoPoint.TryCreate(plon, plat, out _))
                {
                    v["lon"] = plon; v["lat"] = plat;
                }
                break;
            case "facilities":
                if (S("kind") is not { } fkind || S("name") is not { } fname) return null;
                v["id"] = Guid.NewGuid().ToString();
                v["kind"] = fkind; v["name"] = fname;
                v["branch_id"] = S("branch_id");
                if (S("capacity") is { } cap && long.TryParse(cap, out var capv)) v["capacity"] = capv;
                if (S("lon") is { } fl && double.TryParse(fl, out var flon)
                    && S("lat") is { } fa && double.TryParse(fa, out var flat)
                    && GeoPoint.TryCreate(flon, flat, out _))
                {
                    v["lon"] = flon; v["lat"] = flat;
                }
                break;
            case "sales_records":
                if (S("project_source_id") is not { } psid
                    || S("accounting_date") is not { } ad || S("amount_yen") is not { } ay) return null;
                v["id"] = Guid.NewGuid().ToString();
                v["project_source_id"] = psid;
                v["accounting_date"] = ad;
                v["amount_yen"] = long.TryParse(ay, out var av) ? av : 0;
                v["cost_yen"] = S("cost_yen") is { } cy && long.TryParse(cy, out var cv) ? cv : null;
                break;
            default:
                return null;
        }
        return new UpsertRow(record.Table, v, "kikan", record.SourceId, record.UpdatedAt);
    }
}
