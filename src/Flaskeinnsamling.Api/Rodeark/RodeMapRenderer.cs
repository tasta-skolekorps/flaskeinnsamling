using SkiaSharp;

namespace Flaskeinnsamling.Api.Rodeark;

/// <summary>
/// Draws one rode map like the old Leaflet ark page: topographic tiles, neighbouring roder dashed
/// with their numbers, everything outside the rode faded, and a bold outline that survives
/// black-and-white printing.
/// </summary>
public static class RodeMapRenderer
{
    /// <summary>Pixels per CSS pixel; 1.5 keeps print sharp without fetching too many tiles.</summary>
    public const float Density = 1.5f;

    private const double PaddingCss = 20;
    private const string Attribution = "© Kartverket · Roder: Stavanger kommune";

    private static readonly Lazy<SKTypeface> Font = new(() =>
    {
        using var stream = typeof(RodeMapRenderer).Assembly.GetManifestResourceStream("Flaskeinnsamling.Api.Rodeark.Lato-Bold.ttf")
            ?? throw new InvalidOperationException("Embedded font Lato-Bold.ttf is missing.");
        return SKTypeface.FromStream(stream) ?? throw new InvalidOperationException("Could not load Lato-Bold.ttf.");
    });

    public sealed record Result(byte[] Jpeg, bool Complete);

    /// <summary>
    /// Renders the map. Greyscale (default) uses topograatone tiles and a black outline; colour uses
    /// topo tiles with the bottle-green theme for the outline and neighbours.
    /// </summary>
    public static async Task<Result> RenderAsync(string rode, IReadOnlyDictionary<string, double[][]> polygons,
        int width, int height, ITileSource tiles, bool color, CancellationToken ct)
    {
        var outlineColor = color ? new SKColor(0x1F, 0x7A, 0x4D) : SKColors.Black;
        var neighbourColor = color ? new SKColor(0x0E, 0x4A, 0x2E) : new SKColor(0x66, 0x66, 0x66);

        var ring = polygons[rode].Select(Project).ToArray();
        var (minX, minY, maxX, maxY) = Bounds(ring);

        // Fit the rode (with padding) like Leaflet's fitBounds: zoom snapped to 0.25, max 18.
        var cssW = width / Density - 2 * PaddingCss;
        var cssH = height / Density - 2 * PaddingCss;
        var fit = Math.Log2(Math.Min(cssW / (Math.Max(maxX - minX, 1e-9) * 256), cssH / (Math.Max(maxY - minY, 1e-9) * 256)));
        var zoom = Math.Min(Math.Floor(fit * 4) / 4, KartverketTileSource.MaxZoom) + Math.Log2(Density);
        var worldSize = 256 * Math.Pow(2, zoom);
        var centerX = (minX + maxX) / 2 * worldSize;
        var centerY = (minY + maxY) / 2 * worldSize;
        SKPoint ToCanvas((double X, double Y) p) =>
            new((float)(p.X * worldSize - centerX + width / 2.0), (float)(p.Y * worldSize - centerY + height / 2.0));

        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        canvas.Clear(new SKColor(0xF2, 0xF2, 0xF2));

        var complete = await DrawTilesAsync(canvas, zoom, centerX, centerY, width, height, tiles, color, ct);

        // Neighbours are drawn under the fade, their labels on top (like Leaflet's tooltip pane).
        var view = SKRect.Create(-width * 0.1f, -height * 0.1f, width * 1.2f, height * 1.2f);
        var labels = new List<(string Rode, SKPoint At)>();
        using (var dashed = new SKPaint { Color = neighbourColor, Style = SKPaintStyle.Stroke, StrokeWidth = Density, IsAntialias = true, PathEffect = SKPathEffect.CreateDash([4 * Density, 4 * Density], 0) })
        {
            foreach (var (other, points) in polygons)
            {
                if (other == rode) continue;
                var projected = points.Select(Project).ToArray();
                using var path = ToPath(projected, ToCanvas);
                if (!path.Bounds.IntersectsWith(view)) continue;
                canvas.DrawPath(path, dashed);
                var c = ToCanvas(Centroid(projected));
                if (c.X >= 0 && c.X <= width && c.Y >= 0 && c.Y <= height) labels.Add((other, c));
            }
        }

        using var ringPath = ToPath(ring, ToCanvas);
        using (var builder = new SKPathBuilder { FillType = SKPathFillType.EvenOdd })
        using (var white = new SKPaint { Color = SKColors.White.WithAlpha(191), Style = SKPaintStyle.Fill, IsAntialias = true })
        {
            builder.AddRect(SKRect.Create(0, 0, width, height), SKPathDirection.Clockwise);
            builder.AddPath(ringPath, SKPathAddMode.Append);
            using var fade = builder.Detach();
            canvas.DrawPath(fade, white);
        }
        using (var halo = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 11 * Density, StrokeJoin = SKStrokeJoin.Round, IsAntialias = true })
            canvas.DrawPath(ringPath, halo);
        using (var line = new SKPaint { Color = outlineColor, Style = SKPaintStyle.Stroke, StrokeWidth = 5 * Density, StrokeJoin = SKStrokeJoin.Round, IsAntialias = true })
            canvas.DrawPath(ringPath, line);

        using var font = new SKFont(Font.Value, 10 * Density);
        foreach (var (label, at) in labels)
            DrawLabel(canvas, font, label, at.X, at.Y, SKTextAlign.Center, neighbourColor);
        using var small = new SKFont(Font.Value, 8 * Density);
        DrawLabel(canvas, small, Attribution, width - 4 * Density, height - 4 * Density - small.Size / 2, SKTextAlign.Right, new SKColor(0x33, 0x33, 0x33));

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 85);
        return new Result(data.ToArray(), complete);
    }

    private static async Task<bool> DrawTilesAsync(SKCanvas canvas, double zoom, double centerX, double centerY,
        int width, int height, ITileSource tiles, bool color, CancellationToken ct)
    {
        var z = (int)Math.Clamp(Math.Round(zoom), 0, KartverketTileSource.MaxZoom);
        var scale = Math.Pow(2, zoom - z);
        var tileSize = 256 * scale;
        // Canvas origin in tile-zoom world pixels.
        var left = (centerX - width / 2.0) / scale;
        var top = (centerY - height / 2.0) / scale;
        var max = (1 << z) - 1;
        var x0 = Math.Max(0, (int)Math.Floor(left / 256));
        var y0 = Math.Max(0, (int)Math.Floor(top / 256));
        var x1 = Math.Min(max, (int)Math.Floor((left + width / scale) / 256));
        var y1 = Math.Min(max, (int)Math.Floor((top + height / scale) / 256));

        var requests = new List<(int X, int Y, Task<byte[]?> Tile)>();
        for (var y = y0; y <= y1; y++)
            for (var x = x0; x <= x1; x++)
                requests.Add((x, y, tiles.GetTileAsync(z, x, y, color, ct)));
        await Task.WhenAll(requests.Select(r => r.Tile));

        var complete = true;
        var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
        foreach (var (x, y, task) in requests)
        {
            using var tile = task.Result is { } bytes ? SKImage.FromEncodedData(bytes) : null;
            if (tile is null) { complete = false; continue; }
            // Round edges outward so neighbouring tiles overlap by a fraction of a pixel instead of leaving seams.
            var dx = (float)Math.Floor(x * tileSize - left * scale);
            var dy = (float)Math.Floor(y * tileSize - top * scale);
            canvas.DrawImage(tile, SKRect.Create(dx, dy, (float)Math.Ceiling(tileSize) + 1, (float)Math.Ceiling(tileSize) + 1), sampling);
        }
        return complete;
    }

    private static void DrawLabel(SKCanvas canvas, SKFont font, string text, float x, float y, SKTextAlign align, SKColor color)
    {
        var w = font.MeasureText(text);
        var left = align switch { SKTextAlign.Center => x - w / 2, SKTextAlign.Right => x - w, _ => x };
        var pad = 2 * Density;
        using var bg = new SKPaint { Color = SKColors.White.WithAlpha(191), Style = SKPaintStyle.Fill };
        canvas.DrawRect(left - pad, y - font.Size / 2 - pad / 2, w + 2 * pad, font.Size + pad, bg);
        using var paint = new SKPaint { Color = color, IsAntialias = true };
        canvas.DrawText(text, x, y + font.Size * 0.35f, align, font, paint);
    }

    /// <summary>[lat, lon] → normalized Web Mercator (0..1).</summary>
    private static (double X, double Y) Project(double[] latLon)
    {
        var lat = Math.Clamp(latLon[0], -85.05112878, 85.05112878) * Math.PI / 180;
        return ((latLon[1] + 180) / 360, (1 - Math.Log(Math.Tan(lat) + 1 / Math.Cos(lat)) / Math.PI) / 2);
    }

    private static (double, double, double, double) Bounds((double X, double Y)[] ring) =>
        (ring.Min(p => p.X), ring.Min(p => p.Y), ring.Max(p => p.X), ring.Max(p => p.Y));

    private static (double X, double Y) Centroid((double X, double Y)[] ring)
    {
        double area = 0, cx = 0, cy = 0;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
        {
            var f = ring[j].X * ring[i].Y - ring[i].X * ring[j].Y;
            area += f;
            cx += (ring[j].X + ring[i].X) * f;
            cy += (ring[j].Y + ring[i].Y) * f;
        }
        if (Math.Abs(area) < 1e-18)
        {
            var (minX, minY, maxX, maxY) = Bounds(ring);
            return ((minX + maxX) / 2, (minY + maxY) / 2);
        }
        return (cx / (3 * area), cy / (3 * area));
    }

    private static SKPath ToPath((double X, double Y)[] ring, Func<(double X, double Y), SKPoint> toCanvas)
    {
        using var builder = new SKPathBuilder();
        builder.AddPoly(ring.Select(toCanvas).ToArray(), close: true);
        return builder.Detach();
    }
}
