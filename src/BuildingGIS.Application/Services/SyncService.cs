using BuildingGIS.Application.Ports;
using BuildingGIS.Contracts;
using BuildingGIS.Domain.Common;
using BuildingGIS.Domain.Entities;

namespace BuildingGIS.Application.Services;

/// <summary>基幹読取同期（P1-03）。読取専用・書戻しなし。単一TX upsert + 監査 + チェックポイント。</summary>
public sealed class SyncService : ServiceBase, ISyncService
{
    private readonly ISyncRepository _sync;
    private readonly IKikanSourceAdapter _adapter;
    private readonly IWriteQueue _writes;
    private readonly IWriteCommands _commands;
    private readonly IRecordMapper _mapper;

    public SyncService(ICurrentUserAccessor users, IClock clock,
        ISyncRepository sync, IKikanSourceAdapter adapter, IWriteQueue writes, IWriteCommands commands, IRecordMapper mapper)
        : base(users, clock)
    {
        _sync = sync;
        _adapter = adapter;
        _writes = writes;
        _commands = commands;
        _mapper = mapper;
    }

    public async Task<Result<SyncStatusDto>> GetStatusAsync(string sourceSystem, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<SyncStatusDto>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.MapRead) is { } err) return Result.Fail<SyncStatusDto>(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (string.IsNullOrWhiteSpace(sourceSystem)) return Validation<SyncStatusDto>("sourceSystem が空です。");

        var s = await _sync.GetStatusAsync(sourceSystem, ct).ConfigureAwait(false);
        return Result.Ok(s is null
            ? new SyncStatusDto(sourceSystem, null, null, 0, null)
            : new SyncStatusDto(s.SourceSystem, s.LastSuccessAt, s.LastStatus, s.AppliedCount, s.ErrorCode));
    }

    public async Task<Result> RunAsync(string sourceSystem, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail(ctx.Error!.Code, ctx.Error.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.Import) is { } err) return Result.Fail(err.Code, err.SafeMessage, false, err.CorrelationId);
        if (string.IsNullOrWhiteSpace(sourceSystem)) return Result.Fail(ErrorCode.Validation, "sourceSystem が空です。");

        var status = await _sync.GetStatusAsync(sourceSystem, ct).ConfigureAwait(false);
        var runId = Guid.NewGuid();
        var cursor = status?.LastSuccessAt?.UtcDateTime.ToString("O") ?? "";

        var result = await _writes.EnqueueAsync(async (w, wct) =>
        {
            await _commands.StartSyncRunAsync(w, runId, sourceSystem, Clock.UtcNow, wct).ConfigureAwait(false);
            long applied = 0;
            DateTimeOffset maxUpdated = DateTimeOffset.MinValue;
            try
            {
                await foreach (var record in _adapter.ReadAllAsync(sourceSystem, wct).ConfigureAwait(false))
                {
                    wct.ThrowIfCancellationRequested();
                    var upsert = _mapper.Map(record);
                    if (upsert is null) continue;
                    await _commands.UpsertAsync(w, upsert, wct).ConfigureAwait(false);
                    applied++;
                    if (record.UpdatedAt > maxUpdated) maxUpdated = record.UpdatedAt;
                }
                var newCursor = maxUpdated > DateTimeOffset.MinValue ? maxUpdated.UtcDateTime.ToString("O") : cursor;
                await _commands.UpdateSyncCheckpointAsync(w, sourceSystem, newCursor, Clock.UtcNow, wct).ConfigureAwait(false);
                await _commands.FinishSyncRunAsync(w, runId, "success", applied, null, Clock.UtcNow, wct).ConfigureAwait(false);
                await _commands.InsertAuditAsync(w, new AuditEvent
                {
                    Id = Guid.NewGuid(), Actor = ctx.Value!.DisplayName, Action = "sync.run",
                    ResourceId = sourceSystem, Scope = Scopes.Import, Result = "ok",
                    CorrelationId = runId.ToString("N"), EventAt = Clock.UtcNow,
                }, wct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                await _commands.FinishSyncRunAsync(w, runId, "failed", applied, "sync_error", Clock.UtcNow, wct).ConfigureAwait(false);
                return Result.Fail(ErrorCode.ExternalUnavailable, "同期に失敗しました。", retryable: true, ex.Message);
            }
            return Result.Ok();
        }, ct).ConfigureAwait(false);
        return result;
    }
}
