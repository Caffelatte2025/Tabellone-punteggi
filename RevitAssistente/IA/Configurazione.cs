using System.Text.Json;

namespace RevitAssistente.IA;

/// <summary>
/// Impostazioni lette da %AppData%\RevitAssistente\config.json, ad esempio:
/// {
///   "motore": "gemini",
///   "gemini_api_key": "...",  "modello_gemini": "gemini-3.5-flash-lite",
///   "api_key": "sk-ant-...",  "modello": "claude-opus-5-5",
///   "conferma_automatica": false
/// }
/// Le chiavi possono stare anche nelle variabili d'ambiente GEMINI_API_KEY e ANTHROPIC_API_KEY.
/// </summary>
public class Configurazione
{
    /// <summary>"gemini" oppure "claude".</summary>
    public string Motore { get; set; } = "gemini";

    public string? ApiKey { get; set; }
    public string Modello { get; set; } = "claude-opus-5-5";

    public string? GeminiApiKey { get; set; }
    public string ModelloGemini { get; set; } = "gemini-3.5-flash-lite";

    public bool ConfermaAutomatica { get; set; }
    public bool AggiornamentiAutomatici { get; set; } = true;

    public bool UsaGemini => !string.Equals(Motore, "claude", StringComparison.OrdinalIgnoreCase);
    public string? ChiaveAttiva => UsaGemini ? GeminiApiKey : ApiKey;

    public static string Cartella =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevitAssistente");

    public static string Percorso => Path.Combine(Cartella, "config.json");

    public static Configurazione Carica()
    {
        var c = new Configurazione();
        if (File.Exists(Percorso))
        {
            using var json = JsonDocument.Parse(File.ReadAllText(Percorso),
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var r = json.RootElement;
            string? Leggi(string chiave) =>
                r.TryGetProperty(chiave, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s.Trim() : null;

            c.Motore = Leggi("motore") ?? c.Motore;
            c.ApiKey = Leggi("api_key");
            c.Modello = Leggi("modello") ?? c.Modello;
            c.GeminiApiKey = Leggi("gemini_api_key");
            c.ModelloGemini = Leggi("modello_gemini") ?? c.ModelloGemini;
            if (r.TryGetProperty("conferma_automatica", out var a)) c.ConfermaAutomatica = a.ValueKind == JsonValueKind.True;
            if (r.TryGetProperty("aggiornamenti_automatici", out var ag)) c.AggiornamentiAutomatici = ag.ValueKind != JsonValueKind.False;
        }
        c.ApiKey ??= Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
        c.GeminiApiKey ??= Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        return c;
    }

    /// <summary>Crea un config.json di esempio se non esiste, così l'utente sa dove scrivere la chiave.</summary>
    public static void CreaEsempioSeManca()
    {
        if (File.Exists(Percorso)) return;
        Directory.CreateDirectory(Cartella);
        File.WriteAllText(Percorso, """
            {
              "motore": "gemini",

              "gemini_api_key": "",
              "modello_gemini": "gemini-3.5-flash-lite",

              "api_key": "",
              "modello": "claude-opus-5-5",

              "conferma_automatica": false,
              "aggiornamenti_automatici": true
            }
            """);
    }

    /// <summary>Aggiorna solo "modello_gemini" nel config.json, lasciando invariato il resto (chiavi comprese).</summary>
    public static void SalvaModelloGemini(string modello)
    {
        try
        {
            var radice = File.Exists(Percorso)
                ? System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Percorso), null,
                    new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as System.Text.Json.Nodes.JsonObject
                : null;
            radice ??= new System.Text.Json.Nodes.JsonObject();
            radice["modello_gemini"] = modello;
            Directory.CreateDirectory(Cartella);
            File.WriteAllText(Percorso, radice.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* se non si riesce a salvare, il modello vale comunque per questa sessione */ }
    }
}
