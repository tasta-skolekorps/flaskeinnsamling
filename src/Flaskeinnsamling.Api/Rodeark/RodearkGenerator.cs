using Microsoft.Extensions.Caching.Memory;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Flaskeinnsamling.Api.Rodeark;

/// <summary>
/// Builds the printable rodeark PDF: one overview page (all assigned roder with names and mailbox
/// counts) and one A4 sheet per assigned rode with its map. Only the upcoming collection is shown.
/// Mailbox counts are admin-only and appear on the overview page only.
/// </summary>
public sealed class RodearkGenerator(ITileSource tiles, ILogger<RodearkGenerator> logger) : IDisposable
{
    public const string ContactText = "tasta-skolekorps.github.io/flaskeinnsamling/kontakt.html";

    private const string Green = "#1f7a4d";
    private const string GreenDark = "#0e4a2e";
    private const float MarginPt = 34; // 12 mm
    private const float PxPerPt = 96f / 72 * RodeMapRenderer.Density;

    // Rendered maps only depend on the polygons and tiles, so they are reused across requests.
    private readonly MemoryCache _maps = new(new MemoryCacheOptions { SizeLimit = 128 * 1024 * 1024 });

    static RodearkGenerator()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public async Task<byte[]> GenerateAsync(SeasonDocument season, DateOnly today, bool color, CancellationToken ct)
    {
        var name = season.Season ?? "";
        var polygons = RodePolygons.All;
        var roder = (season.Assignments ?? [])
            .Select(a => (Rode: a.Key, Names: a.Value.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).ToList()))
            .Where(a => a.Names.Count > 0)
            .OrderBy(a => a.Rode, StringComparer.Ordinal)
            .ToList();
        var korps = (season.Korps ?? [])
            .SelectMany(g => g.Value.Select(n => (Name: n.Trim(), Group: g.Key)))
            .GroupBy(x => x.Name)
            .ToDictionary(g => g.Key, g => g.Last().Group);

        var collection = CollectionSchedule.Upcoming(season.Collections, today);
        var collectionText = collection is { } c ? CollectionSchedule.FormatLong(c) : "dato ikke satt";
        var noticesText = collection is { } n ? CollectionSchedule.NoticesText(n, season.Handouts, season.Notices) : "–";

        var contentWidth = PageSizes.A4.Width - 2 * MarginPt;
        var maps = new Dictionary<string, byte[]>();
        foreach (var (rode, names) in roder)
        {
            if (!polygons.ContainsKey(rode))
            {
                logger.LogWarning("No polygon for rode {Rode}", rode);
                continue;
            }
            maps[rode] = await GetMapAsync(rode, polygons, (int)(contentWidth * PxPerPt), (int)(MapHeight(names.Count) * PxPerPt), color, ct);
        }

        var vipps = season.Vipps ?? "";
        var document = Document.Create(container =>
        {
            container.Page(page =>
            {
                Setup(page);
                page.Content().Column(col =>
                {
                    col.Item().Text($"Rodefordeling {name}").FontSize(20).Bold().FontColor(GreenDark);
                    col.Item().PaddingTop(2).Text("Tasta Skolekorps · flaskeinnsamling kl. 17–20:30 · mottak på Byfjord skole");
                    col.Item().Text(t =>
                    {
                        t.Span("Innsamling: ").Bold();
                        t.Span(Capitalize(collectionText)).Bold();
                        t.Span(" · Lapper ut: " + noticesText);
                    });
                    var half = (roder.Count + 1) / 2;
                    col.Item().PaddingTop(8).Row(row =>
                    {
                        row.Spacing(16);
                        row.RelativeItem().Element(e => OverviewTable(e, roder.Take(half), season.Housing));
                        row.RelativeItem().Element(e => OverviewTable(e, roder.Skip(half), season.Housing));
                    });
                });
                page.Footer().Text(t =>
                {
                    var total = roder.Sum(r => Mailboxes(season.Housing, r.Rode) ?? 0);
                    t.Span($"{roder.Count} roder · {total} postkasser · Kontakt: {ContactText} · Vipps {vipps}");
                });
            });

            foreach (var (rode, names) in roder)
            {
                container.Page(page =>
                {
                    Setup(page);
                    page.Content().Column(col =>
                    {
                        col.Item().BorderBottom(2).BorderColor(Green).PaddingBottom(6).Column(h =>
                        {
                            h.Item().Text($"Rode {rode}").FontSize(30).Bold().LineHeight(1);
                            h.Item().Text($"{(rode.StartsWith("20", StringComparison.Ordinal) ? "Sør" : "Nord")} · Tasta Skolekorps flaskeinnsamling {name}");
                        });
                        col.Item().PaddingTop(8).Column(p =>
                        {
                            foreach (var person in names)
                                p.Item().Text(t =>
                                {
                                    t.Span(person).FontSize(26).Bold();
                                    if (korps.TryGetValue(person, out var group)) t.Span("   " + group).FontSize(14).FontColor("#444444");
                                });
                        });
                        col.Item().PaddingVertical(8).Table(table =>
                        {
                            table.ColumnsDefinition(cd => { cd.ConstantColumn(70); cd.RelativeColumn(); });
                            table.Cell().Text("Lapper ut:");
                            table.Cell().Text(noticesText);
                            table.Cell().Text("Innsamling:").Bold();
                            table.Cell().Text(collectionText + " kl. 17–20:30").Bold();
                        });
                        col.Item().Extend().Border(1).BorderColor("#999999").AlignCenter().AlignMiddle().Element(e =>
                        {
                            if (maps.TryGetValue(rode, out var map)) e.Image(map).FitArea();
                            else e.Text("Kart mangler for denne roden.").FontColor("#666666");
                        });
                    });
                    page.Footer().PaddingTop(6).Text(
                        "Samle inn kl. 17–20:30 og lever flasker, bokser og badgen i mottaket på Byfjord skole. " +
                        $"Kan du ikke? Finn en erstatter. Kontakt: {ContactText} · Vipps {vipps}").FontSize(9).FontColor("#333333");
                });
            }
        });
        document.WithMetadata(new DocumentMetadata { Title = $"Rodeark {name} – flaskeinnsamling Tasta Skolekorps", Author = "Tasta Skolekorps" });
        return document.GeneratePdf();
    }

    private async Task<byte[]> GetMapAsync(string rode, IReadOnlyDictionary<string, double[][]> polygons, int width, int height, bool color, CancellationToken ct)
    {
        var key = (rode, width, height, color);
        if (_maps.TryGetValue(key, out byte[]? cached)) return cached!;
        var result = await RodeMapRenderer.RenderAsync(rode, polygons, width, height, tiles, color, ct);
        // A map with missing tiles is not cached, so the next download retries them.
        if (result.Complete) _maps.Set(key, result.Jpeg, new MemoryCacheEntryOptions { Size = result.Jpeg.Length, SlidingExpiration = TimeSpan.FromDays(7) });
        else logger.LogWarning("Map for rode {Rode} is missing tiles", rode);
        return result.Jpeg;
    }

    /// <summary>Map box height in points: what is left of the page after header, names, facts and footer (measured).</summary>
    private static float MapHeight(int names) =>
        PageSizes.A4.Height - 2 * MarginPt - 124 - 33 * names;

    private static void Setup(PageDescriptor page)
    {
        page.Size(PageSizes.A4);
        page.Margin(MarginPt);
        page.DefaultTextStyle(s => s.FontSize(10).FontColor("#1c2a22"));
    }

    private static void OverviewTable(IContainer container, IEnumerable<(string Rode, List<string> Names)> roder, Dictionary<string, int[]>? housing)
    {
        container.Table(table =>
        {
            table.ColumnsDefinition(cd => { cd.ConstantColumn(34); cd.ConstantColumn(50); cd.RelativeColumn(); });
            table.Header(h =>
            {
                foreach (var title in new[] { "Rode", "Postkasser", "Ansvarlig" })
                    h.Cell().Element(Cell).Text(title).Bold().FontColor(GreenDark);
            });
            foreach (var (rode, names) in roder)
            {
                table.Cell().Element(Cell).Text(rode).Bold();
                table.Cell().Element(Cell).AlignRight().PaddingRight(8).Text(Mailboxes(housing, rode)?.ToString() ?? "–");
                table.Cell().Element(Cell).Text(string.Join("\n", names));
            }
        });

        static IContainer Cell(IContainer c) => c.BorderBottom(0.5f).BorderColor("#cccccc").PaddingVertical(2.5f).PaddingHorizontal(3).DefaultTextStyle(s => s.FontSize(9));
    }

    private static int? Mailboxes(Dictionary<string, int[]>? housing, string rode) =>
        housing is not null && housing.TryGetValue(rode, out var h) && h.Length > 1 ? h[1] : null;

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    public void Dispose() => _maps.Dispose();
}
