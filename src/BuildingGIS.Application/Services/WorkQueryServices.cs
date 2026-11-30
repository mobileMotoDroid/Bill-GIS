using BuildingGIS.Application.Ports;
using BuildingGIS.Contracts;
using BuildingGIS.Domain.Common;
using BuildingGIS.Domain.Entities;

namespace BuildingGIS.Application.Services;

/// <summary>C01 作図対象物件 / C02 CAD図面紐付け / C16 作図進捗.</summary>
public sealed class DrawingQueryService : ServiceBase, IDrawingQuery
{
    private readonly IDrawingRepository _drawings;
    private readonly IBuildingRepository _buildings;
    private readonly IWriteQueue _writes;
    private readonly IWriteCommands _commands;

    public DrawingQueryService(ICurrentUserAccessor users, IClock clock,
        IDrawingRepository drawings, IBuildingRepository buildings,
        IWriteQueue writes, IWriteCommands commands) : base(users, clock)
    {
        _drawings = drawings;
        _buildings = buildings;
        _writes = writes;
        _commands = commands;
    }

    public async Task<Result<PagedResult<DrawingDto>>> SearchAsync(
        Bbox? bbox, string? approvalStatus, string? cursor, int limit, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<PagedResult<DrawingDto>>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.MapRead) is { } err) return Result.Fail<PagedResult<DrawingDto>>(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (ValidateLimit(limit) is { IsSuccess: false } v) return Result.Fail<PagedResult<DrawingDto>>(v.Error!.Code, v.Error.SafeMessage);
        if (!TryDecodeCursor(cursor, out _)) return Validation<PagedResult<DrawingDto>>("cursor が不正です。");

        var (items, next) = await _drawings.SearchAsync(bbox, approvalStatus, BranchFilter(ctx.Value!), cursor, limit + 1, ct).ConfigureAwait(false);
        var page = items.Count > limit ? items.Take(limit).ToList() : items;
        var dtos = new List<DrawingDto>(page.Count);
        foreach (var d in page)
        {
            var maxRev = await _drawings.FindMaxRevisionAsync(d.ProjectId, ct).ConfigureAwait(false);
            var linked = await _drawings.FindLinkedBuildingAsync(d.Id, ct).ConfigureAwait(false);
            dtos.Add(new DrawingDto(d.Id, d.ProjectId, d.Revision, d.FileRef,
                d.ApprovalStatus.ToString(), d.Checksum, d.Revision == maxRev, linked));
        }
        return Result.Ok(new PagedResult<DrawingDto>(dtos, items.Count > limit ? next : null, Clock.UtcNow, 0));
    }

    public async Task<Result> LinkToBuildingAsync(Guid drawingId, Guid buildingId, long expectedVersion, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail(ctx.Error!.Code, ctx.Error.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.GisEdit) is { } err) return Result.Fail(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (drawingId == Guid.Empty || buildingId == Guid.Empty)
            return Result.Fail(ErrorCode.Validation, "drawingId/buildingId が空です。");
        if (expectedVersion < 0)
            return Result.Fail(ErrorCode.Validation, "expectedVersion が不正です。");

        var building = await _buildings.FindByIdAsync(buildingId, ct).ConfigureAwait(false);
        if (building is null) return Result.Fail(ErrorCode.NotFound, "建物が見つかりません。");
        var drawing = await _drawings.FindByIdAsync(drawingId, ct).ConfigureAwait(false);
        if (drawing is null) return Result.Fail(ErrorCode.NotFound, "図面が見つかりません。");

        return await _writes.EnqueueAsync(async (w, wct) =>
        {
            var updated = await _commands.SetDrawingLinkAsync(w, drawingId, buildingId, expectedVersion, wct).ConfigureAwait(false);
            if (updated == 0)
                return Result.Fail(ErrorCode.Conflict, "他の処理で更新されました。再読込してください。");
            await _commands.InsertEditHistoryAsync(w, new EditHistoryEntry
            {
                Id = Guid.NewGuid(), ResourceType = "drawing_link", ResourceId = drawingId.ToString(),
                Actor = ctx.Value!.Sid, Action = "link", DetailJson = $"{{\"buildingId\":\"{buildingId}\"}}",
                EventAt = Clock.UtcNow,
            }, wct).ConfigureAwait(false);
            await _commands.InsertAuditAsync(w, new AuditEvent
            {
                Id = Guid.NewGuid(), Actor = ctx.Value!.DisplayName, Action = "drawing.link",
                ResourceId = drawingId.ToString(), Scope = Scopes.GisEdit, Result = "ok",
                CorrelationId = Guid.NewGuid().ToString("N"), EventAt = Clock.UtcNow,
            }, wct).ConfigureAwait(false);
            return Result.Ok();
        }, ct).ConfigureAwait(false);
    }
}

/// <summary>G01 施工現場 / G02 施工進捗.</summary>
public sealed class ProgressQueryService : ServiceBase, IProgressQuery
{
    private readonly IProgressRepository _progress;
    private readonly IProjectRepository _projects;
    private readonly IBuildingRepository _buildings;

    public ProgressQueryService(ICurrentUserAccessor users, IClock clock,
        IProgressRepository progress, IProjectRepository projects, IBuildingRepository buildings)
        : base(users, clock)
    {
        _progress = progress;
        _projects = projects;
        _buildings = buildings;
    }

    public async Task<Result<PagedResult<MapItemDto>>> SearchAsync(
        Bbox? bbox, string? status, string? cursor, int limit, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<PagedResult<MapItemDto>>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.MapRead) is { } err) return Result.Fail<PagedResult<MapItemDto>>(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (ValidateLimit(limit) is { IsSuccess: false } v) return Result.Fail<PagedResult<MapItemDto>>(v.Error!.Code, v.Error.SafeMessage);
        if (!TryDecodeCursor(cursor, out _)) return Validation<PagedResult<MapItemDto>>("cursor が不正です。");

        var (items, next) = await _progress.SearchAsync(bbox, status, BranchFilter(ctx.Value!), cursor, limit + 1, ct).ConfigureAwait(false);
        var page = items.Count > limit ? items.Take(limit).ToList() : items;
        var dtos = new List<MapItemDto>(page.Count);
        var missing = 0;
        foreach (var pr in page)
        {
            var p = await _projects.FindByIdAsync(pr.ProjectId, ct).ConfigureAwait(false);
            GeoPoint? loc = null;
            var branch = p?.BranchId ?? "";
            if (p is not null)
            {
                var bids = await _projects.GetBuildingIdsAsync(p.Id, ct).ConfigureAwait(false);
                if (bids.Count > 0)
                    loc = (await _buildings.FindByIdAsync(bids[0], ct).ConfigureAwait(false))?.Location;
            }
            if (loc is null) missing++;
            dtos.Add(new MapItemDto(pr.Id, "site", p?.Name ?? pr.ProjectId.ToString(),
                pr.Status.ToString(), loc, pr.Status.ToString(), branch, null, !CanAmount(ctx.Value!)));
        }
        return Result.Ok(new PagedResult<MapItemDto>(dtos, items.Count > limit ? next : null, Clock.UtcNow, missing));
    }
}
