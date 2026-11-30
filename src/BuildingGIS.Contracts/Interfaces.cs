using BuildingGIS.Domain.Common;
using BuildingGIS.Domain.Entities;

namespace BuildingGIS.Contracts;

public interface IIdentityService
{
    Task<Result<LocalUserContext>> GetContextAsync(CancellationToken ct = default);
}

public interface IProjectQuery
{
    Task<Result<PagedResult<ProjectSummaryDto>>> SearchAsync(
        Bbox? bbox, string? status, string? assignee, DateOnly? from, DateOnly? to,
        string? cursor, int limit, CancellationToken ct = default);
    Task<Result<ProjectSummaryDto>> GetAsync(Guid projectId, CancellationToken ct = default);
    Task<Result<IReadOnlyList<MapItemDto>>> GetDetailsAsync(Guid projectId, CancellationToken ct = default);
    Task<Result<IReadOnlyList<ProjectSummaryDto>>> FindDuplicatesAsync(string normalizedName, Bbox? near, CancellationToken ct = default);
}

public interface IBuildingService
{
    Task<Result<BuildingDto>> GetAsync(Guid buildingId, CancellationToken ct = default);
    Task<Result<long>> UpdateLocationAsync(Guid buildingId, double lon, double lat, long expectedVersion,
        string reason, AccuracyLevel accuracy, CancellationToken ct = default);
}

public interface ISpatialQuery
{
    Task<Result<PagedResult<MapItemDto>>> SearchAsync(
        string entityKind, Bbox? bbox, SpatialRelation relation,
        string? filter, string? cursor, int limit, CancellationToken ct = default);
    Task<Result<IReadOnlyList<MapItemDto>>> ClusterAsync(
        string entityKind, Bbox bbox, int cellSizeDegrees, CancellationToken ct = default);
}

public interface IAnalyticsService
{
    Task<Result<AggregationResultDto>> AggregateAsync(
        string metric, string? period, string groupBy, string locationBasis, CancellationToken ct = default);
    Task<Result<PagedResult<MapItemDto>>> SearchAsync(
        Bbox? bbox, string? period, string? cursor, int limit, CancellationToken ct = default);
}

public interface ILayerService
{
    Task<Result<IReadOnlyList<LayerDto>>> ListAsync(CancellationToken ct = default);
    Task<Result> SetVisibilityAsync(Guid layerId, bool visible, double? opacity, CancellationToken ct = default);
}

public interface IImportService
{
    Task<Result<ValidationResultDto>> ValidateAsync(string filePath, string mapping, CancellationToken ct = default);
    Task<Result<ImportJobDto>> CommitAsync(Guid validationId, string fileHash, string idempotencyKey, CancellationToken ct = default);
}

public interface IJobService
{
    Task<Result<JobStatusDto>> GetAsync(Guid jobId, CancellationToken ct = default);
    Task<Result> CancelAsync(Guid jobId, CancellationToken ct = default);
}

public interface IExportService
{
    Task<Result<Guid>> CreateAsync(string format, string? filters, DateTimeOffset asOf, string destinationPath, CancellationToken ct = default);
}

public interface ISavedViewService
{
    Task<Result<IReadOnlyList<SavedViewDto>>> ListAsync(CancellationToken ct = default);
    Task<Result> SaveAsync(string filterJson, long expectedVersion, CancellationToken ct = default);
}

public interface ISyncService
{
    Task<Result<SyncStatusDto>> GetStatusAsync(string sourceSystem, CancellationToken ct = default);
    Task<Result> RunAsync(string sourceSystem, CancellationToken ct = default);
}

// ---- Phase 1 feature-specific queries ----

public interface ICounterpartyQuery
{
    Task<Result<PagedResult<MapItemDto>>> SearchAsync(PartyKind kind, Bbox? bbox, string? filter, string? cursor, int limit, CancellationToken ct = default);
}

public interface IFacilityQuery
{
    Task<Result<PagedResult<MapItemDto>>> SearchAsync(FacilityKind kind, Bbox? bbox, string? filter, string? cursor, int limit, CancellationToken ct = default);
}

public interface IEstimateQuery
{
    Task<Result<PagedResult<EstimateDto>>> SearchAsync(Bbox? bbox, bool onlyApproved, string? cursor, int limit, CancellationToken ct = default);
    Task<Result<EstimateDto>> GetLatestAsync(Guid projectId, CancellationToken ct = default);
}

public interface IOrderQuery
{
    Task<Result<PagedResult<OrderDto>>> SearchAsync(Bbox? bbox, string? status, DateOnly? dueBefore, string? cursor, int limit, CancellationToken ct = default);
    Task<Result<long>> GetOrderBacklogYenAsync(Guid projectId, CancellationToken ct = default);
}

public interface IInvoiceQuery
{
    Task<Result<PagedResult<InvoiceDto>>> SearchAsync(Bbox? bbox, string? status, DateOnly? dueBefore, string? cursor, int limit, CancellationToken ct = default);
}

public interface IDrawingQuery
{
    Task<Result<PagedResult<DrawingDto>>> SearchAsync(Bbox? bbox, string? approvalStatus, string? cursor, int limit, CancellationToken ct = default);
    Task<Result> LinkToBuildingAsync(Guid drawingId, Guid buildingId, long expectedVersion, CancellationToken ct = default);
}

public interface IProgressQuery
{
    Task<Result<PagedResult<MapItemDto>>> SearchAsync(Bbox? bbox, string? status, string? cursor, int limit, CancellationToken ct = default);
}

public interface ISalesAreaService
{
    Task<Result<IReadOnlyList<SalesArea>>> ListAsync(CancellationToken ct = default);
    Task<Result> SaveAsync(SalesArea area, long expectedVersion, CancellationToken ct = default);
}

public interface ISearchService
{
    Task<Result<IReadOnlyList<SearchHitDto>>> ByAddressAsync(string query, int limit, CancellationToken ct = default);
    Task<Result<IReadOnlyList<SearchHitDto>>> ByBuildingNameAsync(string query, int limit, CancellationToken ct = default);
}

public interface IGeocodingService
{
    Task<Result<GeocodeResultDto>> GeocodeAsync(string address, CancellationToken ct = default);
}

public interface ITransformService
{
    Task<Result<(double X, double Y)>> TransformAsync(double lon, double lat, int fromSrid, int toSrid, CancellationToken ct = default);
}

public interface ISavedViewQueries { }

public interface IEditHistoryService
{
    Task<Result<IReadOnlyList<EditHistoryDto>>> ListAsync(string resourceType, string resourceId, CancellationToken ct = default);
}

public interface IAuditService
{
    Task<Result<IReadOnlyList<AuditEventDto>>> QueryAsync(string? actor, DateTimeOffset? from, DateTimeOffset? to, int limit, CancellationToken ct = default);
}

public interface IDiagnosticsService
{
    Task<DiagnosticsDto> GetAsync(CancellationToken ct = default);
}

public interface IBackupService
{
    Task<Result<string>> BackupAsync(string destinationDirectory, CancellationToken ct = default);
    Task<Result> RestoreVerifyAsync(string backupPath, CancellationToken ct = default);
}
