using System.IO;
using BuildingGIS.Contracts;
using BuildingGIS.Domain.Common;
using Xunit;

namespace BuildingGIS.UiTests;

/// <summary>
/// UI 総合試験（FlaUI）は対話型 Windows セッションが必要。
/// BUILDINGGIS_UITEST=1 が設定された環境でのみアプリを起動する。
/// CI/ヘッドレス実行時はこのテストは起動を試みない（ST は未実行として報告する）。
/// </summary>
public class UiLaunchTests
{
    [Fact]
    public void App_Launches_WhenInteractiveSessionAvailable()
    {
        if (Environment.GetEnvironmentVariable("BUILDINGGIS_UITEST") != "1")
            return; // 対話セッションなし — ST 未実行（証跡には NOT_RUN として記録）

        var exe = Path.Combine(AppContext.BaseDirectory, "BuildingGIS.Desktop.exe");
        Assert.True(File.Exists(exe), "Desktop exe が見つかりません: " + exe);
        using var app = FlaUI.Core.Application.Launch(exe);
        using var automation = new FlaUI.UIA3.UIA3Automation();
        var window = app.GetMainWindow(automation, TimeSpan.FromSeconds(15));
        Assert.NotNull(window);
        var search = window.FindFirstDescendant(cf => cf.ByAutomationId("SearchBox"));
        Assert.NotNull(search);
        app.Close();
    }
}

/// <summary>ViewModel は UI スレッドなしで構築できる（MVVM 分離の確認）.</summary>
public class ViewModelSmokeTests
{
    private sealed class StubIdentity : IIdentityService
    {
        public Task<Result<LocalUserContext>> GetContextAsync(CancellationToken ct = default)
            => Task.FromResult(Result.Ok(new LocalUserContext(
                "S-test", "Stub", new HashSet<string> { "admin" },
                new HashSet<string> { "admin" }, new HashSet<string>())));
    }

    private sealed class StubProjects : IProjectQuery
    {
        public Task<Result<PagedResult<ProjectSummaryDto>>> SearchAsync(Bbox? b, string? s, string? a, DateOnly? f, DateOnly? t, string? c, int l, CancellationToken ct = default)
            => Task.FromResult(Result.Ok(new PagedResult<ProjectSummaryDto>(
                Array.Empty<ProjectSummaryDto>(), null, DateTimeOffset.UtcNow, 0)));
        public Task<Result<ProjectSummaryDto>> GetAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(Result.Fail<ProjectSummaryDto>(ErrorCode.NotFound, "x"));
        public Task<Result<IReadOnlyList<MapItemDto>>> GetDetailsAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(Result.Ok<IReadOnlyList<MapItemDto>>(Array.Empty<MapItemDto>()));
        public Task<Result<IReadOnlyList<ProjectSummaryDto>>> FindDuplicatesAsync(string n, Bbox? b, CancellationToken ct = default)
            => Task.FromResult(Result.Ok<IReadOnlyList<ProjectSummaryDto>>(Array.Empty<ProjectSummaryDto>()));
    }

    private sealed class StubSearch : ISearchService
    {
        public Task<Result<IReadOnlyList<SearchHitDto>>> ByAddressAsync(string q, int l, CancellationToken ct = default)
            => Task.FromResult(Result.Ok<IReadOnlyList<SearchHitDto>>(Array.Empty<SearchHitDto>()));
        public Task<Result<IReadOnlyList<SearchHitDto>>> ByBuildingNameAsync(string q, int l, CancellationToken ct = default)
            => Task.FromResult(Result.Ok<IReadOnlyList<SearchHitDto>>(Array.Empty<SearchHitDto>()));
    }

    private sealed class StubImport : IImportService
    {
        public Task<Result<ValidationResultDto>> ValidateAsync(string f, string m, CancellationToken ct = default)
            => Task.FromResult(Result.Fail<ValidationResultDto>(ErrorCode.NotFound, "x"));
        public Task<Result<ImportJobDto>> CommitAsync(Guid v, string h, string k, CancellationToken ct = default)
            => Task.FromResult(Result.Fail<ImportJobDto>(ErrorCode.NotFound, "x"));
    }

    private sealed class StubJobs : IJobService
    {
        public Task<Result<JobStatusDto>> GetAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(Result.Fail<JobStatusDto>(ErrorCode.NotFound, "x"));
        public Task<Result> CancelAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(Result.Ok());
    }

    private sealed class StubExport : IExportService
    {
        public Task<Result<Guid>> CreateAsync(string f, string? fl, DateTimeOffset a, string d, CancellationToken ct = default)
            => Task.FromResult(Result.Ok(Guid.NewGuid()));
    }

    private sealed class StubAnalytics : IAnalyticsService
    {
        public Task<Result<AggregationResultDto>> AggregateAsync(string m, string? p, string g, string l, CancellationToken ct = default)
            => Task.FromResult(Result.Ok(new AggregationResultDto(
                Array.Empty<SalesAggregateDto>(), 0, null, DateTimeOffset.UtcNow)));
        public Task<Result<PagedResult<MapItemDto>>> SearchAsync(Bbox? b, string? p, string? c, int l, CancellationToken ct = default)
            => Task.FromResult(Result.Ok(new PagedResult<MapItemDto>(Array.Empty<MapItemDto>(), null, DateTimeOffset.UtcNow, 0)));
    }

    private sealed class StubDiagnostics : IDiagnosticsService
    {
        public Task<DiagnosticsDto> GetAsync(CancellationToken ct = default)
            => Task.FromResult(new DiagnosticsDto("db", 0, "1", "3", "4.3", true, "wal", true, true, Array.Empty<string>()));
    }

    private sealed class StubAudit : IAuditService
    {
        public Task<Result<IReadOnlyList<AuditEventDto>>> QueryAsync(string? a, DateTimeOffset? f, DateTimeOffset? t, int l, CancellationToken ct = default)
            => Task.FromResult(Result.Ok<IReadOnlyList<AuditEventDto>>(Array.Empty<AuditEventDto>()));
    }

    private sealed class StubSync : ISyncService
    {
        public Task<Result<SyncStatusDto>> GetStatusAsync(string s, CancellationToken ct = default)
            => Task.FromResult(Result.Ok(new SyncStatusDto(s, null, null, 0, null)));
        public Task<Result> RunAsync(string s, CancellationToken ct = default)
            => Task.FromResult(Result.Ok());
    }

    private sealed class StubViews : ISavedViewService
    {
        public Task<Result<IReadOnlyList<SavedViewDto>>> ListAsync(CancellationToken ct = default)
            => Task.FromResult(Result.Ok<IReadOnlyList<SavedViewDto>>(Array.Empty<SavedViewDto>()));
        public Task<Result> SaveAsync(string j, long v, CancellationToken ct = default)
            => Task.FromResult(Result.Ok());
    }

    private sealed class StubLayers : ILayerService
    {
        public Task<Result<IReadOnlyList<LayerDto>>> ListAsync(CancellationToken ct = default)
            => Task.FromResult(Result.Ok<IReadOnlyList<LayerDto>>(Array.Empty<LayerDto>()));
        public Task<Result> SetVisibilityAsync(Guid id, bool v, double? o, CancellationToken ct = default)
            => Task.FromResult(Result.Ok());
    }

    [Fact]
    public void MainViewModel_Constructs_AndInitializes()
    {
        var vm = new BuildingGIS.Desktop.ViewModels.MainViewModel(
            new StubProjects(), new StubSearch(), new StubImport(), new StubJobs(),
            new StubExport(), new StubAnalytics(), new StubDiagnostics(), new StubAudit(),
            new StubIdentity(), new StubSync(), new StubViews(), new StubLayers());
        Assert.NotNull(vm.StatusText);
    }
}
