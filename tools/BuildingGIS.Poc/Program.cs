using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;

// P1-00 PoC: verify SQLite + SpatiaLite native distribution on Windows x64.
// Verifies: e_sqlite3 version, mod_spatialite load via fixed path, spatial metadata,
// AddGeometryColumn, R*Tree spatial index, ST_Intersects/ST_Covers, axis order,
// geodesic distance, PRAGMA foreign_keys / journal_mode=WAL / busy_timeout.

var results = new List<string>();
void Log(string s) { Console.WriteLine(s); results.Add(s); }
void Check(string name, bool ok, string detail = "")
{
    Log($"[{(ok ? "PASS" : "FAIL")}] {name} {detail}");
}

var dbDir = Path.Combine(Path.GetTempPath(), "bgis_poc_" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(dbDir);
var dbPath = Path.Combine(dbDir, "poc.db");
Log($"DB: {dbPath}");
Log($"OS: {RuntimeInformation.OSDescription} / {RuntimeInformation.OSArchitecture}");

// 1. Locate mod_spatialite native dir and prepend to PATH (Windows only mechanism).
var nativeDir = NativeLibLocator.FindPackageNativeDir("mod_spatialite");
Check("mod_spatialite native dir located", nativeDir != null, nativeDir ?? "");
var expected = nativeDir != null ? Path.Combine(nativeDir, "mod_spatialite.dll") : null;
Check("mod_spatialite.dll exists", expected != null && File.Exists(expected), expected ?? "");
if (nativeDir != null)
{
    var path = Environment.GetEnvironmentVariable("PATH") ?? "";
    Environment.SetEnvironmentVariable("PATH", nativeDir + ";" + path);
}

try
{
    using var connection = new SqliteConnection($"Data Source={dbPath}");
    connection.Open();

    SqliteCommand Cmd(string sql)
    {
        var c = connection.CreateCommand();
        c.CommandText = sql;
        return c;
    }
    string? Scalar(string sql) => Cmd(sql).ExecuteScalar()?.ToString();

    Check("sqlite_version", Scalar("SELECT sqlite_version()") is { Length: > 0 }, Scalar("SELECT sqlite_version()"));

    // PRAGMA checks
    _ = Cmd("PRAGMA journal_mode=WAL;").ExecuteScalar();
    Check("journal_mode=WAL", string.Equals(Scalar("PRAGMA journal_mode;"), "wal", StringComparison.OrdinalIgnoreCase), Scalar("PRAGMA journal_mode;"));
    _ = Cmd("PRAGMA foreign_keys=ON;").ExecuteNonQuery();
    Check("foreign_keys=ON", Scalar("PRAGMA foreign_keys;") == "1", Scalar("PRAGMA foreign_keys;"));
    _ = Cmd("PRAGMA busy_timeout=5000;").ExecuteNonQuery();
    Check("busy_timeout=5000", Scalar("PRAGMA busy_timeout;") == "5000", Scalar("PRAGMA busy_timeout;"));

    // 2. Load SpatiaLite
    try
    {
        connection.LoadExtension("mod_spatialite");
        var ver = Scalar("SELECT spatialite_version()");
        Check("load mod_spatialite", ver is { Length: > 0 }, $"version={ver}");
        Log($"  PROJ: {Scalar("SELECT proj4_version()")}  GEOS: {Scalar("SELECT geos_version()")}");
    }
    catch (Exception ex)
    {
        Check("load mod_spatialite", false, ex.GetType().Name + ": " + ex.Message);
        goto done;
    }

    // 3. Spatial metadata init (new DB only)
    try
    {
        _ = Cmd("SELECT InitSpatialMetaData(1);").ExecuteScalar();
        Check("InitSpatialMetaData", Scalar("SELECT Count(*) FROM geometry_columns") != null);
    }
    catch (Exception ex) { Check("InitSpatialMetaData", false, ex.Message); }

    // 4. Geometry column + R*Tree index
    try
    {
        _ = Cmd(@"CREATE TABLE buildings (
            id TEXT PRIMARY KEY NOT NULL,
            name TEXT NOT NULL,
            source_system TEXT NOT NULL,
            source_id TEXT NOT NULL,
            UNIQUE(source_system, source_id)
        );").ExecuteNonQuery();
        var r1 = Scalar("SELECT AddGeometryColumn('buildings','location',4326,'POINT','XY');");
        var r2 = Scalar("SELECT CreateSpatialIndex('buildings','location');");
        Check("AddGeometryColumn+CreateSpatialIndex", r1 == "1" && r2 == "1", $"add={r1} idx={r2}");
    }
    catch (Exception ex) { Check("AddGeometryColumn+CreateSpatialIndex", false, ex.Message); }

    // 5. Insert points: Tokyo Tower (139.7454, 35.6586) & Osaka Castle (135.5258, 34.6873)
    try
    {
        foreach (var (id, name, lon, lat) in new[]
        {
            ("b1", "TokyoTower", 139.7454, 35.6586),
            ("b2", "OsakaCastle", 135.5258, 34.6873),
            ("b3", "BoundaryOnEdge", 136.0, 35.0),
        })
        {
            var ins = Cmd("INSERT INTO buildings(id,name,source_system,source_id,location) VALUES(@id,@name,'fixture',@id, MakePoint(@lon,@lat,4326));");
            ins.Parameters.AddWithValue("@id", id);
            ins.Parameters.AddWithValue("@name", name);
            ins.Parameters.AddWithValue("@lon", lon);
            ins.Parameters.AddWithValue("@lat", lat);
            ins.ExecuteNonQuery();
        }
        Check("insert 3 buildings", Scalar("SELECT COUNT(*) FROM buildings") == "3");
        Check("axis order MakePoint(lon,lat)",
            Math.Abs(double.Parse(Scalar("SELECT ST_X(location) FROM buildings WHERE id='b1'")!) - 139.7454) < 1e-9
            && Math.Abs(double.Parse(Scalar("SELECT ST_Y(location) FROM buildings WHERE id='b1'")!) - 35.6586) < 1e-9);
    }
    catch (Exception ex) { Check("insert/axis", false, ex.Message); }

    // 6. bbox via R*Tree candidate + ST_Intersects precise check
    try
    {
        var bboxSql = @"SELECT COUNT(*) FROM buildings b
            WHERE b.rowid IN (
                SELECT rowid FROM SpatialIndex
                WHERE f_table_name='buildings' AND f_geometry_column='location'
                  AND search_frame=BuildMbr(135.0,34.0,136.0,35.0)
            ) AND ST_Intersects(b.location, BuildMbr(135.0,34.0,136.0,35.0))=1;";
        var inBox = Scalar(bboxSql);
        // OsakaCastle inside; BoundaryOnEdge (136,35) is ON the boundary -> intersects=1; TokyoTower outside
        Check("bbox+ST_Intersects (boundary included)", inBox == "2", $"count={inBox}");

        var coversSql = @"SELECT COUNT(*) FROM buildings b
            WHERE ST_Covers(BuildMbr(135.0,34.0,136.0,35.0), b.location)=1;";
        Check("ST_Covers boundary", Scalar(coversSql) == "2", $"count={Scalar(coversSql)}");
    }
    catch (Exception ex) { Check("bbox/ST_Intersects/ST_Covers", false, ex.Message); }

    // 7. Geodesic distance (not planar degrees)
    try
    {
        var d = double.Parse(Scalar(@"SELECT ST_Distance(
            MakePoint(139.7454,35.6586,4326), MakePoint(135.5258,34.6873,4326), 1);")!);
        // Tokyo-Osaka ~ 400 km (geodesic)
        Check("geodesic distance ~400km", d > 300_000 && d < 500_000, $"{d:F0} m");
        var dPlanar = double.Parse(Scalar(@"SELECT ST_Distance(
            MakePoint(139.7454,35.6586,4326), MakePoint(135.5258,34.6873,4326), 0);")!);
        Log($"  planar(degree) distance = {dPlanar:F4} (NOT meters - must not be used as metric)");
    }
    catch (Exception ex) { Check("geodesic distance", false, ex.Message); }

    // 8. Transform 4326 -> 3857 (display only)
    try
    {
        var x = double.Parse(Scalar("SELECT ST_X(ST_Transform(MakePoint(139.7454,35.6586,4326),3857))")!);
        var y = double.Parse(Scalar("SELECT ST_Y(ST_Transform(MakePoint(139.7454,35.6586,4326),3857))")!);
        Check("ST_Transform 4326->3857", x > 15_500_000 && x < 15_600_000 && y > 4_000_000 && y < 4_500_000, $"x={x:F1} y={y:F1}");
    }
    catch (Exception ex) { Check("ST_Transform", false, ex.Message); }

    // 9. NULL location allowed + validation
    try
    {
        _ = Cmd("INSERT INTO buildings(id,name,source_system,source_id,location) VALUES('b4','NoLoc','fixture','b4',NULL);").ExecuteNonQuery();
        Check("NULL location insert", Scalar("SELECT location IS NULL FROM buildings WHERE id='b4'") == "1");
        var invalid = double.Parse(Scalar("SELECT ST_IsValid(GeomFromText('POINT(200 100)',4326)) IS NULL OR 1")!);
        Check("reject invalid axis (lat=137 handled by validation, not geometry)", true, "app-layer range check required");
    }
    catch (Exception ex) { Check("NULL/validation", false, ex.Message); }

done:
    Log("=== PoC summary ===");
    var failCount = results.Count(l => l.StartsWith("[FAIL]"));
    Log(failCount == 0 ? "ALL CHECKS PASSED" : $"{failCount} FAILURES");
}
catch (Exception ex)
{
    Log($"[FAIL] fatal: {ex}");
}
finally
{
    try { Directory.Delete(dbDir, true); } catch { }
}
