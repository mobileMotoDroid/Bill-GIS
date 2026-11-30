using System.IO;
using System.Windows;
using BuildingGIS.Infrastructure;
using BuildingGIS.Infrastructure.Persistence;
using BuildingGIS.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace BuildingGIS.Desktop;

public partial class App : System.Windows.Application
{
    private ServiceProvider? _provider;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var appDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BuildingGIS");
        Directory.CreateDirectory(appDir);
        var logDir = Path.Combine(appDir, "logs");
        Directory.CreateDirectory(logDir);
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(Path.Combine(logDir, "buildinggis-.log"), rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14)
            .CreateLogger();

        DispatcherUnhandledException += (_, ex) =>
        {
            Log.Error(ex.Exception, "Unhandled UI exception");
            MessageBox.Show("予期しないエラーが発生しました。ログを確認してください。", "BuildingGIS",
                MessageBoxButton.OK, MessageBoxImage.Error);
            ex.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
            Log.Error(ex.ExceptionObject as Exception, "Unhandled domain exception");

        try
        {
            var options = new SqliteOptions
            {
                DbPath = Path.Combine(appDir, "buildinggis.sqlite"),
            };
            var services = new ServiceCollection();
            services.AddBuildingGis(options);
            services.AddSingleton<MainViewModel>();
            _provider = services.BuildServiceProvider();
            await DependencyInjection.InitializeDatabaseAsync(_provider, bootstrapAdmin: true);
            Log.Information("BuildingGIS started. DB: {Db}", options.DbPath);

            var main = new MainWindow { DataContext = _provider.GetRequiredService<MainViewModel>() };
            main.Show();
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Startup failed");
            MessageBox.Show("起動に失敗しました: " + ex.Message, "BuildingGIS",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_provider is not null)
        {
            try { _provider.GetService<SqliteWriteQueue>()?.DisposeAsync().AsTask().Wait(2000); } catch { }
            _provider.Dispose();
        }
        Log.CloseAndFlush();
        base.OnExit(e);
    }
}
