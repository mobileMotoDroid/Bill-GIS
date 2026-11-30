using BuildingGIS.Domain.Common;
using BuildingGIS.Domain.Entities;

namespace BuildingGIS.Application.Ports;

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public interface ICurrentUserAccessor
{
    Task<LocalUserContextSnapshot> GetAsync(CancellationToken ct);
}

public sealed record LocalUserContextSnapshot(
    string Sid,
    string DisplayName,
    IReadOnlySet<string> Roles,
    IReadOnlySet<string> UserScopes,
    IReadOnlySet<string> BranchIds);

/// <summary>Single bounded write queue. All mutations flow through here.</summary>
public interface IWriteQueue
{
    Task<Result<T>> EnqueueAsync<T>(Func<IWriteContext, CancellationToken, Task<Result<T>>> work, CancellationToken ct = default);
    Task<Result> EnqueueAsync(Func<IWriteContext, CancellationToken, Task<Result>> work, CancellationToken ct = default);
}

/// <summary>Connection + transaction passed to write jobs. Implementations wrap SqliteConnection.</summary>
public interface IWriteContext
{
    System.Data.Common.DbConnection Connection { get; }
    System.Data.Common.DbTransaction Transaction { get; }
}

public interface IBuildingRepository
{
    Task<Building?> FindByIdAsync(Guid id, CancellationToken ct);
    Task<Building?> FindBySourceAsync(string sourceSystem, string sourceId, CancellationToken ct);
    Task<(IReadOnlyList<Building> Items, string? NextCursor)> SearchAsync(
        Bbox? bbox, IReadOnlySet<string>? branchIds, string? nameLike, string? cursor, int limit, CancellationToken ct);
    Task<int> CountMissingLocationAsync(Bbox? bbox, IReadOnlySet<string>? branchIds, CancellationToken ct);
}

public interface IProjectRepository
{
    Task<Project?> FindByIdAsync(Guid id, CancellationToken ct);
    Task<(IReadOnlyList<Project> Items, string? NextCursor, int MissingLocationCount)> SearchAsync(
        Bbox? bbox, string? status, string? assignee, DateOnly? from, DateOnly? to,
        IReadOnlySet<string>? branchIds, string? cursor, int limit, CancellationToken ct);
    Task<IReadOnlyList<Guid>> GetBuildingIdsAsync(Guid projectId, CancellationToken ct);
    Task<IReadOnlyList<Guid>> FindProjectIdsByBuildingAsync(Guid buildingId, CancellationToken ct);
    Task<IReadOnlyList<Project>> FindByNameLikeAsync(string normalizedName, IReadOnlySet<string>? branchIds, int limit, CancellationToken ct);
}

public interface IPartyRepository
{
    Task<(IReadOnlyList<Party> Items, string? NextCursor)> SearchAsync(
        PartyKind kind, Bbox? bbox, IReadOnlySet<string>? branchIds, string? filter, string? cursor, int limit, CancellationToken ct);
}

public interface IFacilityRepository
{
    Task<(IReadOnlyList<Facility> Items, string? NextCursor)> SearchAsync(
        FacilityKind kind, Bbox? bbox, IReadOnlySet<string>? branchIds, string? filter, string? cursor, int limit, CancellationToken ct);
}

public interface IEstimateRepository
{
    Task<(IReadOnlyList<Estimate> Items, string? NextCursor)> SearchAsync(
        Bbox? bbox, bool onlyApproved, IReadOnlySet<string>? branchIds, string? cursor, int limit, CancellationToken ct);
    Task<Estimate?> FindLatestApprovedAsync(Guid projectId, CancellationToken ct);
    Task<int> FindMaxRevisionAsync(Guid projectId, CancellationToken ct);
}

public interface IOrderRepository
{
    Task<(IReadOnlyList<SalesOrder> Items, string? NextCursor)> SearchAsync(
        Bbox? bbox, string? status, DateOnly? dueBefore, IReadOnlySet<string>? branchIds, string? cursor, int limit, CancellationToken ct);
    Task<long> SumBacklogYenAsync(Guid projectId, CancellationToken ct);
}

public interface IInvoiceRepository
{
    Task<(IReadOnlyList<(Invoice Invoice, long OutstandingYen)> Items, string? NextCursor)> SearchAsync(
        Bbox? bbox, string? status, DateOnly? dueBefore, IReadOnlySet<string>? branchIds, string? cursor, int limit, CancellationToken ct);
}

public interface ISalesRecordRepository
{
    Task<(IReadOnlyList<SalesRecord> Items, string? NextCursor)> SearchAsync(
        Bbox? bbox, IReadOnlySet<string>? branchIds, DateOnly? from, DateOnly? to, string? cursor, int limit, CancellationToken ct);
    Task<IReadOnlyList<(string BucketKey, long AmountYen, long CostYen, int Count)>> AggregateAsync(
        string groupBy, IReadOnlySet<string>? branchIds, CancellationToken ct);
    Task<(long AmountYen, long CostYen, int Count, int MissingLocation)> AggregateUnknownLocationAsync(
        string locationBasis, IReadOnlySet<string>? branchIds, CancellationToken ct);
}

public interface IDrawingRepository
{
    Task<(IReadOnlyList<Drawing> Items, string? NextCursor)> SearchAsync(
        Bbox? bbox, string? approvalStatus, IReadOnlySet<string>? branchIds, string? cursor, int limit, CancellationToken ct);
    Task<int> FindMaxRevisionAsync(Guid projectId, CancellationToken ct);
    Task<Guid?> FindLinkedBuildingAsync(Guid drawingId, CancellationToken ct);
    Task<Drawing?> FindByIdAsync(Guid id, CancellationToken ct);
}

public interface IProgressRepository
{
    Task<(IReadOnlyList<ConstructionProgress> Items, string? NextCursor)> SearchAsync(
        Bbox? bbox, string? status, IReadOnlySet<string>? branchIds, string? cursor, int limit, CancellationToken ct);
}

public interface ISalesAreaRepository
{
    Task<IReadOnlyList<SalesArea>> ListAsync(CancellationToken ct);
}

public interface ISavedViewRepository
{
    Task<IReadOnlyList<SavedView>> ListByOwnerAsync(string ownerId, CancellationToken ct);
}

public interface IEditHistoryRepository
{
    Task<IReadOnlyList<EditHistoryEntry>> ListAsync(string resourceType, string resourceId, int limit, CancellationToken ct);
}

public interface IAuditRepository
{
    Task<IReadOnlyList<AuditEvent>> QueryAsync(string? actor, DateTimeOffset? from, DateTimeOffset? to, int limit, CancellationToken ct);
}

public interface ILocalUserRepository
{
    Task<LocalUser?> FindBySidAsync(string sid, CancellationToken ct);
}

public interface ISyncRepository
{
    Task<SyncStatusRow?> GetStatusAsync(string sourceSystem, CancellationToken ct);
}

public sealed record SyncStatusRow(string SourceSystem, DateTimeOffset? LastSuccessAt, string? LastStatus, long AppliedCount, string? ErrorCode);

public interface ILayerRepository
{
    Task<IReadOnlyList<LayerRow>> ListAsync(CancellationToken ct);
}

public sealed record LayerRow(Guid Id, string Name, string Kind, bool Visible, double Opacity, string? Source, string? LicenseNote);

public interface ICsvParser
{
    Task<CsvParseResult> ParseAsync(string path, CancellationToken ct);
}

public sealed record CsvParseResult(IReadOnlyList<Dictionary<string, string>> Rows, string? Error);

public interface IGeoJsonWriter
{
    string WriteFeatures(IEnumerable<(GeoPoint Point, IReadOnlyDictionary<string, object?> Properties)> features);
    GeoPoint? ReadPoint(string geoJson);
}

public interface IKikanSourceAdapter
{
    /// <summary>Read-only fictional upstream feed. Never writes back.</summary>
    IAsyncEnumerable<KikanRecord> ReadAllAsync(string sourceSystem, CancellationToken ct);
}

public sealed record KikanRecord(string Table, IReadOnlyDictionary<string, string?> Values, string SourceId, DateTimeOffset UpdatedAt);

public interface IImportJobRepository
{
    Task<ImportJobRow?> FindJobAsync(Guid jobId, CancellationToken ct);
    Task<ImportJobRow?> FindJobByIdempotencyKeyAsync(string key, CancellationToken ct);
    Task<ImportValidationRow?> FindValidationAsync(Guid validationId, CancellationToken ct);
}

public sealed record SpatialItem(Guid Id, string Label, string? SubLabel, GeoPoint? Location, string? Status, string BranchId, long? AmountYen);
public sealed record ClusterCell(double CenterLon, double CenterLat, int Count);

public interface ISpatialRepository
{
    Task<(IReadOnlyList<SpatialItem> Items, string? NextCursor, int MissingLocation)> SearchAsync(
        string entityKind, Bbox? bbox, SpatialRelation relation, IReadOnlySet<string>? branchIds,
        string? filter, string? cursor, int limit, CancellationToken ct);
    Task<IReadOnlyList<ClusterCell>> ClusterAsync(string entityKind, Bbox bbox, double cellDegrees,
        IReadOnlySet<string>? branchIds, CancellationToken ct);
}

public interface IGeocodeAdapter
{
    Task<(GeoPoint Point, string Normalized, string Accuracy, string Source)?> LookupAsync(string address, CancellationToken ct);
}

public interface ISpatialFunctions
{
    Task<(double X, double Y)?> TransformAsync(double lon, double lat, int fromSrid, int toSrid, CancellationToken ct);
}

public sealed record ImportValidationRow(Guid Id, string FileHash, string Mapping, string Status, string RowsJson, DateTimeOffset CreatedAt, string IdempotencyKey);
public sealed record ImportJobRow(Guid JobId, Guid ValidationId, string Status, int Applied, int Quarantined, string IdempotencyKey, string FileHash);

/// <summary>Generic upsert row. Table is allowlisted by the infrastructure implementation.</summary>
public sealed record UpsertRow(
    string Table,
    IReadOnlyDictionary<string, object?> Values,
    string SourceSystem,
    string SourceId,
    DateTimeOffset UpdatedAt);

/// <summary>Write-side commands executed inside the single write queue's transaction.</summary>
public interface IWriteCommands
{
    Task UpsertAsync(IWriteContext ctx, UpsertRow row, CancellationToken ct);
    Task<int> UpdateBuildingLocationAsync(IWriteContext ctx, Guid id, double lon, double lat, string accuracy,
        long expectedVersion, DateTimeOffset updatedAt, CancellationToken ct);
    Task<int> SaveSalesAreaAsync(IWriteContext ctx, SalesArea area, long expectedVersion, DateTimeOffset updatedAt, CancellationToken ct);
    Task<int> SaveSavedViewAsync(IWriteContext ctx, SavedView view, long expectedVersion, DateTimeOffset updatedAt, CancellationToken ct);
    Task<int> SetDrawingLinkAsync(IWriteContext ctx, Guid drawingId, Guid buildingId, long expectedVersion, CancellationToken ct);
    Task<int> SetLayerVisibilityAsync(IWriteContext ctx, Guid layerId, bool visible, double? opacity, CancellationToken ct);
    Task InsertAuditAsync(IWriteContext ctx, AuditEvent e, CancellationToken ct);
    Task InsertEditHistoryAsync(IWriteContext ctx, EditHistoryEntry e, CancellationToken ct);
    Task UpdateSyncCheckpointAsync(IWriteContext ctx, string sourceSystem, string cursor, DateTimeOffset at, CancellationToken ct);
    Task StartSyncRunAsync(IWriteContext ctx, Guid runId, string sourceSystem, DateTimeOffset startedAt, CancellationToken ct);
    Task FinishSyncRunAsync(IWriteContext ctx, Guid runId, string status, long applied, string? errorCode, DateTimeOffset finishedAt, CancellationToken ct);
    Task<long> CountAppliedSinceRunAsync(IWriteContext ctx, Guid runId, CancellationToken ct);
    Task RecordValidationAsync(IWriteContext ctx, ImportValidationRow row, CancellationToken ct);
    Task RecordJobAsync(IWriteContext ctx, ImportJobRow row, CancellationToken ct);
    Task UpdateJobStatusAsync(IWriteContext ctx, Guid jobId, string status, int applied, int quarantined, CancellationToken ct);
    Task<ImportJobRow?> FindJobByIdempotencyKeyAsync(IWriteContext ctx, string key, CancellationToken ct);
}
