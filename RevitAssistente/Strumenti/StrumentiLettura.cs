using System.Text;
using System.Text.Json.Nodes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitAssistente.Revit;

namespace RevitAssistente.Strumenti;

public class InfoModello : Strumento
{
    public override string Nome => "info_modello";
    public override string Descrizione =>
        "Panoramica del modello aperto: livelli con quote, tipi di muro e pavimento, cartigli, viste, abachi, tavole, materiali, " +
        "file dei parametri condivisi. Usalo all'inizio per conoscere i nomi esatti da usare negli altri strumenti.";
    public override bool Modifica => false;
    public override Dictionary<string, object> Proprieta => new()
    {
        ["sezione"] = Scelta("Limita la risposta a una sezione (default: tutte).",
            "tutte", "livelli", "tipi", "viste", "tavole", "materiali", "categorie"),
    };

    public override string Esegui(UIApplication app, JsonObject input)
    {
        var doc = app.ActiveUIDocument.Document;
        var sez = Json.Testo(input, "sezione") ?? "tutte";
        bool Mostra(string s) => sez == "tutte" || sez == s;
        var sb = new StringBuilder();
        sb.AppendLine($"Progetto: {doc.Title} | vista attiva: {doc.ActiveView?.Name}");

        if (Mostra("livelli"))
        {
            sb.AppendLine("\nLIVELLI:");
            foreach (var l in new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.Elevation))
                sb.AppendLine($"- {l.Name} (quota {Aiuti.InMetri(l.Elevation):0.00} m)");
        }

        if (Mostra("tipi"))
        {
            void Tipi(string titolo, Type classe)
            {
                sb.AppendLine($"\n{titolo}:");
                foreach (var t in new FilteredElementCollector(doc).OfClass(classe).Cast<ElementType>().Take(80))
                    sb.AppendLine($"- {t.Name}");
            }
            Tipi("TIPI DI MURO", typeof(WallType));
            Tipi("TIPI DI PAVIMENTO", typeof(FloorType));
            Tipi("TIPI DI TETTO", typeof(RoofType));

            sb.AppendLine("\nCARTIGLI:");
            foreach (var t in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_TitleBlocks)
                         .WhereElementIsElementType().Cast<FamilySymbol>())
                sb.AppendLine($"- {t.FamilyName}: {t.Name}");

            sb.AppendLine("\nFAMIGLIE CARICATE (porte, finestre, arredi, attrezzature):");
            var cats = new[] { BuiltInCategory.OST_Doors, BuiltInCategory.OST_Windows, BuiltInCategory.OST_Furniture, BuiltInCategory.OST_PlumbingFixtures, BuiltInCategory.OST_GenericModel };
            foreach (var c in cats)
                foreach (var s in new FilteredElementCollector(doc).OfCategory(c).WhereElementIsElementType().Cast<FamilySymbol>().Take(40))
                    sb.AppendLine($"- [{s.Category?.Name}] {s.FamilyName}: {s.Name}");
        }

        if (Mostra("viste"))
        {
            sb.AppendLine("\nVISTE (non template):");
            foreach (var v in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                         .Where(v => !v.IsTemplate && v.ViewType != ViewType.ProjectBrowser && v.ViewType != ViewType.SystemBrowser
                                     && v.ViewType != ViewType.DrawingSheet && v.ViewType != ViewType.Internal)
                         .OrderBy(v => v.ViewType.ToString()).Take(200))
                sb.AppendLine($"- [{v.ViewType}] {v.Name}");
        }

        if (Mostra("tavole"))
        {
            sb.AppendLine("\nTAVOLE:");
            foreach (var s in new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>().OrderBy(s => s.SheetNumber))
                sb.AppendLine($"- {s.SheetNumber} - {s.Name}");
        }

        if (Mostra("materiali"))
        {
            var mats = new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>().OrderBy(m => m.Name).ToList();
            sb.AppendLine($"\nMATERIALI ({mats.Count}):");
            foreach (var m in mats.Take(150)) sb.AppendLine($"- {m.Name}");
        }

        if (Mostra("categorie"))
        {
            sb.AppendLine("\nCATEGORIE CON ELEMENTI:");
            var conteggi = new FilteredElementCollector(doc).WhereElementIsNotElementType()
                .Where(e => e.Category != null && e.Category.CategoryType == CategoryType.Model)
                .GroupBy(e => e.Category.Name).OrderByDescending(g => g.Count());
            foreach (var g in conteggi.Take(60)) sb.AppendLine($"- {g.Key}: {g.Count()}");
        }

        sb.AppendLine($"\nFile parametri condivisi: {app.Application.SharedParametersFilename}");
        return sb.ToString();
    }
}

public class CercaElementi : Strumento
{
    public override string Nome => "cerca_elementi";
    public override string Descrizione =>
        "Cerca elementi del modello per categoria, livello, tipo o valore di un parametro. Restituisce id, tipo e livello. " +
        "Con raggruppa=true restituisce solo il conteggio per tipo.";
    public override bool Modifica => false;
    public override Dictionary<string, object> Proprieta => CampiSelezione(new()
    {
        ["raggruppa"] = Booleano("Se true restituisce il conteggio per tipo invece dell'elenco."),
    });

    public override string Esegui(UIApplication app, JsonObject input)
    {
        var doc = app.ActiveUIDocument.Document;
        var elementi = Aiuti.Seleziona(doc, doc.ActiveView, input);
        if (!Json.Bool(input, "raggruppa")) return Aiuti.ElencoBreve(elementi);

        var sb = new StringBuilder($"Trovati {elementi.Count} elementi.\n");
        foreach (var g in elementi.GroupBy(Aiuti.NomeTipo).OrderByDescending(g => g.Count()))
            sb.AppendLine($"- {g.Key}: {g.Count()}");
        return sb.ToString();
    }
}

public class LeggiParametri : Strumento
{
    public override string Nome => "leggi_parametri";
    public override string Descrizione =>
        "Legge i parametri di istanza e di tipo di alcuni elementi (max 20). Utile per scoprire i nomi esatti dei parametri.";
    public override bool Modifica => false;
    public override Dictionary<string, object> Proprieta => new()
    {
        ["ids"] = ListaNumeri("Id degli elementi da leggere."),
        ["nomi"] = ListaTesti("Opzionale: solo questi parametri."),
    };
    public override string[] Obbligatori => new[] { "ids" };

    public override string Esegui(UIApplication app, JsonObject input)
    {
        var doc = app.ActiveUIDocument.Document;
        var nomi = Json.ListaTesti(input, "nomi");
        var sb = new StringBuilder();
        foreach (var id in Json.ListaNumeri(input, "ids").Take(20))
        {
            var e = doc.GetElement(new ElementId(id));
            if (e == null) { sb.AppendLine($"{id}: non trovato"); continue; }
            sb.AppendLine($"\n== {Aiuti.Descrivi(e)}");
            void Scrivi(Element el, string etichetta)
            {
                foreach (Parameter p in el.Parameters)
                {
                    var n = p.Definition?.Name ?? "";
                    if (nomi.Count > 0 && !nomi.Contains(n, StringComparer.OrdinalIgnoreCase)) continue;
                    var condiviso = p.IsShared ? " [condiviso]" : "";
                    var sola = p.IsReadOnly ? " [sola lettura]" : "";
                    sb.AppendLine($"  ({etichetta}) {n} = {Aiuti.ValoreTesto(p)}{condiviso}{sola}");
                }
            }
            Scrivi(e, "istanza");
            if (doc.GetElement(e.GetTypeId()) is { } tipo) Scrivi(tipo, "tipo");
        }
        return sb.ToString();
    }
}

public class EvidenziaElementi : Strumento
{
    public override string Nome => "evidenzia_elementi";
    public override string Descrizione => "Seleziona in Revit gli elementi indicati, così l'utente li vede evidenziati.";
    public override bool Modifica => false;
    public override Dictionary<string, object> Proprieta => CampiSelezione();

    public override string Esegui(UIApplication app, JsonObject input)
    {
        var uidoc = app.ActiveUIDocument;
        var elementi = Aiuti.Seleziona(uidoc.Document, uidoc.Document.ActiveView, input);
        uidoc.Selection.SetElementIds(elementi.Select(e => e.Id).ToList());
        return $"Selezionati {elementi.Count} elementi in Revit.";
    }
}
