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

    /// <summary>Release fissa, aggiornata a ogni compilazione: i suoi file hanno sempre lo stesso indirizzo.</summary>
    private const string TagUltima = "assistente-ultima";
    private static string UrlUltima(string file) => $"https://github.com/{Repository}/releases/download/{TagUltima}/{file}";

    /// <summary>Registro dei controlli, per capire cosa è successo se l'aggiornamento non arriva.</summary>
    public static string FileRegistro => Path.Combine(IA.Configurazione.Cartella, "aggiornamenti.log");

    public static void Registra(string riga)
    {
        try
        {
            Directory.CreateDirectory(IA.Configurazione.Cartella);
            File.AppendAllText(FileRegistro, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  [{VersioneCorrente}]  {riga}{Environment.NewLine}");
        }
        catch { /* il registro non deve mai bloccare il plugin */ }
    }

    /// <summary>Esito di un controllo: messaggio per l'utente e se va mostrato anche quando nessuno l'ha chiesto.</summary>
    public sealed record Esito(string Messaggio, bool Importante);

    /// <summary>Ultima versione pubblicata: prima dalla release fissa, se non risponde dall'elenco delle release.</summary>
    private static async Task<(Version versione, string urlZip, string? note)> UltimaVersione()
    {
        try
        {
            var testo = (await Http.GetStringAsync(UrlUltima("versione.txt"))).Trim().TrimStart('\uFEFF');
            if (!Version.TryParse(testo, out var v)) throw new InvalidOperationException($"versione non valida: '{testo}'");
            string? note = null;
            try { note = (await Http.GetStringAsync(UrlUltima("note.txt"))).Trim().TrimStart('\uFEFF'); } catch { }
            return (Normalizza(v), UrlUltima(NomePacchetto), note);
        }
        catch (Exception ex)
        {
            Registra($"release fissa non raggiungibile ({ex.Message}), provo l'elenco delle release");
        }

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
        if (migliore == null || versioneMigliore == null) throw new InvalidOperationException("nessuna versione pubblicata trovata");
        var url = (migliore["assets"] as JsonArray)?.OfType<JsonObject>()
            .FirstOrDefault(a => a["name"]?.ToString() == NomePacchetto)?["browser_download_url"]?.ToString()
            ?? throw new InvalidOperationException("pacchetto non trovato nella release");
        return (versioneMigliore, url, migliore["body"]?.ToString());
    }

    private static string FileVersione => Path.Combine(CartellaAppoggio, "versione.txt");
    private static string InstallatoreManuale => Path.Combine(CartellaNuova, "installa.bat");

    /// <summary>Controlla e, se serve, scarica l'aggiornamento. Non lancia eccezioni: gli errori diventano un esito.</summary>
    public static async Task<Esito> ControllaAsync()
    {
        try
        {
            var (ultima, url, note) = await UltimaVersione();
            Registra($"controllo: ultima pubblicata {ultima}");
            if (ultima <= VersioneCorrente)
                return new Esito($"Hai l'ultima versione ({VersioneCorrente}).", false);

            // Già scaricata in una sessione precedente: l'installazione alla chiusura di Revit non è avvenuta
            if (File.Exists(FileVersione) && File.ReadAllText(FileVersione).Trim() == ultima.ToString()
                && File.Exists(Path.Combine(CartellaNuova, "RevitAssistente", "RevitAssistente.dll")))
            {
                Registra("aggiornamento già scaricato ma non ancora installato");
                return new Esito(
                    $"La versione {ultima} è già scaricata ma non si è installata alla chiusura di Revit.\n" +
                    $"Chiudi Revit e fai doppio clic su:\n{InstallatoreManuale}\n" +
                    $"(se succede ancora, mandami il file {FileRegistro})", true);
            }

            if (Directory.Exists(CartellaAppoggio)) Directory.Delete(CartellaAppoggio, true);
            Directory.CreateDirectory(CartellaAppoggio);
            var zip = Path.Combine(CartellaAppoggio, NomePacchetto);
            await using (var flusso = await Http.GetStreamAsync(url))
            await using (var file = File.Create(zip))
                await flusso.CopyToAsync(file);

            ZipFile.ExtractToDirectory(zip, CartellaNuova);
            if (!File.Exists(Path.Combine(CartellaNuova, "RevitAssistente", "RevitAssistente.dll")))
                throw new InvalidOperationException("il pacchetto scaricato non contiene il plugin");
            File.WriteAllText(FileVersione, ultima.ToString());
            Registra($"scaricata la versione {ultima}");

            return new Esito($"Scaricata la nuova versione {ultima} (ora hai la {VersioneCorrente}). " +
                             "Chiudi e riapri Revit per attivarla." +
                             (string.IsNullOrWhiteSpace(note) ? "" : "\n\nNovità:\n" + note.Trim()), true);
        }
        catch (Exception ex)
        {
            Registra($"ERRORE nel controllo: {ex.GetType().Name}: {ex.Message}");
            return new Esito($"Controllo aggiornamenti non riuscito: {ex.Message}\n" +
                             "Di solito è la rete (firewall, proxy, antivirus). Riprova col pulsante ⟳ Aggiornamenti.", true);
        }
    }

    /// <summary>
    /// Alla chiusura di Revit: se c'è un aggiornamento pronto, avvia lo script che lo installa
    /// appena tutti i Revit sono chiusi.
    /// </summary>
    public static void InstallaAllaChiusura()
    {
        var nuovoPlugin = Path.Combine(CartellaNuova, "RevitAssistente");
        if (!File.Exists(Path.Combine(nuovoPlugin, "RevitAssistente.dll"))) return;
        Registra("chiusura di Revit: avvio l'installazione dell'aggiornamento");

        var cartellaAddins = Path.GetDirectoryName(CartellaPlugin)!;
        var script = Path.Combine(CartellaAppoggio, "installa.ps1");
        string Q(string s) => "'" + s.Replace("'", "''") + "'";

        File.WriteAllText(script, $$"""
            $ErrorActionPreference = 'Stop'
            $log = {{Q(FileRegistro)}}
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
                "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')  aggiornamento installato" | Out-File -Append -Encoding utf8 $log
            } catch {
                "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')  ERRORE nell'installazione: $_" | Out-File -Append -Encoding utf8 $log
            }
            """);

        var processo = Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{script}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        Registra(processo != null ? "script di installazione avviato" : "ERRORE: lo script di installazione non è partito");
    }
}
