using System.Windows;
using System.Windows.Media;

namespace RynSpeed.App;

/// <summary>Stylised world map (simplified continents) with server markers. A status visual, not an atlas.</summary>
public sealed class WorldMapControl : FrameworkElement
{
    private IReadOnlyList<(string Code, bool Active)> _markers = [];

    public IReadOnlyList<(string Code, bool Active)> Markers
    {
        get => _markers;
        set
        {
            _markers = value;
            InvalidateVisual();
        }
    }

    private static Point Project(double lon, double lat, double w, double h) =>
        new((lon + 180.0) / 360.0 * w, (84.0 - lat) / 140.0 * h);

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        var gridPen = new Pen(new SolidColorBrush(Color.FromRgb(0x16, 0x24, 0x2A)), 1);
        for (var i = 1; i <= 5; i++)
            dc.DrawLine(gridPen, new Point(0, h * i / 6.0), new Point(w, h * i / 6.0));
        for (var i = 1; i <= 11; i++)
            dc.DrawLine(gridPen, new Point(w * i / 12.0, 0), new Point(w * i / 12.0, h));

        var fill = new SolidColorBrush(Color.FromRgb(0x12, 0x30, 0x2A));
        var outline = new Pen(new SolidColorBrush(Color.FromRgb(0x1F, 0x5A, 0x44)), 1.2);
        foreach (var polygon in WorldMapData.Land)
        {
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                ctx.BeginFigure(Project(polygon[0].Lon, polygon[0].Lat, w, h), true, true);
                for (var i = 1; i < polygon.Length; i++)
                    ctx.LineTo(Project(polygon[i].Lon, polygon[i].Lat, w, h), true, false);
            }
            geometry.Freeze();
            dc.DrawGeometry(fill, outline, geometry);
        }

        var accent = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
        var muted = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF));
        foreach (var (code, active) in _markers)
        {
            if (!WorldMapData.Countries.TryGetValue(code, out var geo)) continue;
            var p = Project(geo.Lon, geo.Lat, w, h);
            if (active)
            {
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0x40, 0x10, 0xB9, 0x81)), null, p, 11, 11);
                dc.DrawEllipse(accent, null, p, 5, 5);
            }
            else
            {
                dc.DrawEllipse(muted, null, p, 3, 3);
            }
        }
    }
}
