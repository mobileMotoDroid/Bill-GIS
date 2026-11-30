using BuildingGIS.Application.Ports;
using BuildingGIS.Contracts;
using BuildingGIS.Domain.Common;

namespace BuildingGIS.Application.Services;

/// <summary>I01 売上物件マップ / I03 地域別売上 / I04 地域別粗利益 / I05 地域別粗利益率.</summary>
public sealed class AnalyticsService : ServiceBase, IAnalyticsService
{
    private readonly ISalesRecordRepository _sales;
    private readonly IProjectRepository _projects;
    private readonly IBuildingRepository _buildings;

    public AnalyticsService(ICurrentUserAccessor users, IClock clock,
        ISalesRecordRepository sales, IProjectRepository projects, IBuildingRepository buildings)
        : base(users, clock)
    {
        _sales = sales;
        _projects = projects;
        _buildings = buildings;
    }

    public async Task<Result<PagedResult<MapItemDto>>> SearchAsync(
        Bbox? bbox, string? period, string? cursor, int limit, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<PagedResult<MapItemDto>>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.MapRead) is { } err) return Result.Fail<PagedResult<MapItemDto>>(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (ValidateLimit(limit) is { IsSuccess: false } v) return Result.Fail<PagedResult<MapItemDto>>(v.Error!.Code, v.Error.SafeMessage);
        if (!TryDecodeCursor(cursor, out _)) return Validation<PagedResult<MapItemDto>>("cursor が不正です。");
        if (!TryParsePeriod(period, out var from, out var to)) return Validation<PagedResult<MapItemDto>>("period は YYYY-MM または YYYY 形式です。");

        var (items, next) = await _sales.SearchAsync(bbox, BranchFilter(ctx.Value!), from, to, cursor, limit + 1, ct).ConfigureAwait(false);
        var page = items.Count > limit ? items.Take(limit).ToList() : items;
        var omit = !CanAmount(ctx.Value!);
        var dtos = new List<MapItemDto>(page.Count);
        var missing = 0;
        foreach (var s in page)
        {
            var p = await _projects.FindByIdAsync(s.ProjectId, ct).ConfigureAwait(false);
            GeoPoint? loc = null;
            var branch = p?.BranchId ?? "";
            if (p is not null)
            {
                var bids = await _projects.GetBuildingIdsAsync(p.Id, ct).ConfigureAwait(false);
                if (bids.Count > 0) loc = (await _buildings.FindByIdAsync(bids[0], ct).ConfigureAwait(false))?.Location;
            }
            if (loc is null) missing++;
            dtos.Add(new MapItemDto(s.Id, "sales", p?.Name ?? s.ProjectId.ToString(),
                s.AccountingDate.ToString("yyyy-MM-dd"), loc, null, branch,
                omit ? null : s.AmountYen, omit));
        }
        return Result.Ok(new PagedResult<MapItemDto>(dtos, items.Count > limit ? next : null, Clock.UtcNow, missing));
    }

    public async Task<Result<AggregationResultDto>> AggregateAsync(
        string metric, string? period, string groupBy, string locationBasis, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<AggregationResultDto>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.AmountRead) is { } err) return Result.Fail<AggregationResultDto>(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (!string.Equals(groupBy, "region", StringComparison.Ordinal))
            return Validation<AggregationResultDto>("groupBy は region のみ対応しています。");
        if (metric is not ("sales" or "cost" or "gross_profit" or "gross_profit_rate"))
            return Validation<AggregationResultDto>("metric は sales/cost/gross_profit/gross_profit_rate です。");
        if (locationBasis is not ("site" or "customer" or "branch"))
            return Validation<AggregationResultDto>("locationBasis は site/customer/branch です。");

        var branches = BranchFilter(ctx.Value!);
        var buckets = await _sales.AggregateAsync(locationBasis, branches, ct).ConfigureAwait(false);
        var unknown = await _sales.AggregateUnknownLocationAsync(locationBasis, branches, ct).ConfigureAwait(false);

        var omit = false;
        long total = 0;
        var dtos = new List<SalesAggregateDto>(buckets.Count);
        foreach (var b in buckets)
        {
            var profit = checked(b.AmountYen - b.CostYen);
            double? rate = b.AmountYen == 0 ? null : (double)profit / b.AmountYen;
            total = checked(total + b.AmountYen);
            dtos.Add(new SalesAggregateDto(b.BucketKey, b.AmountYen, b.CostYen, profit, rate, b.Count, 0, omit));
        }
        return Result.Ok(new AggregationResultDto(dtos, total, unknown.AmountYen, Clock.UtcNow));
    }

    private static bool TryParsePeriod(string? period, out DateOnly? from, out DateOnly? to)
    {
        from = null; to = null;
        if (string.IsNullOrWhiteSpace(period)) return true;
        if (period.Length == 4 && int.TryParse(period, out var y))
        {
            from = new DateOnly(y, 1, 1); to = new DateOnly(y, 12, 31); return true;
        }
        if (period.Length == 7 && DateOnly.TryParseExact(period + "-01", "yyyy-MM-dd", out var d))
        {
            from = d; to = d.AddMonths(1).AddDays(-1); return true;
        }
        return false;
    }
}
