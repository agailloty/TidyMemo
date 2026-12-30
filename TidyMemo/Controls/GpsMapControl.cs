using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using TidyMemo.Models;

namespace TidyMemo.Controls;

public sealed record MapPhotoMarker(
    string FilePath,
    string Label,
    double Latitude,
    double Longitude,
    bool IsSelected,
    bool IsModified,
    bool IsVideo);

public sealed record MapFavoriteMarker(
    string Id,
    string Name,
    double Latitude,
    double Longitude);

public sealed class GpsMapControl : Control
{
    private const double TileSize = 256.0;
    private const double MinZoom = 2.0;
    private const double MaxZoom = 18.0;
    private const double MaxLatitude = 85.05112878;

    private static readonly HttpClient TileHttpClient = CreateTileHttpClient();
    private static readonly SemaphoreSlim TileFetchGate = new(4, 4);
    private static readonly ConcurrentDictionary<string, Bitmap?> TileCache = new();
    private static readonly ConcurrentDictionary<string, byte> PendingTiles = new();
    private static readonly string TileCacheRoot = GetTileCacheRoot();

    public static readonly StyledProperty<double> CenterLatitudeProperty =
        AvaloniaProperty.Register<GpsMapControl, double>(nameof(CenterLatitude), 46.603354);

    public static readonly StyledProperty<double> CenterLongitudeProperty =
        AvaloniaProperty.Register<GpsMapControl, double>(nameof(CenterLongitude), 1.888334);

    public static readonly StyledProperty<double> ZoomProperty =
        AvaloniaProperty.Register<GpsMapControl, double>(nameof(Zoom), 5.0);

    public static readonly StyledProperty<double?> TargetLatitudeProperty =
        AvaloniaProperty.Register<GpsMapControl, double?>(nameof(TargetLatitude));

    public static readonly StyledProperty<double?> TargetLongitudeProperty =
        AvaloniaProperty.Register<GpsMapControl, double?>(nameof(TargetLongitude));

    public static readonly StyledProperty<IReadOnlyList<MapPhotoMarker>?> PhotoMarkersProperty =
        AvaloniaProperty.Register<GpsMapControl, IReadOnlyList<MapPhotoMarker>?>(nameof(PhotoMarkers));

    public static readonly StyledProperty<IReadOnlyList<MapFavoriteMarker>?> FavoriteMarkersProperty =
        AvaloniaProperty.Register<GpsMapControl, IReadOnlyList<MapFavoriteMarker>?>(nameof(FavoriteMarkers));

    public static readonly StyledProperty<IReadOnlyList<GpsTrackPoint>?> TrackPointsProperty =
        AvaloniaProperty.Register<GpsMapControl, IReadOnlyList<GpsTrackPoint>?>(nameof(TrackPoints));

    public static readonly StyledProperty<bool> ShowFavoritesProperty =
        AvaloniaProperty.Register<GpsMapControl, bool>(nameof(ShowFavorites), true);

    public static readonly StyledProperty<bool> ShowTrackProperty =
        AvaloniaProperty.Register<GpsMapControl, bool>(nameof(ShowTrack), true);

    private bool _isDragging;
    private Point _pointerDownPos;
    private Point _lastPointerPos;
    private (double Lat, double Lon)? _hoverCoord;

    static GpsMapControl()
    {
        AffectsRender<GpsMapControl>(
            CenterLatitudeProperty,
            CenterLongitudeProperty,
            ZoomProperty,
            TargetLatitudeProperty,
            TargetLongitudeProperty,
            PhotoMarkersProperty,
            FavoriteMarkersProperty,
            TrackPointsProperty,
            ShowFavoritesProperty,
            ShowTrackProperty);
    }

    public GpsMapControl()
    {
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Cross);
    }

    public double CenterLatitude
    {
        get => GetValue(CenterLatitudeProperty);
        set => SetValue(CenterLatitudeProperty, Math.Clamp(value, -MaxLatitude, MaxLatitude));
    }

    public double CenterLongitude
    {
        get => GetValue(CenterLongitudeProperty);
        set => SetValue(CenterLongitudeProperty, NormalizeLongitude(value));
    }

    public double Zoom
    {
        get => GetValue(ZoomProperty);
        set => SetValue(ZoomProperty, Math.Clamp(value, MinZoom, MaxZoom));
    }

    public double? TargetLatitude
    {
        get => GetValue(TargetLatitudeProperty);
        set => SetValue(TargetLatitudeProperty, value);
    }

    public double? TargetLongitude
    {
        get => GetValue(TargetLongitudeProperty);
        set => SetValue(TargetLongitudeProperty, value);
    }

    public IReadOnlyList<MapPhotoMarker>? PhotoMarkers
    {
        get => GetValue(PhotoMarkersProperty);
        set => SetValue(PhotoMarkersProperty, value);
    }

    public IReadOnlyList<MapFavoriteMarker>? FavoriteMarkers
    {
        get => GetValue(FavoriteMarkersProperty);
        set => SetValue(FavoriteMarkersProperty, value);
    }

    public IReadOnlyList<GpsTrackPoint>? TrackPoints
    {
        get => GetValue(TrackPointsProperty);
        set => SetValue(TrackPointsProperty, value);
    }

    public bool ShowFavorites
    {
        get => GetValue(ShowFavoritesProperty);
        set => SetValue(ShowFavoritesProperty, value);
    }

    public bool ShowTrack
    {
        get => GetValue(ShowTrackProperty);
        set => SetValue(ShowTrackProperty, value);
    }

    public event EventHandler<(double Latitude, double Longitude)>? MapClicked;
    public event EventHandler<string>? PhotoMarkerClicked;
    public event EventHandler<string>? FavoriteMarkerClicked;

    public void ZoomIn() => Zoom = Math.Clamp(Math.Floor(Zoom + 1.0), MinZoom, MaxZoom);

    public void ZoomOut() => Zoom = Math.Clamp(Math.Ceiling(Zoom - 1.0), MinZoom, MaxZoom);

    public void CenterOn(double latitude, double longitude, double? zoom = null)
    {
        CenterLatitude = latitude;
        CenterLongitude = longitude;
        if (zoom.HasValue)
            Zoom = Math.Clamp(zoom.Value, MinZoom, MaxZoom);
    }

    public void FitBounds(IEnumerable<(double Latitude, double Longitude)> points)
    {
        var list = points.ToList();
        if (list.Count == 0) return;

        if (list.Count == 1)
        {
            CenterOn(list[0].Latitude, list[0].Longitude, Math.Max(Zoom, 13));
            return;
        }

        var minLat = list.Min(p => p.Latitude);
        var maxLat = list.Max(p => p.Latitude);
        var minLon = list.Min(p => p.Longitude);
        var maxLon = list.Max(p => p.Longitude);

        CenterLatitude = (minLat + maxLat) / 2.0;
        CenterLongitude = (minLon + maxLon) / 2.0;

        var width = Math.Max(200, Bounds.Width - 64);
        var height = Math.Max(150, Bounds.Height - 64);

        var lonFrac = Math.Max(0.0005, (maxLon - minLon) / 360.0);
        var latRad1 = LatToMercatorY(minLat);
        var latRad2 = LatToMercatorY(maxLat);
        var latFrac = Math.Max(0.0005, Math.Abs(latRad1 - latRad2));

        var zoomLon = Math.Log2(width / (TileSize * lonFrac));
        var zoomLat = Math.Log2(height / (TileSize * latFrac));
        Zoom = Math.Clamp(Math.Floor(Math.Min(zoomLon, zoomLat)), MinZoom, 16);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (point.Properties.IsLeftButtonPressed)
        {
            _isDragging = true;
            _pointerDownPos = point.Position;
            _lastPointerPos = point.Position;
            e.Pointer.Capture(this);
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);
        _hoverCoord = ScreenToLatLon(pos);

        if (_isDragging)
        {
            var delta = pos - _lastPointerPos;
            _lastPointerPos = pos;

            var worldSize = TileSize * Math.Pow(2, Zoom);
            var (cx, cy) = LatLonToWorldPixels(CenterLatitude, CenterLongitude, Zoom);
            var newCx = cx - delta.X;
            var newCy = Math.Clamp(cy - delta.Y, 0, worldSize);
            var (newLat, newLon) = WorldPixelsToLatLon(newCx, newCy, Zoom);

            CenterLatitude = newLat;
            CenterLongitude = newLon;
            e.Handled = true;
        }
        else
        {
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_isDragging) return;

        _isDragging = false;
        e.Pointer.Capture(null);

        var pos = e.GetPosition(this);
        var dist = double.Hypot(pos.X - _pointerDownPos.X, pos.Y - _pointerDownPos.Y);
        if (dist < 5.0)
        {
            HandleClick(pos);
        }
        e.Handled = true;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hoverCoord = null;
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var pos = e.GetPosition(this);
        var (latBefore, lonBefore) = ScreenToLatLon(pos);

        var step = e.Delta.Y > 0 ? 1.0 : -1.0;
        var nextZoom = Math.Clamp(Math.Round(Zoom + step), MinZoom, MaxZoom);
        if (Math.Abs(nextZoom - Zoom) < 0.01) return;

        Zoom = nextZoom;

        // Keep coordinate under cursor anchored
        var (wx, wy) = LatLonToWorldPixels(latBefore, lonBefore, Zoom);
        var newCenterWorldX = wx - (pos.X - Bounds.Width / 2.0);
        var newCenterWorldY = wy - (pos.Y - Bounds.Height / 2.0);
        var (cLat, cLon) = WorldPixelsToLatLon(newCenterWorldX, newCenterWorldY, Zoom);
        CenterLatitude = cLat;
        CenterLongitude = cLon;
        e.Handled = true;
    }

    private void HandleClick(Point pos)
    {
        // 1. Check photo markers (selected ones on top, reverse order)
        if (PhotoMarkers is { Count: > 0 } photos)
        {
            foreach (var marker in photos.OrderByDescending(m => m.IsSelected))
            {
                var pt = LatLonToScreen(marker.Latitude, marker.Longitude);
                if (double.Hypot(pos.X - pt.X, pos.Y - (pt.Y - 8)) <= 14)
                {
                    PhotoMarkerClicked?.Invoke(this, marker.FilePath);
                    return;
                }
            }
        }

        // 2. Check favorite markers
        if (ShowFavorites && FavoriteMarkers is { Count: > 0 } favorites)
        {
            foreach (var fav in favorites)
            {
                var pt = LatLonToScreen(fav.Latitude, fav.Longitude);
                if (double.Hypot(pos.X - pt.X, pos.Y - pt.Y) <= 13)
                {
                    FavoriteMarkerClicked?.Invoke(this, fav.Id);
                    return;
                }
            }
        }

        // 3. Place GeoSetter target marker
        var (lat, lon) = ScreenToLatLon(pos);
        TargetLatitude = lat;
        TargetLongitude = lon;
        MapClicked?.Invoke(this, (lat, lon));
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width <= 0 || height <= 0) return;

        // Background fallback color (map ocean/canvas tone)
        var bgBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240));
        context.DrawRectangle(bgBrush, null, new Rect(0, 0, width, height));

        DrawTiles(context, width, height);

        if (ShowTrack && TrackPoints is { Count: > 1 } track)
            DrawTrack(context, track);

        if (ShowFavorites && FavoriteMarkers is { Count: > 0 } favorites)
            DrawFavorites(context, favorites);

        if (PhotoMarkers is { Count: > 0 } photos)
            DrawPhotoMarkers(context, photos);

        if (TargetLatitude.HasValue && TargetLongitude.HasValue)
            DrawTargetMarker(context, TargetLatitude.Value, TargetLongitude.Value);

        DrawHudOverlays(context, width, height);
    }

    private void DrawTiles(DrawingContext context, double width, double height)
    {
        var tileZoom = (int)Math.Clamp(Math.Round(Zoom), MinZoom, MaxZoom);
        var scale = Math.Pow(2, Zoom - tileZoom);
        var scaledTileSize = TileSize * scale;

        var (centerWorldX, centerWorldY) = LatLonToWorldPixels(CenterLatitude, CenterLongitude, Zoom);
        var topLeftWorldX = centerWorldX - width / 2.0;
        var topLeftWorldY = centerWorldY - height / 2.0;

        var numTiles = 1 << tileZoom;
        var minTileX = (int)Math.Floor(topLeftWorldX / scaledTileSize);
        var maxTileX = (int)Math.Floor((topLeftWorldX + width) / scaledTileSize);
        var minTileY = Math.Max(0, (int)Math.Floor(topLeftWorldY / scaledTileSize));
        var maxTileY = Math.Min(numTiles - 1, (int)Math.Floor((topLeftWorldY + height) / scaledTileSize));

        var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(45, 100, 116, 139)), 1);

        for (var tx = minTileX; tx <= maxTileX; tx++)
        {
            var wrappedTx = ((tx % numTiles) + numTiles) % numTiles;
            for (var ty = minTileY; ty <= maxTileY; ty++)
            {
                var screenX = tx * scaledTileSize - topLeftWorldX;
                var screenY = ty * scaledTileSize - topLeftWorldY;
                var rect = new Rect(screenX, screenY, scaledTileSize + 0.5, scaledTileSize + 0.5);

                var key = $"{tileZoom}/{wrappedTx}/{ty}";
                if (TileCache.TryGetValue(key, out var bitmap) && bitmap != null)
                {
                    context.DrawImage(bitmap, rect);
                }
                else
                {
                    context.DrawRectangle(null, gridPen, rect);
                    RequestTile(tileZoom, wrappedTx, ty, key);
                }
            }
        }
    }

    private void DrawTrack(DrawingContext context, IReadOnlyList<GpsTrackPoint> points)
    {
        var haloPen = new Pen(new SolidColorBrush(Color.FromArgb(190, 255, 255, 255)), 5.0, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var trackPen = new Pen(new SolidColorBrush(Color.FromRgb(14, 165, 233)), 3.0, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            // Decimate very dense tracks when zoomed out for silky smooth rendering
            var step = Math.Max(1, points.Count / 2500);
            var firstPt = LatLonToScreen(points[0].Latitude, points[0].Longitude);
            ctx.BeginFigure(firstPt, false);
            for (var i = step; i < points.Count; i += step)
            {
                ctx.LineTo(LatLonToScreen(points[i].Latitude, points[i].Longitude));
            }
            var lastPt = LatLonToScreen(points[^1].Latitude, points[^1].Longitude);
            ctx.LineTo(lastPt);
            ctx.EndFigure(false);
        }

        context.DrawGeometry(null, haloPen, geometry);
        context.DrawGeometry(null, trackPen, geometry);

        // Start (green) & End (red) track dots
        var startScreen = LatLonToScreen(points[0].Latitude, points[0].Longitude);
        var endScreen = LatLonToScreen(points[^1].Latitude, points[^1].Longitude);
        var whitePen = new Pen(Brushes.White, 2);
        context.DrawEllipse(new SolidColorBrush(Color.FromRgb(34, 197, 94)), whitePen, startScreen, 5.5, 5.5);
        context.DrawEllipse(new SolidColorBrush(Color.FromRgb(239, 68, 68)), whitePen, endScreen, 5.5, 5.5);
    }

    private void DrawFavorites(DrawingContext context, IReadOnlyList<MapFavoriteMarker> favorites)
    {
        var fill = new SolidColorBrush(Color.FromRgb(234, 179, 8));
        var stroke = new Pen(new SolidColorBrush(Color.FromRgb(113, 63, 18)), 1.5);
        var labelBg = new SolidColorBrush(Color.FromArgb(215, 30, 41, 59));

        foreach (var fav in favorites)
        {
            var pt = LatLonToScreen(fav.Latitude, fav.Longitude);
            if (!IsNearViewport(pt)) continue;

            // Diamond / star badge
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(pt.X, pt.Y - 9), true);
                ctx.LineTo(new Point(pt.X + 7, pt.Y));
                ctx.LineTo(new Point(pt.X, pt.Y + 9));
                ctx.LineTo(new Point(pt.X - 7, pt.Y));
                ctx.EndFigure(true);
            }
            context.DrawGeometry(fill, stroke, g);

            if (!string.IsNullOrWhiteSpace(fav.Name) && Zoom >= 7)
            {
                DrawBadgeLabel(context, $"★ {fav.Name}", new Point(pt.X + 10, pt.Y - 9), labelBg, Brushes.White);
            }
        }
    }

    private void DrawPhotoMarkers(DrawingContext context, IReadOnlyList<MapPhotoMarker> markers)
    {
        var normalBrush = new SolidColorBrush(Color.FromRgb(37, 99, 235));
        var modifiedBrush = new SolidColorBrush(Color.FromRgb(245, 158, 11));
        var selectedBrush = new SolidColorBrush(Color.FromRgb(124, 58, 237));
        var selectedHalo = new SolidColorBrush(Color.FromArgb(70, 124, 58, 237));
        var whitePen = new Pen(Brushes.White, 2);
        var labelBg = new SolidColorBrush(Color.FromArgb(225, 15, 23, 42));

        // Draw unselected first, selected on top
        foreach (var marker in markers.OrderBy(m => m.IsSelected ? 1 : 0))
        {
            var pt = LatLonToScreen(marker.Latitude, marker.Longitude);
            if (!IsNearViewport(pt)) continue;

            var brush = marker.IsSelected ? selectedBrush : (marker.IsModified ? modifiedBrush : normalBrush);
            var radius = marker.IsSelected ? 8.0 : 6.0;

            if (marker.IsSelected)
                context.DrawEllipse(selectedHalo, null, new Point(pt.X, pt.Y - 10), 15, 15);

            // Pin tail
            var pinGeo = new StreamGeometry();
            using (var ctx = pinGeo.Open())
            {
                ctx.BeginFigure(pt, true);
                ctx.LineTo(new Point(pt.X - radius * 0.75, pt.Y - 9));
                ctx.LineTo(new Point(pt.X + radius * 0.75, pt.Y - 9));
                ctx.EndFigure(true);
            }
            context.DrawGeometry(brush, null, pinGeo);
            context.DrawEllipse(brush, whitePen, new Point(pt.X, pt.Y - 10), radius, radius);

            if (marker.IsSelected)
            {
                var prefix = marker.IsVideo ? "🎬 " : "📷 ";
                DrawBadgeLabel(context, prefix + marker.Label, new Point(pt.X + 12, pt.Y - 19), labelBg, Brushes.White);
            }
        }
    }

    private void DrawTargetMarker(DrawingContext context, double lat, double lon)
    {
        var pt = LatLonToScreen(lat, lon);
        if (!IsNearViewport(pt)) return;

        // Subtle crosshair lines (GeoSetter feel)
        var crossPen = new Pen(new SolidColorBrush(Color.FromArgb(140, 239, 68, 68)), 1, new DashStyle(new[] { 4.0, 4.0 }, 0));
        context.DrawLine(crossPen, new Point(pt.X - 24, pt.Y), new Point(pt.X + 24, pt.Y));
        context.DrawLine(crossPen, new Point(pt.X, pt.Y - 24), new Point(pt.X, pt.Y + 24));

        var redBrush = new SolidColorBrush(Color.FromRgb(239, 68, 68));
        var whitePen = new Pen(Brushes.White, 2);

        var pinGeo = new StreamGeometry();
        using (var ctx = pinGeo.Open())
        {
            ctx.BeginFigure(pt, true);
            ctx.LineTo(new Point(pt.X - 7, pt.Y - 14));
            ctx.LineTo(new Point(pt.X + 7, pt.Y - 14));
            ctx.EndFigure(true);
        }
        context.DrawGeometry(redBrush, null, pinGeo);
        context.DrawEllipse(redBrush, whitePen, new Point(pt.X, pt.Y - 16), 9, 9);
        context.DrawEllipse(Brushes.White, null, new Point(pt.X, pt.Y - 16), 3.2, 3.2);
    }

    private void DrawHudOverlays(DrawingContext context, double width, double height)
    {
        var pillBg = new SolidColorBrush(Color.FromArgb(195, 15, 23, 42));

        // Attribution bottom-right
        DrawBadgeLabel(context, "© OpenStreetMap contributors", new Point(Math.Max(8, width - 178), height - 24), pillBg, Brushes.White, 10);

        // Live cursor coordinates bottom-left
        if (_hoverCoord.HasValue)
        {
            var text = string.Format(CultureInfo.InvariantCulture, "{0:F5}, {1:F5}  |  Z{2:0}",
                _hoverCoord.Value.Lat, _hoverCoord.Value.Lon, Zoom);
            DrawBadgeLabel(context, text, new Point(8, height - 24), pillBg, Brushes.White, 10.5);
        }
    }

    private static void DrawBadgeLabel(
        DrawingContext context,
        string text,
        Point origin,
        IBrush background,
        IBrush foreground,
        double fontSize = 11)
    {
        var formatted = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            Typeface.Default,
            fontSize,
            foreground);

        var rect = new Rect(origin.X, origin.Y, formatted.Width + 10, formatted.Height + 4);
        context.DrawRectangle(background, null, rect, 4, 4);
        context.DrawText(formatted, new Point(origin.X + 5, origin.Y + 2));
    }

    private bool IsNearViewport(Point pt) =>
        pt.X >= -40 && pt.X <= Bounds.Width + 40 && pt.Y >= -40 && pt.Y <= Bounds.Height + 40;

    private Point LatLonToScreen(double lat, double lon)
    {
        var (cx, cy) = LatLonToWorldPixels(CenterLatitude, CenterLongitude, Zoom);
        var (px, py) = LatLonToWorldPixels(lat, lon, Zoom);
        return new Point(px - cx + Bounds.Width / 2.0, py - cy + Bounds.Height / 2.0);
    }

    private (double Lat, double Lon) ScreenToLatLon(Point screen)
    {
        var (cx, cy) = LatLonToWorldPixels(CenterLatitude, CenterLongitude, Zoom);
        var wx = cx + (screen.X - Bounds.Width / 2.0);
        var wy = cy + (screen.Y - Bounds.Height / 2.0);
        return WorldPixelsToLatLon(wx, wy, Zoom);
    }

    private static (double X, double Y) LatLonToWorldPixels(double lat, double lon, double zoom)
    {
        var worldSize = TileSize * Math.Pow(2, zoom);
        var x = (NormalizeLongitude(lon) + 180.0) / 360.0 * worldSize;
        var y = LatToMercatorY(lat) * worldSize;
        return (x, y);
    }

    private static (double Lat, double Lon) WorldPixelsToLatLon(double x, double y, double zoom)
    {
        var worldSize = TileSize * Math.Pow(2, zoom);
        var lon = NormalizeLongitude(x / worldSize * 360.0 - 180.0);
        var n = Math.PI - 2.0 * Math.PI * Math.Clamp(y / worldSize, 0.0, 1.0);
        var lat = 180.0 / Math.PI * Math.Atan(0.5 * (Math.Exp(n) - Math.Exp(-n)));
        return (Math.Clamp(lat, -MaxLatitude, MaxLatitude), lon);
    }

    private static double LatToMercatorY(double lat)
    {
        var clamped = Math.Clamp(lat, -MaxLatitude, MaxLatitude);
        var rad = clamped * Math.PI / 180.0;
        return (1.0 - Math.Log(Math.Tan(rad) + 1.0 / Math.Cos(rad)) / Math.PI) / 2.0;
    }

    private static double NormalizeLongitude(double lon)
    {
        var normalized = ((lon + 180.0) % 360.0 + 360.0) % 360.0 - 180.0;
        return normalized;
    }

    private void RequestTile(int z, int x, int y, string key)
    {
        if (!PendingTiles.TryAdd(key, 0))
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                var diskPath = Path.Combine(TileCacheRoot, z.ToString(CultureInfo.InvariantCulture), x.ToString(CultureInfo.InvariantCulture), $"{y}.png");
                byte[]? bytes = null;

                if (File.Exists(diskPath))
                {
                    bytes = await File.ReadAllBytesAsync(diskPath);
                }
                else
                {
                    await TileFetchGate.WaitAsync();
                    try
                    {
                        var url = $"https://tile.openstreetmap.org/{z}/{x}/{y}.png";
                        using var response = await TileHttpClient.GetAsync(url);
                        if (response.IsSuccessStatusCode)
                        {
                            bytes = await response.Content.ReadAsByteArrayAsync();
                            var dir = Path.GetDirectoryName(diskPath);
                            if (!string.IsNullOrEmpty(dir))
                                Directory.CreateDirectory(dir);
                            await File.WriteAllBytesAsync(diskPath, bytes);
                        }
                    }
                    finally
                    {
                        TileFetchGate.Release();
                    }
                }

                if (bytes is { Length: > 0 })
                {
                    using var ms = new MemoryStream(bytes);
                    var bmp = new Bitmap(ms);
                    TrimCacheIfNeeded();
                    TileCache[key] = bmp;
                    await Dispatcher.UIThread.InvokeAsync(InvalidateVisual, DispatcherPriority.Background);
                }
            }
            catch
            {
                // Offline or transient network error — keep fallback grid cleanly.
            }
            finally
            {
                PendingTiles.TryRemove(key, out _);
            }
        });
    }

    private static void TrimCacheIfNeeded()
    {
        if (TileCache.Count <= 250) return;
        foreach (var key in TileCache.Keys.Take(60))
        {
            TileCache.TryRemove(key, out _);
        }
    }

    private static HttpClient CreateTileHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("TidyMemo/1.0 (+https://github.com/agailloty/TidyMemo)");
        return client;
    }

    private static string GetTileCacheRoot()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
            localAppData = Path.GetTempPath();
        return Path.Combine(localAppData, "TidyMemo", "cache", "map-tiles");
    }
}
