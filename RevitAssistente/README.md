# Assistente IA per Revit 2026

Plugin per Revit 2026 con una chat (pannello agganciabile) collegata a un motore di IA (Gemini, con livello gratuito, oppure Claude). Gli chiedi le cose a parole e lui le fa nel modello: abachi, filtri, tavole, materiali, parametri condivisi, compilazione dei parametri, computo e modellazione di base.

Ogni modifica al modello:
- viene **mostrata prima** in una finestra di conferma, con il numero di elementi coinvolti;
- finisce in **una singola voce di Annulla** ("Assistente IA: ..."), quindi si annulla con Ctrl+Z.

## Cosa sa fare

| Area | Strumento | Esempio di richiesta |
|---|---|---|
| Lettura | `info_modello`, `cerca_elementi`, `leggi_parametri`, `evidenzia_elementi` | "Quante porte ci sono per tipo al piano terra?" |
| Informatizzazione | `crea_parametro_condiviso`, `imposta_parametri` | "Aggiungi Codice_WBS a muri e pavimenti e scrivi STR su tutti i muri strutturali" |
| Materiali | `crea_materiale`, `assegna_materiale` | "Crea il materiale Intonaco calce grigio chiaro e assegnalo allo strato esterno dei muri MU-01" |
| Abachi e filtri | `crea_abaco`, `crea_filtro_vista` | "Abaco porte con famiglia e tipo, livello, larghezza, altezza, raggruppato per tipo con totale" / "Colora di rosso i muri senza Codice_WBS nella vista attiva" |
| Tavole | `crea_tavola` | "Crea la tavola A-101 Pianta piano terra con la pianta del PT e l'abaco porte" |
| Computo | `esporta_computo` | "Esporta il computo di muri, pavimenti e porte raggruppato per Codice_WBS" → CSV in `Documenti\RevitAssistente` |
| Modellazione | `crea_livello`, `crea_muri`, `crea_pavimento`, `inserisci_famiglia`, `crea_locali` | "Crea un rettangolo di muri 10x8 m al Piano terra, tipo Muro generico 30 cm, alto 3 m" |
| Modellazione da DWG | `importa_dwg`, `leggi_dwg`, `muri_da_dwg`, `famiglie_da_dwg`, `contorni_da_dwg`, `linee_da_dwg` | Trascina il DWG nella chat e scrivi "modella il piano terra da questo DWG" |

## Installazione

**Senza compilare (consigliato):** scarica lo ZIP `AssistenteIA-Revit2026` dall'ultima compilazione riuscita in GitHub → Actions → "Compila Assistente IA per Revit". Chiudi Revit, estrai lo ZIP e fai doppio clic su `installa.bat`.

**Compilando da te:** con il [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) installato, lancia `dotnet build -c Release` nella cartella `RevitAssistente`: il plugin viene copiato da solo in `%AppData%\Autodesk\Revit\Addins\2026`.

Poi apri Revit 2026: compare la scheda **Assistente IA**. Al primo messaggio la chat ti dice dove mettere la chiave.

## Motore di IA e chiave API

Puoi scegliere fra due motori nel file `%AppData%\RevitAssistente\config.json`, che viene creato al primo messaggio:

| Motore | Chiave | Costo | Note |
|---|---|---|---|
| **Gemini** (Google), predefinito | [aistudio.google.com](https://aistudio.google.com) → *Get API key* | Livello gratuito, con limiti di richieste al minuto e al giorno | Sul livello gratuito Google può usare le richieste per migliorare i suoi prodotti: valuta tu se va bene per i dati dei tuoi progetti. |
| **Claude** (Anthropic) | [console.anthropic.com](https://console.anthropic.com) → API Keys | A consumo: da pochi centesimi a qualche decina di centesimi per richiesta | |

```json
{
  "motore": "gemini",

  "gemini_api_key": "LA-TUA-CHIAVE-GEMINI",
  "modello_gemini": "gemini-3.5-flash-lite",

  "api_key": "",
  "modello": "claude-opus-5-5",

  "conferma_automatica": false,
  "aggiornamenti_automatici": true
}
```

- Per passare a Claude metti `"motore": "claude"`, compila `"api_key"` e premi **Nuova chat**: non serve riavviare Revit.
- `modello_gemini`: se Google ritira il modello, la chat te lo segnala; metti il nome di un modello attuale (lo trovi in AI Studio).
- `modello` (Claude): `claude-opus-5-5` è il più capace, `claude-sonnet-5-5` costa circa la metà.
- `conferma_automatica`: se `true`, le modifiche partono senza chiedere conferma. Sconsigliato, almeno all'inizio.
- `aggiornamenti_automatici`: se `false`, il plugin non controlla più le nuove versioni.
- In alternativa al file, le chiavi possono stare nelle variabili d'ambiente `GEMINI_API_KEY` e `ANTHROPIC_API_KEY`.

## Immagini, PDF e selezione

- **📷 Vista Revit**: allega un'immagine della vista attiva, esattamente come la vedi (zoom compreso).
- **📎 File...**: allega screenshot, foto o PDF dal disco (massimo 18 MB per PDF). Si possono anche trascinare i file nella casella di testo.
- **📋 Incolla** (o Ctrl+V nella casella): incolla un'immagine copiata, per esempio un ritaglio fatto con Win+Maiusc+S.
- **Selezione**: a ogni messaggio l'assistente riceve la vista attiva e l'elenco degli elementi selezionati in Revit. Seleziona quello che ti interessa e scrivi "questi muri...", "le porte selezionate...".

Le immagini servono all'assistente per capire di cosa parli. Prima di modificare, individua comunque gli elementi veri con gli strumenti.

I PDF servono per leggere informazioni: abachi, stratigrafie, capitolati, quote e livelli dalle sezioni, nomi dei locali. Non servono per ricavare la geometria precisa: per quella si usa il DWG. I PDF lunghi consumano molta quota: allega solo le tavole che servono.

## Modellazione da DWG

1. Trascina il file `.dwg` nella chat (o usa 📎 File...). L'assistente lo collega nella pianta del livello giusto.
2. L'assistente legge i layer: quante linee, che spessori ricorrenti hanno le linee parallele (muri a doppia linea), quali blocchi ci sono e di che dimensioni (porte, finestre, arredi, sanitari, terminali).
3. Ti propone quale layer diventa cosa e con quali tipi. Correggi se serve.
4. Modella in quest'ordine, con conferma a ogni passo:
   - **Muri** (`muri_da_dwg`): da doppia linea (riconosce spessore e asse, chiude angoli e incroci, salta le aperture) o da linea d'asse. Sceglie il tipo per spessore e, se manca, crea un tipo "DWG - 30 cm" da completare.
   - **Porte e finestre** (`famiglie_da_dwg`): nella posizione dei blocchi, ospitate nel muro più vicino, con il tipo scelto per larghezza.
   - **Pilastri, arredi, sanitari, apparecchi, terminali** (`famiglie_da_dwg`): da blocchi o, per i pilastri disegnati come rettangoli, dai contorni chiusi.
   - **Pavimenti, solai, tetti, controsoffitti** (`contorni_da_dwg`): dalle polilinee chiuse (i contorni interni diventano fori), oppure un pavimento/controsoffitto per locale. Tetti piani, a padiglione o a due falde, con sporto.
   - **Locali** (`crea_locali`) nelle aree chiuse dai muri.
   - **Travi, tubazioni, condotti, passerelle, tubi protettivi** (`linee_da_dwg`), con i raccordi agli incroci se il tipo ha le preferenze di instradamento.

Cosa aspettarsi: funziona bene con DWG ordinati (un layer per tipo di elemento, muri senza retini sullo stesso layer). Restano da controllare a mano gli incroci particolari, i muri curvi in doppia linea (non riconosciuti), le aperture chiuse dove serviva un passaggio, il verso di apertura delle porte e i raccordi impiantistici. Se una famiglia non è caricata (es. porta a due ante), va caricata in Revit prima.

## Aggiornamenti automatici

A ogni avvio di Revit il plugin controlla se su GitHub c'è una versione nuova e, se c'è, la scarica. La chat ti avvisa. L'installazione parte alla chiusura di Revit, perché mentre Revit è aperto i file del plugin sono bloccati: alla riapertura trovi la versione nuova. Il numero di versione è scritto nel messaggio di benvenuto della chat.

Se qualcosa va storto, guarda `%AppData%\RevitAssistente\aggiornamento\installazione.log`. Puoi sempre reinstallare a mano con `installa.bat`.

## Note importanti

- **Costi (Claude)**: ogni messaggio è una chiamata a pagamento all'API di Anthropic. Una richiesta va da pochi centesimi a qualche decina di centesimi, secondo quanti passaggi servono e il modello scelto. Controlla i consumi sulla console.
- **Dati**: al servizio di IA scelto arrivano solo il testo della chat e i risultati degli strumenti (nomi di elementi, tipi, valori dei parametri). Il file .rvt non viene mai inviato.
- **Materiali su muri/pavimenti/tetti**: si modifica la stratigrafia del **tipo**, quindi cambiano tutte le istanze di quel tipo. La finestra di conferma lo segnala.
- **Unità**: coordinate e quote che dai all'assistente sono in metri. I valori dei parametri seguono le unità del progetto.
- **Rifiuti (Claude)**: se un filtro di sicurezza rifiuta per errore una richiesta, il plugin la riprova in automatico con il modello di ripiego consigliato da Anthropic (opzione `fallbacks`).

## Problemi noti / da verificare al primo avvio

Il plugin compila senza errori (GitHub Actions su Windows), ma non è ancora stato provato dentro Revit. Se qualcosa non va, annota il messaggio di errore o cosa succede.

- Gli errori compaiono nella chat e vengono salvati in `%AppData%\RevitAssistente\errori.log`: se qualcosa non va, manda quel file.
- Se Revit segnala un errore nel file `RevitAssistente.addin`, elimina il blocco `<ManifestSettings>`: serve solo a isolare le DLL del plugin da quelle di altri add-in.

## Come aggiungere uno strumento

1. Crea una classe che estende `Strumento` (vedi `Strumenti/`), con nome, descrizione, schema dei parametri e metodo `Esegui`. Se modifica il modello imposta `Modifica = true` e usa `Transazioni.Esegui`.
2. Aggiungila in `Strumenti/Registro.cs`.

L'IA la vede e la usa da sola. La qualità della **descrizione** conta: è quella che l'IA legge per capire quando usarla.

## Struttura

```
App.cs                      avvio: Ribbon, pannello, ExternalEvent
Comandi/                    comando del pulsante
Revit/EsecutoreRevit.cs     esegue le operazioni sul thread di Revit (ExternalEvent)
Revit/Transazioni.cs        transazioni con nome "Assistente IA: ..."
Revit/Aiuti.cs, Json.cs     selezione elementi, categorie, parametri, unità
Strumenti/                  le azioni che l'IA può eseguire
IA/AgenteBase.cs            parte comune: istruzioni, esecuzione strumenti, conferme
IA/AgenteGemini.cs          motore Gemini (API REST di Google)
IA/AgenteClaude.cs          motore Claude (API Messages di Anthropic via HTTP)
IA/Configurazione.cs        motore, chiavi API e modelli
UI/PannelloAssistente.cs    chat, allegati (immagini, PDF, DWG)
UI/Immagini.cs              ridimensionamento, PDF e appunti
Revit/LettoreCad.cs         lettura di un DWG collegato: linee, archi, polilinee, blocchi per layer
Revit/AnalisiCad.cs         riconoscimento muri a doppia linea, contorni chiusi, tratti lineari
Revit/ContestoRevit.cs      vista attiva, selezione, esportazione immagine della vista
Aggiornamenti.cs            controllo, download e installazione delle nuove versioni
```
