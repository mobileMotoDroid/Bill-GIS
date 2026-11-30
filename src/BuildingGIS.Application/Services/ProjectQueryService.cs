using BuildingGIS.Application.Ports;
using BuildingGIS.Contracts;
using BuildingGIS.Domain.Common;
using BuildingGIS.Domain.Entities;

namespace BuildingGIS.Application.Services;

/// <summary>A01 物件マップ / A02 案件ステータス / A04 担当者 / A18 重複 / A19 引継ぎ.</summary>
public sealed class ProjectQueryService : ServiceBase, IProjectQuery
{
    private readonly IProjectRepository _projects;
    private readonly IBuildingRepository _buildings;

    public ProjectQueryService(ICurrentUserAccessor users, IClock clock,
        IProjectRepository projects, IBuildingRepository buildings) : base(users, clock)
    {
        _projects = projects;
        _buildings = buildings;
    }

    public async Task<Result<PagedResult<ProjectSummaryDto>>> SearchAsync(
        Bbox? bbox, string? status, string? assignee, DateOnly? from, DateOnly? to,
        string? cursor, int limit, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<PagedResult<ProjectSummaryDto>>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.MapRead) is { } err) return Result.Fail<PagedResult<ProjectSummaryDto>>(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (ValidateLimit(limit) is { IsSuccess: false } v) return Result.Fail<PagedResult<ProjectSummaryDto>>(v.Error!.Code, v.Error.SafeMessage);
        if (from.HasValue && to.HasValue && from > to)
            return Validation<PagedResult<ProjectSummaryDto>>("期間の開始が終了を超えています。");
        if (!TryDecodeCursor(cursor, out var after))
            return Validation<PagedResult<ProjectSummaryDto>>("cursor が不正です。");

        var (items, next, missing) = await _projects.SearchAsync(
            bbox, status, assignee, from, to, BranchFilter(ctx.Value!), cursor, limit + 1, ct).ConfigureAwait(false);
        var page = items.Count > limit ? items.Take(limit).ToList() : items.ToList();
        var nextCursor = items.Count > limit ? next : null;

        var dtos = new List<ProjectSummaryDto>(page.Count);
        foreach (var p in page)
        {
            var buildingIds = await _projects.GetBuildingIdsAsync(p.Id, ct).ConfigureAwait(false);
            GeoPoint? loc = null;
            if (buildingIds.Count > 0)
            {
                var b = await _buildings.FindByIdAsync(buildingIds[0], ct).ConfigureAwait(false);
                loc = b?.Location;
            }
            dtos.Add(new ProjectSummaryDto(p.Id, p.Code, p.Name, p.Status, p.BranchId, p.Assignee, loc, buildingIds.Count));
        }
        return Result.Ok(new PagedResult<ProjectSummaryDto>(dtos, nextCursor, Clock.UtcNow, missing));
    }

    public async Task<Result<ProjectSummaryDto>> GetAsync(Guid projectId, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<ProjectSummaryDto>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.MapRead) is { } err) return Result.Fail<ProjectSummaryDto>(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (projectId == Guid.Empty) return Validation<ProjectSummaryDto>("projectId が空です。");

        var p = await _projects.FindByIdAsync(projectId, ct).ConfigureAwait(false);
        if (p is null) return Result.Fail<ProjectSummaryDto>(ErrorCode.NotFound, "案件が見つかりません。");
        if (!CanBranch(ctx.Value!, p.BranchId))
            return Result.Fail<ProjectSummaryDto>(ErrorCode.Forbidden, "この支店の案件を参照する権限がありません。");
        var ids = await _projects.GetBuildingIdsAsync(p.Id, ct).ConfigureAwait(false);
        GeoPoint? loc = null;
        if (ids.Count > 0) loc = (await _buildings.FindByIdAsync(ids[0], ct).ConfigureAwait(false))?.Location;
        return Result.Ok(new ProjectSummaryDto(p.Id, p.Code, p.Name, p.Status, p.BranchId, p.Assignee, loc, ids.Count));
    }

    public async Task<Result<IReadOnlyList<MapItemDto>>> GetDetailsAsync(Guid projectId, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<IReadOnlyList<MapItemDto>>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.MapRead) is { } err) return Result.Fail<IReadOnlyList<MapItemDto>>(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (projectId == Guid.Empty) return Validation<IReadOnlyList<MapItemDto>>("projectId が空です。");

        var p = await _projects.FindByIdAsync(projectId, ct).ConfigureAwait(false);
        if (p is null) return Result.Fail<IReadOnlyList<MapItemDto>>(ErrorCode.NotFound, "案件が見つかりません。");
        if (!CanBranch(ctx.Value!, p.BranchId))
            return Result.Fail<IReadOnlyList<MapItemDto>>(ErrorCode.Forbidden, "この支店の案件を参照する権限がありません。");

        var omitAmounts = !CanAmount(ctx.Value!);
        var ids = await _projects.GetBuildingIdsAsync(p.Id, ct).ConfigureAwait(false);
        var items = new List<MapItemDto>();
        foreach (var bid in ids)
        {
            var b = await _buildings.FindByIdAsync(bid, ct).ConfigureAwait(false);
            if (b is null) continue;
            items.Add(new MapItemDto(b.Id, "building", b.Name, b.AddressRaw, b.Location, null, p.BranchId, null, omitAmounts));
        }
        return Result.Ok((IReadOnlyList<MapItemDto>)items);
    }

    public async Task<Result<IReadOnlyList<ProjectSummaryDto>>> FindDuplicatesAsync(
        string normalizedName, Bbox? near, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<IReadOnlyList<ProjectSummaryDto>>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.MapRead) is { } err) return Result.Fail<IReadOnlyList<ProjectSummaryDto>>(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (string.IsNullOrWhiteSpace(normalizedName))
            return Validation<IReadOnlyList<ProjectSummaryDto>>("normalizedName が空です。");

        var found = await _projects.FindByNameLikeAsync(normalizedName, BranchFilter(ctx.Value!), 50, ct).ConfigureAwait(false);
        var list = new List<ProjectSummaryDto>(found.Count);
        foreach (var p in found)
        {
            var ids = await _projects.GetBuildingIdsAsync(p.Id, ct).ConfigureAwait(false);
            GeoPoint? loc = null;
            if (ids.Count > 0) loc = (await _buildings.FindByIdAsync(ids[0], ct).ConfigureAwait(false))?.Location;
            list.Add(new ProjectSummaryDto(p.Id, p.Code, p.Name, p.Status, p.BranchId, p.Assignee, loc, ids.Count));
        }
        return Result.Ok((IReadOnlyList<ProjectSummaryDto>)list);
    }
}
