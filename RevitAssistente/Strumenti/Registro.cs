namespace RevitAssistente.Strumenti;

/// <summary>Elenco degli strumenti a disposizione dell'IA. Per aggiungerne uno: crea la classe e mettila qui.</summary>
public static class Registro
{
    public static readonly IReadOnlyList<Strumento> Tutti = new List<Strumento>
    {
        // Lettura
        new InfoModello(),
        new CercaElementi(),
        new LeggiParametri(),
        new EvidenziaElementi(),

        // Informatizzazione
        new CreaParametroCondiviso(),
        new ImpostaParametri(),

        // Materiali
        new CreaMateriale(),
        new AssegnaMateriale(),

        // Abachi e filtri
        new CreaAbaco(),
        new CreaFiltroVista(),

        // Tavole
        new CreaTavola(),

        // Computo
        new EsportaComputo(),

        // Modellazione
        new CreaLivello(),
        new CreaMuri(),
        new CreaPavimento(),
        new InserisciFamiglia(),
        new CreaLocali(),

        // Modellazione da DWG
        new ImportaDwg(),
        new LeggiDwg(),
        new MuriDaDwg(),
        new FamiglieDaDwg(),
        new ContorniDaDwg(),
        new LineeDaDwg(),
    };

    public static Strumento? Trova(string nome) => Tutti.FirstOrDefault(s => s.Nome == nome);
}
