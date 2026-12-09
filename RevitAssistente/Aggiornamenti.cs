using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text.Json.Nodes;

namespace RevitAssistente;

/// <summary>
/// Aggiornamento automatico.
/// All'avvio di Revit controlla su GitHub se c'è una versione più recente e la scarica in una
/// cartella di appoggio. Mentre Revit è aperto le DLL del plugin sono bloccate, quindi la sostituzione
/// avviene alla chiusura di Revit: un piccolo script PowerShell aspetta che Revit sia chiuso e copia
/// i file nuovi. Al successivo avvio è attiva la nuova versione.
/// </summary>
public static class Aggiornamenti
{
    private const string Repository = "caffelatte2025/tabellone-punteggi";
    private const string PrefissoTag = "assistente-v";
    private const string NomePacchetto = "AssistenteIA-Revit2026.zip";

    private static readonly HttpClient Http = CreaClient();

    public static Version VersioneCorrente => Normalizza(typeof(Aggiornamenti).Assembly.GetName().Version ?? new Version(0, 0, 0));

    /// <summary>Confronta sempre su tre numeri (1.0.12), ignorando il quarto.</summary>
    private static Version Normalizza(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    private static string CartellaAppoggio => Path.Combine(IA.Configurazione.Cartella, "aggiornamento");
    private static string CartellaNuova => Path.Combine(CartellaAppoggio, "nuovo");

    /// <summary>Cartella dove è installato il plugin (…\Addins\2026\RevitAssistente).</summary>
    private static string CartellaPlugin => Path.GetDirectoryName(typeof(Aggiornamenti).Assembly.Location)!;

    private static HttpClient CreaClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("RevitAssistente-Aggiornamenti");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    /// <summary>
    /// Controlla e scarica l'eventuale aggiornamento. Restituisce un messaggio per l'utente, o null se non c'è nulla da dire.
    /// </summary>
    public static async Task<string?> ControllaAsync()
    {
        var json = await Http.GetStringAsync($"https://api.github.com/repos/{Repository}/releases?per_page=30");
        var rilasci = JsonNode.Parse(json) as JsonArray ?? new JsonArray();

        JsonObject? migliore = null;
        Version? versioneMigliore = null;
        foreach (var r in rilasci.OfType<JsonObject>())
        {
            var tag = r["tag_name"]?.ToString() ?? "";
            if (r["draft"]?.GetValue<bool>() == true || !tag.StartsWith(PrefissoTag)) continue;
            if (!Version.TryParse(tag[PrefissoTag.Length..], out var letta)) continue;
            var v = Normalizza(letta);
            if (versioneMigliore == null || v > versioneMigliore) { versioneMigliore = v; migliore = r; }
        }
        if (migliore == null || versioneMigliore == null || versioneMigliore <= VersioneCorrente) return null;

        // Già scaricata in una sessione precedente?
        var fileVersione = Path.Combine(CartellaAppoggio, "versione.txt");
        if (File.Exists(fileVersione) && File.ReadAllText(fileVersione).Trim() == versioneMigliore.ToString()
            && File.Exists(Path.Combine(CartellaNuova, "RevitAssistente", "RevitAssistente.dll")))
            return $"La versione {versioneMigliore} è pronta: sarà attiva al prossimo avvio di Revit.";

        var asset = (migliore["assets"] as JsonArray)?.OfType<JsonObject>()
            .FirstOrDefault(a => a["name"]?.ToString() == NomePacchetto);
        var url = asset?["browser_download_url"]?.ToString();
        if (url == null) return null;

        if (Directory.Exists(CartellaAppoggio)) Directory.Delete(CartellaAppoggio, true);
        Directory.CreateDirectory(CartellaAppoggio);
        var zip = Path.Combine(CartellaAppoggio, NomePacchetto);
        await using (var flusso = await Http.GetStreamAsync(url))
        await using (var file = File.Create(zip))
            await flusso.CopyToAsync(file);

        ZipFile.ExtractToDirectory(zip, CartellaNuova);
        if (!File.Exists(Path.Combine(CartellaNuova, "RevitAssistente", "RevitAssistente.dll")))
            throw new InvalidOperationException("Il pacchetto scaricato non contiene il plugin.");
        File.WriteAllText(fileVersione, versioneMigliore.ToString());

        var note = migliore["body"]?.ToString();
        return $"Scaricata la nuova versione {versioneMigliore} (ora hai la {VersioneCorrente}). " +
               "Sarà attiva al prossimo avvio di Revit." +
               (string.IsNullOrWhiteSpace(note) ? "" : "\n\nNovità:\n" + note.Trim());
    }

    /// <summary>
    /// Alla chiusura di Revit: se c'è un aggiornamento pronto, avvia lo script che lo installa
    /// appena tutti i Revit sono chiusi.
    /// </summary>
    public static void InstallaAllaChiusura()
    {
        var nuovoPlugin = Path.Combine(CartellaNuova, "RevitAssistente");
        if (!File.Exists(Path.Combine(nuovoPlugin, "RevitAssistente.dll"))) return;

        var cartellaAddins = Path.GetDirectoryName(CartellaPlugin)!;
        var script = Path.Combine(CartellaAppoggio, "installa.ps1");
        string Q(string s) => "'" + s.Replace("'", "''") + "'";

        File.WriteAllText(script, $$"""
            $ErrorActionPreference = 'Stop'
            $log = {{Q(Path.Combine(CartellaAppoggio, "installazione.log"))}}
            try {
                # Aspetta che tutti i Revit siano chiusi (le DLL del plugin sono bloccate finché Revit è aperto)
                while (Get-Process -Name Revit -ErrorAction SilentlyContinue) { Start-Sleep -Seconds 2 }
                Start-Sleep -Seconds 1
                $dest = {{Q(CartellaPlugin)}}
                # Prima copia accanto, poi sostituisce: se la copia fallisce, la versione installata resta intatta
                $tmp = $dest + '_nuovo'
                if (Test-Path $tmp) { Remove-Item -Recurse -Force $tmp }
                Copy-Item -Recurse -Force {{Q(nuovoPlugin)}} $tmp
                if (Test-Path $dest) { Remove-Item -Recurse -Force $dest }
                Rename-Item $tmp (Split-Path $dest -Leaf)
                Copy-Item -Force {{Q(Path.Combine(CartellaNuova, "RevitAssistente.addin"))}} {{Q(cartellaAddins)}}
                Remove-Item -Recurse -Force {{Q(CartellaNuova)}}
                "$(Get-Date) aggiornamento installato" | Out-File -Append $log
            } catch {
                "$(Get-Date) ERRORE: $_" | Out-File -Append $log
            }
            """);

        Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{script}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
        });
    }
}
