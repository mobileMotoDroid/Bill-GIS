namespace BuildingGIS.Infrastructure.Persistence;

/// <summary>Options for the local SQLite/SpatiaLite database.</summary>
public sealed class SqliteOptions
{
    /// <summary>Absolute path to the SQLite file. Required.</summary>
    public string DbPath { get; set; } = "";

    /// <summary>Directory containing mod_spatialite native binaries. When null, probe deployed runtimes dir.</summary>
    public string? SpatialiteNativeDir { get; set; }

    /// <summary>busy_timeout in milliseconds (default 5000).</summary>
    public int BusyTimeoutMs { get; set; } = 5000;

    /// <summary>Max queued write jobs (bounded). Default 128.</summary>
    public int WriteQueueCapacity { get; set; } = 128;
}
