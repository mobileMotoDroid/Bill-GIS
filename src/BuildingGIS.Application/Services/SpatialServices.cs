using BuildingGIS.Application.Ports;
using BuildingGIS.Contracts;
using BuildingGIS.Domain.Common;
using BuildingGIS.Domain.Entities;

namespace BuildingGIS.Application.Services;

/// <summary>O16 空間検索 / O20 クラスタリング.</summary>
public sealed class SpatialQueryService : ServiceBase, ISpatialQuery
{
    private readonly ISpatialRepository _spatial;

    public SpatialQueryService(ICurrentUserAccessor users, IClock clock, ISpatialRepository spatial)
        : base(users, clock) => _spatial = spatial;

    private static readonly IReadOnlySet<string> Kinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    { "building", "project", "customer", "supplier", "contractor", "office", "factory", "warehouse", "site" };

    public async Task<Result<PagedResult<MapItemDto>>> SearchAsync(
        string entityKind, Bbox? bbox, SpatialRelation relation,
        string? filter, string? cursor, int limit, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<PagedResult<MapItemDto>>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.MapRead) is { } err) return Result.Fail<PagedResult<MapItemDto>>(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (entityKind is null || !Kinds.Contains(entityKind))
            return Validation<PagedResult<MapItemDto>>("entityKind が不正です。");
        if (ValidateLimit(limit) is { IsSuccess: false } v) return Result.Fail<PagedResult<MapItemDto>>(v.Error!.Code, v.Error.SafeMessage);
        if (!TryDecodeCursor(cursor, out _)) return Validation<PagedResult<MapItemDto>>("cursor が不正です。");

        var (items, next, missing) = await _spatial.SearchAsync(
            entityKind.ToLowerInvariant(), bbox, relation, BranchFilter(ctx.Value!), filter, cursor, limit + 1, ct).ConfigureAwait(false);
        var page = items.Count > limit ? items.Take(limit).ToList() : items;
        var omit = !CanAmount(ctx.Value!);
        var dtos = page.Select(x => new MapItemDto(
            x.Id, entityKind.ToLowerInvariant(), x.Label, x.SubLabel, x.Location, x.Status, x.BranchId,
            omit ? null : x.AmountYen, omit)).ToList();
        return Result.Ok(new PagedResult<MapItemDto>(dtos, items.Count > limit ? next : null, Clock.UtcNow, missing));
    }

    public async Task<Result<IReadOnlyList<MapItemDto>>> ClusterAsync(
        string entityKind, Bbox bbox, int cellSizeDegrees, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<IReadOnlyList<MapItemDto>>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.MapRead) is { } err) return Result.Fail<IReadOnlyList<MapItemDto>>(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (entityKind is null || !Kinds.Contains(entityKind))
            return Validation<IReadOnlyList<MapItemDto>>("entityKind が不正です。");
        if (cellSizeDegrees is < 1 or > 100)
            return Validation<IReadOnlyList<MapItemDto>>("cellSizeDegrees は 1〜100（0.01°〜1°）です。");

        var cells = await _spatial.ClusterAsync(entityKind.ToLowerInvariant(), bbox, cellSizeDegrees / 100.0,
            BranchFilter(ctx.Value!), ct).ConfigureAwait(false);
        var dtos = cells.Select(c => new MapItemDto(
            Guid.NewGuid(), "cluster", c.Count.ToString(), null,
            new GeoPoint(c.CenterLon, c.CenterLat), null, "", null, false)).ToList();
        return Result.Ok((IReadOnlyList<MapItemDto>)dtos);
    }
}

/// <summary>O07 住所検索 / O08 建物名検索.</summary>
public sealed class SearchService : ServiceBase, ISearchService
{
    private readonly IBuildingRepository _buildings;

    public SearchService(ICurrentUserAccessor users, IClock clock, IBuildingRepository buildings)
        : base(users, clock) => _buildings = buildings;

    public Task<Result<IReadOnlyList<SearchHitDto>>> ByAddressAsync(string query, int limit, CancellationToken ct = default)
        => SearchAsync(query, limit, ct);

    public Task<Result<IReadOnlyList<SearchHitDto>>> ByBuildingNameAsync(string query, int limit, CancellationToken ct = default)
        => SearchAsync(query, limit, ct);

    private async Task<Result<IReadOnlyList<SearchHitDto>>> SearchAsync(string query, int limit, CancellationToken ct)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<IReadOnlyList<SearchHitDto>>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.MapRead) is { } err) return Result.Fail<IReadOnlyList<SearchHitDto>>(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (string.IsNullOrWhiteSpace(query) || query.Length > 200)
            return Validation<IReadOnlyList<SearchHitDto>>("検索文字列が空または長すぎます。");
        if (ValidateLimit(limit) is { IsSuccess: false } v) return Result.Fail<IReadOnlyList<SearchHitDto>>(v.Error!.Code, v.Error.SafeMessage);

        var (items, _) = await _buildings.SearchAsync(null, BranchFilter(ctx.Value!), query.Trim(), null, limit, ct).ConfigureAwait(false);
        var hits = items.Select(b => new SearchHitDto(b.Id, "building", b.Name, b.Location)).ToList();
        return Result.Ok((IReadOnlyList<SearchHitDto>)hits);
    }
}

/// <summary>O09 ジオコーディング（基幹契約未確定 → fixture モックアダプタ）.</summary>
public sealed class GeocodingService : ServiceBase, IGeocodingService
{
    private readonly IGeocodeAdapter _adapter;

    public GeocodingService(ICurrentUserAccessor users, IClock clock, IGeocodeAdapter adapter)
        : base(users, clock) => _adapter = adapter;

    public async Task<Result<GeocodeResultDto>> GeocodeAsync(string address, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<GeocodeResultDto>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.MapRead) is { } err) return Result.Fail<GeocodeResultDto>(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (string.IsNullOrWhiteSpace(address) || address.Length > 500)
            return Validation<GeocodeResultDto>("住所が空または長すぎます。");

        var hit = await _adapter.LookupAsync(address.Trim(), ct).ConfigureAwait(false);
        if (hit is null)
            return Result.Fail<GeocodeResultDto>(ErrorCode.NotFound, "住所を特定できませんでした。", retryable: true);
        return Result.Ok(new GeocodeResultDto(hit.Value.Point, hit.Value.Normalized, hit.Value.Accuracy, hit.Value.Source));
    }
}

/// <summary>O30 座標系変換（保存4326→表示3857は ST_Transform 経由）.</summary>
public sealed class TransformService : ServiceBase, ITransformService
{
    private readonly ISpatialFunctions _functions;

    public TransformService(ICurrentUserAccessor users, IClock clock, ISpatialFunctions functions)
        : base(users, clock) => _functions = functions;

    public async Task<Result<(double X, double Y)>> TransformAsync(
        double lon, double lat, int fromSrid, int toSrid, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<(double, double)>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.MapRead) is { } err) return Result.Fail<(double, double)>(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (!GeoPoint.TryCreate(lon, lat, out var p))
            return Validation<(double, double)>("座標が範囲外です。");
        if (fromSrid is not 4326 || toSrid is not (3857 or 4326 or 6674 or 6669))
            return Validation<(double, double)>("対応する SRID は 4326→3857/6674/6669 です。");
        if (fromSrid == toSrid) return Result.Ok((p.Lon, p.Lat));

        var xy = await _functions.TransformAsync(p.Lon, p.Lat, fromSrid, toSrid, ct).ConfigureAwait(false);
        if (xy is null)
            return Result.Fail<(double, double)>(ErrorCode.ExternalUnavailable, "座標変換に失敗しました。", retryable: true);
        return Result.Ok(xy.Value);
    }
}
