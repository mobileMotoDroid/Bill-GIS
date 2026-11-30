using System.Data.Common;
using System.Threading.Channels;
using BuildingGIS.Application.Ports;
using BuildingGIS.Domain.Common;
using Microsoft.Data.Sqlite;

namespace BuildingGIS.Infrastructure.Persistence;

/// <summary>
/// Single bounded write queue (docs/05, 07): all mutations go through one consumer
/// that holds a named OS mutex keyed by the DB path (blocks a second app process)
/// and wraps each job in a BEGIN IMMEDIATE transaction. Queue full → BUSY error.
/// </summary>
public sealed class SqliteWriteQueue : IWriteQueue, IAsyncDisposable
{
    private sealed class Job
    {
        public required Func<IWriteContext, CancellationToken, Task<Result<object?>>> Work;
        public required TaskCompletionSource<Result<object?>> Tcs;
        public CancellationToken Ct;
    }

    private sealed class WriteContext : IWriteContext
    {
        public required DbConnection Connection { get; init; }
        public required DbTransaction Transaction { get; init; }
    }

    private readonly SqliteConnectionFactory _factory;
    private readonly Channel<Job> _channel;
    private readonly Task _worker;
    private readonly Mutex _mutex;
    private bool _mutexHeld;

    public SqliteWriteQueue(SqliteConnectionFactory factory, int capacity)
    {
        _factory = factory;
        _channel = Channel.CreateBounded<Job>(new BoundedChannelOptions(Math.Max(1, capacity))
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
        });
        // Per-DB-path named mutex: two app processes on the same DB file serialize writes.
        var key = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(factory.DbPath))))[..32];
        _mutex = new Mutex(false, $"Local\\BuildingGIS-db-{key}");
        _worker = Task.Run(RunAsync);
    }

    public Task<Result<T>> EnqueueAsync<T>(Func<IWriteContext, CancellationToken, Task<Result<T>>> work, CancellationToken ct = default)
    {
        var tcs = new TaskCompletionSource<Result<object?>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var job = new Job
        {
            Work = async (w, c) =>
            {
                var r = await work(w, c).ConfigureAwait(false);
                return r.IsSuccess
                    ? Result.Ok<object?>(r.Value)
                    : Result.Fail<object?>(r.Error!.Code, r.Error.SafeMessage, r.Error.Retryable, r.Error.CorrelationId);
            },
            Tcs = tcs,
            Ct = ct,
        };
        if (!_channel.Writer.TryWrite(job))
            return Task.FromResult(Result.Fail<T>(ErrorCode.Busy, "書込キューが満杯です。", retryable: true));
        return AwaitJob<T>(tcs);
    }

    public Task<Result> EnqueueAsync(Func<IWriteContext, CancellationToken, Task<Result>> work, CancellationToken ct = default)
    {
        var tcs = new TaskCompletionSource<Result<object?>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var job = new Job
        {
            Work = async (w, c) =>
            {
                var r = await work(w, c).ConfigureAwait(false);
                return r.IsSuccess
                    ? Result.Ok<object?>(null)
                    : Result.Fail<object?>(r.Error!.Code, r.Error.SafeMessage, r.Error.Retryable, r.Error.CorrelationId);
            },
            Tcs = tcs,
            Ct = ct,
        };
        if (!_channel.Writer.TryWrite(job))
            return Task.FromResult(Result.Fail(ErrorCode.Busy, "書込キューが満杯です。", retryable: true));
        return AwaitNonGenericAsync(tcs);
    }

    private static async Task<Result> AwaitNonGenericAsync(TaskCompletionSource<Result<object?>> tcs)
    {
        var r = await tcs.Task.ConfigureAwait(false);
        return r.IsSuccess ? Result.Ok()
            : Result.Fail(r.Error!.Code, r.Error.SafeMessage, r.Error.Retryable, r.Error.CorrelationId);
    }

    private static async Task<Result<T>> AwaitJob<T>(TaskCompletionSource<Result<object?>> tcs)
    {
        var r = await tcs.Task.ConfigureAwait(false);
        return r.IsSuccess ? Result.Ok((T)r.Value!) : Result.Fail<T>(r.Error!.Code, r.Error.SafeMessage, r.Error.Retryable, r.Error.CorrelationId);
    }

    private async Task RunAsync()
    {
        // Hold the mutex for the lifetime of the worker: serializes writers across processes.
        _mutex.WaitOne();
        _mutexHeld = true;
        try
        {
            SqliteConnection? conn = null;
            try
            {
                var opened = await _factory.OpenWriteAsync(CancellationToken.None).ConfigureAwait(false);
                if (!opened.IsSuccess)
                {
                    DrainAll(opened.Error!);
                    return;
                }
                conn = (SqliteConnection)opened.Value!.Connection;

                await foreach (var job in _channel.Reader.ReadAllAsync().ConfigureAwait(false))
                {
                    if (job.Ct.IsCancellationRequested)
                    {
                        job.Tcs.TrySetResult(Result.Fail<object?>(ErrorCode.Cancelled, "キャンセルされました。"));
                        continue;
                    }
                    try
                    {
                        // BEGIN IMMEDIATE: fail fast if another writer holds the DB.
                        await using var tx = (DbTransaction)conn.BeginTransaction(deferred: false);
                        var ctx = new WriteContext { Connection = conn, Transaction = tx };
                        var result = await job.Work(ctx, job.Ct).ConfigureAwait(false);
                        if (result.IsSuccess)
                            await tx.CommitAsync(job.Ct).ConfigureAwait(false);
                        else
                            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                        job.Tcs.TrySetResult(result);
                    }
                    catch (Exception ex)
                    {
                        job.Tcs.TrySetResult(Result.Fail<object?>(ErrorCode.Busy,
                            ex is SqliteException se && se.SqliteErrorCode == 5
                                ? "データベースがロックされています。" : "書込処理に失敗しました。",
                            retryable: true, ex.Message));
                    }
                }
            }
            finally
            {
                if (conn is not null) await conn.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            if (_mutexHeld) { _mutex.ReleaseMutex(); _mutexHeld = false; }
        }
    }

    private void DrainAll(Error err)
    {
        while (_channel.Reader.TryRead(out var job))
            job.Tcs.TrySetResult(Result.Fail<object?>(err.Code, err.SafeMessage, err.Retryable, err.CorrelationId));
    }

    public async ValueTask DisposeAsync()
    {
        _channel.Writer.TryComplete();
        try { await _worker.ConfigureAwait(false); } catch { }
        _mutex.Dispose();
    }
}
