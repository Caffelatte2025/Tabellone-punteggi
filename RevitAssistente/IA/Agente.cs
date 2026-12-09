using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Models.Beta.Messages;
using RevitAssistente.Revit;
using RevitAssistente.Strumenti;

namespace RevitAssistente.IA;

/// <summary>
/// Ciclo dell'assistente: manda la conversazione a Claude, esegue in Revit gli strumenti
/// che Claude chiede (chiedendo conferma per quelli che modificano il modello) e
/// rimanda i risultati finché Claude non ha finito.
/// </summary>
public class Agente
{
    private const int MaxGiri = 30;
    private const int MaxCaratteriRisultato = 20000;

    private const string Istruzioni = """
        Sei un assistente BIM integrato in Autodesk Revit 2026, per uno studio di progettazione italiano.
        Aiuti l'utente in modellazione, abachi, filtri, tavole, materiali, parametri, informatizzazione e computo,
        usando gli strumenti a disposizione per leggere e modificare il modello aperto.

        Come lavorare:
        - Prima di modificare, raccogli i nomi esatti: usa info_modello, cerca_elementi e leggi_parametri.
          Non inventare nomi di tipi, livelli, viste, parametri o campi di abaco: verificali.
        - Le coordinate e le quote che passi agli strumenti sono in metri. I valori numerici dei parametri
          e dei filtri sono nelle unità del progetto (controlla come appaiono in leggi_parametri).
        - Gli strumenti che modificano il modello chiedono conferma all'utente. Se l'utente rifiuta, non riprovare
          la stessa azione: chiedi come vuole procedere.
        - Per operazioni su molti elementi, prima conta gli elementi coinvolti con cerca_elementi (raggruppa=true).
        - Se una richiesta non è realizzabile con gli strumenti disponibili, dillo chiaramente e spiega come farla a mano in Revit.
        - Per il computo, esporta le quantità e, se l'utente lo chiede, proponi l'abbinamento alle voci di prezzario
          indicando che i prezzi vanno verificati sul prezzario regionale di riferimento.
        - Rispondi in italiano, in modo breve e concreto. Alla fine riassumi cosa hai fatto e cosa resta da verificare.
        """;

    private readonly AnthropicClient _client;
    private readonly Configurazione _config;
    private readonly EsecutoreRevit _esecutore;
    private readonly List<BetaMessageParam> _messaggi = new();
    private readonly List<BetaToolUnion> _strumenti;

    /// <summary>Testo dell'assistente da mostrare in chat.</summary>
    public event Action<string>? Risposta;
    /// <summary>Messaggi di stato (es. "Eseguo crea_abaco...").</summary>
    public event Action<string>? Stato;
    /// <summary>Chiede all'utente di confermare una modifica: (riepilogo, anteprima) → sì/no.</summary>
    public Func<string, string?, Task<bool>>? ChiediConferma { get; set; }

    public bool ConfermaAutomatica { get; set; }

    public Agente(Configurazione config, EsecutoreRevit esecutore)
    {
        _config = config;
        _esecutore = esecutore;
        ConfermaAutomatica = config.ConfermaAutomatica;
        _client = new AnthropicClient { ApiKey = config.ApiKey };
        _strumenti = Registro.Tutti.Select(Definizione).ToList();
    }

    public void NuovaConversazione() => _messaggi.Clear();

    private static BetaToolUnion Definizione(Strumento s)
    {
        var tool = new BetaTool
        {
            Name = s.Nome,
            Description = s.Modifica ? s.Descrizione + " [Modifica il modello: richiede conferma dell'utente.]" : s.Descrizione,
            InputSchema = new InputSchema
            {
                Properties = s.Proprieta.ToDictionary(kv => kv.Key, kv => JsonSerializer.SerializeToElement(kv.Value)),
                Required = s.Obbligatori,
            },
        };
        return tool;
    }

    public async Task Invia(string testoUtente, CancellationToken annulla)
    {
        // Se qualcosa va storto a metà, la conversazione torna a com'era prima di questa domanda,
        // così non restano chiamate a strumenti senza risposta (che l'API rifiuterebbe).
        var inizio = _messaggi.Count;
        try
        {
            await Ciclo(testoUtente, annulla);
        }
        catch
        {
            _messaggi.RemoveRange(inizio, _messaggi.Count - inizio);
            throw;
        }
    }

    private async Task Ciclo(string testoUtente, CancellationToken annulla)
    {
        var inizio = _messaggi.Count;
        _messaggi.Add(new BetaUserMessageParam { Content = testoUtente });

        for (int giro = 0; giro < MaxGiri; giro++)
        {
            annulla.ThrowIfCancellationRequested();
            Stato?.Invoke("Sto ragionando...");

            var risposta = await _client.Beta.Messages.Create(new MessageCreateParams
            {
                Model = _config.Modello,
                MaxTokens = 16000,
                System = Istruzioni,
                Messages = _messaggi,
                Tools = _strumenti,
                OutputConfig = new BetaOutputConfig { Effort = Effort.High },
                // Se un filtro di sicurezza rifiuta la richiesta per errore, l'API la riprova
                // automaticamente con il modello di ripiego consigliato.
                Betas = ["server-side-fallback-2026-07-01"],
                Fallbacks = new Default(),
            });

            // La risposta va rimandata identica nel turno successivo (blocchi di ragionamento compresi)
            _messaggi.Add(new BetaAssistantMessageParam
            {
                Content = risposta.Content.Select(b => new BetaContentBlockParam(b.Json)).ToList()
            });

            foreach (var blocco in risposta.Content)
            {
                if (blocco.TryPickText(out var testo) && !string.IsNullOrWhiteSpace(testo.Text))
                    Risposta?.Invoke(testo.Text);
            }

            var motivo = risposta.StopReason?.Raw() ?? "";
            if (motivo == "refusal")
            {
                Risposta?.Invoke("La richiesta è stata rifiutata dai filtri di sicurezza del modello. Prova a riformularla.");
                _messaggi.RemoveRange(inizio, _messaggi.Count - inizio);
                return;
            }
            if (motivo == "max_tokens")
            {
                // La risposta troncata può contenere una chiamata a strumento incompleta: annulliamo il turno.
                Risposta?.Invoke("(Risposta interrotta perché troppo lunga. Prova a chiedere una cosa alla volta.)");
                _messaggi.RemoveRange(inizio, _messaggi.Count - inizio);
                return;
            }
            if (motivo != "tool_use") return;

            var risultati = new List<BetaContentBlockParam>();
            foreach (var blocco in risposta.Content)
            {
                if (!blocco.TryPickToolUse(out var chiamata)) continue;
                var (esito, errore) = await EseguiStrumento(chiamata.Name, chiamata.Input, annulla);
                risultati.Add(new BetaToolResultBlockParam
                {
                    ToolUseID = chiamata.ID,
                    Content = esito,
                    IsError = errore,
                });
            }
            _messaggi.Add(new BetaUserMessageParam { Content = risultati });
        }

        Risposta?.Invoke("Mi sono fermato: troppi passaggi consecutivi. Dimmi se devo continuare.");
    }

    private async Task<(string esito, bool errore)> EseguiStrumento(
        string nome, IReadOnlyDictionary<string, JsonElement> argomenti, CancellationToken annulla)
    {
        var strumento = Registro.Trova(nome);
        if (strumento == null) return ($"Strumento '{nome}' inesistente.", true);

        var input = JsonSerializer.SerializeToNode(argomenti) as JsonObject ?? new JsonObject();
        try
        {
            if (strumento.Modifica && !ConfermaAutomatica)
            {
                Stato?.Invoke($"Preparo l'anteprima di {nome}...");
                var anteprima = await _esecutore.Esegui(app => strumento.Anteprima(app, input) ?? "");
                var ok = ChiediConferma != null && await ChiediConferma(strumento.Riepilogo(input), anteprima);
                if (!ok) return ("L'utente NON ha confermato l'operazione, che quindi non è stata eseguita.", false);
            }

            annulla.ThrowIfCancellationRequested();
            Stato?.Invoke($"Eseguo {nome}...");
            var risultato = await _esecutore.Esegui(app => strumento.Esegui(app, input));
            if (risultato.Length > MaxCaratteriRisultato)
                risultato = risultato[..MaxCaratteriRisultato] + "\n... (risultato troncato)";
            return (risultato, false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return ($"Errore: {ex.Message}", true);
        }
    }
}
