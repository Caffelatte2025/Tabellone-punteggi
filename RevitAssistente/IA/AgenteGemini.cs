using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RevitAssistente.Revit;
using RevitAssistente.Strumenti;

namespace RevitAssistente.IA;

/// <summary>
/// Motore Gemini (Google), tramite l'API REST generateContent con chiamata di funzioni.
/// La chiave si crea gratis su aistudio.google.com.
/// </summary>
public class AgenteGemini : AgenteBase
{
    private const string Indirizzo = "https://generativelanguage.googleapis.com/v1beta/models/";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };

    private readonly Configurazione _config;
    private readonly JsonArray _contenuti = new();
    private readonly JsonArray _strumenti;

    public override string NomeMotore => $"Gemini ({_config.ModelloGemini})";

    public AgenteGemini(Configurazione config, EsecutoreRevit esecutore) : base(config, esecutore)
    {
        _config = config;
        var dichiarazioni = new JsonArray();
        foreach (var s in Registro.Tutti)
        {
            var schema = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = JsonSerializer.SerializeToNode(s.Proprieta),
            };
            if (s.Obbligatori.Length > 0)
                schema["required"] = new JsonArray(s.Obbligatori.Select(o => (JsonNode?)JsonValue.Create(o)).ToArray());

            dichiarazioni.Add(new JsonObject
            {
                ["name"] = s.Nome,
                ["description"] = DescrizioneStrumento(s),
                ["parametersJsonSchema"] = schema,
            });
        }
        _strumenti = new JsonArray(new JsonObject { ["functionDeclarations"] = dichiarazioni });
    }

    public override void NuovaConversazione() => _contenuti.Clear();

    public override async Task Invia(string testoUtente, IReadOnlyList<Allegato> immagini, CancellationToken annulla)
    {
        // In caso di errore la conversazione torna com'era prima della domanda
        var inizio = _contenuti.Count;
        try
        {
            await Ciclo(testoUtente, immagini, annulla);
        }
        catch
        {
            while (_contenuti.Count > inizio) _contenuti.RemoveAt(_contenuti.Count - 1);
            throw;
        }
    }

    private async Task Ciclo(string testoUtente, IReadOnlyList<Allegato> immagini, CancellationToken annulla)
    {
        var parti = new JsonArray();
        foreach (var img in immagini)
            parti.Add(new JsonObject { ["inlineData"] = new JsonObject { ["mimeType"] = img.TipoMime, ["data"] = img.Base64 } });
        parti.Add(new JsonObject { ["text"] = testoUtente });
        _contenuti.Add(new JsonObject { ["role"] = "user", ["parts"] = parti });

        for (int giro = 0; giro < MaxGiri; giro++)
        {
            annulla.ThrowIfCancellationRequested();
            Segnala("Sto ragionando...");

            var risposta = await Chiama(annulla);
            var candidato = (risposta["candidates"] as JsonArray)?.FirstOrDefault() as JsonObject;
            if (candidato == null)
            {
                var blocco = risposta["promptFeedback"]?["blockReason"]?.ToString();
                throw new InvalidOperationException(blocco != null
                    ? $"Gemini ha bloccato la richiesta ({blocco}). Prova a riformularla."
                    : "Gemini non ha restituito risposte.");
            }

            var motivo = candidato["finishReason"]?.ToString() ?? "";
            var contenuto = candidato["content"] as JsonObject;
            var partiRisposta = contenuto?["parts"] as JsonArray ?? new JsonArray();

            // Il contenuto del modello va rimandato così com'è (contiene anche le "firme" del ragionamento)
            if (contenuto != null)
            {
                contenuto["role"] = "model";
                _contenuti.Add(contenuto.DeepClone());
            }

            var chiamate = new List<JsonObject>();
            foreach (var parte in partiRisposta.OfType<JsonObject>())
            {
                if (parte["thought"]?.GetValue<bool>() == true) continue;
                if (parte["text"] is JsonNode t && !string.IsNullOrWhiteSpace(t.ToString())) Dire(t.ToString());
                if (parte["functionCall"] is JsonObject fc) chiamate.Add(fc);
            }

            if (chiamate.Count == 0)
            {
                if (motivo == "MAX_TOKENS") Dire("(Risposta interrotta perché troppo lunga. Prova a chiedere una cosa alla volta.)");
                else if (motivo is "SAFETY" or "PROHIBITED_CONTENT" or "BLOCKLIST" or "RECITATION")
                    Dire($"Gemini ha interrotto la risposta ({motivo}). Prova a riformulare la richiesta.");
                else if (contenuto == null || partiRisposta.Count == 0)
                    Dire($"Gemini non ha risposto (motivo: {motivo}). Riprova.");
                return;
            }

            var risposte = new JsonArray();
            foreach (var fc in chiamate)
            {
                var nome = fc["name"]?.ToString() ?? "";
                var argomenti = fc["args"] as JsonObject ?? new JsonObject();
                var (esito, errore) = await EseguiStrumento(nome, (JsonObject)argomenti.DeepClone(), annulla);

                var fr = new JsonObject
                {
                    ["name"] = nome,
                    ["response"] = errore ? new JsonObject { ["error"] = esito } : new JsonObject { ["result"] = esito },
                };
                if (fc["id"] is JsonNode id) fr["id"] = id.DeepClone();
                risposte.Add(new JsonObject { ["functionResponse"] = fr });
            }
            _contenuti.Add(new JsonObject { ["role"] = "user", ["parts"] = risposte });
        }

        Dire("Mi sono fermato: troppi passaggi consecutivi. Dimmi se devo continuare.");
    }

    private async Task<JsonObject> Chiama(CancellationToken annulla)
    {
        var corpo = new JsonObject
        {
            ["systemInstruction"] = new JsonObject
            {
                ["parts"] = new JsonArray(new JsonObject { ["text"] = Istruzioni }),
            },
            ["contents"] = _contenuti.DeepClone(),
            ["tools"] = _strumenti.DeepClone(),
        };

        // Il limite gratuito si esaurisce in fretta con tante chiamate di fila: in caso di 429 riproviamo un paio di volte
        var modelloCercato = false;
        for (int tentativo = 0; ; tentativo++)
        {
            using var richiesta = new HttpRequestMessage(HttpMethod.Post,
                $"{Indirizzo}{Uri.EscapeDataString(_config.ModelloGemini)}:generateContent")
            {
                Content = new StringContent(corpo.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            richiesta.Headers.Add("x-goog-api-key", _config.GeminiApiKey);
            richiesta.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var risposta = await Http.SendAsync(richiesta, annulla);
            var testo = await risposta.Content.ReadAsStringAsync(annulla);

            if (risposta.IsSuccessStatusCode)
                return JsonNode.Parse(testo) as JsonObject ?? throw new InvalidOperationException("Risposta di Gemini non valida.");

            if ((risposta.StatusCode == HttpStatusCode.TooManyRequests || (int)risposta.StatusCode == 503) && tentativo < 2)
            {
                Segnala("Limite di richieste raggiunto, attendo e riprovo...");
                await Task.Delay(TimeSpan.FromSeconds(20 * (tentativo + 1)), annulla);
                continue;
            }

            string dettaglio;
            try { dettaglio = JsonNode.Parse(testo)?["error"]?["message"]?.ToString() ?? testo; }
            catch { dettaglio = testo; }

            // Modello ritirato o inesistente: ne cerchiamo uno disponibile per questa chiave e lo salviamo
            if ((int)risposta.StatusCode == 404 && !modelloCercato)
            {
                modelloCercato = true;
                var nuovo = await TrovaModelloDisponibile(dettaglio, annulla);
                if (nuovo != null && nuovo != _config.ModelloGemini)
                {
                    var vecchio = _config.ModelloGemini;
                    _config.ModelloGemini = nuovo;
                    Configurazione.SalvaModelloGemini(nuovo);
                    Dire($"Il modello '{vecchio}' non è disponibile: passo a '{nuovo}' e lo salvo nel config.json.");
                    continue;
                }
            }

            throw new InvalidOperationException((int)risposta.StatusCode switch
            {
                400 when dettaglio.Contains("API key", StringComparison.OrdinalIgnoreCase) =>
                    "Chiave Gemini non valida. Controlla \"gemini_api_key\" nel config.json.",
                403 => "Chiave Gemini non autorizzata: " + dettaglio,
                404 => $"Il modello '{_config.ModelloGemini}' non è disponibile. Cambia \"modello_gemini\" nel config.json. ({dettaglio})",
                429 => "Hai raggiunto il limite gratuito di Gemini. Aspetta qualche minuto (o fino a domani se è il limite giornaliero). " + dettaglio,
                _ => $"Errore Gemini {(int)risposta.StatusCode}: {dettaglio}",
            });
        }
    }

    /// <summary>
    /// Sceglie un modello utilizzabile: prima quello suggerito da Google nel messaggio d'errore,
    /// altrimenti il miglior modello "flash" tra quelli che la chiave può usare.
    /// </summary>
    private async Task<string?> TrovaModelloDisponibile(string messaggioErrore, CancellationToken annulla)
    {
        Segnala("Cerco un modello Gemini disponibile...");
        var disponibili = new List<string>();
        try
        {
            using var richiesta = new HttpRequestMessage(HttpMethod.Get, Indirizzo.TrimEnd('/') + "?pageSize=1000");
            richiesta.Headers.Add("x-goog-api-key", _config.GeminiApiKey);
            using var risposta = await Http.SendAsync(richiesta, annulla);
            if (risposta.IsSuccessStatusCode && JsonNode.Parse(await risposta.Content.ReadAsStringAsync(annulla)) is JsonObject elenco)
            {
                foreach (var m in (elenco["models"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
                {
                    var metodi = (m["supportedGenerationMethods"] as JsonArray)?.Select(x => x?.ToString()) ?? Enumerable.Empty<string?>();
                    var nome = m["name"]?.ToString()?.Replace("models/", "");
                    if (nome != null && metodi.Contains("generateContent")) disponibili.Add(nome);
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { /* se l'elenco non arriva, proviamo col suggerimento del messaggio */ }

        // 1) Suggerimento di Google nel messaggio, es. "use models/gemini-3.5-flash-lite"
        foreach (System.Text.RegularExpressions.Match m in
                 System.Text.RegularExpressions.Regex.Matches(messaggioErrore, @"models/([a-z0-9][a-z0-9.\-]*[a-z0-9])"))
        {
            var nome = m.Groups[1].Value;
            if (nome != _config.ModelloGemini && (disponibili.Count == 0 || disponibili.Contains(nome))) return nome;
        }

        // 2) Il "flash" stabile con il numero di versione più alto (escludendo modelli speciali)
        string[] esclusi = { "image", "tts", "audio", "live", "embedding", "vision", "exp", "learnlm" };
        double Versione(string n) =>
            System.Text.RegularExpressions.Regex.Match(n, @"gemini-(\d+(?:\.\d+)?)") is { Success: true } v
                ? double.Parse(v.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;

        return disponibili
            .Where(n => n.StartsWith("gemini-") && n.Contains("flash") && !esclusi.Any(e => n.Contains(e)))
            .OrderByDescending(n => !n.Contains("preview"))
            .ThenByDescending(Versione)
            .ThenBy(n => n.Contains("lite"))
            .ThenBy(n => n.Length)
            .FirstOrDefault();
    }
}
