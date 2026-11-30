using BuildingGIS.Application.Ports;
using BuildingGIS.Contracts;
using BuildingGIS.Domain.Common;

namespace BuildingGIS.Application.Services;

/// <summary>Import job status query.</summary>
public sealed class JobService : ServiceBase, IJobService
{
    private readonly IImportJobRepository _jobs;

    public JobService(ICurrentUserAccessor users, IClock clock, IImportJobRepository jobs)
        : base(users, clock) => _jobs = jobs;

    public async Task<Result<JobStatusDto>> GetAsync(Guid jobId, CancellationToken ct = default)
    {
        var ctx = await CtxAsync(ct).ConfigureAwait(false);
        if (!ctx.IsSuccess) return Result.Fail<JobStatusDto>(ErrorCode.Forbidden, ctx.Error!.SafeMessage, false, ctx.Error.CorrelationId);
        if (Require(ctx.Value!, Scopes.Import) is { } err) return Result.Fail<JobStatusDto>(err.Code, err.SafeMessage, false, err.CorrelationId);
        var job = await _jobs.FindJobAsync(jobId, ct).ConfigureAwait(false);
        if (job is null) return Result.Fail<JobStatusDto>(ErrorCode.NotFound, "ジョブが見つかりません。");
        return Result.Ok(new JobStatusDto(job.JobId, job.Status, null,
            $"applied={job.Applied} quarantined={job.Quarantined}"));
    }

    public Task<Result> CancelAsync(Guid jobId, CancellationToken ct = default)
        => Task.FromResult(Result.Fail(ErrorCode.Cancelled, "Phase 1 ではジョブのキャンセルに未対応です。"));
}
