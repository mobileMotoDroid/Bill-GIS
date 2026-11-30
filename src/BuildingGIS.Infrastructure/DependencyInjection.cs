using BuildingGIS.Application.Ports;
using BuildingGIS.Application.Services;
using BuildingGIS.Contracts;
using BuildingGIS.Infrastructure.Persistence;
using BuildingGIS.Infrastructure.Runtime;
using Microsoft.Extensions.DependencyInjection;

namespace BuildingGIS.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// Registers the whole stack: options → factory → write queue → repositories →
    /// application services. Call <see cref="InitializeDatabaseAsync"/> once at startup.
    /// </summary>
    public static IServiceCollection AddBuildingGis(this IServiceCollection services, SqliteOptions options,
        string? fixtureDirectory = null)
    {
        services.AddSingleton(options);
        services.AddSingleton<SqliteConnectionFactory>();
        services.AddSingleton<SqliteWriteQueue>(sp =>
            new SqliteWriteQueue(sp.GetRequiredService<SqliteConnectionFactory>(), options.WriteQueueCapacity));
        services.AddSingleton<IWriteQueue>(sp => sp.GetRequiredService<SqliteWriteQueue>());
        services.AddSingleton<IWriteCommands, WriteCommands>();

        // repositories
        services.AddSingleton<IBuildingRepository, BuildingRepository>();
        services.AddSingleton<IProjectRepository, ProjectRepository>();
        services.AddSingleton<IPartyRepository, PartyRepository>();
        services.AddSingleton<IFacilityRepository, FacilityRepository>();
        services.AddSingleton<IEstimateRepository, EstimateRepository>();
        services.AddSingleton<IOrderRepository, OrderRepository>();
        services.AddSingleton<IInvoiceRepository, InvoiceRepository>();
        services.AddSingleton<ISalesRecordRepository, SalesRecordRepository>();
        services.AddSingleton<IDrawingRepository, DrawingRepository>();
        services.AddSingleton<IProgressRepository, ProgressRepository>();
        services.AddSingleton<ISalesAreaRepository, SalesAreaRepository>();
        services.AddSingleton<ISavedViewRepository, SavedViewRepository>();
        services.AddSingleton<IEditHistoryRepository, EditHistoryRepository>();
        services.AddSingleton<IAuditRepository, AuditRepository>();
        services.AddSingleton<ILocalUserRepository, LocalUserRepository>();
        services.AddSingleton<ISyncRepository, SyncRepository>();
        services.AddSingleton<ILayerRepository, LayerRepository>();
        services.AddSingleton<IImportJobRepository, ImportJobRepository>();
        services.AddSingleton<ISpatialRepository, SpatialRepository>();
        services.AddSingleton<ISpatialFunctions, SpatialFunctions>();

        // runtime services / adapters
        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<ICurrentUserAccessor, CurrentUserAccessor>();
        services.AddSingleton<IIdentityService, WindowsIdentityService>();
        services.AddSingleton<ICsvParser, CsvParser>();
        services.AddSingleton<IGeoJsonWriter, GeoJsonService>();
        services.AddSingleton<IGeocodeAdapter, FixtureGeocodeAdapter>();
        services.AddSingleton<IRecordMapper, RecordMapper>();
        services.AddSingleton<IKikanSourceAdapter>(_ =>
            new FixtureKikanAdapter(fixtureDirectory ?? Path.Combine(AppContext.BaseDirectory, "fixtures")));
        services.AddSingleton<IDiagnosticsService, DiagnosticsService>();
        services.AddSingleton<IBackupService, BackupService>();

        // application services
        services.AddSingleton<IProjectQuery, ProjectQueryService>();
        services.AddSingleton<IBuildingService, BuildingService>();
        services.AddSingleton<ISpatialQuery, SpatialQueryService>();
        services.AddSingleton<ICounterpartyQuery, CounterpartyQueryService>();
        services.AddSingleton<IFacilityQuery, FacilityQueryService>();
        services.AddSingleton<IEstimateQuery, EstimateQueryService>();
        services.AddSingleton<IOrderQuery, OrderQueryService>();
        services.AddSingleton<IInvoiceQuery, InvoiceQueryService>();
        services.AddSingleton<IDrawingQuery, DrawingQueryService>();
        services.AddSingleton<IProgressQuery, ProgressQueryService>();
        services.AddSingleton<IAnalyticsService, AnalyticsService>();
        services.AddSingleton<ISalesAreaService, SalesAreaService>();
        services.AddSingleton<ISavedViewService, SavedViewService>();
        services.AddSingleton<ILayerService, LayerService>();
        services.AddSingleton<IImportService, ImportService>();
        services.AddSingleton<IExportService, ExportService>();
        services.AddSingleton<ISyncService, SyncService>();
        services.AddSingleton<IJobService, JobService>();
        services.AddSingleton<ISearchService, SearchService>();
        services.AddSingleton<IGeocodingService, GeocodingService>();
        services.AddSingleton<ITransformService, TransformService>();
        services.AddSingleton<IEditHistoryService, EditHistoryService>();
        services.AddSingleton<IAuditService, AuditService>();
        return services;
    }

    /// <summary>Run once at startup: init + migrate + (optionally) bootstrap the first admin user.</summary>
    public static async Task InitializeDatabaseAsync(IServiceProvider sp, bool bootstrapAdmin, CancellationToken ct = default)
    {
        var factory = sp.GetRequiredService<SqliteConnectionFactory>();
        await DatabaseMigrator.MigrateAsync(factory, ct).ConfigureAwait(false);
        if (bootstrapAdmin) await BootstrapUsers.SeedIfEmptyAsync(factory, ct).ConfigureAwait(false);
    }
}
