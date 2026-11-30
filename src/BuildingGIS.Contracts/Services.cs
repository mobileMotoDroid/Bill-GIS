using BuildingGIS.Domain.Common;

namespace BuildingGIS.Contracts;

public static class Scopes
{
    public const string MapRead = "map.read";
    public const string AmountRead = "amount.read";
    public const string GisEdit = "gis.edit";
    public const string Import = "data.import";
    public const string Export = "data.export";
    public const string AuditRead = "audit.read";
    public const string Admin = "admin";
}

/// <summary>Local user context resolved from Windows SID + local permission config.</summary>
public sealed record LocalUserContext(
    string Sid,
    string DisplayName,
    IReadOnlySet<string> Roles,
    IReadOnlySet<string> UserScopes,
    IReadOnlySet<string> BranchIds)
{
    public bool HasScope(string scope) => UserScopes.Contains(scope) || UserScopes.Contains(Scopes.Admin);
    public bool CanAccessBranch(string branchId) => Roles.Contains("admin") || BranchIds.Contains(branchId);
    public static readonly LocalUserContext Denied = new("", "", new HashSet<string>(), new HashSet<string>(), new HashSet<string>());
}

public sealed record PagedResult<T>(
    IReadOnlyList<T> Items,
    string? NextCursor,
    DateTimeOffset AsOf,
    int MissingLocationCount);

public sealed record MapItemDto(
    Guid Id,
    string Kind,
    string Label,
    string? SubLabel,
    GeoPoint? Location,
    string? Status,
    string BranchId,
    long? AmountYen,
    bool AmountsOmitted);

public sealed record ProjectSummaryDto(
    Guid Id,
    string Code,
    string Name,
    string Status,
    string BranchId,
    string? Assignee,
    GeoPoint? Location,
    int BuildingCount);

public sealed record BuildingDto(
    Guid Id,
    string Name,
    string? AddressRaw,
    string? AddressNormalized,
    GeoPoint? Location,
    string Accuracy,
    int? BuiltYear,
    int? Floors,
    string? UseType,
    string SourceSystem,
    string SourceId,
    long RowVersion,
    DateTimeOffset? VerifiedAt,
    IReadOnlyList<Guid> ProjectIds);

public sealed record EstimateDto(
    Guid Id,
    Guid ProjectId,
    int Revision,
    string Status,
    long? AmountYen,
    long? CostYen,
    DateTimeOffset? ApprovedAt,
    bool IsLatestApproved,
    bool AmountsOmitted);

public sealed record OrderDto(
    Guid Id,
    Guid ProjectId,
    string LineKey,
    string Status,
    long? AmountYen,
    DateOnly? DueDate,
    bool Cancelled,
    bool AmountsOmitted);

public sealed record InvoiceDto(
    Guid Id,
    Guid CustomerId,
    Guid? ProjectId,
    DateOnly IssuedOn,
    DateOnly DueOn,
    string Status,
    long? AmountYen,
    long? OutstandingYen,
    bool AmountsOmitted);

public sealed record SalesAggregateDto(
    string BucketKey,
    long TotalAmountYen,
    long TotalCostYen,
    long GrossProfitYen,
    double? GrossProfitRate,
    int DetailCount,
    int MissingLocationCount,
    bool AmountsOmitted);

public sealed record AggregationResultDto(
    IReadOnlyList<SalesAggregateDto> Buckets,
    long TotalYen,
    long? UnknownBucketTotalYen,
    DateTimeOffset AsOf);

public sealed record DrawingDto(
    Guid Id,
    Guid ProjectId,
    int Revision,
    string? FileRef,
    string ApprovalStatus,
    string? Checksum,
    bool IsLatest,
    Guid? LinkedBuildingId);

public sealed record SearchHitDto(Guid Id, string Kind, string Label, GeoPoint? Location);

public sealed record ValidationResultDto(
    Guid ValidationId,
    string FileHash,
    int TotalRows,
    int ValidRows,
    int NewRows,
    int UpdatedRows,
    IReadOnlyList<string> RowErrors);

public sealed record ImportJobDto(Guid JobId, string Status, int Applied, int Quarantined);

public sealed record JobStatusDto(Guid JobId, string Status, int? Progress, string? ResultMessage);

public sealed record SavedViewDto(Guid Id, string OwnerId, string FilterJson, long RowVersion, DateTimeOffset UpdatedAt);

public sealed record LayerDto(Guid Id, string Name, string Kind, bool Visible, double Opacity, string? Source, string? LicenseNote);

public sealed record SyncStatusDto(
    string SourceSystem,
    DateTimeOffset? LastSuccessAt,
    string? LastStatus,
    long AppliedCount,
    string? ErrorCode);

public sealed record DiagnosticsDto(
    string DbPath,
    long DbFileBytes,
    string SchemaVersion,
    string SqliteVersion,
    string? SpatialiteVersion,
    bool SpatialiteLoaded,
    string JournalMode,
    bool ForeignKeys,
    bool WriteEnabled,
    IReadOnlyList<string> Messages);

public sealed record EditHistoryDto(Guid Id, string ResourceType, string ResourceId, string Actor, string Action, string? DetailJson, DateTimeOffset EventAt);

public sealed record AuditEventDto(Guid Id, string Actor, string Action, string? ResourceId, string? Scope, string Result, string CorrelationId, DateTimeOffset EventAt);

public sealed record GeocodeResultDto(GeoPoint Location, string NormalizedAddress, string Accuracy, string Source);
