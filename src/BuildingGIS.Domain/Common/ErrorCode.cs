namespace BuildingGIS.Domain.Common;

public enum ErrorCode
{
    Validation,
    Forbidden,
    NotFound,
    Conflict,
    Busy,
    DiskFull,
    DbCorrupt,
    ExternalUnavailable,
    Cancelled,
}
