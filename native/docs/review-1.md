# Review 1: consegna di Codex (prima consegna + bozza dell'editor)

**Revisione esaminata:** `native/` non committata (fuori da git). Impronta SHA-256 dei sorgenti `c53fb286d169`
(`find Sources Tests Package.swift Info.plist build.sh -type f | sort | xargs shasum -a 256 | shasum -a 256`), file datati 29/11/2026 21:16–21:19.
Copia di riferimento: scratchpad della sessione (`baseline/`).

**Traguardo dichiarato:** prima consegna (Docker, Apple Container, Kubernetes: elenco, stato, azioni, log) più una prima versione dell'editor (seconda consegna).

**Verdetto:** prima consegna **non accettabile così com'è** per un blocco nell'uso normale (R1). Destinazione delle azioni e isolamento del contesto Kubernetes sono corretti e verificati sul motore reale. Editor **non utilizzabile** sul caso più comune (R2) e con un rischio di dati sui backup (R3).

## Ambiente di prova

- Laboratorio creato da Codex in `/private/tmp/cm-native-lab`: VM Lima `cmtest` (vz, 2 CPU, 2 GiB), Docker Engine (CLI 29.10.1), k3s con namespace `cm-native-lab`. Tutte le risorse di prova hanno l'etichetta `it.ansofts.test=disposable`.
- Apple Container 1.7.1: pacchetto estratto ma **non installato**, quindi nessuna prova reale (servirebbero un'installazione in `/usr/local` e `container system start`).
- macOS 26.7.3 arm64; Swift 6.3.3; strumenti da riga di comando selezionati (Xcode presente ma non selezionato).

## Rilievi bloccanti

### R1 · P1 · Log in streaming bloccano l'app (CPU 100 %, memoria in crescita)
- **Dove:** `Sources/ContainerManager/App.swift:224-247` (`LogOutput`: `Text(text)` dentro `ScrollView`, aggiornato ogni 250 ms).
- **Riproduzione:** container usa e getta che scrive circa 200 righe/s; selezionalo, apri la scheda Log e attiva «Segui log».
- **Atteso:** CPU bassa, memoria limitata dal buffer di 64 KB, finestra reattiva.
- **Osservato (esecuzione):** CPU del processo al 99–100 % in modo continuo; footprint da 45 MB a 176 MB in 25 s; finestra non più interrogabile via Accessibilità. Il campionamento (`sample`) mostra il thread principale tutto in `NSHostingView.minSize → ViewGraph.sizeThatFits → StackLayout`: SwiftUI rimisura l'intero testo a ogni aggiornamento. Inoltre «Segui» non scorre alle righe nuove.
- **Risolto quando:** con lo stesso carico, CPU media dell'app < 15 %, footprint stabile (< 80 MB), UI reattiva, vista che segue la coda.

### R2 · P1 · L'editor Docker fallisce sui container creati con `-v` e lascia residui
- **Dove:** `Sources/ManagerCore/Editing.swift:121` (`host["Mounts"] = mountSpecs` anche quando l'originale è `null`) e `:156` (confronto rigido); nessuna pulizia in `:145-158`.
- **Riproduzione:** `docker run --name cm-rev-edit -v cm-rev-data:/data alpine …`, poi Modifica con la porta 38210→80.
- **Atteso:** copia creata e scambio dei nomi, oppure rifiuto senza residui.
- **Osservato (esecuzione):** «Il motore ha normalizzato impostazioni della copia cm-staged-…». Restano un container `cm-staged-…` e un'immagine di commit. Il confronto fallisce su `HostConfig.Mounts`: atteso `[]`, motore `null`. Nel laboratorio c'era già un altro `cm-staged-…` lasciato da Codex.
- **Risolto quando:** la modifica riesce su container con `-v` e con `--mount`; a ogni rifiuto il container `cm-staged` e l'immagine di commit vengono rimossi; un test copre `null` contro `[]`.

### R3 · P1 · Il backup condivide i volumi e si può avviare senza avvisi
- **Dove:** `Editing.swift:162-169`; l'Inspector (`App.swift:157-163`) mostra «Avvia» su `cm-backup-…` come su qualsiasi container.
- **Riproduzione (dedotta dal codice):** dopo una modifica riuscita, la selezione resta sull'ID originale, ora chiamato `cm-backup-…`. Premendo Avvia, originale e copia montano gli stessi volumi; due database sullo stesso volume si corrompono.
- **Atteso:** il backup è riconoscibile, non si avvia per errore e si può ripristinare dall'app.
- **Risolto quando:** l'Inspector riconosce il backup, avvisa e chiede conferma prima di avviarlo; un'azione «Ripristina originale» scambia di nuovo i nomi, solo con entrambi fermi.

## Altri rilievi

| ID | Priorità | Dove | Problema | Criterio di chiusura |
|---|---|---|---|---|
| R4 | P2 | `Editing.swift` (manca un controllo) | Porta host già occupata: la modifica «riesce» e l'errore compare solo all'avvio della copia. Non è stato riprodotto per via di R2: verificare dopo la correzione. | Rifiuto prima di qualsiasi modifica, con un messaggio che nomina la porta. |
| R5 | P2 | `App.swift:115`, `Resources.swift:39-51` | Si sceglie il primo contesto dell'elenco, non quello corrente di Docker o kubectl: si può agire su un cluster diverso da quello atteso. | Selezione iniziale uguale a `docker context show` e `kubectl config current-context`. |
| R6 | P2 | `Editing.swift:134-136`, testo dell'anteprima | Dopo la modifica, `Config.Image` diventa uno `sha256:` anonimo (snapshot) e l'anteprima non lo dice. | L'anteprima avvisa che l'immagine originale non viene più tracciata. |
| R7 | P3 | `CLI.swift:72,121` | In streaming stderr confluisce in stdout, quindi gli errori non vengono classificati («uscita 1» senza causa). | Classificazione anche in streaming. |
| R8 | P3 | `CLI.swift:127`, `Adapters.swift` | Un cluster irraggiungibile («Unable to connect to the server», «i/o timeout») non è riconosciuto e l'attesa dura fino a 30 s. | `--request-timeout` più un messaggio dedicato. |
| R9 | P3 | `CLI.swift:28-33` | Mancano i percorsi di OrbStack (`~/.orbstack/bin`) e Rancher Desktop (`~/.rd/bin`). | Percorsi aggiunti. |
| R10 | P3 | `App.swift:212` | I log di un deployment provengono da un solo pod scelto da kubectl, ma la UI non lo dice. | Etichetta esplicita. |
| R11 | P3 | `build.sh` | Manca l'icona dell'app. `swift test` richiede Xcode (XCTest) ma la build non lo indica. | Icona come Terminal++; istruzioni per i test. |

## Verifiche superate

- **Destinazione delle azioni (esecuzione):** `ManagerChecks docker` supera elenco, selezione, start, log, annullamento, restart e stop su `cm-native-probe`. Le azioni Docker usano l'ID completo e `--context` esplicito.
- **Kubernetes (esecuzione):** `ManagerChecks kubernetes` supera namespace, elenco per scope, log di pod con più container (`one`/`two`) e scale con ripristino. Con un kubeconfig a due contesti (corrente `cm-other`), dopo le operazioni il file è identico byte per byte (stesso SHA-1) e il contesto corrente non cambia.
- **Identità (codice e test):** `ResourceID` = motore, contesto, namespace, tipo, UID. Le risposte tardive vengono scartate perché `.task(id:)` viene annullato e il dettaglio richiede uno scope coincidente. Doppio invio impedito da `Operations.active`.
- **Avvio dal Finder (esecuzione):** con `open` e il PATH di launchd compaiono messaggi precisi «Programma mancante: docker/container/kubectl». Le scorciatoie ⌘1/⌘2/⌘3 cambiano motore.
- **Processi figli (esecuzione):** alla chiusura dell'app non resta nessun `docker logs -f`; nessun residuo nemmeno della vecchia build Milestone.
- **Memoria a riposo (esecuzione, build release):** 34 MB senza motori; 45 MB con l'elenco Docker. Motore: VM Lima da 2 GiB, misurata separatamente.
- **Test unitari:** 4/4 superati con `DEVELOPER_DIR=/Applications/Xcode.app/Contents/Developer swift test`.

## Limiti

- Apple Container non provato su un motore reale (servizio non installato); solo una CLI simulata nei test.
- UI letta via Accessibilità; nessuna cattura dello schermo (permesso di registrazione negato).
- R3 e R4 sono dedotti dal codice: R4 non era raggiungibile per via di R2.
