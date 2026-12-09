namespace RevitAssistente.IA;

/// <summary>Salva gli errori in %AppData%\RevitAssistente\errori.log, utile per capire cosa non va.</summary>
public static class RegistroErrori
{
    public static string Percorso => Path.Combine(Configurazione.Cartella, "errori.log");

    public static string Scrivi(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(Configurazione.Cartella);
            File.AppendAllText(Percorso, $"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n{ex}\n\n");
        }
        catch { /* il log non deve mai bloccare il plugin */ }
        return Percorso;
    }
}
