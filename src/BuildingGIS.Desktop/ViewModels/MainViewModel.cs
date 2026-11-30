using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using BuildingGIS.Contracts;
using BuildingGIS.Domain.Common;

namespace BuildingGIS.Desktop.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly IProjectQuery _projects;
    private readonly ISearchService _search;
    private readonly IImportService _import;
    private readonly IJobService _jobs;
    private readonly IExportService _export;
    private readonly IAnalyticsService _analytics;
    private readonly IDiagnosticsService _diagnostics;
    private readonly IAuditService _audit;
    private readonly IIdentityService _identity;
    private readonly ISyncService _sync;
    private readonly ISavedViewService _savedViews;
    private readonly ILayerService _layers;

    public MainViewModel(IProjectQuery projects, ISearchService search, IImportService import,
        IJobService jobs, IExportService export, IAnalyticsService analytics,
        IDiagnosticsService diagnostics, IAuditService audit, IIdentityService identity,
        ISyncService sync, ISavedViewService savedViews, ILayerService layers)
    {
        _projects = projects; _search = search; _import = import; _jobs = jobs;
        _export = export; _analytics = analytics; _diagnostics = diagnostics; _audit = audit;
        _identity = identity; _sync = sync; _savedViews = savedViews; _layers = layers;
        _ = InitializeAsync();
    }

    // ---- shared state ----
    [ObservableProperty] private string _statusText = "準備中…";
    [ObservableProperty] private string _userText = "";
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string? _nextCursor;

    public ObservableCollection<ProjectSummaryDto> ProjectItems { get; } = new();
    public ObservableCollection<SearchHitDto> SearchHits { get; } = new();
    public ObservableCollection<LayerDto> LayerItems { get; } = new();

    /// <summary>Raised when map points should be refreshed. Args: (lon,lat,label) list.</summary>
    public event Action<IReadOnlyList<(double Lon, double Lat, string Label)>>? MapRefreshRequested;

    private async Task InitializeAsync()
    {
        var id = await _identity.GetContextAsync();
        UserText = id.Value is { Sid.Length: > 0 } u
            ? $"{u.DisplayName} ({string.Join(",", u.Roles)})"
            : "権限なし（ローカル利用者未設定）";
        var layers = await _layers.ListAsync();
        if (layers.IsSuccess && layers.Value is not null)
            foreach (var l in layers.Value) LayerItems.Add(l);
        await RefreshProjectsAsync();
    }

    [RelayCommand]
    private async Task RefreshProjectsAsync()
    {
        StatusText = "読込中…";
        var r = await _projects.SearchAsync(null, null, null, null, null, null, 200);
        if (!r.IsSuccess)
        {
            StatusText = "エラー: " + r.Error!.SafeMessage;
            return;
        }
        ProjectItems.Clear();
        var points = new List<(double, double, string)>();
        foreach (var p in r.Value!.Items)
        {
            ProjectItems.Add(p);
            if (p.Location is { } loc) points.Add((loc.Lon, loc.Lat, p.Name));
        }
        NextCursor = r.Value.NextCursor;
        MapRefreshRequested?.Invoke(points);
        StatusText = $"プロジェクト {ProjectItems.Count} 件" +
            (r.Value.MissingLocationCount > 0 ? $"（位置未設定 {r.Value.MissingLocationCount} 件）" : "");
    }

    [RelayCommand]
    private async Task SearchAsync()
    {
        if (string.IsNullOrWhiteSpace(SearchText)) return;
        var r = await _search.ByBuildingNameAsync(SearchText, 50);
        SearchHits.Clear();
        if (!r.IsSuccess) { StatusText = "エラー: " + r.Error!.SafeMessage; return; }
        var points = new List<(double, double, string)>();
        foreach (var h in r.Value!)
        {
            SearchHits.Add(h);
            if (h.Location is { } loc) points.Add((loc.Lon, loc.Lat, h.Label));
        }
        if (points.Count > 0) MapRefreshRequested?.Invoke(points);
        StatusText = $"検索ヒット {SearchHits.Count} 件";
    }

    // ---- import ----
    [ObservableProperty] private string _importPath = "";
    [ObservableProperty] private string _importMapping = "buildings";
    [ObservableProperty] private string _importResult = "";
    private Guid _validationId;
    private string _fileHash = "";

    [RelayCommand]
    private async Task ValidateImportAsync()
    {
        var r = await _import.ValidateAsync(ImportPath, ImportMapping);
        if (!r.IsSuccess) { ImportResult = "検証失敗: " + r.Error!.SafeMessage; return; }
        _validationId = r.Value!.ValidationId;
        _fileHash = r.Value.FileHash;
        ImportResult = $"検証OK: {r.Value.ValidRows}/{r.Value.TotalRows} 行" +
            (r.Value.RowErrors.Count > 0 ? "\n" + string.Join("\n", r.Value.RowErrors.Take(10)) : "");
    }

    [RelayCommand]
    private async Task CommitImportAsync()
    {
        if (_validationId == Guid.Empty) { ImportResult = "先に検証を実行してください。"; return; }
        var key = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(_validationId + _fileHash)))[..32];
        var r = await _import.CommitAsync(_validationId, _fileHash, key);
        ImportResult = r.IsSuccess
            ? $"取込完了: job={r.Value!.JobId} applied={r.Value.Applied} quarantined={r.Value.Quarantined}"
            : "取込失敗: " + r.Error!.SafeMessage;
        if (r.IsSuccess) await RefreshProjectsAsync();
    }

    // ---- sync ----
    [ObservableProperty] private string _syncStatus = "";

    [RelayCommand]
    private async Task RunSyncAsync()
    {
        var r = await _sync.RunAsync("kikan");
        SyncStatus = r.IsSuccess ? "同期完了" : "同期失敗: " + r.Error!.SafeMessage;
        var st = await _sync.GetStatusAsync("kikan");
        if (st.IsSuccess && st.Value is { } s)
            SyncStatus += $"（applied={s.AppliedCount} last={s.LastSuccessAt}）";
        if (r.IsSuccess) await RefreshProjectsAsync();
    }

    // ---- analytics ----
    public ObservableCollection<SalesAggregateDto> AggregateItems { get; } = new();
    [ObservableProperty] private string _aggregateSummary = "";
    [ObservableProperty] private string _locationBasis = "site";

    [RelayCommand]
    private async Task RunAggregateAsync()
    {
        var r = await _analytics.AggregateAsync("sales", null, "region", LocationBasis);
        AggregateItems.Clear();
        if (!r.IsSuccess) { AggregateSummary = "エラー: " + r.Error!.SafeMessage; return; }
        foreach (var b in r.Value!.Buckets) AggregateItems.Add(b);
        AggregateSummary = $"合計 {r.Value.TotalYen:#,0} 円 / バケット {r.Value.Buckets.Count} 件" +
            (r.Value.UnknownBucketTotalYen is { } u ? $" / 位置不明 {u:#,0} 円" : "");
    }

    // ---- diagnostics ----
    [ObservableProperty] private DiagnosticsDto? _diagnosticsData;

    [RelayCommand]
    private async Task LoadDiagnosticsAsync()
    {
        DiagnosticsData = await _diagnostics.GetAsync();
    }

    // ---- audit ----
    public ObservableCollection<AuditEventDto> AuditItems { get; } = new();

    [RelayCommand]
    private async Task LoadAuditAsync()
    {
        var r = await _audit.QueryAsync(null, null, null, 200);
        AuditItems.Clear();
        if (!r.IsSuccess) { StatusText = "監査ログ: " + r.Error!.SafeMessage; return; }
        foreach (var a in r.Value!) AuditItems.Add(a);
    }

    // ---- export ----
    [ObservableProperty] private string _exportPath = "";
    [ObservableProperty] private string _exportFormat = "csv";
    [ObservableProperty] private string _exportResult = "";

    [RelayCommand]
    private async Task RunExportAsync()
    {
        if (string.IsNullOrWhiteSpace(ExportPath)) { ExportResult = "出力先パスを指定してください。"; return; }
        var r = await _export.CreateAsync(ExportFormat, null, DateTimeOffset.UtcNow, ExportPath);
        ExportResult = r.IsSuccess ? $"出力完了: job={r.Value}" : "出力失敗: " + r.Error!.SafeMessage;
    }
}
