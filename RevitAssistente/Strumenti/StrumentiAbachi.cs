using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitAssistente.Revit;

namespace RevitAssistente.Strumenti;

public class CreaAbaco : Strumento
{
    public override string Nome => "crea_abaco";
    public override string Descrizione =>
        "Crea un abaco (tabella) per una categoria con i campi indicati, filtri, ordinamento/raggruppamento e totali. " +
        "I nomi dei campi sono quelli mostrati da Revit (es. 'Famiglia e tipo', 'Livello', 'Larghezza', 'Area', 'Conteggio'). " +
        "Se un campo non esiste, la risposta elenca quelli disponibili.";
    public override bool Modifica => true;

    private static readonly object Filtro = new
    {
        type = "object",
        properties = new
        {
            campo = new { type = "string" },
            operatore = new
            {
                type = "string",
                @enum = new[] { "uguale", "diverso", "contiene", "non_contiene", "inizia_con", "maggiore", "maggiore_uguale", "minore", "minore_uguale", "ha_valore", "senza_valore" }
            },
            valore = new { type = "string", description = "Numeri nelle unità del progetto." }
        },
        required = new[] { "campo", "operatore" }
    };

    private static readonly object Ordinamento = new
    {
        type = "object",
        properties = new
        {
            campo = new { type = "string" },
            decrescente = new { type = "boolean" },
            intestazione = new { type = "boolean", description = "Mostra intestazione di gruppo." },
            subtotale = new { type = "boolean", description = "Mostra subtotale/piè di pagina del gruppo." }
        },
        required = new[] { "campo" }
    };

    public override Dictionary<string, object> Proprieta => new()
    {
        ["categoria"] = Testo("Categoria dell'abaco, es. 'Porte', 'Muri', 'Locali'."),
        ["nome"] = Testo("Nome dell'abaco."),
        ["campi"] = ListaTesti("Campi da mostrare, nell'ordine."),
        ["filtri"] = new { type = "array", items = Filtro, description = "Filtri (max 8, in AND)." },
        ["ordina_per"] = new { type = "array", items = Ordinamento, description = "Ordinamento/raggruppamento." },
        ["dettaglia_istanze"] = Booleano("true = una riga per elemento (default); false = righe raggruppate."),
        ["totali"] = ListaTesti("Campi numerici di cui calcolare il totale (es. 'Area', 'Volume', 'Conteggio')."),
        ["apri"] = Booleano("Apri l'abaco alla fine (default true)."),
    };
    public override string[] Obbligatori => new[] { "categoria", "nome", "campi" };

    public override string Riepilogo(JsonObject input) =>
        $"Creare l'abaco '{Json.Testo(input, "nome")}' ({Json.Testo(input, "categoria")}) con campi: {string.Join(", ", Json.ListaTesti(input, "campi"))}";

    public override string Esegui(UIApplication app, JsonObject input)
    {
        var uidoc = app.ActiveUIDocument;
        var doc = uidoc.Document;
        var cat = Aiuti.CategoriaObbligatoria(doc, Json.TestoObbligatorio(input, "categoria"));
        ViewSchedule? creato = null;

        var esito = Transazioni.Esegui(doc, $"abaco {Json.Testo(input, "nome")}", () =>
        {
            var abaco = ViewSchedule.CreateSchedule(doc, cat.Id);
            abaco.Name = NomeUnico(doc, Json.TestoObbligatorio(input, "nome"));
            var def = abaco.Definition;
            var disponibili = def.GetSchedulableFields();

            ScheduleField Aggiungi(string nome, bool nascosto)
            {
                for (int i = 0; i < def.GetFieldCount(); i++)
                {
                    var f = def.GetField(i);
                    if (string.Equals(f.GetName(), nome, StringComparison.OrdinalIgnoreCase)) return f;
                }
                var sf = disponibili.FirstOrDefault(s => string.Equals(s.GetName(doc), nome, StringComparison.OrdinalIgnoreCase))
                         ?? throw new InvalidOperationException(
                             $"Campo '{nome}' non disponibile per {cat.Name}. Campi disponibili: " +
                             string.Join(", ", disponibili.Select(s => s.GetName(doc)).Distinct().OrderBy(s => s).Take(120)));
                var campo = def.AddField(sf);
                campo.IsHidden = nascosto;
                return campo;
            }

            foreach (var c in Json.ListaTesti(input, "campi")) Aggiungi(c, false);

            foreach (var f in Json.ListaOggetti(input, "filtri"))
            {
                var campo = Aggiungi(f["campo"]!.ToString(), true);
                def.AddFilter(CreaFiltro(doc, campo, f["operatore"]!.ToString(), f["valore"]?.ToString()));
            }

            foreach (var o in Json.ListaOggetti(input, "ordina_per"))
            {
                var campo = Aggiungi(o["campo"]!.ToString(), false);
                var sg = new ScheduleSortGroupField(campo.FieldId,
                    o["decrescente"]?.ToString() == "true" ? ScheduleSortOrder.Descending : ScheduleSortOrder.Ascending)
                {
                    ShowHeader = o["intestazione"]?.ToString() == "true",
                    ShowFooter = o["subtotale"]?.ToString() == "true",
                };
                def.AddSortGroupField(sg);
            }

            def.IsItemized = Json.Testo(input, "dettaglia_istanze") != "false";

            var totali = Json.ListaTesti(input, "totali");
            foreach (var t in totali)
            {
                var campo = Aggiungi(t, false);
                if (campo.CanTotal()) campo.DisplayType = ScheduleFieldDisplayType.Totals;
            }
            if (totali.Count > 0) def.ShowGrandTotal = true;

            creato = abaco;
            return $"Abaco '{abaco.Name}' creato con {def.GetFieldCount()} campi.";
        });

        if (creato != null && Json.Testo(input, "apri") != "false") uidoc.RequestViewChange(creato);
        return esito;
    }

    private static string NomeUnico(Document doc, string nome)
    {
        var esistenti = new FilteredElementCollector(doc).OfClass(typeof(ViewSchedule)).Select(v => v.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!esistenti.Contains(nome)) return nome;
        for (int i = 2; ; i++) if (!esistenti.Contains($"{nome} ({i})")) return $"{nome} ({i})";
    }

    private static ScheduleFilter CreaFiltro(Document doc, ScheduleField campo, string operatore, string? valore)
    {
        var tipo = operatore switch
        {
            "uguale" => ScheduleFilterType.Equal,
            "diverso" => ScheduleFilterType.NotEqual,
            "contiene" => ScheduleFilterType.Contains,
            "non_contiene" => ScheduleFilterType.NotContains,
            "inizia_con" => ScheduleFilterType.BeginsWith,
            "maggiore" => ScheduleFilterType.GreaterThan,
            "maggiore_uguale" => ScheduleFilterType.GreaterThanOrEqual,
            "minore" => ScheduleFilterType.LessThan,
            "minore_uguale" => ScheduleFilterType.LessThanOrEqual,
            "ha_valore" => ScheduleFilterType.HasValue,
            "senza_valore" => ScheduleFilterType.HasNoValue,
            _ => throw new InvalidOperationException($"Operatore '{operatore}' non riconosciuto.")
        };
        if (tipo is ScheduleFilterType.HasValue or ScheduleFilterType.HasNoValue)
            return new ScheduleFilter(campo.FieldId, tipo);

        valore ??= "";
        var spec = campo.GetSpecTypeId();
        if (UnitUtils.IsMeasurableSpec(spec)
            && double.TryParse(valore.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
        {
            var unita = doc.GetUnits().GetFormatOptions(spec).GetUnitTypeId();
            return new ScheduleFilter(campo.FieldId, tipo, UnitUtils.ConvertToInternalUnits(d, unita));
        }
        if ((spec == SpecTypeId.Int.Integer || spec == SpecTypeId.Boolean.YesNo) && int.TryParse(valore, out var i))
            return new ScheduleFilter(campo.FieldId, tipo, i);
        return new ScheduleFilter(campo.FieldId, tipo, valore);
    }
}

public class CreaFiltroVista : Strumento
{
    public override string Nome => "crea_filtro_vista";
    public override string Descrizione =>
        "Crea un filtro di vista basato su un parametro e lo applica a una vista con un colore (es. evidenziare in rosso " +
        "i muri con Codice_WBS vuoto, o colorare le porte per resistenza al fuoco).";
    public override bool Modifica => true;
    public override Dictionary<string, object> Proprieta => new()
    {
        ["nome"] = Testo("Nome del filtro."),
        ["categorie"] = ListaTesti("Categorie a cui si applica."),
        ["parametro"] = Testo("Nome del parametro."),
        ["operatore"] = Scelta("Regola.", "uguale", "diverso", "contiene", "inizia_con", "maggiore", "minore", "vuoto", "non_vuoto"),
        ["valore"] = Testo("Valore (numeri nelle unità del progetto)."),
        ["colore"] = Testo("Colore #RRGGBB per superfici e linee."),
        ["vista"] = Testo("Nome della vista (default: vista attiva)."),
    };
    public override string[] Obbligatori => new[] { "nome", "categorie", "parametro", "operatore" };

    public override string Riepilogo(JsonObject input) =>
        $"Creare il filtro '{Json.Testo(input, "nome")}' ({Json.Testo(input, "parametro")} {Json.Testo(input, "operatore")} {Json.Testo(input, "valore")}) " +
        $"e applicarlo alla vista {Json.Testo(input, "vista") ?? "attiva"}.";

    public override string Esegui(UIApplication app, JsonObject input)
    {
        var doc = app.ActiveUIDocument.Document;
        var nome = Json.TestoObbligatorio(input, "nome");
        var nomePar = Json.TestoObbligatorio(input, "parametro");
        var cats = Json.ListaTesti(input, "categorie").Select(c => Aiuti.CategoriaObbligatoria(doc, c).Id).ToList();

        var vista = Json.Testo(input, "vista") is { } nv
            ? Aiuti.PerNome<View>(doc, nv) ?? throw new InvalidOperationException($"Vista '{nv}' non trovata.")
            : doc.ActiveView;

        // Id del parametro: lo ricaviamo da un elemento d'esempio delle categorie
        Parameter? campione = null;
        foreach (var c in cats)
        {
            var e = new FilteredElementCollector(doc).OfCategoryId(c).WhereElementIsNotElementType().FirstElement();
            if (e != null && Aiuti.Parametro(e, nomePar) is { } p) { campione = p; break; }
        }
        if (campione == null) throw new InvalidOperationException($"Parametro '{nomePar}' non trovato sugli elementi di quelle categorie.");

        var regola = CreaRegola(doc, campione, Json.TestoObbligatorio(input, "operatore"), Json.Testo(input, "valore") ?? "");

        return Transazioni.Esegui(doc, $"filtro {nome}", () =>
        {
            var nomeFinale = nome;
            for (int i = 2; !ParameterFilterElement.IsNameUnique(doc, nomeFinale); i++) nomeFinale = $"{nome} ({i})";
            var filtro = ParameterFilterElement.Create(doc, nomeFinale, cats, new ElementParameterFilter(regola));

            if (vista.ViewTemplateId != ElementId.InvalidElementId)
                throw new InvalidOperationException($"La vista '{vista.Name}' ha un modello di vista: applica il filtro al modello o rimuovilo.");
            vista.AddFilter(filtro.Id);

            if (Json.Testo(input, "colore") is { } hex)
            {
                var col = Colori.DaHex(hex);
                var solido = new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>()
                    .FirstOrDefault(f => f.GetFillPattern().IsSolidFill);
                var ogs = new OverrideGraphicSettings();
                ogs.SetProjectionLineColor(col);
                ogs.SetCutLineColor(col);
                if (solido != null)
                {
                    ogs.SetSurfaceForegroundPatternId(solido.Id);
                    ogs.SetSurfaceForegroundPatternColor(col);
                    ogs.SetCutForegroundPatternId(solido.Id);
                    ogs.SetCutForegroundPatternColor(col);
                }
                vista.SetFilterOverrides(filtro.Id, ogs);
            }
            return $"Filtro '{nomeFinale}' creato e applicato alla vista '{vista.Name}'.";
        });
    }

    private static FilterRule CreaRegola(Document doc, Parameter p, string op, string valore)
    {
        var id = p.Id;
        switch (op)
        {
            case "vuoto": return ParameterFilterRuleFactory.CreateHasNoValueParameterRule(id);
            case "non_vuoto": return ParameterFilterRuleFactory.CreateHasValueParameterRule(id);
        }

        if (p.StorageType == StorageType.Double)
        {
            var spec = p.Definition.GetDataType();
            double.TryParse(valore.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d);
            var interno = UnitUtils.IsMeasurableSpec(spec)
                ? UnitUtils.ConvertToInternalUnits(d, doc.GetUnits().GetFormatOptions(spec).GetUnitTypeId())
                : d;
            const double eps = 1e-6;
            return op switch
            {
                "uguale" => ParameterFilterRuleFactory.CreateEqualsRule(id, interno, eps),
                "diverso" => ParameterFilterRuleFactory.CreateNotEqualsRule(id, interno, eps),
                "maggiore" => ParameterFilterRuleFactory.CreateGreaterRule(id, interno, eps),
                "minore" => ParameterFilterRuleFactory.CreateLessRule(id, interno, eps),
                _ => throw new InvalidOperationException($"Operatore '{op}' non valido per un parametro numerico.")
            };
        }
        if (p.StorageType == StorageType.Integer && int.TryParse(valore, out var n))
        {
            return op switch
            {
                "uguale" => ParameterFilterRuleFactory.CreateEqualsRule(id, n),
                "diverso" => ParameterFilterRuleFactory.CreateNotEqualsRule(id, n),
                "maggiore" => ParameterFilterRuleFactory.CreateGreaterRule(id, n),
                "minore" => ParameterFilterRuleFactory.CreateLessRule(id, n),
                _ => throw new InvalidOperationException($"Operatore '{op}' non valido per un parametro intero.")
            };
        }
        return op switch
        {
            "uguale" => ParameterFilterRuleFactory.CreateEqualsRule(id, valore),
            "diverso" => ParameterFilterRuleFactory.CreateNotEqualsRule(id, valore),
            "contiene" => ParameterFilterRuleFactory.CreateContainsRule(id, valore),
            "inizia_con" => ParameterFilterRuleFactory.CreateBeginsWithRule(id, valore),
            _ => throw new InvalidOperationException($"Operatore '{op}' non valido per un parametro di testo.")
        };
    }
}
