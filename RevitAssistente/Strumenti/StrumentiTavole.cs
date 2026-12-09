using System.Text;
using System.Text.Json.Nodes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitAssistente.Revit;

namespace RevitAssistente.Strumenti;

public class CreaTavola : Strumento
{
    public override string Nome => "crea_tavola";
    public override string Descrizione =>
        "Crea una tavola con cartiglio e vi posiziona viste e abachi, disposti in griglia. " +
        "I nomi di viste, abachi e cartigli si trovano con info_modello.";
    public override bool Modifica => true;
    public override Dictionary<string, object> Proprieta => new()
    {
        ["numero"] = Testo("Numero tavola, es. 'A-101'."),
        ["nome"] = Testo("Nome tavola, es. 'Pianta piano terra'."),
        ["cartiglio"] = Testo("Nome (o parte del nome) del cartiglio. Default: il primo disponibile."),
        ["viste"] = ListaTesti("Nomi delle viste da posizionare."),
        ["abachi"] = ListaTesti("Nomi degli abachi da posizionare."),
        ["apri"] = Booleano("Apri la tavola alla fine (default true)."),
    };
    public override string[] Obbligatori => new[] { "numero", "nome" };

    public override string Riepilogo(JsonObject input)
    {
        var viste = Json.ListaTesti(input, "viste").Concat(Json.ListaTesti(input, "abachi"));
        return $"Creare la tavola {Json.Testo(input, "numero")} - {Json.Testo(input, "nome")} con: {string.Join(", ", viste)}";
    }

    public override string Esegui(UIApplication app, JsonObject input)
    {
        var uidoc = app.ActiveUIDocument;
        var doc = uidoc.Document;
        ViewSheet? creata = null;

        var esito = Transazioni.Esegui(doc, $"tavola {Json.Testo(input, "numero")}", () =>
        {
            var cartigli = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_TitleBlocks)
                .WhereElementIsElementType().Cast<FamilySymbol>().ToList();
            var richiesto = Json.Testo(input, "cartiglio");
            var cartiglio = (richiesto != null
                    ? cartigli.FirstOrDefault(c => $"{c.FamilyName}: {c.Name}".Contains(richiesto, StringComparison.OrdinalIgnoreCase))
                    : null)
                ?? cartigli.FirstOrDefault();

            var tavola = ViewSheet.Create(doc, cartiglio?.Id ?? ElementId.InvalidElementId);
            tavola.SheetNumber = Json.TestoObbligatorio(input, "numero");
            tavola.Name = Json.TestoObbligatorio(input, "nome");
            doc.Regenerate();

            var tutte = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Where(v => !v.IsTemplate).ToList();
            View? Trova(string n) =>
                tutte.FirstOrDefault(v => string.Equals(v.Name, n, StringComparison.OrdinalIgnoreCase))
                ?? tutte.FirstOrDefault(v => v.Name.Contains(n, StringComparison.OrdinalIgnoreCase));

            var viste = Json.ListaTesti(input, "viste");
            var abachi = Json.ListaTesti(input, "abachi");
            var totale = viste.Count + abachi.Count;
            var note = new List<string>();

            // Griglia semplice dentro il foglio
            var bordo = tavola.Outline;
            double larg = bordo.Max.U - bordo.Min.U, alt = bordo.Max.V - bordo.Min.V;
            if (larg <= 0 || alt <= 0) { larg = Aiuti.DaMetri(0.84); alt = Aiuti.DaMetri(0.594); }
            int colonne = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(totale)));
            int righe = Math.Max(1, (int)Math.Ceiling(totale / (double)colonne));
            XYZ Punto(int i)
            {
                int c = i % colonne, r = i / colonne;
                return new XYZ(bordo.Min.U + larg * (c + 0.5) / colonne,
                               bordo.Max.V - alt * (r + 0.5) / righe, 0);
            }

            int pos = 0;
            foreach (var nv in viste)
            {
                var v = Trova(nv);
                if (v == null) { note.Add($"vista '{nv}' non trovata"); continue; }
                if (!Viewport.CanAddViewToSheet(doc, tavola.Id, v.Id)) { note.Add($"vista '{v.Name}' già su un'altra tavola o non posizionabile"); continue; }
                Viewport.Create(doc, tavola.Id, v.Id, Punto(pos++));
            }
            foreach (var na in abachi)
            {
                if (Trova(na) is not ViewSchedule s) { note.Add($"abaco '{na}' non trovato"); continue; }
                ScheduleSheetInstance.Create(doc, tavola.Id, s.Id, Punto(pos++));
            }

            creata = tavola;
            var sb = new StringBuilder($"Tavola {tavola.SheetNumber} - {tavola.Name} creata con {pos} elementi posizionati");
            sb.Append(cartiglio != null ? $" (cartiglio {cartiglio.FamilyName}: {cartiglio.Name})." : " (nessun cartiglio caricato).");
            if (note.Count > 0) sb.Append(" Note: " + string.Join("; ", note));
            return sb.ToString();
        });

        if (creata != null && Json.Testo(input, "apri") != "false") uidoc.RequestViewChange(creata);
        return esito;
    }
}
