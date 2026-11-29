# ContainerManager (nativo)

App macOS in SwiftUI, nello stile di UTM, per gestire container **Docker**, **Apple Container** e risorse **Kubernetes**. I motori restano esterni: l'app usa le CLI ufficiali (`docker`, `container`, `kubectl`) con argomenti separati e output JSON, senza servizi residenti.

Logica di dominio adattata da Podman Desktop (Apache-2.0, Red Hat); vedi gli header nei sorgenti.

## Compilare e avviare

```bash
./build.sh            # build release + icona → build/ContainerManager.app
./build.sh --test     # prima esegue i test unitari (XCTest: serve Xcode in /Applications)
open build/ContainerManager.app
```

Requisiti: macOS 14+, Swift 5.9+. Con Xcode installato, la build compila anche l'icona per macOS 26 (`actool`).

## Uso

- **⌘1 / ⌘2 / ⌘3** cambiano motore; **⌘R** aggiorna; **⌘,** apre le Impostazioni, dove si può indicare il percorso di una CLI che non si trova nei percorsi standard.
- All'avvio l'app si apre sul contesto corrente di `docker` e `kubectl`, senza modificarlo: ogni comando passa `--context` (e `--namespace`) in modo esplicito.
- Ogni risorsa ha le schede **Stato**, **Configurazione** e **Log**. I log restano in un buffer di 64 KB e il processo di streaming termina quando si cambia vista o si chiude l'app.
- **Nuovo container** (⌘N, Docker e Apple Container): immagine, nome, porte (di norma solo su 127.0.0.1), variabili, volumi o cartelle del Mac, avvio immediato. Se l’immagine manca viene scaricata e l’avanzamento resta visibile. Le porte occupate vengono rifiutate prima di creare qualsiasi cosa. I valori delle variabili passano tramite un file temporaneo `0600`, mai sulla riga di comando. Il container riceve l’etichetta `it.ansofts.created-by=ContainerManager`. Per Kubernetes si usano i manifest.
- **Aggiungi container da file** (pulsante **+** → *Aggiungi container da file…*, ⌘O, oppure trascinando il file sulla finestra o sull’icona nel Dock):
  - **archivi di immagine** (`docker save`, layout OCI);
  - **file system esportati** (`docker export`): diventano una nuova immagine, a cui va dato un comando;
  - formati accettati: `.tar`, `.tar.gz`/`.tgz`, `.tar.bz2`, `.tar.xz`, `.zip`, anche con un archivio dentro un altro.

  L’app analizza il file prima di toccare il motore. Converte in `.tar` i formati che il motore non legge (Apple Container accetta solo `.tar`) e poi apre «Nuovo container» con l’immagine già compilata. I progetti Compose vengono riconosciuti ma non ancora avviati.
- **Modifica** (Docker): porte, variabili, volumi. L'app crea uno snapshot e una copia ferma, poi scambia i nomi. L'originale resta come `<nome>.cm-backup-…` e si può ripristinare dalla sua scheda. Le risorse gestite da Compose o da Kubernetes e le configurazioni non ripristinabili in modo affidabile vengono rifiutate con il motivo. Per Apple Container l'editor produce solo il piano.

## Verifiche su motore reale

`ManagerChecks` esegue percorsi completi soltanto su risorse dedicate ai test (etichetta `it.ansofts.test=disposable`):

```bash
swift run ManagerChecks                 # verifiche indipendenti dal motore
CM_TEST_CONTAINER_ID=<id> swift run ManagerChecks docker
CM_TEST_POD_UID=<uid> CM_TEST_DEPLOY_UID=<uid> swift run ManagerChecks kubernetes
```

Review e correzioni: [docs/review-1.md](docs/review-1.md), [docs/review-1-correzioni.md](docs/review-1-correzioni.md).
