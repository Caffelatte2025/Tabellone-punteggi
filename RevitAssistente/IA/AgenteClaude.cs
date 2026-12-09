using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Models.Beta.Messages;
using RevitAssistente.Revit;
using RevitAssistente.Strumenti;

namespace RevitAssistente.IA;

/// <summary>
/// Motore Claude (Anthropic): manda la conversazione a Claude, esegue in Revit gli strumenti
/// che chiede e rimanda i risultati finché non ha finito.
/// </summary>
public class AgenteClaude : AgenteBase
{
    private readonly AnthropicClient _client;
    private readonly Configurazione _config;
    private readonly List<BetaMessageParam> _messaggi = new();
    private readonly List<BetaToolUnion> _strumenti;

    public override string NomeMotore => $"Claude ({_config.Modello})";

    public AgenteClaude(Configurazione config, EsecutoreRevit esecutore) : base(config, esecutore)
    {
        _config = config;
        _client = new AnthropicClient { ApiKey = config.ApiKey };
        _strumenti = Registro.Tutti.Select(Definizione).ToList();
    }

    public override void NuovaConversazione() => _messaggi.Clear();

    private static BetaToolUnion Definizione(Strumento s)
    {
        var tool = new BetaTool
        {
            Name = s.Nome,
            Description = DescrizioneStrumento(s),
            InputSchema = new InputSchema
            {
                Properties = s.Proprieta.ToDictionary(kv => kv.Key, kv => JsonSerializer.SerializeToElement(kv.Value)),
                Required = s.Obbligatori,
            },
        };
        return tool;
    }

    public override async Task Invia(string testoUtente, CancellationToken annulla)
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
            Segnala("Sto ragionando...");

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
                    Dire(testo.Text);
            }

            var motivo = risposta.StopReason?.Raw() ?? "";
            if (motivo == "refusal")
            {
                Dire("La richiesta è stata rifiutata dai filtri di sicurezza del modello. Prova a riformularla.");
                _messaggi.RemoveRange(inizio, _messaggi.Count - inizio);
                return;
            }
            if (motivo == "max_tokens")
            {
                // La risposta troncata può contenere una chiamata a strumento incompleta: annulliamo il turno.
                Dire("(Risposta interrotta perché troppo lunga. Prova a chiedere una cosa alla volta.)");
                _messaggi.RemoveRange(inizio, _messaggi.Count - inizio);
                return;
            }
            if (motivo != "tool_use") return;

            var risultati = new List<BetaContentBlockParam>();
            foreach (var blocco in risposta.Content)
            {
                if (!blocco.TryPickToolUse(out var chiamata)) continue;
                var (esito, errore) = await EseguiStrumento(chiamata.Name, JsonSerializer.SerializeToNode(chiamata.Input) as JsonObject ?? new JsonObject(), annulla);
                risultati.Add(new BetaToolResultBlockParam
                {
                    ToolUseID = chiamata.ID,
                    Content = esito,
                    IsError = errore,
                });
            }
            _messaggi.Add(new BetaUserMessageParam { Content = risultati });
        }

        Dire("Mi sono fermato: troppi passaggi consecutivi. Dimmi se devo continuare.");
    }
}
