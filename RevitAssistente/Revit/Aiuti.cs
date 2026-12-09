using System.Text;
using System.Text.Json.Nodes;
using Autodesk.Revit.DB;

namespace RevitAssistente.Revit;

/// <summary>Funzioni di supporto comuni a tutti gli strumenti.</summary>
public static class Aiuti
{
    // ---------- Unità: l'IA ragiona in metri, Revit internamente in piedi ----------

    public static double DaMetri(double metri) => UnitUtils.ConvertToInternalUnits(metri, UnitTypeId.Meters);
    public static double InMetri(double piedi) => UnitUtils.ConvertFromInternalUnits(piedi, UnitTypeId.Meters);
    public static double InMetriQuadri(double v) => UnitUtils.ConvertFromInternalUnits(v, UnitTypeId.SquareMeters);
    public static double InMetriCubi(double v) => UnitUtils.ConvertFromInternalUnits(v, UnitTypeId.CubicMeters);

    // ---------- Categorie ----------

    /// <summary>
    /// Accetta sia il nome interno (OST_Walls, Walls) sia il nome localizzato mostrato
    /// da Revit (Muri, Porte, Finestre...).
    /// </summary>
    public static Category? Categoria(Document doc, string nome)
    {
        var interno = nome.StartsWith("OST_", StringComparison.OrdinalIgnoreCase) ? nome : "OST_" + nome;
        if (!int.TryParse(nome, out _) && Enum.TryParse<BuiltInCategory>(interno, true, out var bic))
        {
            var c = Category.GetCategory(doc, bic);
            if (c != null) return c;
        }
        foreach (Category c in doc.Settings.Categories)
        {
            if (string.Equals(c.Name, nome, StringComparison.OrdinalIgnoreCase)) return c;
        }
        return null;
    }

    public static Category CategoriaObbligatoria(Document doc, string nome) =>
        Categoria(doc, nome) ?? throw new InvalidOperationException(
            $"Categoria '{nome}' non trovata. Usa il nome mostrato in Revit (es. Muri, Porte) o quello interno (es. OST_Walls).");

    // ---------- Parametri ----------

    /// <summary>Cerca il parametro sull'istanza e, se non c'è, sul tipo.</summary>
    public static Parameter? Parametro(Element e, string nome)
    {
        var p = e.LookupParameter(nome);
        if (p != null) return p;
        var tipo = e.Document.GetElement(e.GetTypeId());
        return tipo?.LookupParameter(nome);
    }

    public static string ValoreTesto(Parameter? p)
    {
        if (p == null || !p.HasValue) return "";
        return p.StorageType switch
        {
            StorageType.String => p.AsString() ?? "",
            StorageType.ElementId => p.AsValueString() ?? p.Element.Document.GetElement(p.AsElementId())?.Name ?? "",
            _ => p.AsValueString() ?? ""
        };
    }

    /// <summary>
    /// Imposta un parametro partendo da un testo. Per i numeri usa le unità del progetto
    /// (es. "2,10 m" o "210" se il progetto è in cm), grazie a SetValueString.
    /// </summary>
    public static void ImpostaValore(Parameter p, string valore)
    {
        if (p.IsReadOnly) throw new InvalidOperationException($"Il parametro '{p.Definition.Name}' è di sola lettura.");
        var doc = p.Element.Document;
        bool ok;
        switch (p.StorageType)
        {
            case StorageType.String:
                ok = p.Set(valore);
                break;
            case StorageType.Integer:
                if (p.Definition.GetDataType() == SpecTypeId.Boolean.YesNo)
                {
                    var v = valore.Trim().ToLowerInvariant();
                    ok = p.Set(v is "sì" or "si" or "yes" or "1" or "true" or "vero" ? 1 : 0);
                }
                else
                {
                    ok = int.TryParse(valore, out var i) ? p.Set(i) : p.SetValueString(valore);
                }
                break;
            case StorageType.Double:
                ok = p.SetValueString(valore);
                break;
            case StorageType.ElementId:
                // Riferimento per nome (es. un materiale o un livello)
                var trovato = new FilteredElementCollector(doc)
                    .WhereElementIsNotElementType()
                    .FirstOrDefault(x => string.Equals(x.Name, valore, StringComparison.OrdinalIgnoreCase))
                    ?? new FilteredElementCollector(doc).WhereElementIsElementType()
                    .FirstOrDefault(x => string.Equals(x.Name, valore, StringComparison.OrdinalIgnoreCase));
                if (trovato == null) throw new InvalidOperationException($"Elemento '{valore}' non trovato per il parametro '{p.Definition.Name}'.");
                ok = p.Set(trovato.Id);
                break;
            default:
                ok = false;
                break;
        }
        if (!ok) throw new InvalidOperationException($"Valore '{valore}' non valido per '{p.Definition.Name}'.");
    }

    // ---------- Descrizione elementi ----------

    public static string NomeTipo(Element e)
    {
        if (e.Document.GetElement(e.GetTypeId()) is ElementType t)
            return string.IsNullOrEmpty(t.FamilyName) ? t.Name : $"{t.FamilyName}: {t.Name}";
        return e.Name;
    }

    public static string NomeLivello(Element e)
    {
        if (e.LevelId != ElementId.InvalidElementId)
            return e.Document.GetElement(e.LevelId)?.Name ?? "";
        var p = e.get_Parameter(BuiltInParameter.FAMILY_LEVEL_PARAM)
                ?? e.get_Parameter(BuiltInParameter.WALL_BASE_CONSTRAINT)
                ?? e.get_Parameter(BuiltInParameter.SCHEDULE_LEVEL_PARAM);
        return p != null ? ValoreTesto(p) : "";
    }

    public static string Descrivi(Element e) =>
        $"{e.Id.Value} | {e.Category?.Name} | {NomeTipo(e)} | livello: {NomeLivello(e)}";

    // ---------- Selezione elementi ----------

    /// <summary>
    /// Selezione comune a più strumenti. Campi riconosciuti nell'input:
    /// ids, categoria, livello, tipo, parametro + operatore + valore, solo_vista_attiva.
    /// </summary>
    public static List<Element> Seleziona(Document doc, View? vistaAttiva, JsonObject input)
    {
        IEnumerable<Element> elementi;

        var ids = Json.ListaNumeri(input, "ids");
        if (ids.Count > 0)
        {
            elementi = ids.Select(i => doc.GetElement(new ElementId(i))).Where(e => e != null)!;
        }
        else
        {
            var nomeCat = Json.Testo(input, "categoria");
            if (string.IsNullOrWhiteSpace(nomeCat))
                throw new InvalidOperationException("Indica 'ids' oppure 'categoria'.");
            var cat = CategoriaObbligatoria(doc, nomeCat);

            var coll = Json.Bool(input, "solo_vista_attiva") && vistaAttiva != null
                ? new FilteredElementCollector(doc, vistaAttiva.Id)
                : new FilteredElementCollector(doc);
            elementi = coll.OfCategoryId(cat.Id).WhereElementIsNotElementType().ToElements();
        }

        var livello = Json.Testo(input, "livello");
        if (!string.IsNullOrWhiteSpace(livello))
            elementi = elementi.Where(e => string.Equals(NomeLivello(e), livello, StringComparison.OrdinalIgnoreCase));

        var tipo = Json.Testo(input, "tipo");
        if (!string.IsNullOrWhiteSpace(tipo))
            elementi = elementi.Where(e => NomeTipo(e).Contains(tipo, StringComparison.OrdinalIgnoreCase));

        var nomePar = Json.Testo(input, "parametro");
        if (!string.IsNullOrWhiteSpace(nomePar))
        {
            var op = (Json.Testo(input, "operatore") ?? "uguale").ToLowerInvariant();
            var val = Json.Testo(input, "valore") ?? "";
            elementi = elementi.Where(e =>
            {
                var p = Parametro(e, nomePar);
                var v = ValoreTesto(p);
                return op switch
                {
                    "uguale" => string.Equals(v, val, StringComparison.OrdinalIgnoreCase),
                    "diverso" => !string.Equals(v, val, StringComparison.OrdinalIgnoreCase),
                    "contiene" => v.Contains(val, StringComparison.OrdinalIgnoreCase),
                    "vuoto" => p != null && string.IsNullOrWhiteSpace(v),
                    "non_vuoto" => !string.IsNullOrWhiteSpace(v),
                    "assente" => p == null,
                    _ => throw new InvalidOperationException($"Operatore '{op}' non riconosciuto.")
                };
            });
        }

        return elementi.ToList();
    }

    public static string ElencoBreve(IList<Element> elementi, int max = 150)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Trovati {elementi.Count} elementi.");
        foreach (var e in elementi.Take(max)) sb.AppendLine(Descrivi(e));
        if (elementi.Count > max) sb.AppendLine($"... altri {elementi.Count - max} non mostrati.");
        return sb.ToString();
    }

    public static T? PerNome<T>(Document doc, string? nome) where T : Element
    {
        if (string.IsNullOrWhiteSpace(nome)) return null;
        return new FilteredElementCollector(doc).OfClass(typeof(T)).Cast<T>()
            .FirstOrDefault(x => string.Equals(x.Name, nome, StringComparison.OrdinalIgnoreCase))
            ?? new FilteredElementCollector(doc).OfClass(typeof(T)).Cast<T>()
            .FirstOrDefault(x => x.Name.Contains(nome, StringComparison.OrdinalIgnoreCase));
    }
}
