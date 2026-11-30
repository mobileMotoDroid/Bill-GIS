namespace BuildingGIS.Domain.Common;

/// <summary>WGS84 point. Stored as EPSG:4326 (longitude, latitude).</summary>
public readonly record struct GeoPoint
{
    public GeoPoint(double lon, double lat)
    {
        if (!double.IsFinite(lon) || !double.IsFinite(lat))
            throw new ArgumentOutOfRangeException(nameof(lon), "coordinate must be finite");
        if (lon < -180 || lon > 180)
            throw new ArgumentOutOfRangeException(nameof(lon), "longitude out of range");
        if (lat < -90 || lat > 90)
            throw new ArgumentOutOfRangeException(nameof(lat), "latitude out of range");
        // Japan-fixture sanity: a point like lon=35/lat=137 is rejected by the range check.
        Lon = lon;
        Lat = lat;
    }

    public double Lon { get; }
    public double Lat { get; }

    public static bool TryCreate(double lon, double lat, out GeoPoint point)
    {
        point = default;
        if (!double.IsFinite(lon) || !double.IsFinite(lat)) return false;
        if (lon is < -180 or > 180 || lat is < -90 or > 90) return false;
        point = new GeoPoint(lon, lat);
        return true;
    }
}
