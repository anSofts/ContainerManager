# ContainerManager (Windows)

App nativa Windows (WPF, .NET 9, tema Fluent di Windows 11) per gestire container **Docker**, **Podman** e risorse **Kubernetes**. È il porting dell'app macOS in [`native/`](../native/README.md): stessa logica, stesse protezioni, interfaccia in inglese e in italiano (scelta dalla lingua del sistema). I motori restano esterni: l'app usa le CLI ufficiali (`docker.exe`, `podman.exe`, `kubectl.exe`) con argomenti separati e output JSON, senza servizi residenti e senza diritti di amministratore.

Logica di dominio adattata da Podman Desktop (Apache-2.0, Red Hat); vedi gli header nei sorgenti.

## Compilare e avviare

```powershell
.\build.ps1                  # build\ContainerManager.exe (richiede il runtime .NET 9 Desktop)
.\build.ps1 -Test            # prima esegue i test unitari
.\build.ps1 -SelfContained   # include il runtime: nessun prerequisito sul PC
.\build.ps1 -Runtime win-arm64
.\build\ContainerManager.exe
```

Requisiti per compilare: .NET SDK 9. L'app gira su Windows 10 1809+ e Windows 11 (su Windows 11 con Mica e tema chiaro/scuro di sistema).

Struttura:

| Cartella | Contenuto |
| --- | --- |
| `../core/ManagerCore` | Logica condivisa con l'app Linux (equivalente di `native/Sources/ManagerCore`): CLI, elenco, log, creazione, modifica, backup, importazione. |
| `../core/tests` | Test xUnit (porting di `native/Tests` più i casi di Windows e Linux) e `FakeCli`, finto `docker`/`podman`/`kubectl` pilotato da regole JSON. |
| `src/ContainerManager` | Interfaccia WPF (equivalente di `native/Sources/ContainerManager`). |
| `Resources` | Icona `.ico` generata da `native/Resources/AppIcon.png` con `make-icon.ps1`. |

## Uso

- **Ctrl+1 / Ctrl+2 / Ctrl+3** cambiano motore; **F5** o **Ctrl+R** aggiorna; **Ctrl+,** apre le Impostazioni, dove si può indicare il percorso di una CLI che non si trova nel PATH o nei percorsi standard (Docker Desktop, Podman, Rancher Desktop, WinGet, Chocolatey, Scoop).
- All'avvio l'app si apre sul contesto corrente di `docker` e `kubectl` e sulla connessione predefinita di `podman`, senza modificarli: ogni comando passa `--context`/`--connection` (e `--namespace`) in modo esplicito.
- Ogni risorsa ha le schede **Stato**, **Configurazione** e **Log**. I log restano in un buffer di 64 KB; il processo di streaming termina quando si cambia vista o si chiude l'app, anche in caso di crash (job object di Windows).
- **Nuovo container** (Ctrl+N, Docker e Podman): immagine, nome, porte (di norma solo su 127.0.0.1), variabili, volumi o cartelle di Windows (`C:\…`), avvio immediato. Le porte occupate vengono rifiutate prima di creare qualsiasi cosa. I valori delle variabili passano tramite un file temporaneo in una cartella con ACL riservata al solo utente corrente, mai sulla riga di comando. Il container riceve l'etichetta `it.ansofts.created-by=ContainerManager`.
- **Aggiungi container da file** (menu **Nuovo container**, Ctrl+O, trascinando il file sulla finestra, o passandolo come argomento con «Apri con»): archivi `docker save`/OCI e file system `docker export`, anche `.tar.gz`, `.tar.bz2`, `.tar.xz`, `.zip` e archivi annidati. L'analisi usa il `tar.exe` (bsdtar) incluso in Windows.
- **Modifica** (Docker): porte, variabili, volumi, con snapshot, copia verificata campo per campo e scambio dei nomi; l'originale resta come `<nome>.cm-backup-…` e si ripristina dalla sua scheda. La copia viene creata tramite l'Engine API sulla named pipe locale di Docker Desktop (`npipe:////./pipe/…`); con endpoint remoti la modifica viene rifiutata con il motivo. Per Podman l'editor produce solo il piano.

## Differenze rispetto all'app macOS

| macOS | Windows |
| --- | --- |
| Apple Container | Podman (`--connection`), stessa interfaccia della CLI Docker |
| `curl --unix-socket` verso il socket Docker | `HttpClient` su named pipe |
| cartelle temporanee `0700`, file `0600` | cartelle con ACL protetta, solo l'utente corrente |
| `/usr/bin/tar` | `%SystemRoot%\System32\tar.exe` |
| `bind()` su 127.0.0.1 | tabella dei listener TCP + bind esclusivo (Windows non segnala i listener su 0.0.0.0) |
| `SIGKILL` ai processi di streaming | `Kill(entireProcessTree)` + job object con kill-on-close |
| solo eseguibili nei percorsi standard | solo `.exe` (mai `.cmd`/`.bat`, che passerebbero da cmd.exe) |

Su Windows stdout e stderr sono pipe distinte lette in parallelo: l'ID del nuovo container è quindi l'ultima riga esadecimale di 64 cifre, non l'ultima riga in assoluto.

## Test

```powershell
dotnet test ..\core\tests\ManagerCore.Tests
```

I test non richiedono motori installati: `FakeCli` registra gli argomenti ricevuti, verifica che il file delle variabili sia privato e che gli archivi arrivino al motore nel formato giusto.
