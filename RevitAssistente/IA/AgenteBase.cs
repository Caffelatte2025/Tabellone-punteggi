using System.Text.Json.Nodes;
using RevitAssistente.Revit;
using RevitAssistente.Strumenti;

namespace RevitAssistente.IA;

/// <summary>
/// Parte comune a tutti i motori di IA (Claude, Gemini): istruzioni, esecuzione degli
/// strumenti in Revit e richiesta di conferma. Ogni motore implementa solo il dialogo con il suo servizio.
/// </summary>
public abstract class AgenteBase
{
    protected const int MaxGiri = 30;
    private const int MaxCaratteriRisultato = 20000;

    protected const string Istruzioni = """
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
        - L'utente può allegare immagini (screenshot di Revit, viste esportate, foto, schizzi). Usale per capire
          di quale parte del progetto parla, poi individua gli elementi reali con gli strumenti prima di modificarli.
          Non dedurre id o nomi esatti dall'immagine: verificali.
        - Ogni messaggio può iniziare con [Contesto Revit], che riporta la vista attiva e gli elementi selezionati.
          Quando l'utente dice "questi", "quelli selezionati", "questo muro" ecc. si riferisce alla selezione:
          usa quegli id (ids) negli strumenti.
        - Rispondi in italiano, in modo breve e concreto. Alla fine riassumi cosa hai fatto e cosa resta da verificare.
        """;

    private readonly EsecutoreRevit _esecutore;

    protected AgenteBase(Configurazione config, EsecutoreRevit esecutore)
    {
        _esecutore = esecutore;
        ConfermaAutomatica = config.ConfermaAutomatica;
    }

    /// <summary>Testo dell'assistente da mostrare in chat.</summary>
    public event Action<string>? Risposta;
    /// <summary>Messaggi di stato (es. "Eseguo crea_abaco...").</summary>
    public event Action<string>? Stato;
    /// <summary>Chiede all'utente di confermare una modifica: (riepilogo, anteprima) → sì/no.</summary>
    public Func<string, string?, Task<bool>>? ChiediConferma { get; set; }
    public bool ConfermaAutomatica { get; set; }

    /// <summary>Nome del motore, mostrato all'utente.</summary>
    public abstract string NomeMotore { get; }
    public abstract Task Invia(string testoUtente, IReadOnlyList<Allegato> immagini, CancellationToken annulla);
    public abstract void NuovaConversazione();

    protected void Dire(string testo) => Risposta?.Invoke(testo);
    protected void Segnala(string testo) => Stato?.Invoke(testo);

    protected static string DescrizioneStrumento(Strumento s) =>
        s.Modifica ? s.Descrizione + " [Modifica il modello: richiede conferma dell'utente.]" : s.Descrizione;

    /// <summary>Esegue in Revit lo strumento richiesto dall'IA, con anteprima e conferma se modifica il modello.</summary>
    protected async Task<(string esito, bool errore)> EseguiStrumento(string nome, JsonObject input, CancellationToken annulla)
    {
        var strumento = Registro.Trova(nome);
        if (strumento == null) return ($"Strumento '{nome}' inesistente.", true);

        try
        {
            if (strumento.Modifica && !ConfermaAutomatica)
            {
                Segnala($"Preparo l'anteprima di {nome}...");
                var anteprima = await _esecutore.Esegui(app => strumento.Anteprima(app, input) ?? "");
                var ok = ChiediConferma != null && await ChiediConferma(strumento.Riepilogo(input), anteprima);
                if (!ok) return ("L'utente NON ha confermato l'operazione, che quindi non è stata eseguita.", false);
            }

            annulla.ThrowIfCancellationRequested();
            Segnala($"Eseguo {nome}...");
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
