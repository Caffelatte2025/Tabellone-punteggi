using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitAssistente.Revit;

namespace RevitAssistente.Strumenti;

internal static class Colori
{
    public static Color DaHex(string hex)
    {
        hex = hex.TrimStart('#');
        if (hex.Length != 6) throw new InvalidOperationException($"Colore '{hex}' non valido, usa #RRGGBB.");
        byte C(int i) => byte.Parse(hex.Substring(i, 2), NumberStyles.HexNumber);
        return new Color(C(0), C(2), C(4));
    }
}

public class CreaMateriale : Strumento
{
    public override string Nome => "crea_materiale";
    public override string Descrizione => "Crea un materiale (o aggiorna quello con lo stesso nome) con colore, trasparenza e classe.";
    public override bool Modifica => true;
    public override Dictionary<string, object> Proprieta => new()
    {
        ["nome"] = Testo("Nome del materiale, es. 'Calcestruzzo C25/30'."),
        ["colore"] = Testo("Colore di ombreggiatura #RRGGBB."),
        ["trasparenza"] = Numero("Trasparenza 0-100."),
        ["classe"] = Testo("Classe materiale, es. 'Calcestruzzo', 'Muratura', 'Legno'."),
        ["descrizione"] = Testo("Descrizione del materiale."),
    };
    public override string[] Obbligatori => new[] { "nome" };

    public override string Riepilogo(JsonObject input) => $"Creare/aggiornare il materiale '{Json.Testo(input, "nome")}'.";

    public override string Esegui(UIApplication app, JsonObject input)
    {
        var doc = app.ActiveUIDocument.Document;
        var nome = Json.TestoObbligatorio(input, "nome");
        return Transazioni.Esegui(doc, $"materiale {nome}", () =>
        {
            var mat = new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>()
                .FirstOrDefault(m => string.Equals(m.Name, nome, StringComparison.OrdinalIgnoreCase));
            var nuovo = mat == null;
            mat ??= (Material)doc.GetElement(Material.Create(doc, nome));

            if (Json.Testo(input, "colore") is { } hex) mat.Color = Colori.DaHex(hex);
            if (Json.Numero(input, "trasparenza") is { } tr) mat.Transparency = (int)Math.Clamp(tr, 0, 100);
            if (Json.Testo(input, "classe") is { } cl) mat.MaterialClass = cl;
            if (Json.Testo(input, "descrizione") is { } ds)
                mat.get_Parameter(BuiltInParameter.ALL_MODEL_DESCRIPTION)?.Set(ds);

            return $"Materiale '{nome}' {(nuovo ? "creato" : "aggiornato")} (id {mat.Id.Value}).";
        });
    }
}

public class AssegnaMateriale : Strumento
{
    public override string Nome => "assegna_materiale";
    public override string Descrizione =>
        "Assegna un materiale agli elementi selezionati. Per muri, pavimenti, tetti e controsoffitti modifica lo strato " +
        "della stratigrafia del TIPO (default: strato strutturale o unico): cambia quindi tutte le istanze di quel tipo. " +
        "Per le famiglie usa il parametro materiale indicato o il primo parametro materiale modificabile.";
    public override bool Modifica => true;
    public override Dictionary<string, object> Proprieta => CampiSelezione(new()
    {
        ["materiale"] = Testo("Nome del materiale da assegnare."),
        ["crea_se_manca"] = Booleano("Se il materiale non esiste, crealo."),
        ["strato"] = Numero("Per muri/pavimenti/tetti: numero dello strato (1 = esterno/superiore)."),
        ["nome_parametro"] = Testo("Per le famiglie: nome del parametro materiale da usare."),
    });
    public override string[] Obbligatori => new[] { "materiale" };

    public override string Riepilogo(JsonObject input) =>
        $"Assegnare il materiale '{Json.Testo(input, "materiale")}' agli elementi selezionati.";

    public override string? Anteprima(UIApplication app, JsonObject input)
    {
        var doc = app.ActiveUIDocument.Document;
        var el = Aiuti.Seleziona(doc, doc.ActiveView, input);
        var tipiHost = el.OfType<HostObject>().Select(e => e.GetTypeId()).Distinct().Count();
        var sb = new StringBuilder($"Elementi coinvolti: {el.Count}.");
        if (tipiHost > 0) sb.Append($" Attenzione: verranno modificati {tipiHost} tipi di muro/pavimento/tetto, quindi anche le altre istanze di quei tipi.");
        return sb.ToString();
    }

    public override string Esegui(UIApplication app, JsonObject input)
    {
        var doc = app.ActiveUIDocument.Document;
        var nomeMat = Json.TestoObbligatorio(input, "materiale");
        var elementi = Aiuti.Seleziona(doc, doc.ActiveView, input);

        return Transazioni.Esegui(doc, $"materiale {nomeMat}", () =>
        {
            var mat = new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>()
                .FirstOrDefault(m => string.Equals(m.Name, nomeMat, StringComparison.OrdinalIgnoreCase));
            if (mat == null)
            {
                if (!Json.Bool(input, "crea_se_manca"))
                    throw new InvalidOperationException($"Materiale '{nomeMat}' non trovato. Usa crea_se_manca=true per crearlo.");
                mat = (Material)doc.GetElement(Material.Create(doc, nomeMat));
            }

            var strato = Json.Numero(input, "strato");
            var nomePar = Json.Testo(input, "nome_parametro");
            var tipiFatti = new HashSet<long>();
            int istanze = 0;
            var errori = new List<string>();

            foreach (var e in elementi)
            {
                try
                {
                    if (e is HostObject && doc.GetElement(e.GetTypeId()) is HostObjAttributes tipoHost
                        && tipoHost.GetCompoundStructure() is { } cs)
                    {
                        if (!tipiFatti.Add(tipoHost.Id.Value)) continue;
                        var n = cs.LayerCount;
                        int indice = strato is { } s ? (int)s - 1
                            : n == 1 ? 0
                            : cs.StructuralMaterialIndex >= 0 ? cs.StructuralMaterialIndex
                            : cs.GetFirstCoreLayerIndex();
                        if (indice < 0 || indice >= n) throw new InvalidOperationException($"Strato {indice + 1} inesistente (il tipo ha {n} strati).");
                        cs.SetMaterialId(indice, mat.Id);
                        tipoHost.SetCompoundStructure(cs);
                        continue;
                    }

                    var p = TrovaParametroMateriale(e, nomePar);
                    if (p == null) { errori.Add($"{e.Id.Value}: nessun parametro materiale modificabile"); continue; }
                    p.Set(mat.Id);
                    istanze++;
                }
                catch (Exception ex) { errori.Add($"{e.Id.Value}: {ex.Message}"); }
            }

            var sb = new StringBuilder($"Materiale '{mat.Name}' assegnato: {tipiFatti.Count} tipi stratificati, {istanze} elementi/famiglie.");
            if (errori.Count > 0)
            {
                sb.AppendLine($"\n{errori.Count} non modificati:");
                foreach (var er in errori.Take(30)) sb.AppendLine("- " + er);
            }
            return sb.ToString();
        });
    }

    private static Parameter? TrovaParametroMateriale(Element e, string? nome)
    {
        if (!string.IsNullOrWhiteSpace(nome)) return Aiuti.Parametro(e, nome);

        static Parameter? Primo(Element el)
        {
            foreach (Parameter p in el.Parameters)
                if (!p.IsReadOnly && p.StorageType == StorageType.ElementId
                    && p.Definition.GetDataType() == SpecTypeId.Reference.Material)
                    return p;
            return null;
        }
        return Primo(e) ?? (e.Document.GetElement(e.GetTypeId()) is { } t ? Primo(t) : null);
    }
}
