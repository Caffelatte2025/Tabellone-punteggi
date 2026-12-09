using System.Text.Json.Nodes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using RevitAssistente.Revit;

namespace RevitAssistente.Strumenti;

internal static class Geometria
{
    public static object SchemaPunti(string descr) => new
    {
        type = "array",
        description = descr + " Coordinate in metri rispetto all'origine del progetto.",
        items = new
        {
            type = "object",
            properties = new { x = new { type = "number" }, y = new { type = "number" } },
            required = new[] { "x", "y" }
        }
    };

    public static List<XYZ> Punti(JsonObject input, string chiave, double z = 0) =>
        Json.ListaOggetti(input, chiave)
            .Select(p => new XYZ(Aiuti.DaMetri(Json.Numero(p, "x") ?? 0), Aiuti.DaMetri(Json.Numero(p, "y") ?? 0), z))
            .ToList();

    public static Level Livello(Document doc, string? nome) =>
        (nome != null ? Aiuti.PerNome<Level>(doc, nome) : null)
        ?? (doc.ActiveView?.GenLevel)
        ?? throw new InvalidOperationException(nome != null ? $"Livello '{nome}' non trovato." : "Indica il livello.");
}

public class CreaLivello : Strumento
{
    public override string Nome => "crea_livello";
    public override string Descrizione => "Crea un livello alla quota indicata e, se richiesto, la relativa pianta.";
    public override bool Modifica => true;
    public override Dictionary<string, object> Proprieta => new()
    {
        ["nome"] = Testo("Nome del livello, es. 'Piano primo'."),
        ["quota"] = Numero("Quota in metri."),
        ["crea_pianta"] = Booleano("Crea anche la pianta del pavimento (default true)."),
    };
    public override string[] Obbligatori => new[] { "nome", "quota" };

    public override string Riepilogo(JsonObject input) =>
        $"Creare il livello '{Json.Testo(input, "nome")}' a quota {Json.Numero(input, "quota")} m.";

    public override string Esegui(UIApplication app, JsonObject input)
    {
        var doc = app.ActiveUIDocument.Document;
        return Transazioni.Esegui(doc, $"livello {Json.Testo(input, "nome")}", () =>
        {
            var livello = Level.Create(doc, Aiuti.DaMetri(Json.Numero(input, "quota") ?? 0));
            livello.Name = Json.TestoObbligatorio(input, "nome");
            var msg = $"Livello '{livello.Name}' creato.";
            if (Json.Testo(input, "crea_pianta") != "false")
            {
                var tipoPianta = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                    .FirstOrDefault(t => t.ViewFamily == ViewFamily.FloorPlan);
                if (tipoPianta != null)
                {
                    var pianta = ViewPlan.Create(doc, tipoPianta.Id, livello.Id);
                    msg += $" Pianta '{pianta.Name}' creata.";
                }
            }
            return msg;
        });
    }
}

public class CreaMuri : Strumento
{
    public override string Nome => "crea_muri";
    public override string Descrizione =>
        "Crea una sequenza di muri lungo una polilinea (coordinate in metri). Con chiuso=true unisce l'ultimo punto al primo.";
    public override bool Modifica => true;
    public override Dictionary<string, object> Proprieta => new()
    {
        ["punti"] = Geometria.SchemaPunti("Vertici della polilinea della linea d'asse dei muri."),
        ["chiuso"] = Booleano("Chiude il perimetro."),
        ["tipo_muro"] = Testo("Nome del tipo di muro (default: tipo predefinito)."),
        ["livello"] = Testo("Livello di base (default: livello della vista attiva)."),
        ["altezza"] = Numero("Altezza non collegata in metri (default 3)."),
        ["offset_base"] = Numero("Offset dalla base in metri (default 0)."),
        ["strutturale"] = Booleano("Muro strutturale."),
    };
    public override string[] Obbligatori => new[] { "punti" };

    public override string Riepilogo(JsonObject input)
    {
        var n = Json.ListaOggetti(input, "punti").Count;
        var segmenti = Json.Bool(input, "chiuso") ? n : n - 1;
        return $"Creare {segmenti} muri '{Json.Testo(input, "tipo_muro") ?? "predefinito"}' alti {Json.Numero(input, "altezza") ?? 3} m.";
    }

    public override string Esegui(UIApplication app, JsonObject input)
    {
        var doc = app.ActiveUIDocument.Document;
        var livello = Geometria.Livello(doc, Json.Testo(input, "livello"));
        var punti = Geometria.Punti(input, "punti");
        if (punti.Count < 2) throw new InvalidOperationException("Servono almeno 2 punti.");
        if (Json.Bool(input, "chiuso")) punti.Add(punti[0]);

        var tipo = Json.Testo(input, "tipo_muro") is { } nt
            ? Aiuti.PerNome<WallType>(doc, nt)?.Id ?? throw new InvalidOperationException($"Tipo di muro '{nt}' non trovato.")
            : doc.GetDefaultElementTypeId(ElementTypeGroup.WallType);

        var altezza = Aiuti.DaMetri(Json.Numero(input, "altezza") ?? 3);
        var offset = Aiuti.DaMetri(Json.Numero(input, "offset_base") ?? 0);
        var strutt = Json.Bool(input, "strutturale");

        return Transazioni.Esegui(doc, "muri", () =>
        {
            var ids = new List<long>();
            for (int i = 0; i < punti.Count - 1; i++)
            {
                if (punti[i].DistanceTo(punti[i + 1]) < doc.Application.ShortCurveTolerance) continue;
                var muro = Wall.Create(doc, Line.CreateBound(punti[i], punti[i + 1]), tipo, livello.Id, altezza, offset, false, strutt);
                ids.Add(muro.Id.Value);
            }
            return $"Creati {ids.Count} muri sul livello '{livello.Name}'. Id: {string.Join(", ", ids)}";
        });
    }
}

public class CreaPavimento : Strumento
{
    public override string Nome => "crea_pavimento";
    public override string Descrizione => "Crea un pavimento/solaio da un contorno chiuso (coordinate in metri).";
    public override bool Modifica => true;
    public override Dictionary<string, object> Proprieta => new()
    {
        ["punti"] = Geometria.SchemaPunti("Vertici del contorno (chiuso automaticamente)."),
        ["tipo"] = Testo("Nome del tipo di pavimento (default: predefinito)."),
        ["livello"] = Testo("Livello (default: livello della vista attiva)."),
        ["offset"] = Numero("Offset dal livello in metri."),
    };
    public override string[] Obbligatori => new[] { "punti" };

    public override string Riepilogo(JsonObject input) =>
        $"Creare un pavimento '{Json.Testo(input, "tipo") ?? "predefinito"}' con {Json.ListaOggetti(input, "punti").Count} vertici.";

    public override string Esegui(UIApplication app, JsonObject input)
    {
        var doc = app.ActiveUIDocument.Document;
        var livello = Geometria.Livello(doc, Json.Testo(input, "livello"));
        var punti = Geometria.Punti(input, "punti");
        if (punti.Count < 3) throw new InvalidOperationException("Servono almeno 3 punti.");

        var tipo = Json.Testo(input, "tipo") is { } nt
            ? Aiuti.PerNome<FloorType>(doc, nt)?.Id ?? throw new InvalidOperationException($"Tipo di pavimento '{nt}' non trovato.")
            : doc.GetDefaultElementTypeId(ElementTypeGroup.FloorType);

        return Transazioni.Esegui(doc, "pavimento", () =>
        {
            var contorno = new CurveLoop();
            for (int i = 0; i < punti.Count; i++)
                contorno.Append(Line.CreateBound(punti[i], punti[(i + 1) % punti.Count]));
            var pav = Floor.Create(doc, new List<CurveLoop> { contorno }, tipo, livello.Id);
            if (Json.Numero(input, "offset") is { } off)
                pav.get_Parameter(BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM)?.Set(Aiuti.DaMetri(off));
            return $"Pavimento creato (id {pav.Id.Value}) sul livello '{livello.Name}'.";
        });
    }
}

public class InserisciFamiglia : Strumento
{
    public override string Nome => "inserisci_famiglia";
    public override string Descrizione =>
        "Inserisce istanze di una famiglia caricata (porte, finestre, arredi, attrezzature...) nei punti indicati. " +
        "Porte e finestre vengono ospitate dal muro più vicino al punto (entro 1 m).";
    public override bool Modifica => true;
    public override Dictionary<string, object> Proprieta => new()
    {
        ["famiglia"] = Testo("'Famiglia: Tipo' o parte del nome, come in info_modello."),
        ["punti"] = Geometria.SchemaPunti("Punti di inserimento."),
        ["livello"] = Testo("Livello (default: livello della vista attiva)."),
        ["altezza_davanzale"] = Numero("Per le finestre: altezza davanzale in metri."),
    };
    public override string[] Obbligatori => new[] { "famiglia", "punti" };

    public override string Riepilogo(JsonObject input) =>
        $"Inserire {Json.ListaOggetti(input, "punti").Count} istanze di '{Json.Testo(input, "famiglia")}'.";

    public override string Esegui(UIApplication app, JsonObject input)
    {
        var doc = app.ActiveUIDocument.Document;
        var livello = Geometria.Livello(doc, Json.Testo(input, "livello"));
        var cercata = Json.TestoObbligatorio(input, "famiglia");
        var simbolo = new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>()
            .FirstOrDefault(s => $"{s.FamilyName}: {s.Name}".Equals(cercata, StringComparison.OrdinalIgnoreCase))
            ?? new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>()
            .FirstOrDefault(s => $"{s.FamilyName}: {s.Name}".Contains(cercata, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Famiglia '{cercata}' non trovata tra quelle caricate.");

        var ospitata = simbolo.Category?.BuiltInCategory is BuiltInCategory.OST_Doors or BuiltInCategory.OST_Windows;
        var punti = Geometria.Punti(input, "punti", livello.Elevation);

        return Transazioni.Esegui(doc, $"inserisci {simbolo.Name}", () =>
        {
            if (!simbolo.IsActive) { simbolo.Activate(); doc.Regenerate(); }
            var muri = ospitata
                ? new FilteredElementCollector(doc).OfClass(typeof(Wall)).Cast<Wall>().Where(w => w.LevelId == livello.Id).ToList()
                : new List<Wall>();
            var ids = new List<long>();
            var note = new List<string>();

            foreach (var p in punti)
            {
                FamilyInstance fi;
                if (ospitata)
                {
                    Wall? muro = null;
                    Curve? curva = null;
                    double distanza = double.MaxValue;
                    foreach (var w in muri)
                    {
                        if (w.Location is not LocationCurve lc) continue;
                        var d = lc.Curve.Distance(new XYZ(p.X, p.Y, lc.Curve.GetEndPoint(0).Z));
                        if (d < distanza) { distanza = d; muro = w; curva = lc.Curve; }
                    }
                    if (muro == null || curva == null || distanza > Aiuti.DaMetri(1))
                    {
                        note.Add($"nessun muro vicino a ({Aiuti.InMetri(p.X):0.00}; {Aiuti.InMetri(p.Y):0.00})");
                        continue;
                    }
                    var sulMuro = curva.Project(new XYZ(p.X, p.Y, curva.GetEndPoint(0).Z)).XYZPoint;
                    fi = doc.Create.NewFamilyInstance(new XYZ(sulMuro.X, sulMuro.Y, livello.Elevation), simbolo, muro, livello, StructuralType.NonStructural);
                    if (Json.Numero(input, "altezza_davanzale") is { } dav)
                        fi.get_Parameter(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM)?.Set(Aiuti.DaMetri(dav));
                }
                else
                {
                    fi = doc.Create.NewFamilyInstance(p, simbolo, livello, StructuralType.NonStructural);
                }
                ids.Add(fi.Id.Value);
            }
            var msg = $"Inserite {ids.Count} istanze di {simbolo.FamilyName}: {simbolo.Name}. Id: {string.Join(", ", ids)}";
            return note.Count > 0 ? msg + " Note: " + string.Join("; ", note) : msg;
        });
    }
}
