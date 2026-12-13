using System.Text.Json;

namespace Flaskeinnsamling.Api.Rodeark;

/// <summary>
/// Rode outlines from Kommunekart (WMS layer 1103_WMS_Roder:RODER), embedded as roder.json:
/// rode → ring of [lat, lon]. Same data as <c>polys</c> in rodekart.html.
/// </summary>
public static class RodePolygons
{
    private static readonly Lazy<IReadOnlyDictionary<string, double[][]>> Data = new(Load);

    public static IReadOnlyDictionary<string, double[][]> All => Data.Value;

    private static IReadOnlyDictionary<string, double[][]> Load()
    {
        using var stream = typeof(RodePolygons).Assembly.GetManifestResourceStream("Flaskeinnsamling.Api.Rodeark.roder.json")
            ?? throw new InvalidOperationException("Embedded resource roder.json is missing.");
        return JsonSerializer.Deserialize<Dictionary<string, double[][]>>(stream)
            ?? throw new InvalidOperationException("roder.json is empty.");
    }
}
