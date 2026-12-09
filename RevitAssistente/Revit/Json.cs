using System.Globalization;
using System.Text.Json.Nodes;

namespace RevitAssistente.Revit;

/// <summary>Lettura tollerante dei parametri che l'IA passa agli strumenti.</summary>
public static class Json
{
    public static string? Testo(JsonObject o, string chiave) =>
        o.TryGetPropertyValue(chiave, out var n) && n != null ? n.ToString() : null;

    public static string TestoObbligatorio(JsonObject o, string chiave) =>
        Testo(o, chiave) is { Length: > 0 } s ? s : throw new InvalidOperationException($"Manca il campo '{chiave}'.");

    public static double? Numero(JsonObject o, string chiave)
    {
        var s = Testo(o, chiave);
        if (s == null) return null;
        return double.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    public static bool Bool(JsonObject o, string chiave) =>
        o.TryGetPropertyValue(chiave, out var n) && n != null && n.ToString().Equals("true", StringComparison.OrdinalIgnoreCase);

    public static List<long> ListaNumeri(JsonObject o, string chiave) =>
        o.TryGetPropertyValue(chiave, out var n) && n is JsonArray a
            ? a.Where(x => x != null).Select(x => long.Parse(x!.ToString(), CultureInfo.InvariantCulture)).ToList()
            : new List<long>();

    public static List<string> ListaTesti(JsonObject o, string chiave) =>
        o.TryGetPropertyValue(chiave, out var n) && n is JsonArray a
            ? a.Where(x => x != null).Select(x => x!.ToString()).ToList()
            : new List<string>();

    public static List<JsonObject> ListaOggetti(JsonObject o, string chiave) =>
        o.TryGetPropertyValue(chiave, out var n) && n is JsonArray a
            ? a.OfType<JsonObject>().ToList()
            : new List<JsonObject>();
}
