using Autodesk.Revit.DB;

namespace RevitAssistente.Revit;

/// <summary>Curva del DWG, appiattita a quota 0, con il layer di origine.</summary>
public sealed record CurvaCad(Curve Curva, string Layer);

/// <summary>Polilinea chiusa del DWG (vertici a quota 0).</summary>
public sealed record PolilineaCad(List<XYZ> Punti, string Layer);

/// <summary>Blocco (riferimento) del DWG: porta, finestra, arredo, sanitario, simbolo impiantistico...</summary>
public sealed class BloccoCad
{
    public string Layer = "0";
    public string Nome = "";
    public XYZ Origine = XYZ.Zero;
    /// <summary>Direzione dell'asse X del blocco, orizzontale e normalizzata.</summary>
    public XYZ AsseX = XYZ.BasisX;
    public bool Specchiato;
    /// <summary>Punti campione della geometria del blocco, a quota 0 (per misure ed estensioni).</summary>
    public List<XYZ> Punti = new();

    public double Rotazione => Math.Atan2(AsseX.Y, AsseX.X);

    /// <summary>Estensione dei punti lungo una direzione orizzontale: (min, max).</summary>
    public (double min, double max) Estensione(XYZ dir)
    {
        if (Punti.Count == 0) return (0, 0);
        double a = double.MaxValue, b = double.MinValue;
        foreach (var p in Punti) { var t = p.DotProduct(dir); a = Math.Min(a, t); b = Math.Max(b, t); }
        return (a, b);
    }

    public XYZ Centro
    {
        get
        {
            if (Punti.Count == 0) return Origine;
            var asseY = new XYZ(-AsseX.Y, AsseX.X, 0);
            var (x0, x1) = Estensione(AsseX);
            var (y0, y1) = Estensione(asseY);
            return AsseX * ((x0 + x1) / 2) + asseY * ((y0 + y1) / 2);
        }
    }

    /// <summary>Dimensioni lungo gli assi del blocco (larghezza lungo X, profondità lungo Y).</summary>
    public (double larghezza, double profondita) Dimensioni
    {
        get
        {
            var (x0, x1) = Estensione(AsseX);
            var (y0, y1) = Estensione(new XYZ(-AsseX.Y, AsseX.X, 0));
            return (x1 - x0, y1 - y0);
        }
    }
}

/// <summary>Contenuto di un DWG collegato o importato, letto dalla geometria di Revit.</summary>
public sealed class DisegnoCad
{
    public required ImportInstance Istanza { get; init; }
    public required string Nome { get; init; }
    /// <summary>Linee e archi (le polilinee sono già scomposte in linee).</summary>
    public List<CurvaCad> Curve { get; } = new();
    public List<PolilineaCad> PolilineeChiuse { get; } = new();
    public List<BloccoCad> Blocchi { get; } = new();

    public IEnumerable<string> Layer =>
        Curve.Select(c => c.Layer).Concat(PolilineeChiuse.Select(p => p.Layer)).Concat(Blocchi.Select(b => b.Layer))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(l => l, StringComparer.OrdinalIgnoreCase);
}

public static class LettoreCad
{
    /// <summary>Oltre questa dimensione un blocco è considerato un contenitore (es. un xref) e non un simbolo.</summary>
    private static readonly double MaxBlocco = Aiuti.DaMetri(15);
    private const int MaxPuntiBlocco = 400;

    /// <summary>DWG collegati o importati visibili nella vista indicata (o in tutto il progetto se null).</summary>
    public static List<ImportInstance> Importazioni(Document doc, View? vista)
    {
        var coll = vista != null && vista.ViewType != ViewType.ProjectBrowser
            ? new FilteredElementCollector(doc, vista.Id)
            : new FilteredElementCollector(doc);
        return coll.OfClass(typeof(ImportInstance)).Cast<ImportInstance>().ToList();
    }

    public static string NomeImportazione(Document doc, ImportInstance i) =>
        doc.GetElement(i.GetTypeId())?.Name ?? $"DWG {i.Id.Value}";

    /// <summary>Trova il DWG da usare: per nome (anche parziale) o id; se non indicato, l'unico presente nella vista attiva.</summary>
    public static ImportInstance Trova(Document doc, View? vista, string? cercato)
    {
        var tutti = Importazioni(doc, null);
        if (!string.IsNullOrWhiteSpace(cercato))
        {
            if (long.TryParse(cercato, out var id) && tutti.FirstOrDefault(i => i.Id.Value == id) is { } perId) return perId;
            return tutti.FirstOrDefault(i => NomeImportazione(doc, i).Equals(cercato, StringComparison.OrdinalIgnoreCase))
                ?? tutti.FirstOrDefault(i => NomeImportazione(doc, i).Contains(cercato, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"DWG '{cercato}' non trovato. Presenti: {Elenco(doc, tutti)}");
        }
        var inVista = Importazioni(doc, vista);
        if (inVista.Count == 1) return inVista[0];
        if (inVista.Count > 1) throw new InvalidOperationException($"Nella vista ci sono più DWG, indica quale: {Elenco(doc, inVista)}");
        if (tutti.Count == 1) return tutti[0];
        if (tutti.Count == 0) throw new InvalidOperationException("Nel progetto non c'è nessun DWG collegato o importato. Usa importa_dwg oppure Inserisci → Collega CAD.");
        throw new InvalidOperationException($"Indica quale DWG usare: {Elenco(doc, tutti)}");
    }

    private static string Elenco(Document doc, IEnumerable<ImportInstance> l) =>
        string.Join("; ", l.Select(i => $"'{NomeImportazione(doc, i)}' (id {i.Id.Value})"));

    /// <summary>Livello a cui si riferisce il DWG: quello della vista in cui è inserito, se è una pianta.</summary>
    public static Level? LivelloDi(Document doc, ImportInstance i) =>
        i.ViewSpecific ? (doc.GetElement(i.OwnerViewId) as View)?.GenLevel : null;

    public static DisegnoCad Leggi(Document doc, ImportInstance istanza)
    {
        var disegno = new DisegnoCad { Istanza = istanza, Nome = NomeImportazione(doc, istanza) };
        var opzioni = new Options { ComputeReferences = false, IncludeNonVisibleObjects = false };
        if (istanza.ViewSpecific && doc.GetElement(istanza.OwnerViewId) is View v) opzioni.View = v;
        var geom = istanza.get_Geometry(opzioni);
        if (geom == null) return disegno;

        var lettore = new Visitatore(doc, disegno);
        foreach (var g in geom)
        {
            if (g is GeometryInstance gi) lettore.Visita(gi.GetSymbolGeometry(), gi.Transform);
            else lettore.Oggetto(g, Transform.Identity);
        }
        return disegno;
    }

    /// <summary>Filtro dei layer: nomi esatti (senza distinzione di maiuscole) o con * come jolly.</summary>
    public static Func<string, bool> FiltroLayer(IReadOnlyCollection<string> layer)
    {
        if (layer.Count == 0) throw new InvalidOperationException("Indica almeno un layer del DWG (usa leggi_dwg per vederli).");
        var regole = layer.Select(l => new System.Text.RegularExpressions.Regex(
            "^" + System.Text.RegularExpressions.Regex.Escape(l.Trim()).Replace("\\*", ".*").Replace("\\?", ".") + "$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase)).ToList();
        return nome => regole.Any(r => r.IsMatch(nome));
    }

    public static XYZ Piatto(XYZ p) => new(p.X, p.Y, 0);

    private sealed class Visitatore
    {
        private readonly Document _doc;
        private readonly DisegnoCad _d;
        private readonly double _tol;
        private readonly Dictionary<ElementId, string> _nomiLayer = new();

        public Visitatore(Document doc, DisegnoCad d)
        {
            _doc = doc;
            _d = d;
            _tol = doc.Application.ShortCurveTolerance;
        }

        private string Layer(GeometryObject g)
        {
            var id = g.GraphicsStyleId;
            if (id == null || id == ElementId.InvalidElementId) return "0";
            if (_nomiLayer.TryGetValue(id, out var n)) return n;
            n = (_doc.GetElement(id) as GraphicsStyle)?.GraphicsStyleCategory?.Name ?? "0";
            _nomiLayer[id] = n;
            return n;
        }

        public void Visita(GeometryElement? ge, Transform t)
        {
            if (ge == null) return;
            foreach (var g in ge)
            {
                if (g is GeometryInstance gi) Istanza(gi, t.Multiply(gi.Transform));
                else Oggetto(g, t);
            }
        }

        private void Istanza(GeometryInstance gi, Transform t)
        {
            var simbolo = gi.GetSymbolGeometry();
            var punti = new List<XYZ>();
            var layerFigli = new List<string>();
            RaccogliPunti(simbolo, t, punti, layerFigli, 0);
            if (punti.Count == 0) return;

            var dx = punti.Max(p => p.X) - punti.Min(p => p.X);
            var dy = punti.Max(p => p.Y) - punti.Min(p => p.Y);
            if (Math.Max(dx, dy) > MaxBlocco)
            {
                // Contenitore (xref o blocco molto grande): leggiamo il contenuto come disegno normale
                Visita(simbolo, t);
                return;
            }

            var layer = Layer(gi);
            if (layer == "0")
                layer = layerFigli.Where(l => l != "0").GroupBy(l => l).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? "0";
            var asse = Piatto(t.BasisX);
            asse = asse.GetLength() > 1e-9 ? asse.Normalize() : XYZ.BasisX;

            var nome = "";
            try
            {
                var sid = gi.GetSymbolGeometryId().SymbolId;
                var el = sid != null && sid != ElementId.InvalidElementId ? _doc.GetElement(sid) : null;
                if (el != null && el.Name != _d.Nome) nome = el.Name;
            }
            catch { /* il nome del blocco non sempre è disponibile */ }

            if (punti.Count > MaxPuntiBlocco)
            {
                var passo = punti.Count / (double)MaxPuntiBlocco;
                punti = Enumerable.Range(0, MaxPuntiBlocco).Select(i => punti[(int)(i * passo)]).ToList();
            }
            _d.Blocchi.Add(new BloccoCad
            {
                Layer = layer,
                Nome = nome,
                Origine = Piatto(t.Origin),
                AsseX = asse,
                Specchiato = t.HasReflection,
                Punti = punti,
            });
        }

        private void RaccogliPunti(GeometryElement? ge, Transform t, List<XYZ> punti, List<string> layer, int profondita)
        {
            if (ge == null || profondita > 6) return;
            foreach (var g in ge)
            {
                switch (g)
                {
                    case GeometryInstance gi:
                        RaccogliPunti(gi.GetSymbolGeometry(), t.Multiply(gi.Transform), punti, layer, profondita + 1);
                        break;
                    case Curve c:
                        layer.Add(Layer(c));
                        foreach (var p in c.Tessellate()) punti.Add(Piatto(t.OfPoint(p)));
                        break;
                    case PolyLine pl:
                        layer.Add(Layer(pl));
                        foreach (var p in pl.GetCoordinates()) punti.Add(Piatto(t.OfPoint(p)));
                        break;
                }
            }
        }

        public void Oggetto(GeometryObject g, Transform t)
        {
            var layer = Layer(g);
            switch (g)
            {
                case Line l:
                    AggiungiLinea(t.OfPoint(l.GetEndPoint(0)), t.OfPoint(l.GetEndPoint(1)), layer);
                    break;
                case Arc a:
                    AggiungiArco((Arc)a.CreateTransformed(t), layer);
                    break;
                case Curve c:
                    // Spline, ellissi...: approssimate con segmenti
                    var pts = c.CreateTransformed(t).Tessellate();
                    for (int i = 0; i < pts.Count - 1; i++) AggiungiLinea(pts[i], pts[i + 1], layer);
                    break;
                case PolyLine pl:
                    var coord = pl.GetTransformed(t).GetCoordinates().Select(Piatto).ToList();
                    for (int i = 0; i < coord.Count - 1; i++) AggiungiLinea(coord[i], coord[i + 1], layer);
                    if (coord.Count >= 4 && coord[0].DistanceTo(coord[^1]) < _tol)
                        _d.PolilineeChiuse.Add(new PolilineaCad(coord.Take(coord.Count - 1).ToList(), layer));
                    break;
            }
        }

        private void AggiungiLinea(XYZ a, XYZ b, string layer)
        {
            a = Piatto(a);
            b = Piatto(b);
            if (a.DistanceTo(b) < _tol) return;
            _d.Curve.Add(new CurvaCad(Line.CreateBound(a, b), layer));
        }

        private void AggiungiArco(Arc a, string layer)
        {
            if (Math.Abs(a.Normal.Z) < 0.999) // arco non orizzontale: lo approssimiamo
            {
                var pts = a.Tessellate();
                for (int i = 0; i < pts.Count - 1; i++) AggiungiLinea(pts[i], pts[i + 1], layer);
                return;
            }
            var c = Piatto(a.Center);
            if (!a.IsBound)
            {
                // Cerchio completo: lo spezziamo in due semicirconferenze
                _d.Curve.Add(new CurvaCad(Arc.Create(c, a.Radius, 0, Math.PI, XYZ.BasisX, XYZ.BasisY), layer));
                _d.Curve.Add(new CurvaCad(Arc.Create(c, a.Radius, Math.PI, 2 * Math.PI, XYZ.BasisX, XYZ.BasisY), layer));
                return;
            }
            var p0 = Piatto(a.GetEndPoint(0));
            var p1 = Piatto(a.GetEndPoint(1));
            var pm = Piatto(a.Evaluate(0.5, true));
            if (p0.DistanceTo(p1) < _tol) return;
            _d.Curve.Add(new CurvaCad(Arc.Create(p0, p1, pm), layer));
        }
    }
}
