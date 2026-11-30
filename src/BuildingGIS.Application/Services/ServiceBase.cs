using System.Text;
using BuildingGIS.Application.Ports;
using BuildingGIS.Contracts;
using BuildingGIS.Domain.Common;

namespace BuildingGIS.Application.Services;

public abstract class ServiceBase
{
    private readonly ICurrentUserAccessor _users;
    private readonly IClock _clock;

    protected ServiceBase(ICurrentUserAccessor users, IClock clock)
    {
        _users = users;
        _clock = clock;
    }

    protected IClock Clock => _clock;

    protected async Task<Result<LocalUserContextSnapshot>> CtxAsync(CancellationToken ct)
    {
        var ctx = await _users.GetAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(ctx.Sid))
            return Result.Fail<LocalUserContextSnapshot>(ErrorCode.Forbidden, "ローカル利用者権限が未設定です。");
        return Result.Ok(ctx);
    }

    protected static Error? Require(LocalUserContextSnapshot ctx, string scope)
        => ctx.UserScopes.Contains(scope) || ctx.UserScopes.Contains(Scopes.Admin)
            ? null
            : new Error(ErrorCode.Forbidden, Guid.NewGuid().ToString("N"), false, "この操作の権限がありません。");

    protected static bool CanBranch(LocalUserContextSnapshot ctx, string branchId)
        => ctx.Roles.Contains("admin") || ctx.BranchIds.Contains(branchId);

    /// <summary>Null when caller lacks branch access (already filtered in queries).</summary>
    protected static IReadOnlySet<string>? BranchFilter(LocalUserContextSnapshot ctx)
        => ctx.Roles.Contains("admin") ? null : ctx.BranchIds;

    protected static bool CanAmount(LocalUserContextSnapshot ctx) => ctx.UserScopes.Contains(Scopes.AmountRead);

    protected static Result<T> Validation<T>(string msg) => Result.Fail<T>(ErrorCode.Validation, msg);

    protected static Result ValidateLimit(int limit)
        => limit is >= 1 and <= 1000 ? Result.Ok() : Result.Fail(ErrorCode.Validation, "limit は 1〜1000 です。");

    protected static string? EncodeCursor(long rowid)
        => rowid <= 0 ? null : Convert.ToBase64String(Encoding.UTF8.GetBytes(rowid.ToString()));

    protected static bool TryDecodeCursor(string? cursor, out long rowid)
    {
        rowid = 0;
        if (string.IsNullOrEmpty(cursor)) return true;
        try
        {
            return long.TryParse(Encoding.UTF8.GetString(Convert.FromBase64String(cursor)), out rowid);
        }
        catch (FormatException) { return false; }
    }
}
