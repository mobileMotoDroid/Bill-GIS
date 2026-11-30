using System.Windows;
using BuildingGIS.Desktop.ViewModels;
using Mapsui;
using Mapsui.Layers;
using Mapsui.Nts;
using Mapsui.Styles;

namespace BuildingGIS.Desktop;

public partial class MainWindow : Window
{
    private readonly MemoryLayer _pointLayer = new()
    {
        Name = "items",
        Style = new SymbolStyle
        {
            SymbolScale = 0.5,
            Fill = new Mapsui.Styles.Brush(Mapsui.Styles.Color.FromArgb(255, 103, 80, 164)),
        },
    };

    public MainWindow()
    {
        InitializeComponent();
        MapControl.Map?.Layers.Add(_pointLayer);
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.MapRefreshRequested += OnMapRefresh;
            // Japan extent in EPSG:3857
            var (x0, y0) = Mapsui.Projections.SphericalMercator.FromLonLat(128.0, 29.0);
            var (x1, y1) = Mapsui.Projections.SphericalMercator.FromLonLat(147.0, 46.5);
            MapControl.Map?.Navigator.ZoomToBox(new MRect(x0, y0, x1, y1));
        }
    }

    private void OnMapRefresh(IReadOnlyList<(double Lon, double Lat, string Label)> points)
    {
        var features = new List<IFeature>();
        foreach (var (lon, lat, label) in points)
        {
            var (x, y) = Mapsui.Projections.SphericalMercator.FromLonLat(lon, lat);
            var f = new GeometryFeature(new NetTopologySuite.Geometries.Point(x, y));
            f["label"] = label;
            features.Add(f);
        }
        _pointLayer.Features = features;
        _pointLayer.DataHasChanged();
    }
}
