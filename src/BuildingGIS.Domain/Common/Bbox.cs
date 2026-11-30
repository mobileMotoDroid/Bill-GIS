namespace BuildingGIS.Domain.Common;

/// <summary>EPSG:4326 bounding box (minLon, minLat, maxLon, maxLat).</summary>
public readonly record struct Bbox
{
    public Bbox(double minLon, double minLat, double maxLon, double maxLat)
    {
        if (!GeoPoint.TryCreate(minLon, minLat, out _) || !GeoPoint.TryCreate(maxLon, maxLat, out _))
            throw new ArgumentOutOfRangeException(nameof(minLon), "bbox corners out of range");
        if (minLon > maxLon || minLat > maxLat)
            throw new ArgumentOutOfRangeException(nameof(minLon), "min must be <= max");
        MinLon = minLon; MinLat = minLat; MaxLon = maxLon; MaxLat = maxLat;
    }

    public double MinLon { get; }
    public double MinLat { get; }
    public double MaxLon { get; }
    public double MaxLat { get; }

    public bool Contains(GeoPoint p) =>
        p.Lon >= MinLon && p.Lon <= MaxLon && p.Lat >= MinLat && p.Lat <= MaxLat;
}
