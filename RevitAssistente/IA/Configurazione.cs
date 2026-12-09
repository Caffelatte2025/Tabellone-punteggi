using System.Text.Json;

namespace RevitAssistente.IA;

/// <summary>
/// Impostazioni lette da %AppData%\RevitAssistente\config.json, ad esempio:
/// { "api_key": "sk-ant-...", "modello": "claude-opus-5-5", "conferma_automatica": false }
/// In alternativa la chiave può stare nella variabile d'ambiente ANTHROPIC_API_KEY.
/// </summary>
public class Configurazione
{
    public string? ApiKey { get; set; }
    public string Modello { get; set; } = "claude-opus-5-5";
    public bool ConfermaAutomatica { get; set; }

    public static string Cartella =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevitAssistente");

    public static string Percorso => Path.Combine(Cartella, "config.json");

    public static Configurazione Carica()
    {
        var c = new Configurazione();
        if (File.Exists(Percorso))
        {
            using var json = JsonDocument.Parse(File.ReadAllText(Percorso));
            var r = json.RootElement;
            if (r.TryGetProperty("api_key", out var k)) c.ApiKey = k.GetString();
            if (r.TryGetProperty("modello", out var m) && m.GetString() is { Length: > 0 } mod) c.Modello = mod;
            if (r.TryGetProperty("conferma_automatica", out var a)) c.ConfermaAutomatica = a.ValueKind == JsonValueKind.True;
        }
        if (string.IsNullOrWhiteSpace(c.ApiKey))
            c.ApiKey = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
        return c;
    }

    /// <summary>Crea un config.json di esempio se non esiste, così l'utente sa dove scrivere la chiave.</summary>
    public static void CreaEsempioSeManca()
    {
        if (File.Exists(Percorso)) return;
        Directory.CreateDirectory(Cartella);
        File.WriteAllText(Percorso,
            "{\n  \"api_key\": \"\",\n  \"modello\": \"claude-opus-5-5\",\n  \"conferma_automatica\": false\n}\n");
    }
}
