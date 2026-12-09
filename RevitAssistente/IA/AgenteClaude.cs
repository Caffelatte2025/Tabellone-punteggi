using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RevitAssistente.Revit;
using RevitAssistente.Strumenti;

namespace RevitAssistente.IA;

/// <summary>
/// Motore Claude (Anthropic), tramite l'API Messages con uso degli strumenti.
/// Si usa HTTP diretto invece dell'SDK ufficiale perché l'SDK richiede System.Text.Json 10,
/// mentre Revit 2026 carica la versione 8: le due non convivono nello stesso processo.
/// </summary>
public class AgenteClaude : AgenteBase
{
    private const string Indirizzo = "https://api.anthropic.com/v1/messages";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };

    private readonly Configurazione _config;
    private readonly JsonArray _messaggi = new();
    private readonly JsonArray _strumenti = new();

    public override string NomeMotore => $"Claude ({_config.Modello})";

    public AgenteClaude(Configurazione config, EsecutoreRevit esecutore) : base(config, esecutore)
    {
        _config = config;
        foreach (var s in Registro.Tutti)
        {
            var schema = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = JsonSerializer.SerializeToNode(s.Proprieta),
            };
            if (s.Obbligatori.Length > 0)
                schema["required"] = new JsonArray(s.Obbligatori.Select(o => (JsonNode?)JsonValue.Create(o)).ToArray());

            _strumenti.Add(new JsonObject
            {
                ["name"] = s.Nome,
                ["description"] = DescrizioneStrumento(s),
                ["input_schema"] = schema,
            });
        }
    }

    public override void NuovaConversazione() => _messaggi.Clear();

    public override async Task Invia(string testoUtente, IReadOnlyList<Allegato> immagini, CancellationToken annulla)
    {
        // Se qualcosa va storto a metà, la conversazione torna a com'era prima della domanda,
        // così non restano chiamate a strumenti senza risposta (che l'API rifiuterebbe).
        var inizio = _messaggi.Count;
        try
        {
            if (!await Ciclo(testoUtente, immagini, annulla)) Ripristina(inizio);
        }
        catch
        {
            Ripristina(inizio);
            throw;
        }
    }

    private void Ripristina(int inizio)
    {
        while (_messaggi.Count > inizio) _messaggi.RemoveAt(_messaggi.Count - 1);
    }

    /// <returns>false se il turno va scartato (rifiuto o risposta troncata).</returns>
    private async Task<bool> Ciclo(string testoUtente, IReadOnlyList<Allegato> immagini, CancellationToken annulla)
    {
        var contenutoUtente = new JsonArray();
        foreach (var img in immagini)
            contenutoUtente.Add(new JsonObject
            {
                ["type"] = img.EPdf ? "document" : "image",
                ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = img.TipoMime, ["data"] = img.Base64 },
            });
        contenutoUtente.Add(new JsonObject { ["type"] = "text", ["text"] = testoUtente });
        _messaggi.Add(new JsonObject { ["role"] = "user", ["content"] = contenutoUtente });

        for (int giro = 0; giro < MaxGiri; giro++)
        {
            annulla.ThrowIfCancellationRequested();
            Segnala("Sto ragionando...");

            var risposta = await Chiama(annulla);
            var contenuto = risposta["content"] as JsonArray ?? new JsonArray();

            // La risposta va rimandata identica nel turno successivo (blocchi di ragionamento compresi)
            _messaggi.Add(new JsonObject { ["role"] = "assistant", ["content"] = contenuto.DeepClone() });

            foreach (var blocco in contenuto.OfType<JsonObject>())
            {
                if (blocco["type"]?.ToString() == "text" && blocco["text"]?.ToString() is { } t && !string.IsNullOrWhiteSpace(t))
                    Dire(t);
            }

            var motivo = risposta["stop_reason"]?.ToString() ?? "";
            if (motivo == "refusal")
            {
                Dire("La richiesta è stata rifiutata dai filtri di sicurezza del modello. Prova a riformularla.");
                return false;
            }
            if (motivo == "max_tokens")
            {
                Dire("(Risposta interrotta perché troppo lunga. Prova a chiedere una cosa alla volta.)");
                return false;
            }
            if (motivo != "tool_use") return true;

            var risultati = new JsonArray();
            foreach (var blocco in contenuto.OfType<JsonObject>().Where(b => b["type"]?.ToString() == "tool_use"))
            {
                var nome = blocco["name"]?.ToString() ?? "";
                var input = blocco["input"]?.DeepClone() as JsonObject ?? new JsonObject();
                var (esito, errore) = await EseguiStrumento(nome, input, annulla);
                risultati.Add(new JsonObject
                {
                    ["type"] = "tool_result",
                    ["tool_use_id"] = blocco["id"]?.ToString(),
                    ["content"] = esito,
                    ["is_error"] = errore,
                });
            }
            _messaggi.Add(new JsonObject { ["role"] = "user", ["content"] = risultati });
        }

        Dire("Mi sono fermato: troppi passaggi consecutivi. Dimmi se devo continuare.");
        return true;
    }

    private async Task<JsonObject> Chiama(CancellationToken annulla)
    {
        var corpo = new JsonObject
        {
            ["model"] = _config.Modello,
            ["max_tokens"] = 16000,
            ["system"] = Istruzioni,
            ["messages"] = _messaggi.DeepClone(),
            ["tools"] = _strumenti.DeepClone(),
            ["output_config"] = new JsonObject { ["effort"] = "high" },
            // Se un filtro di sicurezza rifiuta per errore, l'API riprova col modello di ripiego consigliato
            ["fallbacks"] = "default",
        };

        for (int tentativo = 0; ; tentativo++)
        {
            using var richiesta = new HttpRequestMessage(HttpMethod.Post, Indirizzo)
            {
                Content = new StringContent(corpo.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            richiesta.Headers.Add("x-api-key", _config.ApiKey);
            richiesta.Headers.Add("anthropic-version", "2023-06-01");
            richiesta.Headers.Add("anthropic-beta", "server-side-fallback-2026-07-01");

            using var risposta = await Http.SendAsync(richiesta, annulla);
            var testo = await risposta.Content.ReadAsStringAsync(annulla);

            if (risposta.IsSuccessStatusCode)
                return JsonNode.Parse(testo) as JsonObject ?? throw new InvalidOperationException("Risposta di Claude non valida.");

            var codice = (int)risposta.StatusCode;
            if ((codice is 429 or 500 or 529) && tentativo < 2)
            {
                Segnala("Servizio occupato, attendo e riprovo...");
                await Task.Delay(TimeSpan.FromSeconds(15 * (tentativo + 1)), annulla);
                continue;
            }

            string dettaglio;
            try { dettaglio = JsonNode.Parse(testo)?["error"]?["message"]?.ToString() ?? testo; }
            catch { dettaglio = testo; }

            throw new InvalidOperationException(codice switch
            {
                401 => "Chiave Anthropic non valida. Controlla \"api_key\" nel config.json.",
                402 or 403 => "Account Anthropic senza credito o non autorizzato: " + dettaglio,
                404 => $"Il modello '{_config.Modello}' non è disponibile. Cambia \"modello\" nel config.json. ({dettaglio})",
                429 => "Limite di richieste raggiunto. Aspetta un minuto e riprova. " + dettaglio,
                _ => $"Errore Claude {codice}: {dettaglio}",
            });
        }
    }
}
