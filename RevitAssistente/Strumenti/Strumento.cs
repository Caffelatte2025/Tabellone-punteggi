using System.Text.Json.Nodes;
using Autodesk.Revit.UI;

namespace RevitAssistente.Strumenti;

/// <summary>
/// Uno "strumento" è un'azione che l'IA può chiedere di eseguire.
/// Gli strumenti con Modifica = true cambiano il modello e richiedono conferma.
/// </summary>
public abstract class Strumento
{
    public abstract string Nome { get; }
    public abstract string Descrizione { get; }
    public abstract bool Modifica { get; }

    /// <summary>Proprietà dello schema JSON di input (nome → definizione).</summary>
    public abstract Dictionary<string, object> Proprieta { get; }
    public virtual string[] Obbligatori => Array.Empty<string>();

    /// <summary>Eseguito da Revit nel contesto API (thread principale).</summary>
    public abstract string Esegui(UIApplication app, JsonObject input);

    /// <summary>
    /// Facoltativa: calcolata in Revit senza modificare nulla, prima della conferma
    /// (es. "saranno modificati 340 muri"). Null se non serve.
    /// </summary>
    public virtual string? Anteprima(UIApplication app, JsonObject input) => null;

    /// <summary>Testo mostrato all'utente nella richiesta di conferma.</summary>
    public virtual string Riepilogo(JsonObject input) => $"{Nome}: {input.ToJsonString()}";

    // ---------- Aiuti per scrivere gli schemi in modo compatto ----------

    protected static object Testo(string descr) => new { type = "string", description = descr };
    protected static object Numero(string descr) => new { type = "number", description = descr };
    protected static object Booleano(string descr) => new { type = "boolean", description = descr };
    protected static object ListaTesti(string descr) => new { type = "array", items = new { type = "string" }, description = descr };
    protected static object ListaNumeri(string descr) => new { type = "array", items = new { type = "integer" }, description = descr };
    protected static object Scelta(string descr, params string[] valori) => new { type = "string", @enum = valori, description = descr };

    /// <summary>Campi di selezione elementi condivisi (vedi Aiuti.Seleziona).</summary>
    protected static Dictionary<string, object> CampiSelezione(Dictionary<string, object>? altri = null)
    {
        var d = new Dictionary<string, object>
        {
            ["ids"] = ListaNumeri("Id degli elementi. In alternativa usa 'categoria' con i filtri."),
            ["categoria"] = Testo("Categoria Revit, es. 'Muri', 'Porte', 'Finestre', 'Pavimenti', 'Locali' o nome interno 'OST_Walls'."),
            ["livello"] = Testo("Filtra per nome del livello."),
            ["tipo"] = Testo("Filtra per nome di famiglia/tipo (contiene)."),
            ["parametro"] = Testo("Nome del parametro su cui filtrare."),
            ["operatore"] = Scelta("Operatore del filtro (default 'uguale').", "uguale", "diverso", "contiene", "vuoto", "non_vuoto", "assente"),
            ["valore"] = Testo("Valore di confronto del filtro, come appare in Revit."),
            ["solo_vista_attiva"] = Booleano("Considera solo gli elementi visibili nella vista attiva."),
        };
        if (altri != null) foreach (var kv in altri) d[kv.Key] = kv.Value;
        return d;
    }
}
