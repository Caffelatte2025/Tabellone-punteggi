using System.Text;
using System.Text.Json.Nodes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using RevitAssistente.Revit;

namespace RevitAssistente.Strumenti;

/// <summary>Parti comuni agli strumenti che modellano partendo da un DWG.</summary>
internal static class Dwg
{
    public static Dictionary<string, object> Campi(Dictionary<string, object> altri)
    {
        var d = new Dictionary<string, object>
        {
            ["dwg"] = new { type = "string", description = "Nome (anche parziale) o id del DWG. Se omesso: l'unico DWG nella vista attiva." },
            ["layer"] = new { type = "array", items = new { type = "string" }, description = "Layer del DWG da usare (nomi da leggi_dwg; ammesso * come jolly, es. 'A-MURI*')." },
            ["livello"] = new { type = "string", description = "Livello Revit. Default: livello della pianta in cui è inserito il DWG, altrimenti quello della vista attiva." },
        };
        foreach (var kv in altri) d[kv.Key] = kv.Value;
        return d;
    }

    public static (DisegnoCad disegno, Level livello, Func<string, bool> filtro) Prepara(UIApplication app, JsonObject input)
    {
        var doc = app.ActiveUIDocument.Document;
        var ist = LettoreCad.Trova(doc, doc.ActiveView, Json.Testo(input, "dwg"));
        var nomeLiv = Json.Testo(input, "livello");
        var livello = (nomeLiv != null ? Aiuti.PerNome<Level>(doc, nomeLiv) : null)
            ?? (nomeLiv == null ? LettoreCad.LivelloDi(doc, ist) ?? doc.ActiveView?.GenLevel : null)
            ?? throw new InvalidOperationException(nomeLiv != null ? $"Livello '{nomeLiv}' non trovato." : "Indica il livello.");
        var filtro = LettoreCad.FiltroLayer(Json.ListaTesti(input, "layer"));
        return (LettoreCad.Leggi(doc, ist), livello, filtro);
    }

    public static string M(double piedi) => $"{Aiuti.InMetri(piedi):0.00}";
    public static string Cm(double piedi) => $"{Aiuti.InMetri(piedi) * 100:0.#}";

    /// <summary>Simbolo di famiglia per "Famiglia: Tipo", per nome di famiglia o parte del nome.</summary>
    public static List<FamilySymbol> Simboli(Document doc, string cercato)
    {
        var tutti = new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>().ToList();
        var esatto = tutti.Where(s => $"{s.FamilyName}: {s.Name}".Equals(cercato, StringComparison.OrdinalIgnoreCase)).ToList();
        if (esatto.Count > 0) return esatto;
        var famiglia = tutti.Where(s => s.FamilyName.Equals(cercato, StringComparison.OrdinalIgnoreCase)).ToList();
        if (famiglia.Count > 0) return famiglia;
        var parziale = tutti.Where(s => $"{s.FamilyName}: {s.Name}".Contains(cercato, StringComparison.OrdinalIgnoreCase)).ToList();
        if (parziale.Count > 0) return parziale;
        throw new InvalidOperationException($"Famiglia '{cercato}' non trovata tra quelle caricate (usa info_modello).");
    }

    private static readonly string[] NomiLarghezza = { "Larghezza", "Width", "b", "Larghezza nominale", "Diametro", "Diameter" };
    private static readonly string[] NomiProfondita = { "Profondità", "Depth", "h", "Spessore", "Lunghezza", "Length" };

    public static Parameter? ParLarghezza(Element s) =>
        s.get_Parameter(BuiltInParameter.DOOR_WIDTH) is { HasValue: true } p1 ? p1
        : s.get_Parameter(BuiltInParameter.WINDOW_WIDTH) is { HasValue: true } p2 ? p2
        : s.get_Parameter(BuiltInParameter.FAMILY_WIDTH_PARAM) is { HasValue: true } p3 ? p3
        : NomiLarghezza.Select(s.LookupParameter).FirstOrDefault(p => p is { HasValue: true, StorageType: StorageType.Double });

    public static Parameter? ParProfondita(Element s) =>
        NomiProfondita.Select(s.LookupParameter).FirstOrDefault(p => p is { HasValue: true, StorageType: StorageType.Double });

    public static double? Larghezza(Element s) => ParLarghezza(s)?.AsDouble();
    public static double? Profondita(Element s) => ParProfondita(s)?.AsDouble();
}

// ============================================================================

public class ImportaDwg : Strumento
{
    public override string Nome => "importa_dwg";
    public override string Descrizione =>
        "Collega (o importa) un file DWG in una pianta, per poi modellare a partire dalle sue linee. " +
        "Di norma va collegato solo nella vista della pianta del livello corrispondente.";
    public override bool Modifica => true;
    public override Dictionary<string, object> Proprieta => new()
    {
        ["percorso"] = Testo("Percorso completo del file .dwg sul PC dell'utente."),
        ["vista"] = Testo("Nome della pianta in cui inserirlo (default: vista attiva)."),
        ["modalita"] = Scelta("'collega' (default, resta aggiornabile) o 'importa'.", "collega", "importa"),
        ["unita"] = Scelta("Unità del DWG (default 'auto', quelle salvate nel file).", "auto", "mm", "cm", "m"),
        ["posizione"] = Scelta("Posizionamento (default 'origine': origine DWG su origine interna di Revit).", "origine", "centro", "coordinate_condivise"),
        ["solo_vista"] = Booleano("Visibile solo nella vista (default true, consigliato per le piante)."),
    };
    public override string[] Obbligatori => new[] { "percorso" };

    public override string Riepilogo(JsonObject input) =>
        $"{(Json.Testo(input, "modalita") == "importa" ? "Importare" : "Collegare")} il DWG '{Path.GetFileName(Json.Testo(input, "percorso"))}' " +
        $"nella vista '{Json.Testo(input, "vista") ?? "attiva"}'.";

    public override string Esegui(UIApplication app, JsonObject input)
    {
        var doc = app.ActiveUIDocument.Document;
        var percorso = Json.TestoObbligatorio(input, "percorso").Trim('"', ' ');
        if (!File.Exists(percorso)) throw new InvalidOperationException($"File non trovato: {percorso}");
        var vista = Json.Testo(input, "vista") is { } nv
            ? new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                  .FirstOrDefault(v => !v.IsTemplate && v.Name.Equals(nv, StringComparison.OrdinalIgnoreCase))
              ?? throw new InvalidOperationException($"Vista '{nv}' non trovata.")
            : doc.ActiveView;

        var opz = new DWGImportOptions
        {
            ThisViewOnly = Json.Testo(input, "solo_vista") != "false",
            Placement = Json.Testo(input, "posizione") switch
            {
                "centro" => ImportPlacement.Centered,
                "coordinate_condivise" => ImportPlacement.Shared,
                _ => ImportPlacement.Origin,
            },
            Unit = Json.Testo(input, "unita") switch
            {
                "mm" => ImportUnit.Millimeter,
                "cm" => ImportUnit.Centimeter,
                "m" => ImportUnit.Meter,
                _ => ImportUnit.Default,
            },
        };

        return Transazioni.Esegui(doc, "DWG " + Path.GetFileName(percorso), () =>
        {
            ElementId id;
            if (Json.Testo(input, "modalita") == "importa") doc.Import(percorso, opz, vista, out id);
            else doc.Link(percorso, opz, vista, out id);
            if (id == null || id == ElementId.InvalidElementId) throw new InvalidOperationException("Revit non ha inserito il DWG.");
            return $"DWG '{Path.GetFileName(percorso)}' inserito nella vista '{vista.Name}' (id {id.Value}). Usa leggi_dwg per analizzarlo.";
        });
    }
}

// ============================================================================

public class LeggiDwg : Strumento
{
    public override string Nome => "leggi_dwg";
    public override string Descrizione =>
        "Analizza un DWG collegato/importato: layer con numero di linee, archi, polilinee chiuse e blocchi, " +
        "spessori ricorrenti tra linee parallele (indicano muri a doppia linea), dimensioni tipiche dei blocchi " +
        "(porte, finestre, arredi, sanitari, terminali) ed estensione del disegno. Da usare prima di modellare da DWG.";
    public override bool Modifica => false;
    public override Dictionary<string, object> Proprieta => new()
    {
        ["dwg"] = Testo("Nome (anche parziale) o id del DWG. Se omesso: l'unico DWG nella vista attiva, oppure l'elenco dei DWG."),
        ["layer"] = ListaTesti("Facoltativo: analizza solo questi layer (ammesso *)."),
    };

    public override string Esegui(UIApplication app, JsonObject input)
    {
        var doc = app.ActiveUIDocument.Document;
        var sb = new StringBuilder();
        var tutti = LettoreCad.Importazioni(doc, null);
        if (tutti.Count == 0) return "Nel progetto non ci sono DWG. L'utente può trascinare il file .dwg nella chat oppure usare Inserisci → Collega CAD.";

        ImportInstance ist;
        try { ist = LettoreCad.Trova(doc, doc.ActiveView, Json.Testo(input, "dwg")); }
        catch (InvalidOperationException ex) { return ex.Message; }

        var d = LettoreCad.Leggi(doc, ist);
        var filtro = Json.ListaTesti(input, "layer") is { Count: > 0 } l ? LettoreCad.FiltroLayer(l) : (_ => true);
        var vista = ist.ViewSpecific ? doc.GetElement(ist.OwnerViewId) as View : null;
        sb.AppendLine($"DWG '{d.Nome}' (id {ist.Id.Value}, {(ist.IsLinked ? "collegato" : "importato")}" +
                      (vista != null ? $", solo nella vista '{vista.Name}', livello '{vista.GenLevel?.Name}'" : ", visibile in tutte le viste") + ")");

        var punti = d.Curve.SelectMany(c => new[] { c.Curva.GetEndPoint(0), c.Curva.GetEndPoint(1) }).ToList();
        if (punti.Count > 0)
        {
            double x0 = punti.Min(p => p.X), x1 = punti.Max(p => p.X), y0 = punti.Min(p => p.Y), y1 = punti.Max(p => p.Y);
            sb.AppendLine($"Estensione: X {Dwg.M(x0)} → {Dwg.M(x1)} m, Y {Dwg.M(y0)} → {Dwg.M(y1)} m " +
                          $"(ingombro {Dwg.M(x1 - x0)} × {Dwg.M(y1 - y0)} m).");
            var lato = Aiuti.InMetri(Math.Max(x1 - x0, y1 - y0));
            if (lato > 3000) sb.AppendLine("ATTENZIONE: ingombro enorme, forse le unità di importazione sono sbagliate (es. mm letti come m).");
            if (lato < 2) sb.AppendLine("ATTENZIONE: ingombro minuscolo, forse le unità di importazione sono sbagliate (es. m letti come mm).");
        }

        var muri = Aiuti.DaMetri(0.04);
        var muriMax = Aiuti.DaMetri(0.8);
        sb.AppendLine("\nLAYER:");
        foreach (var layer in d.Layer.Where(filtro))
        {
            var linee = d.Curve.Where(c => c.Layer.Equals(layer, StringComparison.OrdinalIgnoreCase)).ToList();
            var rette = linee.Select(c => c.Curva).OfType<Line>().ToList();
            var archi = linee.Count - rette.Count;
            var chiuse = d.PolilineeChiuse.Count(p => p.Layer.Equals(layer, StringComparison.OrdinalIgnoreCase));
            var blocchi = d.Blocchi.Where(b => b.Layer.Equals(layer, StringComparison.OrdinalIgnoreCase)).ToList();

            var riga = new StringBuilder($"- {layer}: ");
            var parti = new List<string>();
            if (rette.Count > 0) parti.Add($"{rette.Count} linee (tot. {Dwg.M(rette.Sum(r => r.Length))} m)");
            if (archi > 0) parti.Add($"{archi} archi");
            if (chiuse > 0) parti.Add($"{chiuse} polilinee chiuse");
            if (blocchi.Count > 0) parti.Add($"{blocchi.Count} blocchi");
            riga.Append(string.Join(", ", parti));

            if (rette.Count >= 4)
            {
                var spessori = AnalisiCad.SpessoriRicorrenti(rette, muri, muriMax).Where(s => s.lunghezza > Aiuti.DaMetri(1)).Take(5).ToList();
                if (spessori.Count > 0)
                    riga.Append(". Linee parallele a distanza ricorrente: " +
                                string.Join(", ", spessori.Select(s => $"{Dwg.Cm(s.spessore)} cm ({Dwg.M(s.lunghezza)} m)")));
            }
            if (blocchi.Count > 0)
            {
                var tipici = blocchi.GroupBy(b =>
                    {
                        var (w, p) = b.Dimensioni;
                        return $"{Math.Round(Aiuti.InMetri(w) * 20) / 20:0.00}×{Math.Round(Aiuti.InMetri(p) * 20) / 20:0.00}" +
                               (string.IsNullOrEmpty(b.Nome) ? "" : $" '{b.Nome}'");
                    })
                    .OrderByDescending(g => g.Count()).Take(6).Select(g => $"{g.Key} m ×{g.Count()}");
                riga.Append(". Blocchi (dimensioni lungo i loro assi): " + string.Join(", ", tipici));
            }
            sb.AppendLine(riga.ToString());
        }
        sb.AppendLine("\nNote: le distanze ricorrenti tra linee parallele indicano muri a doppia linea (spessore). " +
                      "I blocchi sono porte, finestre, arredi, sanitari o simboli impiantistici. " +
                      "Le polilinee chiuse e i contorni chiusi servono per solai, pavimenti, tetti, controsoffitti e pilastri.");
        return sb.ToString();
    }
}

// ============================================================================

public class MuriDaDwg : Strumento
{
    public override string Nome => "muri_da_dwg";
    public override string Descrizione =>
        "Crea i muri dalle linee di uno o più layer del DWG. Modalità 'doppia_linea': riconosce le due facce parallele, " +
        "ricava asse e spessore, unisce i tratti interrotti dalle aperture e chiude angoli e incroci. Modalità 'asse': " +
        "ogni linea/arco è l'asse di un muro. Il tipo si sceglie per spessore (e se manca si crea) oppure si impone.";
    public override bool Modifica => true;
    public override Dictionary<string, object> Proprieta => Dwg.Campi(new()
    {
        ["modalita"] = Scelta("Default 'doppia_linea'.", "doppia_linea", "asse"),
        ["tipo_muro"] = Testo("Tipo di muro da usare per tutti. Se omesso: tipo con lo spessore più vicino (±1 cm)."),
        ["crea_tipi_mancanti"] = Booleano("Se manca un tipo con quello spessore, lo crea duplicando 'tipo_base' (default true)."),
        ["tipo_base"] = Testo("Tipo da duplicare per i nuovi spessori (default: il primo muro di base)."),
        ["spessore_min"] = Numero("Spessore minimo in metri (default 0.05)."),
        ["spessore_max"] = Numero("Spessore massimo in metri (default 0.80)."),
        ["chiudi_aperture_fino_a"] = Numero("Chiude i vuoti tra tratti allineati fino a questa larghezza in metri (porte, finestre, incroci). Default 2.5; 0 per non chiudere."),
        ["altezza"] = Numero("Altezza in metri (default 3), se non c'è livello_superiore."),
        ["livello_superiore"] = Testo("Vincolo superiore (nome livello)."),
        ["offset_superiore"] = Numero("Offset dal livello superiore in metri."),
        ["offset_base"] = Numero("Offset di base in metri."),
        ["strutturale"] = Booleano("Muri strutturali."),
    });
    public override string[] Obbligatori => new[] { "layer" };

    private (List<TrattoMuro> tratti, Level livello) Analizza(UIApplication app, JsonObject input)
    {
        var (d, livello, filtro) = Dwg.Prepara(app, input);
        var curve = d.Curve.Where(c => filtro(c.Layer)).Select(c => c.Curva).ToList();
        if (curve.Count == 0) throw new InvalidOperationException("Nessuna linea sui layer indicati.");
        List<TrattoMuro> tratti;
        if (Json.Testo(input, "modalita") == "asse")
        {
            tratti = curve.Select(c => new TrattoMuro(c.GetEndPoint(0), c.GetEndPoint(1), 0)).ToList();
        }
        else
        {
            tratti = AnalisiCad.MuriDaDoppiaLinea(curve.OfType<Line>(),
                Aiuti.DaMetri(Json.Numero(input, "spessore_min") ?? 0.05),
                Aiuti.DaMetri(Json.Numero(input, "spessore_max") ?? 0.80),
                Aiuti.DaMetri(Json.Numero(input, "chiudi_aperture_fino_a") ?? 2.5));
        }
        return (tratti, livello);
    }

    public override string? Anteprima(UIApplication app, JsonObject input)
    {
        var (tratti, livello) = Analizza(app, input);
        var doc = app.ActiveUIDocument.Document;
        var esistenti = new FilteredElementCollector(doc).OfClass(typeof(Wall)).Cast<Wall>().Count(w => w.LevelId == livello.Id);
        var sb = new StringBuilder($"Muri riconosciuti: {tratti.Count} sul livello '{livello.Name}'");
        if (Json.Testo(input, "modalita") != "asse")
            sb.Append(": " + string.Join(", ", tratti.GroupBy(t => Dwg.Cm(t.Spessore)).OrderByDescending(g => g.Count())
                .Select(g => $"{g.Count()} da {g.Key} cm ({Dwg.M(g.Sum(t => t.Lunghezza))} m)")));
        if (esistenti > 0) sb.Append($"\nATTENZIONE: sul livello ci sono già {esistenti} muri, potrebbero crearsi doppioni.");
        return sb.ToString();
    }

    public override string Riepilogo(JsonObject input) =>
        $"Creare i muri dai layer {string.Join(", ", Json.ListaTesti(input, "layer"))} del DWG" +
        (Json.Testo(input, "tipo_muro") is { } t ? $" con il tipo '{t}'." : ", scegliendo il tipo per spessore.");

    public override string Esegui(UIApplication app, JsonObject input)
    {
        var doc = app.ActiveUIDocument.Document;
        var (tratti, livello) = Analizza(app, input);
        if (tratti.Count == 0) return "Nessun muro riconosciuto: controlla layer e spessori (usa leggi_dwg).";

        WallType? imposto = Json.Testo(input, "tipo_muro") is { } nt
            ? Aiuti.PerNome<WallType>(doc, nt) ?? throw new InvalidOperationException($"Tipo di muro '{nt}' non trovato.")
            : null;
        if (imposto == null && Json.Testo(input, "modalita") == "asse")
            imposto = doc.GetElement(doc.GetDefaultElementTypeId(ElementTypeGroup.WallType)) as WallType;
        var creaTipi = Json.Testo(input, "crea_tipi_mancanti") != "false";
        var tipiBase = new FilteredElementCollector(doc).OfClass(typeof(WallType)).Cast<WallType>().Where(w => w.Kind == WallKind.Basic).ToList();
        var tipoBase = Json.Testo(input, "tipo_base") is { } nb
            ? Aiuti.PerNome<WallType>(doc, nb) ?? throw new InvalidOperationException($"Tipo base '{nb}' non trovato.")
            : tipiBase.FirstOrDefault() ?? throw new InvalidOperationException("Nel progetto non c'è nessun tipo di muro di base.");

        var superiore = Json.Testo(input, "livello_superiore") is { } ns
            ? Aiuti.PerNome<Level>(doc, ns) ?? throw new InvalidOperationException($"Livello '{ns}' non trovato.")
            : null;
        var altezza = Aiuti.DaMetri(Json.Numero(input, "altezza") ?? 3);
        var offBase = Aiuti.DaMetri(Json.Numero(input, "offset_base") ?? 0);
        var strutt = Json.Bool(input, "strutturale");
        var tol = Aiuti.DaMetri(0.01);

        return Transazioni.Esegui(doc, "muri da DWG", () =>
        {
            var perSpessore = new Dictionary<long, WallType>();
            var tipiCreati = new List<string>();
            WallType TipoPer(double s)
            {
                if (imposto != null) return imposto;
                var chiave = (long)Math.Round(Aiuti.InMetri(s) * 1000);
                if (perSpessore.TryGetValue(chiave, out var t)) return t;
                t = tipiBase.Where(w => Math.Abs(w.Width - s) <= tol).OrderBy(w => Math.Abs(w.Width - s)).FirstOrDefault();
                if (t == null && creaTipi)
                {
                    var nome = $"DWG - {Dwg.Cm(s)} cm";
                    t = tipiBase.FirstOrDefault(w => w.Name == nome);
                    if (t == null)
                    {
                        t = (WallType)tipoBase.Duplicate(nome);
                        var cs = t.GetCompoundStructure();
                        var indice = cs.StructuralMaterialIndex >= 0 ? cs.StructuralMaterialIndex : Math.Max(0, cs.GetFirstCoreLayerIndex());
                        var nuova = cs.GetLayerWidth(indice) + (s - cs.GetWidth());
                        if (nuova > Aiuti.DaMetri(0.005)) cs.SetLayerWidth(indice, nuova);
                        else cs = CompoundStructure.CreateSingleLayerCompoundStructure(MaterialFunctionAssignment.Structure, s, cs.GetMaterialId(indice));
                        t.SetCompoundStructure(cs);
                        tipiBase.Add(t);
                        tipiCreati.Add(nome);
                    }
                }
                t ??= tipiBase.OrderBy(w => Math.Abs(w.Width - s)).First();
                perSpessore[chiave] = t;
                return t;
            }

            int creati = 0;
            var errori = new List<string>();
            foreach (var tr in tratti)
            {
                try
                {
                    var a = new XYZ(tr.A.X, tr.A.Y, livello.Elevation);
                    var b = new XYZ(tr.B.X, tr.B.Y, livello.Elevation);
                    var muro = Wall.Create(doc, Line.CreateBound(a, b), TipoPer(tr.Spessore).Id, livello.Id, altezza, offBase, false, strutt);
                    if (superiore != null)
                    {
                        muro.get_Parameter(BuiltInParameter.WALL_HEIGHT_TYPE)?.Set(superiore.Id);
                        if (Json.Numero(input, "offset_superiore") is { } os)
                            muro.get_Parameter(BuiltInParameter.WALL_TOP_OFFSET)?.Set(Aiuti.DaMetri(os));
                    }
                    creati++;
                }
                catch (Exception ex) { errori.Add(ex.Message); }
            }

            var msg = $"Creati {creati} muri sul livello '{livello.Name}'.";
            if (perSpessore.Count > 0)
                msg += " Tipi usati: " + string.Join(", ", perSpessore.Values.Distinct().Select(t => t.Name)) + ".";
            if (tipiCreati.Count > 0) msg += $" Tipi nuovi creati (stratigrafia da completare): {string.Join(", ", tipiCreati)}.";
            if (errori.Count > 0) msg += $" {errori.Count} tratti non creati (es. {errori[0]}).";
            return msg + " Da controllare: incroci particolari, muri curvi (non riconosciuti in doppia linea) e aperture chiuse dove serve un passaggio.";
        });
    }
}

// ============================================================================

public class ContorniDaDwg : Strumento
{
    public override string Nome => "contorni_da_dwg";
    public override string Descrizione =>
        "Crea pavimenti, solai, tetti o controsoffitti dai contorni chiusi di un layer del DWG (polilinee chiuse o linee " +
        "concatenate; i contorni interni diventano fori), oppure (sorgente='locali') un pavimento/controsoffitto per ogni locale del livello.";
    public override bool Modifica => true;
    public override Dictionary<string, object> Proprieta => Dwg.Campi(new()
    {
        ["categoria"] = Scelta("Cosa creare.", "pavimento", "solaio", "tetto", "controsoffitto"),
        ["sorgente"] = Scelta("Default 'dwg'. 'locali' usa i contorni dei locali esistenti (layer non serve).", "dwg", "locali"),
        ["tipo"] = Testo("Nome del tipo (default: predefinito della categoria)."),
        ["offset"] = Numero("Offset dal livello in metri (controsoffitto: default 2.70)."),
        ["area_minima"] = Numero("Scarta i contorni più piccoli di questi m² (default 0.5)."),
        ["pendenza"] = Numero("Solo tetti: pendenza delle falde in gradi (default 0 = piano)."),
        ["falde"] = Scelta("Solo tetti: quali lati generano falda (default 'tutti' se c'è pendenza).", "tutti", "lati_lunghi", "nessuno"),
        ["sporto"] = Numero("Solo tetti: sporto di gronda in metri (default 0)."),
    });
    public override string[] Obbligatori => new[] { "categoria" };

    private (List<Contorno> contorni, Level livello) Analizza(UIApplication app, JsonObject input)
    {
        var doc = app.ActiveUIDocument.Document;
        var areaMin = Aiuti.DaMetri(1) * Aiuti.DaMetri(1) * (Json.Numero(input, "area_minima") ?? 0.5);
        if (Json.Testo(input, "sorgente") == "locali")
        {
            var nomeLiv = Json.Testo(input, "livello");
            var livello = (nomeLiv != null ? Aiuti.PerNome<Level>(doc, nomeLiv) : doc.ActiveView?.GenLevel)
                ?? throw new InvalidOperationException("Indica il livello.");
            var opz = new SpatialElementBoundaryOptions { SpatialElementBoundaryLocation = SpatialElementBoundaryLocation.Finish };
            var contorni = new List<Contorno>();
            foreach (var r in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Rooms).OfType<Room>()
                         .Where(r => r.LevelId == livello.Id && r.Area > areaMin))
            {
                try
                {
                    var anelli = r.GetBoundarySegments(opz)
                        .Select(l => CurveLoop.Create(l.Select(seg =>
                        {
                            var cu = seg.GetCurve();
                            return cu.CreateTransformed(Transform.CreateTranslation(new XYZ(0, 0, -cu.GetEndPoint(0).Z)));
                        }).ToList()))
                        .ToList();
                    if (anelli.Count == 0) continue;
                    var c = new Contorno { Esterno = anelli[0], Area = r.Area, Poligono = AnalisiCad.Poligono(anelli[0]) };
                    c.Fori.AddRange(anelli.Skip(1));
                    contorni.Add(c);
                }
                catch { /* locale con contorno non valido */ }
            }
            return (contorni, livello);
        }

        var (d, liv, filtro) = Dwg.Prepara(app, input);
        var curve = d.Curve.Where(c => filtro(c.Layer)).Select(c => c.Curva);
        var poli = d.PolilineeChiuse.Where(p => filtro(p.Layer)).Select(p => p.Punti);
        return (AnalisiCad.Contorni(curve, poli, areaMin), liv);
    }

    public override string? Anteprima(UIApplication app, JsonObject input)
    {
        var (contorni, livello) = Analizza(app, input);
        var mq = contorni.Sum(c => Aiuti.InMetriQuadri(c.Area));
        return $"Contorni trovati: {contorni.Count} (totale {mq:0.0} m², fori {contorni.Sum(c => c.Fori.Count)}) sul livello '{livello.Name}'.";
    }

    public override string Riepilogo(JsonObject input) =>
        $"Creare {Json.Testo(input, "categoria")} '{Json.Testo(input, "tipo") ?? "predefinito"}' " +
        (Json.Testo(input, "sorgente") == "locali" ? "per ogni locale." : $"dai contorni dei layer {string.Join(", ", Json.ListaTesti(input, "layer"))}.");

    public override string Esegui(UIApplication app, JsonObject input)
    {
        var doc = app.ActiveUIDocument.Document;
        var (contorni, livello) = Analizza(app, input);
        if (contorni.Count == 0) return "Nessun contorno chiuso trovato. Controlla il layer (usa leggi_dwg) o l'area minima.";
        var cat = Json.TestoObbligatorio(input, "categoria");
        var nomeTipo = Json.Testo(input, "tipo");
        var offset = Json.Numero(input, "offset");
        var z = livello.Elevation;

        ElementId Tipo<T>(ElementTypeGroup gruppo) where T : ElementType =>
            nomeTipo != null
                ? Aiuti.PerNome<T>(doc, nomeTipo)?.Id ?? throw new InvalidOperationException($"Tipo '{nomeTipo}' non trovato.")
                : doc.GetDefaultElementTypeId(gruppo);

        return Transazioni.Esegui(doc, cat + " da DWG", () =>
        {
            var ids = new List<long>();
            var errori = new List<string>();
            foreach (var c in contorni)
            {
                try
                {
                    var anelli = new List<CurveLoop> { AnalisiCad.AQuota(c.Esterno, z) };
                    anelli.AddRange(c.Fori.Select(f => AnalisiCad.AQuota(f, z)));
                    Element el;
                    switch (cat)
                    {
                        case "controsoffitto":
                            el = Ceiling.Create(doc, anelli, Tipo<CeilingType>(ElementTypeGroup.CeilingType), livello.Id);
                            el.get_Parameter(BuiltInParameter.CEILING_HEIGHTABOVELEVEL_PARAM)?.Set(Aiuti.DaMetri(offset ?? 2.70));
                            break;
                        case "tetto":
                            el = CreaTetto(doc, c, livello, Tipo<RoofType>(ElementTypeGroup.RoofType), input);
                            if (offset is { } ot) el.get_Parameter(BuiltInParameter.ROOF_LEVEL_OFFSET_PARAM)?.Set(Aiuti.DaMetri(ot));
                            break;
                        default:
                            el = Floor.Create(doc, anelli, Tipo<FloorType>(ElementTypeGroup.FloorType), livello.Id, cat == "solaio", null, 0);
                            if (offset is { } of) el.get_Parameter(BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM)?.Set(Aiuti.DaMetri(of));
                            break;
                    }
                    ids.Add(el.Id.Value);
                }
                catch (Exception ex) { errori.Add(ex.Message); }
            }
            var msg = $"Creati {ids.Count} elementi '{cat}' sul livello '{livello.Name}'. Id: {string.Join(", ", ids.Take(60))}";
            if (errori.Count > 0) msg += $"\n{errori.Count} contorni non creati (es. {errori[0]}).";
            return msg;
        });
    }

    private static Element CreaTetto(Document doc, Contorno c, Level livello, ElementId tipoId, JsonObject input)
    {
        var esterno = AnalisiCad.Allarga(c.Esterno, Aiuti.DaMetri(Json.Numero(input, "sporto") ?? 0));
        var impronta = new CurveArray();
        foreach (var curva in AnalisiCad.AQuota(esterno, livello.Elevation)) impronta.Append(curva);
        foreach (var f in c.Fori) foreach (var curva in AnalisiCad.AQuota(f, livello.Elevation)) impronta.Append(curva);

        var tetto = doc.Create.NewFootPrintRoof(impronta, livello, (RoofType)doc.GetElement(tipoId), out ModelCurveArray bordi);
        var gradi = Json.Numero(input, "pendenza") ?? 0;
        var falde = Json.Testo(input, "falde") ?? (gradi > 0 ? "tutti" : "nessuno");
        var (dirLunga, _) = AnalisiCad.LatoPiuLungo(esterno);
        foreach (ModelCurve mc in bordi)
        {
            var curva = mc.GeometryCurve;
            var falda = gradi > 0 && falde switch
            {
                "tutti" => true,
                "lati_lunghi" => curva is Line && Math.Abs((curva.GetEndPoint(1) - curva.GetEndPoint(0)).Normalize().DotProduct(dirLunga)) > 0.99,
                _ => false,
            };
            tetto.set_DefinesSlope(mc, falda);
            if (falda) tetto.set_SlopeAngle(mc, Math.Tan(gradi * Math.PI / 180));
        }
        return tetto;
    }
}

// ============================================================================

public class FamiglieDaDwg : Strumento
{
    public override string Nome => "famiglie_da_dwg";
    public override string Descrizione =>
        "Inserisce istanze di una famiglia caricata nella posizione e rotazione dei blocchi di un layer del DWG " +
        "(porte e finestre ospitate nel muro più vicino; arredi, sanitari, apparecchi, terminali, pilastri...), oppure " +
        "(sorgente='contorni') al centro dei contorni chiusi, utile per i pilastri disegnati come rettangoli. " +
        "Può scegliere il tipo per larghezza misurata sul disegno e creare i tipi mancanti.";
    public override bool Modifica => true;
    public override Dictionary<string, object> Proprieta => Dwg.Campi(new()
    {
        ["famiglia"] = Testo("'Famiglia: Tipo' oppure solo il nome della famiglia (il tipo verrà scelto per dimensione)."),
        ["sorgente"] = Scelta("Default 'blocchi'.", "blocchi", "contorni"),
        ["nome_blocco"] = Testo("Solo blocchi con questo nome (contiene), se il DWG lo espone."),
        ["dimensione_min"] = Numero("Scarta blocchi/contorni con lato maggiore sotto questi metri."),
        ["dimensione_max"] = Numero("Scarta blocchi/contorni con lato maggiore oltre questi metri."),
        ["scegli_tipo_per_dimensione"] = Booleano("Sceglie il tipo della famiglia più vicino alla larghezza misurata (default true)."),
        ["crea_tipi_mancanti"] = Booleano("Se nessun tipo è entro 2 cm dalla larghezza misurata, ne crea uno (default false)."),
        ["altezza_davanzale"] = Numero("Finestre: altezza del davanzale in metri."),
        ["quota"] = Numero("Altri elementi: quota dal livello in metri."),
        ["livello_superiore"] = Testo("Pilastri: livello superiore."),
        ["ruota"] = Booleano("Applica la rotazione del blocco (default true)."),
    });
    public override string[] Obbligatori => new[] { "famiglia", "layer" };

    private sealed record Posizione(XYZ Punto, XYZ Asse, double Larghezza, double Profondita, BloccoCad? Blocco);

    private (List<Posizione> pos, Level livello) Analizza(UIApplication app, JsonObject input)
    {
        var (d, livello, filtro) = Dwg.Prepara(app, input);
        var min = Json.Numero(input, "dimensione_min") is { } a ? Aiuti.DaMetri(a) : 0;
        var max = Json.Numero(input, "dimensione_max") is { } b ? Aiuti.DaMetri(b) : double.MaxValue;
        var pos = new List<Posizione>();
        if (Json.Testo(input, "sorgente") == "contorni")
        {
            var curve = d.Curve.Where(c => filtro(c.Layer)).Select(c => c.Curva);
            var poli = d.PolilineeChiuse.Where(p => filtro(p.Layer)).Select(p => p.Punti);
            foreach (var c in AnalisiCad.Contorni(curve, poli, Aiuti.DaMetri(0.05) * Aiuti.DaMetri(0.05), conFori: false))
            {
                var (dir, _) = AnalisiCad.LatoPiuLungo(c.Esterno);
                var perp = new XYZ(-dir.Y, dir.X, 0);
                double x0 = c.Poligono.Min(p => p.DotProduct(dir)), x1 = c.Poligono.Max(p => p.DotProduct(dir));
                double y0 = c.Poligono.Min(p => p.DotProduct(perp)), y1 = c.Poligono.Max(p => p.DotProduct(perp));
                var centro = dir * ((x0 + x1) / 2) + perp * ((y0 + y1) / 2);
                pos.Add(new Posizione(centro, dir, x1 - x0, y1 - y0, null));
            }
        }
        else
        {
            var nome = Json.Testo(input, "nome_blocco");
            foreach (var bl in d.Blocchi.Where(b => filtro(b.Layer) && (nome == null || b.Nome.Contains(nome, StringComparison.OrdinalIgnoreCase))))
            {
                var (w, p) = bl.Dimensioni;
                pos.Add(new Posizione(bl.Centro, bl.AsseX, w, p, bl));
            }
        }
        pos = pos.Where(p => Math.Max(p.Larghezza, p.Profondita) >= min && Math.Max(p.Larghezza, p.Profondita) <= max).ToList();
        return (pos, livello);
    }

    public override string? Anteprima(UIApplication app, JsonObject input)
    {
        var (pos, livello) = Analizza(app, input);
        var gruppi = pos.GroupBy(p => $"{Dwg.M(p.Larghezza)}×{Dwg.M(p.Profondita)}").OrderByDescending(g => g.Count()).Take(8);
        return $"Posizioni trovate: {pos.Count} sul livello '{livello.Name}'. Dimensioni misurate: " +
               string.Join(", ", gruppi.Select(g => $"{g.Key} m ×{g.Count()}"));
    }

    public override string Riepilogo(JsonObject input) =>
        $"Inserire '{Json.Testo(input, "famiglia")}' nelle posizioni dei {(Json.Testo(input, "sorgente") == "contorni" ? "contorni" : "blocchi")} " +
        $"dei layer {string.Join(", ", Json.ListaTesti(input, "layer"))}.";

    public override string Esegui(UIApplication app, JsonObject input)
    {
        var doc = app.ActiveUIDocument.Document;
        var (pos, livello) = Analizza(app, input);
        if (pos.Count == 0) return "Nessun blocco o contorno trovato sui layer indicati (usa leggi_dwg).";
        var simboli = Dwg.Simboli(doc, Json.TestoObbligatorio(input, "famiglia"));
        var cat = simboli[0].Category?.BuiltInCategory ?? BuiltInCategory.INVALID;
        var ospitata = cat is BuiltInCategory.OST_Doors or BuiltInCategory.OST_Windows;
        var pilastro = cat is BuiltInCategory.OST_StructuralColumns or BuiltInCategory.OST_Columns;
        var perDimensione = Json.Testo(input, "scegli_tipo_per_dimensione") != "false" && simboli.Count > 1;
        var creaTipi = Json.Bool(input, "crea_tipi_mancanti");
        var ruota = Json.Testo(input, "ruota") != "false";
        var superiore = Json.Testo(input, "livello_superiore") is { } ns ? Aiuti.PerNome<Level>(doc, ns) : null;
        var muri = ospitata
            ? new FilteredElementCollector(doc).OfClass(typeof(Wall)).Cast<Wall>().Where(w => w.LevelId == livello.Id && w.Location is LocationCurve).ToList()
            : new List<Wall>();
        if (ospitata && muri.Count == 0) throw new InvalidOperationException($"Sul livello '{livello.Name}' non ci sono muri: crea prima i muri.");

        return Transazioni.Esegui(doc, "famiglie da DWG", () =>
        {
            var creati = 0;
            var tipiCreati = new List<string>();
            var errori = new List<string>();
            var conteggioTipi = new Dictionary<string, int>();

            FamilySymbol Scegli(double larghezza, double profondita)
            {
                if (!perDimensione && !creaTipi) return simboli[0];
                var candidati = simboli.Select(s => (s, w: Dwg.Larghezza(s), p: Dwg.Profondita(s))).ToList();
                var conMisura = candidati.Where(c => c.w != null).ToList();
                if (conMisura.Count == 0) return simboli[0];
                double Scarto((FamilySymbol s, double? w, double? p) c) =>
                    Math.Abs(c.w!.Value - larghezza) + (pilastro && c.p != null ? Math.Abs(c.p.Value - profondita) : 0);
                var migliore = conMisura.OrderBy(Scarto).First();
                if (creaTipi && Math.Abs(migliore.w!.Value - larghezza) > Aiuti.DaMetri(0.02))
                {
                    var nome = pilastro ? $"{Dwg.Cm(larghezza)}x{Dwg.Cm(profondita)}" : $"L{Dwg.Cm(larghezza)}";
                    var esistente = simboli.FirstOrDefault(s => s.Name == nome);
                    if (esistente != null) return esistente;
                    var nuovo = (FamilySymbol)migliore.s.Duplicate(nome);
                    var pw = Dwg.ParLarghezza(nuovo);
                    if (pw != null && !pw.IsReadOnly) pw.Set(larghezza);
                    if (pilastro && Dwg.ParProfondita(nuovo) is { IsReadOnly: false } pp) pp.Set(profondita);
                    simboli.Add(nuovo);
                    tipiCreati.Add(nome);
                    return nuovo;
                }
                return migliore.s;
            }

            foreach (var p in pos)
            {
                try
                {
                    FamilyInstance fi;
                    if (ospitata)
                    {
                        Wall? muro = null;
                        double dist = double.MaxValue;
                        foreach (var w in muri)
                        {
                            var c = ((LocationCurve)w.Location).Curve;
                            var dd = c.Distance(new XYZ(p.Punto.X, p.Punto.Y, c.GetEndPoint(0).Z));
                            if (dd < dist) { dist = dd; muro = w; }
                        }
                        if (muro == null || dist > Aiuti.DaMetri(1)) { errori.Add("nessun muro entro 1 m"); continue; }
                        var curva = ((LocationCurve)muro.Location).Curve;
                        XYZ punto;
                        double larghezza;
                        if (curva is Line linea && p.Blocco != null)
                        {
                            // Larghezza e centro misurati lungo il muro (l'arco di apertura non sposta il centro)
                            var dir = linea.Direction;
                            var (t0, t1) = p.Blocco.Estensione(dir);
                            larghezza = t1 - t0;
                            var origine = linea.GetEndPoint(0);
                            punto = origine + dir * ((t0 + t1) / 2 - origine.DotProduct(dir));
                        }
                        else
                        {
                            larghezza = p.Larghezza;
                            punto = curva.Project(new XYZ(p.Punto.X, p.Punto.Y, curva.GetEndPoint(0).Z)).XYZPoint;
                        }
                        var s = Scegli(larghezza, p.Profondita);
                        if (!s.IsActive) { s.Activate(); doc.Regenerate(); }
                        fi = doc.Create.NewFamilyInstance(new XYZ(punto.X, punto.Y, livello.Elevation), s, muro, livello, StructuralType.NonStructural);
                        if (cat == BuiltInCategory.OST_Windows && Json.Numero(input, "altezza_davanzale") is { } dav)
                            fi.get_Parameter(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM)?.Set(Aiuti.DaMetri(dav));
                    }
                    else
                    {
                        var s = Scegli(p.Larghezza, p.Profondita);
                        if (!s.IsActive) { s.Activate(); doc.Regenerate(); }
                        var punto = new XYZ(p.Punto.X, p.Punto.Y, livello.Elevation);
                        var tipoStr = cat == BuiltInCategory.OST_StructuralColumns ? StructuralType.Column : StructuralType.NonStructural;
                        fi = doc.Create.NewFamilyInstance(punto, s, livello, tipoStr);
                        var angolo = Math.Atan2(p.Asse.Y, p.Asse.X);
                        if (ruota && Math.Abs(angolo) > 1e-4)
                            ElementTransformUtils.RotateElement(doc, fi.Id, Line.CreateBound(punto, punto + XYZ.BasisZ), angolo);
                        if (pilastro && superiore != null) fi.get_Parameter(BuiltInParameter.FAMILY_TOP_LEVEL_PARAM)?.Set(superiore.Id);
                        if (!pilastro && Json.Numero(input, "quota") is { } q)
                            fi.get_Parameter(BuiltInParameter.INSTANCE_ELEVATION_PARAM)?.Set(Aiuti.DaMetri(q));
                    }
                    var chiave = fi.Symbol.Name;
                    conteggioTipi[chiave] = conteggioTipi.GetValueOrDefault(chiave) + 1;
                    creati++;
                }
                catch (Exception ex) { errori.Add(ex.Message); }
            }

            var msg = $"Inseriti {creati} elementi di '{simboli[0].FamilyName}' sul livello '{livello.Name}'. Tipi: " +
                      string.Join(", ", conteggioTipi.Select(kv => $"{kv.Key} ×{kv.Value}")) + ".";
            if (tipiCreati.Count > 0) msg += $" Tipi creati: {string.Join(", ", tipiCreati)}.";
            if (errori.Count > 0)
                msg += $" {errori.Count} non inseriti: " + string.Join("; ", errori.GroupBy(e => e).Select(g => $"{g.Key} ({g.Count()})").Take(4)) + ".";
            if (ospitata) msg += " Controlla il verso di apertura delle porte (il disegno non lo trasmette in modo affidabile).";
            return msg;
        });
    }
}

// ============================================================================

public class LineeDaDwg : Strumento
{
    public override string Nome => "linee_da_dwg";
    public override string Descrizione =>
        "Crea elementi lineari dalle linee di un layer del DWG: travi, tubazioni, condotti, passerelle portacavi o tubi protettivi. " +
        "Per gli impianti prova a inserire i raccordi (curve, T, croci) dove le linee si incontrano, secondo le preferenze di instradamento del tipo.";
    public override bool Modifica => true;
    public override Dictionary<string, object> Proprieta => Dwg.Campi(new()
    {
        ["categoria"] = Scelta("Cosa creare.", "travi", "tubazioni", "condotti", "passerelle", "tubi_protettivi"),
        ["tipo"] = Testo("Tipo (es. tipo di tubazione o 'Famiglia: Tipo' della trave). Default: il primo disponibile."),
        ["sistema"] = Testo("Tubazioni/condotti: tipo di sistema (es. 'Acqua fredda', 'Mandata'). Default: il primo."),
        ["diametro"] = Numero("Tubazioni, condotti circolari, tubi protettivi: diametro in mm."),
        ["larghezza"] = Numero("Condotti rettangolari, passerelle: larghezza in mm."),
        ["altezza"] = Numero("Condotti rettangolari, passerelle: altezza in mm."),
        ["quota"] = Numero("Quota dell'asse dal livello in metri (impianti default 2.70; travi: offset, default 0)."),
        ["raccordi"] = Booleano("Impianti: inserisce i raccordi agli incroci (default true)."),
        ["lunghezza_minima"] = Numero("Scarta segmenti più corti di questi metri (default 0.10)."),
    });
    public override string[] Obbligatori => new[] { "categoria", "layer" };

    private (List<(XYZ a, XYZ b)> tratti, Level livello) Analizza(UIApplication app, JsonObject input)
    {
        var (d, livello, filtro) = Dwg.Prepara(app, input);
        var curve = d.Curve.Where(c => filtro(c.Layer)).Select(c => c.Curva);
        return (AnalisiCad.TrattiLineari(curve, Aiuti.DaMetri(Json.Numero(input, "lunghezza_minima") ?? 0.10)), livello);
    }

    public override string? Anteprima(UIApplication app, JsonObject input)
    {
        var (tratti, livello) = Analizza(app, input);
        return $"Tratti trovati: {tratti.Count} (totale {Dwg.M(tratti.Sum(t => t.a.DistanceTo(t.b)))} m) sul livello '{livello.Name}'.";
    }

    public override string Riepilogo(JsonObject input) =>
        $"Creare {Json.Testo(input, "categoria")} '{Json.Testo(input, "tipo") ?? "predefinito"}' dalle linee dei layer {string.Join(", ", Json.ListaTesti(input, "layer"))}.";

    private static T Tipo<T>(Document doc, string? nome) where T : Element =>
        nome != null
            ? Aiuti.PerNome<T>(doc, nome) ?? throw new InvalidOperationException($"'{nome}' non trovato.")
            : new FilteredElementCollector(doc).OfClass(typeof(T)).Cast<T>().FirstOrDefault()
              ?? throw new InvalidOperationException($"Nel progetto non ci sono tipi {typeof(T).Name}: carica un modello impiantistico o il tipo necessario.");

    public override string Esegui(UIApplication app, JsonObject input)
    {
        var doc = app.ActiveUIDocument.Document;
        var (tratti, livello) = Analizza(app, input);
        if (tratti.Count == 0) return "Nessuna linea sui layer indicati.";
        var cat = Json.TestoObbligatorio(input, "categoria");
        var nomeTipo = Json.Testo(input, "tipo");
        var nomeSistema = Json.Testo(input, "sistema");
        double? Mm(string chiave) => Json.Numero(input, chiave) is { } v ? Aiuti.DaMetri(v / 1000) : null;
        var diametro = Mm("diametro");
        var larghezza = Mm("larghezza");
        var altezza = Mm("altezza");
        var quota = Aiuti.DaMetri(Json.Numero(input, "quota") ?? (cat == "travi" ? 0 : 2.70));
        var z = livello.Elevation + (cat == "travi" ? 0 : quota);

        return Transazioni.Esegui(doc, cat + " da DWG", () =>
        {
            var creati = new List<Element>();
            var errori = new List<string>();
            FamilySymbol? trave = null;
            if (cat == "travi")
            {
                trave = nomeTipo != null
                    ? Dwg.Simboli(doc, nomeTipo).FirstOrDefault(s => s.Category?.BuiltInCategory == BuiltInCategory.OST_StructuralFraming)
                    : new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_StructuralFraming).WhereElementIsElementType().Cast<FamilySymbol>().FirstOrDefault();
                if (trave == null) throw new InvalidOperationException("Nessuna famiglia di travi (telaio strutturale) caricata con quel nome.");
                if (!trave.IsActive) { trave.Activate(); doc.Regenerate(); }
            }

            foreach (var (a0, b0) in tratti)
            {
                var a = new XYZ(a0.X, a0.Y, z);
                var b = new XYZ(b0.X, b0.Y, z);
                try
                {
                    Element el;
                    switch (cat)
                    {
                        case "travi":
                            el = doc.Create.NewFamilyInstance(Line.CreateBound(a, b), trave!, livello, StructuralType.Beam);
                            if (Math.Abs(quota) > 1e-9)
                            {
                                el.get_Parameter(BuiltInParameter.STRUCTURAL_BEAM_END0_ELEVATION)?.Set(quota);
                                el.get_Parameter(BuiltInParameter.STRUCTURAL_BEAM_END1_ELEVATION)?.Set(quota);
                            }
                            break;
                        case "tubazioni":
                            el = Pipe.Create(doc, Tipo<PipingSystemType>(doc, nomeSistema).Id, Tipo<PipeType>(doc, nomeTipo).Id, livello.Id, a, b);
                            if (diametro is { } dp) el.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM)?.Set(dp);
                            break;
                        case "condotti":
                            var tipoC = Tipo<DuctType>(doc, nomeTipo);
                            el = Duct.Create(doc, Tipo<MechanicalSystemType>(doc, nomeSistema).Id, tipoC.Id, livello.Id, a, b);
                            if (tipoC.Shape == ConnectorProfileType.Round)
                            {
                                if (diametro is { } dc) el.get_Parameter(BuiltInParameter.RBS_CURVE_DIAMETER_PARAM)?.Set(dc);
                            }
                            else
                            {
                                if (larghezza is { } lc) el.get_Parameter(BuiltInParameter.RBS_CURVE_WIDTH_PARAM)?.Set(lc);
                                if (altezza is { } hc) el.get_Parameter(BuiltInParameter.RBS_CURVE_HEIGHT_PARAM)?.Set(hc);
                            }
                            break;
                        case "passerelle":
                            el = CableTray.Create(doc, Tipo<CableTrayType>(doc, nomeTipo).Id, a, b, livello.Id);
                            if (larghezza is { } lp) el.get_Parameter(BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM)?.Set(lp);
                            if (altezza is { } hp) el.get_Parameter(BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM)?.Set(hp);
                            break;
                        case "tubi_protettivi":
                            el = Conduit.Create(doc, Tipo<ConduitType>(doc, nomeTipo).Id, a, b, livello.Id);
                            if (diametro is { } dt) el.get_Parameter(BuiltInParameter.RBS_CONDUIT_DIAMETER_PARAM)?.Set(dt);
                            break;
                        default:
                            throw new InvalidOperationException($"Categoria '{cat}' non gestita.");
                    }
                    creati.Add(el);
                }
                catch (Exception ex) { errori.Add(ex.Message); }
            }

            var msg = $"Creati {creati.Count} elementi '{cat}' sul livello '{livello.Name}'.";
            if (cat != "travi" && Json.Testo(input, "raccordi") != "false")
            {
                doc.Regenerate();
                var (fatti, falliti) = Raccorda(doc, creati.OfType<MEPCurve>().ToList());
                msg += $" Raccordi inseriti: {fatti}" + (falliti > 0 ? $", non riusciti: {falliti} (controlla le preferenze di instradamento del tipo)." : ".");
            }
            if (errori.Count > 0) msg += $" {errori.Count} tratti non creati (es. {errori[0]}).";
            return msg;
        });
    }

    /// <summary>Raccordi dove 2, 3 o 4 estremità libere coincidono. Ogni raccordo è provato a parte.</summary>
    private static (int fatti, int falliti) Raccorda(Document doc, List<MEPCurve> elementi)
    {
        var connettori = elementi.SelectMany(e => e.ConnectorManager.Connectors.Cast<Connector>())
            .Where(c => c.ConnectorType == ConnectorType.End && !c.IsConnected).ToList();
        var tol = Aiuti.DaMetri(0.01);
        var gruppi = new List<List<Connector>>();
        foreach (var c in connettori)
        {
            var g = gruppi.FirstOrDefault(x => x[0].Origin.DistanceTo(c.Origin) < tol);
            if (g != null) g.Add(c); else gruppi.Add(new List<Connector> { c });
        }

        int fatti = 0, falliti = 0;
        foreach (var g in gruppi.Where(x => x.Count >= 2))
        {
            using var st = new SubTransaction(doc);
            st.Start();
            try
            {
                XYZ Dir(Connector c) => c.CoordinateSystem.BasisZ;
                switch (g.Count)
                {
                    case 2:
                        if (Dir(g[0]).IsAlmostEqualTo(-Dir(g[1]))) g[0].ConnectTo(g[1]);
                        else doc.Create.NewElbowFitting(g[0], g[1]);
                        break;
                    case 3:
                    {
                        // I due allineati sono il condotto principale, il terzo la diramazione
                        int p1 = -1, p2 = -1;
                        for (int i = 0; i < 3 && p1 < 0; i++)
                            for (int j = i + 1; j < 3; j++)
                                if (Dir(g[i]).IsAlmostEqualTo(-Dir(g[j]), 0.02)) { p1 = i; p2 = j; break; }
                        if (p1 < 0) throw new InvalidOperationException("incrocio a T non allineato");
                        doc.Create.NewTeeFitting(g[p1], g[p2], g[3 - p1 - p2]);
                        break;
                    }
                    case 4:
                    {
                        var opposto = 0;
                        for (int k = 1; k < 4; k++) if (Dir(g[0]).IsAlmostEqualTo(-Dir(g[k]), 0.02)) opposto = k;
                        if (opposto == 0) throw new InvalidOperationException("croce non allineata");
                        var altri = Enumerable.Range(1, 3).Where(k => k != opposto).ToList();
                        doc.Create.NewCrossFitting(g[0], g[opposto], g[altri[0]], g[altri[1]]);
                        break;
                    }
                    default:
                        throw new InvalidOperationException("troppe estremità nello stesso punto");
                }
                st.Commit();
                fatti++;
            }
            catch
            {
                if (st.HasStarted() && !st.HasEnded()) st.RollBack();
                falliti++;
            }
        }
        return (fatti, falliti);
    }
}

// ============================================================================

public class CreaLocali : Strumento
{
    public override string Nome => "crea_locali";
    public override string Descrizione =>
        "Crea un locale in ogni area chiusa da muri di un livello che non ne ha ancora uno (come 'Posiziona locali automaticamente').";
    public override bool Modifica => true;
    public override Dictionary<string, object> Proprieta => new()
    {
        ["livello"] = Testo("Livello (default: livello della vista attiva)."),
    };

    public override string Riepilogo(JsonObject input) =>
        $"Creare i locali nelle aree chiuse del livello '{Json.Testo(input, "livello") ?? "della vista attiva"}'.";

    public override string Esegui(UIApplication app, JsonObject input)
    {
        var doc = app.ActiveUIDocument.Document;
        var livello = Geometria.Livello(doc, Json.Testo(input, "livello"));
        return Transazioni.Esegui(doc, "locali", () =>
        {
            var ids = doc.Create.NewRooms2(livello);
            return $"Creati {ids.Count} locali sul livello '{livello.Name}'. Puoi rinominarli e numerarli con imposta_parametri.";
        });
    }
}
