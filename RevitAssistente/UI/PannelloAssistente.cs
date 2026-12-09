using System.Windows;
using System.Windows.Controls;
using Image = System.Windows.Controls.Image;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Autodesk.Revit.UI;
using RevitAssistente.IA;
using RevitAssistente.Revit;
// Anche l'API di Revit ha una classe TextBox (per il Ribbon): qui serve quella di WPF.
using TextBox = System.Windows.Controls.TextBox;

namespace RevitAssistente.UI;

/// <summary>Pannello agganciabile con la chat. Costruito in codice per non dipendere da file XAML.</summary>
public class PannelloAssistente : UserControl, IDockablePaneProvider
{
    private readonly EsecutoreRevit _esecutore;
    private AgenteBase? _agente;
    private CancellationTokenSource? _annulla;

    private readonly StackPanel _messaggi = new() { Margin = new Thickness(6) };
    private readonly ScrollViewer _scorri;
    private readonly TextBox _input;
    private readonly Button _invia, _ferma;
    private readonly CheckBox _autoConferma;
    private readonly TextBlock _stato;
    private readonly List<Allegato> _allegati = new();
    private readonly WrapPanel _anteprime = new() { Margin = new Thickness(0, 0, 0, 4) };

    public PannelloAssistente(EsecutoreRevit esecutore)
    {
        _esecutore = esecutore;

        _scorri = new ScrollViewer { Content = _messaggi, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        _input = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 60,
            MaxHeight = 160,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            ToolTip = "Invio per inviare, Maiusc+Invio per andare a capo",
        };
        _input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers != ModifierKeys.Shift) { e.Handled = true; _ = Invia(); }
            else if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && Incolla()) e.Handled = true;
        };

        // Trascina qui immagini dal disco
        AllowDrop = true;
        _input.AllowDrop = true;
        DragEventHandler trascina = (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            {
                foreach (var f in files.Where(Immagini.EAllegabile)) AggiungiAllegato(() => Immagini.DaFile(f));
                foreach (var f in files.Where(Immagini.EDwg)) AggiungiDwg(f);
                e.Handled = true;
            }
        };
        Drop += trascina;
        _input.PreviewDragOver += (_, e) => { e.Effects = DragDropEffects.Copy; e.Handled = true; };
        _input.PreviewDrop += trascina;

        _invia = new Button { Content = "Invia", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 6, 0) };
        _invia.Click += (_, _) => _ = Invia();
        _ferma = new Button { Content = "Ferma", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 6, 0), IsEnabled = false };
        _ferma.Click += (_, _) => _annulla?.Cancel();
        var nuova = new Button { Content = "Nuova chat", Padding = new Thickness(12, 4, 12, 4) };
        // "Nuova chat" rilegge anche il config.json (es. dopo aver cambiato motore o chiave)
        nuova.Click += (_, _) => { _agente = null; _messaggi.Children.Clear(); Benvenuto(); };

        _autoConferma = new CheckBox
        {
            Content = "Esegui modifiche senza chiedere conferma",
            Margin = new Thickness(0, 6, 0, 0),
        };
        _autoConferma.Checked += (_, _) => { if (_agente != null) _agente.ConfermaAutomatica = true; };
        _autoConferma.Unchecked += (_, _) => { if (_agente != null) _agente.ConfermaAutomatica = false; };

        var vista = new Button { Content = "📷 Vista Revit", Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 0),
            ToolTip = "Allega un'immagine della vista attiva, così come la vedi" };
        vista.Click += async (_, _) => await AllegaVista();
        var immagine = new Button { Content = "📎 File...", Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 0),
            ToolTip = "Allega immagini o PDF (tavole, abachi, capitolati). Un DWG viene collegato in Revit. Puoi anche trascinarli qui." };
        immagine.Click += (_, _) => ScegliImmagini();
        var incolla = new Button { Content = "📋 Incolla", Padding = new Thickness(8, 3, 8, 3),
            ToolTip = "Incolla un'immagine copiata (es. Win+Maiusc+S per ritagliare lo schermo). Funziona anche Ctrl+V nella casella." };
        incolla.Click += (_, _) => { if (!Incolla()) Aggiungi("Assistente", "Negli appunti non c'è un'immagine.", Brushes.WhiteSmoke); };
        var aggiorna = new Button { Content = "⟳ Aggiornamenti", Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(6, 0, 0, 0),
            ToolTip = "Controlla subito se c'è una versione nuova del plugin" };
        aggiorna.Click += async (_, _) =>
        {
            aggiorna.IsEnabled = false;
            _stato.Text = "Controllo aggiornamenti...";
            var esito = await Aggiornamenti.ControllaAsync();
            _stato.Text = "";
            aggiorna.IsEnabled = true;
            Aggiungi("Aggiornamenti", esito.Messaggio, Brushes.LemonChiffon);
        };
        var allega = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        allega.Children.Add(vista);
        allega.Children.Add(immagine);
        allega.Children.Add(incolla);
        allega.Children.Add(aggiorna);

        _stato = new TextBlock { Foreground = Brushes.Gray, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };

        var pulsanti = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        pulsanti.Children.Add(_invia);
        pulsanti.Children.Add(_ferma);
        pulsanti.Children.Add(nuova);

        var basso = new StackPanel { Margin = new Thickness(6) };
        basso.Children.Add(allega);
        basso.Children.Add(_anteprime);
        basso.Children.Add(_input);
        basso.Children.Add(pulsanti);
        basso.Children.Add(_autoConferma);
        basso.Children.Add(_stato);

        var griglia = new Grid();
        griglia.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        griglia.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_scorri, 0);
        Grid.SetRow(basso, 1);
        griglia.Children.Add(_scorri);
        griglia.Children.Add(basso);

        Content = griglia;
        Background = Brushes.White;
        Benvenuto();
    }

    public void SetupDockablePane(DockablePaneProviderData data)
    {
        data.FrameworkElement = this;
        data.InitialState = new DockablePaneState { DockPosition = DockPosition.Right };
    }

    private void Benvenuto() => Aggiungi("Assistente",
        $"Assistente IA versione {Aggiornamenti.VersioneCorrente}\n\n" +
        "Ciao! Posso creare abachi e filtri, tavole, materiali, parametri condivisi, compilare parametri, " +
        "esportare il computo e modellare, anche partendo da un DWG (muri, porte, finestre, solai, tetti, impianti).\n" +
        "Esempi:\n• Crea un abaco delle porte con famiglia e tipo, livello, larghezza, altezza, raggruppato per tipo con conteggio\n" +
        "• Aggiungi il parametro Codice_WBS a muri e pavimenti e compilalo con 'STR' sui muri strutturali\n" +
        "• Esporta il computo di muri, pavimenti e porte raggruppato per tipo\n\n" +
        "Puoi allegare immagini e PDF (📷 vista attiva, 📎 file), trascinare qui un DWG da modellare e selezionare elementi in Revit prima di scrivere: " +
        "l'assistente vede cosa hai selezionato.", Brushes.WhiteSmoke);

    /// <summary>Messaggio informativo dall'esterno della chat (es. aggiornamenti).</summary>
    public void Avviso(string testo) => Dispatcher.InvokeAsync(() => Aggiungi("Aggiornamenti", testo, Brushes.LemonChiffon));

    private void Aggiungi(string chi, string testo, Brush sfondo, IReadOnlyList<Allegato>? immagini = null)
    {
        var box = new TextBox
        {
            Text = testo,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
        };
        var bordo = new Border
        {
            Background = sfondo,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8),
            Margin = new Thickness(0, 0, 0, 6),
            Child = new StackPanel { Children = { new TextBlock { Text = chi, FontWeight = FontWeights.Bold }, box } },
        };
        if (immagini is { Count: > 0 } && bordo.Child is StackPanel contenitore)
        {
            var riga = new WrapPanel();
            foreach (var a in immagini)
                riga.Children.Add(Anteprima(a, 90, new Thickness(0, 4, 4, 0)));
            contenitore.Children.Add(riga);
        }
        _messaggi.Children.Add(bordo);
        _scorri.ScrollToEnd();
    }

    private bool PreparaAgente()
    {
        if (_agente != null) return true;
        var config = Configurazione.Carica();
        if (string.IsNullOrWhiteSpace(config.ChiaveAttiva))
        {
            Configurazione.CreaEsempioSeManca();
            var istruzioni = config.UsaGemini
                ? "Manca la chiave API di Gemini (gratuita).\n" +
                  "1. Vai su aistudio.google.com, accedi con un account Google e premi \"Get API key\" → \"Create API key\".\n" +
                  $"2. Apri il file:\n{Configurazione.Percorso}\n" +
                  "   e incolla la chiave tra le virgolette di \"gemini_api_key\". Salva.\n" +
                  "3. Riprova qui: non serve riavviare Revit."
                : "Manca la chiave API di Anthropic (Claude).\n" +
                  "1. Creala su console.anthropic.com → API Keys.\n" +
                  $"2. Apri il file:\n{Configurazione.Percorso}\n" +
                  "   e incolla la chiave tra le virgolette di \"api_key\". Salva.\n" +
                  "3. Riprova qui: non serve riavviare Revit.";
            Aggiungi("Configurazione", istruzioni, Brushes.MistyRose);
            return false;
        }

        _agente = config.UsaGemini ? new AgenteGemini(config, _esecutore) : new AgenteClaude(config, _esecutore);
        _agente.ConfermaAutomatica = _autoConferma.IsChecked == true || config.ConfermaAutomatica;
        _autoConferma.IsChecked = _agente.ConfermaAutomatica;
        _agente.Risposta += t => Dispatcher.Invoke(() => Aggiungi("Assistente", t, Brushes.AliceBlue));
        _agente.Stato += s => Dispatcher.Invoke(() => _stato.Text = s);
        _agente.ChiediConferma = (riepilogo, anteprima) =>
        {
            var testo = riepilogo + (string.IsNullOrWhiteSpace(anteprima) ? "" : "\n\n" + anteprima) + "\n\nProcedo?";
            var esito = Dispatcher.Invoke(() =>
                MessageBox.Show(testo, "Assistente IA - conferma modifica", MessageBoxButton.YesNo, MessageBoxImage.Question));
            return Task.FromResult(esito == MessageBoxResult.Yes);
        };
        Aggiungi("Assistente", $"Motore in uso: {_agente.NomeMotore}\nImpostazioni lette da: {Configurazione.Percorso}", Brushes.WhiteSmoke);
        return true;
    }

    private async Task Invia()
    {
        // Qualunque errore viene mostrato in chat e salvato nel log: niente deve fallire in silenzio.
        try
        {
            var testo = _input.Text.Trim();
            if ((testo.Length == 0 && _allegati.Count == 0) || !_invia.IsEnabled) return;
            if (testo.Length == 0) testo = "Guarda l'immagine allegata.";
            var immagini = _allegati.ToList();

            // Mostriamo subito il messaggio, così si vede che l'invio è partito
            _input.Clear();
            _allegati.Clear();
            _anteprime.Children.Clear();
            Aggiungi("Tu", testo, Brushes.Honeydew, immagini);

            if (!PreparaAgente()) return;

            // Vista attiva e selezione corrente: così l'assistente sa a cosa ti riferisci
            string contesto;
            try { contesto = await _esecutore.Esegui(ContestoRevit.Descrivi); }
            catch { contesto = ""; }
            var testoPerIA = string.IsNullOrEmpty(contesto) ? testo : contesto + "\n\n" + testo;

            _invia.IsEnabled = false;
            _ferma.IsEnabled = true;
            _annulla = new CancellationTokenSource();
            try
            {
                await _agente!.Invia(testoPerIA, immagini, _annulla.Token);
            }
            finally
            {
                _invia.IsEnabled = true;
                _ferma.IsEnabled = false;
                _stato.Text = "";
            }
        }
        catch (OperationCanceledException)
        {
            Aggiungi("Assistente", "Operazione interrotta.", Brushes.WhiteSmoke);
        }
        catch (Exception ex)
        {
            var log = RegistroErrori.Scrivi(ex);
            Aggiungi("Errore", $"{ex.GetType().Name}: {ex.Message}\n\nDettagli salvati in:\n{log}", Brushes.MistyRose);
        }
    }

    // ---------- Allegati ----------

    private void AggiungiAllegato(Func<Allegato> crea)
    {
        try
        {
            var a = crea();
            _allegati.Add(a);
            var pannello = new Grid { Margin = new Thickness(0, 0, 4, 0) };
            pannello.Children.Add(Anteprima(a, 60, new Thickness(0)));
            var togli = new Button
            {
                Content = "✕", Width = 18, Height = 18, Padding = new Thickness(0), FontSize = 10,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                ToolTip = "Togli questa immagine",
            };
            togli.Click += (_, _) => { _allegati.Remove(a); _anteprime.Children.Remove(pannello); };
            pannello.Children.Add(togli);
            _anteprime.Children.Add(pannello);
        }
        catch (Exception ex)
        {
            Aggiungi("Errore", "File non valido: " + ex.Message, Brushes.MistyRose);
        }
    }

    /// <summary>Miniatura per un'immagine, riquadro con il nome per un PDF.</summary>
    private static FrameworkElement Anteprima(Allegato a, int altezza, Thickness margine)
    {
        if (!a.EPdf)
            return new Image { Source = Immagini.Miniatura(a, altezza), Height = altezza, Margin = margine, ToolTip = a.Nome };
        return new Border
        {
            Height = altezza, MaxWidth = 160, Margin = margine, Padding = new Thickness(6, 4, 18, 4),
            Background = Brushes.WhiteSmoke, BorderBrush = Brushes.Silver, BorderThickness = new Thickness(1),
            ToolTip = $"{a.Nome} ({a.Dati.Length / 1024} KB)",
            Child = new TextBlock { Text = "📄 " + a.Nome, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center },
        };
    }

    /// <summary>
    /// Il DWG non si manda all'IA (non saprebbe leggerlo): scriviamo il percorso nel messaggio,
    /// così l'assistente può collegarlo in Revit con importa_dwg e leggerne le linee.
    /// </summary>
    private void AggiungiDwg(string percorso)
    {
        var riga = $"[File DWG: {percorso}]";
        _input.Text = string.IsNullOrWhiteSpace(_input.Text) ? riga + "\n" : _input.Text.TrimEnd() + "\n" + riga + "\n";
        _input.CaretIndex = _input.Text.Length;
        _input.Focus();
    }

    private bool Incolla()
    {
        try
        {
            var a = Immagini.DaAppunti();
            if (a == null) return false;
            AggiungiAllegato(() => a);
            return true;
        }
        catch (Exception ex)
        {
            Aggiungi("Errore", "Impossibile leggere l'immagine dagli appunti: " + ex.Message, Brushes.MistyRose);
            return true;
        }
    }

    private void ScegliImmagini()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Scegli immagini, PDF o un DWG",
            Filter = "Immagini, PDF e DWG|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.pdf;*.dwg|Tutti i file|*.*",
            Multiselect = true,
        };
        if (dlg.ShowDialog() == true)
            foreach (var f in dlg.FileNames)
            {
                if (Immagini.EDwg(f)) AggiungiDwg(f);
                else AggiungiAllegato(() => Immagini.DaFile(f));
            }
    }

    private async Task AllegaVista()
    {
        try
        {
            _stato.Text = "Esporto la vista attiva...";
            var (png, nome) = await _esecutore.Esegui(app => ContestoRevit.EsportaVistaAttiva(app));
            AggiungiAllegato(() => Immagini.DaByte(png, "Vista: " + nome));
        }
        catch (Exception ex)
        {
            Aggiungi("Errore", "Impossibile esportare la vista: " + ex.Message, Brushes.MistyRose);
        }
        finally
        {
            _stato.Text = "";
        }
    }
}
