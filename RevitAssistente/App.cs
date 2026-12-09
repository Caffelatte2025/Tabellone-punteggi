using Autodesk.Revit.UI;
using RevitAssistente.Revit;
using RevitAssistente.UI;

namespace RevitAssistente;

/// <summary>
/// Punto d'ingresso dell'add-in: crea il pulsante nel Ribbon, registra il pannello
/// agganciabile della chat e l'ExternalEvent con cui l'IA esegue le operazioni sul modello.
/// </summary>
public class App : IExternalApplication
{
    public static readonly DockablePaneId IdPannello = new(new Guid("b1e6d2c4-3f7a-4c59-8e21-6a9d0f4b7c13"));

    public static EsecutoreRevit Esecutore { get; private set; } = null!;
    public static PannelloAssistente Pannello { get; private set; } = null!;

    public Result OnStartup(UIControlledApplication app)
    {
        // L'ExternalEvent va creato in un contesto API valido: OnStartup lo è.
        Esecutore = new EsecutoreRevit();

        Pannello = new PannelloAssistente(Esecutore);
        app.RegisterDockablePane(IdPannello, "Assistente IA", Pannello);

        const string scheda = "Assistente IA";
        try { app.CreateRibbonTab(scheda); } catch { /* scheda già esistente */ }
        var pannelloRibbon = app.CreateRibbonPanel(scheda, "Assistente");

        var dati = new PushButtonData(
            "ApriAssistente",
            "Assistente\nIA",
            typeof(App).Assembly.Location,
            typeof(Comandi.ApriAssistenteCommand).FullName)
        {
            ToolTip = "Apre la chat dell'assistente IA per modellazione, abachi, tavole, parametri e computo."
        };
        pannelloRibbon.AddItem(dati);

        ControllaAggiornamenti();
        return Result.Succeeded;
    }

    public Result OnShutdown(UIControlledApplication app)
    {
        try { Aggiornamenti.InstallaAllaChiusura(); }
        catch (Exception ex) { IA.RegistroErrori.Scrivi(ex); }
        return Result.Succeeded;
    }

    /// <summary>In background, senza rallentare l'avvio di Revit. Gli errori di rete vengono solo registrati.</summary>
    private static void ControllaAggiornamenti()
    {
        bool attivi;
        try { attivi = IA.Configurazione.Carica().AggiornamentiAutomatici; }
        catch { attivi = true; }
        if (!attivi) return;

        Task.Run(async () =>
        {
            try
            {
                var messaggio = await Aggiornamenti.ControllaAsync();
                if (messaggio != null) Pannello.Avviso(messaggio);
            }
            catch (Exception ex)
            {
                IA.RegistroErrori.Scrivi(new InvalidOperationException("Controllo aggiornamenti non riuscito", ex));
            }
        });
    }
}
