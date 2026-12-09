using Autodesk.Revit.DB;

namespace RevitAssistente.Revit;

/// <summary>Tratto di muro riconosciuto: linea d'asse (quota 0) e spessore, in unità interne.</summary>
public sealed class TrattoMuro
{
    public XYZ A;
    public XYZ B;
    public double Spessore;
    public TrattoMuro(XYZ a, XYZ b, double s) { A = a; B = b; Spessore = s; }
    public XYZ Dir => (B - A).Normalize();
    public double Lunghezza => A.DistanceTo(B);
}

/// <summary>Contorno chiuso (con eventuali fori) ricavato dal DWG.</summary>
public sealed class Contorno
{
    public required CurveLoop Esterno { get; init; }
    public List<CurveLoop> Fori { get; } = new();
    public double Area { get; init; }
    public List<XYZ> Poligono { get; init; } = new();
}

/// <summary>Algoritmi di riconoscimento sulla geometria del DWG (tutto in piedi, quota 0).</summary>
public static class AnalisiCad
{
    private static readonly double SinParallele = Math.Sin(Math.PI / 180); // 1 grado
    private static readonly double Cm = Aiuti.DaMetri(0.01);

    private sealed class Seg
    {
        public XYZ A = XYZ.Zero, D = XYZ.Zero, N = XYZ.Zero;
        public double L;
        public List<(double a, double b)> Coperto = new();
    }

    private static double Cross(XYZ u, XYZ v) => u.X * v.Y - u.Y * v.X;

    // ======================= MURI DA DOPPIA LINEA =======================

    /// <summary>
    /// Riconosce i muri disegnati con due linee parallele: abbina le linee più vicine con distanza
    /// compresa tra spessore minimo e massimo, ricava la linea d'asse, unisce i tratti allineati
    /// (anche attraverso le aperture fino a chiudiAperture) e prolunga le estremità negli incroci.
    /// </summary>
    public static List<TrattoMuro> MuriDaDoppiaLinea(IEnumerable<Line> linee, double sMin, double sMax, double chiudiAperture)
    {
        var segs = new List<Seg>();
        foreach (var l in linee)
        {
            var a = l.GetEndPoint(0);
            var b = l.GetEndPoint(1);
            var len = a.DistanceTo(b);
            if (len < 2 * Cm) continue;
            var d = (b - a) / len;
            segs.Add(new Seg { A = a, D = d, N = new XYZ(-d.Y, d.X, 0), L = len });
        }

        var minSovrapp = Aiuti.DaMetri(0.15);
        var candidati = new List<(Seg s1, Seg s2, double dist, double off)>();
        for (int i = 0; i < segs.Count; i++)
        {
            var si = segs[i];
            for (int j = i + 1; j < segs.Count; j++)
            {
                var sj = segs[j];
                if (Math.Abs(Cross(si.D, sj.D)) > SinParallele) continue;
                var off = (sj.A - si.A).DotProduct(si.N);
                var dist = Math.Abs(off);
                if (dist < sMin || dist > sMax) continue;
                var t0 = (sj.A - si.A).DotProduct(si.D);
                var t1 = (sj.A + sj.D * sj.L - si.A).DotProduct(si.D);
                var a = Math.Max(0, Math.Min(t0, t1));
                var b = Math.Min(si.L, Math.Max(t0, t1));
                if (b - a < minSovrapp) continue;
                candidati.Add((si, sj, dist, off));
            }
        }

        var tratti = new List<TrattoMuro>();
        foreach (var (s1, s2, dist, off) in candidati.OrderBy(c => c.dist))
        {
            var t0 = (s2.A - s1.A).DotProduct(s1.D);
            var t1 = (s2.A + s2.D * s2.L - s1.A).DotProduct(s1.D);
            var liberi = new List<(double a, double b)> { (Math.Max(0, Math.Min(t0, t1)), Math.Min(s1.L, Math.Max(t0, t1))) };

            // Togli le parti già usate su s1 e su s2 (riportate sull'asse di s1)
            liberi = Sottrai(liberi, s1.Coperto);
            var copertoS2 = s2.Coperto.Select(c =>
            {
                var u = (s2.A + s2.D * c.a - s1.A).DotProduct(s1.D);
                var v = (s2.A + s2.D * c.b - s1.A).DotProduct(s1.D);
                return (Math.Min(u, v), Math.Max(u, v));
            }).ToList();
            liberi = Sottrai(liberi, copertoS2);

            foreach (var (a, b) in liberi)
            {
                if (b - a < minSovrapp) continue;
                var pa = s1.A + s1.D * a + s1.N * (off / 2);
                var pb = s1.A + s1.D * b + s1.N * (off / 2);
                tratti.Add(new TrattoMuro(pa, pb, dist));
                s1.Coperto.Add((a, b));
                var u = (s1.A + s1.D * a - s2.A).DotProduct(s2.D);
                var v = (s1.A + s1.D * b - s2.A).DotProduct(s2.D);
                s2.Coperto.Add((Math.Min(u, v), Math.Max(u, v)));
            }
        }

        // Spessori arrotondati al mezzo centimetro (le linee dei DWG non sono mai perfette)
        foreach (var t in tratti) t.Spessore = Math.Round(t.Spessore / (Cm / 2)) * (Cm / 2);

        tratti = UnisciAllineati(tratti, Math.Max(2 * Cm, chiudiAperture), Cm);
        ProlungaNegliIncroci(tratti);
        return tratti.Where(t => t.Lunghezza > Aiuti.DaMetri(0.1)).ToList();
    }

    private static List<(double a, double b)> Sottrai(List<(double a, double b)> da, List<(double a, double b)> togli)
    {
        var res = da;
        foreach (var (ta, tb) in togli)
        {
            var nuovo = new List<(double a, double b)>();
            foreach (var (a, b) in res)
            {
                if (tb <= a || ta >= b) { nuovo.Add((a, b)); continue; }
                if (ta > a) nuovo.Add((a, ta));
                if (tb < b) nuovo.Add((tb, b));
            }
            res = nuovo;
        }
        return res;
    }

    /// <summary>
    /// Unisce i tratti sulla stessa retta, con lo stesso spessore (±1 cm), separati da un vuoto ≤ maxVuoto.
    /// </summary>
    public static List<TrattoMuro> UnisciAllineati(List<TrattoMuro> tratti, double maxVuoto, double tolSpessore)
    {
        var restano = tratti.ToList();
        var risultato = new List<TrattoMuro>();
        while (restano.Count > 0)
        {
            var base_ = restano[0];
            var d = base_.Dir;
            var n = new XYZ(-d.Y, d.X, 0);
            var gruppo = restano.Where(t =>
                Math.Abs(Cross(t.Dir, d)) < SinParallele &&
                Math.Abs((t.A - base_.A).DotProduct(n)) < 2 * Cm &&
                Math.Abs((t.B - base_.A).DotProduct(n)) < 2 * Cm &&
                Math.Abs(t.Spessore - base_.Spessore) <= tolSpessore).ToList();
            foreach (var t in gruppo) restano.Remove(t);

            var intervalli = gruppo.Select(t =>
            {
                var u = (t.A - base_.A).DotProduct(d);
                var v = (t.B - base_.A).DotProduct(d);
                return (a: Math.Min(u, v), b: Math.Max(u, v), s: t.Spessore);
            }).OrderBy(x => x.a).ToList();

            var cur = intervalli[0];
            void Chiudi() => risultato.Add(new TrattoMuro(base_.A + d * cur.a, base_.A + d * cur.b, cur.s));
            foreach (var x in intervalli.Skip(1))
            {
                if (x.a - cur.b <= maxVuoto) cur = (cur.a, Math.Max(cur.b, x.b), Math.Max(cur.s, x.s));
                else { Chiudi(); cur = x; }
            }
            Chiudi();
        }
        return risultato;
    }

    /// <summary>
    /// Agli angoli e ai "T" la linea d'asse ricavata dalle due facce si ferma sulla faccia dell'altro muro:
    /// la prolunghiamo fino all'asse dell'altro muro, così Revit unisce i muri correttamente.
    /// </summary>
    private static void ProlungaNegliIncroci(List<TrattoMuro> tratti)
    {
        foreach (var t in tratti)
        {
            for (int estremo = 0; estremo < 2; estremo++)
            {
                var e = estremo == 0 ? t.A : t.B;
                var fuori = estremo == 0 ? -t.Dir : t.Dir;
                XYZ? migliore = null;
                double distMigliore = double.MaxValue;
                foreach (var q in tratti)
                {
                    if (ReferenceEquals(q, t)) continue;
                    var qd = q.Dir;
                    var den = Cross(fuori, qd);
                    if (Math.Abs(den) < Math.Sin(Math.PI / 9)) continue; // meno di 20°: non è un incrocio
                    // e + fuori*s = q.A + qd*u
                    var w = q.A - e;
                    var s = Cross(w, qd) / den;
                    var u = Cross(w, fuori) / den;
                    var margine = t.Spessore / 2 + 3 * Cm;
                    if (s < -Cm || s > q.Spessore / 2 + 3 * Cm) continue;
                    if (u < -margine || u > q.Lunghezza + margine) continue;
                    if (Math.Abs(s) < distMigliore) { distMigliore = Math.Abs(s); migliore = e + fuori * s; }
                }
                if (migliore == null || distMigliore < 1e-6) continue;
                if (estremo == 0) t.A = migliore; else t.B = migliore;
            }
        }
    }

    /// <summary>Spessori ricorrenti tra linee parallele: (spessore, lunghezza totale), per leggi_dwg.</summary>
    public static List<(double spessore, double lunghezza)> SpessoriRicorrenti(IEnumerable<Line> linee, double sMin, double sMax)
    {
        var lista = linee.Take(3000).ToList();
        return MuriDaDoppiaLinea(lista, sMin, sMax, 0)
            .GroupBy(t => Math.Round(t.Spessore / Cm))
            .Select(g => (g.Key * Cm, g.Sum(t => t.Lunghezza)))
            .OrderByDescending(x => x.Item2).ToList();
    }

    // ======================= CONTORNI CHIUSI =======================

    /// <summary>
    /// Ricava i contorni chiusi da polilinee chiuse, cerchi e linee/archi concatenati.
    /// I contorni contenuti in un altro diventano fori (pavimenti con cavedi, tetti con lucernari...).
    /// </summary>
    public static List<Contorno> Contorni(IEnumerable<Curve> curve, IEnumerable<List<XYZ>> polilineeChiuse, double areaMin, bool conFori = true)
    {
        var anelli = new List<CurveLoop>();
        foreach (var pts in polilineeChiuse)
        {
            var loop = DaPunti(pts);
            if (loop != null) anelli.Add(loop);
        }
        anelli.AddRange(Concatena(curve.ToList()));

        var dati = anelli.Select(l => (loop: l, poli: Poligono(l))).Select(x => (x.loop, x.poli, area: Math.Abs(AreaPoligono(x.poli))))
            .Where(x => x.area > 1e-6).OrderByDescending(x => x.area).ToList();

        // Elimina i doppioni (stesso contorno disegnato due volte, es. polilinea + linee)
        var unici = new List<(CurveLoop loop, List<XYZ> poli, double area)>();
        foreach (var x in dati)
        {
            if (unici.Any(u => Math.Abs(u.area - x.area) < x.area * 0.001 &&
                               Baricentro(u.poli).DistanceTo(Baricentro(x.poli)) < Cm)) continue;
            unici.Add(x);
        }

        // Profondità di annidamento: pari = contorno esterno, dispari = foro
        var profondita = new int[unici.Count];
        var genitore = new int[unici.Count];
        for (int i = 0; i < unici.Count; i++)
        {
            genitore[i] = -1;
            var prova = unici[i].poli[0];
            for (int j = 0; j < i; j++) // i contenitori hanno area maggiore, quindi stanno prima
            {
                if (!DentroPoligono(prova, unici[j].poli) || !DentroPoligono(Baricentro(unici[i].poli), unici[j].poli)) continue;
                profondita[i]++;
                genitore[i] = j; // l'ultimo trovato è il più piccolo che lo contiene
            }
        }

        var risultato = new Dictionary<int, Contorno>();
        for (int i = 0; i < unici.Count; i++)
        {
            if (conFori && profondita[i] % 2 == 1) continue;
            if (unici[i].area < areaMin) continue;
            risultato[i] = new Contorno { Esterno = unici[i].loop, Area = unici[i].area, Poligono = unici[i].poli };
        }
        if (conFori)
        {
            for (int i = 0; i < unici.Count; i++)
            {
                if (profondita[i] % 2 == 0 || genitore[i] < 0) continue;
                if (risultato.TryGetValue(genitore[i], out var esterno)) esterno.Fori.Add(unici[i].loop);
            }
        }
        return risultato.Values.ToList();
    }

    private static CurveLoop? DaPunti(List<XYZ> pts)
    {
        var p = new List<XYZ>();
        foreach (var x in pts) if (p.Count == 0 || p[^1].DistanceTo(x) > Cm / 5) p.Add(x);
        if (p.Count > 2 && p[0].DistanceTo(p[^1]) <= Cm / 5) p.RemoveAt(p.Count - 1);
        if (p.Count < 3) return null;
        try
        {
            var loop = new CurveLoop();
            for (int i = 0; i < p.Count; i++) loop.Append(Line.CreateBound(p[i], p[(i + 1) % p.Count]));
            return loop;
        }
        catch { return null; }
    }

    /// <summary>Concatena linee e archi che si toccano (tolleranza 1 cm) in anelli chiusi.</summary>
    private static List<CurveLoop> Concatena(List<Curve> curve)
    {
        var nodi = new List<XYZ>();
        int Nodo(XYZ p)
        {
            for (int i = 0; i < nodi.Count; i++) if (nodi[i].DistanceTo(p) < Cm) return i;
            nodi.Add(p);
            return nodi.Count - 1;
        }
        var archi = curve.Select(c => (c, n0: Nodo(c.GetEndPoint(0)), n1: Nodo(c.GetEndPoint(1)))).Where(x => x.n0 != x.n1).ToList();
        var perNodo = new Dictionary<int, List<int>>();
        for (int i = 0; i < archi.Count; i++)
        {
            foreach (var n in new[] { archi[i].n0, archi[i].n1 })
            {
                if (!perNodo.TryGetValue(n, out var l)) perNodo[n] = l = new List<int>();
                l.Add(i);
            }
        }

        var usati = new bool[archi.Count];
        var anelli = new List<CurveLoop>();
        for (int i = 0; i < archi.Count; i++)
        {
            if (usati[i]) continue;
            var percorso = new List<(int arco, bool dritto)> { (i, true) };
            var visti = new HashSet<int> { i };
            int partenza = archi[i].n0, corrente = archi[i].n1;
            bool chiuso = false;
            while (percorso.Count < 5000)
            {
                if (corrente == partenza) { chiuso = true; break; }
                var prossimo = perNodo[corrente].FirstOrDefault(k => !usati[k] && !visti.Contains(k), -1);
                if (prossimo < 0) break;
                visti.Add(prossimo);
                var dritto = archi[prossimo].n0 == corrente;
                percorso.Add((prossimo, dritto));
                corrente = dritto ? archi[prossimo].n1 : archi[prossimo].n0;
            }
            if (!chiuso || percorso.Count < 2) continue;
            try
            {
                var loop = new CurveLoop();
                foreach (var (k, dritto) in percorso)
                {
                    var (c, n0, n1) = archi[k];
                    var p0 = nodi[dritto ? n0 : n1];
                    var p1 = nodi[dritto ? n1 : n0];
                    loop.Append(c is Arc ? Arc.Create(p0, p1, c.Evaluate(0.5, true)) : Line.CreateBound(p0, p1));
                }
                anelli.Add(loop);
                foreach (var (k, _) in percorso) usati[k] = true;
            }
            catch { /* anello non valido: lo saltiamo */ }
        }
        return anelli;
    }

    public static List<XYZ> Poligono(CurveLoop loop)
    {
        var pts = new List<XYZ>();
        foreach (var c in loop)
        {
            var t = c.Tessellate();
            for (int i = 0; i < t.Count - 1; i++) pts.Add(t[i]);
        }
        return pts;
    }

    public static double AreaPoligono(List<XYZ> p)
    {
        double a = 0;
        for (int i = 0; i < p.Count; i++)
        {
            var q = p[(i + 1) % p.Count];
            a += p[i].X * q.Y - q.X * p[i].Y;
        }
        return a / 2;
    }

    public static XYZ Baricentro(List<XYZ> p) =>
        new(p.Average(x => x.X), p.Average(x => x.Y), 0);

    public static bool DentroPoligono(XYZ pt, List<XYZ> poli)
    {
        bool dentro = false;
        for (int i = 0, j = poli.Count - 1; i < poli.Count; j = i++)
        {
            if ((poli[i].Y > pt.Y) != (poli[j].Y > pt.Y) &&
                pt.X < (poli[j].X - poli[i].X) * (pt.Y - poli[i].Y) / (poli[j].Y - poli[i].Y) + poli[i].X)
                dentro = !dentro;
        }
        return dentro;
    }

    /// <summary>Contorno spostato verso l'esterno (es. sporto di gronda).</summary>
    public static CurveLoop Allarga(CurveLoop loop, double distanza)
    {
        if (Math.Abs(distanza) < 1e-9) return loop;
        var areaPrima = Math.Abs(AreaPoligono(Poligono(loop)));
        var a = CurveLoop.CreateViaOffset(loop, distanza, XYZ.BasisZ);
        if (Math.Abs(AreaPoligono(Poligono(a))) > areaPrima) return a;
        return CurveLoop.CreateViaOffset(loop, -distanza, XYZ.BasisZ);
    }

    /// <summary>Sposta un contorno alla quota indicata.</summary>
    public static CurveLoop AQuota(CurveLoop loop, double z) =>
        CurveLoop.CreateViaTransform(loop, Transform.CreateTranslation(new XYZ(0, 0, z)));

    /// <summary>Lati del contorno: direzione e lunghezza (per pilastri e tetti).</summary>
    public static (XYZ dir, double lungh) LatoPiuLungo(CurveLoop loop)
    {
        var lato = loop.Where(c => c is Line).OrderByDescending(c => c.Length).FirstOrDefault();
        if (lato == null) return (XYZ.BasisX, 0);
        return ((lato.GetEndPoint(1) - lato.GetEndPoint(0)).Normalize(), lato.Length);
    }

    // ======================= TRATTI LINEARI (impianti, travi) =======================

    /// <summary>
    /// Segmenti dritti dai layer (archi e curve approssimati). I segmenti allineati vengono uniti solo
    /// dove si toccano senza diramazioni, così negli incroci restano estremi su cui mettere i raccordi.
    /// </summary>
    public static List<(XYZ a, XYZ b)> TrattiLineari(IEnumerable<Curve> curve, double lunghezzaMin)
    {
        var segs = new List<(XYZ a, XYZ b)>();
        foreach (var c in curve)
        {
            var pts = c is Line ? new List<XYZ> { c.GetEndPoint(0), c.GetEndPoint(1) } : c.Tessellate().ToList();
            for (int i = 0; i < pts.Count - 1; i++)
                if (pts[i].DistanceTo(pts[i + 1]) > Cm / 5) segs.Add((pts[i], pts[i + 1]));
        }

        var nodi = new List<XYZ>();
        int Nodo(XYZ p)
        {
            for (int i = 0; i < nodi.Count; i++) if (nodi[i].DistanceTo(p) < Cm) return i;
            nodi.Add(p);
            return nodi.Count - 1;
        }
        var estremi = segs.Select(s => (n0: Nodo(s.a), n1: Nodo(s.b))).ToList();
        var perNodo = new Dictionary<int, List<int>>();
        for (int i = 0; i < segs.Count; i++)
            foreach (var n in new[] { estremi[i].n0, estremi[i].n1 })
            {
                if (!perNodo.TryGetValue(n, out var l)) perNodo[n] = l = new List<int>();
                l.Add(i);
            }

        XYZ Dir(int i) => (segs[i].b - segs[i].a).Normalize();
        var usati = new bool[segs.Count];
        var risultato = new List<(XYZ a, XYZ b)>();
        for (int i = 0; i < segs.Count; i++)
        {
            if (usati[i]) continue;
            usati[i] = true;
            int[] fine = { estremi[i].n0, estremi[i].n1 };
            for (int lato = 0; lato < 2; lato++)
            {
                while (true)
                {
                    var n = fine[lato];
                    var inc = perNodo[n];
                    if (inc.Count != 2) break;
                    var k = inc[0] == i || usati[inc[0]] ? inc[1] : inc[0];
                    if (usati[k] || Math.Abs(Cross(Dir(i), Dir(k))) > SinParallele) break;
                    usati[k] = true;
                    fine[lato] = estremi[k].n0 == n ? estremi[k].n1 : estremi[k].n0;
                }
            }
            var a = nodi[fine[0]];
            var b = nodi[fine[1]];
            if (a.DistanceTo(b) >= lunghezzaMin) risultato.Add((a, b));
        }
        return risultato;
    }
}
