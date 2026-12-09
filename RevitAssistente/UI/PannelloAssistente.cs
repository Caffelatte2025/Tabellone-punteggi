using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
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
        };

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

        _stato = new TextBlock { Foreground = Brushes.Gray, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };

        var pulsanti = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        pulsanti.Children.Add(_invia);
        pulsanti.Children.Add(_ferma);
        pulsanti.Children.Add(nuova);

        var basso = new StackPanel { Margin = new Thickness(6) };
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
        "Ciao! Posso creare abachi e filtri, tavole, materiali, parametri condivisi, compilare parametri, " +
        "esportare il computo e fare modellazione di base (livelli, muri, pavimenti, porte/finestre).\n" +
        "Esempi:\n• Crea un abaco delle porte con famiglia e tipo, livello, larghezza, altezza, raggruppato per tipo con conteggio\n" +
        "• Aggiungi il parametro Codice_WBS a muri e pavimenti e compilalo con 'STR' sui muri strutturali\n" +
        "• Esporta il computo di muri, pavimenti e porte raggruppato per tipo", Brushes.WhiteSmoke);

    private void Aggiungi(string chi, string testo, Brush sfondo)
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
            if (testo.Length == 0 || !_invia.IsEnabled) return;

            // Mostriamo subito il messaggio, così si vede che l'invio è partito
            _input.Clear();
            Aggiungi("Tu", testo, Brushes.Honeydew);

            if (!PreparaAgente()) return;

            _invia.IsEnabled = false;
            _ferma.IsEnabled = true;
            _annulla = new CancellationTokenSource();
            try
            {
                await _agente!.Invia(testo, _annulla.Token);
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
}
