# ContainerManager (Linux)

App nativa GNOME (GTK4 + libadwaita, .NET 9) per gestire container **Docker**, **Podman** e risorse **Kubernetes**. È il terzo porting dell'app macOS in [`native/`](../native/README.md), dopo quello per Windows in [`windows/`](../windows/README.md): condivide con Windows la logica in [`core/`](../core) e ha la interfaccia in inglese e in italiano (scelta dalla lingua del sistema). I motori restano esterni: l'app usa le CLI ufficiali (`docker`, `podman`, `kubectl`) con argomenti separati e output JSON, senza servizi residenti e senza privilegi di root.

## Installare

Requisiti: GTK 4.14+ e libadwaita 1.5+ (Ubuntu 24.04, Debian 13, Fedora 40 o successivi). .NET è incluso nell'eseguibile.

```sh
tar -xzf ContainerManager-0.1.0-linux-x64.tar.gz
cd ContainerManager-0.1.0-linux-x64
./install.sh                     # in ~/.local, solo per l'utente corrente
sudo PREFIX=/usr/local ./install.sh   # per tutti gli utenti
./install.sh --uninstall
```

Sulle distribuzioni dove mancano: `sudo apt install libadwaita-1-0` (Debian/Ubuntu), `sudo dnf install libadwaita` (Fedora).

## Compilare

```sh
./build.sh                      # build/containermanager e build/ContainerManager-<versione>-linux-x64.tar.gz
./build.sh --test               # prima esegue i test di core/ su Linux
./build.sh --runtime linux-arm64
```

Requisiti per compilare: .NET SDK 9. L'archivio contiene l'eseguibile autonomo, `install.sh`, il file `.desktop`, i metadati AppStream e le icone.

## Uso

- **Ctrl+1 / Ctrl+2 / Ctrl+3** cambiano motore; **F5** o **Ctrl+R** aggiorna; **Ctrl+,** apre le Impostazioni, dove si può indicare il percorso di una CLI che non si trova nel PATH o nei percorsi standard (`/usr/bin`, `/usr/local/bin`, `/snap/bin`, `~/.local/bin`, `~/.docker/bin`, Rancher Desktop, Homebrew).
- All'avvio l'app si apre sul contesto corrente di `docker` e `kubectl`, senza modificarlo. Per Podman, la voce **Locale** usa il servizio dell'utente corrente, come la CLI; le connessioni remote di `podman system connection` compaiono accanto.
- **Nuovo container** (Ctrl+N): porte (di norma solo su 127.0.0.1), variabili in un file temporaneo `0600` dentro una cartella `0700`, volumi con nome o cartelle del computer. Le porte occupate vengono rifiutate prima di creare qualsiasi cosa.
- **Aggiungi container da file** (Ctrl+O, trascinando il file sulla finestra, o con «Apri con» dal file manager): archivi `docker save`/OCI e file system `docker export`, anche `.tar.gz`, `.tar.bz2`, `.tar.xz`, `.zip` e archivi annidati. Se è installato `bsdtar` (pacchetto `libarchive-tools`) viene usato come su Windows e macOS; altrimenti GNU tar per i tar, .NET per gli zip e `xz`/`bzip2` di sistema per la conversione.
- **Modifica** (Docker): come su macOS, con la copia creata tramite l'Engine API sul socket Unix locale (`unix:///var/run/docker.sock` o il socket rootless); con endpoint remoti la modifica viene rifiutata con il motivo. Per Podman l'editor produce solo il piano.

## Verifica dell'interfaccia

L'app ha un autotest che apre ogni schermata e ne salva un'immagine, usato anche dalla CI:

```sh
CONTAINERMANAGER_SELFTEST=/tmp/cm-shots containermanager   # esce con 0 se tutte le schermate si aprono
CONTAINERMANAGER_SNAPSHOT=/tmp/cm.png containermanager     # un'immagine della finestra dopo 5 secondi
```
