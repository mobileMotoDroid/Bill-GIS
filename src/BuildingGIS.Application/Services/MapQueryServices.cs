using BuildingGIS.Application.Ports;
using BuildingGIS.Contracts;
using BuildingGIS.Domain.Common;
using BuildingGIS.Domain.Entities;

namespace BuildingGIS.Application.Services;

/// <summary>A06 顧客分布 / E01 仕入先 / E03 外注先.</summary>
public sealed class CounterpartyQueryService : ServiceBase, ICounterpartyQuery
{
    private readonly IPartyRepository _parties;

    public CounterpartyQueryService(ICurrentUserAccessor users, IClock clock, IPartyRepository parties)
        : base(users, clock) => _parties = parties;

    public async Task<Result<PagedResult<MapItemDto>>> SearchAsync(
        PartyKind kind, Bbox? bbox, string? filter, string? cursor, int limit, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<PagedResult<MapItemDto>>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.MapRead) is { } err) return Result.Fail<PagedResult<MapItemDto>>(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (ValidateLimit(limit) is { IsSuccess: false } v) return Result.Fail<PagedResult<MapItemDto>>(v.Error!.Code, v.Error.SafeMessage);
        if (!TryDecodeCursor(cursor, out _)) return Validation<PagedResult<MapItemDto>>("cursor が不正です。");

        var (items, next) = await _parties.SearchAsync(kind, bbox, BranchFilter(ctx.Value!), filter, cursor, limit + 1, ct).ConfigureAwait(false);
        var page = items.Count > limit ? items.Take(limit).ToList() : items;
        var missing = page.Count(x => x.Location is null);
        var dtos = page.Select(p => new MapItemDto(
            p.Id, kind.ToString().ToLowerInvariant(), p.Name, null, p.Location, null, p.BranchId, null, !CanAmount(ctx.Value!)))
            .ToList();
        return Result.Ok(new PagedResult<MapItemDto>(dtos, items.Count > limit ? next : null, Clock.UtcNow, missing));
    }
}

/// <summary>E02 製造工場 / E04 倉庫.</summary>
public sealed class FacilityQueryService : ServiceBase, IFacilityQuery
{
    private readonly IFacilityRepository _facilities;

    public FacilityQueryService(ICurrentUserAccessor users, IClock clock, IFacilityRepository facilities)
        : base(users, clock) => _facilities = facilities;

    public async Task<Result<PagedResult<MapItemDto>>> SearchAsync(
        FacilityKind kind, Bbox? bbox, string? filter, string? cursor, int limit, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<PagedResult<MapItemDto>>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.MapRead) is { } err) return Result.Fail<PagedResult<MapItemDto>>(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (ValidateLimit(limit) is { IsSuccess: false } v) return Result.Fail<PagedResult<MapItemDto>>(v.Error!.Code, v.Error.SafeMessage);
        if (!TryDecodeCursor(cursor, out _)) return Validation<PagedResult<MapItemDto>>("cursor が不正です。");

        var (items, next) = await _facilities.SearchAsync(kind, bbox, BranchFilter(ctx.Value!), filter, cursor, limit + 1, ct).ConfigureAwait(false);
        var page = items.Count > limit ? items.Take(limit).ToList() : items;
        var missing = page.Count(x => x.Location is null);
        var dtos = page.Select(f => new MapItemDto(
            f.Id, kind.ToString().ToLowerInvariant(), f.Name, f.Capacity?.ToString(), f.Location, null, f.BranchId, null, !CanAmount(ctx.Value!)))
            .ToList();
        return Result.Ok(new PagedResult<MapItemDto>(dtos, items.Count > limit ? next : null, Clock.UtcNow, missing));
    }
}

/// <summary>B01 見積物件マップ.</summary>
public sealed class EstimateQueryService : ServiceBase, IEstimateQuery
{
    private readonly IEstimateRepository _estimates;
    private readonly IProjectRepository _projects;
    private readonly IBuildingRepository _buildings;

    public EstimateQueryService(ICurrentUserAccessor users, IClock clock,
        IEstimateRepository estimates, IProjectRepository projects, IBuildingRepository buildings)
        : base(users, clock)
    {
        _estimates = estimates;
        _projects = projects;
        _buildings = buildings;
    }

    public async Task<Result<PagedResult<EstimateDto>>> SearchAsync(
        Bbox? bbox, bool onlyApproved, string? cursor, int limit, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<PagedResult<EstimateDto>>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.MapRead) is { } err) return Result.Fail<PagedResult<EstimateDto>>(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (ValidateLimit(limit) is { IsSuccess: false } v) return Result.Fail<PagedResult<EstimateDto>>(v.Error!.Code, v.Error.SafeMessage);
        if (!TryDecodeCursor(cursor, out _)) return Validation<PagedResult<EstimateDto>>("cursor が不正です。");

        var (items, next) = await _estimates.SearchAsync(bbox, onlyApproved, BranchFilter(ctx.Value!), cursor, limit + 1, ct).ConfigureAwait(false);
        var page = items.Count > limit ? items.Take(limit).ToList() : items;
        var omit = !CanAmount(ctx.Value!);
        var dtos = new List<EstimateDto>(page.Count);
        foreach (var e in page)
        {
            var maxRev = await _estimates.FindMaxRevisionAsync(e.ProjectId, ct).ConfigureAwait(false);
            dtos.Add(ToDto(e, maxRev, omit));
        }
        return Result.Ok(new PagedResult<EstimateDto>(dtos, items.Count > limit ? next : null, Clock.UtcNow, 0));
    }

    public async Task<Result<EstimateDto>> GetLatestAsync(Guid projectId, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<EstimateDto>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.MapRead) is { } err) return Result.Fail<EstimateDto>(err.Code, err.SafeMessage, false, err.CorrelationId);
        var p = await _projects.FindByIdAsync(projectId, ct).ConfigureAwait(false);
        if (p is null) return Result.Fail<EstimateDto>(ErrorCode.NotFound, "案件が見つかりません。");
        if (!CanBranch(ctx.Value!, p.BranchId))
            return Result.Fail<EstimateDto>(ErrorCode.Forbidden, "この支店の案件を参照する権限がありません。");

        var e = await _estimates.FindLatestApprovedAsync(projectId, ct).ConfigureAwait(false);
        if (e is null) return Result.Fail<EstimateDto>(ErrorCode.NotFound, "承認済み見積がありません。");
        var maxRev = await _estimates.FindMaxRevisionAsync(projectId, ct).ConfigureAwait(false);
        return Result.Ok(ToDto(e, maxRev, !CanAmount(ctx.Value!)));
    }

    private static EstimateDto ToDto(Estimate e, int maxRev, bool omit) => new(
        e.Id, e.ProjectId, e.Revision, e.Status.ToString(),
        omit ? null : e.AmountYen, omit ? null : e.CostYen, e.ApprovedAt,
        e.Status == EstimateStatus.Approved && e.Revision == maxRev, omit);
}

/// <summary>D01 受注物件 / D04 受注残 / D06 納期.</summary>
public sealed class OrderQueryService : ServiceBase, IOrderQuery
{
    private readonly IOrderRepository _orders;

    public OrderQueryService(ICurrentUserAccessor users, IClock clock, IOrderRepository orders)
        : base(users, clock) => _orders = orders;

    public async Task<Result<PagedResult<OrderDto>>> SearchAsync(
        Bbox? bbox, string? status, DateOnly? dueBefore, string? cursor, int limit, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<PagedResult<OrderDto>>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.MapRead) is { } err) return Result.Fail<PagedResult<OrderDto>>(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (ValidateLimit(limit) is { IsSuccess: false } v) return Result.Fail<PagedResult<OrderDto>>(v.Error!.Code, v.Error.SafeMessage);
        if (!TryDecodeCursor(cursor, out _)) return Validation<PagedResult<OrderDto>>("cursor が不正です。");

        var (items, next) = await _orders.SearchAsync(bbox, status, dueBefore, BranchFilter(ctx.Value!), cursor, limit + 1, ct).ConfigureAwait(false);
        var page = items.Count > limit ? items.Take(limit).ToList() : items;
        var omit = !CanAmount(ctx.Value!);
        var dtos = page.Select(o => new OrderDto(
            o.Id, o.ProjectId, o.LineKey, o.Status.ToString(),
            omit ? null : o.AmountYen, o.DueDate, o.Status == OrderStatus.Cancelled, omit)).ToList();
        return Result.Ok(new PagedResult<OrderDto>(dtos, items.Count > limit ? next : null, Clock.UtcNow, 0));
    }

    public async Task<Result<long>> GetOrderBacklogYenAsync(Guid projectId, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<long>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.AmountRead) is { } err) return Result.Fail<long>(err.Code, err.SafeMessage, false, err.CorrelationId);
        var sum = await _orders.SumBacklogYenAsync(projectId, ct).ConfigureAwait(false);
        return Result.Ok(sum);
    }
}

/// <summary>H01 請求物件 / H02 未請求 / H03 未回収金額 / H04 入金遅延.</summary>
public sealed class InvoiceQueryService : ServiceBase, IInvoiceQuery
{
    private readonly IInvoiceRepository _invoices;

    public InvoiceQueryService(ICurrentUserAccessor users, IClock clock, IInvoiceRepository invoices)
        : base(users, clock) => _invoices = invoices;

    public async Task<Result<PagedResult<InvoiceDto>>> SearchAsync(
        Bbox? bbox, string? status, DateOnly? dueBefore, string? cursor, int limit, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<PagedResult<InvoiceDto>>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.MapRead) is { } err) return Result.Fail<PagedResult<InvoiceDto>>(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (ValidateLimit(limit) is { IsSuccess: false } v) return Result.Fail<PagedResult<InvoiceDto>>(v.Error!.Code, v.Error.SafeMessage);
        if (!TryDecodeCursor(cursor, out _)) return Validation<PagedResult<InvoiceDto>>("cursor が不正です。");

        var (items, next) = await _invoices.SearchAsync(bbox, status, dueBefore, BranchFilter(ctx.Value!), cursor, limit + 1, ct).ConfigureAwait(false);
        var page = items.Count > limit ? items.Take(limit).ToList() : items;
        var omit = !CanAmount(ctx.Value!);
        var dtos = page.Select(x => new InvoiceDto(
            x.Invoice.Id, x.Invoice.CustomerId, x.Invoice.ProjectId, x.Invoice.IssuedOn, x.Invoice.DueOn,
            x.Invoice.Status.ToString(), omit ? null : x.Invoice.AmountYen, omit ? null : x.OutstandingYen, omit)).ToList();
        return Result.Ok(new PagedResult<InvoiceDto>(dtos, items.Count > limit ? next : null, Clock.UtcNow, 0));
    }
}
