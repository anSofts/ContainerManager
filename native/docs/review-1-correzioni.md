# Correzioni alla review 1

**Revisione:** `native/` non committata, impronta `36c85b1933a7`
(`find Sources Tests Package.swift Info.plist build.sh Resources/make-icon.swift Resources/AppIcon.icon/icon.json -type f | sort | xargs shasum -a 256 | shasum -a 256`).
Base: `c53fb286d169` (vedi [review-1.md](review-1.md)). Diff: 9 file in `Sources` (+198 / −73), 3 file nuovi (`LogView.swift`, `Backup.swift`, `LogDelta.swift`), test `ReviewFixTests.swift`, icona e `build.sh`.

## Rilievo per rilievo

| ID | Esito | Correzione | Come è stata verificata |
|---|---|---|---|
| R1 | **Corretto, con un limite residuo** | `LogView.swift`: `NSTextView` con layout non contiguo e modifiche incrementali (`LogDelta`); aggiornamento a 2 Hz solo se il buffer cambia (`LogBuffer.versioned`); scorrimento automatico solo se si è già in fondo; taglio del buffer a riga intera. | Stesso carico (≈200 righe/s, build release, UI pilotata via Accessibilità): CPU dal 100 % al 5–10 %, finestra reattiva, barra di scorrimento a 1.0 (segue la coda), oscuramento `[riga riservata]` attivo. **Limite:** footprint 170–190 MB durante lo streaming veloce, di cui 117 MB sono superfici grafiche del compositor (40 regioni, indipendenti da dimensione del testo e frequenza: provati 16 KB/64 KB e 1/2/4 Hz). Tornano a 60 MB appena lo streaming si ferma. Malloc stabile intorno a 34 MB. Test: `testLogBufferTrimsAtLineBoundaryAndVersions`, `testLogDeltaAppendsAndDropsPrefix` (che ha trovato e fatto correggere un difetto nella sonda di `LogDelta`). |
| R2 | **Corretto** | `Editing.swift`: liste `null` lasciate `null` (`setList`); confronto normalizzato (`normalizedJSON`/`differingFields`) che riporta i campi diversi; a ogni rifiuto prima dello scambio dei nomi la copia `cm-staged` e lo snapshot vengono rimossi (cleanup atteso, non in background). | Laboratorio: modifica riuscita su un container creato con `-v` (prima falliva) e su uno creato con `--mount`. Nella copia sono presenti strato scrivibile (`/layer-file`), volume (`/data/f`), variabili preesistenti (incluso un `APP_TOKEN`), nuova variabile e porta `127.0.0.1:38213→80`. Test: `testNormalizedComparison…` (2). |
| R3 | **Corretto** | `Backup.swift`: backup chiamato `<nome>.cm-backup-xxxxxxxx`; `restoreBackup` scambia i nomi solo con entrambi fermi, trova il nome esatto con un filtro regex (non il prefisso dell'ID) e annulla il primo rename se il secondo fallisce. UI: riquadro di avviso sul backup, conferma distruttiva prima di Avvia/Riavvia, azione «Ripristina come …». | Laboratorio: ripristino riuscito (l'ID con il nome originale è tornato quello originale; la copia è conservata come `.cm-replaced-…`); rifiuto con il titolare del nome in esecuzione; un omonimo parziale (`cm-rev-xy`) viene ignorato. UI: avviso visibile; Avvia apre «Avviare il backup?», Esc annulla, il backup resta fermo. Test: `testBackupNamesRoundTrip`. |
| R4 | **Corretto** | `ensurePortFree` prima di qualsiasi snapshot: porta pubblicata da un container in esecuzione dello stesso motore, oppure già in ascolto su 127.0.0.1 o sull'indirizzo jolly del Mac. | Laboratorio: «La porta 38210 è già pubblicata dal container in esecuzione «cm-rev-holder»» e «La porta 127.0.0.1:38212 è già in uso su questo Mac»; in entrambi i casi container e immagini restano invariati. Test: `testHostPortCheckSeesListeners`. |
| R5 | **Corretto** | `Backend.currentContext` (`docker context show`, `kubectl config current-context`, solo in lettura) usato come selezione iniziale. | UI avviata con `DOCKER_CONTEXT=cmtest`: si apre su `cmtest`. Test con CLI simulata: `testCurrentContextAndStreamErrorClassification`. |
| R6 | **Corretto** | L'anteprima dell'editor spiega snapshot, nome del backup, volumi condivisi, immagine non più collegata (con il nome), IP e pulizia in caso di errore. | Lettura del testo; `Configuration.image` popolato per Docker e Apple. |
| R7 | **Corretto** | In streaming si conserva la coda (4 KB) per classificare l'errore; nel messaggio entra solo l'ultima riga, oscurata. | `testCurrentContextAndStreamErrorClassification`: kubectl simulato che fallisce durante `--follow` → «non raggiungibile», e le righe precedenti restano nel log. |
| R8 | **Corretto** | `--request-timeout=15s` sulle richieste kubectl singole (mai su `logs --follow`); messaggio per cluster irraggiungibile, DNS, timeout TLS. | Stesso test (argomenti e messaggio); `ManagerChecks kubernetes` sul cluster reale ancora superato. |
| R9 | **Corretto** | Aggiunti `~/.orbstack/bin` e `~/.rd/bin`. | Lettura del codice. |
| R10 | **Corretto** | Nota sotto «Segui log» per i deployment. | Lettura del codice. |
| R11 | **Corretto** | Icona a piena immagine (`Resources/make-icon.swift`, `AppIcon.icon` compilata con actool in `Assets.car`, più `.icns`); `./build.sh --test` usa Xcode per XCTest senza cambiare `xcode-select`. | `NSWorkspace.icon(forFile:)` mostra l'icona con il bordo Liquid Glass, senza riquadro grigio. |

## Trovato durante le verifiche

- **Avvio con la sola finestra Impostazioni.** Con la scena `Settings` dichiarata prima di `Window`, macOS 26 apriva soltanto le Impostazioni. Ora la finestra principale è la prima scena e il ripristino delle finestre è disattivato. Verificato: all'avvio è presente la finestra «ContainerManager».
- **Campo namespace senza kubectl.** Ora compare solo quando esiste un contesto.

## Prove eseguite su questa revisione

- `./build.sh --test`: 11/11 test unitari superati; build release firmata ad hoc con icona.
- Motore reale (VM Lima `cmtest`, Docker 29.10.1, k3s): `ManagerChecks` indipendenti, `docker` e `kubernetes` superati. Contesto globale kubectl invariato (kubeconfig identico byte per byte).
- Memoria (build release, `footprint`): app a riposo 43–50 MB; durante uno streaming di ≈200 righe/s 171–192 MB (117 MB di superfici grafiche); dopo la chiusura della vista 60 MB. Motori, misurati separatamente: VM Virtualization 2,06 GB, `limactl hostagent` 131 MB.
- Processi figli: nessun `docker logs -f` residuo dopo il cambio di selezione né dopo l'uscita dall'app.

## Limiti ancora aperti

- Apple Container non è provato su un motore reale (servizio non installato su questo Mac); il suo editor resta in sola pianificazione, con il limite dichiarato nella UI.
- Le superfici grafiche durante lo streaming veloce: vedi R1.
- UI verificata via Accessibilità, senza catture dello schermo.
