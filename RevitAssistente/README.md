# Assistente IA per Revit 2026

Plugin per Revit 2026 con una chat (pannello agganciabile) collegata a Claude. Gli chiedi le cose a parole e lui le fa nel modello: abachi, filtri, tavole, materiali, parametri condivisi, compilazione dei parametri, computo e modellazione di base.

Ogni modifica al modello:
- viene **mostrata prima** in una finestra di conferma, con il numero di elementi coinvolti;
- finisce in **una singola voce di Annulla** ("Assistente IA: ..."), quindi si annulla con Ctrl+Z.

## Cosa sa fare (versione 1)

| Area | Strumento | Esempio di richiesta |
|---|---|---|
| Lettura | `info_modello`, `cerca_elementi`, `leggi_parametri`, `evidenzia_elementi` | "Quante porte ci sono per tipo al piano terra?" |
| Informatizzazione | `crea_parametro_condiviso`, `imposta_parametri` | "Aggiungi Codice_WBS a muri e pavimenti e scrivi STR su tutti i muri strutturali" |
| Materiali | `crea_materiale`, `assegna_materiale` | "Crea il materiale Intonaco calce grigio chiaro e assegnalo allo strato esterno dei muri MU-01" |
| Abachi e filtri | `crea_abaco`, `crea_filtro_vista` | "Abaco porte con famiglia e tipo, livello, larghezza, altezza, raggruppato per tipo con totale" / "Colora di rosso i muri senza Codice_WBS nella vista attiva" |
| Tavole | `crea_tavola` | "Crea la tavola A-101 Pianta piano terra con la pianta del PT e l'abaco porte" |
| Computo | `esporta_computo` | "Esporta il computo di muri, pavimenti e porte raggruppato per Codice_WBS" → CSV in `Documenti\RevitAssistente` |
| Modellazione | `crea_livello`, `crea_muri`, `crea_pavimento`, `inserisci_famiglia` | "Crea un rettangolo di muri 10x8 m al Piano terra, tipo Muro generico 30 cm, alto 3 m" |

## Installazione

1. **Strumenti per compilare** (una volta sola): installa [Visual Studio 2022 Community](https://visualstudio.microsoft.com/it/) con il carico di lavoro "Sviluppo per desktop .NET", oppure solo il [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).
2. **Compila**: apri un prompt nella cartella `RevitAssistente` e lancia:
   ```
   dotnet build -c Release
   ```
   Alla fine della compilazione il plugin viene copiato da solo in `%AppData%\Autodesk\Revit\Addins\2026`.
3. **Chiave API**: crea una chiave su [console.anthropic.com](https://console.anthropic.com) → API Keys. Al primo messaggio il plugin crea il file `%AppData%\RevitAssistente\config.json`: incolla la chiave in `"api_key"`. In alternativa puoi impostare la variabile d'ambiente `ANTHROPIC_API_KEY`.
4. **Avvia Revit 2026**: compare la scheda **Assistente IA**, col pulsante che apre la chat.

### config.json

```json
{
  "api_key": "sk-ant-...",
  "modello": "claude-opus-5-5",
  "conferma_automatica": false
}
```

- `modello`: `claude-opus-5-5` è il più capace. `claude-sonnet-5-5` costa circa la metà: provalo per i lavori di routine e tieni quello che rende meglio.
- `conferma_automatica`: se `true`, le modifiche partono senza chiedere conferma. Sconsigliato, almeno all'inizio.

## Note importanti

- **Costi**: ogni messaggio è una chiamata a pagamento all'API di Anthropic. Una richiesta va da pochi centesimi a qualche decina di centesimi, secondo quanti passaggi servono e il modello scelto. Controlla i consumi sulla console.
- **Dati**: alle API di Anthropic arrivano solo il testo della chat e i risultati degli strumenti (nomi di elementi, tipi, valori dei parametri). Il file .rvt non viene mai inviato.
- **Materiali su muri/pavimenti/tetti**: si modifica la stratigrafia del **tipo**, quindi cambiano tutte le istanze di quel tipo. La finestra di conferma lo segnala.
- **Unità**: coordinate e quote che dai all'assistente sono in metri. I valori dei parametri seguono le unità del progetto.
- **Rifiuti**: se un filtro di sicurezza rifiuta per errore una richiesta, il plugin la riprova in automatico con il modello di ripiego consigliato da Anthropic (opzione `fallbacks`).

## Problemi noti / da verificare al primo avvio

Questa versione è stata scritta senza poterla compilare né provare in Revit. Le chiamate all'API di Revit 2026 e all'SDK Anthropic sono state controllate sulle rispettive documentazioni ufficiali, ma alla prima compilazione può comparire qualche errore minore. Se succede, manda il testo dell'errore e lo correggo.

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
IA/Agente.cs                ciclo di conversazione con Claude e conferme
IA/Configurazione.cs        chiave API e modello
UI/PannelloAssistente.cs    chat
```
