namespace BuildingGIS.Domain.Common;

public enum AccuracyLevel
{
    Unknown = 0,
    Approximate = 1,
    Verified = 2,
}

public enum SpatialRelation
{
    Intersects = 0,
    Covers = 1,
    Within = 2,
}
