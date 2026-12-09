using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevitAssistente.Revit;

/// <summary>Informazioni sulla situazione attuale in Revit, da allegare ai messaggi.</summary>
public static class ContestoRevit
{
    /// <summary>Vista attiva e selezione corrente, in poche righe per l'IA.</summary>
    public static string Descrivi(UIApplication app)
    {
        var uidoc = app.ActiveUIDocument;
        if (uidoc == null) return "[Contesto Revit] Nessun progetto aperto.";
        var doc = uidoc.Document;
        var sb = new StringBuilder("[Contesto Revit] ");
        sb.Append($"Progetto: {doc.Title}. Vista attiva: {doc.ActiveView?.Name} ({doc.ActiveView?.ViewType}).");

        var ids = uidoc.Selection.GetElementIds();
        if (ids.Count == 0)
        {
            sb.Append(" Nessun elemento selezionato.");
        }
        else
        {
            sb.AppendLine($" Elementi selezionati: {ids.Count}.");
            foreach (var id in ids.Take(40))
                if (doc.GetElement(id) is { } e) sb.AppendLine("- " + Aiuti.Descrivi(e));
            if (ids.Count > 40) sb.AppendLine($"- ... altri {ids.Count - 40}");
        }
        return sb.ToString();
    }

    /// <summary>Esporta in PNG la parte visibile della vista attiva, così come la vede l'utente.</summary>
    public static (byte[] png, string nomeVista) EsportaVistaAttiva(UIApplication app, int pixel = 1600)
    {
        var doc = app.ActiveUIDocument?.Document ?? throw new InvalidOperationException("Nessun progetto aperto.");
        var vista = doc.ActiveView;
        if (vista == null || !vista.CanBePrinted)
            throw new InvalidOperationException("La vista attiva non si può esportare come immagine (prova da una pianta, sezione, 3D o tavola).");

        var cartella = Path.Combine(Path.GetTempPath(), "RevitAssistente_viste");
        Directory.CreateDirectory(cartella);
        foreach (var vecchio in Directory.GetFiles(cartella)) { try { File.Delete(vecchio); } catch { } }

        var opzioni = new ImageExportOptions
        {
            ExportRange = ExportRange.VisibleRegionOfCurrentView,
            FilePath = Path.Combine(cartella, "vista"),
            ZoomType = ZoomFitType.FitToPage,
            FitDirection = FitDirectionType.Horizontal,
            PixelSize = pixel,
            ImageResolution = ImageResolution.DPI_150,
            HLRandWFViewsFileType = ImageFileType.PNG,
            ShadowViewsFileType = ImageFileType.PNG,
        };
        doc.ExportImage(opzioni);

        // Revit aggiunge al nome del file il nome della vista: prendiamo il PNG appena creato
        var file = new DirectoryInfo(cartella).GetFiles("*.png").OrderByDescending(f => f.LastWriteTime).FirstOrDefault()
                   ?? throw new InvalidOperationException("Revit non ha prodotto l'immagine della vista.");
        return (File.ReadAllBytes(file.FullName), vista.Name);
    }
}
