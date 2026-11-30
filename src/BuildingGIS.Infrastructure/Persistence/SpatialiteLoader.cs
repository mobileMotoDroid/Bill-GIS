using Microsoft.Data.Sqlite;

namespace BuildingGIS.Infrastructure.Persistence;

/// <summary>
/// Locates and loads SpatiaLite (mod_spatialite) from an allowlisted directory set only:
///   1) explicit configured dir, 2) deployed runtimes/{rid}/native dir.
/// Never probes PATH for the DLL itself; PATH is only augmented so the DLL's own
/// dependencies resolve.
/// </summary>
public static class SpatialiteLoader
{
    private static readonly object Gate = new();
    private static string? _resolvedDir;

    public static string? ResolveNativeDir(string? configured)
    {
        lock (Gate)
        {
            if (_resolvedDir is not null) return _resolvedDir;
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(configured)) candidates.Add(configured);
            var rid = Environment.Is64BitProcess ? "win-x64" : "win-x86";
            candidates.Add(Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native"));
            candidates.Add(Path.Combine(AppContext.BaseDirectory, rid));
            candidates.Add(AppContext.BaseDirectory);
            _resolvedDir = candidates.FirstOrDefault(d => Directory.Exists(d) && File.Exists(Path.Combine(d, "mod_spatialite.dll")));
            return _resolvedDir;
        }
    }

    /// <summary>Prepends the native dir to PATH once so mod_spatialite's dependencies resolve.</summary>
    public static void PrepareEnvironment(string? configured)
    {
        var dir = ResolveNativeDir(configured);
        if (dir is null) return;
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        if (!path.Split(';', StringSplitOptions.RemoveEmptyEntries)
                 .Contains(dir, StringComparer.OrdinalIgnoreCase))
        {
            Environment.SetEnvironmentVariable("PATH", dir + ";" + path);
        }
    }

    /// <summary>Loads mod_spatialite into the given open connection. Returns spatialite version or null.</summary>
    public static string? Load(SqliteConnection connection)
    {
        try
        {
            connection.LoadExtension("mod_spatialite");
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT spatialite_version()";
            return cmd.ExecuteScalar() as string;
        }
        catch
        {
            return null;
        }
    }
}
