using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitAssistente.Revit;

namespace RevitAssistente.Strumenti;

public class EsportaComputo : Strumento
{
    public override string Nome => "esporta_computo";
    public override string Descrizione =>
        "Estrae le quantità (numero, lunghezza m, area m², volume m³) per le categorie indicate, raggruppate per tipo " +
        "o per un parametro (es. 'Codice_WBS', 'Codice_Prezzario'), e salva un CSV apribile in Excel. " +
        "Restituisce anche la tabella, così puoi riassumerla o abbinarla alle voci di prezzario.";
    public override bool Modifica => false;
    public override Dictionary<string, object> Proprieta => new()
    {
        ["categorie"] = ListaTesti("Categorie da computare, es. ['Muri','Pavimenti','Porte']."),
        ["raggruppa_per"] = Testo("Parametro di raggruppamento (default: famiglia e tipo)."),
        ["colonne_extra"] = ListaTesti("Altri parametri da riportare per gruppo, es. ['Codice_Prezzario','Descrizione']."),
        ["livello"] = Testo("Solo elementi di questo livello."),
        ["nome_file"] = Testo("Nome del file CSV (senza percorso)."),
    };
    public override string[] Obbligatori => new[] { "categorie" };

    private record Riga(string Categoria, string Gruppo)
    {
        public int Numero;
        public double Lunghezza, Area, Volume;
        public Dictionary<string, string> Extra = new();
    }

    public override string Esegui(UIApplication app, JsonObject input)
    {
        var doc = app.ActiveUIDocument.Document;
        var raggruppa = Json.Testo(input, "raggruppa_per");
        var extra = Json.ListaTesti(input, "colonne_extra");
        var livello = Json.Testo(input, "livello");
        var righe = new Dictionary<(string, string), Riga>();

        foreach (var nc in Json.ListaTesti(input, "categorie"))
        {
            var cat = Aiuti.CategoriaObbligatoria(doc, nc);
            var elementi = new FilteredElementCollector(doc).OfCategoryId(cat.Id).WhereElementIsNotElementType();
            foreach (var e in elementi)
            {
                if (livello != null && !string.Equals(Aiuti.NomeLivello(e), livello, StringComparison.OrdinalIgnoreCase)) continue;

                var gruppo = raggruppa != null ? Aiuti.ValoreTesto(Aiuti.Parametro(e, raggruppa)) : Aiuti.NomeTipo(e);
                if (string.IsNullOrWhiteSpace(gruppo)) gruppo = "(vuoto)";
                var chiave = (cat.Name, gruppo);
                if (!righe.TryGetValue(chiave, out var r))
                {
                    r = new Riga(cat.Name, gruppo);
                    foreach (var x in extra) r.Extra[x] = Aiuti.ValoreTesto(Aiuti.Parametro(e, x));
                    righe[chiave] = r;
                }
                r.Numero++;
                r.Lunghezza += Aiuti.InMetri(Doppio(e, BuiltInParameter.CURVE_ELEM_LENGTH, BuiltInParameter.INSTANCE_LENGTH_PARAM));
                r.Area += Aiuti.InMetriQuadri(Doppio(e, BuiltInParameter.HOST_AREA_COMPUTED, BuiltInParameter.ROOM_AREA));
                r.Volume += Aiuti.InMetriCubi(Doppio(e, BuiltInParameter.HOST_VOLUME_COMPUTED, BuiltInParameter.ROOM_VOLUME));
            }
        }

        var ordinate = righe.Values.OrderBy(r => r.Categoria).ThenBy(r => r.Gruppo).ToList();
        var it = CultureInfo.GetCultureInfo("it-IT");

        // CSV con ';' e virgola decimale: si apre direttamente in Excel italiano
        var csv = new StringBuilder();
        csv.AppendLine(string.Join(";", new[] { "Categoria", raggruppa ?? "Famiglia e tipo", "N.", "Lunghezza (m)", "Area (m²)", "Volume (m³)" }.Concat(extra)));
        foreach (var r in ordinate)
        {
            var campi = new[]
            {
                r.Categoria, r.Gruppo, r.Numero.ToString(it),
                r.Lunghezza.ToString("0.00", it), r.Area.ToString("0.00", it), r.Volume.ToString("0.000", it)
            }.Concat(extra.Select(x => r.Extra.GetValueOrDefault(x, "")));
            csv.AppendLine(string.Join(";", campi.Select(Pulisci)));
        }

        var cartella = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "RevitAssistente");
        Directory.CreateDirectory(cartella);
        var nomeFile = Json.Testo(input, "nome_file") ?? $"Computo_{Path.GetFileNameWithoutExtension(doc.Title)}_{DateTime.Now:yyyyMMdd_HHmm}";
        if (!nomeFile.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)) nomeFile += ".csv";
        var percorso = Path.Combine(cartella, string.Concat(nomeFile.Split(Path.GetInvalidFileNameChars())));
        File.WriteAllText(percorso, csv.ToString(), new UTF8Encoding(true)); // BOM: Excel legge bene gli accenti

        var sb = new StringBuilder($"Computo salvato in: {percorso}\n{ordinate.Count} righe.\n");
        foreach (var r in ordinate.Take(120))
        {
            sb.Append($"- [{r.Categoria}] {r.Gruppo}: n.{r.Numero}");
            if (r.Lunghezza > 0) sb.Append($", {r.Lunghezza:0.00} m");
            if (r.Area > 0) sb.Append($", {r.Area:0.00} m²");
            if (r.Volume > 0) sb.Append($", {r.Volume:0.000} m³");
            foreach (var x in r.Extra.Where(x => x.Value != "")) sb.Append($", {x.Key}: {x.Value}");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static double Doppio(Element e, params BuiltInParameter[] candidati)
    {
        foreach (var bip in candidati)
        {
            var p = e.get_Parameter(bip);
            if (p != null && p.HasValue && p.StorageType == StorageType.Double) return p.AsDouble();
        }
        return 0;
    }

    private static string Pulisci(string s) => s.Contains(';') || s.Contains('"') ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
}
