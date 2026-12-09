using System.Text;
using System.Text.Json.Nodes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitAssistente.Revit;

namespace RevitAssistente.Strumenti;

public class CreaParametroCondiviso : Strumento
{
    public override string Nome => "crea_parametro_condiviso";
    public override string Descrizione =>
        "Crea un parametro condiviso (o lo riusa se esiste già nel file) e lo associa alle categorie indicate, " +
        "come parametro di istanza o di tipo. Se il parametro è già nel progetto, aggiunge le categorie mancanti.";
    public override bool Modifica => true;
    public override Dictionary<string, object> Proprieta => new()
    {
        ["nome"] = Testo("Nome del parametro, es. 'Codice_WBS'."),
        ["tipo_dato"] = Scelta("Tipo di dato.", "testo", "numero", "intero", "lunghezza", "area", "volume", "si_no", "url", "materiale", "valuta"),
        ["categorie"] = ListaTesti("Categorie a cui associarlo, es. ['Muri','Pavimenti']."),
        ["istanza"] = Booleano("true = parametro di istanza (default), false = di tipo."),
        ["gruppo_proprieta"] = Scelta("Gruppo nella tavolozza Proprietà (default 'dati').", "dati", "dati_identita", "testo", "ifc", "costruzione", "generale", "quote"),
        ["gruppo_file"] = Testo("Gruppo nel file dei parametri condivisi (default 'Assistente IA')."),
        ["descrizione"] = Testo("Descrizione/tooltip del parametro."),
    };
    public override string[] Obbligatori => new[] { "nome", "tipo_dato", "categorie" };

    public override string Riepilogo(JsonObject input) =>
        $"Creare il parametro condiviso '{Json.Testo(input, "nome")}' ({Json.Testo(input, "tipo_dato")}, " +
        $"{(Json.Testo(input, "istanza") == "false" ? "tipo" : "istanza")}) sulle categorie: {string.Join(", ", Json.ListaTesti(input, "categorie"))}";

    private static ForgeTypeId Spec(string tipo) => tipo switch
    {
        "testo" => SpecTypeId.String.Text,
        "numero" => SpecTypeId.Number,
        "intero" => SpecTypeId.Int.Integer,
        "lunghezza" => SpecTypeId.Length,
        "area" => SpecTypeId.Area,
        "volume" => SpecTypeId.Volume,
        "si_no" => SpecTypeId.Boolean.YesNo,
        "url" => SpecTypeId.String.Url,
        "materiale" => SpecTypeId.Reference.Material,
        "valuta" => SpecTypeId.Currency,
        _ => throw new InvalidOperationException($"Tipo di dato '{tipo}' non supportato.")
    };

    private static ForgeTypeId Gruppo(string? g) => g switch
    {
        "dati_identita" => GroupTypeId.IdentityData,
        "testo" => GroupTypeId.Text,
        "ifc" => GroupTypeId.Ifc,
        "costruzione" => GroupTypeId.Construction,
        "generale" => GroupTypeId.General,
        "quote" => GroupTypeId.Geometry,
        _ => GroupTypeId.Data
    };

    public override string Esegui(UIApplication uiapp, JsonObject input)
    {
        var app = uiapp.Application;
        var doc = uiapp.ActiveUIDocument.Document;
        var nome = Json.TestoObbligatorio(input, "nome");
        var istanza = Json.Testo(input, "istanza") != "false";

        // File dei parametri condivisi: se non c'è, ne creiamo uno dell'assistente
        if (string.IsNullOrWhiteSpace(app.SharedParametersFilename) || !File.Exists(app.SharedParametersFilename))
        {
            var cartella = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevitAssistente");
            Directory.CreateDirectory(cartella);
            var percorso = Path.Combine(cartella, "ParametriCondivisi.txt");
            if (!File.Exists(percorso)) File.WriteAllText(percorso, "");
            app.SharedParametersFilename = percorso;
        }
        var file = app.OpenSharedParameterFile()
                   ?? throw new InvalidOperationException("Impossibile aprire il file dei parametri condivisi.");

        var nomeGruppo = Json.Testo(input, "gruppo_file") ?? "Assistente IA";
        var gruppo = file.Groups.get_Item(nomeGruppo) ?? file.Groups.Create(nomeGruppo);

        // Cerca in tutto il file, non solo nel gruppo, per non creare doppioni
        ExternalDefinition? definizione = null;
        foreach (DefinitionGroup g in file.Groups)
        {
            if (g.Definitions.get_Item(nome) is ExternalDefinition d) { definizione = d; break; }
        }
        var riusato = definizione != null;
        if (definizione == null)
        {
            var opzioni = new ExternalDefinitionCreationOptions(nome, Spec(Json.TestoObbligatorio(input, "tipo_dato")))
            {
                Description = Json.Testo(input, "descrizione") ?? ""
            };
            definizione = (ExternalDefinition)gruppo.Definitions.Create(opzioni);
        }

        var categorie = app.Create.NewCategorySet();
        foreach (var nc in Json.ListaTesti(input, "categorie"))
        {
            var c = Aiuti.CategoriaObbligatoria(doc, nc);
            if (!c.AllowsBoundParameters) throw new InvalidOperationException($"La categoria '{c.Name}' non accetta parametri.");
            categorie.Insert(c);
        }
        Binding binding = istanza ? app.Create.NewInstanceBinding(categorie) : app.Create.NewTypeBinding(categorie);

        return Transazioni.Esegui(doc, $"parametro {nome}", () =>
        {
            var gruppoProp = Gruppo(Json.Testo(input, "gruppo_proprieta"));
            var ok = doc.ParameterBindings.Insert(definizione, binding, gruppoProp)
                     || doc.ParameterBindings.ReInsert(definizione, binding, gruppoProp);
            if (!ok) throw new InvalidOperationException("Revit non ha accettato l'associazione del parametro.");
            return $"Parametro '{nome}' {(riusato ? "già presente nel file, riusato" : "creato")} e associato a {categorie.Size} categorie " +
                   $"come parametro di {(istanza ? "istanza" : "tipo")}.";
        });
    }
}

public class ImpostaParametri : Strumento
{
    public override string Nome => "imposta_parametri";
    public override string Descrizione =>
        "Compila un parametro su più elementi. Due modi: (1) stesso valore su tutti gli elementi selezionati con i filtri " +
        "(nome_parametro + nuovo_valore); (2) valori diversi per elemento con 'valori': [{id, valore}]. " +
        "I numeri si scrivono nelle unità del progetto (es. '2.10' se il progetto è in metri). " +
        "Se il parametro è di tipo, viene modificato il tipo (vale per tutte le istanze).";
    public override bool Modifica => true;
    public override Dictionary<string, object> Proprieta => CampiSelezione(new()
    {
        ["nome_parametro"] = Testo("Parametro da compilare."),
        ["nuovo_valore"] = Testo("Valore da scrivere su tutti gli elementi selezionati."),
        ["valori"] = new
        {
            type = "array",
            description = "In alternativa: valori diversi per ogni elemento.",
            items = new
            {
                type = "object",
                properties = new { id = new { type = "integer" }, valore = new { type = "string" } },
                required = new[] { "id", "valore" }
            }
        },
    });
    public override string[] Obbligatori => new[] { "nome_parametro" };

    public override string Riepilogo(JsonObject input)
    {
        var par = Json.Testo(input, "nome_parametro");
        var valori = Json.ListaOggetti(input, "valori");
        return valori.Count > 0
            ? $"Scrivere il parametro '{par}' su {valori.Count} elementi con valori diversi."
            : $"Scrivere '{Json.Testo(input, "nuovo_valore")}' nel parametro '{par}'.";
    }

    public override string? Anteprima(UIApplication app, JsonObject input)
    {
        if (Json.ListaOggetti(input, "valori").Count > 0) return null;
        var doc = app.ActiveUIDocument.Document;
        var el = Aiuti.Seleziona(doc, doc.ActiveView, input);
        return $"Elementi coinvolti: {el.Count}";
    }

    public override string Esegui(UIApplication app, JsonObject input)
    {
        var doc = app.ActiveUIDocument.Document;
        var nomePar = Json.TestoObbligatorio(input, "nome_parametro");

        var lavori = new List<(Element el, string valore)>();
        var valori = Json.ListaOggetti(input, "valori");
        if (valori.Count > 0)
        {
            foreach (var v in valori)
            {
                var e = doc.GetElement(new ElementId(long.Parse(v["id"]!.ToString())));
                if (e != null) lavori.Add((e, v["valore"]?.ToString() ?? ""));
            }
        }
        else
        {
            var valore = Json.Testo(input, "nuovo_valore") ?? throw new InvalidOperationException("Manca 'nuovo_valore' o 'valori'.");
            lavori.AddRange(Aiuti.Seleziona(doc, doc.ActiveView, input).Select(e => (e, valore)));
        }

        return Transazioni.Esegui(doc, $"compila {nomePar}", () =>
        {
            int ok = 0;
            var errori = new List<string>();
            var tipiGiaFatti = new HashSet<long>();
            foreach (var (el, valore) in lavori)
            {
                var p = el.LookupParameter(nomePar);
                if (p == null && doc.GetElement(el.GetTypeId()) is { } tipo)
                {
                    // Parametro di tipo: lo scriviamo una volta sola per tipo
                    if (!tipiGiaFatti.Add(tipo.Id.Value)) { ok++; continue; }
                    p = tipo.LookupParameter(nomePar);
                }
                if (p == null) { errori.Add($"{el.Id.Value}: parametro assente"); continue; }
                try { Aiuti.ImpostaValore(p, valore); ok++; }
                catch (Exception ex) { errori.Add($"{el.Id.Value}: {ex.Message}"); }
            }
            var sb = new StringBuilder($"Parametro '{nomePar}' scritto su {ok} elementi.");
            if (tipiGiaFatti.Count > 0) sb.Append($" ({tipiGiaFatti.Count} tipi modificati.)");
            if (errori.Count > 0)
            {
                sb.AppendLine($"\n{errori.Count} errori:");
                foreach (var e in errori.Take(30)) sb.AppendLine("- " + e);
            }
            return sb.ToString();
        });
    }
}
