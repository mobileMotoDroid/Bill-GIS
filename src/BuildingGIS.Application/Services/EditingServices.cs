using BuildingGIS.Application.Ports;
using BuildingGIS.Contracts;
using BuildingGIS.Domain.Common;
using BuildingGIS.Domain.Entities;

namespace BuildingGIS.Application.Services;

/// <summary>物件詳細 + O38 位置精度管理（GIS固有位置のみ更新。基幹正本は触らない）.</summary>
public sealed class BuildingService : ServiceBase, IBuildingService
{
    private readonly IBuildingRepository _buildings;
    private readonly IProjectRepository _projects;
    private readonly IWriteQueue _writes;
    private readonly IWriteCommands _commands;

    public BuildingService(ICurrentUserAccessor users, IClock clock,
        IBuildingRepository buildings, IProjectRepository projects,
        IWriteQueue writes, IWriteCommands commands) : base(users, clock)
    {
        _buildings = buildings;
        _projects = projects;
        _writes = writes;
        _commands = commands;
    }

    public async Task<Result<BuildingDto>> GetAsync(Guid buildingId, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<BuildingDto>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.MapRead) is { } err) return Result.Fail<BuildingDto>(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (buildingId == Guid.Empty) return Validation<BuildingDto>("buildingId が空です。");

        var b = await _buildings.FindByIdAsync(buildingId, ct).ConfigureAwait(false);
        if (b is null) return Result.Fail<BuildingDto>(ErrorCode.NotFound, "建物が見つかりません。");
        var projectIds = await FindProjectIdsAsync(buildingId, ct).ConfigureAwait(false);
        return Result.Ok(new BuildingDto(
            b.Id, b.Name, b.AddressRaw, b.AddressNormalized, b.Location, b.Accuracy.ToString(),
            b.BuiltYear, b.Floors, b.UseType, b.SourceSystem, b.SourceId, b.RowVersion, b.VerifiedAt, projectIds));
    }

    private async Task<IReadOnlyList<Guid>> FindProjectIdsAsync(Guid buildingId, CancellationToken ct)
        => await _projects.FindProjectIdsByBuildingAsync(buildingId, ct).ConfigureAwait(false);

    public async Task<Result<long>> UpdateLocationAsync(
        Guid buildingId, double lon, double lat, long expectedVersion,
        string reason, AccuracyLevel accuracy, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<long>(ctx.Error!.Code, ctx.Error.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.GisEdit) is { } err) return Result.Fail<long>(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (buildingId == Guid.Empty) return Validation<long>("buildingId が空です。");
        if (!GeoPoint.TryCreate(lon, lat, out var point)) return Validation<long>("座標が範囲外です。");
        if (expectedVersion < 0) return Validation<long>("expectedVersion が不正です。");
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 500) return Validation<long>("理由が空または長すぎます。");

        var existing = await _buildings.FindByIdAsync(buildingId, ct).ConfigureAwait(false);
        if (existing is null) return Result.Fail<long>(ErrorCode.NotFound, "建物が見つかりません。");

        return await _writes.EnqueueAsync(async (w, wct) =>
        {
            var updated = await _commands.UpdateBuildingLocationAsync(
                w, buildingId, point.Lon, point.Lat, accuracy.ToString(), expectedVersion, Clock.UtcNow, wct).ConfigureAwait(false);
            if (updated == 0)
                return Result.Fail<long>(ErrorCode.Conflict, "他の処理で更新されました。再読込してください。");
            await _commands.InsertEditHistoryAsync(w, new EditHistoryEntry
            {
                Id = Guid.NewGuid(), ResourceType = "building", ResourceId = buildingId.ToString(),
                Actor = ctx.Value!.Sid, Action = "location.update",
                DetailJson = $"{{\"lon\":{point.Lon},\"lat\":{point.Lat},\"accuracy\":\"{accuracy}\"}}",
                EventAt = Clock.UtcNow,
            }, wct).ConfigureAwait(false);
            await _commands.InsertAuditAsync(w, new AuditEvent
            {
                Id = Guid.NewGuid(), Actor = ctx.Value!.DisplayName, Action = "building.location.update",
                ResourceId = buildingId.ToString(), Scope = Scopes.GisEdit, Result = "ok",
                CorrelationId = Guid.NewGuid().ToString("N"), EventAt = Clock.UtcNow,
            }, wct).ConfigureAwait(false);
            return Result.Ok(expectedVersion + 1);
        }, ct).ConfigureAwait(false);
    }
}

/// <summary>A05 営業管轄エリア管理（GIS所有・楽観ロック）.</summary>
public sealed class SalesAreaService : ServiceBase, ISalesAreaService
{
    private readonly ISalesAreaRepository _areas;
    private readonly IWriteQueue _writes;
    private readonly IWriteCommands _commands;

    public SalesAreaService(ICurrentUserAccessor users, IClock clock,
        ISalesAreaRepository areas, IWriteQueue writes, IWriteCommands commands) : base(users, clock)
    {
        _areas = areas;
        _writes = writes;
        _commands = commands;
    }

    public async Task<Result<IReadOnlyList<SalesArea>>> ListAsync(CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<IReadOnlyList<SalesArea>>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.MapRead) is { } err) return Result.Fail<IReadOnlyList<SalesArea>>(err.Code, err.SafeMessage, false, err.CorrelationId);
        var list = await _areas.ListAsync(ct).ConfigureAwait(false);
        return Result.Ok(list);
    }

    public async Task<Result> SaveAsync(SalesArea area, long expectedVersion, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail(ctx.Error!.Code, ctx.Error.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.GisEdit) is { } err) return Result.Fail(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (area.Id == Guid.Empty || string.IsNullOrWhiteSpace(area.Name) || area.Name.Length > 200)
            return Result.Fail(ErrorCode.Validation, "エリア名が空または長すぎます。");
        if (expectedVersion < 0) return Result.Fail(ErrorCode.Validation, "expectedVersion が不正です。");

        return await _writes.EnqueueAsync(async (w, wct) =>
        {
            var updated = await _commands.SaveSalesAreaAsync(w, area, expectedVersion, Clock.UtcNow, wct).ConfigureAwait(false);
            if (updated == 0)
                return Result.Fail(ErrorCode.Conflict, "他の処理で更新されました。再読込してください。");
            await _commands.InsertEditHistoryAsync(w, new EditHistoryEntry
            {
                Id = Guid.NewGuid(), ResourceType = "sales_area", ResourceId = area.Id.ToString(),
                Actor = ctx.Value!.Sid, Action = "area.save", DetailJson = $"{{\"name\":\"{area.Name}\"}}",
                EventAt = Clock.UtcNow,
            }, wct).ConfigureAwait(false);
            await _commands.InsertAuditAsync(w, new AuditEvent
            {
                Id = Guid.NewGuid(), Actor = ctx.Value!.DisplayName, Action = "sales_area.save",
                ResourceId = area.Id.ToString(), Scope = Scopes.GisEdit, Result = "ok",
                CorrelationId = Guid.NewGuid().ToString("N"), EventAt = Clock.UtcNow,
            }, wct).ConfigureAwait(false);
            return Result.Ok();
        }, ct).ConfigureAwait(false);
    }
}

/// <summary>O35 表示条件保存.</summary>
public sealed class SavedViewService : ServiceBase, ISavedViewService
{
    private readonly ISavedViewRepository _views;
    private readonly IWriteQueue _writes;
    private readonly IWriteCommands _commands;

    public SavedViewService(ICurrentUserAccessor users, IClock clock,
        ISavedViewRepository views, IWriteQueue writes, IWriteCommands commands) : base(users, clock)
    {
        _views = views;
        _writes = writes;
        _commands = commands;
    }

    public async Task<Result<IReadOnlyList<SavedViewDto>>> ListAsync(CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<IReadOnlyList<SavedViewDto>>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.MapRead) is { } err) return Result.Fail<IReadOnlyList<SavedViewDto>>(err.Code, err.SafeMessage, false, err.CorrelationId);
        var list = await _views.ListByOwnerAsync(ctx.Value!.Sid, ct).ConfigureAwait(false);
        return Result.Ok((IReadOnlyList<SavedViewDto>)list
            .Select(v => new SavedViewDto(v.Id, v.OwnerId, v.FilterJson, v.RowVersion, v.UpdatedAt)).ToList());
    }

    public async Task<Result> SaveAsync(string filterJson, long expectedVersion, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail(ctx.Error!.Code, ctx.Error.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.MapRead) is { } err) return Result.Fail(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (string.IsNullOrWhiteSpace(filterJson) || filterJson.Length > 10_000)
            return Result.Fail(ErrorCode.Validation, "filterJson が空または長すぎます。");
        if (expectedVersion < 0) return Result.Fail(ErrorCode.Validation, "expectedVersion が不正です。");

        return await _writes.EnqueueAsync(async (w, wct) =>
        {
            var view = new SavedView
            {
                Id = Guid.NewGuid(), OwnerId = ctx.Value!.Sid, FilterJson = filterJson,
                RowVersion = expectedVersion + 1, UpdatedAt = Clock.UtcNow,
            };
            var updated = await _commands.SaveSavedViewAsync(w, view, expectedVersion, Clock.UtcNow, wct).ConfigureAwait(false);
            if (updated == 0)
                return Result.Fail(ErrorCode.Conflict, "他の処理で更新されました。再読込してください。");
            return Result.Ok();
        }, ct).ConfigureAwait(false);
    }
}

/// <summary>O05 レイヤー管理 / O06 透過率設定.</summary>
public sealed class LayerService : ServiceBase, ILayerService
{
    private readonly ILayerRepository _layers;
    private readonly IWriteQueue _writes;
    private readonly IWriteCommands _commands;

    public LayerService(ICurrentUserAccessor users, IClock clock,
        ILayerRepository layers, IWriteQueue writes, IWriteCommands commands) : base(users, clock)
    {
        _layers = layers;
        _writes = writes;
        _commands = commands;
    }

    public async Task<Result<IReadOnlyList<LayerDto>>> ListAsync(CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<IReadOnlyList<LayerDto>>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.MapRead) is { } err) return Result.Fail<IReadOnlyList<LayerDto>>(err.Code, err.SafeMessage, false, err.CorrelationId);
        var list = await _layers.ListAsync(ct).ConfigureAwait(false);
        return Result.Ok((IReadOnlyList<LayerDto>)list
            .Select(l => new LayerDto(l.Id, l.Name, l.Kind, l.Visible, l.Opacity, l.Source, l.LicenseNote)).ToList());
    }

    public async Task<Result> SetVisibilityAsync(Guid layerId, bool visible, double? opacity, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail(ctx.Error!.Code, ctx.Error.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.MapRead) is { } err) return Result.Fail(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (layerId == Guid.Empty) return Result.Fail(ErrorCode.Validation, "layerId が空です。");
        if (opacity is < 0 or > 1) return Result.Fail(ErrorCode.Validation, "opacity は 0〜1 です。");

        return await _writes.EnqueueAsync(async (w, wct) =>
        {
            var updated = await _commands.SetLayerVisibilityAsync(w, layerId, visible, opacity, wct).ConfigureAwait(false);
            if (updated == 0)
                return Result.Fail(ErrorCode.NotFound, "レイヤーが見つかりません。");
            return Result.Ok();
        }, ct).ConfigureAwait(false);
    }
}

/// <summary>O37 編集履歴.</summary>
public sealed class EditHistoryService : ServiceBase, IEditHistoryService
{
    private readonly IEditHistoryRepository _history;

    public EditHistoryService(ICurrentUserAccessor users, IClock clock, IEditHistoryRepository history)
        : base(users, clock) => _history = history;

    public async Task<Result<IReadOnlyList<EditHistoryDto>>> ListAsync(string resourceType, string resourceId, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<IReadOnlyList<EditHistoryDto>>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.MapRead) is { } err) return Result.Fail<IReadOnlyList<EditHistoryDto>>(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (string.IsNullOrWhiteSpace(resourceType) || string.IsNullOrWhiteSpace(resourceId))
            return Validation<IReadOnlyList<EditHistoryDto>>("resourceType/resourceId が空です。");

        var list = await _history.ListAsync(resourceType, resourceId, 500, ct).ConfigureAwait(false);
        return Result.Ok((IReadOnlyList<EditHistoryDto>)list
            .Select(h => new EditHistoryDto(h.Id, h.ResourceType, h.ResourceId, h.Actor, h.Action, h.DetailJson, h.EventAt)).ToList());
    }
}

/// <summary>O40 監査ログ.</summary>
public sealed class AuditService : ServiceBase, IAuditService
{
    private readonly IAuditRepository _audit;

    public AuditService(ICurrentUserAccessor users, IClock clock, IAuditRepository audit)
        : base(users, clock) => _audit = audit;

    public async Task<Result<IReadOnlyList<AuditEventDto>>> QueryAsync(
        string? actor, DateTimeOffset? from, DateTimeOffset? to, int limit, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<IReadOnlyList<AuditEventDto>>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.AuditRead) is { } err) return Result.Fail<IReadOnlyList<AuditEventDto>>(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (ValidateLimit(limit) is { IsSuccess: false } v) return Result.Fail<IReadOnlyList<AuditEventDto>>(v.Error!.Code, v.Error.SafeMessage);
        if (from.HasValue && to.HasValue && from > to)
            return Validation<IReadOnlyList<AuditEventDto>>("期間の開始が終了を超えています。");

        var list = await _audit.QueryAsync(actor, from, to, limit, ct).ConfigureAwait(false);
        return Result.Ok((IReadOnlyList<AuditEventDto>)list
            .Select(a => new AuditEventDto(a.Id, a.Actor, a.Action, a.ResourceId, a.Scope, a.Result, a.CorrelationId, a.EventAt)).ToList());
    }
}
